using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SunoToAbleton
{
    struct Note { public double Beat, Length; public int Key, Velocity; }

    static class Musical
    {
        public static readonly string[] Names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        // How well each step of the scale fits a key, as listeners rated it (Krumhansl and Kessler).
        static readonly double[] Major = { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 }, Minor = { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };

        /// <summary>The key that fits the notes best, such as "A minor", or null when none fits well.</summary>
        public static string Key(IEnumerable<Note> notes)
        {
            var heard = new double[12];
            foreach (Note n in notes) heard[n.Key % 12] += Math.Min(n.Length, 4);
            if (heard.Sum() <= 0) return null;
            // A loop on a few chords can look like several keys at once. The notes it never plays rule most of them out.
            Func<int, bool, double> inside = (root, minor) => new[] { 0, 2, 4, 5, 7, 9, 11 }.Sum(k => heard[(root + (minor ? 3 : 0) + k) % 12]) / heard.Sum();
            double most = Enumerable.Range(0, 12).Max(root => inside(root, false)), fit = 0.3;
            if (most < 0.8) return null;
            string best = null;
            for (int root = 0; root < 12; root++)
                foreach (double[] scale in new[] { Major, Minor })
                {
                    if (inside(root, scale == Minor) < most - 0.01) continue;
                    double f = Likeness(heard, Enumerable.Range(0, 12).Select(k => scale[(k - root + 12) % 12]).ToArray());
                    if (f > fit) { fit = f; best = Names[root] + (scale == Major ? " major" : " minor"); }
                }
            return best;
        }

        static double Likeness(double[] a, double[] b)
        {
            double ma = a.Average(), mb = b.Average(), ab = 0, aa = 0, bb = 0;
            for (int i = 0; i < a.Length; i++) { ab += (a[i] - ma) * (b[i] - mb); aa += (a[i] - ma) * (a[i] - ma); bb += (b[i] - mb) * (b[i] - mb); }
            return aa * bb > 0 ? ab / Math.Sqrt(aa * bb) : 0;
        }
    }

    class MidiPart { public string Instrument; public List<Note> Notes = new List<Note>(); }

    /// <summary>Reads a standard MIDI file: its notes, by instrument, and its tempo map.</summary>
    class MidiFile
    {
        public List<MidiPart> Parts = new List<MidiPart>();
        public int Numerator = 4, Denominator = 4;
        public double Beats;
        List<KeyValuePair<double, double>> tempos = new List<KeyValuePair<double, double>>(); // beat, seconds per beat

        public bool HasTempo { get { return tempos.Count > 0; } }

        /// <summary>Where a beat falls in seconds, following every tempo change.</summary>
        public double SecondsAt(double beat)
        {
            double s = 0, at = 0, spb = 0.5;
            foreach (var t in tempos)
            {
                if (t.Key >= beat) break;
                s += (t.Key - at) * spb; at = t.Key; spb = t.Value;
            }
            return s + (beat - at) * spb;
        }

        /// <summary>Moves every note to another beat.</summary>
        public void Stretch(Func<double, double> to)
        {
            foreach (MidiPart p in Parts) p.Notes = p.Notes.Select(n => { double end = to(n.Beat + n.Length); n.Beat = to(n.Beat); n.Length = end - n.Beat; return n; }).ToList();
            Beats = to(Beats);
        }

        public double AverageBpm { get { return Beats > 0 ? Beats * 60 / SecondsAt(Beats) : 60 / tempos[0].Value; } }

        public static MidiFile Read(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            string name = Path.GetFileName(path);
            if (b.Length < 14 || Encoding.ASCII.GetString(b, 0, 4) != "MThd") throw new InvalidDataException(name + " is not a MIDI file.");
            int ppq = b[12] << 8 | b[13];
            if (ppq == 0 || (ppq & 0x8000) != 0) throw new InvalidDataException(name + " uses a kind of MIDI timing this tool can't read.");
            var file = new MidiFile();
            var parts = new Dictionary<string, MidiPart>();
            try
            {
                int i = 8 + Int(b, 4);
                while (i + 8 <= b.Length)
                {
                    int end = Math.Min(b.Length, i + 8 + Int(b, i + 4));
                    if (Encoding.ASCII.GetString(b, i, 4) == "MTrk") file.ReadTrack(b, i + 8, end, ppq, parts);
                    i = end;
                }
            }
            catch (IndexOutOfRangeException) { throw new InvalidDataException(name + " is damaged or cut short."); }
            file.tempos = file.tempos.OrderBy(t => t.Key).ToList();
            foreach (MidiPart p in file.Parts) p.Notes = Tidy(p.Notes);
            return file;
        }

        void ReadTrack(byte[] b, int i, int end, int ppq, Dictionary<string, MidiPart> parts)
        {
            string track = "";
            long tick = 0;
            int status = 0;
            var open = new Dictionary<int, Queue<Note>>();
            var done = new List<KeyValuePair<int, Note>>(); // channel, note
            while (i < end)
            {
                tick += VarInt(b, ref i);
                double beat = (double)tick / ppq;
                if (beat > Beats) Beats = beat;
                int s = b[i];
                if (s == 0xFF)
                {
                    int type = b[i + 1]; i += 2;
                    int n = VarInt(b, ref i);
                    if (type == 0x51 && n == 3) tempos.Add(new KeyValuePair<double, double>(beat, (b[i] << 16 | b[i + 1] << 8 | b[i + 2]) / 1e6));
                    else if (type == 0x58 && n >= 2 && tick == 0) { Numerator = Math.Max(1, (int)b[i]); Denominator = 1 << Math.Min(4, (int)b[i + 1]); }
                    else if (type == 0x03) track = Encoding.UTF8.GetString(b, i, n).Trim('\0', ' ');
                    i += n;
                    continue;
                }
                if (s == 0xF0 || s == 0xF7) { i++; int n = VarInt(b, ref i); i += n; continue; }
                if ((s & 0x80) != 0) { status = s; i++; }
                int kind = status & 0xF0, ch = status & 15;
                if (kind == 0xC0 || kind == 0xD0) { i++; continue; }
                int key = b[i], value = b[i + 1]; i += 2;
                if (kind != 0x90 && kind != 0x80) continue;
                int id = ch << 8 | key;
                if (kind == 0x90 && value > 0)
                {
                    if (!open.ContainsKey(id)) open[id] = new Queue<Note>();
                    open[id].Enqueue(new Note { Beat = beat, Key = key, Velocity = value });
                }
                else if (open.ContainsKey(id) && open[id].Count > 0)
                {
                    Note n = open[id].Dequeue(); n.Length = beat - n.Beat;
                    done.Add(new KeyValuePair<int, Note>(ch, n));
                }
            }
            foreach (var q in open)
                foreach (Note left in q.Value) { Note n = left; n.Length = 0.25; done.Add(new KeyValuePair<int, Note>(q.Key >> 8, n)); }
            foreach (var d in done)
            {
                // Suno chops one instrument over many short tracks with the same name. Put them back together.
                string instrument = d.Key == 9 ? "Drums" : track;
                MidiPart p;
                if (!parts.TryGetValue(instrument, out p)) { parts[instrument] = p = new MidiPart { Instrument = instrument }; Parts.Add(p); }
                p.Notes.Add(d.Value);
            }
        }

        /// <summary>Live can't hold two notes of one pitch at once, so shorten the earlier one and drop exact doubles.</summary>
        public static List<Note> Tidy(List<Note> notes)
        {
            var result = new List<Note>();
            foreach (var key in notes.GroupBy(n => n.Key))
            {
                Note? last = null;
                foreach (Note n in key.OrderBy(n => n.Beat).ThenByDescending(n => n.Velocity))
                {
                    if (last != null)
                    {
                        Note l = last.Value;
                        if (n.Beat - l.Beat < 0.005) continue;
                        l.Length = Math.Min(l.Length, n.Beat - l.Beat);
                        result.Add(l);
                    }
                    Note m = n; m.Length = Math.Max(m.Length, 0.01); last = m;
                }
                if (last != null) result.Add(last.Value);
            }
            return result.OrderBy(n => n.Beat).ThenBy(n => n.Key).ToList();
        }

        static int Int(byte[] b, int i)
        {
            int v = b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];
            if (v < 0) throw new IndexOutOfRangeException();
            return v;
        }

        static int VarInt(byte[] b, ref int i)
        {
            int v = 0;
            for (int n = 0; n < 4; n++) { int c = b[i++]; v = v << 7 | c & 127; if (c < 128) break; }
            return v;
        }
    }
}
