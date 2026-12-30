using System;
using System.Collections.Generic;
using System.Linq;

namespace SunoToAbleton
{
    /// <summary>
    /// Suno's audio often starts a little before beat 1, while its MIDI starts exactly on beat 1.
    /// This finds that gap by sliding the MIDI over the audio and seeing where the hits agree.
    /// </summary>
    class Aligner
    {
        const int Rate = AudioInfo.EnvRate;
        const int From = -Rate / 4, To = Rate * 5 / 2; // look from 0.25 s early to 2.5 s late
        readonly double[] total = new double[To - From + 1];
        public int Stems { get; private set; }

        public void Add(AudioInfo audio, IEnumerable<double> noteSeconds)
        {
            float[] env = audio.Envelope;
            int[] notes = noteSeconds.Select(s => (int)Math.Round(s * Rate)).Distinct().OrderBy(n => n).ToArray();
            if (notes.Length < 4 || env.Length < Rate) return;
            float[] sharp = Rises(env), rise = new float[env.Length];
            for (int i = 0; i < rise.Length; i++) rise[i] = sharp[i] + (At(sharp, i - 1) + At(sharp, i + 1)) / 2; // forgive a step either way
            AddScores(lag => notes.Sum(n => At(rise, n + lag)));

            // Notes that follow a silence settle which beat it is; steady 16ths fit in many places.
            var entries = notes.Where((n, i) => i == 0 || n - notes[i - 1] >= Rate).ToArray();
            var sums = new double[env.Length + 1];
            for (int i = 0; i < env.Length; i++) sums[i + 1] = sums[i] + env[i];
            const int after = Rate / 10, before = Rate * 9 / 10;
            AddScores(lag => entries.Sum(n =>
            {
                int k = n + lag;
                if (k < 0 || k + after > env.Length) return 0;
                int from = Math.Max(0, k - before);
                return (sums[k + after] - sums[k]) / after - (sums[k] - sums[from]) / Math.Max(1, k - from);
            }));
            Stems++;
        }

        void AddScores(Func<int, double> score)
        {
            double[] s = new double[total.Length];
            for (int i = 0; i < s.Length; i++) s[i] = score(i + From);
            double mean = s.Average(), sd = Math.Sqrt(s.Average(v => (v - mean) * (v - mean)));
            if (sd <= 0) return;
            for (int i = 0; i < s.Length; i++) total[i] += (s[i] - mean) / sd;
        }

        /// <summary>How well the best place fits. More is better.</summary>
        public double Best { get { return Stems == 0 ? 0 : total.Max(); } }

        class Stretch
        {
            public double One, Beat; // seconds per beat, and when one of its beats falls
            public int From, To;     // the kicks it covers
            public double Off(double s) { double x = (s - Beat) / One; return Math.Abs(x - Math.Round(x)); }
        }

        /// <summary>
        /// Follows the kicks through a song whose tempo changes on the way, as Suno's sometimes do. Gives pairs of (second, beat) that tie each
        /// steady stretch to the grid, counting from its first kick, or null when there are too few kicks to go by.
        /// </summary>
        public static List<KeyValuePair<double, double>> Follow(double[] kicks, double bpm)
        {
            const double window = 20, hop = 5;
            const int fewest = 20;
            if (kicks.Length < fewest * 2 || bpm <= 0) return null;
            var found = new List<Stretch>();
            for (double t = kicks[0]; t < kicks[kicks.Length - 1]; t += hop)
            {
                int a = Array.FindIndex(kicks, k => k >= t), b = Array.FindLastIndex(kicks, k => k < t + window);
                if (b - a + 1 < fewest) continue;
                Stretch now = found.LastOrDefault();
                // Most of these kicks fit the stretch so far, so it goes on.
                if (now != null && Enumerable.Range(a, b - a + 1).Count(k => now.Off(kicks[k]) < 0.07) > (b - a + 1) * 0.6)
                {
                    if (b > now.To) { now.To = b; Fit(now, kicks); }
                    continue;
                }
                Stretch best = null; double top = 0.6;
                for (double c = bpm * 0.95; c <= bpm * 1.05; c += 0.1)
                {
                    double x = 0, y = 0, one = 60 / c;
                    for (int k = a; k <= b; k++) { double turn = 2 * Math.PI * (kicks[k] - t) / one; x += Math.Cos(turn); y += Math.Sin(turn); }
                    double strength = Math.Sqrt(x * x + y * y) / (b - a + 1);
                    if (strength > top) { top = strength; best = new Stretch { One = one, Beat = t + Math.Atan2(y, x) / (2 * Math.PI) * one, From = a, To = b }; }
                }
                if (best == null) continue;
                Fit(best, kicks);
                if (now != null)
                {
                    // The change is where the kicks stop fitting the one and start fitting the other.
                    double cost = 0, least = 0; int split = now.From;
                    for (int k = now.From; k <= b; k++)
                    {
                        cost += Math.Min(0.25, now.Off(kicks[k])) - Math.Min(0.25, best.Off(kicks[k]));
                        if (cost < least) { least = cost; split = k + 1; }
                    }
                    if (split - now.From < fewest / 2) found.Remove(now); else { now.To = split - 1; Fit(now, kicks); }
                    best.From = Math.Min(split, b);
                    Fit(best, kicks);
                }
                found.Add(best);
            }
            found.RemoveAll(s => s.To - s.From < fewest / 2);
            if (found.Count == 0) return null;
            var ties = new List<KeyValuePair<double, double>>();
            double at = 0, end = 0; Stretch last = null;
            foreach (Stretch s in found)
            {
                double begins = s.Beat + Math.Round((kicks[s.From] - s.Beat) / s.One) * s.One, beats = Math.Max(1, Math.Round((kicks[s.To] - begins) / s.One));
                if (last != null)
                {
                    if (begins < end + s.One / 2) { begins += s.One; beats--; }
                    if (beats < 1) continue;
                    at += Math.Max(1, Math.Round((begins - end) / ((s.One + last.One) / 2)));
                }
                ties.Add(new KeyValuePair<double, double>(begins, at));
                at += beats; end = begins + beats * s.One; last = s;
                ties.Add(new KeyValuePair<double, double>(end, at));
            }
            return ties;
        }

        static void Fit(Stretch s, double[] kicks)
        {
            for (int round = 0; round < 3; round++)
            {
                double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
                for (int k = s.From; k <= s.To; k++)
                {
                    if (s.Off(kicks[k]) > 0.1) continue;
                    double x = Math.Round((kicks[k] - s.Beat) / s.One), y = kicks[k] - s.Beat;
                    n++; sx += x; sy += y; sxx += x * x; sxy += x * y;
                }
                double d = n * sxx - sx * sx;
                if (n < 8 || d <= 0) return;
                double one = (n * sxy - sx * sy) / d;
                s.Beat += (sy - one * sx) / n; s.One = one;
            }
        }

        /// <summary>Notes as if each were a click in a silent recording, to find their beat by.</summary>
        public static float[] Clicks(List<double> seconds)
        {
            var env = new float[seconds.Count == 0 ? 0 : (int)(seconds.Max() * Rate) + Rate];
            foreach (double s in seconds) if (s >= 0) env[(int)Math.Round(s * Rate)] = 1;
            return env;
        }

        /// <summary>Seconds into the audio where MIDI beat 1 falls. False when there is no clear answer.</summary>
        public bool TryGetOffset(out double seconds)
        {
            int best = 0;
            for (int i = 1; i < total.Length; i++) if (total[i] > total[best]) best = i;
            seconds = (double)(best + From) / Rate;
            double rival = 0;
            for (int i = 0; i < total.Length; i++) if (Math.Abs(i - best) > Rate / 50) rival = Math.Max(rival, total[i]);
            return Stems > 0 && total[best] > 0 && total[best] >= rival * 1.05;
        }

        /// <summary>How much later the same music happens in <paramref name="b"/> than in <paramref name="a"/>, up to a quarter second.</summary>
        public static double Lag(float[] a, float[] b)
        {
            float[] ra = Rises(a), rb = Rises(b);
            int best = 0; double top = double.MinValue;
            for (int lag = -Rate / 4; lag <= Rate / 4; lag++)
            {
                double s = 0;
                for (int i = Math.Max(0, -lag); i < ra.Length && i + lag < rb.Length; i++) s += ra[i] * rb[i + lag];
                if (s > top) { top = s; best = lag; }
            }
            return (double)best / Rate;
        }

        /// <summary>
        /// Tempo and first beat for audio that came with no MIDI. With no known tempo it tries whole numbers only,
        /// because that is what Suno makes, and returns false when none of them stands out.
        /// </summary>
        public static bool EstimateBeat(float[] env, double knownBpm, out double bpm, out double firstBeat)
        {
            float[] rise = Rises(env);
            bpm = knownBpm; firstBeat = 0;
            if (rise.Length < Rate * 10) return false;
            double phase, top = 0, sum = 0;
            if (knownBpm > 0) { top = Comb(rise, knownBpm, out phase); firstBeat = phase; return top > 0; }
            int tried = 0;
            for (int c = 70; c <= 180; c++, tried++)
            {
                double s = Comb(rise, c, out phase);
                sum += s;
                if (s > top) { top = s; bpm = c; firstBeat = phase; }
            }
            return top > 3 * sum / tried;
        }

        /// <summary>How much more the hits land on a steady beat of this tempo than chance, and where the first beat is.</summary>
        static double Comb(float[] rise, double bpm, out double phase)
        {
            double period = Rate * 60 / bpm;
            var bins = new double[(int)Math.Ceiling(period)];
            for (int i = 0; i < rise.Length; i++)
                if (rise[i] > 0) bins[Math.Min(bins.Length - 1, (int)(i % period))] += rise[i];
            int best = 0; double top = 0;
            for (int i = 0; i < bins.Length; i++)
            {
                double s = bins[i] + bins[(i + 1) % bins.Length] + bins[(i + 2) % bins.Length];
                if (s > top) { top = s; best = i; }
            }
            phase = (best + 1.0) % bins.Length / Rate;
            return top - bins.Sum() * 3 / bins.Length;
        }

        static float At(float[] a, int i) { return i < 0 || i >= a.Length ? 0 : a[i]; }

        static float[] Rises(float[] env)
        {
            var r = new float[env.Length];
            for (int i = 1; i < env.Length; i++) r[i] = (float)Math.Max(0, Math.Sqrt(env[i]) - Math.Sqrt(env[i - 1]));
            return r;
        }
    }
}
