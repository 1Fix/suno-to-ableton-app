using System;
using System.Collections.Generic;
using System.Linq;

namespace SunoToAbleton
{
    /// <summary>
    /// Tries out drum samples in the song: plays each one wherever the song plays that drum, and compares that with the stem.
    /// One hit on its own says too little, because in the stem it is cut short and has other sounds over it.
    /// </summary>
    class Beat
    {
        const int Size = 512, Step = 256, Bands = 16;
        const double StretchSeconds = 8, Longest = 0.4, Quietest = 40; // seconds, seconds, and dB under the loudest band
        const int Stretches = 4;    // of the song, for each drum
        const int EnoughAlone = 8;  // hits without another drum over them

        readonly float[] stem;
        readonly int rate;
        readonly Dictionary<int, List<Hit>> hits;

        class Hit { public int At; public float Level; }

        /// <summary>One drum of the song, where it plays most, and what the stem does there.</summary>
        public class Drum
        {
            /// <summary>The hits of each stretch, from its start.</summary>
            public List<List<int>> Starts = new List<List<int>>();
            public List<List<float>> Levels = new List<List<float>>();
            /// <summary>The moments of each stretch to compare, and how loud each band of the stem is there.</summary>
            public List<List<int>> Moments = new List<List<int>>();
            public List<double> Heard = new List<double>();
            public int[] Edges;
            public int Length, Rate, Ends;
            public double Floor;
            public int[] Loudest; // the strongest quarter of Heard
        }

        /// <param name="notes">The drum notes of the song, without the ones that trigger its own cuts.</param>
        public Beat(string wav, List<Note> notes, Func<double, double> secondsAt)
        {
            stem = Cutter.Mono(wav, out rate);
            hits = notes.GroupBy(n => n.Key).ToDictionary(g => g.Key, g => g.OrderBy(n => n.Beat)
                .Select(n => new Hit { At = (int)(secondsAt(n.Beat) * rate), Level = (float)Zone.LevelOf(Zone.StrengthOf(n.Velocity)) }).Where(h => h.At >= 0 && h.At < stem.Length).ToList());
        }

        /// <summary>Null when the song hardly plays this drum, so there is nothing to compare with.</summary>
        /// <param name="longest">When a sample is faded out, in seconds, or 0 to let it ring.</param>
        public Drum For(int pad, double longest)
        {
            List<Hit> all;
            if (!hits.TryGetValue(pad, out all) || all.Count < 4) return null;
            bool low = Packs.IsLow(pad);
            // The kick is judged by what it is made of. The others are judged by what is above the kicks and the bass.
            double from = low ? 40 : 1200, to = low ? 2500 : 10000;
            var drum = new Drum { Rate = rate, Length = (int)(StretchSeconds * rate), Edges = Edges(from, to) };
            if (longest > 0) drum.Ends = (int)(longest * rate);
            var others = hits.Where(h => h.Key != pad && Packs.IsLow(h.Key) == low).SelectMany(h => h.Value).Select(h => h.At).OrderBy(a => a).ToArray();
            Func<Hit, bool> alone = h =>
            {
                int i = Array.BinarySearch(others, h.At - rate / 20);
                if (i < 0) i = ~i;
                return i >= others.Length || others[i] > h.At + rate / 10;
            };
            var clear = all.Where(h => h.Level > 0.5 && alone(h)).ToList();
            if (clear.Count < EnoughAlone) clear = all;
            var stretches = clear.GroupBy(h => h.At / drum.Length).OrderByDescending(g => Math.Min(g.Count(), 16)).ThenBy(g => g.Key).Take(Stretches).OrderBy(g => g.Key);
            foreach (var stretch in stretches)
            {
                int start = stretch.Key * drum.Length;
                // The hits just before may still ring here.
                var inside = all.Where(h => h.At >= start - Longest * rate && h.At < start + drum.Length).ToList();
                drum.Starts.Add(inside.Select(h => h.At - start).ToList());
                drum.Levels.Add(inside.Select(h => h.Level).ToList());
                var moments = new SortedSet<int>();
                foreach (Hit h in stretch)
                {
                    int next = inside.Where(o => o.At > h.At).Select(o => o.At).DefaultIfEmpty(int.MaxValue).First();
                    int first = Math.Max(0, (h.At - start) / Step - 1), last = (int)Math.Min(h.At - start + Longest * rate, (long)next - start) / Step;
                    for (int m = first; m < last && m * Step + Size <= drum.Length && start + m * Step + Size <= stem.Length; m++) moments.Add(m);
                }
                drum.Moments.Add(moments.ToList());
                foreach (int m in moments) drum.Heard.AddRange(Listen(stem, start + m * Step, drum.Edges));
            }
            if (drum.Heard.Count == 0) return null;
            drum.Floor = drum.Heard.Max() - Quietest;
            drum.Loudest = Enumerable.Range(0, drum.Heard.Count).OrderByDescending(i => drum.Heard[i]).Take(Math.Max(1, drum.Heard.Count / 4)).ToArray();
            return drum;
        }

        /// <summary>How alike the song's drum and this sample are over time and pitch when it plays the same hits, where 1 is the same.</summary>
        public static double Likeness(string file, Drum drum)
        {
            int own;
            float[] sample = Cutter.Mono(file, out own);
            float peak = sample.Length == 0 ? 0 : sample.Max(v => Math.Abs(v));
            if (peak <= 0) return -1;
            double speed = own / (double)drum.Rate;
            int start = Math.Max(0, Array.FindIndex(sample, v => Math.Abs(v) > peak * 0.1f)), length = (int)((sample.Length - 1 - start) / speed), fade = drum.Rate / 25;
            if (drum.Ends > 0) length = Math.Min(length, drum.Ends + fade / 2);
            var hit = new float[Math.Max(0, length)];
            for (int i = 0; i < hit.Length; i++)
            {
                double at = start + i * speed;
                int a = (int)at;
                float left = drum.Ends > 0 ? Math.Min(1f, (length - i) / (float)fade) : 1;
                hit[i] = left / peak * (float)(sample[a] + (at - a) * (sample[a + 1] - sample[a]));
            }
            var heard = new List<double>(drum.Heard.Count);
            var made = new float[drum.Length];
            for (int s = 0; s < drum.Starts.Count; s++)
            {
                Array.Clear(made, 0, made.Length);
                List<int> starts = drum.Starts[s];
                for (int n = 0; n < starts.Count; n++) // a pad plays one hit at a time
                    for (int i = Math.Max(0, -starts[n]), end = Math.Min(made.Length, n + 1 < starts.Count ? starts[n + 1] : made.Length) - starts[n]; i < hit.Length && i < end; i++)
                        made[starts[n] + i] = drum.Levels[s][n] * hit[i];
                foreach (int m in drum.Moments[s]) heard.AddRange(Listen(made, m * Step, drum.Edges));
            }
            // Its volume is set later, so compare as if it were as loud as the song at the loud moments.
            double louder = drum.Loudest.Average(i => drum.Heard[i] - heard[i]);
            double x, y, sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0, count = heard.Count;
            for (int i = 0; i < heard.Count; i++)
            {
                x = Math.Max(drum.Floor, drum.Heard[i]); y = Math.Max(drum.Floor, heard[i] + louder);
                sa += x; sb += y; saa += x * x; sbb += y * y; sab += x * y;
            }
            double spread = Math.Sqrt(Math.Max(0, (count * saa - sa * sa) * (count * sbb - sb * sb)));
            return spread <= 0 ? -1 : (count * sab - sa * sb) / spread;
        }

        /// <summary>Where each band starts and stops, evenly spaced in pitch and never less than one step of the measurement.</summary>
        int[] Edges(double from, double to)
        {
            to = Math.Min(to, rate * 0.45);
            return Enumerable.Range(0, Bands + 1).Select(b => Math.Max(1, (int)Math.Round(from * Math.Pow(to / from, b / (double)Bands) * Size / rate))).ToArray();
        }

        static IEnumerable<double> Listen(float[] x, int at, int[] edges)
        {
            double[] power = Spectrum.Power(x, at, Size);
            for (int b = 0; b + 1 < edges.Length; b++)
            {
                double sum = 0;
                for (int k = edges[b]; k < Math.Max(edges[b] + 1, edges[b + 1]); k++) sum += power[k];
                yield return 10 * Math.Log10(1e-7 + sum);
            }
        }
    }
}
