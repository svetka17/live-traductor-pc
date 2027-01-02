sealed record Direction(string From, string To)
{
    public static readonly Direction Default = new("es", "ru");
    public Direction Reverse() => new(To, From);
    public static string Name(string code) => code switch
    {
        "es" => "Spanish", "en" => "English", "ru" => "Russian",
        _ => throw new InvalidDataException("Выберите язык es, en или ru.")
    };

    public static Direction Parse(string pair)
    {
        var parts = pair.Split('-');
        if (parts.Length != 2 || parts[0] == parts[1])
            throw new InvalidDataException("Нужны два разных языка, например es-ru.");
        Name(parts[0]);
        Name(parts[1]);
        return new Direction(parts[0], parts[1]);
    }

    public void Validate(bool translate, string profile)
    {
        Name(From);
        if ((profile is "--base-en" or "--tiny-en" || profile.StartsWith("--small-en", StringComparison.Ordinal)) && From != "en")
            throw new InvalidDataException("Модель .en распознаёт только английскую речь.");
        if (!translate) return;
        Name(To);
        if (From == To) throw new InvalidDataException("Выберите разные языки или включите только расшифровку.");
        if ((profile is "--opus" or "--tiny" or "--base-en" or "--tiny-en" or "--small" or "--small-en") && !(From is "es" or "en" && To == "ru"))
            throw new InvalidDataException("OPUS поддерживает ES → RU и EN → RU. Выберите Hy-MT3.");
    }
}

// Identifiers are process-local. Never include a selector, path, or native device name.
sealed record Execution(string Asr, string Mt);
sealed record ClipTrace(long Capture, long Clip, int Epoch, int PauseMs, Execution Engines);

sealed record MtMeasurement(string status, string finish_reason, int? input_tokens, int? output_tokens,
    int? unknown_tokens, double? tokenization_ms, double? encoder_ms, double? decoder_ms, double? ttft_ms,
    double total_translation_ms, double? generation_tokens_per_second, int? decoder_iterations,
    double? first_chunk_ms, int attempts, bool? kv_cache_requested = null,
    bool? kv_cache_actually_used = null, int? kv_cache_steps = null,
    string? decoding_algorithm = null, int? beam_size = null, int? decoder_calls = null,
    double? mean_iteration_ms = null, double? log_probability = null, double? normalized_score = null,
    string? search_stop = null, double? length_penalty = null);

sealed record Caption(string Source, long Id, DateTime Time, string Original, string? Translation,
    bool Final, long LatencyMs, StageTimes? Times = null, bool Transcript = false, long? StartSample = null, long? EndSample = null, string? Boundary = null, ClipTrace? Trace = null, MtMeasurement? TranslationStats = null);

sealed record StageTimes(long Wait, long Queue, long Asr, long? Mt, long? SpeechEnd)
{
    public static StageTimes Measure(long? end, long? queued, long started, long asr)
    {
        static long Ms(long a, long b) => Math.Max(0, (long)System.Diagnostics.Stopwatch.GetElapsedTime(a, b).TotalMilliseconds);
        return new(end.HasValue && queued.HasValue ? Ms(end.Value, queued.Value) : -1,
            queued.HasValue ? Ms(queued.Value, started) : -1, asr, null, end);
    }
}

sealed record DeviceChoice(string Key, string Name, bool Default)
{
    public override string ToString() => Default ? Name + "  ·  по умолчанию" : Name;
}

sealed record CaptureState(string Kind, bool Active, int Level, long Dropped);

readonly record struct GateStats(long Received, long Accepted, long DroppedSamples, long Short,
    long ShortSamples, long Forced, long Weak, long Clips, long Dropped, int Pending, int Buffered, long Padded)
{
    public long Outside => Received + Padded - Accepted - DroppedSamples - ShortSamples - Buffered;
}

sealed record Health(string Kind, GateStats Gate, long Discontinuities, long GapSamples,
    long Empty, long Failures, long Done, long Cancelled, string Backend, long QueueMs, long Capture = 0, int Epoch = 0,
    bool Terminal = false, DateTimeOffset? Started = null, Execution? Engines = null)
{
    public string Summary => $"source={Kind} received={Gate.Received} padded={Gate.Padded} queued_samples={Gate.Accepted} " +
        $"outside={Gate.Outside} short={Gate.Short} short_samples={Gate.ShortSamples} weak={Gate.Weak} " +
        $"dropped={Gate.Dropped} dropped_samples={Gate.DroppedSamples} cuts={Gate.Forced} gaps={Discontinuities} " +
        $"position_gap_samples={GapSamples} no_text={Empty} mt_failed={Failures} done={Done} cancelled={Cancelled}";
}

sealed class PacketCounter
{
    long? next;
    public long Breaks { get; private set; }
    public long Gaps { get; private set; }
    public void Observe(long start, int count, bool discontinuity, bool invalidClock)
    {
        if (invalidClock) { next = null; return; }
        if (next is long previous && discontinuity)
        {
            Breaks++;
            Gaps += Math.Max(0, start - previous);
        }
        next = start + count;
    }
}

sealed record ConversationOptions(string Kind, string Output, string Mic, string Profile, Direction Pair,
    bool Transcribe, bool Hold, bool ShortPause = false, bool SpeechGpu = false, bool Sensitive = false, bool Connected = false, bool Kv = false, int Beam = 1);
