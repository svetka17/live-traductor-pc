using System.Diagnostics;
using System.Threading.Channels;

// Only the controller is under test. Controlled sources replace hardware and inference here.
static void Check(bool value)
{
    if (!value) throw new InvalidOperationException("Unexpected controller state");
}

var options = new ConversationOptions("dialog", "output", "input", "--hy", Direction.Default, false, true);
var lines = new List<Caption>();
Conversation Create(bool hold) => new(options with { Hold = hold }, lines.Add, _ => { }, _ => { });

using (var stopped = Create(true))
{
    stopped.Stop();
    try { await stopped.RunAsync(); throw new Exception(); }
    catch (OperationCanceledException) { }
    Check(Session.Loaded == 0 && !stopped.Press());
}
Console.WriteLine("PASS stop before scheduling skips both model loads");

using (var dialog = Create(true))
{
    Check(!dialog.Press());
    for (int i = 0; i < 20; i++)
    {
        var cycle = dialog.RunAsync();
        var main = await LivePipeline.Next("loopback");
        try { await dialog.RunAsync(); throw new Exception(); }
        catch (InvalidOperationException) { }
        Check(dialog.Press() && !dialog.Press());
        var mic = await LivePipeline.Next("mic");
        Check(main.Engine.Pair == Direction.Default && mic.Engine.Pair == Direction.Default.Reverse());
        main.Say(false);
        mic.Say(false);
        mic.Say(true);
        main.Say(true);
        Check(lines[^4].Id == lines[^1].Id && lines[^3].Id == lines[^2].Id && lines[^4].Id != lines[^3].Id);
        dialog.Release();
        Check(mic.End.IsCancellationRequested && !main.End.IsCancellationRequested);
        dialog.Pause();
        await cycle.WaitAsync(TimeSpan.FromSeconds(3));
        Check(main.End.IsCancellationRequested && !dialog.Press() && Session.Loaded == 2);
    }
    dialog.Stop();
}
Check(Session.Disposed == 2 && lines.Select(x => x.Id).Distinct().Count() == 40);
Console.WriteLine("PASS 20 hold/release, pause/resume cycles, two warm engines, distinct interleaved IDs");

using (var dialog = Create(false))
{
    var cycle = dialog.RunAsync();
    var main = await LivePipeline.Next("loopback");
    var mic = await LivePipeline.Next("mic");
    Check(!dialog.Press());
    main.Fail();
    Check(mic.End.IsCancellationRequested);
    try { await cycle.WaitAsync(TimeSpan.FromSeconds(3)); throw new Exception(); }
    catch (IOException) { }
}
using (var dialog = Create(false))
{
    var cycle = dialog.RunAsync();
    var main = await LivePipeline.Next("loopback");
    var mic = await LivePipeline.Next("mic");
    dialog.Stop();
    await cycle.WaitAsync(TimeSpan.FromSeconds(3));
    Check(main.End.IsCancellationRequested && mic.End.IsCancellationRequested);
}
Check(Session.Loaded == 6 && Session.Disposed == 6);
Console.WriteLine("PASS continuous dialog closes both inputs on failure and stop, all engines disposed");

sealed class Session : IDisposable
{
    public void ResetContext() { }
    public static int Loaded, Disposed;
    public bool Connected { get; init; }
    public bool Sensitive { get; init; }
    public Func<int>? HistoryEpoch { get; init; }
    public Execution Engines => new("test", "test");
    public Func<bool>? Quicker { get; init; }
    public Action<Health>? Report { get; init; }
    public string Backend => "test";
    public Direction Pair { get; }
    public Action<Caption>? Updated { get; init; }
    public Session(bool audio, bool translate, string profile, Stopwatch timer, Direction pair, bool gpu, bool kv)
    {
        Pair = pair;
        Loaded++;
    }
    public Task WarmUpAsync(CancellationToken token) => Task.CompletedTask;
    public void Dispose() => Disposed++;
}

sealed record LivePipeline(string Kind, Session Engine, CancellationToken End, Action Fault)
{
    static readonly Channel<LivePipeline> started = Channel.CreateUnbounded<LivePipeline>();
    readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Say(bool final) => Engine.Updated!(new(Kind, 1, DateTime.UnixEpoch, "", null, final, 0));

    public void Fail()
    {
        completion.TrySetException(new IOException());
        Fault();
    }

    public static async Task<LivePipeline> Next(string kind)
    {
        var item = await started.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        return item.Kind == kind ? item : throw new Exception();
    }

    public static async Task RunAsync(string kind, string selector, int seconds, Session engine,
        CancellationToken token, Action<CaptureState> meter, bool warm, CancellationToken end, Action fault, bool shortPause)
    {
        var item = new LivePipeline(kind, engine, end, fault);
        using var release = end.Register(() => item.completion.TrySetResult());
        started.Writer.TryWrite(item);
        await item.completion.Task;
    }
}
