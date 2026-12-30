using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SunoToAbleton
{
    /// <summary>One sample in an instrument, and the keys and velocities that play it.</summary>
    class Zone
    {
        public string Name, File, Relative;
        public int Root = 60, KeyMin, KeyMax = 127, VelMin = 1, VelMax = 127, Rate;
        public long Frames;
        public double PeakDb, VolumeDb;
        public bool Drum;
        /// <summary>How much of a drum sample's volume follows the velocity.</summary>
        public const double HitDepth = 0.75;
        /// <summary>
        /// How many copies of a drum sample there are, from soft to hard. Live's own link from velocity to volume can play
        /// a hit louder than its sample, so each strength has its own copy instead and nothing goes over the level set here.
        /// </summary>
        public const int Strengths = 6;
        public static int StrengthOf(int velocity) { return Math.Max(0, Math.Min(Strengths - 1, (velocity - 1) * Strengths / 127)); }
        public static double LevelOf(int strength) { return 1 - HitDepth * (1 - (strength + 1.0) / Strengths); }
    }

    /// <summary>A part of the song rebuilt as notes that play short cuts of its own audio.</summary>
    class Rebuilt
    {
        public List<Zone> Zones = new List<Zone>();
        public List<Note> Notes = new List<Note>();
        /// <summary>The key each zone was cut for: its pad on the drums.</summary>
        public List<int> Keys = new List<int>();
        /// <summary>The highest key of the music. Notes above it only trigger cuts, for keys with more moments than there are velocities.</summary>
        public int HighestKey = 127;
        /// <summary>For drums: the cut that shows each pad's sound best.</summary>
        public Dictionary<int, Zone> Typical = new Dictionary<int, Zone>();
        /// <summary>How alike the rebuilt part and the original are over time and pitch, where 1 is the same.</summary>
        public double Likeness;
        /// <summary>What to turn the track to, so that it is as loud as the original.</summary>
        public double Volume = 1;
        /// <summary>How many seconds before its note each cut starts. The track has to play that much early.</summary>
        public double Early;
        /// <summary>How much of the time the original is sounding but the rebuilt part has dropped out, from 0 to 1.</summary>
        public double Gaps;
        /// <summary>How much of the time the rebuilt part is far louder than it should be, from 0 to 1.</summary>
        public double Bursts;
        /// <summary>Without stutter or stray noises, so good enough to stand in for the stem.</summary>
        public bool Clean { get { return Likeness >= 0.7 && Gaps < 0.03 && Bursts < 0.01; } }
    }

    /// <summary>
    /// Cuts single hits and notes out of a stem, using its MIDI to know where they are. Every key gets a few takes,
    /// quietest first, and each note's velocity picks the take that sounds most like that moment of the song.
    /// </summary>
    class Cutter
    {
        public const int Window = 1024, Windows = 4;
        const double LongestNote = 12;
        const double Together = 0.06; // beats
        const double Unlike = 0.15, LevelOff = 3, OffPitch = 0.1; // how far a take may be from a moment it stands in for: mean band difference, dB, and how different the notes in it are

        class Event { public Note Note; public int At; public double Free, Loud; public List<float[]> Whole, Pitches; public List<int> Drums; }
        class Take { public Event From; public double Loud, Seconds; }

        float[] mono; // the stem at about 22 kHz, enough to compare by
        int rate, wavRate, wavChannels;
        int softest = 2; // the lowest velocity that plays a cut. Below it are the notes that a cut already has in it
        bool hits;       // drums, not notes
        double before, fadeIn, fadeOut; // seconds a cut starts early, and its fades
        double quiet, quietDb; // below this the stem counts as silent

        /// <param name="secondsAt">Turns a beat in the MIDI into seconds in the file.</param>
        /// <returns>Null when there is nothing clean enough to cut.</returns>
        public static Rebuilt Rebuild(string wav, List<Note> notes, Func<double, double> secondsAt, bool drums, bool chords, string folder, string relative)
        {
            // One note's cut fades out exactly while the next one's fades in, so two neighbours join up as they were in the stem.
            var c = drums ? new Cutter { before = 0.003, fadeIn = 0.001, fadeOut = 0.010, softest = 1, hits = true } : new Cutter { before = 0.005, fadeIn = 0.005, fadeOut = 0.005 };
            c.Load(wav);
            return c.Make(wav, notes.OrderBy(n => n.Beat).ToList(), secondsAt, drums, chords, folder, relative);
        }

        /// <summary>A sound file as one channel at about 22 kHz.</summary>
        public static float[] Mono(string wav, out int rate)
        {
            var c = new Cutter();
            c.Load(wav);
            rate = c.rate;
            return c.mono;
        }

        void Load(string wav)
        {
            var kept = new List<float>();
            int step = 1, filled = 0; float sum = 0;
            AudioFile.Read(wav, (r, c) => { wavRate = r; wavChannels = c; step = Math.Max(1, (int)Math.Round(r / 22050.0)); }, (s, n) =>
            {
                for (int i = 0; i < n; i++)
                {
                    sum += s[i];
                    if (++filled == step * wavChannels) { kept.Add(sum / filled); sum = 0; filled = 0; }
                }
            });
            mono = kept.ToArray();
            rate = wavRate / step;
            var levels = Enumerable.Range(0, mono.Length / Window).Select(i => Level(i * Window, Window)).OrderBy(l => l).ToList();
            // 26 dB under the loud parts. A part that hardly plays is silent nine tenths of the time, so its loudest moments count too.
            quiet = levels.Count == 0 ? 0 : Math.Max(levels[levels.Count * 9 / 10], levels[(int)(levels.Count * 0.995)] / 6) / 20;
            quietDb = 20 * Math.Log10(1e-5 + quiet);
        }

        Rebuilt Make(string wav, List<Note> notes, Func<double, double> secondsAt, bool drums, bool chords, string folder, string relative)
        {
            // Notes that start together are one moment in the stem and can't be cut apart, so one cut plays all of them.
            List<Note> all = notes;
            if (drums) notes = OnePerMoment(all = Heard(all, secondsAt));
            else notes = Fill(LowestOnly(notes), secondsAt);
            var events = Events(notes, secondsAt);
            var takes = new SortedDictionary<int, List<Take>>();
            var result = new Rebuilt { Early = before };
            var instead = new Dictionary<Event, int>(); // moments whose cut sits on a key above the music
            if (!drums && events.Count > 0)
            {
                // Every moment plays its own cut, so the part comes out as it was. Velocity can only tell so many cuts on a key
                // apart, so the ones that don't fit go on keys that the music doesn't use.
                int most = 128 - softest, highest = Math.Max(events.Max(e => e.Note.Key), all.Max(n => n.Key));
                var over = new List<Event>();
                foreach (var key in events.GroupBy(e => e.Note.Key))
                {
                    takes[key.Key] = key.Take(most).Select(e => new Take { From = e, Loud = e.Loud, Seconds = e.Free }).OrderBy(t => t.Loud).ToList();
                    over.AddRange(key.Skip(most));
                }
                if (over.Count > (127 - highest) * most) { takes.Clear(); foreach (var key in events.GroupBy(e => e.Note.Key)) takes[key.Key] = Closest(key.ToList()); }
                else for (int i = 0, spare = 127; i < over.Count; i += most, spare--)
                {
                    var some = over.Skip(i).Take(most).ToList();
                    takes[spare] = some.Select(e => new Take { From = e, Loud = e.Loud, Seconds = e.Free }).OrderBy(t => t.Loud).ToList();
                    foreach (Event e in some) instead[e] = spare;
                    result.HighestKey = highest;
                }
            }
            if (drums) takes = OnSparePads(events, all, instead);
            if (takes.Count == 0) return null;

            int[] roots = takes.Keys.Where(k => k <= result.HighestKey).ToArray();
            var played = new List<KeyValuePair<Event, Take>>();
            var shiftOf = new List<double>();
            foreach (Event e in events)
            {
                int spare;
                bool above = instead.TryGetValue(e, out spare);
                int root = above ? spare : drums ? e.Note.Key : roots.OrderBy(r => Math.Abs(r - e.Note.Key)).ThenBy(r => r).First();
                List<Take> choice = takes[root];
                int best = choice.FindIndex(t => t.From == e), own = best;
                if (own < 0) best = 0;
                Func<Take, double> off = t => Misfit(e, t.From);
                for (int i = 1; own < 0 && i < choice.Count; i++) if (off(choice[i]) < off(choice[best])) best = i;
                Note n = e.Note;
                n.Velocity = (VelMin(best, choice.Count) + VelMin(best + 1, choice.Count) - 1) / 2;
                result.Notes.Add(n);
                played.Add(new KeyValuePair<Event, Take>(e, choice[best]));
                shiftOf.Add(above ? 1 : Math.Pow(2, (e.Note.Key - root) / 12.0));
            }
            if (chords) result.Notes.AddRange(RestOfChords(all, result.Notes));
            for (int i = 0; i < played.Count; i++)
            {
                int key;
                if (!instead.TryGetValue(played[i].Key, out key)) continue;
                Note music = result.Notes[i], trigger = music;
                music.Velocity = 1; trigger.Key = key;
                result.Notes[i] = trigger;
                if (!drums) result.Notes.Add(music);
            }
            if (drums) result.Notes.AddRange(all);
            Compare(result, Render(played, shiftOf, secondsAt));
            Write(result, wav, takes, roots, drums, folder, relative);
            if (drums) FindTypical(result, events, all, takes);
            return result;
        }

        int VelMin(int take, int takes) { return softest + (128 - softest) * take / takes; }

        /// <summary>
        /// Leaves out the hits that Suno's MIDI has but the stem doesn't: those where the drum's own part of the
        /// sound, such as the top end for a hi-hat, doesn't get louder or is far quieter than that drum usually is.
        /// </summary>
        List<Note> Heard(List<Note> notes, Func<double, double> secondsAt)
        {
            const int Size = 512, Count = 26;
            var kept = new List<Note>();
            float[] deep = Deep(mono, rate);
            Func<Note, double> loudness = n =>
            {
                int at = Math.Max(0, (int)(secondsAt(n.Beat) * rate));
                return Enumerable.Range(at, rate / 10).Where(i => i < mono.Length).Sum(i => (double)mono[i] * mono[i]);
            };
            // Some notes come after the drums have ended.
            double silent = notes.Count == 0 ? 0 : notes.Max(loudness) / 10000;
            notes = notes.Where(n => loudness(n) > silent).ToList();
            foreach (var drum in notes.GroupBy(n => n.Key))
            {
                bool low = drum.Key < 38 || drum.Key == 41 || drum.Key == 43 || drum.Key == 45, top = drum.Key == 42 || drum.Key == 44 || drum.Key == 46 || drum.Key >= 49;
                int from = low ? 5 : top ? 21 : 14, to = low ? 12 : top ? Count : 23;
                Func<int, double> level = at => at < 0 ? -60 : 20 * Spectrum.Bands(mono, at, Size, Count).Skip(from).Take(to - from).Max();
                var hits = drum.Select(n =>
                {
                    int at = (int)(secondsAt(n.Beat) * rate);
                    double was = Math.Min(level(at - Size - rate / 100), level(at - Size - rate / 50)), now = Enumerable.Range(0, 4).Max(i => level(at + i * Size / 4));
                    // A kick's waves are too long for one short look, so its strength is the whole of its first 0.1 seconds.
                    double strength = !low ? now : 10 * Math.Log10(1e-9 + Enumerable.Range(Math.Max(0, at), rate / 10).Where(i => i < deep.Length).Sum(i => (double)deep[i] * deep[i]) / (rate / 10));
                    return new { Note = n, Rise = now - was, Now = now, Strength = strength };
                }).ToList();
                double usual = hits.Select(h => h.Now).OrderBy(v => v).ElementAt(hits.Count * 8 / 10);
                double strong = hits.Select(h => h.Strength).OrderBy(v => v).ElementAt(hits.Count * 8 / 10);
                foreach (var h in hits.Where(h => h.Rise >= 3 && h.Now > usual - 18))
                {
                    // Suno's velocities say little about how loud a hit is, so go by the stem.
                    Note n = h.Note;
                    double loud = Math.Pow(10, Math.Max(-12, Math.Min(0, h.Strength - strong)) / 20);
                    n.Velocity = Math.Max(1, (int)Math.Round(127 * (1 - (1 - loud) / Zone.HitDepth)));
                    kept.Add(n);
                }
            }
            return kept.OrderBy(n => n.Beat).ToList();
        }

        static readonly int[] Strongest = { 36, 38, 40, 39, 49, 51, 41, 43, 45, 47, 50, 37, 46, 48, 42, 44 };

        /// <summary>
        /// Drums that hit together can't be cut apart either. The strongest one plays the cut, which has the others in it.
        /// </summary>
        static List<Note> OnePerMoment(List<Note> notes)
        {
            var kept = new List<Note>();
            foreach (Note n in notes)
            {
                if (kept.Count == 0 || n.Beat - kept[kept.Count - 1].Beat > Together) { kept.Add(n); continue; }
                Note strongest = kept[kept.Count - 1];
                if (Array.IndexOf(Strongest, n.Key) < Array.IndexOf(Strongest, strongest.Key)) strongest.Key = n.Key;
                kept[kept.Count - 1] = strongest;
            }
            return kept;
        }

        /// <summary>Finds which cut shows each drum best.</summary>
        void FindTypical(Rebuilt result, List<Event> events, List<Note> all, SortedDictionary<int, List<Take>> takes)
        {
            var zoneOf = takes.SelectMany(k => k.Value).Zip(result.Zones, (t, z) => new { t.From, z }).ToDictionary(x => x.From, x => x.z);
            var cut = events.Where(zoneOf.ContainsKey).ToList();
            foreach (Event e in cut) e.Drums = all.Where(n => Math.Abs(n.Beat - e.Note.Beat) <= Together + 1e-6).Select(n => n.Key).Distinct().ToList();
            foreach (int pad in all.Select(n => n.Key).Distinct())
            {
                var with = cut.Where(e => e.Drums.Contains(pad)).ToList();
                var alone = with.Where(e => e.Drums.Count == 1).ToList();
                if (alone.Count > 0) with = alone;
                if (with.Count > 0) result.Typical[pad] = zoneOf[with.OrderBy(e => e.Loud).ElementAt(with.Count / 2)];
            }
        }

        /// <summary>
        /// Puts the cuts of the drums on pads that the music doesn't use. The notes on the other pads stay as Suno wrote them, for
        /// the kits. When there are more moments than room, the hi-hats share cuts.
        /// </summary>
        SortedDictionary<int, List<Take>> OnSparePads(List<Event> events, List<Note> music, Dictionary<Event, int> pads)
        {
            var takes = new SortedDictionary<int, List<Take>>();
            int most = 128 - softest;
            var spare = Enumerable.Range(36, 16).Where(p => !music.Any(n => n.Key == p)).Reverse().ToList();
            if (spare.Count == 0) spare.Add(51);
            var order = events.OrderBy(e => Array.IndexOf(Strongest, e.Note.Key)).ThenBy(e => e.Note.Beat).ToList();
            var own = order.Take(spare.Count * most).ToList();
            for (int i = 0; i * most < own.Count; i++)
            {
                var some = own.Skip(i * most).Take(most).ToList();
                takes[spare[i]] = some.Select(e => new Take { From = e, Loud = e.Loud, Seconds = e.Free }).OrderBy(t => t.Loud).ToList();
                foreach (Event e in some) pads[e] = spare[i];
            }
            foreach (Event e in order.Skip(own.Count)) pads[e] = pads[own.OrderBy(o => (o.Note.Key == e.Note.Key ? 0 : 5) + Misfit(e, o)).First()];
            return takes;
        }

        /// <summary>
        /// The notes above the lowest one of each chord. The cut already has them in it, so they get a velocity that no cut
        /// answers to. They are there for the other sounds on the knob, which play one note at a time.
        /// </summary>
        static List<Note> RestOfChords(List<Note> all, List<Note> playing)
        {
            var rest = new List<Note>();
            int i = 0;
            foreach (Note n in all)
            {
                while (i + 1 < playing.Count && playing[i + 1].Beat <= n.Beat + 1e-6) i++;
                if (playing.Count == 0 || Math.Abs(playing[i].Beat - n.Beat) > 0.07 || playing[i].Key == n.Key) continue;
                Note r = n;
                r.Beat = playing[i].Beat; r.Length = playing[i].Length; r.Velocity = 1;
                rest.Add(r);
            }
            return rest;
        }

        static List<Note> LowestOnly(List<Note> notes)
        {
            var kept = new List<Note>();
            foreach (Note n in notes)
            {
                if (kept.Count == 0 || n.Beat - kept[kept.Count - 1].Beat > 0.06) kept.Add(n);
                else if (n.Key < kept[kept.Count - 1].Key) { Note low = n; low.Beat = kept[kept.Count - 1].Beat; kept[kept.Count - 1] = low; }
            }
            return kept;
        }

        /// <summary>
        /// Suno's MIDI misses a few notes. Adds one, at the pitch of the note before, wherever the stem carries on without it.
        /// When a lot is missing the MIDI doesn't describe the stem, so it is left as it is.
        /// </summary>
        List<Note> Fill(List<Note> notes, Func<double, double> secondsAt)
        {
            const double Step = 0.05, Shortest = 0.2;
            var added = new List<Note>();
            double sounding = 0, missing = 0;
            for (int i = 0; i < notes.Count; i++)
            {
                double begin = secondsAt(notes[i].Beat), perBeat = secondsAt(notes[i].Beat + 1) - begin;
                double next = i + 1 < notes.Count ? secondsAt(notes[i + 1].Beat) : mono.Length / (double)rate - 0.3;
                double from = begin; // where the note now sounding began
                bool on = true; int silent = 0, loud = 0;
                for (double t = begin; t < next - Step; t += Step)
                {
                    bool heard = Level((int)(t * rate), (int)(Step * rate)) > quiet * 2;
                    if (heard) { sounding += Step; loud++; silent = 0; } else { silent++; loud = 0; }
                    if (silent > 6) on = false;
                    bool again = !on && loud * Step >= Shortest, tooLong = on && t - from > LongestNote - 0.5;
                    if (!again && !tooLong) { if (from != begin && heard) missing += Step; continue; }
                    double start = again ? t - (loud - 1) * Step : t;
                    if (next - start < Shortest) continue;
                    added.Add(new Note { Beat = notes[i].Beat + (start - begin) / perBeat, Length = Shortest / perBeat, Key = notes[i].Key, Velocity = notes[i].Velocity });
                    from = start; on = true; silent = 0;
                    missing += loud * Step;
                }
            }
            if (missing > sounding * 0.25) return notes;
            return notes.Concat(added).OrderBy(n => n.Beat).ToList();
        }

        // ---- Notes for a stem that has no MIDI, or whose MIDI doesn't fit it

        /// <summary>Finds the notes of a stem by listening. Each starts where the sound changes, so that its cuts put the stem back together.</summary>
        /// <param name="beatAt">Turns seconds in the file into a beat.</param>
        /// <param name="kit">Whether it is a drum kit, whose hits go on the pads of a kick, a snare and a hi-hat.</param>
        /// <param name="pitched">Whether it plays notes. If not, brighter sounds only go on higher keys.</param>
        public static List<Note> NotesIn(string wav, Func<double, double> beatAt, bool kit, bool pitched)
        {
            var c = new Cutter();
            c.Load(wav);
            return kit ? c.KitHits(beatAt) : c.Starts().Select(s =>
            {
                double at = s / (double)c.rate, key = -1;
                if (pitched) key = PitchAt(c.mono, c.rate, at + 0.04);
                if (key < 0) key = pitched ? c.LowestClear(s) : c.Brightness(s);
                return new Note { Beat = beatAt(at), Length = 0.25, Key = Math.Max(24, Math.Min(96, (int)Math.Round(key))), Velocity = 100 };
            }).ToList();
        }

        const int Hop = 256, Look = 512, Rows = 26;

        /// <summary>The moments where something new sounds, as places in the stem.</summary>
        List<int> Starts()
        {
            var rows = Enumerable.Range(0, Math.Max(0, (mono.Length - Look) / Hop)).Select(i => Spectrum.Bands(mono, i * Hop, Look, Rows)).ToList();
            return Rises(rows, 0, Rows, 0.10).Where(i => Level(i * Hop, rate / 10) > quiet / 2).Select(Begins).ToList();
        }

        /// <summary>The rows where the bands from one to another get louder at once, more than they do around that moment.</summary>
        static List<int> Rises(List<float[]> rows, int from, int to, double least, double over = 1.8)
        {
            const int Near = 20, Apart = 6; // about 0.25 and 0.07 seconds
            var up = new double[rows.Count];
            for (int i = 2; i < up.Length; i++)
                for (int b = from; b < to; b++) up[i] += Math.Max(0, rows[i][b] - Math.Max(rows[i - 2][b], -1)) / (to - from);
            var found = new List<int>();
            for (int i = 2; i < up.Length; i++)
            {
                int a = Math.Max(0, i - Near), z = Math.Min(up.Length, i + Near + 1);
                double around = 0;
                bool top = true;
                for (int k = a; k < z; k++) { around += up[k]; if (Math.Abs(k - i) <= 3 && (up[k] > up[i] || up[k] == up[i] && k < i)) top = false; }
                if (!top || up[i] < least || up[i] < around / (z - a) * over) continue;
                if (found.Count > 0 && i - found[found.Count - 1] < Apart) { if (up[i] > up[found[found.Count - 1]]) found[found.Count - 1] = i; continue; }
                found.Add(i);
            }
            return found;
        }

        /// <summary>The exact place where the sound of a row starts: where its waves grow the most.</summary>
        int Begins(int row)
        {
            int step = Math.Max(1, rate / 1000), best = row * Hop;
            double most = 0;
            for (int at = Math.Max(step * 4, (row - 1) * Hop); at < Math.Min(mono.Length - step * 4, (row + 2) * Hop); at += step)
            {
                double grows = Level(at, step * 4) - Level(at - step * 4, step * 4);
                if (grows > most) { most = grows; best = at; }
            }
            return best;
        }

        /// <summary>The lowest of the notes that sound clearly at a moment.</summary>
        int LowestClear(int at)
        {
            float[] heard = Spectrum.Semitones(mono, at, 4096, rate);
            float most = heard.Max();
            return 24 + Array.FindIndex(heard, h => h >= most * 0.6f);
        }

        /// <summary>A key for a sound without a pitch: one of five, from dull to bright.</summary>
        int Brightness(int at)
        {
            double[] power = Spectrum.Power(mono, at, 2048);
            double sum = 1e-12, by = 0;
            for (int k = 1; k < 1024; k++) { double p = Math.Sqrt(power[k]); sum += p; by += p * Math.Log(k * (double)rate / 2048, 2); }
            return 48 + 5 * (int)Math.Max(0, Math.Min(4, Math.Round((by / sum - 8.5) / 1.0)));
        }

        /// <summary>The kicks, snares and hi-hats of a drum stem.</summary>
        List<Note> KitHits(Func<double, double> beatAt)
        {
            var rows = Enumerable.Range(0, Math.Max(0, (mono.Length - Look) / Hop)).Select(i => Spectrum.Bands(mono, i * Hop, Look, Rows)).ToList();
            var notes = new List<Note>();
            // The upper half of the sound shows every hit, also a hi-hat on top of a kick that still rings.
            List<int> at = Rises(rows, Rows / 2, Rows, 0.08, 1.3).Where(i => Level(i * Hop, rate / 10) > quiet / 2).ToList();
            if (at.Count == 0) return notes;
            float[] deep = Deep(mono, rate);
            Func<int, int, double> low = (from, count) => { double sum = 0; for (int i = Math.Max(0, from); i < Math.Min(deep.Length, from + count); i++) sum += deep[i] * deep[i]; return 10 * Math.Log10(1e-9 + sum / count); };
            Func<int, int, double, double, double> band = (row, count, from, to) =>
            {
                double sum = 0;
                for (int r = Math.Max(0, row); r < row + count; r++)
                {
                    double[] power = Spectrum.Power(mono, r * Hop, Look);
                    for (int k = (int)(from * Look / rate); k <= Math.Min(Look / 2 - 1, (int)(to * Look / rate)); k++) sum += power[k];
                }
                return 10 * Math.Log10(1e-6 + sum / count);
            };
            var hit = at.Select(r => new { Row = r, Low = low(r * Hop, rate / 12), Before = low(r * Hop - rate / 25, rate / 28), Mid = band(r, 5, 800, 4500), Calm = band(r - 4, 2, 800, 4500), Rest = band(r + 3, 6, 1500, 6000), High = band(r, 4, 7000, 11000) }).ToList();
            Func<IEnumerable<double>, double, double> part = (v, p) => { var o = v.OrderBy(x => x).ToList(); return o[Math.Min(o.Count - 1, (int)(o.Count * p))]; };
            double lows = part(hit.Select(h => h.Low), 0.9), mids = part(hit.Select(h => h.Mid), 0.95), rests = part(hit.Select(h => h.Rest), 0.95), highs = part(hit.Select(h => h.High), 0.8);
            foreach (var h in hit)
            {
                bool kick = h.Low > lows - 8 && h.Low - h.Before > 4, snare = h.Mid > mids - 7 && h.Rest > rests - 7 && h.Mid - h.Calm > 3;
                double beat = beatAt(Begins(h.Row) / (double)rate);
                if (kick) notes.Add(new Note { Beat = beat, Length = 0.2, Key = 36, Velocity = 100 });
                if (snare) notes.Add(new Note { Beat = beat, Length = 0.2, Key = 38, Velocity = 100 });
                if (h.High > highs - 14 || !kick && !snare) notes.Add(new Note { Beat = beat, Length = 0.2, Key = 42, Velocity = 100 });
            }
            return notes;
        }

        List<Event> Events(List<Note> notes, Func<double, double> secondsAt)
        {
            var events = new List<Event>();
            for (int i = 0; i < notes.Count; i++)
            {
                Note n = notes[i];
                int next = i + 1;
                while (next < notes.Count && notes[next].Beat <= n.Beat + Together) next++;
                double nextBeat = next < notes.Count ? notes[next].Beat : n.Beat + 16;
                int at = (int)(secondsAt(n.Beat) * rate);
                if (at < 0 || at + Window * Windows >= mono.Length) continue;
                n.Length = Held(n, nextBeat, secondsAt);
                double free = secondsAt(n.Beat + n.Length) - secondsAt(n.Beat);
                events.Add(new Event { Note = n, At = at, Loud = Level(at, rate / 8), Free = free, Whole = Whole(at, free), Pitches = hits ? null : Pitches(at, free) });
            }
            return events;
        }

        /// <summary>
        /// Suno's notes often end while the stem is still sounding, which would leave a hole.
        /// Holds each one until the stem falls silent, or the next note takes over.
        /// </summary>
        double Held(Note n, double nextBeat, Func<double, double> secondsAt)
        {
            double begin = secondsAt(n.Beat), last = Math.Min(secondsAt(nextBeat), begin + LongestNote);
            double perBeat = secondsAt(n.Beat + 1) - begin, end = last;
            int step = rate / 50;
            double silence = hits ? quiet / 8 : quiet; // a drum's soft tail is all there is between two hits
            while (end > begin + 0.05 && Level((int)(end * rate) - step, step) < silence) end -= 0.02;
            return Math.Max(0.05, end - begin) / perBeat;
        }

        /// <summary>
        /// Enough takes that every moment one key plays has a take close to it. The longest moments go first,
        /// because a take can stand in for a shorter moment but would leave a hole in a longer one.
        /// </summary>
        List<Take> Closest(List<Event> events)
        {
            var takes = new List<Take>();
            var longestFirst = events.OrderByDescending(e => e.Whole.Count).ToList();
            for (double fine = 1; ; fine *= 1.1) // velocity picks the take, so there can't be more takes than velocities
            {
                takes.Clear();
                foreach (Event e in longestFirst)
                    if (takes.Count <= 128 - softest && takes.All(t => Misfit(e, t.From) > fine)) takes.Add(new Take { From = e, Loud = e.Loud, Seconds = e.Free });
                if (takes.Count <= 128 - softest) break;
            }
            return takes.OrderBy(t => t.Loud).ToList();
        }

        /// <summary>How badly one moment of the stem would stand in for another. Up to 1 is fine.</summary>
        double Misfit(Event wanted, Event instead)
        {
            if (wanted == instead) return 0;
            double bands = 0, level = 0;
            int both = Math.Min(wanted.Whole.Count, instead.Whole.Count), missing = wanted.Whole.Count - both;
            for (int w = 0; w < both; w++)
            {
                float[] a = wanted.Whole[w], b = instead.Whole[w];
                for (int i = 1; i < a.Length; i++) bands += Math.Abs(a[i] - b[i]);
                if (a[0] > quietDb || b[0] > quietDb) level = Math.Max(level, Math.Abs(Math.Max(a[0], quietDb) - Math.Max(b[0], quietDb)));
            }
            double pitch = 0;
            if (wanted.Pitches != null)
                for (int w = 0; w < Math.Min(wanted.Pitches.Count, instead.Pitches.Count); w++)
                {
                    if (wanted.Whole[w][0] < quietDb && instead.Whole[w][0] < quietDb) continue;
                    double same = 0;
                    for (int i = 0; i < wanted.Pitches[w].Length; i++) same += wanted.Pitches[w][i] * instead.Pitches[w][i];
                    pitch = Math.Max(pitch, (1 - same) / OffPitch);
                }
            return Math.Max(pitch, Math.Max(bands / Math.Max(1, both * (wanted.Whole[0].Length - 1)) / Unlike, level / LevelOff)) + missing;
        }

        /// <summary>The level in dB and the pitch bands of every 46 ms of a moment.</summary>
        List<float[]> Whole(int at, double seconds)
        {
            var all = new List<float[]>();
            for (int w = 0; w < Math.Max(1, (int)(seconds * rate / Window)); w++)
                all.Add(new[] { (float)(20 * Math.Log10(1e-5 + Level(at + w * Window, Window))) }.Concat(Spectrum.Bands(mono, at + w * Window, Window, 26)).ToArray());
            return all;
        }

        /// <summary>How the sound is spread over the semitones, for every 46 ms of a moment. This tells one chord from another.</summary>
        List<float[]> Pitches(int at, double seconds)
        {
            var all = new List<float[]>();
            for (int w = 0; w < Math.Max(1, (int)(seconds * rate / Window)); w++) all.Add(Spectrum.Semitones(mono, at + w * Window, Window * 2, rate));
            return all;
        }

        double Level(int at, int count)
        {
            double sum = 0;
            for (int i = Math.Max(0, at); i < Math.Min(mono.Length, at + count); i++) sum += mono[i] * mono[i];
            return Math.Sqrt(sum / count);
        }

        public static double Apart(float[] a, float[] b, int count)
        {
            double sum = 0;
            for (int i = 0; i < count; i++) sum += (a[i] - b[i]) * (a[i] - b[i]);
            return sum;
        }

        /// <summary>Compares two sounds as if the first were played some octaves higher.</summary>
        public static double Apart(float[] a, float[] b, double octaves)
        {
            const int Count = 26;
            int up = (int)Math.Round(octaves * Count / Math.Log(Window / 2, 2)), pairs = 0;
            double sum = 0;
            for (int w = 0; w < Windows; w++)
                for (int i = Math.Max(0, up); i < Math.Min(Count, Count + up); i++) { double d = a[w * Count + i - up] - b[w * Count + i]; sum += d * d; pairs++; }
            return pairs == 0 ? 1e9 : sum / pairs;
        }

        /// <summary>The key a single note was played at, or -1 when it has no clear pitch.</summary>
        /// <param name="named">The pitch in its name, from 0 for C, or -1. A name rarely says which octave.</param>
        public static int PitchOf(string wav, int named, bool bass)
        {
            int rate;
            float[] x = Mono(wav, out rate);
            double key = PitchAt(x, rate, 0.04);
            if (key < 0 && named < 0) return -1;
            if (key < 0) key = bass ? 33 : 60;
            if (named >= 0) key = named + 12 * Math.Round((key - named) / 12);
            while (bass && key > 52) key -= 12;
            return (int)Math.Round(key);
        }

        /// <summary>Whether a note stays on its pitch for most of a second. Some basses start sharp, and some leads slide away.</summary>
        public static bool Steady(string wav, int root)
        {
            int rate;
            float[] x = Mono(wav, out rate);
            int unclear = 0;
            for (double t = 0.02; t < 0.75; t += 0.08)
            {
                double key = PitchAt(x, rate, t);
                if (key < 0) { if (++unclear > 1) return false; continue; }
                double off = Math.Abs(key - root) % 12;
                if (Math.Min(off, 12 - off) > 0.4) return false;
            }
            return true;
        }

        /// <summary>The part of a sound below about 150 Hz, where the kick and the bass meet.</summary>
        public static float[] Deep(float[] x, int rate)
        {
            var y = new float[x.Length];
            double k = 1 - Math.Exp(-2 * Math.PI * 150 / rate), a = 0, b = 0;
            for (int i = 0; i < x.Length; i++) { a += k * (x[i] - a); b += k * (a - b); y[i] = (float)b; }
            return y;
        }

        /// <summary>How much deep end a kick has for its peak, in decibels, up to a time in seconds. A thin click has to be played very loud to match a full one.</summary>
        public static double Fullness(string wav, double until)
        {
            int rate;
            float[] x = Mono(wav, out rate);
            double peak = x.Length == 0 ? 0 : x.Max(v => Math.Abs(v));
            return peak <= 0 ? -200 : 10 * Math.Log10(1e-12 + Deep(x, rate).Take((int)(rate * until)).Sum(v => (double)v * v) / rate / peak / peak);
        }

        /// <summary>When a kick's deep end has fallen 12 dB, in seconds.</summary>
        public static double Falls(string wav)
        {
            int rate;
            float[] x = Deep(Mono(wav, out rate), rate);
            int wave = rate / 25, step = rate / 100; // a whole wave at 25 Hz, every 10 ms
            var levels = new List<double>();
            for (int at = 0; at + wave <= x.Length; at += step) levels.Add(Enumerable.Range(at, wave).Sum(i => (double)x[i] * x[i]));
            if (levels.Count == 0) return x.Length / (double)rate;
            int top = levels.IndexOf(levels.Max()), end = levels.FindIndex(top, l => l < levels[top] / 16);
            return end < 0 ? x.Length / (double)rate : (end * step + wave / 2) / (double)rate;
        }

        /// <summary>Writes a copy of a sound that fades out around a time in seconds.</summary>
        public static void Shorten(string wav, string target, double end)
        {
            int rate = 0, channels = 1;
            var all = new List<float>();
            AudioFile.Read(wav, (r, c) => { rate = r; channels = c; }, (s, n) => { for (int i = 0; i < n; i++) all.Add(s[i]); });
            const double Fade = 0.08;
            float[] made = all.Take((int)((end + Fade / 2) * rate) * channels).ToArray();
            for (int i = 0; i < made.Length; i++)
            {
                double t = (i / channels / (double)rate - (end - Fade / 2)) / Fade;
                if (t > 0) made[i] *= (float)(0.5 + 0.5 * Math.Cos(Math.PI * Math.Min(1, t)));
            }
            AudioFile.Write(target, made, channels, rate);
        }

        /// <summary>Whether a drum sample is one hit that dies away, with no second hit, noise or room left hanging.</summary>
        /// <param name="end">For a kick, where the kit fades it out, in seconds, so what comes later doesn't count. Its waves are too long to
        /// tell a round top from one that is cut off flat, so a kick is not checked for being overdriven.</param>
        public static bool OneCleanHit(string wav, bool brief, double end = 0)
        {
            int rate;
            float[] x = Mono(wav, out rate);
            int step = rate / 50;
            var levels = new List<double>();
            for (int at = 0; at + step <= x.Length; at += step)
            {
                double sum = 0;
                for (int i = at; i < at + step; i++) sum += x[i] * x[i];
                levels.Add(10 * Math.Log10(1e-10 + sum / step));
            }
            if (end > 0) levels = levels.Take((int)Math.Ceiling(end * 50)).ToList();
            if (levels.Count == 0) return false;
            int top = levels.IndexOf(levels.Max());
            if (top > 4) return false; // slow to start
            double lowest = levels[top];
            for (int i = top; i < levels.Count; i++)
            {
                if (levels[i] > lowest + 6 && levels[i] > levels[top] - 25) return false; // hits again
                lowest = Math.Min(lowest, levels[i]);
            }
            if (end > 0) return true;
            int later = top + (brief ? 8 : 20); // 0.16 or 0.4 seconds
            return (later >= levels.Count || levels[later] < levels[top] - 20) && !Overdriven(wav);
        }

        /// <summary>Whether a sound is overdriven: its waves are cut off flat at the top.</summary>
        public static bool Overdriven(string wav)
        {
            float peak = 0;
            int channels = 1, flat = 0, all = 0;
            var run = new int[64];
            AudioFile.Read(wav, (r, c) => channels = c, (s, n) => { for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(s[i])); });
            var last = new float[64];
            AudioFile.Read(wav, (r, c) => { }, (s, n) =>
            {
                for (int i = 0; i < n; i++)
                {
                    int c = i % channels;
                    if (Math.Abs(s[i]) > peak * 0.1) all++;
                    run[c] = Math.Abs(s[i]) > peak * 0.9 && Math.Abs(s[i] - last[c]) < peak * 0.01 ? run[c] + 1 : 0;
                    if (run[c] >= 3) flat++;
                    last[c] = s[i];
                }
            });
            return flat > all * 0.03;
        }

        /// <summary>The key heard at one moment, with its fraction, or -1 when it has no clear pitch.</summary>
        static double PitchAt(float[] x, int rate, double seconds)
        {
            int size = Math.Min(4096, x.Length * 2 / 3), at = Math.Min(x.Length - size, (int)(seconds * rate));
            int shortest = rate / 1200, longest = Math.Min(size / 2, rate / 28);
            var same = new double[longest + 1];
            for (int lag = shortest; lag <= longest; lag++)
            {
                double ab = 0, aa = 1e-9, bb = 1e-9;
                for (int i = at; i + lag < at + size; i++) { ab += x[i] * x[i + lag]; aa += x[i] * x[i]; bb += x[i + lag] * x[i + lag]; }
                same[lag] = ab / Math.Sqrt(aa * bb);
            }
            // The wave repeats after every whole number of cycles, so the first good match is the pitch. Skip the slope at the start.
            int from = shortest;
            while (from < longest && same[from] > 0.2) from++;
            double best = 0;
            for (int lag = from; lag <= longest; lag++) best = Math.Max(best, same[lag]);
            double key = -1;
            for (int lag = from + 1; lag < longest; lag++)
                if (same[lag] > best * 0.9 && same[lag] >= same[lag - 1] && same[lag] >= same[lag + 1]) 
                {
                    double bend = same[lag - 1] - 2 * same[lag] + same[lag + 1]; // the top of the curve lies between two samples
                    key = 69 + 12 * Math.Log(rate / (lag + (bend < 0 ? 0.5 * (same[lag - 1] - same[lag + 1]) / bend : 0)) / 440, 2);
                    break;
                }
            return best < 0.5 ? -1 : key;
        }

        /// <summary>What a single hit sounds like from the moment it starts, whatever its volume.</summary>
        public static float[] Hit(string wav, out double seconds)
        {
            var c = new Cutter();
            c.Load(wav);
            float peak = Math.Max(1e-6f, c.mono.Length == 0 ? 0 : c.mono.Max(v => Math.Abs(v)));
            int start = Math.Max(0, Array.FindIndex(c.mono, v => Math.Abs(v) > peak * 0.1f));
            for (int i = 0; i < c.mono.Length; i++) c.mono[i] /= peak;
            seconds = (c.mono.Length - start) / (double)c.rate;
            return c.Listen(start);
        }

        /// <summary>How much louder one hit is than another in the bands that matter for its kind, in dB. Both as Hit gives them.</summary>
        public static double Louder(float[] a, float[] b, bool low)
        {
            const int Count = 26;
            double x = 1e-9, y = 1e-9;
            for (int w = 0; w < 2; w++) for (int i = low ? 0 : 15; i < (low ? 15 : Count); i++) { x += Math.Pow(10, 2 * a[w * Count + i]); y += Math.Pow(10, 2 * b[w * Count + i]); }
            return 10 * Math.Log10(x / y);
        }

        /// <summary>Compares two hits by the bands that matter for their kind.</summary>
        public static double Apart(float[] a, float[] b, int windows, bool low)
        {
            const int Count = 26;
            double sum = 0;
            for (int w = 0; w < windows; w++) for (int i = low ? 0 : 15; i < Count; i++) sum += (a[w * Count + i] - b[w * Count + i]) * (a[w * Count + i] - b[w * Count + i]);
            return sum;
        }

        float[] Listen(int at)
        {
            var sound = new List<float>();
            for (int w = 0; w < Windows; w++) sound.AddRange(Spectrum.Bands(mono, at + w * Window, Window, 26));
            return sound.ToArray();
        }

        float[] Render(List<KeyValuePair<Event, Take>> played, List<double> speeds, Func<double, double> secondsAt)
        {
            var made = new float[mono.Length];
            int lead = (int)(before * rate), fade = Math.Max(1, (int)(fadeOut * rate)), rise = Math.Max(1, (int)(fadeIn * rate));
            for (int p = 0; p < played.Count; p++)
            {
                Event e = played[p].Key; Take t = played[p].Value;
                double hold = secondsAt(e.Note.Beat + e.Note.Length) - secondsAt(e.Note.Beat);
                int length = (int)(Math.Min(hold, t.Seconds / speeds[p]) * rate) + lead;
                for (int i = 0; i < length; i++)
                {
                    double from = t.From.At - lead + i * speeds[p];
                    int a = (int)from, to = e.At - lead + i;
                    if (from < 0 || to < 0) continue;
                    if (a + 1 >= mono.Length || to >= made.Length) break;
                    float gain = Math.Min(1f, Math.Min((i + 1) / (float)rise, (length - i) / (float)fade));
                    made[to] += gain * (float)(mono[a] + (from - a) * (mono[a + 1] - mono[a]));
                }
            }
            return made;
        }

        void Compare(Rebuilt result, float[] made)
        {
            double had = Level(0, mono.Length), has = 0;
            foreach (float m in made) has += m * m;
            has = Math.Sqrt(has / made.Length);
            result.Volume = has <= 0 ? 1 : Math.Max(0.4, Math.Min(1.4, had / has));
            Count(result, made);
            var a = new List<float[]>(); var b = new List<float[]>();
            for (int at = 0; at + 2048 <= mono.Length; at += 1024) { a.Add(Spectrum.Bands(mono, at, 2048, 40)); b.Add(Spectrum.Bands(made, at, 2048, 40)); }
            // Leave out the places where both are silent, or have only hiss.
            Func<float[], int, bool> silent = (x, i) => { double sum = 0; for (int k = i * 1024; k < i * 1024 + 2048; k++) sum += x[k] * x[k]; return Math.Sqrt(sum / 2048) < quiet; };
            double n = 0, sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
            for (int i = 0; i < a.Count; i++)
            {
                if (silent(mono, i) && silent(made, i)) continue;
                for (int k = 0; k < a[i].Length; k++) { double x = a[i][k], y = b[i][k]; n++; sa += x; sb += y; saa += x * x; sbb += y * y; sab += x * y; }
            }
            double spread = Math.Sqrt((n * saa - sa * sa) * (n * sbb - sb * sb));
            result.Likeness = spread > 0 ? (n * sab - sa * sb) / spread : 0;
        }

        /// <summary>Looks for what the ear hears as stutter and stray noises, in steps of 50 ms.</summary>
        void Count(Rebuilt result, float[] made)
        {
            int step = rate / 20, sounding = 0, gaps = 0, bursts = 0, all = mono.Length / step;
            for (int i = 0; i < all; i++)
            {
                double had = 0, has = 0;
                for (int k = i * step; k < (i + 1) * step; k++) { had += mono[k] * mono[k]; has += made[k] * made[k]; }
                had = Math.Sqrt(had / step); has = Math.Sqrt(has / step) * result.Volume;
                if (had > quiet * 3.5) { sounding++; if (has < had / 4) gaps++; } // 15 dB under the loud parts, and 12 dB too quiet
                if (has > Math.Max(had, quiet) * 2.5 && has > quiet * 2) bursts++;
            }
            result.Gaps = gaps / (double)Math.Max(1, sounding);
            result.Bursts = bursts / (double)Math.Max(1, all);
        }

        void Write(Rebuilt result, string wav, SortedDictionary<int, List<Take>> takes, int[] roots, bool drums, string folder, string relative)
        {
            Directory.CreateDirectory(folder);
            var cuts = new List<KeyValuePair<Zone, float[]>>();
            var starts = new List<long>();
            foreach (var key in takes)
                for (int i = 0; i < key.Value.Count; i++)
                {
                    Take t = key.Value[i];
                    int at = drums ? 0 : Array.IndexOf(roots, key.Key);
                    string name = (drums ? "Drums " + (52 - key.Key) : at < 0 ? "More " + (127 - key.Key + 1) : NoteName(key.Key)) + " " + (i + 1);
                    long start = Math.Max(0, (long)((t.From.At / (double)rate - before) * wavRate));
                    long frames = (long)((t.Seconds + before) * wavRate);
                    var zone = new Zone
                    {
                        Name = name, File = Path.Combine(folder, name + ".wav"), Relative = relative + "/" + name + ".wav", Rate = wavRate, Frames = frames, Root = drums ? 60 : key.Key,
                        KeyMin = at < 0 ? key.Key : drums || at == 0 ? 0 : (roots[at - 1] + key.Key) / 2 + 1, KeyMax = at < 0 ? key.Key : drums ? 127 : at == roots.Length - 1 ? result.HighestKey : (key.Key + roots[at + 1]) / 2,
                        VelMin = VelMin(i, key.Value.Count), VelMax = VelMin(i + 1, key.Value.Count) - 1
                    };
                    cuts.Add(new KeyValuePair<Zone, float[]>(zone, new float[frames * wavChannels]));
                    starts.Add(start * wavChannels);
                    result.Zones.Add(zone);
                    result.Keys.Add(key.Key);
                }
            long position = 0;
            AudioFile.Read(wav, (r, c) => { }, (s, n) =>
            {
                for (int c = 0; c < cuts.Count; c++)
                {
                    long from = Math.Max(position, starts[c]), to = Math.Min(position + n, starts[c] + cuts[c].Value.Length);
                    if (to > from) Array.Copy(s, from - position, cuts[c].Value, from - starts[c], to - from);
                }
                position += n;
            });
            foreach (var cut in cuts)
            {
                float[] s = cut.Value;
                int total = s.Length / wavChannels, rise = Math.Max(1, (int)(fadeIn * wavRate)), fall = Math.Max(1, (int)(fadeOut * wavRate));
                for (int i = 0; i < s.Length; i++)
                {
                    int f = i / wavChannels;
                    s[i] *= Math.Min(1f, Math.Min((f + 1) / (float)rise, (total - f) / (float)fall));
                }
                cut.Key.PeakDb = 20 * Math.Log10(Math.Max(1e-6, s.Max(v => Math.Abs(v))));
                AudioFile.Write(cut.Key.File, s, wavChannels, wavRate);
            }
        }

        static string NoteName(int key) { return new[] { "C", "Db", "D", "Eb", "E", "F", "Gb", "G", "Ab", "A", "Bb", "B" }[key % 12] + (key / 12 - 2); }

        public static string DrumName(int key)
        {
            string[] names = { "Kick", "Rim", "Snare", "Clap", "Snare B", "Tom low", "Closed hat", "Tom low B", "Pedal hat", "Tom mid", "Open hat", "Tom mid B", "Perc", "Crash", "Tom high", "Ride" };
            return key >= 36 && key < 52 ? names[key - 36] : "Drum " + key;
        }

        /// <summary>Live's drum racks have 16 pads. Puts the rarer General MIDI drums on the pad that suits them best.</summary>
        public static int Pad(int key)
        {
            if (key >= 36 && key <= 51) return key;
            if (key < 36) return 36;
            return key == 52 || key == 55 || key == 57 ? 49 : key == 53 || key == 59 ? 51 : 48;
        }
    }

    static class Spectrum
    {
        /// <summary>How loud each pitch band is at one moment, on a log scale, from low to high.</summary>
        public static float[] Bands(float[] x, int at, int size, int count)
        {
            var re = new double[size]; var im = new double[size];
            for (int i = 0; i < size && at + i < x.Length; i++) re[i] = x[at + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / size));
            Fft(re, im);
            var bands = new float[count];
            for (int b = 0; b < count; b++)
            {
                int from = Edge(b, count, size), to = Math.Max(from + 1, Edge(b + 1, count, size));
                double sum = 0;
                for (int k = from; k < to; k++) sum += Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
                bands[b] = (float)Math.Log10(0.001 + sum);
            }
            return bands;
        }

        public static double[] Power(float[] x, int at, int size)
        {
            var re = new double[size]; var im = new double[size];
            for (int i = 0; i < size && at + i < x.Length; i++) re[i] = x[at + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / size));
            Fft(re, im);
            return re.Select((r, k) => r * r + im[k] * im[k]).ToArray();
        }

        /// <summary>The strength of each semitone from C1 up, scaled so that a moment times itself adds up to 1.</summary>
        public static float[] Semitones(float[] x, int at, int size, int rate)
        {
            const int Lowest = 24, Count = 84;
            double[] heard = Power(x, at, size);
            var power = new double[Count];
            for (int k = 1; k < size / 2; k++)
            {
                int note = (int)Math.Round(69 + 12 * Math.Log(k * (double)rate / size / 440, 2)) - Lowest;
                if (note >= 0 && note < Count) power[note] += heard[k];
            }
            double all = Math.Max(1e-12, power.Sum());
            return power.Select(p => (float)Math.Sqrt(p / all)).ToArray();
        }

        static int Edge(int band, int count, int size) { return (int)Math.Round(Math.Pow(size / 2.0, (double)band / count)); }

        public static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double step = -2 * Math.PI / len, sr = Math.Cos(step), si = Math.Sin(step);
                for (int i = 0; i < n; i += len)
                {
                    double wr = 1, wi = 0;
                    for (int k = i; k < i + len / 2; k++)
                    {
                        int m = k + len / 2;
                        double tr = re[m] * wr - im[m] * wi, ti = re[m] * wi + im[m] * wr;
                        re[m] = re[k] - tr; im[m] = im[k] - ti; re[k] += tr; im[k] += ti;
                        double w = wr * sr - wi * si; wi = wr * si + wi * sr; wr = w;
                    }
                }
            }
        }
    }
}
