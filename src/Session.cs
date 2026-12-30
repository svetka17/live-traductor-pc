using System.Diagnostics;

// One serial consumer owns the native contexts for the entire run.
// Keep weights warm but never feed a previous utterance into the next prompt.
sealed class Session : IDisposable
{
    readonly IRecognizer? recognizer;
    readonly ITranslator? translator;
    readonly Stopwatch total;
    readonly Direction direction;
    public Action<Caption>? Updated { get; init; }
    int count;

    public Session(bool audio, bool translate, string profile, Stopwatch clock, Direction? languages = null)
    {
        direction = languages ?? Direction.Default;
        direction.Validate(translate, profile);
        total = clock;
        int threads = Math.Clamp(Environment.ProcessorCount - 2, 1, 4);
        var root = Path.Combine(AppContext.BaseDirectory, "models");
        ModelFiles.Check(root, profile, audio, translate, direction.From);

        var load = Stopwatch.StartNew();
        var asr = profile == "--tiny" ? ModelFiles.Tiny : ModelFiles.Base;
        if (audio) recognizer = new WhisperRecognizer(Path.Combine(root, asr), threads, direction.From);
        long asrLoad = load.ElapsedMilliseconds;
        try
        {
            if (translate)
                translator = profile is "--opus" or "--tiny"
                    ? new OpusTranslator(Path.Combine(root, ModelFiles.OpusFolder(direction.From)), threads, direction.From)
                    : new HyTranslator(Path.Combine(root, ModelFiles.Hy), threads, profile == "--vulkan", direction);
        }
        catch { recognizer?.Dispose(); throw; }
        Console.Error.WriteLine($"profile={profile} cpu_threads={threads} asr_load_ms={asrLoad} mt_load_ms={load.ElapsedMilliseconds - asrLoad}");
    }

    public async Task WarmUpAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        if (recognizer != null) await recognizer.RecognizeAsync(new float[16000], () => { }, token);
        var asrMs = clock.ElapsedMilliseconds;
        token.ThrowIfCancellationRequested();
        if (translator != null) await translator.TranslateAsync(direction.From switch { "ru" => "Спасибо.", "en" => "Thanks.", _ => "Gracias." }, token);
        Console.Error.WriteLine($"ready=1 asr_warm_ms={asrMs} mt_warm_ms={clock.ElapsedMilliseconds - asrMs}");
    }

    public async Task ProcessAsync(string? input, float[]? samples, CancellationToken token,
        string source = "file", long? speechEnd = null, long? id = null, long? queuedAt = null)
    {
        int i = ++count;
        long Age() => speechEnd.HasValue ? (long)Stopwatch.GetElapsedTime(speechEnd.Value).TotalMilliseconds : -1;
        var started = Stopwatch.GetTimestamp();
        var age = Age();
        var timer = Stopwatch.StartNew();
        long first = -1;
        string text = input ?? await recognizer!.RecognizeAsync(samples!,
            () => first = timer.ElapsedMilliseconds, token);
        long asr = timer.ElapsedMilliseconds;
        if (text.Length == 0)
        {
            Console.Error.WriteLine($"run={i} no_speech=1 asr_ms={asr}");
            return;
        }
        token.ThrowIfCancellationRequested();
        var time = DateTime.Now;
        if (speechEnd.HasValue) time = time.AddMilliseconds(-Age());
        var stages = StageTimes.Measure(speechEnd, queuedAt, started, asr);
        var caption = new Caption(source, id ?? i, time, text, null, translator == null, Age(), stages);
        Updated?.Invoke(caption);
        if (Updated == null)
        {
            if (id.HasValue) Console.WriteLine($"[{time:HH:mm:ss} {source} #{id}]");
            Console.WriteLine($"{direction.From.ToUpperInvariant()}  {text}");
        }
        var mtStart = timer.ElapsedMilliseconds;
        if (translator != null)
        {
            var translated = await translator.TranslateAsync(text, token);
            token.ThrowIfCancellationRequested();
            Updated?.Invoke(caption with { Translation = translated, Final = true, LatencyMs = Age(),
                Times = stages with { Mt = timer.ElapsedMilliseconds - mtStart } });
            if (Updated == null) Console.WriteLine($"{direction.To.ToUpperInvariant()}  {translated}");
        }
        var elapsed = timer.ElapsedMilliseconds;
        var finalAge = Age();
        using var process = Process.GetCurrentProcess();
        Console.Error.WriteLine($"run={i} first_segment_ms={first} asr_ms={asr} mt_ms={elapsed - mtStart} " +
            $"elapsed_ms={elapsed} total_ms={total.ElapsedMilliseconds} peak_mib={process.PeakWorkingSet64 / 1048576} " +
            $"source={source} id={id ?? i} wait_ms={stages.Wait} queue_ms={stages.Queue} start_age_ms={age} final_age_ms={finalAge}");
    }

    public void Dispose()
    {
        try { translator?.Dispose(); }
        finally { recognizer?.Dispose(); }
    }
}
