using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace SunoToAbleton
{
    /// <summary>Where the finished song goes.</summary>
    enum Target { Ableton, Logic, Reaper, Any }

    /// <summary>What a finished song is put into: a Live Set, or a folder for another program.</summary>
    interface ISongSet
    {
        bool HasRacks { get; }
        void Finish(double gain);
        void AddAudio(string name, int color, bool muted, string file, string relative, AudioInfo info, double start, double at, IList<KeyValuePair<double, double>> warp, int warpMode, double volume = 1);
        bool AddMidi(string name, int color, Sound sound, bool mute, List<Note> notes, double at, double length, double volume = 1, double early = 0);
        void SetKey(string key);
        void AddMarker(string name, double beat);
        void FadeOut(double from, double to, double bar);
        void Save(string path);
    }

    /// <summary>
    /// A folder that any music program can use: WAVs that all start at bar 1, a MIDI file with the tempo, the notes and the markers,
    /// and instruments in the open SFZ format that play the song's own sounds. For programs that read it, also a DAWproject file.
    /// The audio is never stretched. Where the tempo changes, the tempo track does.
    /// </summary>
    class SongFolder : ISongSet
    {
        class Lane { public string Name, File; public bool Muted; public AudioInfo Info; public double Beat; public List<Note> Notes; public bool Drums; public List<Reaper.Choice> Choices = new List<Reaper.Choice>(); }

        const string FullMix = "Full song (muted)";
        const int Ticks = 960;
        /// <summary>Suno's stems add up to more than full volume, so every track in the DAWproject starts this far down.</summary>
        const double Down = 0.5;

        readonly string root, samples, sounds;
        readonly double bpm;
        readonly int numerator, denominator;
        readonly Target target;
        readonly List<Lane> lanes = new List<Lane>();
        readonly List<KeyValuePair<string, double>> markers = new List<KeyValuePair<string, double>>();
        readonly List<string> instruments = new List<string>();
        List<KeyValuePair<double, double>> tempo; // from which beat, and seconds per beat
        string key;
        double[] fade; // from which beat to which

        public SongFolder(string root, Target target, double bpm, int numerator, int denominator)
        {
            this.root = root; this.target = target; this.bpm = bpm; this.numerator = numerator; this.denominator = denominator;
            samples = Path.Combine(root, "Samples", "Imported");
            sounds = Path.Combine(root, "Instruments", "Sounds");
            if (target != Target.Reaper) Directory.CreateDirectory(Path.Combine(root, "Instruments"));
        }

        public bool HasRacks { get { return true; } }
        public void Finish(double gain) { }
        public void FadeOut(double from, double to, double bar) { fade = new[] { from, to }; }
        public void SetKey(string name) { key = name; }
        public void AddMarker(string name, double beat) { markers.Add(new KeyValuePair<string, double>(name, beat)); }

        public void AddAudio(string name, int color, bool muted, string file, string relative, AudioInfo info, double start, double at, IList<KeyValuePair<double, double>> warp, int warpMode, double volume = 1)
        {
            if (name == FullMix) name = "Full song";
            if (lanes.Any(l => l.Notes == null && l.Name == name)) return;
            Func<double, double> beatAt = seconds => LiveSet.BeatAt(warp, seconds) - LiveSet.BeatAt(warp, start) + at;
            if (tempo == null)
            {
                tempo = new List<KeyValuePair<double, double>>();
                for (int i = 0; i + 1 < warp.Count; i++)
                    tempo.Add(new KeyValuePair<double, double>(i == 0 ? 0 : beatAt(warp[i].Key), (warp[i + 1].Key - warp[i].Key) / (warp[i + 1].Value - warp[i].Value)));
            }
            lanes.Add(new Lane { Name = name, File = file, Muted = muted, Info = info, Beat = beatAt(0) });
        }

        public bool AddMidi(string name, int color, Sound sound, bool mute, List<Note> notes, double at, double length, double volume = 1, double early = 0)
        {
            // Each cut starts a few milliseconds before its note. Live's track plays that much early. Here the notes do.
            double sooner = early * bpm / 60;
            bool drums = sound.Kits != null || name.StartsWith("Drums") || name.StartsWith("Percussion");
            lanes.Add(new Lane { Name = name, Drums = drums, Notes = notes.Select(n => { n.Beat = Math.Max(0, n.Beat + at - sooner); return n; }).ToList() });
            double gain = 20 * Math.Log10(Math.Max(1e-3, volume)) + Converter.Headroom; // the headroom is for Live's meters
            string part = SunoExport.Clean(name);
            if (sound.Kits != null)
            {
                int clean = 0;
                foreach (var kit in sound.Kits)
                {
                    bool own = kit.Keys.Any(sound.SongPads.Contains);
                    Instrument(part, own ? "the song's own sounds" : ++clean == 1 && kit == sound.Kits[0] ? "clean kit" : "kit " + clean, gain, kit.OrderBy(p => p.Key).SelectMany(p => p.Value.Select(z => new Reaper.Cut { Zone = z, KeyMin = p.Key, KeyMax = p.Key, Hit = true })));
                }
            }
            else if (sound.Zones != null)
            {
                Instrument(part, "the song's own sounds", gain, sound.Zones.Select(z => new Reaper.Cut { Zone = z, KeyMin = z.KeyMin, KeyMax = z.KeyMax }));
                foreach (var swap in sound.Swaps)
                    Instrument(part, SunoExport.Clean(swap[0].Name), gain, swap.Where(z => z.KeyMin <= sound.HighestKey).Select(z => new Reaper.Cut { Zone = z, KeyMin = z.KeyMin, KeyMax = Math.Min(z.KeyMax, sound.HighestKey) }));
            }
            else return false;
            return true;
        }

        static string Region(Reaper.Cut c)
        {
            Zone z = c.Zone;
            string keys = c.Hit ? "key=" + c.KeyMin + " loop_mode=one_shot" : "lokey=" + c.KeyMin + " hikey=" + c.KeyMax + " pitch_keycenter=" + z.Root;
            return "<region> " + keys + " lovel=" + z.VelMin + " hivel=" + z.VelMax + " volume=" + Num(z.VolumeDb) + " sample=Sounds/" + z.Relative.Replace("Samples/Imported/", "");
        }

        void Instrument(string part, string sound, double gain, IEnumerable<Reaper.Cut> cuts)
        {
            if (target == Target.Reaper) { lanes[lanes.Count - 1].Choices.Add(new Reaper.Choice { Name = sound, GainDb = gain, Cuts = cuts.ToList() }); return; }
            string name = part + " - " + sound;
            // Velocity picks which cut plays, so it must not change the loudness as well.
            var lines = new List<string> { "// Made by Suno to Ableton. Open it in an SFZ player, such as the free sforzando.", "<global> amp_veltrack=0 loop_mode=no_loop ampeg_attack=0 ampeg_release=0.01 volume=" + Num(gain) };
            lines.AddRange(cuts.Select(Region));
            File.WriteAllLines(Path.Combine(root, "Instruments", name + ".sfz"), lines, new UTF8Encoding(false));
            instruments.Add(name + ".sfz");
        }

        static string Num(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }

        double SecondsAt(double beat)
        {
            double s = 0;
            for (int i = 0; ; i++)
            {
                if (i == tempo.Count - 1 || tempo[i + 1].Key >= beat) return s + (beat - tempo[i].Key) * tempo[i].Value;
                s += (tempo[i + 1].Key - tempo[i].Key) * tempo[i].Value;
            }
        }

        double BeatAt(double seconds)
        {
            double s = 0;
            for (int i = 0; ; i++)
            {
                double next = i == tempo.Count - 1 ? double.MaxValue : s + (tempo[i + 1].Key - tempo[i].Key) * tempo[i].Value;
                if (seconds <= next) return tempo[i].Key + (seconds - s) / tempo[i].Value;
                s = next;
            }
        }

        public void Save(string path)
        {
            if (tempo == null) tempo = new List<KeyValuePair<double, double>> { new KeyValuePair<double, double>(0, 60 / bpm) };
            // In REAPER the notes play at once, so a part doesn't need its WAV as well.
            if (target == Target.Reaper) lanes.RemoveAll(l => l.Notes == null && !l.Muted && lanes.Any(m => m.Notes != null && m.Choices.Count > 0 && m.Name == l.Name));
            string audio = Path.Combine(root, "Audio");
            Directory.CreateDirectory(audio);
            foreach (Lane l in lanes.Where(l => l.Notes == null))
            {
                // Silence in front, or silence taken off, so that every file starts exactly at bar 1.
                int rate = 0, channels = 1;
                var kept = new List<float>();
                long skip = 0;
                AudioFile.Read(l.File, (r, c) =>
                {
                    rate = r; channels = c;
                    long shift = (long)Math.Round(SecondsAt(l.Beat) * r);
                    if (shift > 0) kept.AddRange(new float[shift * c]); else skip = -shift * c;
                }, (s, n) =>
                {
                    int from = (int)Math.Min(n, skip);
                    skip -= from;
                    for (int i = from; i < n; i++) kept.Add(s[i]);
                });
                // The full song is there to compare with, so it stays out of the folder that is dragged in as a whole.
                string file = l.Muted ? Path.Combine(root, "Full song to compare.wav") : Path.Combine(audio, SunoExport.Clean(l.Name) + ".wav");
                AudioFile.Write(file, kept.ToArray(), channels, rate);
                l.Info = new AudioInfo { SampleRate = rate, Channels = channels, Frames = kept.Count / channels };
                l.File = file;
            }
            if (Directory.GetFiles(audio).Length == 0) Directory.Delete(audio);
            if (target == Target.Reaper) { WriteReaper(path); return; }
            // What is left are the cuts and the user's own sounds. The stems have been written again above.
            foreach (string stem in Directory.GetFiles(samples)) File.Delete(stem);
            if (Directory.GetDirectories(samples).Length > 0) Directory.Move(samples, sounds); else Directory.Delete(samples);
            Directory.Delete(Path.Combine(root, "Samples"));
            if (instruments.Count == 0) Directory.Delete(Path.Combine(root, "Instruments"));

            WriteMidi(target == Target.Logic ? path : Path.ChangeExtension(path, ".mid"));
            if (target == Target.Any) WriteProject(path);
            File.WriteAllText(Path.Combine(root, "How to open it.txt"), Guide(Path.GetFileNameWithoutExtension(path)), new UTF8Encoding(true));
        }

        void WriteReaper(string path)
        {
            var tracks = new List<Reaper.Track>();
            foreach (Lane l in lanes.Where(l => !l.Muted))
            {
                var t = new Reaper.Track { Name = l.Name, Notes = l.Notes, Choices = l.Choices };
                if (l.Notes == null) { t.File = "Audio/" + Path.GetFileName(l.File); t.Seconds = l.Info.Frames / (double)l.Info.SampleRate; }
                else if (l.Choices.Count > 0) Reaper.WriteSampler(Path.Combine(root, "Effects"), t, z => Path.Combine(root, z.Relative));
                tracks.Add(t);
            }
            Directory.Delete(Path.Combine(root, "Samples"), true); // the samplers have their own copy
            int rate = lanes.Where(l => l.Info != null).Select(l => l.Info.SampleRate).DefaultIfEmpty(48000).First();
            Reaper.WriteProject(path, tracks, tempo, numerator, denominator, SecondsAt, markers, fade == null ? null : fade.Select(SecondsAt).ToArray(), rate);
            File.WriteAllText(Path.Combine(root, "How to open it.txt"), string.Join(Environment.NewLine, new[]
            {
                Path.GetFileNameWithoutExtension(path), "",
                "Double-click \"" + Path.GetFileName(path) + "\". It opens in REAPER with everything in place.",
                "", "To change the sound of a part, press FX on its track and pick another one from the Sound list. The song's own sounds are closest to Suno's version.",
                "", "To save the song as a WAV, choose File > Render in REAPER.",
                "", "Keep the whole folder together. The sounds are in the Effects and Audio folders.",
            }) + Environment.NewLine, new UTF8Encoding(true));
        }

        // ---- The MIDI file

        void WriteMidi(string path)
        {
            var tracks = new List<List<KeyValuePair<long, byte[]>>>();
            Func<double, long> tick = beat => (long)Math.Round(beat * Ticks);
            Func<int, string, byte[]> text = (type, words) => { byte[] b = Encoding.UTF8.GetBytes(words); return new byte[] { 0xFF, (byte)type }.Concat(Length(b.Length)).Concat(b).ToArray(); };
            var first = new List<KeyValuePair<long, byte[]>>();
            Action<double, byte[]> add = (beat, bytes) => first.Add(new KeyValuePair<long, byte[]>(tick(beat), bytes));
            add(0, text(3, Path.GetFileNameWithoutExtension(path)));
            add(0, new byte[] { 0xFF, 0x58, 4, (byte)numerator, (byte)Math.Round(Math.Log(denominator, 2)), 24, 8 });
            foreach (var t in tempo) { int us = (int)Math.Round(t.Value * 1e6); add(t.Key, new byte[] { 0xFF, 0x51, 3, (byte)(us >> 16), (byte)(us >> 8), (byte)us }); }
            if (key != null)
            {
                bool minor = key.EndsWith("minor");
                int root = Array.IndexOf(Musical.Names, key.Split(' ')[0]), major = (root + (minor ? 3 : 0)) % 12;
                int sharps = new[] { 0, -5, 2, -3, 4, -1, 6, 1, -4, 3, -2, 5 }[major];
                add(0, new byte[] { 0xFF, 0x59, 2, (byte)(sbyte)sharps, (byte)(minor ? 1 : 0) });
            }
            foreach (var m in markers) add(m.Value, text(6, m.Key));
            tracks.Add(first);
            int channel = 0;
            foreach (Lane l in lanes.Where(l => l.Notes != null))
            {
                int ch = l.Drums ? 9 : channel;
                if (!l.Drums) channel = channel == 8 ? 10 : (channel + 1) % 16;
                var events = new List<KeyValuePair<long, byte[]>> { new KeyValuePair<long, byte[]>(0, text(3, l.Name)) };
                foreach (Note n in l.Notes)
                {
                    long on = tick(n.Beat), off = Math.Max(on + 1, tick(n.Beat + n.Length));
                    events.Add(new KeyValuePair<long, byte[]>(on, new[] { (byte)(0x90 | ch), (byte)n.Key, (byte)n.Velocity }));
                    events.Add(new KeyValuePair<long, byte[]>(off, new[] { (byte)(0x80 | ch), (byte)n.Key, (byte)64 }));
                }
                tracks.Add(events);
            }
            using (var w = new BinaryWriter(File.Create(path)))
            {
                Func<long, int, byte[]> big = (v, size) => Enumerable.Range(0, size).Select(i => (byte)(v >> 8 * (size - 1 - i))).ToArray();
                w.Write(Encoding.ASCII.GetBytes("MThd")); w.Write(big(6, 4)); w.Write(big(1, 2)); w.Write(big(tracks.Count, 2)); w.Write(big(Ticks, 2));
                foreach (var track in tracks)
                {
                    var data = new List<byte>();
                    long last = 0;
                    // A note that ends where the next one starts has to end first.
                    foreach (var e in track.OrderBy(e => e.Key).ThenBy(e => e.Value[0] >> 4 == 8 ? 0 : e.Value[0] == 0xFF ? 1 : 2))
                    {
                        data.AddRange(Length(e.Key - last)); data.AddRange(e.Value);
                        last = e.Key;
                    }
                    data.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
                    w.Write(Encoding.ASCII.GetBytes("MTrk")); w.Write(big(data.Count, 4)); w.Write(data.ToArray());
                }
            }
        }

        static byte[] Length(long n)
        {
            var b = new List<byte> { (byte)(n & 127) };
            while ((n >>= 7) > 0) b.Insert(0, (byte)(n & 127 | 128));
            return b.ToArray();
        }

        // ---- The DAWproject file, an open format: github.com/bitwig/dawproject

        void WriteProject(string path)
        {
            using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
            {
                Func<string, XmlWriter> open = name => XmlWriter.Create(zip.CreateEntry(name).Open(), new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, CloseOutput = true });
                using (XmlWriter w = open("metadata.xml")) { w.WriteStartElement("MetaData"); w.WriteElementString("Title", Path.GetFileNameWithoutExtension(path)); w.WriteEndElement(); }
                using (XmlWriter w = open("project.xml"))
                {
                    Action<string, string[]> start = (name, of) => { w.WriteStartElement(name); for (int i = 0; i < of.Length; i += 2) w.WriteAttributeString(of[i], of[i + 1]); };
                    Action<string, string[]> one = (name, of) => { start(name, of); w.WriteEndElement(); };
                    Action<string, bool, bool, double> channel = (id, master, muted, volume) =>
                    {
                        start("Channel", master ? new[] { "id", id, "role", "master", "audioChannels", "2" } : new[] { "id", id, "role", "regular", "audioChannels", "2", "destination", "mix" });
                        one("Mute", new[] { "id", id + "m", "name", "Mute", "value", muted ? "true" : "false" });
                        one("Pan", new[] { "id", id + "p", "name", "Pan", "unit", "normalized", "min", "0", "max", "1", "value", "0.5" });
                        one("Volume", new[] { "id", id + "v", "name", "Volume", "unit", "linear", "min", "0", "max", "2", "value", Num(volume) });
                        w.WriteEndElement();
                    };
                    start("Project", new[] { "version", "1.0" });
                    one("Application", new[] { "name", "Suno to Ableton", "version", "1.0" });
                    w.WriteStartElement("Transport");
                    one("Tempo", new[] { "id", "tempo", "name", "Tempo", "unit", "bpm", "min", "20", "max", "666", "value", Num(60 / tempo[0].Value) });
                    one("TimeSignature", new[] { "id", "time", "numerator", numerator.ToString(), "denominator", denominator.ToString() });
                    w.WriteEndElement();
                    w.WriteStartElement("Structure");
                    for (int i = 0; i < lanes.Count; i++)
                    {
                        start("Track", new[] { "id", "t" + i, "name", lanes[i].Notes != null ? lanes[i].Name + " MIDI" : lanes[i].Name, "contentType", lanes[i].Notes != null ? "notes" : "audio", "loaded", "true" });
                        channel("c" + i, false, lanes[i].Muted, Down);
                        w.WriteEndElement();
                    }
                    start("Track", new[] { "id", "main", "name", "Master", "contentType", "audio notes", "loaded", "true" });
                    channel("mix", true, false, 1);
                    w.WriteEndElement();
                    w.WriteEndElement();
                    start("Arrangement", new[] { "id", "arrangement" });
                    start("Lanes", new[] { "id", "lanes", "timeUnit", "beats" });
                    for (int i = 0; i < lanes.Count; i++)
                    {
                        Lane l = lanes[i];
                        start("Lanes", new[] { "id", "l" + i, "track", "t" + i });
                        start("Clips", new[] { "id", "k" + i });
                        if (l.Notes != null)
                        {
                            start("Clip", new[] { "time", "0", "duration", Num(Math.Ceiling(l.Notes.Max(n => n.Beat + n.Length))), "playStart", "0", "name", l.Name });
                            start("Notes", new[] { "id", "n" + i });
                            foreach (Note n in l.Notes) one("Note", new[] { "time", Num(n.Beat), "duration", Num(n.Length), "channel", "0", "key", n.Key.ToString(), "vel", Num(n.Velocity / 127.0), "rel", "0.5" });
                        }
                        else
                        {
                            double seconds = l.Info.Frames / (double)l.Info.SampleRate;
                            start("Clip", new[] { "time", "0", "duration", Num(BeatAt(seconds)), "contentTimeUnit", "seconds", "playStart", "0", "name", l.Name });
                            start("Audio", new[] { "id", "a" + i, "algorithm", "raw", "channels", l.Info.Channels.ToString(), "duration", Num(seconds), "sampleRate", l.Info.SampleRate.ToString() });
                            one("File", new[] { "path", "audio/" + Path.GetFileName(l.File) });
                        }
                        for (int n = 0; n < 4; n++) w.WriteEndElement(); // the content, its clip, the clips and the lane
                    }
                    w.WriteEndElement();
                    if (markers.Count > 0)
                    {
                        start("Markers", new[] { "id", "markers", "timeUnit", "beats" });
                        foreach (var m in markers) one("Marker", new[] { "time", Num(m.Value), "name", m.Key });
                        w.WriteEndElement();
                    }
                    if (tempo.Count > 1)
                    {
                        start("TempoAutomation", new[] { "id", "tempos", "timeUnit", "beats", "unit", "bpm" });
                        one("Target", new[] { "parameter", "tempo" });
                        foreach (var t in tempo) one("RealPoint", new[] { "time", Num(t.Key), "value", Num(60 / t.Value), "interpolation", "hold" });
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                    one("Scenes", new string[0]);
                    w.WriteEndElement();
                }
                foreach (Lane l in lanes.Where(l => l.Notes == null)) zip.CreateEntryFromFile(l.File, "audio/" + Path.GetFileName(l.File), CompressionLevel.NoCompression);
            }
        }

        string Guide(string song)
        {
            var parts = lanes.Where(l => l.Notes != null).Select(l => l.Name).ToList();
            var lines = new List<string> { song, "" };
            if (target == Target.Logic)
                lines.AddRange(new[]
                {
                    "Logic Pro",
                    "",
                    "1. Copy this whole folder to the Mac.",
                    "2. In Logic Pro choose File > Open and pick \"" + song + ".mid\". That makes a new project with the right tempo, the notes and the markers.",
                    "3. Drag all the files from the Audio folder into the project, starting at bar 1, each on its own track.",
                    "   Say no if Logic asks to change the project's tempo.",
                });
            else
                lines.AddRange(new[]
                {
                    "Cubase 14 or later, Studio One 6.5 or later, Bitwig Studio 5.0.9 or later",
                    "",
                    "1. Import or open \"" + song + ".dawproject\". It has the audio, the notes, the tempo and the markers.",
                    "",
                    "Any other program",
                    "",
                    "1. Open or import \"" + song + ".mid\" at bar 1, and say yes if it asks to use the tempo in the file.",
                    "2. Drag all the files from the Audio folder in at bar 1, each on its own track. Turn off any setting that stretches audio to the tempo.",
                });
            lines.AddRange(new[] { "", "You now hear Suno's own audio, in time with the bars." });
            if (instruments.Count > 0)
                lines.AddRange(new[]
                {
                    "", "To play a part from its notes instead (" + string.Join(", ", parts) + ")", "",
                    "1. Install sforzando, a free player for Windows and Mac: plogue.com/products/sforzando.html",
                    "2. Put sforzando on that part's MIDI track, and open the part's .sfz file from the Instruments folder in it.",
                    "3. Mute the WAV of the same part, or both will play.",
                    "",
                    "\"The song's own sounds\" is closest to Suno's version. The others play the same notes with your own samples.",
                    "Keep the Instruments folder where it is, because the .sfz files read their sounds from it.",
                });
            return string.Join(Environment.NewLine, lines) + Environment.NewLine;
        }
    }
}
