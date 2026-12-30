using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

interface IRecognizer : IDisposable
{
    Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token);
}

sealed class WhisperRecognizer : IRecognizer
{
    private readonly WhisperFactory factory;
    private readonly WhisperProcessor processor;

    public WhisperRecognizer(string file, int threads, string language, bool gpu = false)
    {
        // Open via .NET so the native file API never has to encode a Windows path.
        if (!gpu) RuntimeOptions.ForcedRuntimeLibrary = RuntimeLibrary.Cpu;
        var stream = File.OpenRead(file);
        try { factory = WhisperFactory.FromStream(stream, new WhisperFactoryOptions { UseGpu = gpu }, leaveOpen: false); }
        catch { stream.Dispose(); throw; }
        try { processor = factory.CreateBuilder().WithLanguage(language).WithThreads(threads).WithNoContext().Build(); }
        catch { factory.Dispose(); throw; }
    }

    public async Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token)
    {
        var result = new StringBuilder();
        // ProcessAsync's iterator can finish cancellation before its native worker.
        // Await the worker itself before allowing the session to free the context.
        await processor.ProcessWithUtf8HandlerAsync(samples, segment =>
        {
            var text = Encoding.UTF8.GetString(segment.TextUtf8).Trim();
            if (text.Length == 0) return;
            if (result.Length == 0) firstSegment();
            else result.Append(' ');
            result.Append(text);
        }, token);
        return result.ToString();
    }

    public void Dispose()
    {
        try { processor.Dispose(); }
        finally { factory.Dispose(); }
    }
}
