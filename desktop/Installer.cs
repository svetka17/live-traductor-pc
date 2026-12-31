using System.Net.Http;
using System.Security.Cryptography;

namespace LiveTraductor.Desktop;

static class Installer
{
    public static async Task Prepare(string folder, IEnumerable<string> names, HttpClient client,
        IProgress<string> progress, CancellationToken token)
    {
        using var list = new StreamReader(typeof(Installer).Assembly.GetManifestResourceStream("PinnedModels")!);
        var pins = (await list.ReadToEndAsync(token)).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split(' ')).ToDictionary(parts => parts[0]);
        if (!ModelFiles.Names.ToHashSet().SetEquals(pins.Keys)) throw new InvalidDataException();
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            string target = Path.Combine(folder, name);
            var pin = pins[name];
            long size = ModelFiles.Size(name);
            async Task Check(string path)
            {
                progress.Report($"SHA-256 · {name}");
                using var file = File.OpenRead(path);
                if (file.Length != size || !Convert.ToHexString(await SHA256.HashDataAsync(file, token))
                        .Equals(pin[2], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Не совпадает размер или SHA-256 файла {name}. Если файл уже есть, перенесите его из models и повторите.");
            }
            if (File.Exists(target)) { await Check(target); continue; }
            var url = new Uri(pin[1]);
            if (url.Scheme != "https" || url.Host != "huggingface.co") throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var part = target + "." + Guid.NewGuid().ToString("N") + ".part";
            progress.Report($"Загрузка · {name}");
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            using var body = await response.Content.ReadAsStreamAsync(token);
            try
            {
                await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    byte[] buffer = new byte[65536];
                    long last = -1;
                    int n;
                    while ((n = await body.ReadAsync(buffer, token)) != 0)
                    {
                        if (output.Position + n > size) throw new InvalidDataException("Превышен размер модели.");
                        await output.WriteAsync(buffer.AsMemory(0, n), token);
                        long pct = output.Position * 100 / size;
                        if (pct != last) progress.Report($"{name} · {last = pct}%");
                    }
                }
                await Check(part);
                token.ThrowIfCancellationRequested();
                File.Move(part, target);
            }
            finally { File.Delete(part); }
        }
    }
}
