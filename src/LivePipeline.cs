using System.Diagnostics;

static class LivePipeline
{
    static long nextCapture;
    public static async Task RunAsync(string kind, string selector, int seconds, Session session,
        CancellationToken token, Action<CaptureState>? meter = null, bool warm = true,
        CancellationToken endCapture = default, Action? fault = null, bool shortPause = false)
    {
        token.ThrowIfCancellationRequested();
        long capture = Interlocked.Increment(ref nextCapture);
        int epoch = session.HistoryEpoch?.Invoke() ?? 0;
        var gate = new SpeechGate(kind == "replay", shortPause, session.Sensitive, session.Quicker, session.HistoryEpoch);
        var started = DateTimeOffset.Now;
        var packets = new PacketCounter();
        long empty = session.Empty, failed = session.Failures, done = session.Done, queueMs = 0;
        void Update(bool final = false)
        {
            var g = gate.Snapshot();
            if (final) g = g with { Pending = 0 };
            long completed = Interlocked.Read(ref session.Done) - done;
            long noText = Interlocked.Read(ref session.Empty) - empty;
            long errors = Interlocked.Read(ref session.Failures) - failed;
            var info = new Health(kind, g, packets.Breaks, packets.Gaps, noText, errors, completed,
                final ? g.Clips - g.Dropped - completed - noText - errors : 0, session.SpeechBackend, final ? 0 : Interlocked.Read(ref queueMs),
                capture, epoch, final, started, session.Engines);
            session.Report?.Invoke(info);
            if (final) Console.Error.WriteLine(info.Summary);
        }
        using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, endCapture);
        long reported = 0, refreshed = 0;
        void Report()
        {
            if (Environment.TickCount64 - refreshed >= 500)
            {
                Update();
                refreshed = Environment.TickCount64;
            }
            long missed = gate.Dropped;
            if (missed == reported) return;
            Console.Error.WriteLine($"overload=1 dropped={missed} last_id={gate.LastDropped} source={kind}");
            reported = missed;
        }

        async Task Consume()
        {
            try
            {
                await foreach (var clip in gate.Reader.ReadAllAsync(work.Token))
                {
                    work.Token.ThrowIfCancellationRequested();
                    Interlocked.Exchange(ref queueMs, (long)Stopwatch.GetElapsedTime(clip.QueuedAt).TotalMilliseconds);
                    Console.Error.WriteLine($"source={kind} pending={gate.Reader.Count} id={clip.Id} reason={clip.Reason} from_sample={clip.Start} to_sample={clip.End} samples={clip.Audio.Length} duration_ms={clip.Audio.Length / 16}");
                    if (session.Sensitive) SpeechGate.BoostQuiet(clip.Audio);
                    await session.ProcessAsync(null, clip.Audio, work.Token, kind,
                        kind == "replay" ? null : clip.SpeechEnd, clip.Id, clip.QueuedAt, clip with { Capture = capture });
                    if (kind == "replay") Update();
                }
            }
            catch (Exception) when (!work.IsCancellationRequested)
            {
                fault?.Invoke();
                throw;
            }
            finally { lifetime.Cancel(); }
        }

        if (warm) await session.WarmUpAsync(token);
        session.ResetContext();
        started = DateTimeOffset.Now;
        if (session.Report != null) Update();
        var consumer = Task.Run(Consume);
        try
        {
            if (kind is "replay" or "paced")
            {
                var clip = Wave.Read(selector);
                var pcm = Array.ConvertAll(clip, s => (short)(s * 32768f));
                var delivery = Stopwatch.StartNew();
                for (int offset = 0; offset < pcm.Length; offset += 997)
                {
                    int n = Math.Min(997, pcm.Length - offset);
                    int delay = (offset + n) / 16 - (int)delivery.ElapsedMilliseconds;
                    if (kind == "paced" && delay > 0) await Task.Delay(delay, lifetime.Token);
                    gate.Push(pcm.AsSpan(offset, n), Stopwatch.GetTimestamp());
                }
            }
            else if (OperatingSystem.IsWindows())
                await WasapiInput.RunAsync(kind, selector, seconds, lifetime.Token, gate.Push,
                    () => { gate.Tick(); Report(); }, (active, level) =>
                        meter?.Invoke(new CaptureState(kind, active, level, gate.Dropped)), packets);
            else throw new PlatformNotSupportedException();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch
        {
            // Device failure must close both inputs immediately, even during inference.
            fault?.Invoke();
            work.Cancel();
            throw;
        }
        finally
        {
            gate.Complete();
            if (kind != "replay") Report();
            try { await consumer; }
            catch (OperationCanceledException) when (work.IsCancellationRequested && !token.IsCancellationRequested) { }
            finally { session.ResetContext(); Update(true); }
        }
    }
}
