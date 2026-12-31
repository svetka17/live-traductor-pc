using LiveTraductor.Desktop;

var names = ModelFiles.Required("--base-en", true, true, "en").ToArray();
if (names.Length != 5 || names[0] != ModelFiles.BaseEn ||
    ModelFiles.Required("--tiny", true, false, "en").Single() != ModelFiles.Tiny)
    throw new Exception("Wrong model set");
var progress = new Progress<string>();
var folder = Directory.CreateTempSubdirectory("Модели с пробелами ");
try
{
    var fake = new InvalidModel();
    using var client = new HttpClient(fake);
    Task Check(CancellationToken token = default) => Installer.Prepare(folder.FullName, names, client, progress, token);
    try { await Check(new CancellationToken(true)); throw new Exception(); }
    catch (OperationCanceledException) { }
    if (fake.Calls != 0) throw new Exception();
    try { await Check(); throw new Exception(); }
    catch (InvalidDataException) { }
    if (fake.Calls != 1 || folder.EnumerateFiles().Any()) throw new Exception("Partial file left");
    var existing = Path.Combine(folder.FullName, names[0]);
    File.WriteAllText(existing, "keep");
    try { await Check(); throw new Exception(); }
    catch (InvalidDataException) { }
    if (fake.Calls != 1 || File.ReadAllText(existing) != "keep") throw new Exception();
    Console.WriteLine("PASS cancelled, invalid and existing models");
    if (args is ["--fetch", var target])
    {
        using var web = new HttpClient();
        await Installer.Prepare(target, names, web, progress, default);
        await Installer.Prepare(target, names, client, progress, default);
        if (fake.Calls != 1) throw new Exception();
        Console.WriteLine("PASS EnglishBase download and offline verification");
    }
}
finally { folder.Delete(true); }

sealed class InvalidModel : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent([0]) });
    }
}
