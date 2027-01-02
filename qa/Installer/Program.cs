using LiveTraductor.Desktop;

if (args is ["--asr-worker", var file, var code])
{
    Environment.ExitCode = GpuSpeech.Serve(file, code);
    return;
}
foreach (var (model, lang) in new[] { (ModelFiles.Small, "es"), (ModelFiles.SmallEn, "en") })
{
    using var engine = new GpuSpeech(model, 2, lang);
    float[] pcm = [0, .01f, 0];
    WhisperRecognizer.Calls.Clear();
    for (int i = 0; i < 2; i++) await engine.RecognizeAsync(pcm, () => { }, default);
    if (!engine.OnCpu || engine.AdapterReady || WhisperRecognizer.Calls.Count != 2 ||
        WhisperRecognizer.Calls.Any(x => x != (model, lang, pcm))) throw new Exception("Fallback lost input");
}
Console.WriteLine("PASS simulated worker failure, CPU receives same Small model, language and samples twice");
var names = ModelFiles.Required("--base-en", true, true, "en").ToArray();
if (names.Length != 5 || names[0] != ModelFiles.BaseEn ||
    ModelFiles.Required("--tiny", true, false, "en").Single() != ModelFiles.Tiny)
    throw new Exception("Wrong model set");
foreach (string profile in new[] { "--small", "--small-en", "--small-hy", "--small-en-hy", "--small-hy-auto", "--small-en-hy-vulkan" })
{
    string speech = profile.StartsWith("--small-en") ? ModelFiles.SmallEn : ModelFiles.Small;
    if (ModelFiles.Required(profile, true, false, "en").Single() != speech) throw new Exception(profile);
    foreach (var lang in speech == ModelFiles.Small ? new[]{"es","en"} : new[]{"en"})
    {
        var set = ModelFiles.Required(profile, true, true, lang).ToArray();
        var folderName = lang == "en" ? "opus-en/" : "opus/";
        if (set[0] != speech || (profile.Contains("-hy") ? set.Length != 2 || set[1] != ModelFiles.Hy
            : set.Length != 5 || !set.Skip(1).All(x => x.StartsWith(folderName)))) throw new Exception(profile);
    }
}
Console.WriteLine("PASS Small ASR-only, OPUS and Hy combinations");
foreach (string lang in new[] { "es", "en" })
{
    var off = ModelFiles.Required("--opus", false, true, lang).ToArray();
    var on = ModelFiles.Required("--opus", false, true, lang, true).ToArray();
    if (off.Length != 4 || on.Length != 5 ||
        on.Except(off).Single() != ModelFiles.OpusFolder(lang) + "/" + ModelFiles.Past ||
        ModelFiles.Required("--opus", true, false, lang, true).Count() != 1)
        throw new Exception("KV must be opt-in and language specific");
}
Console.WriteLine("PASS opt-in split decoder ES and EN");
var progress = new Progress<string>();
var folder = Directory.CreateTempSubdirectory("Модели с пробелами ");
try
{
    var dir = folder.CreateSubdirectory("opus");
    foreach (var name in ModelFiles.Required("--opus", false, true, "es", true))
    {
        using var blank = File.Create(Path.Combine(folder.FullName, name));
        blank.SetLength(ModelFiles.Size(name));
    }
    try { ModelFiles.Check(folder.FullName, "--opus", false, true, "es", true); throw new Exception("Bad checksum"); }
    catch (InvalidDataException ex) when (ex.Message.Contains("SHA-256")) { }
    File.Delete(Path.Combine(dir.FullName, ModelFiles.Past));
    ModelFiles.Check(folder.FullName, "--opus", false, true, "es");
    try { ModelFiles.Check(folder.FullName, "--opus", false, true, "es", true); throw new Exception("Missing KV"); }
    catch (InvalidDataException ex) when (ex.Message.Contains(ModelFiles.Past)) { }
    dir.Delete(true);
    Console.WriteLine("PASS KV rejects wrong hash and missing file, legacy preflight unaffected");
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
