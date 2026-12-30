// Fast preflight for pinned files. SHA-256 is verified separately by Get-Models.ps1.
static class ModelFiles
{
    public const string Base = "ggml-base.bin", Tiny = "ggml-tiny.bin", Hy = "Hy-MT3-1.8B-Q4_K_M.gguf";
    static readonly Dictionary<string, long> Sizes = new()
    {
        [Base] = 147951465, [Tiny] = 77691713, [Hy] = 1348432160,
        ["opus/source.spm"] = 829382, ["opus/vocab.json"] = 2746317,
        ["opus/encoder_model_quantized.onnx"] = 52095390,
        ["opus/decoder_model_quantized.onnx"] = 59031466
    };

    public static IEnumerable<string> Names => Sizes.Keys;
    public static string? Problem(string root, string name)
    {
        var info = new FileInfo(Path.Combine(root, name));
        if (!info.Exists) return $"Добавьте models/{name} рядом с программой.";
        if (info.Length != Sizes[name])
            return $"Неверный размер models/{name}. Переместите файл и повторите загрузку.";
        return null;
    }

    public static void Check(string root, string profile, bool audio, bool translate)
    {
        void Require(string name)
        {
            if (Problem(root, name) is string error) throw new InvalidDataException(error);
        }

        if (audio) Require(profile == "--tiny" ? Tiny : Base);
        if (!translate) return;
        if (profile is "--tiny" or "--opus")
        {
            foreach (var name in Names.Where(s => s.StartsWith("opus/", StringComparison.Ordinal))) Require(name);
        }
        else Require(Hy);
    }
}
