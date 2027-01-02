using System.Diagnostics;

// One request, never shared across inputs. No prompt, tokenizer pieces or IDs
// are retained. The warm-up path deliberately passes no probe.
sealed class MtProbe
{
    readonly long start = Stopwatch.GetTimestamp();
    long? decoderStart;
    int? input, unknown, output, iterations;
    double? tokenization, encoder, decoder, firstToken, firstChunk;
    int attempts;
    bool? cacheRequested;
    int? cacheSteps;
    int? width, calls;
    double? logP, score;
    string? searchStop;
    public void Opus(bool requested, int beam = 1) { width = beam; cacheRequested = requested; cacheSteps = 0; }
    public void BeamCall() => calls++;
    public void BeamIteration(bool candidate)
    {
        iterations++;
        if (candidate) firstToken ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    public void Winner(int count, double probability, double normalized, string stop)
    {
        EndDecoder();
        output = count;
        logP = probability;
        score = normalized;
        searchStop = stop;
        Reason = "eos";
    }
    public void CacheStep() => cacheSteps++;
    public string? Reason { get; set; }

    public void Attempt() { attempts++; Reason = null; }

    public void Tokenized(long since, long[] ids)
    {
        tokenization = Stopwatch.GetElapsedTime(since).TotalMilliseconds;
        input = ids.Length; // encoder sees the appended EOS too
        unknown = ids.Count(id => id == 1);
    }

    public void Encoded(long since) => encoder = Stopwatch.GetElapsedTime(since).TotalMilliseconds;

    public void StartDecoder()
    {
        output = iterations = calls = 0;
        decoderStart = Stopwatch.GetTimestamp();
    }

    public void Selected(int id)
    {
        calls++;
        iterations++;
        if (id == 0)
        {
            EndDecoder();
            Reason = "eos";
            return;
        }
        firstToken ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        output++;
    }

    public void EndDecoder()
    {
        if (decoderStart is long t) decoder ??= Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    }

    public void Chunk(string piece)
    {
        if (piece.Length != 0) firstChunk ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public MtMeasurement Finish(string status)
    {
        EndDecoder();
        var total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        string reason = status == "cancelled" ? status :
            status == "error" && Reason == "eos" ? "error" :
            Reason ?? (status == "ok" ? "stream_end" : "error");
        return new(status, reason, input, output, unknown, tokenization, encoder, decoder,
            firstToken, total, decoder > 0 && output > 0 ? output * 1000d / decoder : null,
            iterations, firstChunk, attempts, cacheRequested,
            cacheSteps.HasValue ? cacheSteps > 0 : null, cacheSteps,
            width > 1 ? "beam_search" : width == 1 ? "greedy" : null, width, calls,
            iterations > 0 && status == "ok" ? decoder / iterations : null, logP, score,
            searchStop, width > 1 ? 1d : null);
    }
}

static class MtDiagnostics
{
    public const string Schema = "LiveTraductor/2";
    public static int VocabularySize(string language) => language == "en" ? 62518 : 63430;

    public static object? Settings(string profile, string language, bool only, IEnumerable<string> observations,
        bool kv = false, IEnumerable<MtMeasurement>? metrics = null, int beam = 1)
    {
        if (only) return null;
        bool opus = ModelFiles.IsOpus(profile);
        string[] evidence = observations.Distinct().Order().ToArray();
        return new
        {
            translation_model = opus ? $"opus-mt-{language}-ru-int8" : ModelFiles.Hy,
            inference_engine = opus ? "ONNX Runtime 1.23.2" : "LLamaSharp 1.1.2 / llama.cpp",
            tokenizer = opus ? "SentencePiece source.spm + Marian vocab.json" : "GGUF embedded (llama.cpp)",
            vocabulary_size = opus ? VocabularySize(language) : (int?)null,
            decoding_algorithm = opus && beam > 1 ? "beam_search" : "greedy", beam_size = opus ? beam : (int?)null,
            length_penalty = opus && beam > 1 ? 1d : (double?)null,
            max_decoder_iterations = opus ? 128 : (int?)null,
            kv_cache_requested = opus ? kv : (bool?)null,
            kv_cache_actually_used = opus ? kv ? ObservedCache(metrics) : false : (bool?)null,
            incremental_graph = opus && kv ? ModelFiles.Past : null,
            backend = opus || evidence.Length > 0 && evidence.All(x => x is "cpu" or "cpu_fallback") ? "cpu" : null,
            backend_evidence = evidence
        };
    }

    static bool? ObservedCache(IEnumerable<MtMeasurement>? values)
    {
        var flags = values?.Select(m => m.kv_cache_actually_used).OfType<bool>().ToArray();
        return flags is { Length: > 0 } ? flags.Any(x => x) : null;
    }

    public static long? PeakMiB()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            long peak = process.PeakWorkingSet64;
            return peak > 0 ? peak / 1048576 : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return null; }
    }

    static object Distribution(IEnumerable<double?> values)
    {
        var a = values.OfType<double>().Order().ToArray();
        double? Rank(int percentile) => a.Length == 0 ? null : a[(int)Math.Ceiling(a.Length * (percentile / 100d)) - 1];
        return new { n = a.Length, mean = a.Length == 0 ? (double?)null : a.Average(),
            p50 = Rank(50), p95 = Rank(95), max = Rank(100) };
    }

    public static object Summary(IEnumerable<MtMeasurement> measurements, long? peak)
    {
        var all = measurements.ToArray();
        var valid = all.Where(m => m.status == "ok").ToArray();
        long? Sum(Func<MtMeasurement, int?> select) =>
            valid.Length > 0 && valid.All(m => select(m).HasValue) ? valid.Sum(m => (long)select(m)!.Value) : null;
        return new
        {
            requests = all.Length, successes = valid.Length,
            kv_cache_used_requests = all.Count(m => m.kv_cache_actually_used == true),
            kv_cache_steps = Sum(m => m.kv_cache_steps),
            errors = all.Count(m => m.status == "error"), cancelled = all.Count(m => m.status == "cancelled"),
            input_tokens = Sum(m => m.input_tokens), output_tokens = Sum(m => m.output_tokens),
            unknown_tokens = Sum(m => m.unknown_tokens),
            decoder_iterations = Sum(m => m.decoder_iterations),
            decoder_calls = Sum(m => m.decoder_calls),
            mean_iteration_ms = Distribution(valid.Select(m => m.mean_iteration_ms)),
            total_translation_ms = Distribution(valid.Select(m => (double?)m.total_translation_ms)),
            ttft_ms = Distribution(valid.Select(m => m.ttft_ms)),
            tokenization_ms = Distribution(valid.Select(m => m.tokenization_ms)),
            encoder_ms = Distribution(valid.Select(m => m.encoder_ms)),
            decoder_ms = Distribution(valid.Select(m => m.decoder_ms)),
            generation_tokens_per_second = Distribution(valid.Select(m => m.generation_tokens_per_second)),
            first_chunk_ms = Distribution(valid.Select(m => m.first_chunk_ms)),
            process_peak_mib = peak, peak_scope = "main_process_lifetime_to_snapshot"
        };
    }
}
