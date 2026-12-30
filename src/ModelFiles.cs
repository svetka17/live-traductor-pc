// Fast preflight for pinned files. SHA-256 is verified separately by Get-Models.ps1.
static class ModelFiles
{
    public const string Base = "ggml-base.bin", Tiny = "ggml-tiny.bin", Hy = "Hy-MT3-1.8B-Q4_K_M.gguf";
    public const string BaseEn = "ggml-base.en.bin", TinyEn = "ggml-tiny.en.bin";
    public static string SpeechModel(string profile) => profile switch
    {
        "--tiny" => Tiny, "--tiny-en" => TinyEn, "--base-en" => BaseEn, _ => Base
    };
    public static bool IsOpus(string profile) => profile is "--tiny" or "--opus" or "--tiny-en" or "--base-en";
    static readonly Dictionary<string, long> Sizes = new()
    {
        [BaseEn] = 147964211, [TinyEn] = 77704715,
        [Base] = 147951465, [Tiny] = 77691713, [Hy] = 1348432160,
        ["opus/source.spm"] = 829382, ["opus/vocab.json"] = 2746317,
        ["opus/encoder_model_quantized.onnx"] = 52095390,
        ["opus/decoder_model_quantized.onnx"] = 59031466,
        ["opus-en/source.spm"] = 802781, ["opus-en/vocab.json"] = 2726796,
        ["opus-en/encoder_model_quantized.onnx"] = 51628446,
        ["opus-en/decoder_model_quantized.onnx"] = 58560874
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

    public static string OpusFolder(string from) => from == "en" ? "opus-en" : "opus";

    public static void Check(string root, string profile, bool audio, bool translate, string from)
    {
        void Require(string name)
        {
            if (Problem(root, name) is string error) throw new InvalidDataException(error);
        }

        if (audio) Require(SpeechModel(profile));
        if (!translate) return;
        if (IsOpus(profile))
        {
            foreach (var name in Names.Where(s => s.StartsWith(OpusFolder(from) + "/", StringComparison.Ordinal))) Require(name);
        }
        else Require(Hy);
    }
}
