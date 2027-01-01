using System.Diagnostics;
using System.Threading.Channels;

sealed record ConversationOptions(string Kind, string Output, string Mic, string Profile, Direction Pair,
    bool Transcribe, bool Hold, bool ShortPause = false, bool SpeechGpu = false, bool Sensitive = false, bool Connected = false);

/// Owns the engines, not the windows. A pause closes capture and drains pending speech.
/// A stop cancels inference as well. A push-to-talk release ends only the current mic input.
sealed class Conversation(ConversationOptions options, Action<Caption> caption, Action<CaptureState> meter,
    Action<string> status) : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly object sync = new();
    readonly Channel<CancellationTokenSource> presses = Channel.CreateBounded<CancellationTokenSource>(1);
    CancellationTokenSource? held;
    CancellationTokenSource? cycle;
    Session? primary, reply;
    long next;
    bool ready;
    volatile bool shortPause = options.ShortPause;
    public Func<int>? HistoryEpoch { get; init; }
    public Action<Health>? Report { get; init; }
    public void SetShortPause(bool value) => shortPause = value;

    public void ClearContext()
    {
        primary?.ResetContext();
        reply?.ResetContext();
    }

    public void Pause()
    {
        lock (sync)
        {
            held?.Cancel();
            cycle?.Cancel();
        }
    }

    public void Stop()
    {
        Pause();
        stop.Cancel();
    }

    public bool Press()
    {
        lock (sync)
        {
            if (options.Kind != "dialog" || !options.Hold || !ready || cycle == null || cycle.IsCancellationRequested || held != null) return false;
            held = new CancellationTokenSource();
            if (presses.Writer.TryWrite(held)) return true;
            held.Dispose();
            held = null;
            return false;
        }
    }

    public void Release()
    {
        lock (sync) held?.Cancel();
    }

    async Task<Session> LoadAsync(Direction pair, bool transcribe)
    {
        stop.Token.ThrowIfCancellationRequested();
        long id = 0;
        var engine = new Session(true, !transcribe, options.Profile, Stopwatch.StartNew(), pair, options.SpeechGpu)
        {
            Connected = options.Connected,
            Sensitive = options.Sensitive,
            Quicker = () => shortPause,
            HistoryEpoch = HistoryEpoch,
            Report = Report,
            Updated = line =>
            {
                if (id == 0) id = Interlocked.Increment(ref next);
                caption(line with { Id = id });
                if (line.Final) id = 0;
            }
        };
        try
        {
            await engine.WarmUpAsync(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            return engine;
        }
        catch { engine.Dispose(); throw; }
    }

    async Task AnswerAsync(CancellationToken end, Action fault)
    {
        while (!end.IsCancellationRequested)
        {
            CancellationTokenSource press;
            try { press = await presses.Reader.ReadAsync(end); }
            catch (OperationCanceledException) when (end.IsCancellationRequested) { break; }
            try
            {
                using var input = CancellationTokenSource.CreateLinkedTokenSource(press.Token, end);
                if (!input.IsCancellationRequested)
                    await LivePipeline.RunAsync("mic", options.Mic, 0, reply!, stop.Token, meter, false, input.Token, fault, options.ShortPause);
            }
            catch (OperationCanceledException) when (press.IsCancellationRequested || end.IsCancellationRequested) { }
            finally
            {
                lock (sync) { press.Dispose(); held = null; }
            }
        }
    }

    public async Task RunAsync()
    {
        var dialog = options.Kind == "dialog";
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        lock (sync)
        {
            if (cycle != null) throw new InvalidOperationException("Сеанс уже запущен.");
            stop.Token.ThrowIfCancellationRequested();
            cycle = end;
        }
        try
        {
            primary ??= await LoadAsync(options.Pair, options.Transcribe);
            if (dialog) reply ??= await LoadAsync(options.Pair.Reverse(), false);
            if (end.IsCancellationRequested) return;
            lock (sync) ready = true;
            status(reply == null || reply.Backend == primary.Backend ? primary.Backend : $"{primary.Backend} / {reply.Backend}");
            string kind = dialog ? "loopback" : options.Kind;
            var main = LivePipeline.RunAsync(kind, kind == "mic" ? options.Mic : options.Output,
                0, primary, stop.Token, meter, false, end.Token, end.Cancel, options.ShortPause);
            if (dialog)
            {
                var response = options.Hold ? AnswerAsync(end.Token, end.Cancel)
                    : LivePipeline.RunAsync("mic", options.Mic, 0, reply!, stop.Token, meter, false, end.Token, end.Cancel, options.ShortPause);
                await Task.WhenAny(main, response);
                end.Cancel();
                await Task.WhenAll(main, response);
            }
            else await main;
        }
        finally
        {
            lock (sync)
            {
                ready = false;
                cycle = null;
                while (presses.Reader.TryRead(out var pending)) pending.Dispose();
                held = null;
            }
        }
    }

    public void Dispose()
    {
        try { primary?.Dispose(); }
        finally
        {
            try { reply?.Dispose(); }
            finally { stop.Dispose(); }
        }
    }
}
