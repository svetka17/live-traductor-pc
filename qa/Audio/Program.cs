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

for (int i = 0; i < 6; i++)
{
    gate.Push(Frames(7, speech), time);
    gate.Push(Frames(23, 0), time);
}
Check(gate.Reader.Count == 4 && gate.Dropped == 2, "bounded queue and explicit dropped count");
while (gate.Reader.TryRead(out _)) { }
gate.Push(Frames(607, speech), time);
gate.Complete();
Check(gate.Reader.TryRead(out var a) && gate.Reader.TryRead(out var b)
    && a.Id == 9 && b.Id == 10 && a.Audio.Length == 192000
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

var packet = new PacketCounter();
packet.Observe(0, 160, true, false);
packet.Observe(160, 160, false, false);
packet.Observe(640, 160, true, false);
packet.Observe(2000, 160, true, true);
packet.Observe(5000, 160, false, false);
Check(packet.Breaks == 1 && packet.Gaps == 320, "packet flags, first packet and invalid clock");

var low = new SpeechGate(sensitive: true);
low.Push(Frames(5, 90), time);
low.Push(Frames(22, 0), time);
low.Push(Frames(1, speech), time);
low.Complete();
Check(low.Reader.Count == 1 && low.Snapshot().Short == 1 && low.Snapshot().ShortSamples == 320, "soft speech and short transient accounting");
var totals = gate.Snapshot();
Check(totals.DroppedSamples > 0 && totals.Forced == 1 && totals.Buffered == 0 && totals.Outside >= 0 &&
    totals.Received + totals.Padded == totals.Accepted + totals.Outside + totals.ShortSamples + totals.DroppedSamples,
    "sample accounting after overload");
var change = false;
var mutable = new SpeechGate(quicker: () => change);
mutable.Push(Frames(10, speech), time);
change = true;
mutable.Push(Frames(16, 0), time);
Check(mutable.Reader.Count == 0, "current endpoint is immutable");
mutable.Push(Frames(6, 0), time);
mutable.Push(Frames(10, speech), time);
mutable.Push(Frames(16, 0), time);
Check(mutable.Reader.Count == 2, "new endpoint at next speech boundary");
var continuous = new SpeechGate();
continuous.Push(Frames(310, speech), time);
continuous.Push(Frames(8, 0), time);
continuous.Push(Frames(602, speech), time);
continuous.Complete();
Check(continuous.Reader.TryRead(out var one) && one.Reason == "valley" &&
    continuous.Reader.TryRead(out var two) && two.Reason == "limit" &&
    continuous.Reader.TryRead(out var three) && three.Audio.Length == 640 &&
    continuous.Snapshot().Accepted == 920 * 320, "no lost short tail or duplication after hard cut");

var linked = new SpeechGate(connected: true);
linked.Push(Frames(50, speech), time);
linked.Push(Frames(26, 0), time);
linked.Push(Frames(60, speech), time);
linked.Push(Frames(39, 0), time);
Check(linked.Reader.TryRead(out var group) && group.Start == 0 && group.End == 175*320 &&
    group.Reason == "pause" && linked.Reader.Count == 0, "one group across 520 ms with sample range");
linked.Push(Frames(760, speech), time);
linked.Complete();
Check(linked.Reader.TryRead(out var lecture) && lecture.Start == group.End &&
    lecture.End == lecture.Start + 760*320 && linked.Snapshot().Forced == 0, "15 s lecture is continuous");

var longGate = new SpeechGate(connected: true);
var stream = Frames(920, speech);
Array.Clear(stream, 832*320, 4*320);
longGate.Push(stream, time);
longGate.Complete();
Check(longGate.Reader.TryRead(out var left) && longGate.Reader.TryRead(out var right) &&
    left.Reason == "limit" && left.End == right.Start && left.End == 833*320 && right.End == stream.Length &&
    left.Audio.Concat(right.Audio).SequenceEqual(stream.Select(x => x/32768f)),
    "cut at trough without loss, overlap or duplicates");
if (args.Length == 1)
{
    var file = File.ReadAllBytes(args[0]);
    var raw = MemoryMarshal.Cast<byte, short>(file.AsSpan(44));
    foreach (var mode in new[] { false, true })
    {
        var input = new SpeechGate(replay: true, sensitive: true, connected: mode);
        input.Push(raw, time);
        input.Complete();
        long last = 0;
        while (input.Reader.TryRead(out var item))
        {
            Check(item.Start >= last && item.End - item.Start == item.Audio.Length, "monotonic fixture range");
            Console.WriteLine($"linked={mode} id={item.Id} from={item.Start} to={item.End} reason={item.Reason}");
            last = item.End;
        }
        var g = input.Snapshot();
        Check(g.Forced == (mode ? 0 : 1) && g.Clips == (mode ? 3 : 5) &&
            g.Accepted + g.Outside == g.Received + g.Padded && g.Dropped == 0, "Spanish lecture accounting");
    }
}

var levels = new float[320*40];
Array.Fill(levels,.9f,0,320*10);
Array.Fill(levels,.01f,320*30,320*10);
SpeechGate.BoostQuiet(levels,true);
Check(levels[0]==.9f && levels[320*20]==0 && levels[^1]>.10f, "quiet voice inside loud group");
foreach (string profile in new[]{"--base-en","--tiny-en"})
{
    foreach (bool translate in new[]{true,false})
    {
        try { Direction.Default.Validate(translate, profile); throw new Exception("Wrong ASR language accepted"); }
        catch (InvalidDataException) { }
        Direction.Parse("en-ru").Validate(translate, profile);
    }
}
Console.WriteLine("PASS English-only language restrictions");

var context = new Lecture();
var start = new Utterance(1, new float[16000], time, time, "pause", 0, 16000);
var next = start with { Id = 2, Start = 16000, End = 32000 };
context.Remember("La cola tiene un límite.", "У очереди есть предел.", start, time);
Check(context.Previous(next, time+Stopwatch.Frequency).Source == "La cola tiene un límite." &&
    new Lecture().Previous(next, time).Source == null, "background isolated by source");
Check(context.Previous(next, time + 6 * Stopwatch.Frequency).Source == null, "clear on idle loopback");
context.Remember("yes", "да", start, time);
Check(context.Previous(next with { Id = 3 }, time).Source == null, "clear on sequence gap");
context.Remember(new string('x',201), "ok", start, time);
Check(context.Previous(next, time).Source == null, "bounded background");
Check(Lecture.Echo("У очереди есть предел! А если она полна?", "У очереди есть предел.") &&
    !Lecture.Echo("А если она полна?", "У очереди есть предел."), "retry echoed background");
Check(Lecture.ForTranslation("Open Text Content Server, S Q L server y Python") ==
    "OpenText Content Server, SQL Server y Python" &&
    Lecture.ForTranslation("example.net, sap, Web reports") == "example.net, sap, Web reports" &&
    Lecture.Missing("Usamos SQL Server y Python.", "Используем Python.").SequenceEqual(new[]{"SQL Server"}),
    "exact technical names, no inferred replacement, missing term flagged");
