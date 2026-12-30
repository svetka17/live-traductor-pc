using System.Diagnostics.Tracing;
if (args.Length != 1) throw new ArgumentException("Expected synthetic greeting WAV.");
using var network = new NetworkAudit();
var pair = Direction.Default;
var options = new ConversationOptions("replay", args[0], "", "--tiny", pair, false, false);
var results = new List<Caption>();
int ready = 0;
using var run = new Conversation(options, results.Add, _ => throw new Exception("Unexpected device"), _ => ready++);
for (int i = 1; i <= 2; i++)
{
    await run.RunAsync();
    if (results.Count != i * 2 || ready != i) throw new Exception("Duplicate or missing event.");
    var draft = results[^2];
    var final = results[^1];
    if (draft.Id != i || draft.Final || draft.Translation != null || final.Id != i
        || !final.Final || draft.Original != final.Original || draft.Time != final.Time ||
        !final.Original.Contains("gracias", StringComparison.OrdinalIgnoreCase) ||
        final.Translation?.Contains("спасибо", StringComparison.OrdinalIgnoreCase) != true)
        throw new Exception("Caption did not preserve the synthetic greeting.");
}
run.Stop();
Console.WriteLine("PASS two runs, one engine load, one original and one matching translation per utterance");

using (var recognizer = new WhisperRecognizer(Path.Combine(AppContext.BaseDirectory, "models", "ggml-tiny.bin"), 2, "es"))
{
    var samples = Wave.Read(args[0]);
    for (int i = 0; i < 3; i++)
    {
        using var cancel = new CancellationTokenSource();
        var active = recognizer.RecognizeAsync(samples, () => { }, cancel.Token);
        cancel.CancelAfter(35);
        try { await active; throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }
}
Console.WriteLine("PASS cancel in-flight inference, immediate disposal");
if (network.Attempts != 0) throw new Exception("Unexpected managed network activity.");
Console.WriteLine("PASS no managed DNS, socket or HTTP attempts during replay");

sealed class NetworkAudit : EventListener
{
    public int Attempts;
    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Http" or "System.Net.Sockets" or "System.Net.NameResolution")
            EnableEvents(source, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is "RequestStart" or "ConnectStart" or "ResolutionStart")
            Interlocked.Increment(ref Attempts);
    }
}
