using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;
using System.Text;
using System.Text.Json;

// Only for the pinned Marian ES/EN -> RU exports. SentencePiece's local IDs differ
// from Marian's joint bilingual vocabulary. Map the pieces before running the encoder.
sealed partial class OpusTranslator : ITranslator
{
    // Compiled away in the application. QA compares exact tokens in memory.
    partial void InspectSelection(int id);
    readonly int start;
    readonly InferenceSession encoder;
    readonly InferenceSession decoder;
    readonly InferenceSession? past;
    public int Beam { get; }
    public bool CacheEnabled => past != null;
    readonly SentencePieceTokenizer tokenizer;
    readonly Dictionary<string, int> vocab;
    readonly string[] pieces;

    public OpusTranslator(string folder, int threads, string language, bool kv = false, int beam = 1)
    {
        Beam = beam is 1 or 2 or 4 ? beam : throw new InvalidDataException("Ширина поиска OPUS должна быть 1, 2 или 4.");
        string FilePath(string name)
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) throw new InvalidDataException($"Добавьте models/{Path.GetFileName(folder)}/{name}.");
            return path;
        }

        using var spm = File.OpenRead(FilePath("source.spm"));
        tokenizer = SentencePieceTokenizer.Create(spm, false, false);
        vocab = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllBytes(FilePath("vocab.json")))!;
        start = MtDiagnostics.VocabularySize(language) - 1;
        if (vocab.Count != start + 1 || vocab.GetValueOrDefault("<pad>") != start ||
            vocab.GetValueOrDefault("<unk>") != 1 || vocab.GetValueOrDefault("</s>", -1) != 0)
            throw new InvalidDataException("Неверный словарь OPUS. Проверьте профиль и SHA-256.");
        pieces = new string[start + 1];
        foreach (var (piece, id) in vocab) pieces[id] = piece;
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1 };
        encoder = new InferenceSession(FilePath("encoder_model_quantized.onnx"), options);
        try { decoder = new InferenceSession(FilePath("decoder_model_quantized.onnx"), options); }
        catch { encoder.Dispose(); throw; }
        if (!kv) return;
        try
        {
            past = new InferenceSession(FilePath(ModelFiles.Past), options);
            OpusCache.Validate(decoder, past, pieces.Length);
        }
        catch (Exception e)
        {
            Dispose();
            if (e is OnnxRuntimeException) throw new InvalidDataException(OpusCache.Problem);
            throw;
        }
    }

    static OrtValue Row(long[] values) => OrtValue.CreateTensorValueFromMemory(values, [1, values.Length]);

    public Task<string> TranslateAsync(string text, CancellationToken token, MtProbe? probe = null)
    {
        probe?.Attempt();
        probe?.Opus(CacheEnabled, Beam);
        if (text.Length > 400) throw new InvalidDataException("Сократите исходную фразу.");
        long tokenizeAt = Stopwatch.GetTimestamp();
        var ids = tokenizer.EncodeToTokens(text.Normalize(NormalizationForm.FormKC), out _)
            .Select(t => (long)vocab.GetValueOrDefault(t.Value, 1)).Append(0L).ToArray();
        probe?.Tokenized(tokenizeAt, ids);
        if (ids.Length > 256) throw new InvalidDataException("Сократите исходную фразу.");
        using var input = Row(ids);
        using var mask = Row(Enumerable.Repeat(1L, ids.Length).ToArray());
        using var run = new RunOptions();
        long encoderAt = Stopwatch.GetTimestamp();
        using var hidden = encoder.Run(run, ["input_ids", "attention_mask"], [input, mask], ["last_hidden_state"]);
        probe?.Encoded(encoderAt);
        if (Beam > 1) return Task.FromResult(TranslateBeam(run, mask, hidden.First(), ids.Length, token, probe));
        var generated = new List<long> { start };
        var result = new StringBuilder();
        using var cache = past == null ? null : new OpusCache(decoder, past);
        probe?.StartDecoder();
        while (generated.Count <= 128)
        {
            token.ThrowIfCancellationRequested();
            using var prefix = Row(cache == null ? generated.ToArray() : [generated[^1]]);
            using var outputs = cache != null ? null : decoder.Run(run, ["input_ids", "encoder_attention_mask", "encoder_hidden_states"],
                [prefix, mask, hidden.First()], ["logits"]);
            // Last position only, exclude the pad token.
            var logits = outputs?.First() ?? cache!.Step(run, prefix, mask, hidden.First(),
                generated.Count, ids.Length, pieces.Length, probe);
            var scores = logits.GetTensorDataAsSpan<float>()[^pieces.Length..^1];
            int best = 0;
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] > scores[best]) best = i;
            probe?.Selected(best);
            InspectSelection(best);
            token.ThrowIfCancellationRequested();
            if (best == 0)
            {
                var translation = result.ToString().Replace('▁', ' ').Trim();
                if (translation.Length == 0)
                {
                    if (probe != null) probe.Reason = "empty_output";
                    throw new InvalidDataException("Пустой перевод OPUS.");
                }
                return Task.FromResult(translation);
            }
            cache?.Advance();
            generated.Add(best);
            result.Append(pieces[best]);
        }
        if (probe != null) probe.Reason = "length_limit";
        throw new InvalidDataException("OPUS исчерпал лимит. Сократите фразу.");
    }

    public void Dispose()
    {
        past?.Dispose();
        decoder.Dispose();
        encoder.Dispose();
    }
}
