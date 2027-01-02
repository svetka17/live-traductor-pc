using LiveTraductor.Desktop;
using System.Text;
using System.Text.Json.Nodes;

static void Check(bool ok, string what)
{
    if (!ok) throw new Exception(what);
    Console.WriteLine("PASS TXT " + what);
}
static JsonNode[] Lines(TestJournal.Report r) =>
    r.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(x => JsonNode.Parse(x)!).ToArray();
static JsonNode[] Of(TestJournal.Report r, string type) =>
    Lines(r).Where(x => (string?)x["type"] == type).ToArray();

var es = new ConversationOptions("replay", @"C:\Users\fixture_secret\private.wav", "device_secret",
    "--small", Direction.Default, false, false, SpeechGpu: true, Sensitive: true);
var book = new TestJournal();
var gpu = new Execution("vulkan_adapter_detected", "cpu");
var cpu = new Execution("cpu_fallback", "cpu");
var stamp = DateTimeOffset.Now;
var times = new StageTimes(-1, 862, 211, null, null);
var row = new Caption("replay", 1, stamp.LocalDateTime, "No borres la copia.\r\nWord2Vec \"x\"",
    null, false, -1, times, false, 320, 32320, "limit", new ClipTrace(1, 1, 0, 440, gpu));
var stats = new Health("replay", new GateStats(40000,32000,0,0,0,1,320,1,0,0,0,0),
    0, 0, 0, 0, 1, 0, "device_secret", 0, 1, 0, true, stamp, gpu);
book.Begin(1, es, true);
book.Accept(row);
var exporting = book.SnapshotAsync();
var final = row with { Final = true, Translation = "Не удаляй копию.", Times = times with { Mt = 320 } };
book.Accept(final);
book.Update(stats);
book.End("completed");
var running = await exporting;
var wav = await book.SnapshotAsync();
var pair = Of(wav,"pair").Single();
Check((string?)Of(running,"pair").Single()["state"] == "pending" &&
    (string?)pair["original"] == row.Original && (int?)pair["mt_ms"] == 320 &&
    (string?)pair["missing_terms"]![0] == "Word2Vec", "atomic draft and final, escaped text and warning");
Check(pair["total_ms"] == null && pair["queue_ms"] == null && pair["wait_ms"] == null &&
    (int?)pair["offline_queue_ms"] == 862 && (int?)pair["pause_ms"] == 440 &&
    (int?)Of(wav,"session").Single()["initial_pause_ms"] == 440 &&
    (double?)Of(wav,"summary").Single()["duration_s"] == 2.5, "offline timing never becomes live lag");
Check(wav.FileName.EndsWith("_ES-RU_Small-OPUS_GPUreq.txt") && !wav.Text.Contains("secret") &&
    !wav.Text.Contains("private.wav") && !wav.Text.Contains("Users") && wav.Text.Contains("Не удаляй") &&
    (string?)Of(wav,"session")[0]["asr_file"] == ModelFiles.Small &&
    DateTimeOffset.Parse((string)Of(wav,"session")[0]["started"]!) >= stamp, "privacy and versioned session");
var tmp = Directory.CreateTempSubdirectory("Тест отчёта ");
try
{
    string path = Path.Combine(tmp.FullName, wav.FileName);
    await wav.SaveAsync(path);
    Check(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(wav.Text)), "UTF-8, Unicode path");
}
finally { tmp.Delete(true); }

var en = es with { Kind = "loopback", Pair = Direction.Parse("en-ru"), Profile = "--small-en" };
var line = final with { Source = "loopback", Original = "Test", Translation = "Тест",
    Times = new StageTimes(442, 7, 210, 321, null), LatencyMs = 991, Trace = new ClipTrace(2,1,0,440,gpu) };
book.Begin(2,en,false);
book.Accept(line, new ViewFlags(true,false,true,false,false));
book.Accept(line with { Id = 2, Translation = null, Trace = new ClipTrace(2,2,0,320,cpu) }, new ViewFlags(true,true,true,false,true));
book.Update(stats with { Kind = "loopback", Capture = 2, Failures = 1, Empty = 1, Engines = cpu,
    Gate = stats.Gate with { Clips = 4, Dropped = 1 }, Discontinuities = 1 });
book.End("paused");
book.Begin(2,en,true);
book.Accept(line with { Id = 3, Final = false, Translation = null, Trace = new ClipTrace(3,1,0,320,cpu) });
book.End("stopped");
var multi = (await book.SnapshotAsync());
var sessions = Of(multi,"session");
var rows = Of(multi,"pair");
var changes = Of(multi,"applied");
Check(multi.FileName.EndsWith("_MultiSession.txt") && sessions.Length == 3 &&
    (string?)sessions[1]["asr_file"] == ModelFiles.SmallEn && (string?)sessions[1]["state"] == "paused" &&
    (int?)sessions[2]["cycle"] == 2 && (string?)sessions[2]["reason"] == "resume" &&
    (string?)rows[3]["state"] == "cancelled", "multiple tests, pause, resume and stop");
Check((int?)rows[1]["total_ms"] == 991 && (int?)rows[1]["pause_ms"] == 440 &&
    (int?)changes[2]["pause_ms"] == 320 && (string?)changes[2]["asr_backend"] == "cpu_fallback" &&
    (string?)rows[2]["state"] == "mt_error" && (long?)Of(multi,"summary")[1]["dropped"] == 1,
    "effective pause, fallback, MT failure and counters");

Check((bool?)changes[1]["view"]!["original"] == false && (bool?)changes[2]["view"]!["original"] == true,
    "display changes apply to the next observed result only");
var dialog = es with { Kind = "dialog", Profile = "--small-hy-auto", Hold = true, Connected = true };
book.Begin(3, dialog, false);
book.Accept(line with { Trace = new ClipTrace(4,1,0,440,new("cpu","vulkan0_requested")) });
foreach (int c in new[] {5,6})
{
    book.Accept(line with { Source = "mic", Id = c, Trace = new ClipTrace(c,1,0,440,new("cpu","cpu_fallback")) });
    book.Update(stats with { Kind = "mic", Capture = c });
}
var dual = (await book.SnapshotAsync());
var mic = Of(dual,"source").Last();
Check((string?)mic["from"] == "ru" && (string?)mic["to"] == "es" &&
    (bool?)Of(dual,"session").Last()["context_hy"] == true &&
    (int?)Of(dual,"summary").Last()["done"] == 2 && (int?)Of(dual,"summary").Last()["captures"] == 2,
    "reverse direction and two independent push-to-talk captures");
book.Clear(false);
book.Accept(line);
book.Update(stats);
book.Accept(line with { Original = "Nuevo", Trace = new ClipTrace(4,3,book.Epoch,440,cpu) });
var reset = (await book.SnapshotAsync());
Check(!reset.Text.Contains("Word2Vec") && Of(reset,"pair").Length == 1 &&
    (string?)Of(reset,"session").Single()["reason"] == "after_clear" &&
    Of(reset,"counters").Length == 0 && Of(reset,"summary")[0]["duration_s"] == null,
    "clear rejects old clips, settings and cumulative counters");
book.End("error", "IOException");
Check((string?)Of((await book.SnapshotAsync()),"session").Single()["failure"] == "IOException","failure without message");
book.Clear(false);
Check(!book.HasData, "inactive clear erases all sessions");
book.Begin(4,en with { Transcribe = true },false);
book.Accept(line with { Translation = null, Transcript = true, Trace = new ClipTrace(7,1,book.Epoch,440,new("cpu","off")) });
book.End("paused");
book.StopPaused();
var only = (await book.SnapshotAsync());
Check((string?)Of(only,"pair")[0]["state"] == "transcript" && Of(only,"source")[0]["to"] == null &&
    (string?)Of(only,"session")[0]["state"] == "stopped_after_pause", "transcript only and stop while paused");

var baseline = new TestJournal();
var m = new MtMeasurement("ok", "eos", 7, 3, 1, 1, 2, 6, 4, 10, 500, 4, null, 1);
baseline.Begin(1, es, false);
baseline.Accept(row);
var frozen = baseline.SnapshotAsync();
baseline.Accept(final with { TranslationStats = m });
baseline.End("paused");
baseline.Begin(1, es, false);
for (int i=2; i<=20; i++) baseline.Accept(final with { Id = i, TranslationStats = m with { total_translation_ms = i*10 } });
baseline.Accept(row with { Id = 21 });
baseline.FinishPending(row with { Id = 21, Final = true, TranslationStats = m with { status = "cancelled", finish_reason = "cancelled" } });
baseline.Accept(final with { Id = 22, Translation = null, TranslationStats = m with { status = "error", finish_reason = "length_limit" } });
baseline.End("stopped");
baseline.Begin(2, en, false);
baseline.Accept(line with { TranslationStats = m });
baseline.End("completed");
baseline.Begin(3, dialog, false);
var hy = new MtProbe();
hy.Attempt();
hy.Chunk("");
hy.Chunk("тест");
hy.Attempt();
baseline.Accept(line with { TranslationStats = hy.Finish("ok"), Trace = new ClipTrace(4,1,0,440,new("cpu","vulkan0_requested")) });
baseline.End("completed");
var report = await baseline.SnapshotAsync();
var headers = Of(report,"session").Select(x => x["translation_settings"]!).ToArray();
var summaries = Of(report,"session_summary");
var combined = summaries[0]["translation_summary"]!;
var d = combined["total_translation_ms"]!;
Check((string?)Lines(report)[0]["schema"] == "LiveTraductor/2" &&
    (int?)headers[0]["vocabulary_size"] == 63430 && (int?)headers[2]["vocabulary_size"] == 62518 &&
    (int?)headers[0]["beam_size"] == 1 && (bool?)headers[0]["kv_cache_requested"] == false &&
    (bool?)headers[0]["kv_cache_actually_used"] == false && (string?)headers[0]["backend"] == "cpu",
    "greedy baseline ES/EN model settings and no KV");
Check((int?)d["n"] == 20 && (int?)d["mean"] == 105 && (int?)d["p50"] == 100 &&
    (int?)d["p95"] == 190 && (int?)d["max"] == 200 && (int?)combined["input_tokens"] == 140 &&
    (int?)combined["output_tokens"] == 60 && (int?)combined["unknown_tokens"] == 20 &&
    (int?)combined["errors"] == 1 && (int?)combined["cancelled"] == 1 &&
    (string?)Of(report,"pair")[20]["state"] == "cancelled", "MT per-session sums and nearest rank across resume");
var hyTotals = summaries[2]["translation_summary"]!;
Check(headers[3]["kv_cache_actually_used"] == null && headers[3]["backend"] == null &&
    hyTotals["input_tokens"] == null && hyTotals["ttft_ms"]!["mean"] == null &&
    (int?)hyTotals["first_chunk_ms"]!["n"] == 1 && Of(only,"session")[0]["translation_settings"] == null &&
    Of(only,"pair")[0]["translation_metrics"] == null, "MT unknown Hy values, chunk vs TTFT, ASR only");
Check(Of(await frozen,"pair")[0]["translation_metrics"] == null &&
    (int?)Of(report,"pair")[0]["translation_metrics"]!["decoder_iterations"] == 4,
    "MT snapshot never gains late metrics");
baseline.Clear(false);
baseline.Begin(4, es, false);
baseline.Accept(row);
baseline.Clear(false);
baseline.FinishPending(final with { TranslationStats = m });
Check(Of(await baseline.SnapshotAsync(),"pair").Length == 0,"MT clear rejects late stop metadata");

var cache = new TestJournal();
cache.Begin(1, es, false);
cache.Accept(final with { TranslationStats = m with { kv_cache_requested = false, kv_cache_actually_used = false, kv_cache_steps = 0 } });
cache.End("completed");
cache.Begin(2, es with { Kv = true }, false);
cache.Accept(row);
var pending = cache.SnapshotAsync();
cache.Accept(final with { TranslationStats = m with { kv_cache_requested = true, kv_cache_actually_used = true, kv_cache_steps = 3 } });
cache.End("completed");
var saved = await cache.SnapshotAsync();
Check(Of(await pending,"session")[1]["translation_settings"]!["kv_cache_actually_used"] == null &&
    (bool?)Of(saved,"session")[0]["translation_settings"]!["kv_cache_requested"] == false &&
    (bool?)Of(saved,"session")[1]["translation_settings"]!["kv_cache_actually_used"] == true &&
    (int?)Of(saved,"pair")[1]["translation_metrics"]!["kv_cache_steps"] == 3 &&
    (int?)Of(saved,"session_summary")[1]["translation_summary"]!["kv_cache_used_requests"] == 1,
    "KV baseline and requested, pending vs observed, no cross-session overwrite");
