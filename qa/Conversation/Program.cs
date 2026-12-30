if (args.Length != 1) throw new ArgumentException("Expected synthetic greeting WAV.");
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
