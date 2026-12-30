sealed record Direction(string From, string To)
{
    public static readonly Direction Default = new("es", "ru");
    public Direction Reverse() => new(To, From);
    public static string Name(string code) => code switch
    {
        "es" => "Spanish", "en" => "English", "ru" => "Russian",
        _ => throw new InvalidDataException("Выберите язык es, en или ru.")
    };

    public static Direction Parse(string pair)
    {
        var parts = pair.Split('-');
        if (parts.Length != 2 || parts[0] == parts[1])
            throw new InvalidDataException("Нужны два разных языка, например es-ru.");
        Name(parts[0]);
        Name(parts[1]);
        return new Direction(parts[0], parts[1]);
    }

    public void Validate(bool translate, string profile)
    {
        Name(From);
        if (!translate) return;
        Name(To);
        if (From == To) throw new InvalidDataException("Выберите разные языки или включите только расшифровку.");
        if ((profile is "--opus" or "--tiny") && !(From is "es" or "en" && To == "ru"))
            throw new InvalidDataException("OPUS поддерживает ES → RU и EN → RU. Выберите Hy-MT3.");
    }
}

sealed record Caption(string Source, long Id, DateTime Time, string Original, string? Translation,
    bool Final, long LatencyMs, StageTimes? Times = null, bool Transcript = false);

sealed record StageTimes(long Wait, long Queue, long Asr, long? Mt, long? SpeechEnd)
{
    public static StageTimes Measure(long? end, long? queued, long started, long asr)
    {
        static long Ms(long a, long b) => Math.Max(0, (long)System.Diagnostics.Stopwatch.GetElapsedTime(a, b).TotalMilliseconds);
        return new(end.HasValue && queued.HasValue ? Ms(end.Value, queued.Value) : -1,
            queued.HasValue ? Ms(queued.Value, started) : -1, asr, null, end);
    }
}

sealed record DeviceChoice(string Key, string Name, bool Default)
{
    public override string ToString() => Default ? Name + "  ·  по умолчанию" : Name;
}

sealed record CaptureState(string Kind, bool Active, int Level, long Dropped);
