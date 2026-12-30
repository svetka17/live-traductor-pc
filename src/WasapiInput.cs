using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

[SupportedOSPlatform("windows")]
static class WasapiInput
{
    // Selection survives reordering and never falls back to another endpoint.
    static string Key(MMDevice device) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.ID)))[..12];

    static string? DefaultKey(MMDeviceEnumerator devices, DataFlow flow)
    {
        if (!devices.HasDefaultAudioEndpoint(flow, Role.Multimedia)) return null;
        using var current = devices.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        return Key(current);
    }

    public static List<DeviceChoice> Devices(bool mic)
    {
        using var devices = new MMDeviceEnumerator();
        var flow = mic ? DataFlow.Capture : DataFlow.Render;
        var current = DefaultKey(devices, flow);
        var choices = new List<DeviceChoice>();
        foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (device)
            {
                var key = Key(device);
                choices.Add(new DeviceChoice(key, device.FriendlyName, key == current));
            }
        }
        return choices.OrderByDescending(c => c.Default).ToList();
    }

    public static void List()
    {
        foreach (var mic in new[] { false, true })
        {
            Console.WriteLine(mic ? "mic" : "loopback");
            foreach (var choice in Devices(mic))
                Console.WriteLine($"  {choice.Key} {(choice.Default ? "*" : " ")} {choice.Name}");
        }
        Console.WriteLine("* Устройство мультимедиа по умолчанию");
    }

    static MMDevice Select(MMDeviceEnumerator devices, DataFlow flow, string selector)
    {
        var key = selector == "default" ? DefaultKey(devices, flow) : selector;
        foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            if (string.Equals(key, Key(device), StringComparison.OrdinalIgnoreCase)) return device;
            device.Dispose();
        }
        throw new InvalidDataException("Устройство недоступно. Проверьте --devices и выберите источник заново.");
    }

    public static async Task RunAsync(string kind, string selector, int seconds, CancellationToken token,
        Action<byte[], int>? onPcm = null, Action? onTick = null, Action<bool, int>? meter = null)
    {
        bool mic = kind == "mic";
        var flow = mic ? DataFlow.Capture : DataFlow.Render;
        using var devices = new MMDeviceEnumerator();
        using var device = Select(devices, flow, selector);
        var originalDefault = DefaultKey(devices, flow);
        using WasapiCapture capture = mic ? new WasapiCapture(device) : new WasapiLoopbackCapture(device);
        // Shared mode requests Windows' PCM conversion and resampling.
        capture.WaveFormat = new WaveFormat(16000, 16, 1);
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        capture.RecordingStopped += (_, e) => stopped.TrySetResult(e.Exception);
        int peak = 0;
        long samples = 0;
        capture.DataAvailable += (_, e) =>
        {
            if (token.IsCancellationRequested) return;
            var pcm = MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded));
            int level = 0;
            foreach (short value in pcm) level = Math.Max(level, Math.Abs((int)value));
            Interlocked.Add(ref samples, pcm.Length);
            int old;
            do { old = Volatile.Read(ref peak); }
            while (level > old && Interlocked.CompareExchange(ref peak, level, old) != old);
            // NAudio reuses this buffer. Only synchronous reads are allowed.
            if (!token.IsCancellationRequested) onPcm?.Invoke(e.Buffer, e.BytesRecorded);
        };

        if (mic) Console.WriteLine("Внимание! Микрофон Teams управляется отдельно. Для приватной диктовки выключите его в звонке.");
        else Console.WriteLine("Захватывается весь звук выбранного выхода, включая другие программы.");
        Console.WriteLine($"Источник {kind} — {device.FriendlyName}");
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (seconds > 0) limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        capture.StartRecording();
        try
        {
            meter?.Invoke(true, 0);
            Console.Error.WriteLine($"capture=active source={kind} rate=16000 channels=1 pcm=16");
            int ticks = 0;
            while (!limit.IsCancellationRequested)
            {
                if (await Task.WhenAny(stopped.Task, Task.Delay(100, limit.Token)) == stopped.Task)
                    throw await stopped.Task ?? new InvalidDataException("Захват прерван устройством.");
                onTick?.Invoke();
                if (++ticks % 5 != 0) continue;
                var level = Interlocked.Exchange(ref peak, 0);
                meter?.Invoke(true, 100 * level / 32768);
                Console.Error.WriteLine($"source={kind} active=1 peak_pct={100 * level / 32768} samples={Interlocked.Read(ref samples)}");
                if (device.State != DeviceState.Active || DefaultKey(devices, flow) != originalDefault)
                    throw new InvalidDataException("Устройство отключено или изменился выход/вход по умолчанию. Выберите источник заново.");
            }
        }
        finally
        {
            try
            {
                capture.StopRecording();
                var error = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (error != null) throw error;
            }
            finally
            {
                meter?.Invoke(false, 0);
                Console.Error.WriteLine($"capture=stopped source={kind} samples={Interlocked.Read(ref samples)}");
            }
        }
    }
}
