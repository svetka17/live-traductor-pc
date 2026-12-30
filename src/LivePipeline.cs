using System.Diagnostics;

static class LivePipeline
{
    public static async Task RunAsync(string kind, string selector, int seconds, Session session,
        CancellationToken token, Action<CaptureState>? meter = null, bool warm = true,
        CancellationToken endCapture = default, Action? fault = null, bool shortPause = false)
    {
        token.ThrowIfCancellationRequested();
        var gate = new SpeechGate(kind == "replay", shortPause);
        using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, endCapture);
        long reported = 0;
        void Report()
        {
            long missed = gate.Dropped;
            if (missed == reported) return;
            Console.Error.WriteLine($"overload=1 dropped={missed} source={kind}");
            reported = missed;
        }

        async Task Consume()
        {
            try
            {
                await foreach (var clip in gate.Reader.ReadAllAsync(work.Token))
                {
                    work.Token.ThrowIfCancellationRequested();
                    Console.Error.WriteLine($"source={kind} pending={gate.Reader.Count} id={clip.Id}");
                    await session.ProcessAsync(null, clip.Audio, work.Token, kind,
                        kind == "replay" ? null : clip.SpeechEnd, clip.Id, clip.QueuedAt);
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
        var consumer = Task.Run(Consume);
        try
        {
            if (kind == "replay")
            {
                var clip = Wave.Read(selector);
                var pcm = Array.ConvertAll(clip, s => (short)(s * 32768f));
                for (int offset = 0; offset < pcm.Length; offset += 997)
                    gate.Push(pcm.AsSpan(offset, Math.Min(997, pcm.Length - offset)), Stopwatch.GetTimestamp());
            }
            else if (OperatingSystem.IsWindows())
                await WasapiInput.RunAsync(kind, selector, seconds, lifetime.Token, gate.Push,
                    () => { gate.Tick(); Report(); }, (active, level) =>
                        meter?.Invoke(new CaptureState(kind, active, level, gate.Dropped)));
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
            Report();
            try { await consumer; }
            catch (OperationCanceledException) when (work.IsCancellationRequested && !token.IsCancellationRequested) { }
        }
    }
}
