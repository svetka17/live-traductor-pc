using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using System.Text;

interface ITranslator : IDisposable
{
    Task<string> TranslateAsync(string text, CancellationToken token);
}

sealed class HyTranslator : ITranslator
{
    private readonly LLamaWeights weights;
    private readonly StatelessExecutor executor;

    static readonly object nativeLock = new();
    static bool configured, vulkanLoader;
    public bool RequestedVulkan { get; }
    readonly Direction direction;

    public HyTranslator(string file, int threads, bool vulkan, Direction languages)
    {
        direction = languages;
        // The native loader becomes immutable after its first call in the process.
        lock (nativeLock)
        {
            if (!configured)
            {
                NativeLibraryConfig.All.WithCuda(false).WithVulkan(vulkan).WithAutoFallback(true).WithLogCallback((_, _) => { });
                vulkanLoader = vulkan;
                configured = true;
            }
        }
        if (vulkan && vulkanLoader)
        {
            try
            {
                (weights, executor) = Load(true);
                RequestedVulkan = true;
                Console.Error.WriteLine("mt_requested=Vulkan0");
                return;
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                Console.Error.WriteLine("vulkan_unavailable=1 fallback=CPU");
            }
        }
        (weights, executor) = Load(false);
        Console.Error.WriteLine("mt_requested=CPU");
        // In LLamaSharp 1.1.2 LoadFromFile uses ANSI on Windows. The splits API
        // explicitly passes UTF-8 to llama.cpp, including for a single GGUF.
        (LLamaWeights, StatelessExecutor) Load(bool gpu)
        {
            var options = new ModelParams(file)
            {
                ContextSize = 2048, GpuLayerCount = gpu ? 32 : 0, Threads = threads, BatchThreads = threads
            };
            if (gpu) options.Devices = ["Vulkan0"];
            var model = LLamaWeights.LoadFromSplits(options, [file]);
            try { return (model, new StatelessExecutor(model, options) { ApplyTemplate = false }); }
            catch { model.Dispose(); throw; }
        }
    }

    public Task<string> TranslateAsync(string text, CancellationToken token) => Infer(text, null, token);

    public async Task<string> TranslateCurrent(string text, string? previous, string? lastResult, CancellationToken token)
    {
        if (previous != null && lastResult != null && previous != text)
        {
            try
            {
                var result = await Infer(text, previous, token);
                if (!result.Contains("[Source Text]", StringComparison.OrdinalIgnoreCase) &&
                    !result.Contains("[Background Information]", StringComparison.OrdinalIgnoreCase) &&
                    !result.Contains(lastResult.TrimEnd('.', '!', '?'), StringComparison.OrdinalIgnoreCase))
                    return result;
            }
            catch (InvalidDataException) { }
            token.ThrowIfCancellationRequested();
            Console.Error.WriteLine("context_retry=1");
        }
        return await TranslateAsync(text, token);
    }

    async Task<string> Infer(string text, string? background, CancellationToken token)
    {
        // One turn of this GGUF's tokenizer.chat_template. This GGUF sets add_bos_token=false.
        if (text.Length > 400 || text.Contains("<｜"))
            throw new InvalidDataException("Сократите фразу до 400 символов и исключите служебные маркеры.");
        var target = Direction.Name(direction.To);
        var prompt = $"<｜hy_begin▁of▁sentence｜><｜hy_User｜>Translate the following text into {target}. " +
            "Note that you should only output the translated result without any additional explanation:\n\n" +
            text + "<｜hy_Assistant｜>";
        if (background != null)
        {
            // Hy-MT3 model card, Structured Data 2. Background is never part of
            // the current caption and never shared between audio sources.
            prompt = $"<｜hy_begin▁of▁sentence｜><｜hy_User｜>[Background Information]\n{background}\n\n" +
                $"Please translate the following text into {target}, taking the provided background information into consideration. " +
                "Translate only [Source Text]. Do not repeat the background or add facts or explanations.\n\n" +
                $"[Source Text]\n{text}<｜hy_Assistant｜>";
        }
        using var sampler = new GreedySamplingPipeline();
        var options = new InferenceParams { MaxTokens = 256, SamplingPipeline = sampler };
        var output = new StringBuilder();
        int count = 0;
        await foreach (var piece in executor.InferAsync(prompt, options, token))
        {
            if (++count >= options.MaxTokens)
                throw new InvalidDataException("Превышен лимит перевода. Сократите фразу.");
            output.Append(piece);
        }
        var result = output.ToString().Trim();
        if (result.Length == 0) throw new InvalidDataException("Модель вернула пустой перевод.");
        return result;
    }

    public void Dispose() => weights.Dispose();
}
