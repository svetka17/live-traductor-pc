using System.Text;
using Whisper.net;

interface IRecognizer : IDisposable
{
    Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token);
}

sealed class WhisperRecognizer : IRecognizer
{
    private readonly WhisperFactory factory;
    private readonly WhisperProcessor processor;

    public WhisperRecognizer(string file, int threads, string language)
    {
        factory = WhisperFactory.FromPath(file, new WhisperFactoryOptions { UseGpu = false });
        processor = factory.CreateBuilder().WithLanguage(language).WithThreads(threads).WithNoContext().Build();
    }

    public async Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token)
    {
        var result = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(samples, token))
        {
            if (string.IsNullOrWhiteSpace(segment.Text)) continue;
            if (result.Length == 0) firstSegment();
            else result.Append(' ');
            result.Append(segment.Text.Trim());
        }
        return result.ToString();
    }

    public void Dispose()
    {
        processor.Dispose();
        factory.Dispose();
    }
}
