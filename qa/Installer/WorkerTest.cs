// Test double for the native engine only. Exercise GpuSpeech and its real
// child process failure without a driver or model. Never generate a transcript.
interface IRecognizer : IDisposable
{
    Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token);
}

sealed class WhisperRecognizer : IRecognizer
{
    public static readonly List<(string, string, float[])> Calls = [];
    readonly string file, language;
    public WhisperRecognizer(string file, int threads, string language, bool gpu = false)
    {
        if (gpu) throw new DllNotFoundException();
        this.file = file;
        this.language = language;
    }
    public Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token)
    {
        Calls.Add((file, language, samples));
        return Task.FromResult("");
    }
    public void Dispose() { }
}
