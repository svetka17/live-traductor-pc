using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LiveTraductor.Desktop;

// UI thread owns all writes. Workers only read Epoch at speech onset.
// Never keep ConversationOptions (it contains device IDs and a file path).
sealed record ViewFlags(bool overlay, bool original, bool history, bool click_through, bool pinned);

sealed class TestJournal
{
    public const string Warning = "TXT содержит оригиналы и переводы всех тестов в истории. Делитесь только тестовыми материалами или с согласия участников. Проверьте, нет ли в тексте личных данных и секретов.";
    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly string Build = typeof(TestJournal).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    int epoch;
    public int Epoch => Volatile.Read(ref epoch);
    readonly List<Cycle> cycles = [];
    Cycle? active;
    public bool HasData => cycles.Count != 0;

    sealed record Settings(string Kind, Direction Pair, string Profile, bool Only, bool Hold,
        bool Gpu, bool Sensitive, bool Context, bool Kv)
    {
        public string Speech => ModelFiles.SpeechModel(Profile);
        public string Asr => Speech switch
        {
            ModelFiles.Base => "Base", ModelFiles.BaseEn => "Base.en",
            ModelFiles.Small => "Small", ModelFiles.SmallEn => "Small.en",
            ModelFiles.Tiny => "Tiny", ModelFiles.TinyEn => "Tiny.en", _ => "unknown"
        };
        public string Mt => Only ? "off" : ModelFiles.IsOpus(Profile) ? "OPUS" : "Hy-MT3";
        public string MtRequest => Only ? "off" : Profile.EndsWith("-auto", StringComparison.Ordinal) ? "auto"
            : Profile.EndsWith("-vulkan", StringComparison.Ordinal) ? "vulkan0" : "cpu";
    }

    sealed class Cycle(int session, int number, Settings settings, string reason, bool shortPause)
    {
        public readonly int Session = session, Number = number;
        public readonly Settings Config = settings;
        public readonly DateTimeOffset Start = DateTimeOffset.Now;
        public readonly string Reason = reason;
        public readonly int InitialPause = settings.Kind != "replay" && shortPause ? 320 : 440;
        public Dictionary<long, Caption> Rows = [];
        public Dictionary<long, Health> Stats = [];
        public Dictionary<long, ViewFlags> Views = [];
        public Dictionary<long, long> FirstText = [];
        public DateTimeOffset? End;
        public string State = "running";
        public string? Failure;
        public long? PeakMiB;

        public Cycle Freeze()
        {
            var copy = (Cycle)MemberwiseClone();
            // All values are immutable. Only the collections can change after clicking Save.
            if (End == null) copy.PeakMiB = MtDiagnostics.PeakMiB();
            copy.Rows = new(Rows);
            copy.Stats = new(Stats);
            copy.Views = new(Views);
            copy.FirstText = new(FirstText);
            return copy;
        }
    }

    public void Begin(int id, ConversationOptions options, bool quick)
    {
        var c = new Settings(options.Kind, options.Pair, options.Profile, options.Transcribe,
            options.Kind == "dialog" && options.Hold, options.SpeechGpu, options.Sensitive,
            options.Connected && !options.Transcribe && !ModelFiles.IsOpus(options.Profile),
            options.Kv && !options.Transcribe && ModelFiles.IsOpus(options.Profile));
        int n = cycles.LastOrDefault() is { } prior && prior.Session == id ? prior.Number + 1 : 1;
        active = new Cycle(id, n, c, n == 1 ? "start" : "resume", quick);
        cycles.Add(active);
    }

    public void Clear(bool quick)
    {
        Interlocked.Increment(ref epoch);
        cycles.Clear();
        if (active is { } prior)
        {
            active = new Cycle(prior.Session, 1, prior.Config, "after_clear", quick);
            cycles.Add(active);
        }
    }

    public void Accept(Caption line, ViewFlags? view = null)
    {
        if (active != null && (line.Trace == null || line.Trace.Epoch == Epoch))
        {
            active.FirstText.TryAdd(line.Id, line.LatencyMs);
            if (view != null) active.Views[line.Id] = view;
            active.Rows[line.Id] = line;
        }
    }

    // Stop suppresses late UI changes. Attach diagnostics only to an existing
    // draft, never recreate a row removed by Clear or open another caption.
    public void FinishPending(Caption line)
    {
        if (line.TranslationStats != null && active != null &&
            active.Rows.TryGetValue(line.Id, out var prior) && !prior.Final &&
            prior.Trace == line.Trace && prior.Source == line.Source)
            Accept(line);
    }

    public void Update(Health h)
    {
        if (active != null && h.Epoch == Epoch) active.Stats[h.Capture] = h;
    }

    public void End(string state, string? failure = null)
    {
        if (active == null) return;
        active.State = state;
        active.Failure = failure;
        active.End = DateTimeOffset.Now;
        active.PeakMiB = MtDiagnostics.PeakMiB();
        active = null;
    }

    public void StopPaused()
    {
        if (cycles.LastOrDefault() is { State: "paused" } c) c.State = "stopped_after_pause";
    }

    public sealed record Report(string FileName, string Text)
    {
        public Task SaveAsync(string path) => File.WriteAllTextAsync(path, Text, new UTF8Encoding(false));
    }

    // Freeze the exact rows and counters on the UI thread. The save dialog
    // pumps messages and can receive more results before the user picks a path.
    public Task<Report> SnapshotAsync()
    {
        if (cycles.Count == 0) throw new InvalidOperationException();
        DateTimeOffset now = DateTimeOffset.Now;
        var snapshot = cycles.Select(c => c.Freeze()).ToArray();
        return Task.Run(() => Render(snapshot, now));
    }

    static Report Render(Cycle[] cycles, DateTimeOffset now)
    {
        var first = cycles[0];
        var cfg = first.Config;
        var pair = cfg.Pair.From + (cfg.Only ? "" : "-" + cfg.Pair.To);
        string suffix = cycles[^1].Session != first.Session ? "MultiSession"
            : $"{pair.ToUpperInvariant()}_{cfg.Asr}-{cfg.Mt}_{(cfg.Gpu ? "GPUreq" : "CPU")}";
        string name = FormattableString.Invariant($"LiveTraductor_{first.Start:yyyyMMdd_HHmmss}_{suffix}.txt");
        var output = new StringBuilder();
        void Write(object entry) => output.Append(JsonSerializer.Serialize(entry, Json)).Append("\r\n");
        long? peak = MtDiagnostics.PeakMiB();
        Write(new { type = "report", schema = MtDiagnostics.Schema, saved_at = now, build = Build,
            notice = Warning, sample_hz = 16000, end_exclusive = true,
            live_latency = "От последнего активного кадра до получения результата окном, включая паузу и очередь",
            wav_timing = "Пакетная обработка файла. offline_queue_ms не является задержкой живой речи",
            os_version = Environment.OSVersion.Version.ToString(), arch = RuntimeInformation.ProcessArchitecture.ToString(),
            logical_cpus = Environment.ProcessorCount, process_peak_mib = peak });
        foreach (var group in cycles.GroupBy(c => c.Session))
        {
            foreach (var c in group) Describe(c, Write);
            var last = group.Last();
            var data = group.SelectMany(c => c.Rows.Values).Select(r => r.TranslationStats).OfType<MtMeasurement>();
            Write(new { type = "session_summary", session = group.Key, cycles = group.Count(),
                state = last.State, cycle_failures = group.Count(c => c.Failure != null),
                translation_summary = last.Config.Only ? null : MtDiagnostics.Summary(data, last.PeakMiB) });
        }
        return new Report(name, output.ToString());
    }

    static long? Ms(long? duration) => duration >= 0 ? duration : null;

    static void Describe(Cycle c, Action<object> write)
    {
        int session = c.Session, cycle = c.Number;
        var p = c.Config;
        bool file = p.Kind == "replay";
        var evidence = c.Stats.Values.Select(h => h.Engines?.Mt)
            .Concat(c.Rows.Values.Select(r => r.Trace?.Engines.Mt)).OfType<string>();
        write(new { type = "session", session, cycle, reason = c.Reason, started = c.Start, ended = c.End,
            state = c.State, failure = c.Failure, build = Build, mode = p.Kind,
            translation_settings = MtDiagnostics.Settings(p.Profile, p.Pair.From, p.Only, evidence, p.Kv,
                c.Rows.Values.Select(r => r.TranslationStats).OfType<MtMeasurement>()),
            profile = p.Profile, asr = p.Asr, asr_file = p.Speech, mt = p.Mt,
            asr_request = p.Gpu ? "vulkan" : "cpu", mt_request = p.MtRequest,
            context_hy = p.Context, quiet = p.Sensitive, rms = p.Sensitive ? .0015 : .008,
            min_speech_ms = p.Sensitive ? 80 : 120, initial_pause_ms = c.InitialPause,
            valley_after_ms = 3500, valley_pause_ms = 160, limit_ms = 6000, push_to_talk = p.Hold });
        string[] sources = p.Kind == "dialog" ? ["loopback", "mic"] : [p.Kind];
        foreach (string source in sources)
        {
            var direction = source == "mic" && p.Kind == "dialog" ? p.Pair.Reverse() : p.Pair;
            string? mtModel = p.Only ? null : p.Mt == "OPUS" ? $"opus-mt-{direction.From}-ru-int8" : ModelFiles.Hy;
            write(new { type = "source", session, cycle, source, from = direction.From,
                to = p.Only ? null : direction.To, mt_model = mtModel, timing = file ? "offline" : "live" });
            var rows = c.Rows.Values.Where(r => r.Source == source).ToArray();
            var stats = c.Stats.Values.Where(h => h.Kind == source).ToArray();
            var groups = rows.ToLookup(r => r.Trace?.Capture ?? 0);
            int pause = c.InitialPause;
            Execution? last = null;
            ViewFlags? lastView = null;
            foreach (long capture in stats.Select(h => h.Capture).Union(groups.Select(g => g.Key)).Order())
            {
                c.Stats.TryGetValue(capture, out var h);
                write(new { type = "capture", session, cycle, source, capture, started = h?.Started });
                foreach (var row in groups[capture])
                {
                    var trace = row.Trace;
                    c.Views.TryGetValue(row.Id, out var view);
                    if (trace != null && (trace.PauseMs != pause || trace.Engines != last || view != lastView))
                    {
                        write(new { type = "applied", session, cycle, source, capture, first_id = row.Id, view,
                            pause_ms = trace.PauseMs, asr_backend = trace.Engines.Asr, mt_backend = trace.Engines.Mt });
                        pause = trace.PauseMs;
                        last = trace.Engines;
                        lastView = view;
                    }
                    var t = row.Times;
                    string state = row.TranslationStats?.status == "cancelled" ? "cancelled" : !row.Final ? c.State switch
                    {
                        "running" => "pending", "error" => "interrupted", _ => "cancelled"
                    } : row.Transcript ? "transcript" : row.Translation == null ? "mt_error" : "done";
                    write(new { type = "pair", session, cycle, source, capture, id = row.Id, clip = trace?.Clip,
                        time = new DateTimeOffset(row.Time), start_sample = row.StartSample, end_sample = row.EndSample,
                        start_s = row.StartSample / 16000d, end_s = row.EndSample / 16000d, boundary = row.Boundary,
                        state, pause_ms = trace?.PauseMs, asr_backend = trace?.Engines.Asr, mt_backend = trace?.Engines.Mt,
                        wait_ms = file ? null : Ms(t?.Wait), queue_ms = file ? null : Ms(t?.Queue),
                        offline_queue_ms = file ? Ms(t?.Queue) : null, asr_ms = Ms(t?.Asr), mt_ms = Ms(t?.Mt),
                        first_text_ms = file ? null : Ms(c.FirstText[row.Id]),
                        total_ms = !file && row.Final ? Ms(row.LatencyMs) : null,
                        translation_metrics = row.TranslationStats,
                        original = row.Original, translation = row.Translation,
                        missing_terms = row.Translation == null ? [] : Lecture.Missing(row.Original, row.Translation) });
                }
                if (h == null) continue; // ongoing capture straddles Clear, do not re-emit old totals
                var g = h.Gate;
                write(new { type = "counters", session, cycle, source, capture, terminal = h.Terminal,
                    asr_backend = h.Engines?.Asr, mt_backend = h.Engines?.Mt, duration_s = g.Received / 16000d,
                    received = g.Received, accepted = g.Accepted, outside = g.Outside, weak = g.Weak, padded = g.Padded,
                    buffered = g.Buffered, clips = g.Clips, done = h.Done, dropped = g.Dropped, dropped_samples = g.DroppedSamples,
                    too_short = g.Short, short_samples = g.ShortSamples, cuts = g.Forced, empty = h.Empty,
                    mt_failed = h.Failures, cancelled = h.Cancelled, breaks = h.Discontinuities, gap_samples = h.GapSamples,
                    pending = g.Pending, last_live_queue_ms = file || h.Terminal ? (long?)null : h.QueueMs });
            }
            bool scoped = c.Reason == "after_clear" || stats.Length == 0;
            write(new { type = "summary", session, cycle, source, captures = stats.Length,
                translation_summary = p.Only ? null : MtDiagnostics.Summary(
                    rows.Select(r => r.TranslationStats).OfType<MtMeasurement>(), c.PeakMiB),
                cards = rows.Length, completed_cards = rows.Count(r => r.Final && (r.Transcript || r.Translation != null)),
                complete = !scoped && c.End.HasValue && stats.All(h => h.Terminal),
                scope = scoped ? "cards_only" : "capture_snapshots",
                duration_s = scoped ? (double?)null : stats.Sum(h => h.Gate.Received) / 16000d,
                done = scoped ? (long?)null : stats.Sum(h => h.Done),
                dropped = scoped ? (long?)null : stats.Sum(h => h.Gate.Dropped),
                cuts = scoped ? (long?)null : stats.Sum(h => h.Gate.Forced),
                empty = scoped ? (long?)null : stats.Sum(h => h.Empty),
                mt_failed = scoped ? (long?)null : stats.Sum(h => h.Failures),
                cancelled = scoped ? (long?)null : stats.Sum(h => h.Cancelled),
                pending = scoped ? (int?)null : stats.Sum(h => h.Gate.Pending) });
        }
    }
}
