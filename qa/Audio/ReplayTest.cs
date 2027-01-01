// Run the actual WAV reader, gate, queue and reports without any inference.
sealed class Session
{
    public long Done, Samples;
    public long Empty = 0, Failures = 0;
    public bool Sensitive => true;
    public Func<int>? HistoryEpoch { get; init; }
    public Execution Engines => new("test", "test");
    public Func<bool>? Quicker => null;
    public string SpeechBackend => "test";
    public List<Health> Updates { get; } = [];
    public Action<Health> Report => Updates.Add;
    public Task WarmUpAsync(CancellationToken token) => Task.CompletedTask;
    public void ResetContext() { }
    long previous;
    public async Task ProcessAsync(string? input, float[] audio, CancellationToken token, string kind,
        long? end, long id, long queued, Utterance clip)
    {
        if (clip.Start < previous || clip.End - clip.Start != audio.Length || audio.Length > 96000 ||
            id != Done + 1 || kind != "replay") throw new Exception("Invalid replay boundary");
        previous = clip.End;
        Console.WriteLine($"peak={audio.Max(Math.Abs):F4} id={id} end={previous/16000.0:F2}");
        Samples += audio.Length;
        await Task.Delay(10, token);
        Done++;
    }
}

static class WasapiInput
{
    public static Task RunAsync(string kind, string selector, int seconds, CancellationToken token,
        Action<byte[], int> push, Action tick, Action<bool, int> meter, PacketCounter counter)
        => throw new NotSupportedException();
}
