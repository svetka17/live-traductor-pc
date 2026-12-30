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

    public static Task RunAsync(string kind, string selector, int seconds, CancellationToken token,
        Action<byte[], int>? onPcm = null, Action? onTick = null, Action<bool, int>? meter = null, PacketCounter? packets = null) => Task.Factory.StartNew(() =>
    {
        bool mic = kind == "mic";
        var flow = mic ? DataFlow.Capture : DataFlow.Render;
        using var devices = new MMDeviceEnumerator();
        using var device = Select(devices, flow, selector);
        var originalDefault = DefaultKey(devices, flow);
        // One dedicated MTA thread owns all buffer acquisitions and releases. The
        // high-level DataAvailable event does not include packet positions or flags.
        using var client = device.AudioClient;
        var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
        if (!mic) flags |= AudioClientStreamFlags.Loopback;
        client.Initialize(AudioClientShareMode.Shared, flags, 1_000_000, 0, new WaveFormat(16000, 16, 1), Guid.Empty);
        var capture = client.AudioCaptureClient;
        var buffer = new byte[client.BufferSize * 2];
        int peak = 0;
        long samples = 0;
        packets ??= new PacketCounter();

        if (mic) Console.WriteLine("Внимание! Микрофон Teams управляется отдельно. Для приватной диктовки выключите его в звонке.");
        else Console.WriteLine("Захватывается весь звук выбранного выхода, включая другие программы.");
        Console.WriteLine($"Источник {kind} — {device.FriendlyName}");
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (seconds > 0) limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        client.Start();
        try
        {
            meter?.Invoke(true, 0);
            Console.Error.WriteLine($"capture=active source={kind} rate=16000 channels=1 pcm=16");
            long tick = Environment.TickCount64;
            int ticks = 0;
            while (!limit.Token.WaitHandle.WaitOne(10))
            {
                while (!limit.IsCancellationRequested && capture.GetNextPacketSize() > 0)
                {
                    var ptr = capture.GetBuffer(out int frames, out var packet, out long position, out _);
                    if (frames == 0) break;
                    int bytes = checked(frames * 2);
                    try
                    {
                        if (bytes > buffer.Length) Array.Resize(ref buffer, bytes);
                        if ((packet & AudioClientBufferFlags.Silent) != 0) Array.Clear(buffer, 0, bytes);
                        else Marshal.Copy(ptr, buffer, 0, bytes);
                    }
                    finally { capture.ReleaseBuffer(frames); }
                    if (limit.IsCancellationRequested) break;
                    packets.Observe(position, frames, (packet & AudioClientBufferFlags.DataDiscontinuity) != 0,
                        (packet & AudioClientBufferFlags.TimestampError) != 0);
                    samples += frames;
                    foreach (short value in MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, bytes)))
                        peak = Math.Max(peak, Math.Abs((int)value));
                    onPcm?.Invoke(buffer, bytes);
                }
                if (Environment.TickCount64 - tick < 50) continue;
                tick = Environment.TickCount64;
                onTick?.Invoke();
                if (++ticks % 10 != 0) continue;
                meter?.Invoke(true, 100 * peak / 32768);
                Console.Error.WriteLine($"source={kind} active=1 peak_pct={100 * peak / 32768} samples={samples} breaks={packets.Breaks}");
                peak = 0;
                if (device.State != DeviceState.Active || DefaultKey(devices, flow) != originalDefault)
                    throw new InvalidDataException("Устройство отключено или сменилось. Выберите источник заново.");
            }
        }
        finally
        {
            try { client.Stop(); }
            finally
            {
                meter?.Invoke(false, 0);
                Console.Error.WriteLine($"capture=stopped source={kind} samples={samples} breaks={packets.Breaks}");
            }
        }
    }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
