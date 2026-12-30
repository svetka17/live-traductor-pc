using System.Diagnostics;
using System.Runtime.InteropServices;

static void Check(bool success, string name)
{
    if (!success) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}

static short[] Frames(int n, short amplitude) => Enumerable.Repeat(amplitude, n * 320).ToArray();
const short speech = 4500;
var gate = new SpeechGate();
long time = Stopwatch.Frequency;
gate.Push(Frames(30, 0), time);
gate.Push(Frames(1, speech), time);
gate.Push(Frames(22, 0), time);
Check(gate.Reader.Count == 0, "silence and one transient");
gate.Push(Frames(15, 50), time);
var bytes = MemoryMarshal.AsBytes(Frames(12, speech).AsSpan()).ToArray();
gate.Push(bytes, 202);
gate.Push(bytes[202..], bytes.Length - 202);
Array.Clear(bytes);
gate.Push(Frames(22, 0), time);
Check(gate.Reader.TryRead(out var first) && first.Id == 1 && first.Audio.Length == 44 * 320
    && first.Audio[3199] == 50 / 32768f && first.Audio[3200] == speech / 32768f,
    "pre-roll, unaligned frames and reused native buffers");
gate.Push(Frames(10, speech), time);
gate.Tick(time + Stopwatch.Frequency / 4);
Check(gate.Reader.Count == 0, "short pause");
gate.Tick(time + Stopwatch.Frequency);
gate.Tick(time + 2 * Stopwatch.Frequency);
Check(gate.Reader.TryRead(out var second) && second.Id == 2 && second.SpeechEnd == time
    && gate.Reader.Count == 0, "loopback stopped sending data, emit once");

for (int i = 0; i < 4; i++)
{
    gate.Push(Frames(7, speech), time);
    gate.Push(Frames(23, 0), time);
}
Check(gate.Reader.Count == 2 && gate.Dropped == 2, "bounded queue and explicit dropped count");
while (gate.Reader.TryRead(out _)) { }
gate.Push(Frames(607, speech), time);
gate.Complete();
Check(gate.Reader.TryRead(out var a) && gate.Reader.TryRead(out var b)
    && a.Id == 7 && b.Id == 8 && a.Audio.Length == 192000
    && a.Audio.Concat(b.Audio).Count(s => s == speech / 32768f) == 607 * 320
    && gate.Reader.Completion.IsCompleted, "long speech split and final flush without duplicates");

var replay = new SpeechGate(replay: true);
for (int i = 0; i < 53; i++)
{
    replay.Push(Frames(6, speech), time);
    replay.Push(Frames(22, 0), time);
}
replay.Push(Frames(16, speech), time);
replay.Complete();
Check(replay.Dropped == 0 && replay.Reader.Count == 54 &&
    Enumerable.Range(1, 54).All(id => replay.Reader.TryRead(out var clip) && clip.Id == id),
    "30 s replay retains all 54 utterances before inference starts");

var quick = new SpeechGate(shortPause: true);
quick.Push(Frames(10, speech), time);
quick.Push(Frames(15, 0), time);
Check(quick.Reader.Count == 0, "300 ms internal pause retained");
quick.Push(Frames(1, 0), time);
Check(quick.Reader.Count == 1, "opt-in 320 ms endpoint");
var normal = new SpeechGate();
normal.Push(Frames(10, speech), time);
normal.Push(Frames(16, 0), time);
Check(normal.Reader.Count == 0, "default still waits 440 ms");
var ms = Stopwatch.Frequency / 1000;
var stages = StageTimes.Measure(time, time + 440 * ms, time + 540 * ms, 123);
Check(stages.Wait == 440 && stages.Queue == 100 && stages.Asr == 123 && stages.Mt == null &&
    StageTimes.Measure(null, null, time, 8).Wait == -1, "separate endpoint, queue, ASR and file timings");
