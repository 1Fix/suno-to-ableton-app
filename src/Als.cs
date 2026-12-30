using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;

namespace SunoToAbleton
{
    /// <summary>
    /// Writes a Live Set. It starts from a template inside the user's own copy of Live, so the result
    /// always matches their version. It clears the template and adds tracks, instruments and clips.
    /// </summary>
    class LiveSet : ISongSet
    {
        readonly XmlDocument doc = new XmlDocument();
        readonly XmlElement set, tracks;
        readonly XmlNode firstReturn;
        readonly XmlElement audioTemplate, midiTemplate, limiter;
        long nextId;
        int nextTrack = 100, nextClip;
        readonly string version, presets;
        readonly Dictionary<string, XmlElement> racks = new Dictionary<string, XmlElement>();

        public LiveSet(string template, double bpm, int numerator, int denominator)
        {
            using (var z = new GZipStream(File.OpenRead(template), CompressionMode.Decompress)) doc.Load(z);
            set = Need(doc.DocumentElement, "LiveSet");
            tracks = Need(set, "Tracks");
            foreach (XmlElement t in tracks.SelectNodes("MidiTrack"))
            {
                var device = t.SelectSingleNode("DeviceChain/DeviceChain/Devices/*") as XmlElement;
                if (device != null) racks[Need(t, "Name/EffectiveName").GetAttribute("Value")] = device;
            }
            limiter = tracks.SelectSingleNode(".//Limiter") as XmlElement;
            midiTemplate = Emptied(Need(tracks, "MidiTrack"));
            audioTemplate = Emptied(Need(tracks, "AudioTrack"));
            foreach (XmlElement t in tracks.ChildNodes.OfType<XmlElement>().ToList())
                if (t.Name != "ReturnTrack") tracks.RemoveChild(t);
            firstReturn = tracks.ChildNodes.OfType<XmlElement>().FirstOrDefault();
            nextId = long.Parse(Need(set, "NextPointeeId").GetAttribute("Value"), CultureInfo.InvariantCulture);

            XmlElement mixer = Need(set, "MainTrack/DeviceChain/Mixer");
            SetMain(mixer, "Tempo", bpm);
            SetMain(mixer, "TimeSignature", numerator - 1 + 99 * (int)Math.Round(Math.Log(denominator, 2)));
            // Live 12.4 added a few fields to clips. A set must hold exactly the fields of the version it names.
            version = doc.DocumentElement.GetAttribute("MinorVersion"); // such as 12.0_12117
            int build;
            if (!version.StartsWith("12.") || !int.TryParse(version.Substring(version.IndexOf('_') + 1), out build))
                throw new InvalidDataException("This tool needs Ableton Live 12.");
            olderClips = build < 12402;
            Signature = new[] { numerator, denominator };
            Set(set, "SelectedDocumentViewInMainWindow", 0); // open on the Arrangement
            Set(set, "Transport/LoopOn", "false");
            // .../Core Library/Templates/Quick Start Song.als sits beside .../Core Library/Devices/Instruments
            presets = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(template))), "Devices", "Instruments");
        }

        readonly int[] Signature;
        readonly bool olderClips;

        /// <summary>A copy of a template track with its devices, clips and mixer settings cleared.</summary>
        static XmlElement Emptied(XmlElement track)
        {
            var t = (XmlElement)track.CloneNode(true);
            Need(t, "DeviceChain/DeviceChain/Devices").RemoveAll();
            foreach (XmlElement v in t.SelectNodes(".//ClipSlotList/ClipSlot/ClipSlot/Value")) v.RemoveAll();
            foreach (XmlElement v in t.SelectNodes("DeviceChain/Mixer/Sends/TrackSendHolder/Send/Manual")) v.SetAttribute("Value", "0.0003162277571"); // off
            return t;
        }

        /// <summary>Whether this copy of Live has what it takes to play the song's own sounds: racks with samplers in them.</summary>
        public bool HasRacks { get { return new[] { "Drums", "Keys", "Bass" }.All(racks.ContainsKey) && racks["Drums"].Name == "DrumGroupDevice" && ZonePlayer() != null; } }

        /// <summary>A sampler from Live's own racks that already holds several samples, so it is laid out for many zones.</summary>
        XmlElement ZonePlayer()
        {
            return racks["Keys"].SelectNodes(".//OriginalSimpler").OfType<XmlElement>().FirstOrDefault(s => s.SelectNodes("Player/MultiSampleMap/SampleParts/MultiSamplePart").Count > 1);
        }

        /// <summary>Puts an instrument on a track. False when this copy of Live doesn't have it.</summary>
        bool AddSound(XmlElement track, Sound sound)
        {
            bool own = sound.Zones != null || sound.Kits != null;
            // The song's own sounds go first on a rack, with one of Live's as a spare on the same knob.
            string rack = sound.Rack ?? (own ? "Keys" : null);
            XmlElement source, preset = sound.Preset == null ? null : Sound.LoadPreset(Path.Combine(presets, sound.Preset.Replace('/', Path.DirectorySeparatorChar)), version);
            if (rack != null) racks.TryGetValue(rack, out source);
            else source = preset;
            if (source == null) return false;
            var device = (XmlElement)doc.ImportNode(source, true);
            int choice = own ? 1 : sound.Choice;
            if (sound.Kits != null) UseKits(device, sound.Kits, sound.SongPads);
            if (sound.Zones != null)
            {
                var player = (XmlElement)ZonePlayer().CloneNode(true);
                Load(player, sound.Zones, 0);
                UseChain(device, 0, "This song", player);
                for (int i = 0; i < sound.Swaps.Count; i++)
                {
                    var swap = (XmlElement)ZonePlayer().CloneNode(true);
                    Load(swap, sound.Swaps[i], 0);
                    Set(swap, "VolumeAndPan/Envelope/ReleaseTime/Manual", 60);
                    UseChain(device, 1 + i, sound.Swaps[i][0].Name, swap);
                }
                // One of Live's as a spare, and a light one. All five on every track is over a gigabyte of samples.
                if (preset != null && sound.Spare) UseChain(device, Spare, char.ToUpper(sound.Label[0]) + sound.Label.Substring(1), (XmlElement)doc.ImportNode(preset, true));
                foreach (XmlElement other in device.SelectNodes("Branches/InstrumentBranch").OfType<XmlElement>().Skip(1))
                    Range(Need(other, "ZoneSettings"), "KeyRange", 0, sound.HighestKey); // the ones above only play the song's cuts
                KeepOnly(device.SelectNodes("Branches/InstrumentBranch").OfType<XmlElement>().ToList(), i => i <= sound.Swaps.Count || i == Spare && sound.Spare);
            }
            if (own) Tidy(device, sound);
            device.SetAttribute("Id", "0");
            Renumber(device);
            // The first knob on these racks picks the sound: one of five, or one of six kits on the drums.
            if (rack == "Drums") Set(device, "MacroControls.0/Manual", KitKnob[choice - 1]);
            else if (choice > 0) Set(device, "MacroControls.0/Manual", (choice - 1) * 127 / 4.0);
            Need(track, "DeviceChain/DeviceChain/Devices").AppendChild(device);
            return true;
        }

        public const int MostSwaps = 3;
        const int Spare = 4; // the last sound on Live's bass and keys racks is a plain synth with no samples
        /// <summary>
        /// Live's rack comes with effects, knobs and saved knob settings for its own sounds. Left in, the effects would squash
        /// and overdrive the song's drums, and the settings would switch the sound under a name like "Grand Piano".
        /// </summary>
        static void Tidy(XmlElement device, Sound sound)
        {
            foreach (XmlElement effect in device.SelectNodes("ReturnBranches/*/DeviceChain/*/Devices/*"))
            {
                Set(effect, "On/Manual", "false");
                foreach (XmlNode mapped in effect.SelectNodes(".//KeyMidi")) mapped.ParentNode.RemoveChild(mapped);
            }
            foreach (XmlElement rack in device.SelectNodes("descendant-or-self::*[MacroVariations]"))
                Need(rack, "MacroVariations/MacroSnapshots").RemoveAll();
            Set(device, "NumVisibleMacroControls", 1);
            Set(device, "MacroDisplayNames.0", sound.Kits != null ? "Drum kit" : "Sound");
            Set(device, "UserName", sound.Kits != null ? "Song drums, then your kits" : "Song sound, then others");
        }

        const int LiveKits = 2;   // how many of Live's own kits to keep when the user has no drum sounds of their own

        /// <summary>Takes sounds off a rack, and lets the ones left fill the whole turn of the knob.</summary>
        static void KeepOnly(List<XmlElement> chains, Func<int, bool> keep)
        {
            Func<XmlElement, string, int> edge = (c, side) => int.Parse(Need(c, "BranchSelectorRange/" + side).GetAttribute("Value"), CultureInfo.InvariantCulture);
            chains = chains.OrderBy(c => edge(c, "Min")).ToList();
            int first = edge(chains[0], "Min"), last = chains.Max(c => edge(c, "Max"));
            var left = chains.Where((c, i) => keep(i)).ToList();
            foreach (XmlElement c in chains.Except(left)) c.ParentNode.RemoveChild(c);
            for (int i = 0; i < left.Count; i++)
                Range(left[i], "BranchSelectorRange", i == 0 ? first : edge(left[i], "Min"), i == left.Count - 1 ? last : edge(left[i + 1], "Min") - 1);
        }

        static readonly int[] KitKnob = { 0, 26, 52, 77, 102, 127 };

        static void UseChain(XmlElement rack, int index, string name, XmlElement device)
        {
            var chain = (XmlElement)rack.SelectNodes("Branches/InstrumentBranch")[index];
            XmlElement devices = Need(chain, "DeviceChain/*/Devices");
            devices.RemoveAll();
            device.SetAttribute("Id", "0");
            devices.AppendChild(device);
            Set(chain, "Name/EffectiveName", name);
            Set(chain, "Name/UserName", name);
            Set(chain, "MixerDevice/Volume/Manual", 1);
        }

        /// <summary>Fills a drum rack's first kits with other sounds. If that is only the song's own, a few of Live's stay too.</summary>
        static void UseKits(XmlElement rack, List<Dictionary<int, List<Zone>>> kits, List<int> songPads)
        {
            var player = (XmlElement)Need(rack, "Branches/DrumBranch/DeviceChain/*/Devices//OriginalSimpler").CloneNode(true);
            foreach (XmlElement pad in rack.SelectNodes("Branches/DrumBranch"))
            {
                int note = 128 - int.Parse(Need(pad, "BranchInfo/ReceivingNote").GetAttribute("Value"), CultureInfo.InvariantCulture);
                var choices = pad.SelectNodes("DeviceChain/*/Devices/InstrumentGroupDevice/Branches/InstrumentBranch").OfType<XmlElement>()
                    .OrderBy(c => int.Parse(Need(c, "BranchSelectorRange/Min").GetAttribute("Value"), CultureInfo.InvariantCulture)).ToList();
                // Every pad has the same positions on the knob. Where a kit has no sound for a pad, the pad is silent.
                int filled = Math.Min(kits.Count, choices.Count), positions = Math.Min(choices.Count, kits.Count == 1 ? filled + LiveKits : filled);
                for (int k = 0; k < positions; k++)
                {
                    List<Zone> zones = null;
                    if (k >= filled && !songPads.Contains(note)) continue; // one of Live's
                    if (k >= filled || !kits[k].TryGetValue(note, out zones))
                    {
                        Need(choices[k], "DeviceChain/*/Devices").RemoveAll();
                        Set(choices[k], "Name/EffectiveName", "Silent");
                        Set(choices[k], "Name/UserName", "Silent");
                        continue;
                    }
                    var simpler = (XmlElement)player.CloneNode(true);
                    Load(simpler, zones, 0);
                    XmlElement devices = Need(choices[k], "DeviceChain/*/Devices");
                    devices.RemoveAll();
                    simpler.SetAttribute("Id", "0");
                    devices.AppendChild(simpler);
                    Set(choices[k], "Name/EffectiveName", zones[0].Name);
                    Set(choices[k], "Name/UserName", zones[0].Name);
                    Set(choices[k], "MixerDevice/Volume/Manual", 1);
                }
                KeepOnly(choices, i => i < positions);
                if (songPads.Contains(note)) Set(pad, "BranchInfo/ChokeGroup", 0); // a hi-hat must not cut the song's own sound short
                string label = songPads.Contains(note) ? "Song " + (52 - note) + (kits[0].ContainsKey(note) ? "" : " (knob on 2)") : Cutter.DrumName(note);
                Set(pad, "Name/EffectiveName", label);
                Set(pad, "Name/UserName", label);
            }
        }

        /// <summary>Puts samples in a sampler and sets it to play them as they are.</summary>
        static void Load(XmlElement simpler, List<Zone> zones, double velocityToVolume)
        {
            foreach (XmlNode mapped in simpler.SelectNodes(".//KeyMidi")) mapped.ParentNode.RemoveChild(mapped); // the rack's knobs no longer steer it
            Set(simpler, "VolumeAndPan/Volume/Manual", zones[0].VolumeDb);
            Set(simpler, "VolumeAndPan/VolumeVelScale/Manual", velocityToVolume);
            Set(simpler, "VolumeAndPan/Envelope/AttackTime/Manual", 0.1);
            Set(simpler, "VolumeAndPan/Envelope/SustainLevel/Manual", 1);
            bool drum = zones[0].KeyMin == 0 && zones[0].KeyMax == 127 && zones[0].Drum;
            Set(simpler, "VolumeAndPan/Envelope/ReleaseTime/Manual", drum ? 9999 : 10);
            Set(simpler, "Filter/IsOn/Manual", "false");
            Set(simpler, "Pitch/TransposeKey/Manual", 0);
            Set(simpler, "Pitch/TransposeFine/Manual", 0);
            Set(simpler, "Globals/RetriggerMode", drum ? "true" : "false"); // a note may ring on into the next one of its own pitch
            Set(simpler, "Player/MultiSampleMap/LoadInRam", zones.Sum(z => z.Frames) < 20000000 ? "true" : "false"); // short sounds needn't be read from the disk while playing
            XmlElement parts = Need(simpler, "Player/MultiSampleMap/SampleParts");
            var blank = (XmlElement)Need(parts, "MultiSamplePart").CloneNode(true);
            parts.RemoveAll();
            for (int i = 0; i < zones.Count; i++)
            {
                var part = (XmlElement)blank.CloneNode(true);
                part.SetAttribute("Id", i.ToString());
                Load(part, zones[i]);
                Set(part, "Selection", i == 0 ? "true" : "false");
                parts.AppendChild(part);
            }
        }

        static void Load(XmlElement part, Zone zone)
        {
            XmlElement source = Need(part, "SampleRef/FileRef");
            long last = zone.Frames - 1;
            Set(part, "Name", zone.Name);
            Range(part, "KeyRange", zone.KeyMin, zone.KeyMax);
            Range(part, "VelocityRange", zone.VelMin, zone.VelMax);
            Set(part, "RootKey", zone.Root);
            Set(part, "Detune", 0);
            Set(part, "TuneScale", 100);
            Set(part, "Volume", 1);
            Set(part, "Panorama", 0);
            Set(part, "SampleStart", 0);
            Set(part, "SampleEnd", last);
            foreach (string loop in new[] { "SustainLoop", "ReleaseLoop" }) { Set(part, loop + "/Start", 0); Set(part, loop + "/End", last); }
            Set(part, "SustainLoop/Mode", 0);
            Set(source, "RelativePathType", 3); // inside this project
            Set(source, "RelativePath", zone.Relative);
            Set(source, "Path", zone.File.Replace('\\', '/'));
            Set(source, "Type", 1);
            foreach (string s in new[] { "LivePackName", "LivePackId" }) Set(source, s, "");
            foreach (string s in new[] { "OriginalFileSize", "OriginalCrc" }) Set(source, s, 0);
            Set(part, "SampleRef/LastModDate", 0);
            Need(part, "SampleRef/SourceContext").RemoveAll();
            Set(part, "SampleRef/DefaultDuration", zone.Frames);
            Set(part, "SampleRef/DefaultSampleRate", zone.Rate);
            foreach (string s in new[] { "SlicePoints", "InitialSlicePointsFromOnsets" }) Need(part, s).RemoveAll();
        }

        static void Range(XmlElement part, string name, int min, int max)
        {
            foreach (string s in new[] { "Min", "CrossfadeMin" }) Set(part, name + "/" + s, min);
            foreach (string s in new[] { "Max", "CrossfadeMax" }) Set(part, name + "/" + s, max);
        }

        /// <summary>A setting on the main track is stored twice: as its value, and as the start of its automation.</summary>
        void SetMain(XmlElement mixer, string name, double value)
        {
            Set(mixer, name + "/Manual", value);
            string target = Need(mixer, name + "/AutomationTarget").GetAttribute("Id");
            foreach (XmlElement env in set.SelectNodes("MainTrack/AutomationEnvelopes/Envelopes/AutomationEnvelope"))
                if (Need(env, "EnvelopeTarget/PointeeId").GetAttribute("Value") == target)
                    foreach (XmlElement e in env.SelectNodes("Automation/Events/*")) e.SetAttribute("Value", Num(value));
        }

        /// <summary>
        /// Plays the whole song about as loud as Suno's own mix. Suno's stems add up to more than full volume, so a limiter
        /// on the main track holds the peaks. Without one to borrow from Live's template, the song is turned down instead.
        /// </summary>
        /// <param name="gain">In decibels.</param>
        public void Finish(double gain)
        {
            if (limiter == null) { SetMain(Need(set, "MainTrack/DeviceChain/Mixer"), "Volume", 0.43); return; }
            var device = (XmlElement)limiter.CloneNode(true);
            foreach (XmlNode mapped in device.SelectNodes(".//KeyMidi")) mapped.ParentNode.RemoveChild(mapped);
            Set(device, "On/Manual", "true");
            Set(device, "Gain/Manual", gain);
            Set(device, "Ceiling/Manual", -0.3);
            Set(device, "AutoRelease/Manual", "true");
            Set(device, "Maximize/Manual", "false");
            device.SetAttribute("Id", "0");
            Renumber(device);
            Need(set, "MainTrack/DeviceChain/DeviceChain/Devices").AppendChild(device);
            SetMain(Need(set, "MainTrack/DeviceChain/Mixer"), "Volume", 1);
        }

        /// <summary>Turns the main track down to nothing, evenly to the ear.</summary>
        public void FadeOut(double from, double to, double bar)
        {
            XmlElement mixer = Need(set, "MainTrack/DeviceChain/Mixer"), envelopes = Need(set, "MainTrack/AutomationEnvelopes/Envelopes");
            double volume = double.Parse(Need(mixer, "Volume/Manual").GetAttribute("Value"), CultureInfo.InvariantCulture);
            string target = Need(mixer, "Volume/AutomationTarget").GetAttribute("Id");
            foreach (XmlElement old in envelopes.SelectNodes("AutomationEnvelope").OfType<XmlElement>().Where(e => Need(e, "EnvelopeTarget/PointeeId").GetAttribute("Value") == target).ToList()) envelopes.RemoveChild(old);
            var ids = envelopes.SelectNodes("AutomationEnvelope").OfType<XmlElement>().Select(e => int.Parse(e.GetAttribute("Id"))).DefaultIfEmpty(-1);
            XmlElement envelope = doc.CreateElement("AutomationEnvelope");
            envelope.SetAttribute("Id", (ids.Max() + 1).ToString());
            envelope.InnerXml = "<EnvelopeTarget><PointeeId Value=\"" + target + "\" /></EnvelopeTarget><Automation><Events /><AutomationTransformViewState><IsTransformPending Value=\"false\" /><TimeAndValueTransforms /></AutomationTransformViewState></Automation>";
            XmlElement events = Need(envelope, "Automation/Events");
            int id = 0;
            Action<double, double> add = (time, value) =>
            {
                XmlElement e = doc.CreateElement("FloatEvent");
                e.SetAttribute("Id", (id++).ToString());
                e.SetAttribute("Time", Num(time));
                e.SetAttribute("Value", Num(value));
                events.AppendChild(e);
            };
            add(-63072000, volume); // Live's mark for "before the song"
            add(from, volume);
            double[] shape = { 0.86, 0.72, 0.58, 0.44, 0.31, 0.19, 0.08 };
            for (int i = 0; i < shape.Length; i++) add(from + (to - from) * (i + 1) / (shape.Length + 1), volume * shape[i]);
            add(to, 0.0003162277571); // the lowest the fader goes
            envelopes.AppendChild(envelope);
        }

        /// <summary>Tells Live the song's key, so its note editor marks the notes that fit.</summary>
        public void SetKey(string key)
        {
            Set(set, "ScaleInformation/Root", Array.IndexOf(Musical.Names, key.Split(' ')[0]));
            Set(set, "ScaleInformation/Name", key.EndsWith("minor") ? 1 : 0);
        }

        public void AddMarker(string name, double beat)
        {
            XmlElement list = Need(set, "Locators/Locators"), marker = doc.CreateElement("Locator");
            marker.SetAttribute("Id", list.SelectNodes("Locator").Count.ToString());
            foreach (var field in new[] { new[] { "LomId", "0" }, new[] { "Time", Num(beat) }, new[] { "Name", name }, new[] { "Annotation", "" }, new[] { "IsSongStart", "false" } })
            {
                XmlElement e = doc.CreateElement(field[0]);
                e.SetAttribute("Value", field[1]);
                marker.AppendChild(e);
            }
            list.AppendChild(marker);
        }

        /// <param name="start">Seconds into the file where the clip starts.</param>
        /// <param name="at">Beat in the song where the clip starts.</param>
        /// <param name="warp">Pairs of (seconds in the file, beat in the song) that tie the audio to the grid.</param>
        public void AddAudio(string name, int color, bool muted, string file, string relative, AudioInfo info,
            double start, double at, IList<KeyValuePair<double, double>> warp, int warpMode, double volume = 1)
        {
            XmlElement track = AddTrack(audioTemplate, name, color, muted);
            double end = BeatAt(warp, info.Seconds), begin = BeatAt(warp, start);
            XmlElement clip = Clip("AudioClip", ClipXml.Audio, name, color, at, end - begin, begin);
            Set(clip, "SampleRef/FileRef/RelativePath", relative);
            Set(clip, "SampleRef/FileRef/Path", file.Replace('\\', '/'));
            Set(clip, "SampleRef/LastModDate", (long)(File.GetLastWriteTimeUtc(file) - new DateTime(1970, 1, 1)).TotalSeconds);
            Set(clip, "SampleRef/DefaultDuration", info.Frames);
            Set(clip, "SampleRef/DefaultSampleRate", info.SampleRate);
            Set(clip, "WarpMode", warpMode);
            XmlElement markers = Need(clip, "WarpMarkers");
            int id = 0;
            var ties = warp.ToList();
            if (ties[0].Key < 0)
            {
                // Bar 1 can start before the recording does, but Live never puts a marker there itself. The same line starts at 0 instead.
                ties.RemoveAll(m => m.Key < 0.01);
                ties.Insert(0, new KeyValuePair<double, double>(0, BeatAt(warp, 0)));
                if (ties.Count == 1) ties.Add(new KeyValuePair<double, double>(1, BeatAt(warp, 1)));
            }
            foreach (var m in ties)
            {
                XmlElement e = doc.CreateElement("WarpMarker");
                e.SetAttribute("Id", (id++).ToString());
                e.SetAttribute("SecTime", Num(m.Key));
                e.SetAttribute("BeatTime", Num(m.Value));
                markers.AppendChild(e);
            }
            Set(track, "DeviceChain/Mixer/Volume/Manual", volume);
            Need(track, "DeviceChain/MainSequencer/Sample/ArrangerAutomation/Events").AppendChild(clip);
        }

        /// <summary>Adds a MIDI track. Mute it when it has an instrument and the song is playing as audio.</summary>
        /// <returns>Whether it got its instrument.</returns>
        public bool AddMidi(string name, int color, Sound sound, bool mute, List<Note> notes, double at, double length, double volume = 1, double early = 0)
        {
            XmlElement track = AddTrack(midiTemplate, name, color, false);
            bool playable = AddSound(track, sound);
            Set(track, "DeviceChain/Mixer/Volume/Manual", volume);
            Set(track, "TrackDelay/Value", -1000 * early); // in ms
            Set(track, "TrackDelay/IsValueSampleBased", "false");
            if (playable && mute) Set(track, "DeviceChain/Mixer/Speaker/Manual", "false");
            XmlElement clip = Clip("MidiClip", ClipXml.Midi, name, color, at, length, 0);
            XmlElement keys = Need(clip, "Notes/KeyTracks");
            int noteId = 1, keyId = 0;
            foreach (var key in notes.GroupBy(n => n.Key).OrderBy(g => g.Key))
            {
                XmlElement keyTrack = Add(keys, "KeyTrack");
                keyTrack.SetAttribute("Id", (keyId++).ToString());
                XmlElement list = Add(keyTrack, "Notes");
                foreach (Note n in key)
                {
                    XmlElement e = Add(list, "MidiNoteEvent");
                    e.SetAttribute("Time", Num(n.Beat));
                    e.SetAttribute("Duration", Num(n.Length));
                    e.SetAttribute("Velocity", n.Velocity.ToString());
                    e.SetAttribute("OffVelocity", "64");
                    e.SetAttribute("NoteId", (noteId++).ToString());
                }
                Add(keyTrack, "MidiKey").SetAttribute("Value", key.Key.ToString());
            }
            Set(clip, "Notes/NoteIdGenerator/NextId", noteId);
            Need(track, "DeviceChain/MainSequencer/ClipTimeable/ArrangerAutomation/Events").AppendChild(clip);
            return playable;
        }

        public void Save(string path)
        {
            Set(set, "NextPointeeId", nextId);
            using (var z = new GZipStream(File.Create(path), CompressionMode.Compress))
            using (var w = XmlWriter.Create(z, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true, IndentChars = "\t" }))
                doc.Save(w);
        }

        XmlElement AddTrack(XmlElement template, string name, int color, bool muted)
        {
            var t = (XmlElement)template.CloneNode(true);
            t.SetAttribute("Id", (nextTrack++).ToString());
            Renumber(t);
            Set(t, "Name/EffectiveName", name);
            Set(t, "Name/UserName", name);
            Set(t, "Color", color);
            Set(t, "TrackGroupId", -1);
            Set(t, "DeviceChain/Mixer/Speaker/Manual", muted ? "false" : "true");
            tracks.InsertBefore(t, firstReturn);
            return t;
        }

        /// <summary>Every knob and button in a set has its own number. A copy needs new ones.</summary>
        void Renumber(XmlElement copy)
        {
            var renamed = new Dictionary<string, string>();
            foreach (XmlElement e in copy.SelectNodes(".//*[@Id]"))
            {
                if (!(e.Name == "Pointee" || e.Name.EndsWith("Target") || e.Name.StartsWith("ControllerTargets."))) continue;
                string id = (nextId++).ToString();
                renamed[e.GetAttribute("Id")] = id;
                e.SetAttribute("Id", id);
            }
            foreach (XmlElement e in copy.SelectNodes(".//PointeeId"))
                if (renamed.ContainsKey(e.GetAttribute("Value"))) e.SetAttribute("Value", renamed[e.GetAttribute("Value")]);
        }

        XmlElement Clip(string type, string xml, string name, int color, double at, double length, double from)
        {
            var part = new XmlDocument();
            part.LoadXml(xml);
            var clip = (XmlElement)doc.ImportNode(part.DocumentElement, true);
            if (olderClips)
                foreach (XmlNode n in clip.SelectNodes("AutomationEnvelopesListWrapper | SampleRef/SamplesToAutoWarp | SampleRef/FileRef/SourceHint")) n.ParentNode.RemoveChild(n);
            clip.SetAttribute("Id", (nextClip++).ToString());
            clip.SetAttribute("Time", Num(at));
            Set(clip, "CurrentStart", at);
            Set(clip, "CurrentEnd", at + length);
            foreach (string s in new[] { "LoopStart", "HiddenLoopStart" }) Set(clip, "Loop/" + s, from);
            foreach (string s in new[] { "LoopEnd", "OutMarker", "HiddenLoopEnd" }) Set(clip, "Loop/" + s, from + length);
            Set(clip, "ScrollerTimePreserver/LeftTime", from);
            Set(clip, "ScrollerTimePreserver/RightTime", from + length);
            Set(clip, "TimeSignature/TimeSignatures/RemoteableTimeSignature/Numerator", Signature[0]);
            Set(clip, "TimeSignature/TimeSignatures/RemoteableTimeSignature/Denominator", Signature[1]);
            Set(clip, "Name", name);
            Set(clip, "Color", color);
            return clip;
        }

        public static double BeatAt(IList<KeyValuePair<double, double>> warp, double seconds)
        {
            int i = 1;
            while (i < warp.Count - 1 && warp[i].Key < seconds) i++;
            var a = warp[i - 1]; var b = warp[i];
            return a.Value + (seconds - a.Key) * (b.Value - a.Value) / (b.Key - a.Key);
        }

        XmlElement Add(XmlElement parent, string name) { return (XmlElement)parent.AppendChild(doc.CreateElement(name)); }

        static XmlElement Need(XmlElement parent, string path)
        {
            var e = parent.SelectSingleNode(path) as XmlElement;
            if (e == null) throw new InvalidDataException("This version of Live lays out its sets in a way this tool doesn't know (" + path + " is missing).");
            return e;
        }

        static void Set(XmlElement parent, string path, object value)
        {
            Need(parent, path).SetAttribute("Value", value is double ? Num((double)value) : Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        static string Num(double v) { return v.ToString("0.###############", CultureInfo.InvariantCulture); }
    }

    /// <summary>Finds the template to start from inside the Live 12 on this PC.</summary>
    static class LiveFinder
    {
        public static string Template()
        {
            var installs = new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ProgramFiles }
                .Select(f => Path.Combine(Environment.GetFolderPath(f), "Ableton")).Where(Directory.Exists)
                .SelectMany(r => Directory.GetDirectories(r, "Live 12*")).OrderByDescending(d => d).ToList();
            // The first comes with drums, bass and keys ready to play. The second is the plain blank set.
            var templates = new[] { "Core Library/Templates/Quick Start Song.als", "Builtin/Templates/DefaultLiveSet.als" };
            return templates.SelectMany(t => installs.Select(d => Path.Combine(d, "Resources", t.Replace('/', Path.DirectorySeparatorChar))))
                .FirstOrDefault(File.Exists);
        }
    }
}
