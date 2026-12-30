using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SunoToAbleton
{
    /// <summary>
    /// Masters a song: takes rumble out, moves the tone part of the way to a reference, keeps the deep bass in the middle, and
    /// makes it as loud as a release with a limiter that no peak gets past. The same steps as mastering/master.py.
    /// </summary>
    static class Master
    {
        const double Target = -10, Top = -1.05; // LUFS, and decibels for the true peak

        /// <param name="input">A Live Set, WAV or MP3.</param>
        public static Result Run(string input, Options options, Action<string> tell)
        {
            Action<string> say = t => { if (options.Stopped()) throw new OperationCanceledException("Stopped. Nothing was kept."); tell(t); };
            string folder = Path.GetDirectoryName(Path.GetFullPath(input)), name = Path.GetFileNameWithoutExtension(input);
            var result = new Result { Song = name, IsMaster = true, ProjectFolder = folder };
            var report = new List<string> { name + " - master" };
            Sound2 s;
            say("Reading " + Path.GetFileName(input) + "...");
            if (Path.GetExtension(input).ToLowerInvariant() == ".als")
            {
                var player = new Player(input, say);
                s = player.Play();
                player.Close();
                result.Parts = player.Tracks;
                result.Missing = player.Missing;
                report.AddRange(player.Tracks.Select(t => "  " + t.Name + ": " + t.Note + (t.Peak > 0 ? " (peak " + Db(t.Peak) + " dB)" : "")));
                report.AddRange(player.Missing);
            }
            else
            {
                s = Sound2.Read(input);
                result.Parts.Add(new PartMade { Name = Path.GetFileName(input), Kind = Kind.Played, Note = "mastered as it is" });
            }

            string reference = Path.Combine(folder, "Samples", "Imported", "Full song.wav");
            say(File.Exists(reference) ? "Comparing the tone with Suno's version..." : "Checking the tone...");
            double before = Loudness(s);
            if (double.IsInfinity(before) || before < -69) throw new InvalidDataException("The song is silent.");
            var tone = new double[28];
            if (File.Exists(reference))
            {
                double[] theirs = Tone(reference), ours = Tone(s), off = new double[28];
                double mean = Enumerable.Range(0, 28).Average(i => theirs[i] - ours[i]);
                for (int i = 0; i < 28; i++) off[i] = theirs[i] - ours[i] - mean;
                for (int i = 0; i < 28; i++) tone[i] = Math.Max(-3, Math.Min(3, (off[Math.Max(0, i - 1)] + 2 * off[i] + off[Math.Min(27, i + 1)]) / 4 * 0.5));
                double level = tone.Average();
                for (int i = 0; i < 28; i++) tone[i] -= level;
                report.Add("Tone moved half of the way to Suno's version, by at most " + tone.Max(v => Math.Abs(v)).ToString("0.0", CultureInfo.InvariantCulture) + " dB.");
            }

            say("Shaping the tone...");
            Shape(s, f => Curve(tone, f) / Math.Sqrt(1 + Math.Pow(24 / Math.Max(f, 0.1), 8)), f => 1 / Math.Sqrt(1 + Math.Pow(90 / Math.Max(f, 0.1), 4)), () => { if (options.Stopped()) throw new OperationCanceledException(); });

            say("Setting the loudness...");
            double top = Math.Pow(10, Top / 20), gain = Target - Loudness(s), loud = 0;
            var x = new Sound2 { Rate = s.Rate, L = new float[s.L.Length], R = new float[s.L.Length] };
            for (int round = 0; ; round++)
            {
                float g = (float)Math.Pow(10, gain / 20);
                for (int i = 0; i < s.L.Length; i++) { x.L[i] = s.L[i] * g; x.R[i] = s.R[i] * g; }
                double squash = Limit(x, top, () => { if (options.Stopped()) throw new OperationCanceledException(); });
                loud = Loudness(x);
                if (round == 4 || Math.Abs(Target - loud) < 0.1 && squash <= 5.05) break;
                gain += squash > 5.05 ? 5 - squash : Target - loud;
                if (squash > 5.05) round = 3; // one more time, and no louder than this, to keep the punch
                say("Setting the loudness...");
            }

            say("Saving the master...");
            string file = Path.Combine(folder, name + " - master.wav");
            for (int n = 2; File.Exists(file); n++) file = Path.Combine(folder, name + " - master " + n + ".wav");
            try { Write(file, x); }
            catch { if (File.Exists(file)) File.Delete(file); throw; }
            result.SetFile = file;
            result.Seconds = x.Seconds;
            result.Loudness = loud;
            result.TruePeak = 20 * Math.Log10(Math.Max(Peaks(x, 0).Max(), 1e-9));
            report.Add("Loudness " + loud.ToString("0.0", CultureInfo.InvariantCulture) + " LUFS (it was " + before.ToString("0.0", CultureInfo.InvariantCulture) + "), highest peak " + result.TruePeak.ToString("0.0", CultureInfo.InvariantCulture) + " dB, " + (int)(x.Seconds / 60) + ":" + ((int)x.Seconds % 60).ToString("00") + " long.");
            result.Report = string.Join(Environment.NewLine, report);
            tell("Done.");
            return result;
        }

        static string Db(double v) { return (20 * Math.Log10(v)).ToString("0.0", CultureInfo.InvariantCulture); }

        // ---- Loudness, as ITU-R BS.1770 measures it

        public static double Loudness(Sound2 s)
        {
            double fs = s.Rate, k = Math.Tan(Math.PI * 1681.974450955533 / fs), q = 0.7071752369554196, vh = Math.Pow(10, 3.999843853973347 / 20), vb = Math.Pow(vh, 0.4996667741545416), a0 = 1 + k / q + k * k;
            double b0 = (vh + vb * k / q + k * k) / a0, b1 = 2 * (k * k - vh) / a0, b2 = (vh - vb * k / q + k * k) / a0, a1 = 2 * (k * k - 1) / a0, a2 = (1 - k / q + k * k) / a0;
            k = Math.Tan(Math.PI * 38.13547087602444 / fs); q = 0.5003270373238773;
            double c = 1 + k / q + k * k, d1 = 2 * (k * k - 1) / c, d2 = (1 - k / q + k * k) / c;
            int hop = s.Rate / 10, blocks = s.L.Length / hop;
            if (blocks < 4) return double.NegativeInfinity;
            var power = new double[blocks];
            foreach (float[] x in new[] { s.L, s.R })
            {
                double x1 = 0, x2 = 0, y1 = 0, y2 = 0, z1 = 0, z2 = 0;
                for (int i = 0; i < blocks * hop; i++)
                {
                    double v = x[i], y = b0 * v + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2, z = y - 2 * y1 + y2 - d1 * z1 - d2 * z2;
                    x2 = x1; x1 = v; y2 = y1; y1 = y; z2 = z1; z1 = z;
                    power[i / hop] += z * z;
                }
            }
            Func<double, double> lufs = p => -0.691 + 10 * Math.Log10(p + 1e-12);
            var m = Enumerable.Range(0, blocks - 3).Select(i => (power[i] + power[i + 1] + power[i + 2] + power[i + 3]) / (4.0 * hop)).Where(p => lufs(p) > -70).ToList();
            if (m.Count == 0) return double.NegativeInfinity;
            double gate = lufs(m.Average()) - 10;
            return lufs(m.Where(p => lufs(p) > gate).Average());
        }

        // ---- Tone

        const int Frame = 16384;

        /// <summary>How the sound is spread over 28 bands of a third of an octave, in decibels.</summary>
        static double[] Tone(Sound2 s)
        {
            var frames = new double[s.L.Length / Frame][];
            Parallel.For(0, frames.Length, f =>
            {
                var x = new double[Frame];
                for (int i = 0; i < Frame; i++) x[i] = (s.L[f * Frame + i] + s.R[f * Frame + i]) / 2;
                frames[f] = Bands(x, s.Rate);
            });
            return Spread(frames);
        }

        /// <summary>The same for a WAV, read a piece at a time.</summary>
        static double[] Tone(string wav)
        {
            int rate = 0, channels = 1, at = 0;
            var x = new double[Frame];
            var frames = new List<double[]>();
            AudioFile.Read(wav, (r, c) => { rate = r; channels = c; }, (y, n) =>
            {
                for (int i = 0; i + channels <= n; i += channels)
                {
                    x[at++] = (y[i] + y[i + (channels > 1 ? 1 : 0)]) / 2;
                    if (at == Frame) { frames.Add(Bands(x, rate)); at = 0; }
                }
            });
            return Spread(frames);
        }

        /// <summary>The power in each band of one frame, and then its whole power.</summary>
        static double[] Bands(double[] x, int rate)
        {
            double[] re = new double[Frame], im = new double[Frame], bands = new double[29];
            for (int i = 0; i < Frame; i++) { re[i] = x[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Frame)); bands[28] += x[i] * x[i]; }
            Spectrum.Fft(re, im);
            for (int i = 1; i < Frame / 2; i++)
            {
                double f = i * (double)rate / Frame;
                int b = f < 25 ? -1 : (int)Math.Floor(3 * Math.Log(f / 25, 2) + 1e-9);
                if (b >= 0 && b < 28) bands[b] += re[i] * re[i] + im[i] * im[i];
            }
            return bands;
        }

        /// <summary>Only the frames that are not quiet count.</summary>
        static double[] Spread(IList<double[]> frames)
        {
            double least = frames.Max(f => f[28]) / 300;
            var bands = Enumerable.Range(0, 28).Select(b => frames.Where(f => f[28] >= least).Sum(f => f[b])).ToList();
            double all = bands.Sum();
            return bands.Select(b => 10 * Math.Log10(b / all + 1e-9)).ToArray();
        }

        static double Curve(double[] tone, double f)
        {
            double at = 3 * Math.Log(Math.Max(f, 1) / 25, 2) - 0.5;
            int i = (int)Math.Floor(at);
            double db = at <= 0 ? tone[0] : at >= 27 ? tone[27] : tone[i] + (tone[i + 1] - tone[i]) * (at - i);
            return Math.Pow(10, db / 20);
        }

        /// <summary>Filters the whole sound, and its sides (what differs between left and right) once more, without shifting anything in time.</summary>
        static void Shape(Sound2 s, Func<double, double> all, Func<double, double> sides, Action check)
        {
            const int N = 65536, Reach = N / 4, Step = N - 2 * Reach;
            double[] mid = Smooth(all, s.Rate, N, Reach), side = Smooth(f => all(f) * sides(f), s.Rate, N, Reach);
            int length = s.L.Length, blocks = (length + Step - 1) / Step;
            float[] l = new float[length], r = new float[length];
            Parallel.For(0, blocks, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, b =>
            {
                double[] re = new double[N], im = new double[N];
                int from = b * Step - Reach;
                for (int i = 0; i < N; i++)
                {
                    int p = from + i;
                    if (p < 0 || p >= length) continue;
                    re[i] = (s.L[p] + s.R[p]) / 2; im[i] = (s.L[p] - s.R[p]) / 2;
                }
                Spectrum.Fft(re, im);
                // Two real sounds in one transform: the middle is its even part and the sides are its odd part.
                for (int i = 0; i <= N / 2; i++)
                {
                    int j = (N - i) % N;
                    double mr = (re[i] + re[j]) / 2 * mid[i], mi = (im[i] - im[j]) / 2 * mid[i], sr = (im[i] + im[j]) / 2 * side[i], si = (re[j] - re[i]) / 2 * side[i];
                    re[i] = mr - si; im[i] = mi + sr;
                    re[j] = mr + si; im[j] = sr - mi;
                }
                Spectrum.Fft(im, re); // swapped, this goes back
                for (int i = Reach; i < Reach + Step; i++)
                {
                    int p = from + i;
                    if (p >= length) break;
                    l[p] = (float)((re[i] + im[i]) / N); r[p] = (float)((re[i] - im[i]) / N);
                }
            });
            check();
            s.L = l; s.R = r;
        }

        /// <summary>The same curve for a filter that reaches only so many samples to either side.</summary>
        static double[] Smooth(Func<double, double> gain, int rate, int n, int reach)
        {
            double[] re = new double[n], im = new double[n];
            for (int i = 0; i < n; i++) re[i] = gain(Math.Min(i, n - i) * (double)rate / n);
            Spectrum.Fft(im, re);
            for (int i = 0; i < n; i++)
            {
                int d = Math.Min(i, n - i);
                re[i] *= d >= reach ? 0 : (0.5 + 0.5 * Math.Cos(Math.PI * d / reach)) / n;
                im[i] = 0;
            }
            Spectrum.Fft(re, im);
            return re;
        }

        // ---- Limiter

        /// <summary>Turns peaks down in three passes, slow to fast. Returns by how many decibels it does so in the hardest 1% of the song.</summary>
        static double Limit(Sound2 x, double top, Action check)
        {
            int n = x.L.Length;
            var total = new float[n];
            for (int i = 0; i < n; i++) total[i] = 1;
            foreach (double[] pass in new[] { new[] { 60, 1.4 }, new[] { 6, 1.0 }, new[] { 2, 1.0 } })
            {
                check();
                float[] g = Peaks(x, (float)(top * pass[1]));
                for (int i = 0; i < n; i++) g[i] = (float)Math.Min(1, top * pass[1] / Math.Max(g[i], 1e-9));
                g = Slowest(g, (int)(x.Rate * pass[0] / 1000));
                for (int i = 0; i < n; i++) { x.L[i] *= g[i]; x.R[i] *= g[i]; total[i] *= g[i]; }
            }
            var some = new List<float>();
            for (int i = 0; i < n; i += 100) some.Add(total[i]);
            some.Sort();
            return -20 * Math.Log10(some[some.Count / 100]);
        }

        const int Between = 4, Side = 16;
        static readonly float[][] fine = Enumerable.Range(1, Between - 1).Select(p => Enumerable.Range(0, 2 * Side).Select(k =>
        {
            double d = k - (Side - 1) - p / (double)Between, w = Math.Cos(Math.PI * d / (2 * Side));
            return (float)(Math.Sin(Math.PI * d) / (Math.PI * d) * w * w);
        }).ToArray()).ToArray();

        /// <summary>The highest peak around every sample, also between samples. Where the sound is far below the limit it is only estimated.</summary>
        static float[] Peaks(Sound2 x, float limit)
        {
            int n = x.L.Length;
            const int Block = 1 << 14;
            var found = new float[n];
            float near = limit * 0.4f;
            Parallel.For(0, (n + Block - 1) / Block, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, b =>
            {
                int from = b * Block, to = Math.Min(n, from + Block);
                foreach (float[] c in new[] { x.L, x.R })
                {
                    float before = 0;
                    for (int i = Math.Max(0, from - 1); i < to; i++)
                    {
                        float here = Math.Abs(c[i]), gap = 0;
                        if (Math.Max(here, i + 1 < n ? Math.Abs(c[i + 1]) : 0) >= near)
                            for (int p = 0; p < fine.Length; p++)
                            {
                                float sum = 0;
                                float[] h = fine[p];
                                int start = i - (Side - 1);
                                if (start >= 0 && start + h.Length <= n) for (int k = 0; k < h.Length; k++) sum += c[start + k] * h[k];
                                else for (int k = 0; k < h.Length; k++) if (start + k >= 0 && start + k < n) sum += c[start + k] * h[k];
                                gap = Math.Max(gap, Math.Abs(sum));
                            }
                        if (i >= from) found[i] = Math.Max(found[i], Math.Max(here, Math.Max(before, gap)));
                        before = gap;
                    }
                }
            });
            return found;
        }

        /// <summary>The lowest gain within n samples to either side, smoothed over no more than that, so that it is always low enough in time.</summary>
        static float[] Slowest(float[] g, int n)
        {
            int length = g.Length;
            var low = new float[length];
            int room = 2 * n + 4, head = 0, tail = 0; // the places that can still be the lowest, going round in a ring
            var queue = new int[room];
            for (int i = 0; i < length + n; i++)
            {
                if (i < length) { while (tail > head && g[queue[(tail - 1) % room]] >= g[i]) tail--; queue[tail++ % room] = i; }
                int at = i - n;
                if (at < 0) continue;
                while (queue[head % room] < at - n) head++;
                low[at] = g[queue[head % room]];
            }
            Average(low, g, n / 2);
            Average(g, low, n - n / 2);
            return low;
        }

        static void Average(float[] x, float[] y, int side)
        {
            Func<int, float> at = i => x[Math.Max(0, Math.Min(x.Length - 1, i))];
            double sum = 0;
            for (int i = -side; i <= side; i++) sum += at(i);
            for (int i = 0; i < x.Length; i++)
            {
                y[i] = (float)(sum / (2 * side + 1));
                sum += (i + side + 1 < x.Length ? x[i + side + 1] : x[x.Length - 1]) - (i - side > 0 ? x[i - side] : x[0]);
            }
        }

        static void Write(string file, Sound2 s)
        {
            var noise = new Random(1);
            AudioFile.Write(file, s.L.Length, i => s.L[i] + (noise.NextDouble() - noise.NextDouble()) / 16777216, i => s.R[i] + (noise.NextDouble() - noise.NextDouble()) / 16777216, s.Rate);
        }
    }
}
