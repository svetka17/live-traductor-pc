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
        Console.WriteLine("LiveTraductor [--text \"Buenos días\"] [--repeat N]");
        return 0;
    }
    if (args is not ([] or ["--text", _]))
        throw new InvalidDataException("Неверные параметры. См. --help.");
    if (args.Length == 0 && !Console.IsInputRedirected)
        Console.WriteLine("Введите короткую фразу на испанском языке и нажмите Enter.");
    var text = (args.Length == 0 ? Console.ReadLine() : args[1])?.Trim();
    if (string.IsNullOrEmpty(text)) throw new InvalidDataException("Пустая фраза.");

    var load = Stopwatch.StartNew();
    using ITranslator translator = new HyTranslator(Model("Hy-MT3-1.8B-Q4_K_M.gguf"), threads);
    Console.Error.WriteLine($"cpu_threads={threads} load_ms={load.ElapsedMilliseconds}");
    using var process = Process.GetCurrentProcess();
    for (int i = 1; i <= repeat; ++i)
    {
        Console.WriteLine($"ES  {text}");
        var timer = Stopwatch.StartNew();
        var translated = await translator.TranslateAsync(text, cancel.Token);
        var mt = timer.ElapsedMilliseconds;
        Console.WriteLine($"RU  {translated}");
        process.Refresh();
        Console.Error.WriteLine($"run={i} mt_ms={mt} total_ms={total.ElapsedMilliseconds} peak_mib={process.PeakWorkingSet64 / 1048576}");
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
