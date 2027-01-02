using Microsoft.ML.OnnxRuntime;

// Split Marian decoder. One instance of this state per translation, never per session.
// The session owns the graphs. This object owns the two live generations of OrtValues.
// Batch 1 per path. Siblings borrow the same read-only parent, never each other's outputs.
sealed class OpusCache(InferenceSession first, InferenceSession next) : IDisposable
{
    static readonly string[] Self = Names("decoder"), Cross = Names("encoder");
    static readonly string[] All = [.. Self, .. Cross];
    static readonly string[] InitialOutputs = ["logits", .. All.Select(n => "present." + n)];
    static readonly string[] NextOutputs = ["logits", .. Self.Select(n => "present." + n)];
    static string[] Names(string side) => Enumerable.Range(0, 6)
        .SelectMany(i => new[] { $"{i}.{side}.key", $"{i}.{side}.value" }).ToArray();

    const string Ids = "input_ids", Mask = "encoder_attention_mask", Hidden = "encoder_hidden_states";
    internal const string Problem = "Несовместимый граф KV OPUS. Проверьте комплект через «Модели» или отключите KV Cache.";
    readonly bool needsHidden = next.InputMetadata.ContainsKey(Hidden);
    IDisposableReadOnlyCollection<OrtValue>? initial;
    List<IDisposableReadOnlyCollection<OrtValue>> parents = new(4), pending = new(4);

    static void Release(List<IDisposableReadOnlyCollection<OrtValue>> results)
    {
        foreach (var result in results) result.Dispose();
        results.Clear();
    }

    public void Advance()
    {
        // All children have finished reading the previous depth. Each output
        // collection has exactly one owner regardless of rank or fan-out.
        Release(parents);
        (parents, pending) = (pending, parents);
    }

    public static void Validate(InferenceSession first, InferenceSession next, int vocabulary)
    {
        static void Check(IReadOnlyDictionary<string, NodeMetadata> map, string name, Type type, params int[] dims)
        {
            if (!map.TryGetValue(name, out var node) || !node.IsTensor || node.ElementType != type ||
                node.Dimensions.Length != dims.Length ||
                node.Dimensions.Where((d,i) => d >= 0 && dims[i] > 0 && d != dims[i]).Any())
                throw new InvalidDataException(Problem);
        }
        foreach (var graph in new[] { first, next })
        {
            Check(graph.InputMetadata, Ids, typeof(long), 1, 1);
            Check(graph.InputMetadata, Mask, typeof(long), 1, -1);
            if (graph == first || graph.InputMetadata.ContainsKey(Hidden))
                Check(graph.InputMetadata, Hidden, typeof(float), 1, -1, 512);
            Check(graph.OutputMetadata, "logits", typeof(float), 1, 1, vocabulary);
        }
        if (first.InputMetadata.Count != 3 || next.InputMetadata.Count !=
            2 + All.Length + (next.InputMetadata.ContainsKey(Hidden) ? 1 : 0))
            throw new InvalidDataException(Problem);
        foreach (var name in All)
        {
            Check(first.OutputMetadata, "present." + name, typeof(float), 1, 8, -1, 64);
            Check(next.InputMetadata, "past_key_values." + name, typeof(float), 1, 8, -1, 64);
        }
        foreach (var name in Self)
            Check(next.OutputMetadata, "present." + name, typeof(float), 1, 8, -1, 64);
    }

    // Borrowed result is valid until the next step or disposal. No tensor copies.
    public OrtValue Step(RunOptions run, OrtValue id, OrtValue mask, OrtValue hidden,
        int length, int sourceLength, int vocabulary, MtProbe? probe, int parent = 0)
    {
        bool prefill = initial == null;
        var names = new List<string> { Ids, Mask };
        var values = new List<OrtValue> { id, mask };
        if (prefill || needsHidden) { names.Add(Hidden); values.Add(hidden); }
        if (!prefill)
        {
            names.AddRange(All.Select(n => "past_key_values." + n));
            values.AddRange((length == 2 ? initial! : parents[parent]).Skip(1).Take(Self.Length));
            values.AddRange(initial!.Skip(1 + Self.Length));
        }
        var result = (prefill ? first : next).Run(run, names, values, prefill ? InitialOutputs : NextOutputs);
        try
        {
            int i = 0;
            foreach (var value in result)
            {
                var shape = value.GetTensorTypeAndShape().Shape;
                if (i == 0 ? !shape.SequenceEqual(new long[] { 1, 1, vocabulary }) :
                    !shape.SequenceEqual(new long[] { 1, 8, i <= Self.Length ? length : sourceLength, 64 }))
                    throw new InvalidDataException(Problem);
                i++;
            }
        }
        catch { result.Dispose(); throw; }
        if (prefill) initial = result;
        else
        {
            pending.Add(result);
            probe?.CacheStep();
        }
        return result.First();
    }

    public void Dispose()
    {
        Release(pending);
        Release(parents);
        initial?.Dispose();
    }
}
