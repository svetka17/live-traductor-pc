using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Whisper.net.LibraryLoader;

// GGML cannot safely switch native runtimes in process. Use private anonymous
// pipes and keep the GPU worker warm. No audio or text in command-line arguments.
sealed class GpuSpeech(string file, int threads, string language) : IRecognizer
{
    Process? worker;
    WhisperRecognizer? fallback;
    public bool OnCpu => fallback != null;
    public bool AdapterReady { get; private set; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int DeviceCount();

    // The loader can exist without a driver. Check the active ggml backend in
    // the worker only: incompatible drivers may abort the native process.
    static bool HasAdapter()
    {
        if (RuntimeOptions.LoadedLibrary != RuntimeLibrary.Vulkan) return false;
        bool windows = OperatingSystem.IsWindows();
        var path = Path.Combine(AppContext.BaseDirectory, "runtimes", "vulkan",
            windows ? "win-x64" : "linux-x64",
            windows ? "ggml-vulkan-whisper.dll" : "libggml-vulkan-whisper.so");
        var library = NativeLibrary.Load(path);
        try
        {
            var count = NativeLibrary.GetExport(library, "ggml_backend_vk_get_device_count");
            return Marshal.GetDelegateForFunctionPointer<DeviceCount>(count)() > 0;
        }
        finally { NativeLibrary.Free(library); }
    }

    public static int Serve(string model, string lang)
    {
        try
        {
            if (model is not (ModelFiles.Base or ModelFiles.BaseEn or ModelFiles.Tiny or ModelFiles.TinyEn or ModelFiles.Small or ModelFiles.SmallEn)) return 2;
            Direction.Name(lang);
            if ((model is ModelFiles.BaseEn or ModelFiles.TinyEn or ModelFiles.SmallEn) && lang != "en") return 2;
            using var input = new BinaryReader(Console.OpenStandardInput());
            using var output = new BinaryWriter(Console.OpenStandardOutput());
            RuntimeOptions.ForcedRuntimeLibrary = RuntimeLibrary.Vulkan;
            using var engine = new WhisperRecognizer(Path.Combine(AppContext.BaseDirectory, "models", model),
                Math.Clamp(Environment.ProcessorCount - 2, 1, 4), lang, true);
            bool checkedDevice = false;
            while (true)
            {
                int count = input.ReadInt32();
                if (count is <= 0 or > 480000) return 2;
                var pcm = new float[count];
                input.BaseStream.ReadExactly(MemoryMarshal.AsBytes(pcm.AsSpan()));
                string text = engine.RecognizeAsync(pcm, () => { }, default).GetAwaiter().GetResult();
                if (!checkedDevice && !HasAdapter()) return 1;
                checkedDevice = true;
                var data = Encoding.UTF8.GetBytes(text);
                output.Write(0x4C544153);
                output.Write((byte)lang[0]);
                output.Write((byte)lang[1]);
                output.Write(data.Length);
                output.Write(data);
                output.Flush();
            }
        }
        catch (EndOfStreamException) { return 0; }
        catch { return 1; }
    }

    static void End(Process child)
    {
        try { if (!child.HasExited) child.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    string Exchange(float[] samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (worker == null)
        {
            if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll")))
                throw new DllNotFoundException();
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true,
                ArgumentList = { "--asr-worker", Path.GetFileName(file), language }
            };
            worker = Process.Start(start) ?? throw new IOException();
            _ = worker.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }
        var child = worker;
        using var registration = token.Register(() => End(child));
        var pipe = child.StandardInput.BaseStream;
        pipe.Write(BitConverter.GetBytes(samples.Length));
        pipe.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        pipe.Flush();
        var response = child.StandardOutput.BaseStream;
        Span<byte> header = stackalloc byte[10];
        response.ReadExactly(header);
        if (header[4] != language[0] || header[5] != language[1]) throw new IOException();
        int length = BitConverter.ToInt32(header[6..]);
        if (BitConverter.ToInt32(header) != 0x4C544153 || length is < 0 or > 65536) throw new IOException();
        var result = new byte[length];
        response.ReadExactly(result);
        AdapterReady = true;
        return Encoding.UTF8.GetString(result);
    }

    public async Task<string> RecognizeAsync(float[] samples, Action firstSegment, CancellationToken token)
    {
        if (fallback == null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var text = await Task.Run(() => Exchange(samples, timeout.Token), timeout.Token);
                token.ThrowIfCancellationRequested();
                if (text.Length > 0) firstSegment();
                return text;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                CloseWorker();
                token.ThrowIfCancellationRequested();
                Console.Error.WriteLine("asr_vulkan_failed=1 fallback=CPU");
                fallback = new WhisperRecognizer(file, threads, language);
            }
        }
        return await fallback.RecognizeAsync(samples, firstSegment, token);
    }

    void CloseWorker()
    {
        if (worker == null) return;
        End(worker);
        worker.Dispose();
        worker = null;
    }

    public void Dispose()
    {
        CloseWorker();
        fallback?.Dispose();
    }
}
