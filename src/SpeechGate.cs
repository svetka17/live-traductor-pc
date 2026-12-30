using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

readonly record struct Utterance(long Id, float[] Audio, long SpeechEnd, long QueuedAt, string Reason);

// PCM16 at 16 kHz. Keep callbacks independent of both inference and console I/O.
sealed class SpeechGate(bool replay = false, bool shortPause = false, bool sensitive = false, Func<bool>? quicker = null)
{
    const int FrameSize = 320; // 20 ms
    const int MinSpeechFrames = 6, QuietFrames = 22, PreRollFrames = 10;
    // WAV is bounded to 30 s by Wave.Read and can arrive faster than inference.
    // Every clip except the final flush consumes at least 4 + 22 frames.
    const int MaxReplayClips = 30 * 50 / (4 + QuietFrames) + 1;
    // Keep file segmentation stable, even if the live setting is enabled.
    int quietLimit = QuietFrames;
    long received, accepted, droppedSamples, tooShort, shortSamples, forced, weak, padded;
    bool continuation;
    public GateStats Snapshot()
    {
        lock (sync) return new(received, accepted, droppedSamples, tooShort, shortSamples, forced,
            weak, sequence, dropped, Reader.Count, active.Count + position + lead.Count, padded);
    }
    readonly object sync = new();
    readonly Channel<Utterance> queue = Channel.CreateBounded<Utterance>(
        new BoundedChannelOptions(replay ? MaxReplayClips : 4) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    readonly float[] frame = new float[FrameSize];
    readonly Queue<float> lead = new(PreRollFrames * FrameSize);
    readonly List<float> active = new(16000 * 12);
    int position, voiced, quiet;
    long lastVoice, lastCallback, sequence, dropped;
    public long Dropped => Interlocked.Read(ref dropped);
    public ChannelReader<Utterance> Reader => queue.Reader;

    public void Push(byte[] buffer, int length) =>
        Push(MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, length)), Stopwatch.GetTimestamp());

    public void Push(ReadOnlySpan<short> pcm, long now)
    {
        lock (sync)
        {
            received += pcm.Length;
            lastCallback = now;
            for (int i = 0; i < pcm.Length; i++)
            {
                frame[position++] = pcm[i] / 32768f;
                if (position != FrameSize) continue;
                position = 0;
                long end = now - (pcm.Length - i - 1) * Stopwatch.Frequency / 16000;
                OnFrame(end);
            }
        }
    }

    void OnFrame(long end)
    {
        double energy = 0;
        foreach (float sample in frame) energy += sample * sample;
        double rms = Math.Sqrt(energy / FrameSize);
        if (rms is >= 0.0015 and < 0.008) weak += FrameSize;
        if (rms >= (sensitive ? 0.0015 : 0.008))
        {
            if (voiced == 0)
            {
                quietLimit = !replay && (quicker?.Invoke() ?? shortPause) ? 16 : QuietFrames;
                active.AddRange(lead);
                lead.Clear();
            }
            voiced++;
            quiet = 0;
            lastVoice = end;
        }
        else if (voiced == 0)
        {
            foreach (float sample in frame)
            {
                if (lead.Count == PreRollFrames * FrameSize) lead.Dequeue();
                lead.Enqueue(sample);
            }
            return;
        }
        else quiet++;

        active.AddRange(frame);
        if (quiet >= quietLimit) FinalizeClip("pause");
        else if (active.Count >= 6 * 16000 && quiet >= 8) FinalizeClip("valley");
        else if (active.Count >= 12 * 16000) FinalizeClip("limit");
    }

    void FinalizeClip(string reason)
    {
        if (voiced >= (sensitive ? 4 : MinSpeechFrames) || continuation && voiced > 0)
        {
            long id = ++sequence;
            var audio = active.ToArray();
            if (reason == "limit") forced++;
            if (!queue.Writer.TryWrite(new(id, audio, lastVoice, Stopwatch.GetTimestamp(), reason)))
            {
                droppedSamples += audio.Length;
                Interlocked.Increment(ref dropped);
                LastDropped = id;
            }
            else accepted += audio.Length;
        }
        else if (voiced > 0)
        {
            tooShort++;
            shortSamples += active.Count;
        }
        continuation = reason == "limit";
        active.Clear();
        quiet = voiced = 0;
    }

    public long LastDropped { get; private set; }

    // Loopback can stop producing callbacks instead of sending zero-valued samples.
    public void Tick() => Tick(Stopwatch.GetTimestamp());
    public void Tick(long now)
    {
        lock (sync)
        {
            if (Stopwatch.GetElapsedTime(lastCallback, now).TotalMilliseconds >= 20 * quietLimit)
                Flush("idle");
        }
    }

    void Flush(string reason)
    {
        if (position > 0)
        {
            padded += FrameSize - position;
            Array.Clear(frame, position, FrameSize - position);
            OnFrame(lastCallback);
            position = 0;
        }
        FinalizeClip(reason);
        lead.Clear();
    }

    public void Complete()
    {
        lock (sync)
        {
            Flush("end");
            queue.Writer.TryComplete();
        }
    }
}
