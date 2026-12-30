using System.Buffers.Binary;
using System.Text;

static class Wave
{
    // One short utterance per RIFF file. Skip metadata and word alignment padding.
    public static float[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.ASCII);
        string Tag() => Encoding.ASCII.GetString(reader.ReadBytes(4));
        static void Check(bool valid)
        {
            if (!valid)
                throw new InvalidDataException("Нужен корректный WAV PCM16, моно, 16000 Гц, до 30 секунд.");
        }

        Check(stream.Length is >= 44 and <= 2_000_000);
        Check(Tag() == "RIFF" && reader.ReadUInt32() == stream.Length - 8 && Tag() == "WAVE");
        bool format = false;
        float[]? samples = null;
        while (stream.Position < stream.Length)
        {
            Check(stream.Length - stream.Position >= 8);
            var id = Tag();
            var size = reader.ReadUInt32();
            var next = stream.Position + size + size % 2;
            Check(next <= stream.Length);
            if (id == "fmt ")
            {
                Check(!format && size >= 16 && reader.ReadUInt16() == 1 && reader.ReadUInt16() == 1
                    && reader.ReadUInt32() == 16000 && reader.ReadUInt32() == 32000
                    && reader.ReadUInt16() == 2 && reader.ReadUInt16() == 16);
                format = true;
            }
            else if (id == "data")
            {
                Check(format && samples == null && size is > 0 and <= 960000 && size % 2 == 0);
                var pcm = reader.ReadBytes((int)size);
                Check(pcm.Length == size);
                samples = new float[size / 2];
                for (int i = 0; i < samples.Length; ++i)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(2 * i)) / 32768f;
            }
            stream.Position = next;
        }
        return samples ?? throw new InvalidDataException("Нет аудиоданных.");
    }
}
