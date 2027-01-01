using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

readonly record struct Utterance(long Id, float[] Audio, long SpeechEnd, long QueuedAt, string Reason, long Start, long End,
    int PauseMs = 440, int Epoch = 0, long Capture = 0);

// PCM16 at 16 kHz. Keep callbacks independent of both inference and console I/O.
sealed class SpeechGate(bool replay = false, bool shortPause = false, bool sensitive = false, Func<bool>? quicker = null, Func<int>? epoch = null)
{
    const int FrameSize = 320; // 20 ms
    const int MinSpeechFrames = 6, QuietFrames = 22, PreRollFrames = 10;
    // WAV is bounded to 30 s by Wave.Read and can arrive faster than inference.
    // Every clip except the final flush consumes at least 4 + 22 frames.
    const int MaxReplayClips = 30 * 50 / (4 + QuietFrames) + 1;
    // Keep file segmentation stable, even if the live setting is enabled.
    int quietLimit = QuietFrames, phraseEpoch;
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
    long lastVoice, lastCallback, sequence, dropped, framed;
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
        framed += FrameSize;
        double energy = 0;
        foreach (float sample in frame) energy += sample * sample;
        double rms = Math.Sqrt(energy / FrameSize);
        if (rms is >= 0.0015 and < 0.008) weak += FrameSize;
        if (rms >= (sensitive ? 0.0015 : 0.008))
        {
            if (voiced == 0)
            {
                phraseEpoch = epoch?.Invoke() ?? 0;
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
        else if (active.Count >= 56000 && quiet >= 8) FinalizeClip("valley");
        else if (active.Count >= 6 * 16000) SplitAtTrough(end);
    }

    // Inspect the preceding 2 s before committing a hard cut. Carry every
    // sample on the far side into the next request. No repeat audio or text
    // matching: intentional repetitions and names survive unchanged.
    void SplitAtTrough(long end)
    {
        double best = double.MaxValue;
        int split = active.Count;
        for (int i = active.Count - 2 * 16000; i <= active.Count - 2 * FrameSize; i += FrameSize)
        {
            double power = 0;
            for (int j = i - FrameSize; j < i + FrameSize; j++) power += active[j] * active[j];
            if (power >= best || power > 2 * FrameSize * .008 * .008) continue;
            best = power;
            split = i;
        }
        if (split == active.Count) { FinalizeClip("limit"); return; }
        // A trough may be followed by quiet only. In that case keep the
        // regular boundary, without manufacturing a new utterance.
        int tailVoice = 0, tailQuiet = 0;
        for (int i = split; i < active.Count; i += FrameSize)
        {
            double power = 0;
            for (int j = i; j < i + FrameSize; ++j) power += active[j] * active[j];
            if (Math.Sqrt(power / FrameSize) >= (sensitive ? .0015 : .008)) { tailVoice++; tailQuiet = 0; }
            else tailQuiet++;
        }
        if (tailVoice == 0 || tailVoice == voiced) { FinalizeClip("limit"); return; }
        var tail = active.GetRange(split, active.Count - split);
        active.RemoveRange(split, tail.Count);
        long saved = lastVoice;
        lastVoice = end - tail.Count * Stopwatch.Frequency / 16000;
        voiced -= tailVoice;
        FinalizeClip("limit", tail.Count);
        lastVoice = saved;
        active.AddRange(tail);
        voiced = tailVoice;
        quiet = tailQuiet;
    }

    void FinalizeClip(string reason, int retained = 0)
    {
        if (voiced >= (sensitive ? 4 : MinSpeechFrames) || continuation && voiced > 0)
        {
            long id = ++sequence;
            var audio = active.ToArray();
            if (reason == "limit") forced++;
            long end = framed - retained;
            if (!queue.Writer.TryWrite(new(id, audio, lastVoice, Stopwatch.GetTimestamp(), reason,
                end - audio.Length, end, quietLimit * 20, phraseEpoch)))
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

    // A loud sentence in a group must not mask a quiet one. Separate at
    // sustained low energy only, retaining both pauses and PCM positions.
    public static void BoostQuiet(float[] audio)
    {
        int start = 0, silence = 0;
        void Boost(int end)
        {
            float peak = 0;
            for (int i = start; i < end; i++) peak = Math.Max(peak, Math.Abs(audio[i]));
            // Only after endpointing. Ignore sub-threshold and near-stationary
            // signals: silence around a steady fan is not speech dynamics.
            int voicedFrames = 0;
            double min = double.MaxValue, max = 0;
            for (int i = start; peak is > 0 and < .08f && i + FrameSize <= end; i += FrameSize)
            {
                double power = 0;
                for (int j = i; j < i + FrameSize; j++) power += audio[j] * audio[j];
                if (power < FrameSize * .0015 * .0015) continue;
                voicedFrames++;
                min = Math.Min(min, power);
                max = Math.Max(max, power);
            }
            if (voicedFrames >= 4 && max >= 2.56 * min)
            {
                float gain = Math.Min(20, .24f / peak);
                for (int i = start; i < end; i++) audio[i] *= gain;
            }
            start = end;
        }
        for (int i = FrameSize; i <= audio.Length; i += FrameSize)
        {
            double power = 0;
            for (int j = i - FrameSize; j < i; j++) power += audio[j] * audio[j];
            silence = power < FrameSize * .0015 * .0015 ? silence + 1 : 0;
            if (silence == 12) Boost(i);
        }
        Boost(audio.Length);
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
