using System.Diagnostics;
using System.Text;

if (args is ["--asr-worker", var model, var lang]) return GpuSpeech.Serve(model, lang);
Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
var total = Stopwatch.StartNew();
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
try
{
    bool gpu = args is ["--asr-gpu", ..];
    if (gpu) args = args[1..];
    var profile = "--hy";
    if (args is ["--opus" or "--tiny" or "--base-en" or "--tiny-en" or "--small" or "--small-en"
        or "--small-hy" or "--small-en-hy" or "--small-hy-auto" or "--small-en-hy-auto"
        or "--small-hy-vulkan" or "--small-en-hy-vulkan" or "--hy" or "--vulkan" or "--auto", ..])
    {
        profile = args[0];
        args = args[1..];
    }
    var pair = Direction.Default;
    if (args is ["--pair", var languagePair, ..])
    {
        pair = Direction.Parse(languagePair);
        args = args[2..];
    }
    int beam = 1;
    if (args is ["--beam", ..])
    {
        if (args.Length < 2 || args[1] is not ("1" or "2" or "4"))
            throw new InvalidDataException("Укажите --beam 1, 2 или 4.");
        beam = int.Parse(args[1]);
        args = args[2..];
    }
    bool kv = args is ["--kv", ..];
    if (kv) args = args[1..];
    bool quiet = args is ["--quiet", ..];
    if (quiet) args = args[1..];
    bool connected = args is ["--connected", ..];
    if (connected) args = args[1..];
    if (args is ["--devices"] or ["--probe", ..])
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidDataException("Для WASAPI нужна Windows.");
        if (args is ["--devices"]) WasapiInput.List();
        else
        {
            if (args is not ["--probe", "loopback" or "mic", _, ..] || args.Length > 4)
                throw new InvalidDataException("Проверьте параметры --probe.");
            int seconds = 10;
            if (args.Length == 4 && (!int.TryParse(args[3], out seconds) || seconds is < 1 or > 3600))
                throw new InvalidDataException("Укажите длительность от 1 до 3600 секунд.");
            await WasapiInput.RunAsync(args[1], args[2], seconds, cancel.Token);
        }
        return 0;
    }
    if (args is ["--live" or "--replay" or "--paced", ..])
    {
        bool live = args[0] == "--live";
        bool liveTranslate = args[^1] != "--transcribe";
        if (!liveTranslate) args = args[..^1];
        if (live && !OperatingSystem.IsWindows()) throw new InvalidDataException("Для WASAPI нужна Windows.");
        if (live && (args is not ["--live", "loopback" or "mic", _, ..] || args.Length > 4)
            || !live && args.Length != 2)
            throw new InvalidDataException("Проверьте параметры --live или --replay.");
        int seconds = 0;
        if (args.Length == 4 && (!int.TryParse(args[3], out seconds) || seconds is < 1 or > 3600))
            throw new InvalidDataException("Укажите длительность от 1 до 3600 секунд.");
        using var pipeline = new Session(true, liveTranslate, profile, total, pair, gpu, kv, beam) { Sensitive = quiet, Connected = connected };
        await LivePipeline.RunAsync(live ? args[1] : args[0][2..], live ? args[2] : args[1], seconds, pipeline, cancel.Token);
        return 0;
    }
    if (args is ["--session"] or ["--wav-session"] or ["--wav-session", "--transcribe"])
    {
        var audio = args[0] == "--wav-session";
        using var stream = new Session(audio, args.Length == 1, profile, total, pair, gpu, kv, beam) { Connected = connected };
        await stream.WarmUpAsync(cancel.Token);
        while (await Console.In.ReadLineAsync(cancel.Token) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) break;
            if (audio)
            {
                var clip = Wave.Read(line);
                if (clip.Any(s => Math.Abs(s) > 0.001f))
                    await stream.ProcessAsync(null, clip, cancel.Token);
                else Console.Error.WriteLine("silence=1");
            }
            else await stream.ProcessAsync(line.Trim(), null, cancel.Token, "text");
        }
        return 0;
    }

    int repeat = 1;
    if (args is [.. var prefix, "--repeat", var number])
    {
        if (!int.TryParse(number, out repeat) || repeat is < 1 or > 100)
            throw new InvalidDataException("Число повторов от 1 до 100.");
        args = prefix;
    }

    if (args is ["--help"])
    {
        Console.WriteLine("MT diagnostics on stderr: mt_json per request, mt_summary_json at exit (LiveTraductor/2).");
        Console.WriteLine("OPUS: --beam 1|2|4 и затем --kv после языковой пары, перед --quiet и режимом. Нужен decoder_with_past.");
        Console.WriteLine("После профиля можно задать --pair es-ru, en-ru, ru-es, ru-en, es-en или en-es.");
        Console.WriteLine("LiveTraductor [PROFILE] [--pair es-ru] [--beam 1|2|4] [--kv] [--quiet] [--connected] (--live (loopback | mic) (default | ID) [seconds] | --replay FILE | --paced FILE) [--transcribe]");
        Console.WriteLine("LiveTraductor --devices | --probe (loopback | mic) (default | ID) [seconds]");
        Console.WriteLine("LiveTraductor [--asr-gpu] [--hy | --base-en | --tiny-en | --small | --small-en | --small-hy | --small-en-hy | --opus | --tiny | --vulkan | --auto] [--session | --wav-session | --text \"Buenos días\" | --wav FILE [--transcribe]] [--repeat N]");
        return 0;
    }
    bool wav = args is ["--wav", _] or ["--wav", _, "--transcribe"];
    bool translate = args.Length != 3;
    float[]? samples = null;
    string? input = null;
    if (wav)
    {
        samples = Wave.Read(args[1]);
        if (!samples.Any(s => Math.Abs(s) > 0.001f))
        {
            Console.Error.WriteLine("silence=1");
            return 0;
        }
    }
    else
    {
        if (args is not ([] or ["--text", _]))
            throw new InvalidDataException("Неверные параметры. См. --help.");
        if (args.Length == 0 && !Console.IsInputRedirected)
            Console.WriteLine("Введите короткую фразу на испанском языке и нажмите Enter.");
        input = (args.Length == 0 ? Console.ReadLine() : args[1])?.Trim();
        if (string.IsNullOrEmpty(input)) throw new InvalidDataException("Пустая фраза.");
    }

    using var session = new Session(wav, translate, profile, total, pair, gpu, kv, beam);
    for (int i = 1; i <= repeat; ++i)
        await session.ProcessAsync(input, samples, cancel.Token, wav ? "file" : "text");
    return 0;
}
catch (OperationCanceledException) { return 130; }
catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 2; }
catch (Exception ex)
{
    Console.Error.WriteLine($"Ошибка обработки ({ex.GetType().Name}). Проверьте комплект библиотек и модели.");
    return 1;
}
