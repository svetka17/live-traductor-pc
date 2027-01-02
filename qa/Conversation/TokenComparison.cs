using System.Text;

// Developer-only differential check. Never serialize token IDs or the source.
// Time and peak must be measured separately by baseline.py, one process per mode.
static class TokenComparison
{
    public static async Task Run(string models, string lang)
    {
        if (lang is not ("es" or "en")) throw new ArgumentException("Expected es or en");
        ModelFiles.Check(models, "--opus", false, true, lang, true);
        Console.InputEncoding = new UTF8Encoding(false);
        var lines = new List<string>();
        while (Console.ReadLine() is { Length: > 0 } line) lines.Add(line);
        if (lines.Count == 0) throw new InvalidDataException("No inputs");
        await Compare(Path.Combine(models, ModelFiles.OpusFolder(lang)), lang, lines);
    }

    internal static async Task Compare(string folder, string lang, IEnumerable<string> lines)
    {
        var threads = Math.Clamp(Environment.ProcessorCount - 2, 1, 4);
        using var full = new OpusTranslator(folder, threads, lang);
        using var kv = new OpusTranslator(folder, threads, lang, true);
        var a = new List<int>();
        var b = new List<int>();
        full.Inspect = a.Add;
        kv.Inspect = b.Add;
        int i = 0;
        foreach (string text in lines)
        {
            ++i;
            a.Clear();
            b.Clear();
            var reference = await full.TranslateAsync(text, default);
            var candidate = await kv.TranslateAsync(text, default);
            int shared = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
            Console.WriteLine($"sample={i} identical_ids={a.SequenceEqual(b)} common_prefix={shared} identical_text={reference == candidate}");
            if (!a.SequenceEqual(b) || reference != candidate) Environment.ExitCode = 1;
        }
    }
}
