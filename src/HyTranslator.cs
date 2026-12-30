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
    static bool configured;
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
                configured = true;
            }
        }
        var options = new ModelParams(file)
        {
            ContextSize = 2048, GpuLayerCount = vulkan ? 32 : 0, Threads = threads, BatchThreads = threads
        };
        // In LLamaSharp 1.1.2 LoadFromFile uses ANSI on Windows. The splits API
        // explicitly passes UTF-8 to llama.cpp, including for a single GGUF.
        try
        {
            if (vulkan) options.Devices = ["Vulkan0"];
            weights = LLamaWeights.LoadFromSplits(options, [file]);
            Console.Error.WriteLine(vulkan ? "mt_requested=Vulkan0" : "mt_requested=CPU");
        }
        catch (Exception ex) when (vulkan && ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("vulkan_unavailable=1 fallback=CPU");
            options.Devices = [];
            options.GpuLayerCount = 0;
            weights = LLamaWeights.LoadFromSplits(options, [file]);
        }
        try { executor = new StatelessExecutor(weights, options) { ApplyTemplate = false }; }
        catch { weights.Dispose(); throw; }
    }

    public async Task<string> TranslateAsync(string text, CancellationToken token)
    {
        // One turn of this GGUF's tokenizer.chat_template. This GGUF sets add_bos_token=false.
        if (text.Length > 400 || text.Contains("<｜"))
            throw new InvalidDataException("Сократите фразу до 400 символов и исключите служебные маркеры.");
        var target = Direction.Name(direction.To);
        var prompt = $"<｜hy_begin▁of▁sentence｜><｜hy_User｜>Translate the following text into {target}. " +
            "Note that you should only output the translated result without any additional explanation:\n\n" +
            text + "<｜hy_Assistant｜>";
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
