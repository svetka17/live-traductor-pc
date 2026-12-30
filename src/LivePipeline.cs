using System.Diagnostics;

static class LivePipeline
{
    public static async Task RunAsync(string kind, string selector, int seconds, Session session,
        CancellationToken token, Action<CaptureState>? meter = null, bool warm = true,
        CancellationToken endCapture = default)
    {
        var gate = new SpeechGate();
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
                await foreach (var clip in gate.Reader.ReadAllAsync(token))
                {
                    token.ThrowIfCancellationRequested();
                    Console.Error.WriteLine($"source={kind} pending={gate.Reader.Count} id={clip.Id}");
                    await session.ProcessAsync(null, clip.Audio, token, kind,
                        kind == "replay" ? null : clip.SpeechEnd, clip.Id);
                }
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
        finally
        {
            gate.Complete();
            Report();
            await consumer;
        }
    }
}
