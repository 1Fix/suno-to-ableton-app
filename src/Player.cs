using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;

namespace SunoToAbleton
{
    /// <summary>Stereo sound in memory.</summary>
    class Sound2
    {
        public float[] L, R;
        public int Rate;
        public double Seconds { get { return (double)L.Length / Rate; } }

        public static Sound2 Read(string path)
        {
            string wav = path, scratch = null;
            try
            {
                if (Path.GetExtension(path).ToLowerInvariant() == ".mp3") AudioFile.Import(path, wav = scratch = Path.Combine(Path.GetTempPath(), "SunoToAbleton-" + Guid.NewGuid().ToString("N") + ".wav"));
                var s = new Sound2();
                int channels = 1, at = 0;
                AudioFile.Read(wav, (rate, c) => { s.Rate = rate; channels = c; }, (x, n) =>
                {
                    for (int i = 0; i + channels <= n && at < s.L.Length; i += channels, at++) { s.L[at] = x[i]; s.R[at] = x[i + (channels > 1 ? 1 : 0)]; }
                }, frames => { s.L = new float[frames]; s.R = new float[frames]; });
                return s;
            }
            finally { if (scratch != null) File.Delete(scratch); }
        }
    }

    /// <summary>
    /// Plays the Arrangement of a Live Set without Live, so that a song can be mastered with the changes its user made. It knows what
    /// this app puts in a set (audio, samples in racks, faders, pans, mutes, groups, fades), and says what it had to leave out.
    /// </summary>
    class Player
    {
        public readonly List<PartMade> Tracks = new List<PartMade>();
        public readonly List<string> Missing = new List<string>();

        readonly string folder;
        XmlElement set;
        readonly Action<string> say;
        readonly double beat; // seconds
        int rate;

        class Clip2 { public XmlElement Xml; public double Start, End, From, LoopStart, LoopEnd; public bool Loops; }

        class Sampler
        {
            public List<Zone2> Zones = new List<Zone2>();
            public double Gain, ByVelocity, Release, Transpose;
            public bool Cuts;
            public int Choke, Lowest = 0, Highest = 127;
        }

        class Zone2 { public int KeyMin, KeyMax, VelMin, VelMax, Root; public double Detune, Gain; public string File; public int Start, End; }

        public Player(string file, Action<string> say)
        {
            this.say = say;
            folder = Path.GetDirectoryName(Path.GetFullPath(file));
            var doc = new XmlDocument();
            try
            {
                using (var z = new GZipStream(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), CompressionMode.Decompress)) doc.Load(z);
            }
            catch (InvalidDataException) { throw new InvalidDataException(Path.GetFileName(file) + " is not a Live Set that this app can read."); }
            set = doc.DocumentElement["LiveSet"];
            var mixer = (XmlElement)set.SelectSingleNode("MainTrack/DeviceChain/Mixer");
            if (mixer == null) throw new InvalidDataException("This Live Set was saved by an older Live. Save it again in Live 12 first.");
            double bpm = Number(mixer, "Tempo/Manual");
            var tempo = Envelope((XmlElement)set["MainTrack"], (XmlElement)mixer.SelectSingleNode("Tempo/AutomationTarget"));
            if (tempo != null && tempo.Any(p => Math.Abs(p[1] - tempo[0][1]) > 0.001)) throw new InvalidDataException("The song's tempo changes along the way, which the app can't follow yet.");
            beat = 60 / (tempo != null ? tempo[0][1] : bpm);
        }

        /// <summary>Lets go of the set, which takes a lot of memory.</summary>
        public void Close() { set = null; loaded.Clear(); GC.Collect(); }

        static double Number(XmlElement e, string path) { return double.Parse(Text(e, path), CultureInfo.InvariantCulture); }
        static double Number(XmlElement e, string path, double without) { var n = e.SelectSingleNode(path) as XmlElement; return n == null ? without : double.Parse(n.GetAttribute("Value"), CultureInfo.InvariantCulture); }
        static string Text(XmlElement e, string path) { return ((XmlElement)e.SelectSingleNode(path)).GetAttribute("Value"); }
        static bool Is(XmlElement e, string path) { var n = e.SelectSingleNode(path) as XmlElement; return n != null && n.GetAttribute("Value") == "true"; }
        static List<XmlElement> All(XmlElement e, string path) { return e.SelectNodes(path).OfType<XmlElement>().ToList(); }

        /// <summary>The automation of a control as (beat, value), or null without any.</summary>
        static List<double[]> Envelope(XmlElement track, XmlElement target)
        {
            if (target == null) return null;
            foreach (XmlElement e in All(track, "AutomationEnvelopes/Envelopes/AutomationEnvelope"))
                if (Text(e, "EnvelopeTarget/PointeeId") == target.GetAttribute("Id"))
                {
                    var points = All(e, "Automation/Events/*").Where(p => p.Name == "FloatEvent").Select(p => new[] { double.Parse(p.GetAttribute("Time"), CultureInfo.InvariantCulture), double.Parse(p.GetAttribute("Value"), CultureInfo.InvariantCulture) }).ToList();
                    return points.Count > 0 ? points : null;
                }
            return null;
        }

        /// <summary>Multiplies sound by a fader and its automation.</summary>
        void Turn(Sound2 s, XmlElement track)
        {
            var mixer = (XmlElement)track.SelectSingleNode("DeviceChain/Mixer");
            var moves = Envelope(track, (XmlElement)mixer.SelectSingleNode("Volume/AutomationTarget"));
            double fixedGain = Number(mixer, "Volume/Manual"), pan = Number(mixer, "Pan/Manual", 0);
            // Live turns the far side down and the near side up, by at most 3 dB.
            float left = (float)(Math.Cos((pan + 1) * Math.PI / 4) * Math.Sqrt(2)), right = (float)(Math.Sin((pan + 1) * Math.PI / 4) * Math.Sqrt(2));
            if (moves != null && moves.All(m => m[1] == moves[0][1])) { fixedGain = moves[0][1]; moves = null; }
            int at = 0;
            for (int i = 0; i < s.L.Length; i++)
            {
                double g = fixedGain;
                if (moves != null)
                {
                    double b = i / (double)rate / beat;
                    while (at < moves.Count && moves[at][0] <= b) at++;
                    g = at == 0 ? moves[0][1] : at == moves.Count ? moves[at - 1][1] : moves[at - 1][1] + (moves[at][1] - moves[at - 1][1]) * (b - moves[at - 1][0]) / (moves[at][0] - moves[at - 1][0]);
                }
                s.L[i] *= (float)g * left; s.R[i] *= (float)g * right;
            }
        }

        static string NameOf(XmlElement device)
        {
            string own = device["UserName"] == null ? "" : device["UserName"].GetAttribute("Value");
            if (own != "") return own;
            string[] odd = { "Eq8", "EQ Eight", "StereoGain", "Utility", "Compressor2", "Compressor", "GlueCompressor", "Glue Compressor", "MultibandDynamics", "Multiband Dynamics", "FilterEQ3", "EQ Three", "AutoFilter2", "Auto Filter" };
            int i = Array.IndexOf(odd, device.Name);
            return i >= 0 && i % 2 == 0 ? odd[i + 1] : device.Name.Replace("PluginDevice", "a plug-in");
        }

        static bool On(XmlElement device) { return device.SelectSingleNode("On/Manual") == null || Is(device, "On/Manual"); }

        public Sound2 Play()
        {
            var tracks = set["Tracks"].ChildNodes.OfType<XmlElement>().ToList();
            var groups = tracks.Where(t => t.Name == "GroupTrack").ToDictionary(t => t.GetAttribute("Id"));
            var heard = tracks.Where(t => (t.Name == "AudioTrack" || t.Name == "MidiTrack") && Clips(t).Count > 0).ToList();
            var rates = heard.SelectMany(t => All(t, ".//SampleRef/DefaultSampleRate")).GroupBy(r => r.GetAttribute("Value")).OrderByDescending(g => g.Count()).ToList();
            if (rates.Count == 0) throw new InvalidDataException("There are no clips in the Arrangement of this set.");
            rate = int.Parse(rates[0].Key, CultureInfo.InvariantCulture);
            var main = (XmlElement)set["MainTrack"];
            double end = heard.SelectMany(Clips).Max(c => c.End) * beat;
            int length = (int)((end + 4) * rate);
            if (length > 30 * 60 * (long)rate) throw new InvalidDataException("The song is longer than half an hour, which is too much for this app.");
            var mix = new Sound2 { L = new float[length], R = new float[length], Rate = rate };

            var s = new Sound2 { L = new float[length], R = new float[length], Rate = rate };
            Func<XmlElement, List<XmlElement>> above = t => { var up = new List<XmlElement>(); XmlElement g = t; while (groups.TryGetValue(Text(g, "TrackGroupId"), out g)) up.Add(g); return up; };
            foreach (XmlElement t in heard)
            {
                string name = Text(t, "Name/EffectiveName");
                var up = above(t);
                if (new[] { t }.Concat(up).Any(x => !Is(x, "DeviceChain/Mixer/Speaker/Manual"))) { Tracks.Add(new PartMade { Name = name, Kind = Kind.LeftOut, Note = "switched off in your song" }); continue; }
                say("Playing " + name + "...");
                Array.Clear(s.L, 0, length); Array.Clear(s.R, 0, length);
                int before = Missing.Count;
                matched = false;
                var effects = All(t, "DeviceChain/DeviceChain/Devices/*").Where(On).ToList();
                bool played = true;
                if (t.Name == "AudioTrack") foreach (Clip2 c in Clips(t)) PlayAudio(s, c, name);
                else
                {
                    XmlElement instrument = effects.FirstOrDefault(d => d.Name == "DrumGroupDevice" || d.Name == "InstrumentGroupDevice" || d.Name == "OriginalSimpler" || d.Name == "MultiSampler");
                    played = instrument != null && PlayNotes(s, t, instrument, name);
                    if (instrument != null) effects.Remove(instrument);
                    if (!played) { Missing.Add(name + " is not in it, because it plays an instrument that only Live has."); Tracks.Add(new PartMade { Name = name, Kind = Kind.LeftOut, Note = "its instrument only works in Live" }); continue; }
                }
                foreach (XmlElement e in effects) Missing.Add(NameOf(e) + " on " + name + " is not in it.");
                foreach (XmlElement send in All(t, "DeviceChain/Mixer/Sends/TrackSendHolder/Send/Manual")) if (double.Parse(send.GetAttribute("Value"), CultureInfo.InvariantCulture) > 0.001) { Missing.Add("The send effects on " + name + " are not in it."); break; }
                double delay = Number(t, "TrackDelay/Value", 0) / 1000;
                if (Is(t, "TrackDelay/IsValueSampleBased")) delay = delay * 1000 / rate;
                Move(s, (int)Math.Round(delay * rate));
                Turn(s, t);
                foreach (XmlElement g in up) Turn(s, g);
                float peak = 0;
                for (int i = 0; i < length; i++) { mix.L[i] += s.L[i]; mix.R[i] += s.R[i]; peak = Math.Max(peak, Math.Max(Math.Abs(s.L[i]), Math.Abs(s.R[i]))); }
                Tracks.Add(new PartMade { Name = name, Kind = Missing.Count > before ? Kind.Part : Kind.Played, Note = Missing.Count > before ? "without its extra effects" : peak < 0.001 ? "silent"  : matched ? "as loud as in Suno's mix" : "just as in your song", Peak = peak });
            }
            foreach (XmlElement g in groups.Values) foreach (XmlElement e in All(g, "DeviceChain/DeviceChain/Devices/*").Where(On)) Missing.Add(NameOf(e) + " on " + Text(g, "Name/EffectiveName") + " is not in it.");
            // The mastering has a limiter of its own.
            foreach (XmlElement e in All(main, "DeviceChain/DeviceChain/Devices/*").Where(On)) if (e.Name != "Limiter") Missing.Add(NameOf(e) + " on the main track is not in it.");
            Turn(mix, main);
            Trim(mix);
            return mix;
        }

        static void Move(Sound2 s, int by)
        {
            if (by == 0) return;
            foreach (float[] x in new[] { s.L, s.R })
            {
                if (Math.Abs(by) >= x.Length) { Array.Clear(x, 0, x.Length); continue; }
                Array.Copy(x, Math.Max(0, -by), x, Math.Max(0, by), x.Length - Math.Abs(by));
                Array.Clear(x, by > 0 ? 0 : x.Length + by, Math.Abs(by));
            }
        }

        /// <summary>Takes the silence off the end, and off the start down to a short breath.</summary>
        static void Trim(Sound2 s)
        {
            const float Silent = 0.0003f;
            int first = 0, last = s.L.Length - 1;
            while (last > 0 && Math.Abs(s.L[last]) < Silent && Math.Abs(s.R[last]) < Silent) last--;
            while (first < last && Math.Abs(s.L[first]) < Silent && Math.Abs(s.R[first]) < Silent) first++;
            if (last == 0) throw new InvalidDataException("The song came out silent. Check that its samples are still in the project folder.");
            first = Math.Max(0, first - s.Rate / 10);
            int count = Math.Min(s.L.Length, last + s.Rate / 5) - first;
            s.L = s.L.Skip2(first, count); s.R = s.R.Skip2(first, count);
        }

        List<Clip2> Clips(XmlElement track)
        {
            return All(track, "DeviceChain/MainSequencer/" + (track.Name == "AudioTrack" ? "Sample" : "ClipTimeable") + "/ArrangerAutomation/Events/*").Where(c => !Is(c, "Disabled")).Select(c => new Clip2
            {
                Xml = c, Start = Number(c, "CurrentStart"), End = Number(c, "CurrentEnd"), Loops = Is(c, "Loop/LoopOn"),
                LoopStart = Number(c, "Loop/LoopStart"), LoopEnd = Number(c, "Loop/LoopEnd"), From = Number(c, "Loop/LoopStart") + Number(c, "Loop/StartRelative")
            }).Where(c => c.End > c.Start).ToList();
        }

        /// <summary>The stretches of a clip as (beat in the song, beat in the clip, beats), with its loop laid out.</summary>
        static IEnumerable<double[]> Laps(Clip2 c, double unit)
        {
            double at = c.Start, from = c.From;
            while (at < c.End - 1e-9)
            {
                double size = c.End - at;
                if (c.Loops && c.LoopEnd > c.LoopStart + 1e-6) size = Math.Min(size, (c.LoopEnd - from) * unit);
                if (size <= 1e-9) { if (from == c.LoopStart) yield break; from = c.LoopStart; continue; }
                yield return new[] { at, from, size };
                at += size; from = c.LoopStart;
            }
        }

        string FileOf(XmlElement sample)
        {
            var f = (XmlElement)sample.SelectSingleNode("FileRef");
            foreach (string p in new[] { Path.Combine(folder, Text(f, "RelativePath").Replace('/', Path.DirectorySeparatorChar)), Text(f, "Path") })
                if (File.Exists(p)) return p;
            throw new FileNotFoundException("The song uses a sample that isn't there any more: " + Path.GetFileName(Text(f, "Path")));
        }

        readonly Dictionary<string, Sound2> loaded = new Dictionary<string, Sound2>();
        Sound2 Load(string file)
        {
            Sound2 s;
            if (!loaded.TryGetValue(file, out s)) loaded[file] = s = Sound2.Read(file);
            return s;
        }

        void PlayAudio(Sound2 to, Clip2 c, string name)
        {
            Sound2 x = Load(FileOf((XmlElement)c.Xml["SampleRef"]));
            bool warped = Is(c.Xml, "IsWarped");
            var marks = All(c.Xml, "WarpMarkers/WarpMarker").Select(m => new[] { double.Parse(m.GetAttribute("BeatTime"), CultureInfo.InvariantCulture), double.Parse(m.GetAttribute("SecTime"), CultureInfo.InvariantCulture) }).OrderBy(m => m[0]).ToList();
            if (marks.Count < 2) warped = false;
            if (Number(c.Xml, "PitchCoarse", 0) != 0 || Number(c.Xml, "PitchFine", 0) != 0) Missing.Add("The changed pitch of a clip on " + name + " is not in it.");
            if (All(c.Xml, "Envelopes/Envelopes/*").Count > 0) Missing.Add("The clip envelopes on " + name + " are not in it.");
            double gain = Number(c.Xml, "SampleVolume", 1), unit = warped ? 1 : 1 / beat; // an unwarped clip counts in seconds
            double fadeIn = Math.Max(0.002, Number(c.Xml, "Fades/FadeInLength", 0) * beat), fadeOut = Math.Max(0.002, Number(c.Xml, "Fades/FadeOutLength", 0) * beat);
            bool stretched = false;
            foreach (double[] lap in Laps(c, unit))
            {
                double at = lap[0], from = lap[1], left = lap[2];
                while (left > 1e-9)
                {
                    double size = left, second = from, speed = 1; // seconds in the file for a second in the song
                    if (warped)
                    {
                        int i = 1;
                        while (i < marks.Count - 1 && marks[i][0] <= from + 1e-9) i++;
                        double per = (marks[i][1] - marks[i - 1][1]) / (marks[i][0] - marks[i - 1][0]);
                        second = marks[i - 1][1] + (from - marks[i - 1][0]) * per;
                        speed = per / beat;
                        if (i < marks.Count - 1) size = Math.Min(size, marks[i][0] - from);
                    }
                    if (Math.Abs(speed - 1) > 0.03) stretched = true;
                    int first = (int)Math.Round(at * beat * rate), count = (int)Math.Round((at + size) * beat * rate) - first;
                    Add(to, x, first, count, second * x.Rate, speed * x.Rate / rate, i =>
                    {
                        double now = (first + i) / (double)rate, into = now - c.Start * beat, until = c.End * beat - now;
                        return gain * Math.Min(1, Math.Max(0, Math.Min(into / fadeIn, until / fadeOut)));
                    });
                    at += size; from += size / unit; left -= size;
                }
            }
            if (stretched) Missing.Add(name + " has a stretched clip, so its pitch may be off.");
            loaded.Clear();
        }

        // ---- Notes

        bool PlayNotes(Sound2 to, XmlElement track, XmlElement instrument, string name)
        {
            Func<int, Sampler> find;
            if (instrument.Name == "DrumGroupDevice")
            {
                var pads = new Dictionary<int, Sampler>();
                foreach (XmlElement b in All(instrument, "Branches/DrumBranch"))
                {
                    int note = 128 - (int)Number(b, "BranchInfo/ReceivingNote");
                    Sampler s = Muted(b) ? null : SamplerOf((XmlElement)b.SelectSingleNode("DeviceChain/*/Devices"), Gain(b), name);
                    if (s != null) s.Choke = (int)Number(b, "BranchInfo/ChokeGroup", 0);
                    pads[note] = s;
                }
                find = k => { Sampler s; pads.TryGetValue(k, out s); return s; };
            }
            else
            {
                Sampler s = SamplerOf((XmlElement)instrument.ParentNode, 1, name, instrument);
                if (s == null) return false;
                find = k => s;
            }
            bool drums = instrument.Name == "DrumGroupDevice";
            var notes = new List<Tuple<double, double, int, int>>(); // start and length in beats, key, velocity
            foreach (Clip2 c in Clips(track))
                foreach (double[] lap in Laps(c, 1))
                    foreach (XmlElement k in All(c.Xml, "Notes/KeyTracks/KeyTrack"))
                    {
                        int key = (int)Number(k, "MidiKey");
                        foreach (XmlElement e in All(k, "Notes/MidiNoteEvent"))
                        {
                            if (e.GetAttribute("IsEnabled") == "false") continue;
                            double t = double.Parse(e.GetAttribute("Time"), CultureInfo.InvariantCulture) - lap[1];
                            if (t < -1e-9 || t >= lap[2] - 1e-9) continue;
                            notes.Add(Tuple.Create(lap[0] + t, Math.Min(double.Parse(e.GetAttribute("Duration"), CultureInfo.InvariantCulture), lap[2] - t), key, (int)Math.Round(double.Parse(e.GetAttribute("Velocity"), CultureInfo.InvariantCulture))));
                        }
                    }
            notes.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            var stops = new Dictionary<int, double>(); // walking back: when the same pad, or its choke group, plays next
            bool guessed = false;
            for (int n = notes.Count - 1; n >= 0; n--)
            {
                double at = notes[n].Item1 * beat, length = notes[n].Item2 * beat;
                int key = notes[n].Item3, velocity = notes[n].Item4;
                Sampler s = find(key);
                if (s == null || key < s.Lowest || key > s.Highest) continue;
                double stop = double.MaxValue, other;
                if (s.Cuts && stops.TryGetValue(key, out other)) stop = other;
                if (s.Choke > 0 && stops.TryGetValue(-s.Choke, out other)) stop = Math.Min(stop, other);
                stops[key] = at;
                if (s.Choke > 0) stops[-s.Choke] = at;
                int played = drums ? 60 : key;
                if (s.ByVelocity > 0) guessed = true;
                foreach (Zone2 z in s.Zones.Where(z => played >= z.KeyMin && played <= z.KeyMax && velocity >= z.VelMin && velocity <= z.VelMax))
                {
                    Sound2 x = Load(z.File);
                    double step = Math.Pow(2, (played + s.Transpose + z.Detune / 100 - z.Root) / 12) * x.Rate / rate, ring = Math.Max(0.002, s.Release);
                    double held = Math.Min(length, stop - at), over = Math.Min(held + ring, stop - at + 0.003), all = (Math.Min(z.End + 1, x.L.Length) - z.Start) / step / rate;
                    int count = (int)(Math.Min(over, all) * rate);
                    double gain = s.Gain * z.Gain * (1 - s.ByVelocity * (1 - velocity / 127.0));
                    double fall = stop - at < held + ring ? Math.Max(0, stop - at) : double.MaxValue;
                    Add(to, x, (int)(at * rate + 0.5), count, z.Start, step, i =>
                    {
                        double t = i / (double)rate, g = gain;
                        if (t > held) g *= Math.Max(0, 1 - (t - held) / ring);
                        if (t > fall) g *= Math.Max(0, 1 - (t - fall) / 0.003);
                        return g;
                    });
                }
            }
            if (guessed) LikeSuno(to, track, name);
            loaded.Clear();
            return true;
        }

        static bool Muted(XmlElement branch) { return branch.SelectSingleNode("MixerDevice/Speaker/Manual") != null && !Is(branch, "MixerDevice/Speaker/Manual"); }
        static double Gain(XmlElement branch) { return Number(branch, "MixerDevice/Volume/Manual", 1); }

        /// <summary>The sampler that plays in a list of devices, looking through racks to the sound that their knob points at.</summary>
        Sampler SamplerOf(XmlElement devices, double gain, string name, XmlElement only = null)
        {
            var on = devices == null ? new List<XmlElement>() : devices.ChildNodes.OfType<XmlElement>().Where(On).ToList();
            XmlElement d = only ?? on.FirstOrDefault(x => x.Name == "InstrumentGroupDevice" || x.Name == "OriginalSimpler" || x.Name == "MultiSampler");
            if (d == null) return null;
            if (only == null) foreach (XmlElement e in on.Where(x => x != d)) { string t = NameOf(e) + " inside " + name + " is not in it."; if (!Missing.Contains(t)) Missing.Add(t); }
            if (d.Name == "InstrumentGroupDevice")
            {
                var selector = (XmlElement)d["ChainSelector"];
                double at = Number(selector, "Manual");
                if (Steered(selector))
                {
                    // Steered by one of the rack's own knobs.
                    var knob = d["MacroControls." + Text(selector, "KeyMidi/NoteOrController")];
                    double low = Number(selector, "MidiControllerRange/Min"), high = Number(selector, "MidiControllerRange/Max");
                    if (knob != null) at = low + (high - low) * Knob(d, knob) / 127;
                }
                int point = (int)Math.Round(at);
                var picked = All(d, "Branches/InstrumentBranch").Where(b => Number(b, "BranchSelectorRange/Min") <= point && Number(b, "BranchSelectorRange/Max") >= point && !Muted(b)).ToList();
                if (picked.Count == 0) return null;
                Sampler inside = SamplerOf((XmlElement)picked[0].SelectSingleNode("DeviceChain/*/Devices"), gain * Gain(picked[0]), name);
                // Notes outside the chain's keys don't reach its sound.
                if (inside != null) { inside.Lowest = Math.Max(inside.Lowest, (int)Number(picked[0], "ZoneSettings/KeyRange/Min", 0)); inside.Highest = Math.Min(inside.Highest, (int)Number(picked[0], "ZoneSettings/KeyRange/Max", 127)); }
                return inside;
            }
            var s = new Sampler
            {
                Gain = gain * Math.Pow(10, Number(d, "VolumeAndPan/Volume/Manual") / 20), ByVelocity = Number(d, "VolumeAndPan/VolumeVelScale/Manual"), Release = Number(d, "VolumeAndPan/Envelope/ReleaseTime/Manual") / 1000,
                Transpose = Number(d, "Pitch/TransposeKey/Manual") + Number(d, "Pitch/TransposeFine/Manual") / 100, Cuts = Is(d, "Globals/RetriggerMode")
            };
            if (Is(d, "Filter/IsOn/Manual")) { string t = "The filter inside " + name + " is not in it."; if (!Missing.Contains(t)) Missing.Add(t); }
            foreach (XmlElement p in All(d, "Player/MultiSampleMap/SampleParts/MultiSamplePart"))
                s.Zones.Add(new Zone2
                {
                    KeyMin = (int)Number(p, "KeyRange/Min"), KeyMax = (int)Number(p, "KeyRange/Max"), VelMin = (int)Number(p, "VelocityRange/Min"), VelMax = (int)Number(p, "VelocityRange/Max"),
                    Root = (int)Number(p, "RootKey"), Detune = Number(p, "Detune"), Gain = Number(p, "Volume"), Start = (int)Number(p, "SampleStart"), End = (int)Number(p, "SampleEnd"), File = FileOf((XmlElement)p["SampleRef"])
                });
            return s;
        }

        /// <summary>Where a rack's knob stands. A rack inside a rack can have its knob steered by the outer one.</summary>
        static double Knob(XmlElement rack, XmlElement knob)
        {
            if (!Steered(knob)) return Number(knob, "Manual");
            for (XmlNode up = rack.ParentNode; up != null; up = up.ParentNode)
            {
                var outer = up["MacroControls." + Text(knob, "KeyMidi/NoteOrController")];
                if (outer == null) continue;
                double low = Number(knob, "MidiControllerRange/Min"), high = Number(knob, "MidiControllerRange/Max");
                return low + (high - low) * Knob((XmlElement)up, outer) / 127;
            }
            return Number(knob, "Manual");
        }

        /// <summary>Whether a rack's knob moves this control. Live keeps that as a MIDI mapping on a channel of its own.</summary>
        static bool Steered(XmlElement control) { return control["KeyMidi"] != null && Text(control, "KeyMidi/Channel") == "16" && Text(control, "KeyMidi/NoteOrController") != "-1"; }

        /// <summary>
        /// Sets from older versions of this app leave it to Live how much louder a harder hit is, which can't be worked out from
        /// outside. Those drums get the loudness they have in Suno's mix instead, whatever their fader says.
        /// </summary>
        void LikeSuno(Sound2 s, XmlElement track, string name)
        {
            string stem = Path.Combine(folder, "Samples", "Imported", name + ".wav");
            if (!File.Exists(stem)) { Missing.Add("The " + name + " come from an older version of this app, so their loudness may be a little different from Live's."); return; }
            Sound2 theirs = Sound2.Read(stem);
            Func<Sound2, List<double>> bars = x =>
            {
                int size = (int)(4 * beat * x.Rate);
                return Enumerable.Range(0, x.L.Length / size).Select(b => { double sum = 0; for (int i = b * size; i < (b + 1) * size; i++) sum += x.L[i] * x.L[i] + x.R[i] * x.R[i]; return sum / size / 2; }).Where(v => v > 1e-6).ToList();
            };
            List<double> a = bars(s), c = bars(theirs);
            if (a.Count == 0 || c.Count == 0) return;
            float g = (float)(Math.Sqrt(c.Average() / a.Average()) * Math.Pow(10, -3.0 / 20) / Number(track, "DeviceChain/Mixer/Volume/Manual"));
            for (int i = 0; i < s.L.Length; i++) { s.L[i] *= g; s.R[i] *= g; }
            matched = true;
        }
        bool matched;

        // ---- Adding sound at any pitch

        const int Taps = 16, Phases = 512;
        static readonly Dictionary<int, float[]> tables = new Dictionary<int, float[]>();

        /// <summary>Points on a smooth curve through samples. Above a speed of 1 it also takes out what would fold back.</summary>
        static float[] Table(double step)
        {
            int key = (int)Math.Ceiling(Math.Max(1, step) * 16);
            float[] t;
            if (tables.TryGetValue(key, out t)) return t;
            double cut = 16.0 / key;
            t = new float[(Phases + 1) * Taps];
            for (int p = 0; p <= Phases; p++)
            {
                double sum = 0;
                for (int k = 0; k < Taps; k++)
                {
                    double d = k - (Taps / 2 - 1) - p / (double)Phases, w = Math.Cos(Math.PI * d / Taps);
                    double v = (Math.Abs(d) < 1e-9 ? 1 : Math.Sin(Math.PI * d * cut) / (Math.PI * d * cut)) * w * w;
                    t[p * Taps + k] = (float)v;
                    sum += v;
                }
                for (int k = 0; k < Taps; k++) t[p * Taps + k] /= (float)sum;
            }
            return tables[key] = t;
        }

        static void Add(Sound2 to, Sound2 x, int first, int count, double from, double step, Func<int, double> gain)
        {
            bool plain = Math.Abs(step - 1) < 1e-5;
            int start = (int)Math.Round(from);
            float[] table = plain ? null : Table(step);
            double g = 0, next = 0;
            for (int i = 0; i < count; i++)
            {
                if ((i & 15) == 0) { g = gain(i); next = (gain(Math.Min(count, i + 16)) - g) / 16; } else g += next;
                int o = first + i;
                if (o < 0) continue;
                if (o >= to.L.Length) return;
                if (plain)
                {
                    int p = start + i;
                    if (p < 0) continue;
                    if (p >= x.L.Length) return;
                    to.L[o] += (float)(x.L[p] * g); to.R[o] += (float)(x.R[p] * g);
                    continue;
                }
                double at = from + i * step;
                int whole = (int)Math.Floor(at), row = (int)((at - whole) * Phases + 0.5) * Taps;
                if (whole >= x.L.Length) return;
                float l = 0, r = 0;
                for (int k = 0; k < Taps; k++)
                {
                    int p = whole + k - (Taps / 2 - 1);
                    if (p < 0 || p >= x.L.Length) continue;
                    l += x.L[p] * table[row + k]; r += x.R[p] * table[row + k];
                }
                to.L[o] += (float)(l * g); to.R[o] += (float)(r * g);
            }
        }
    }

    static class Arrays
    {
        public static float[] Skip2(this float[] x, int from, int count) { var y = new float[count]; Array.Copy(x, from, y, 0, count); return y; }
    }
}
