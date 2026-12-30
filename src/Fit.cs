using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SunoToAbleton
{
    /// <summary>
    /// Tries out a single note from the user's packs: plays the part with it, compares that with the stem, and works out
    /// the octave and the tone change that bring it closest.
    /// </summary>
    class Fit
    {
        const int Size = 2048, Bands = 24;
        const double Lowest = 40, Highest = 10000, MostBoost = 6, MostCut = 12; // Hz and dB
        const double ExcerptSeconds = 16;
        const int MostUp = 12, MostDown = 17;  // semitones. Further than that and a sample turns to grit, or to a squeak
        const double MostOver = 5;             // dB above the stem, at the loud moments
        const double MostPeak = 0.7;           // on its own. The other tracks come on top

        public DrumHit Hit;
        public int Root;
        /// <summary>How alike the part and this sound are over time and pitch, where 1 is the same.</summary>
        public double Likeness;
        /// <summary>What to change each band of the sample by, in dB. </summary>
        double[] change;

        /// <summary>The busiest stretch of a part, and what the stem does there.</summary>
        public class Part
        {
            public float[] Whole, Stem; public int Rate; public List<Note> AllNotes; public List<double> AllStarts, AllEnds; public List<Note> Notes; public List<double> Starts, Ends;
            public List<double[]> Heard, Semitones; public double[] Mean; public double Middle;

            public Part(string stem, List<Note> notes, Func<double, double> secondsAt)
            {
                float[] all = Whole = Cutter.Mono(stem, out Rate);
                var starts = AllStarts = notes.Select(n => secondsAt(n.Beat)).ToList();
                AllNotes = notes;
                AllEnds = notes.Select(n => secondsAt(n.Beat + n.Length)).ToList();
                double best = -1, from = 0;
                for (double t = 0; t + ExcerptSeconds < all.Length / (double)Rate; t += ExcerptSeconds / 2)
                {
                    int a = (int)(t * Rate), count = starts.Count(s => s >= t && s < t + ExcerptSeconds);
                    double level = 0;
                    for (int i = a; i < a + (int)(ExcerptSeconds * Rate); i += 7) level += all[i] * all[i];
                    double score = Math.Sqrt(level) * Math.Min(count, 40);
                    if (score > best) { best = score; from = t; }
                }
                Stem = all.Skip((int)(from * Rate)).Take((int)(ExcerptSeconds * Rate)).ToArray();
                var inside = Enumerable.Range(0, notes.Count).Where(i => starts[i] >= from - 0.01 && starts[i] < from + ExcerptSeconds).ToList();
                Notes = inside.Select(i => notes[i]).ToList();
                Starts = inside.Select(i => starts[i] - from).ToList();
                Ends = inside.Select(i => secondsAt(notes[i].Beat + notes[i].Length) - from).ToList();
                Listen(Stem, Rate, out Heard, out Semitones);
                Mean = Average(Heard);
                Middle = Notes.Count == 0 ? 60 : Notes.Select(n => n.Key).OrderBy(k => k).ElementAt(Notes.Count / 2);
            }
        }

        /// <summary>Null when the sound can't play this part at all.</summary>
        public static Fit Try(DrumHit hit, Part part)
        {
            if (part.Notes.Count == 0) return null;
            int rate;
            float[] sample = Cutter.Mono(hit.File, out rate);
            Fit best = null;
            foreach (int octave in new[] { 0, -12, 12 }) // a name rarely says the octave, and it is easily misheard
            {
                int root = hit.Root + octave;
                List<double[]> heard, semitones;
                Listen(Play(sample, rate, root, part.Notes, part.Starts, part.Ends, part.Stem.Length, part.Rate), part.Rate, out heard, out semitones);
                double[] mean = Average(heard), change = mean.Select((m, b) => part.Mean[b] - m).ToArray();
                double overall = change.Zip(part.Mean, (c, m) => new { c, m }).OrderByDescending(x => x.m).Take(6).Average(x => x.c);
                change = change.Select(c => overall + Math.Max(-MostCut, Math.Min(MostBoost, c - overall))).ToArray();
                double like = Compare(part, heard, semitones, change);
                if (best == null || like > best.Likeness + (octave == 0 ? 0 : 0.02)) best = new Fit { Hit = hit, Root = root, Likeness = like, change = change };
            }
            // The tone was measured on the notes as played. Move it to where it is in the sample.
            double up = -part.Notes.Average(n => (double)Stretch(n.Key, best.Root)) / 12 / Math.Log(Highest / Lowest, 2) * Bands;
            double[] played = best.change;
            best.change = Enumerable.Range(0, Bands).Select(b => At(played, b - up)).ToArray();
            return best;
        }

        static double At(double[] bands, double band)
        {
            band = Math.Max(0, Math.Min(bands.Length - 1, band));
            int a = Math.Min(bands.Length - 2, (int)band);
            return bands[a] + (band - a) * (bands[a + 1] - bands[a]);
        }

        static double[] Average(List<double[]> frames)
        {
            return Enumerable.Range(0, Bands).Select(b => 10 * Math.Log10(1e-9 + frames.Average(f => Math.Pow(10, f[b] / 10)))).ToArray();
        }

        /// <summary>How many semitones a key plays the sample up or down. Keys too far away use the nearest octave that isn't.</summary>
        static int Stretch(int key, int root)
        {
            int by = key - root;
            while (by > MostUp) by -= 12;
            while (by < -MostDown) by += 12;
            return by;
        }

        /// <summary>The keys that share a root, from low to high, as (lowest key, highest key, root).</summary>
        public List<int[]> KeyZones()
        {
            var zones = new List<int[]>();
            for (int key = 0; key < 128; key++)
            {
                int root = key - Stretch(key, Root);
                if (zones.Count > 0 && zones[zones.Count - 1][2] == root) zones[zones.Count - 1][1] = key;
                else zones.Add(new[] { key, key, root });
            }
            return zones.Where(z => z[2] >= 0 && z[2] < 128).ToList();
        }

        /// <summary>
        /// Plays the whole part with the finished sample and finds how loud it can be without going over the stem at the
        /// loud moments, or overloading. Returns the change in dB.
        /// </summary>
        public double SafeGain(string shaped, Part part)
        {
            int rate;
            float[] sample = Cutter.Mono(shaped, out rate), made = Play(sample, rate, Root, part.AllNotes, part.AllStarts, part.AllEnds, part.Whole.Length, part.Rate);
            int step = part.Rate / 10;
            var over = new List<double>();
            var stem = Levels(part.Whole, step);
            var mine = Levels(made, step);
            double usual = stem.Where(l => l > stem.Max() / 100).OrderBy(l => l).DefaultIfEmpty(1e-6).ElementAt(stem.Count(l => l > stem.Max() / 100) / 2);
            for (int i = 0; i < stem.Count; i++) over.Add(20 * Math.Log10(Math.Max(1e-6, mine[i]) / Math.Max(usual, stem[i])));
            double same = 20 * Math.Log10(Math.Sqrt(stem.Sum(l => l * l)) / Math.Max(1e-9, Math.Sqrt(mine.Sum(l => l * l))));
            double loud = MostOver - over.OrderBy(o => o).ElementAt(over.Count * 98 / 100);
            double peak = 20 * Math.Log10(Math.Min(MostPeak, part.Whole.Max(v => Math.Abs(v)) * 1.2) / Math.Max(1e-6, made.Max(v => Math.Abs(v))));
            return Math.Min(same, Math.Min(loud, peak)) - Wide(shaped);
        }

        /// <summary>How much louder a sound is than its two channels added up, in dB. A wide sound partly cancels itself out in mono.</summary>
        static double Wide(string wav)
        {
            int channels = 1;
            double each = 1e-12, together = 1e-12;
            AudioFile.Read(wav, (r, c) => channels = c, (s, n) =>
            {
                for (int i = 0; i + channels <= n; i += channels)
                {
                    double sum = 0;
                    for (int c = 0; c < channels; c++) { sum += s[i + c] / channels; each += s[i + c] * s[i + c] / (double)channels; }
                    together += sum * sum;
                }
            });
            return Math.Max(0, 10 * Math.Log10(each / together));
        }

        static List<double> Levels(float[] x, int step)
        {
            var levels = new List<double>();
            for (int at = 0; at + step <= x.Length; at += step)
            {
                double sum = 0;
                for (int i = at; i < at + step; i++) sum += x[i] * x[i];
                levels.Add(Math.Sqrt(sum / step));
            }
            return levels;
        }

        static float[] Play(float[] sample, int rate, int root, List<Note> notes, List<double> starts, List<double> ends, int length, int outRate)
        {
            var made = new float[length];
            for (int n = 0; n < notes.Count; n++)
            {
                double speed = Math.Pow(2, Stretch(notes[n].Key, root) / 12.0) * rate / outRate;
                int start = (int)(Math.Max(0, starts[n]) * outRate), held = (int)((ends[n] - starts[n]) * outRate), release = (int)(0.06 * outRate);
                for (int i = 0; i < held + release && start + i < made.Length; i++)
                {
                    double at = i * speed;
                    int a = (int)at;
                    if (a + 1 >= sample.Length) break;
                    double gain = i < held ? 1 : 1 - (i - held) / (double)release;
                    made[start + i] += (float)(gain * (sample[a] + (at - a) * (sample[a + 1] - sample[a])));
                }
            }
            return made;
        }

        static void Listen(float[] x, int rate, out List<double[]> bands, out List<double[]> semitones)
        {
            bands = new List<double[]>(); semitones = new List<double[]>();
            for (int at = 0; at + Size <= x.Length; at += Size)
            {
                double[] power = Spectrum.Power(x, at, Size);
                var b = new double[Bands];
                for (int k = 1; k < Size / 2; k++)
                {
                    double band = Math.Log(k * (double)rate / Size / Lowest) / Math.Log(Highest / Lowest) * Bands;
                    if (band >= 0 && band < Bands) b[(int)band] += power[k];
                }
                bands.Add(b.Select(p => 10 * Math.Log10(1e-9 + p)).ToArray());
                semitones.Add(Spectrum.Semitones(x, at, Size, rate).Select(v => (double)v).ToArray());
            }
        }

        /// <summary>Half for having the same notes in it at the same time, half for getting louder, softer, brighter and darker together.</summary>
        static double Compare(Part part, List<double[]> heard, List<double[]> semitones, double[] change)
        {
            double loudest = part.Heard.Max(f => f.Max()), same = 0, n = 0, sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
            int frames = 0;
            for (int i = 0; i < part.Heard.Count; i++)
            {
                if (part.Heard[i].Max() < loudest - 35) continue;
                frames++;
                for (int s = 0; s < semitones[i].Length; s++) same += part.Semitones[i][s] * semitones[i][s];
                for (int b = 0; b < Bands; b++)
                {
                    double x = Math.Max(loudest - 50, part.Heard[i][b]), y = Math.Max(loudest - 50, heard[i][b] + change[b]);
                    n++; sa += x; sb += y; saa += x * x; sbb += y * y; sab += x * y;
                }
            }
            double spread = Math.Sqrt((n * saa - sa * sa) * (n * sbb - sb * sb));
            return frames == 0 || spread <= 0 ? 0 : 0.5 * same / frames + 0.5 * (n * sab - sa * sb) / spread;
        }

        /// <summary>Writes a copy of the sample with its tone changed.</summary>
        public void WriteShaped(string target)
        {
            int rate = 0, channels = 1;
            var all = new List<float>();
            AudioFile.Read(Hit.File, (r, c) => { rate = r; channels = c; }, (s, count) => { for (int i = 0; i < count; i++) all.Add(s[i]); });
            const int Block = 4096;
            int frames = all.Count / channels;
            var made = new float[frames * channels];
            var gain = new double[Block / 2 + 1];
            for (int k = 0; k < gain.Length; k++)
            {
                double hz = Math.Max(1, k * (double)rate / Block), band = Math.Log(hz / Lowest) / Math.Log(Highest / Lowest) * Bands - 0.5;
                gain[k] = Math.Pow(10, At(change, band) / 20);
            }
            for (int c = 0; c < channels; c++)
                for (int at = -Block / 2; at < frames; at += Block / 2)
                {
                    var re = new double[Block]; var im = new double[Block];
                    for (int i = 0; i < Block; i++)
                    {
                        int f = at + i;
                        if (f >= 0 && f < frames) re[i] = all[f * channels + c] * Window(i, Block);
                    }
                    Spectrum.Fft(re, im);
                    for (int k = 0; k < Block; k++) { double g = gain[Math.Min(k, Block - k)]; re[k] *= g; im[k] *= -g; } // turned over, so that the same step takes it back
                    Spectrum.Fft(re, im);
                    for (int i = 0; i < Block; i++)
                    {
                        int f = at + i;
                        if (f >= 0 && f < frames) made[f * channels + c] += (float)(re[i] / Block * Window(i, Block));
                    }
                }
            float peak = Math.Max(1e-6f, made.Max(v => Math.Abs(v)));
            for (int i = 0; i < made.Length; i++) made[i] *= 0.9f / peak;
            for (int i = 0; i < Math.Min(frames, rate / 1000); i++) for (int c = 0; c < channels; c++) made[i * channels + c] *= i / (rate / 1000f);
            AudioFile.Write(target, made, channels, rate);
        }

        static double Window(int i, int size) { return Math.Sin(Math.PI * (i + 0.5) / size); }
    }
}
