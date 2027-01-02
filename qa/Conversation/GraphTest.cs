using System.Diagnostics;
using System.Text.Json.Nodes;

// Compile this constructor only into the test harness. Production file checks
// and the real user CLI never know about synthetic graphs.
sealed partial class Session
{
    internal Session(OpusTranslator engine, string from)
    {
        translator = engine;
        direction = new(from, "ru");
        selectedProfile = "--opus";
        total = Stopwatch.StartNew();
    }
}

sealed partial class OpusTranslator
{
    internal Action<int>? Inspect;
    partial void InspectSelection(int id) => Inspect?.Invoke(id);
}

static class GraphTest
{
    public static async Task Run(string folder)
    {
        try
        {
            using var bad = new OpusTranslator(Path.Combine(folder, "bad"), 1, "en", true);
            throw new Exception("Accepted wrong heads");
        }
        catch (InvalidDataException e) when (e.Message == OpusCache.Problem) { }
        using (var good = new OpusTranslator(Path.Combine(folder, "bad"), 1, "en"))
            await good.TranslateAsync("test", default);
        foreach (bool kv in new[] { false, true })
        foreach (var profile in new[] { "es", "en", "limit", "empty" })
        {
            string lang = profile == "es" ? "es" : "en";
            var data = new List<Caption>();
            var model = new OpusTranslator(Path.Combine(folder, profile), 1, lang, kv);
            var sequence = new List<int>();
            model.Inspect = sequence.Add;
            using var session = new Session(model, lang) { Updated = data.Add };
            await session.ProcessAsync("test abc", null, default, id: 1);
            if (data.Count != 2 || data[0].TranslationStats != null ||
                data[1].TranslationStats is not { } m || !(m.input_tokens > 1) ||
                m.unknown_tokens != m.input_tokens - 1 || m.tokenization_ms == null ||
                m.encoder_ms == null || !(m.decoder_ms > 0) || m.total_translation_ms < m.decoder_ms)
                throw new Exception("Missing stage measurements");
            if (m.kv_cache_requested != kv || m.kv_cache_actually_used != (kv && profile != "empty") ||
                m.kv_cache_steps != (kv ? m.decoder_iterations - 1 : 0))
                throw new Exception("Cache accounting");
            if (profile == "empty")
            {
                if (m.status != "error" || m.finish_reason != "empty_output" || m.ttft_ms != null ||
                    m.output_tokens != 0 || m.decoder_iterations != 1) throw new Exception("EOS was counted as text");
                continue;
            }
            if (profile == "limit")
            {
                if (m.finish_reason != "length_limit" || m.output_tokens != 128 || m.decoder_iterations != 128)
                    throw new Exception("Limit");
                continue;
            }
            int words = lang == "es" ? 1 : 2;
            if (m.status != "ok" || m.finish_reason != "eos" || m.output_tokens != words ||
                m.decoder_iterations != words+1 || !(m.ttft_ms > 0 && m.ttft_ms <= m.total_translation_ms) ||
                m.generation_tokens_per_second != words * 1000d / m.decoder_ms ||
                data[1].Translation != (lang == "es" ? "TEST" : "TEST TEST")) throw new Exception("Token accounting");
            if (!sequence.SequenceEqual(Enumerable.Repeat(2, words).Append(0)))
                throw new Exception("Unexpected token sequence");
            using var stop = new CancellationTokenSource();
            int chosen = 0;
            model.Inspect = _ => { if (++chosen == 2) stop.Cancel(); };
            try { await model.TranslateAsync("test", stop.Token); throw new Exception("Mid-request cancel"); }
            catch (OperationCanceledException) { }
            model.Inspect = null;
            for (int repeat = 0; repeat < 5; repeat++)
                if (await model.TranslateAsync("test", default) != data[1].Translation)
                    throw new Exception("Stale cache after cancellation");
            var cancel = new MtProbe();
            try { await model.TranslateAsync("test", new CancellationToken(true), cancel); throw new Exception("Cancellation"); }
            catch (OperationCanceledException)
            {
                if (cancel.Finish("cancelled") is not { ttft_ms: null, decoder_iterations: 0 })
                    throw new Exception("Cancelled before first step");
            }
        }

        foreach (string language in new[] { "es", "en" })
            await TokenComparison.Compare(Path.Combine(folder, language), language, ["test", "test abc"]);
        var output = Console.Out;
        var diagnostic = Console.Error;
        var buffer = new StringWriter();
        try
        {
            Console.SetOut(TextWriter.Null);
            Console.SetError(buffer);
            using var cli = new Session(new OpusTranslator(Path.Combine(folder, "en"), 1, "en", true), "en");
            await cli.WarmUpAsync(default);
            await cli.ProcessAsync("secret_marker", null, default);
            await cli.ProcessAsync("test", null, default);
        }
        finally { Console.SetError(diagnostic); Console.SetOut(output); }
        string log = buffer.ToString();
        string[] rows = log.Split('\n');
        var summary = rows.Single(x => x.StartsWith("mt_summary_json="));
        if ((bool?)JsonNode.Parse(summary.Split('=',2)[1])!["translation_settings"]!["kv_cache_actually_used"] != true ||
            rows.Count(x => x.StartsWith("mt_json=")) != 2 || log.Contains("secret_marker") ||
            (int?)JsonNode.Parse(summary.Split('=',2)[1])!["translation_summary"]!["output_tokens"] != 4)
            throw new Exception("Leak or warm-up counted");
        Console.WriteLine("PASS MT synthetic ONNX prefix and KV: clean restarts, 24 slots, shape rejection, pad, EOS, limit, cancellation, CLI privacy and warm-up exclusion");
    }
}
