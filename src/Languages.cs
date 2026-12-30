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
        if ((profile is "--opus" or "--tiny") && this != Default)
            throw new InvalidDataException("OPUS работает только с ES → RU. Выберите Hy-MT3.");
    }
}

sealed record Caption(string Source, long Id, DateTime Time, string Original, string? Translation,
    bool Final, long LatencyMs);

sealed record DeviceChoice(string Key, string Name, bool Default)
{
    public override string ToString() => Default ? Name + "  ·  по умолчанию" : Name;
}

sealed record CaptureState(string Kind, bool Active, int Level, long Dropped);
