using System.Diagnostics;
using System.Text;

Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
var total = Stopwatch.StartNew();
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
try
{
    var threads = Math.Clamp(Environment.ProcessorCount - 2, 1, 4);
    var root = Path.Combine(AppContext.BaseDirectory, "models");
    string Model(string name)
    {
        var path = Path.Combine(root, name);
        if (!File.Exists(path)) throw new InvalidDataException($"Добавьте models/{name} рядом с программой.");
        return path;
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
        Console.WriteLine("LiveTraductor [--text \"Buenos días\" | --wav FILE [--transcribe]] [--repeat N]");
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

    var asrFile = wav ? Model("ggml-base.bin") : null;
    var mtFile = translate ? Model("Hy-MT3-1.8B-Q4_K_M.gguf") : null;
    var load = Stopwatch.StartNew();
    using IRecognizer? recognizer = asrFile == null ? null : new WhisperRecognizer(asrFile, threads);
    long asrLoad = load.ElapsedMilliseconds;
    using ITranslator? translator = mtFile == null ? null : new HyTranslator(mtFile, threads);
    Console.Error.WriteLine($"cpu_threads={threads} asr_load_ms={asrLoad} mt_load_ms={load.ElapsedMilliseconds - asrLoad}");
    using var process = Process.GetCurrentProcess();
    for (int i = 1; i <= repeat; ++i)
    {
        var timer = Stopwatch.StartNew();
        long first = -1;
        string text = input ?? await recognizer!.RecognizeAsync(samples!,
            () => first = timer.ElapsedMilliseconds, cancel.Token);
        long asr = timer.ElapsedMilliseconds;
        if (text.Length == 0)
        {
            Console.Error.WriteLine($"run={i} no_speech=1 asr_ms={asr}");
            continue;
        }
        Console.WriteLine($"ES  {text}");
        var mtStart = timer.ElapsedMilliseconds;
        if (translator != null)
        {
            var translated = await translator.TranslateAsync(text, cancel.Token);
            Console.WriteLine($"RU  {translated}");
        }
        var elapsed = timer.ElapsedMilliseconds;
        process.Refresh();
        Console.Error.WriteLine($"run={i} first_segment_ms={first} asr_ms={asr} mt_ms={elapsed - mtStart} " +
            $"elapsed_ms={elapsed} total_ms={total.ElapsedMilliseconds} peak_mib={process.PeakWorkingSet64 / 1048576}");
    }
    return 0;
}
catch (OperationCanceledException) { return 130; }
catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 2; }
catch (Exception ex)
{
    Console.Error.WriteLine($"Ошибка обработки ({ex.GetType().Name}). Проверьте комплект библиотек и модели.");
    return 1;
}
