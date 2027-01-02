using Microsoft.ML.OnnxRuntime;

// All active paths have the same length. Parent indexes refer to the PREVIOUS
// active list, never to a child's new rank. A finished path owns no tensors.
sealed class BeamSearch(int width, int start)
{
    public const int Limit = 128;
    internal sealed record Path(long[] Prefix, int Parent, double LogP);
    internal sealed record Result(long[] Prefix, double LogP, double Score, string Stop);
    readonly record struct Choice(int Parent, int Id, double LogP);
    readonly List<Choice> best = new(2 * width + 1);
    public List<Path> Active { get; private set; } = [new([start], 0, 0)];
    Path? winner;
    int finished;

    // Scores exclude the start symbol and include EOS. Prefix includes start but
    // not EOS, so Prefix.Length is exactly the length used in the denominator.
    static double Score(Path p) => p.LogP / p.Prefix.Length;

    public void Expand(int parent, ReadOnlySpan<float> logits)
    {
        double max = double.NegativeInfinity;
        foreach (float x in logits)
        {
            if (float.IsNaN(x) || float.IsPositiveInfinity(x))
                throw new InvalidDataException("Неверные оценки декодера OPUS.");
            if (x > max) max = x;
        }
        if (double.IsNegativeInfinity(max)) return; // entirely masked branch
        double sum = 0;
        foreach (float x in logits) sum += Math.Exp(x - max);
        double logSum = Math.Log(sum);
        // At most width EOS candidates can displace live paths. Stable insertion
        // breaks exact ties by parent rank, then token ID, both visited ascending.
        int capacity = 2 * width;
        for (int id = 0; id < logits.Length; id++)
        {
            if (float.IsNegativeInfinity(logits[id])) continue;
            double value = Active[parent].LogP + ((logits[id] - max) - logSum);
            if (best.Count == capacity && value <= best[^1].LogP) continue;
            int at = best.Count;
            while (at > 0 && value > best[at - 1].LogP) at--;
            best.Insert(at, new(parent, id, value));
            if (best.Count > capacity) best.RemoveAt(capacity);
        }
    }

    public Result? Advance(MtProbe? probe)
    {
        int depth = Active[0].Prefix.Length;
        List<Path> children = new(width);
        for (int rank = 0; rank < best.Count; ++rank)
        {
            var c = best[rank];
            var prefix = Active[c.Parent].Prefix;
            if (c.Id == 0)
            {
                // Only EOS among the first B expansions is competitive.
                if (rank >= width || depth == 1) continue;
                var done = new Path(prefix, c.Parent, c.LogP);
                if (winner == null || Score(done) > Score(winner)) winner = done;
                finished++;
            }
            else if (children.Count < width)
                children.Add(new([.. prefix, c.Id], c.Parent, c.LogP));
        }
        best.Clear();
        Active = children;
        probe?.BeamIteration(children.Count > 0);
        string? stop = finished >= width ? "beam_full" : children.Count == 0 ? "exhausted" :
            depth >= Limit ? "length_limit" : null;
        if (stop == null) return null;
        if (winner == null)
        {
            if (probe != null) probe.Reason = depth >= Limit ? "length_limit" : "empty_output";
            throw new InvalidDataException(depth >= Limit ? "OPUS исчерпал лимит. Сократите фразу." : "Пустой перевод OPUS.");
        }
        return new(winner.Prefix, winner.LogP, Score(winner), stop);
    }
}

sealed partial class OpusTranslator
{
    partial void InspectParent(int depth, int index, int parent);
    string TranslateBeam(RunOptions run, OrtValue mask, OrtValue hidden, int sourceLength,
        CancellationToken token, MtProbe? probe)
    {
        using var cache = past == null ? null : new OpusCache(decoder, past);
        var search = new BeamSearch(Beam, start);
        probe?.StartDecoder();
        while (true)
        {
            for (int i = 0; i < search.Active.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var path = search.Active[i];
                using var prefix = Row(cache == null ? path.Prefix : [path.Prefix[^1]]);
                using var outputs = cache != null ? null : decoder.Run(run,
                    ["input_ids", "encoder_attention_mask", "encoder_hidden_states"],
                    [prefix, mask, hidden], ["logits"]);
                var logits = outputs?.First() ?? cache!.Step(run, prefix, mask, hidden,
                    path.Prefix.Length, sourceLength, pieces.Length, probe, path.Parent);
                probe?.BeamCall();
                InspectParent(path.Prefix.Length, i, path.Parent);
                token.ThrowIfCancellationRequested();
                search.Expand(i, logits.GetTensorDataAsSpan<float>()[^pieces.Length..^1]);
            }
            var winner = search.Advance(probe);
            token.ThrowIfCancellationRequested();
            if (winner == null)
            {
                cache?.Advance();
                continue;
            }
            var result = new System.Text.StringBuilder();
            foreach (long id in winner.Prefix.AsSpan(1))
            {
                InspectSelection((int)id);
                result.Append(pieces[id]);
            }
            InspectSelection(0);
            string translation = result.ToString().Replace('▁', ' ').Trim();
            if (translation.Length == 0)
            {
                if (probe != null) probe.Reason = "empty_output";
                throw new InvalidDataException("Пустой перевод OPUS.");
            }
            probe?.Winner(winner.Prefix.Length - 1, winner.LogP, winner.Score, winner.Stop);
            return translation;
        }
    }
}
