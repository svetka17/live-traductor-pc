using System.Text.RegularExpressions;

// One source and one capture cycle. Only keep a successful, bounded previous
// original. Context is a hint for Hy, never concatenated to a caption.
sealed class Lecture
{
    string? original, translation;
    long? id, end;
    long? speechEnd;

    public void Clear()
    {
        original = translation = null;
        id = end = speechEnd = null;
    }

    public (string? Source, string? Result) Previous(Utterance? clip, long? now)
    {
        if (clip is { } part)
        {
            bool idle = speechEnd is long prior && now is long current &&
                System.Diagnostics.Stopwatch.GetElapsedTime(prior, current).TotalSeconds >
                3 + part.Audio.Length / 16000.0;
            if (id + 1 != part.Id || part.Start - end > 3 * 16000 || idle) Clear();
        }
        return (original, translation);
    }

    public void Remember(string input, string output, Utterance? clip, long? now)
    {
        Clear();
        if (input.Length > 200 || input.Contains("<｜") || input.Contains("[Source Text]")) return;
        original = input;
        translation = output;
        id = clip?.Id;
        end = clip?.End;
        speechEnd = now;
    }

    public static bool Echo(string result, string last) =>
        result.Contains("[Source Text]", StringComparison.OrdinalIgnoreCase) ||
        result.Contains("[Background Information]", StringComparison.OrdinalIgnoreCase) ||
        result.Contains(last.TrimEnd('.', '!', '?'), StringComparison.OrdinalIgnoreCase);

    // Only match complete, already spoken names, never infer a product from
    // a similar sound. The history retains the literal Whisper transcript.
    static readonly (string Name, Regex Pattern)[] Terms =
        new (string Name, string Form)[] {
            ("OpenText Content Server", @"Open\s*Text\s+Content\s+Server"),
            ("SQL Server", @"S\s*Q\s*L\s+Server"),
            ("Word2Vec", @"Word2Vec"), ("Terraform", @"Terraform"), ("Cloudflare", @"Cloudflare"),
            ("WebReports", @"WebReports"), ("Oracle", "Oracle"), ("Python", "Python"),
            ("SAP", "(?-i:SAP)"), ("C#", "C#"), (".NET", @"\.NET")
        }.Select(t => (t.Name, new Regex(@"(?<![\w.])" + t.Form + @"(?!\w)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))).ToArray();

    public static string ForTranslation(string text)
    {
        foreach (var (name, pattern) in Terms) text = pattern.Replace(text, name);
        return text;
    }

    public static string[] Missing(string text, string translated) =>
        Terms.Where(t => t.Pattern.IsMatch(text) && !t.Pattern.IsMatch(translated))
            .Select(t => t.Name).ToArray();
}
