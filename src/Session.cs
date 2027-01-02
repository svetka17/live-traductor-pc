using System.Diagnostics;
using System.Text.Json;

// One serial consumer owns the native contexts for the entire run.
// Only opt-in Hy translation can see the preceding successful source in this capture.
sealed partial class Session : IDisposable
{
    readonly IRecognizer? recognizer;
    ITranslator? translator;
    readonly bool requestedGpu;
    readonly int threads = Math.Clamp(Environment.ProcessorCount - 2, 1, 4);
    static string HyPath => Path.Combine(AppContext.BaseDirectory, "models", ModelFiles.Hy);
    public string SpeechBackend => recognizer is GpuSpeech gpu
        ? gpu.OnCpu ? "ASR CPU (резерв)" : gpu.AdapterReady ? "ASR Vulkan · адаптер найден" : "ASR Vulkan (запрос)" : "ASR CPU";
    public Execution Engines => new(recognizer switch
    {
        null => "off", GpuSpeech { OnCpu: true } => "cpu_fallback",
        GpuSpeech { AdapterReady: true } => "vulkan_adapter_detected",
        GpuSpeech => "vulkan_requested", _ => "cpu"
    }, translator switch
    {
        null => "off", OpusTranslator => "cpu",
        HyTranslator { RequestedVulkan: true } => "vulkan0_requested",
        _ when requestedGpu => "cpu_fallback", _ => "cpu"
    });
    public Func<int>? HistoryEpoch { get; init; }
    public string Backend => SpeechBackend + " · " + TranslationBackend;
    string TranslationBackend => translator switch
    {
        null => "без перевода",
        OpusTranslator { CacheEnabled: true } => "OPUS · CPU · KV включён",
        OpusTranslator => "OPUS · CPU",
        HyTranslator { RequestedVulkan: true } => "Hy · Vulkan0 запрошен",
        _ when requestedGpu => "Hy · CPU (Vulkan недоступен, повторите после перезапуска)",
        _ => "Hy · CPU"
    };
    readonly Stopwatch total;
    readonly Direction direction;
    readonly string selectedProfile;
    readonly List<MtMeasurement> cliMeasurements = [];
    public Action<Caption>? Updated { get; init; }
    int count;
    public bool Connected { get; init; }
    Lecture lecture = new();
    // Clearing history can race an in-flight translation. Replace the context
    // object so its completion cannot repopulate the next request.
    public void ResetContext() => Interlocked.Exchange(ref lecture, new Lecture());

    public bool Sensitive { get; init; }
    public Func<bool>? Quicker { get; init; }
    public Action<Health>? Report { get; init; }
    public long Empty, Failures, Done;

    public Session(bool audio, bool translate, string profile, Stopwatch clock, Direction? languages = null, bool speechGpu = false, bool kv = false, int beam = 1)
    {
        if (beam != 1 && (!translate || !ModelFiles.IsOpus(profile) || beam is not (2 or 4)))
            throw new InvalidDataException("Beam Search доступен только для перевода OPUS с шириной 2 или 4.");
        selectedProfile = profile;
        direction = languages ?? Direction.Default;
        direction.Validate(translate, profile);
        total = clock;
        requestedGpu = profile.EndsWith("-vulkan", StringComparison.Ordinal) ||
            profile.EndsWith("-auto", StringComparison.Ordinal) && OperatingSystem.IsWindows()
            && File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));
        var root = Path.Combine(AppContext.BaseDirectory, "models");
        ModelFiles.Check(root, profile, audio, translate, direction.From, kv);

        var load = Stopwatch.StartNew();
        var asr = Path.Combine(root, ModelFiles.SpeechModel(profile));
        if (audio) recognizer = speechGpu ? new GpuSpeech(asr, threads, direction.From)
            : new WhisperRecognizer(asr, threads, direction.From);
        long asrLoad = load.ElapsedMilliseconds;
        try
        {
            if (translate)
                translator = ModelFiles.IsOpus(profile)
                    ? new OpusTranslator(Path.Combine(root, ModelFiles.OpusFolder(direction.From)), threads, direction.From, kv, beam)
                    : new HyTranslator(HyPath, threads, requestedGpu, direction);
        }
        catch { recognizer?.Dispose(); throw; }
        Console.Error.WriteLine($"profile={profile} source_lang={direction.From} target_lang={direction.To} cpu_threads={threads} asr_load_ms={asrLoad} mt_load_ms={load.ElapsedMilliseconds - asrLoad}");
    }

    public async Task WarmUpAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        // Await both tasks even on failure so neither native context is disposed in use.
        async Task<long> WarmAsr()
        {
            if (recognizer == null) return 0;
            await recognizer.RecognizeAsync(new float[16000], () => { }, token);
            return clock.ElapsedMilliseconds;
        }
        async Task<long> WarmMt()
        {
            token.ThrowIfCancellationRequested();
            if (translator == null) return 0;
            var timer = Stopwatch.StartNew();
            string sample = direction.From switch { "ru" => "Спасибо.", "en" => "Thanks.", _ => "Gracias." };
            try { await translator.TranslateAsync(sample, token); }
            catch (Exception ex) when (translator is HyTranslator { RequestedVulkan: true } &&
                ex is not (OutOfMemoryException or OperationCanceledException) && !token.IsCancellationRequested)
            {
                translator.Dispose();
                translator = null;
                Console.Error.WriteLine("vulkan_warm_failed=1 fallback=CPU");
                translator = new HyTranslator(HyPath, threads, false, direction);
                await translator.TranslateAsync(sample, token);
            }
            return timer.ElapsedMilliseconds;
        }
        var asr = WarmAsr();
        if (Environment.ProcessorCount < 4) await asr;
        var durations = await Task.WhenAll(asr, WarmMt());
        Console.Error.WriteLine($"ready=1 asr_warm_ms={durations[0]} mt_warm_ms={durations[1]} warm_total_ms={clock.ElapsedMilliseconds}");
    }

    public async Task ProcessAsync(string? input, float[]? samples, CancellationToken token,
        string source = "file", long? speechEnd = null, long? id = null, long? queuedAt = null, Utterance? clip = null)
    {
        int i = ++count;
        var context = Volatile.Read(ref lecture);
        // A clip already waiting in the queue before Clear must not seed new context.
        if (clip is { } old && old.Epoch != (HistoryEpoch?.Invoke() ?? 0)) context = new Lecture();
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
            ResetContext();
            Interlocked.Increment(ref Empty);
            Console.Error.WriteLine($"source={source} id={id ?? i} run={i} no_speech=1 asr_ms={asr}");
            return;
        }
        token.ThrowIfCancellationRequested();
        var time = DateTime.Now;
        if (speechEnd.HasValue) time = time.AddMilliseconds(-Age());
        var stages = StageTimes.Measure(speechEnd, queuedAt, started, asr);
        var caption = new Caption(source, id ?? i, time, text, null, translator == null, Age(), stages, Transcript: translator == null,
            StartSample: clip?.Start, EndSample: clip?.End, Boundary: clip?.Reason,
            Trace: clip is { } c ? new ClipTrace(c.Capture, c.Id, c.Epoch, c.PauseMs, Engines) : null);
        Updated?.Invoke(caption);
        if (Updated == null)
        {
            if (id.HasValue) Console.WriteLine($"[{time:HH:mm:ss} {source} #{id}]");
            Console.WriteLine($"{direction.From.ToUpperInvariant()}  {text}");
        }
        var mtStart = timer.ElapsedMilliseconds;
        MtMeasurement? stats = null;
        void Emit(MtMeasurement value)
        {
            cliMeasurements.Add(value);
            Console.Error.WriteLine("mt_json=" + JsonSerializer.Serialize(new
            {
                schema = MtDiagnostics.Schema, run = i, segment = id ?? i,
                source_lang = direction.From, target_lang = direction.To,
                mt_backend = Engines.Mt, translation_metrics = value
            }));
        }
        if (translator != null)
        {
            string translated;
            var probe = new MtProbe();
            try
            {
                string sourceText = Connected && translator is HyTranslator ? Lecture.ForTranslation(text) : text;
                if (Connected && translator is HyTranslator hy)
                {
                    var prior = context.Previous(clip, speechEnd);
                    translated = await hy.TranslateCurrent(sourceText, prior.Source, prior.Result, token, probe);
                    context.Remember(sourceText, translated, clip, speechEnd);
                }
                else translated = await translator.TranslateAsync(sourceText, token, probe);
                token.ThrowIfCancellationRequested();
            }
            catch (Exception ex)
            {
                bool cancelled = ex is OperationCanceledException;
                var partial = probe.Finish(cancelled ? "cancelled" : "error");
                if (Updated == null) Emit(partial);
                if (Updated != null && id.HasValue)
                    Updated(caption with { Final = true, LatencyMs = Age(), TranslationStats = partial,
                        Times = stages with { Mt = timer.ElapsedMilliseconds - mtStart } });
                if (ex is not InvalidDataException || !id.HasValue || Updated == null) throw;
                ResetContext();
                Interlocked.Increment(ref Failures);
                Console.Error.WriteLine($"source={source} id={id} mt_failed=1");
                return;
            }
            stats = probe.Finish("ok");
            Updated?.Invoke(caption with { Translation = translated, Final = true, LatencyMs = Age(), TranslationStats = stats,
                Times = stages with { Mt = timer.ElapsedMilliseconds - mtStart } });
            if (Updated == null) Console.WriteLine($"{direction.To.ToUpperInvariant()}  {translated}");
        }
        Interlocked.Increment(ref Done);
        var elapsed = timer.ElapsedMilliseconds;
        var finalAge = Age();
        if (Updated == null && stats != null) Emit(stats);
        using var process = Process.GetCurrentProcess();
        Console.Error.WriteLine($"run={i} first_segment_ms={first} asr_ms={asr} mt_ms={elapsed - mtStart} " +
            $"elapsed_ms={elapsed} total_ms={total.ElapsedMilliseconds} peak_mib={process.PeakWorkingSet64 / 1048576} " +
            $"source={source} id={id ?? i} wait_ms={stages.Wait} queue_ms={stages.Queue} start_age_ms={age} final_age_ms={finalAge}");
    }

    public void Dispose()
    {
        try { translator?.Dispose(); }
        finally { recognizer?.Dispose(); }
        if (cliMeasurements.Count != 0)
        {
            var settings = MtDiagnostics.Settings(selectedProfile, direction.From, false, [Engines.Mt],
                translator is OpusTranslator { CacheEnabled: true }, cliMeasurements, (translator as OpusTranslator)?.Beam ?? 1);
            var metrics = MtDiagnostics.Summary(cliMeasurements, MtDiagnostics.PeakMiB());
            Console.Error.WriteLine("mt_summary_json=" + JsonSerializer.Serialize(new
                { schema = MtDiagnostics.Schema, translation_settings = settings, translation_summary = metrics }));
        }
    }
}
