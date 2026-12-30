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

    public HyTranslator(string file, int threads)
    {
        NativeLibraryConfig.All.WithCuda(false).WithLogCallback((_, _) => { });
        var options = new ModelParams(file)
        {
            ContextSize = 2048, GpuLayerCount = 0, Threads = threads, BatchThreads = threads
        };
        weights = LLamaWeights.LoadFromFile(options);
        executor = new StatelessExecutor(weights, options) { ApplyTemplate = false };
    }

    public async Task<string> TranslateAsync(string text, CancellationToken token)
    {
        // One turn of this GGUF's tokenizer.chat_template. This GGUF sets add_bos_token=false.
        if (text.Length > 400 || text.Contains("<｜"))
            throw new InvalidDataException("Сократите фразу до 400 символов и исключите служебные маркеры.");
        var prompt = "<｜hy_begin▁of▁sentence｜><｜hy_User｜>Translate the following text into Russian. " +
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
