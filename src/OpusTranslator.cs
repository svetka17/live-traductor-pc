using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;
using System.Text;
using System.Text.Json;

// Only for the pinned Marian ES -> RU export. SentencePiece's local IDs differ
// from Marian's joint ES/RU vocabulary. Map the pieces before running the encoder.
sealed class OpusTranslator : ITranslator
{
    const int Start = 63429;
    readonly InferenceSession encoder;
    readonly InferenceSession decoder;
    readonly SentencePieceTokenizer tokenizer;
    readonly Dictionary<string, int> vocab;
    readonly string[] pieces = new string[Start + 1];

    public OpusTranslator(string folder, int threads)
    {
        string FilePath(string name)
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) throw new InvalidDataException($"Добавьте models/opus/{name}.");
            return path;
        }

        using var spm = File.OpenRead(FilePath("source.spm"));
        tokenizer = SentencePieceTokenizer.Create(spm, false, false);
        vocab = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllBytes(FilePath("vocab.json")))!;
        foreach (var (piece, id) in vocab) pieces[id] = piece;
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1 };
        encoder = new InferenceSession(FilePath("encoder_model_quantized.onnx"), options);
        try { decoder = new InferenceSession(FilePath("decoder_model_quantized.onnx"), options); }
        catch { encoder.Dispose(); throw; }
    }

    static OrtValue Row(long[] values) => OrtValue.CreateTensorValueFromMemory(values, [1, values.Length]);

    public Task<string> TranslateAsync(string text, CancellationToken token)
    {
        if (text.Length > 400) throw new InvalidDataException("Сократите исходную фразу.");
        var ids = tokenizer.EncodeToTokens(text.Normalize(NormalizationForm.FormKC), out _)
            .Select(t => (long)vocab.GetValueOrDefault(t.Value, 1)).Append(0L).ToArray();
        if (ids.Length > 256) throw new InvalidDataException("Сократите исходную фразу.");
        using var input = Row(ids);
        using var mask = Row(Enumerable.Repeat(1L, ids.Length).ToArray());
        using var run = new RunOptions();
        using var hidden = encoder.Run(run, ["input_ids", "attention_mask"], [input, mask], ["last_hidden_state"]);
        var generated = new List<long> { Start };
        var result = new StringBuilder();
        while (generated.Count <= 128)
        {
            token.ThrowIfCancellationRequested();
            using var prefix = Row(generated.ToArray());
            using var outputs = decoder.Run(run, ["input_ids", "encoder_attention_mask", "encoder_hidden_states"],
                [prefix, mask, hidden.First()], ["logits"]);
            // Last position only, exclude the pad token.
            var scores = outputs.First().GetTensorDataAsSpan<float>()[^pieces.Length..^1];
            int best = 0;
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] > scores[best]) best = i;
            if (best == 0)
            {
                var translation = result.ToString().Replace('▁', ' ').Trim();
                if (translation.Length == 0) throw new InvalidDataException("Пустой перевод OPUS.");
                return Task.FromResult(translation);
            }
            generated.Add(best);
            result.Append(pieces[best]);
        }
        throw new InvalidDataException("OPUS исчерпал лимит. Сократите фразу.");
    }

    public void Dispose()
    {
        decoder.Dispose();
        encoder.Dispose();
    }
}
