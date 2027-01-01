// Fast preflight for pinned files. The installer verifies SHA-256 separately.
static class ModelFiles
{
    public const string Base = "ggml-base.bin", Tiny = "ggml-tiny.bin", Hy = "Hy-MT3-1.8B-Q4_K_M.gguf";
    public const string BaseEn = "ggml-base.en.bin", TinyEn = "ggml-tiny.en.bin";
    public const string Small = "ggml-small-q5_1.bin", SmallEn = "ggml-small.en-q5_1.bin";
    public static string SpeechModel(string profile) => profile switch
    {
        "--small" or "--small-hy" or "--small-hy-auto" or "--small-hy-vulkan" => Small,
        "--small-en" or "--small-en-hy" or "--small-en-hy-auto" or "--small-en-hy-vulkan" => SmallEn,
        "--tiny" => Tiny, "--tiny-en" => TinyEn, "--base-en" => BaseEn, _ => Base
    };
    public static bool IsOpus(string profile) => profile is "--tiny" or "--opus" or "--tiny-en" or "--base-en" or "--small" or "--small-en";
    static readonly Dictionary<string, long> Sizes = new()
    {
        [Small] = 190085487, [SmallEn] = 190098681,
        [BaseEn] = 147964211, [TinyEn] = 77704715,
        [Base] = 147951465, [Tiny] = 77691713, [Hy] = 1348432160,
        ["opus/source.spm"] = 829382, ["opus/vocab.json"] = 2746317,
        ["opus/encoder_model_quantized.onnx"] = 52095390,
        ["opus/decoder_model_quantized.onnx"] = 59031466,
        ["opus-en/source.spm"] = 802781, ["opus-en/vocab.json"] = 2726796,
        ["opus-en/encoder_model_quantized.onnx"] = 51628446,
        ["opus-en/decoder_model_quantized.onnx"] = 58560874
    };

    public static long Size(string name) => Sizes[name];
    public static IEnumerable<string> Names => Sizes.Keys;
    public static string? Problem(string root, string name)
    {
        var info = new FileInfo(Path.Combine(root, name));
        if (!info.Exists) return $"Добавьте models/{name} рядом с программой.";
        if (info.Length != Sizes[name])
            return $"Неверный размер models/{name}. Переместите файл и повторите загрузку.";
        return null;
    }

    public static string OpusFolder(string from) => from == "en" ? "opus-en" : "opus";

    public static IEnumerable<string> Required(string profile, bool audio, bool translate, string from)
    {
        if (audio) yield return SpeechModel(profile);
        if (!translate) yield break;
        if (IsOpus(profile))
        {
            foreach (var name in Names.Where(s => s.StartsWith(OpusFolder(from) + "/", StringComparison.Ordinal)))
                yield return name;
        }
        else yield return Hy;
    }

    public static void Check(string root, string profile, bool audio, bool translate, string from)
    {
        foreach (string name in Required(profile, audio, translate, from))
            if (Problem(root, name) is string error) throw new InvalidDataException(error);
    }
}
