using System;
using System.IO;
using System.Text;

namespace SunoToAbleton
{
    /// <summary>What we need to know about one audio file, without keeping its samples in memory.</summary>
    class AudioInfo
    {
        /// <summary>Loudness is measured this many times a second (2 ms steps).</summary>
        public const int EnvRate = 500;

        public int SampleRate, Channels = 2;
        public long Frames;
        public float Peak;
        public float[] Envelope;
        public double Seconds { get { return (double)Frames / SampleRate; } }
        public double PeakDb { get { return Peak <= 0 ? -200 : 20 * Math.Log10(Peak); } }
    }

    /// <summary>Collects the peak level of every 2 ms step while samples stream past.</summary>
    class EnvelopeMeter
    {
        readonly int rate, channels;
        readonly System.Collections.Generic.List<float> env = new System.Collections.Generic.List<float>();
        long frame;
        float current, peak;

        public EnvelopeMeter(int rate, int channels) { this.rate = rate; this.channels = channels; }

        public void Add(float[] samples, int count)
        {
            for (int i = 0; i + channels <= count; i += channels)
            {
                long step = frame * AudioInfo.EnvRate / rate;
                while (env.Count < step) { env.Add(current); current = 0; }
                for (int c = 0; c < channels; c++)
                {
                    float a = Math.Abs(samples[i + c]);
                    if (a > current) current = a;
                    if (a > peak) peak = a;
                }
                frame++;
            }
        }

        public AudioInfo Finish()
        {
            env.Add(current);
            return new AudioInfo { SampleRate = rate, Frames = frame, Peak = peak, Envelope = env.ToArray() };
        }
    }

    static class AudioFile
    {
        public static bool IsAudio(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            return e == ".wav" || e == ".mp3";
        }

        /// <summary>
        /// Puts a WAV version of <paramref name="source"/> at <paramref name="target"/> and measures it.
        /// WAVs are copied untouched. MP3s are decoded, so that their timing does not depend on the player.
        /// </summary>
        public static AudioInfo Import(string source, string target)
        {
            if (Path.GetExtension(source).ToLowerInvariant() == ".mp3") return DecodeMp3(source, target);
            AudioInfo info = MeasureWav(source);
            File.Copy(source, target, true);
            File.SetAttributes(target, FileAttributes.Normal);
            return info;
        }

        public static AudioInfo MeasureWav(string path)
        {
            EnvelopeMeter meter = null;
            Read(path, (rate, channels) => meter = new EnvelopeMeter(rate, channels), (samples, count) => meter.Add(samples, count));
            return meter.Finish();
        }

        /// <summary>Streams a WAV: first its rate and channels, then blocks of samples with the channels interleaved.</summary>
        public static void Read(string path, Action<int, int> start, Action<float[], int> add, Action<long> frames = null)
        {
            using (var r = new BinaryReader(new BufferedStream(File.OpenRead(path), 1 << 20)))
            {
                string name = Path.GetFileName(path);
                if (r.BaseStream.Length < 12 || Tag(r) != "RIFF") throw new InvalidDataException(name + " is not a normal WAV file.");
                r.ReadUInt32();
                if (Tag(r) != "WAVE") throw new InvalidDataException(name + " is not a normal WAV file.");
                int format = 0, channels = 0, rate = 0, bits = 0;
                while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
                {
                    string id = Tag(r);
                    long size = r.ReadUInt32();
                    long at = r.BaseStream.Position;
                    if (id == "fmt ")
                    {
                        format = r.ReadUInt16(); channels = r.ReadUInt16(); rate = r.ReadInt32();
                        r.ReadInt32(); r.ReadUInt16(); bits = r.ReadUInt16();
                        if (format == 0xFFFE && size >= 40) { r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt32(); format = r.ReadUInt16(); }
                    }
                    else if (id == "data")
                    {
                        bool known = (format == 1 && (bits == 16 || bits == 24 || bits == 32)) || (format == 3 && bits == 32);
                        if (!known || channels < 1 || rate < 1)
                            throw new InvalidDataException(name + " uses a WAV format this tool can't read.");
                        if (frames != null) frames(Math.Min(size, r.BaseStream.Length - at) / (bits / 8 * channels));
                        start(rate, channels);
                        ReadSamples(r, Math.Min(size, r.BaseStream.Length - at), format, channels, bits, add);
                        return;
                    }
                    r.BaseStream.Position = Math.Min(r.BaseStream.Length, at + size + (size & 1));
                }
                throw new InvalidDataException(name + " has no sound in it.");
            }
        }

        static void ReadSamples(BinaryReader r, long size, int format, int channels, int bits, Action<float[], int> add)
        {
            int width = bits / 8, block = width * channels * 8192;
            var bytes = new byte[block];
            var samples = new float[channels * 8192];
            while (size > 0)
            {
                int want = (int)Math.Min(block, size), got = 0, n;
                while (got < want && (n = r.Read(bytes, got, want - got)) > 0) got += n;
                if (got == 0) break;
                size -= got;
                int count = got / width;
                for (int i = 0, p = 0; i < count; i++, p += width)
                {
                    if (format == 3) samples[i] = BitConverter.ToSingle(bytes, p);
                    else if (width == 2) samples[i] = BitConverter.ToInt16(bytes, p) / 32768f;
                    else if (width == 3) samples[i] = ((bytes[p] << 8 | bytes[p + 1] << 16 | bytes[p + 2] << 24) >> 8) / 8388608f;
                    else samples[i] = BitConverter.ToInt32(bytes, p) / 2147483648f;
                }
                add(samples, count);
            }
        }

        /// <summary>Writes a short 24-bit WAV.</summary>
        public static void Write(string path, float[] samples, int channels, int rate)
        {
            using (var w = new BinaryWriter(new BufferedStream(File.Create(path), 1 << 16)))
            {
                long data = samples.Length * 3L;
                WriteWavHeader(w, channels, rate, data);
                foreach (float s in samples) Write24(w, s);
                if ((data & 1) == 1) w.Write((byte)0);
            }
        }

        /// <summary>Writes a long 24-bit stereo WAV without a copy of it in memory.</summary>
        public static void Write(string path, int frames, Func<int, double> left, Func<int, double> right, int rate)
        {
            using (var w = new BinaryWriter(new BufferedStream(File.Create(path), 1 << 20)))
            {
                WriteWavHeader(w, 2, rate, frames * 6L);
                for (int i = 0; i < frames; i++) { Write24(w, (float)left(i)); Write24(w, (float)right(i)); }
            }
        }

        static void Write24(BinaryWriter w, float sample)
        {
            int v = (int)Math.Round(Math.Max(-1f, Math.Min(1f, sample)) * 8388607.0);
            w.Write((byte)v); w.Write((byte)(v >> 8)); w.Write((byte)(v >> 16));
        }

        static AudioInfo DecodeMp3(string source, string target)
        {
            using (var mp3 = new NLayer.MpegFile(source))
            using (var w = new BinaryWriter(new BufferedStream(File.Create(target), 1 << 20)))
            {
                int channels = mp3.Channels, rate = mp3.SampleRate;
                WriteWavHeader(w, channels, rate, 0);
                var meter = new EnvelopeMeter(rate, channels);
                var buffer = new float[channels * 8192];
                long data = 0;
                int n;
                while ((n = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0)
                {
                    meter.Add(buffer, n);
                    for (int i = 0; i < n; i++) Write24(w, buffer[i]);
                    data += n * 3L;
                }
                if ((data & 1) == 1) w.Write((byte)0);
                w.Flush();
                w.BaseStream.Position = 0;
                WriteWavHeader(w, channels, rate, data);
                return meter.Finish();
            }
        }

        static void WriteWavHeader(BinaryWriter w, int channels, int rate, long data)
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write((uint)(36 + data + (data & 1)));
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
            w.Write((ushort)1); w.Write((ushort)channels); w.Write(rate);
            w.Write(rate * channels * 3); w.Write((ushort)(channels * 3)); w.Write((ushort)24);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write((uint)data);
        }

        static string Tag(BinaryReader r) { return Encoding.ASCII.GetString(r.ReadBytes(4)); }
    }
}
