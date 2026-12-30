using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SunoToAbleton
{
    class Options
    {
        public double Bpm;
        public string OutputFolder, Template, Sounds;
        public bool FadeOut, UnevenDrums, KeepSpares;
        public Target Target;
        public Func<bool> Stopped = () => false; // asked between steps, to give up and clean up
    }

    class Result
    {
        public string ProjectFolder, SetFile, CompareFile, Report, Song, Key;
        public Target Target;
        public double Bpm, Seconds, Loudness, TruePeak;
        public bool IsMaster; // then SetFile is the finished WAV
        public List<PartMade> Parts = new List<PartMade>();
        public List<string> Missing = new List<string>(); // what a master had to leave out
    }

    enum Kind { Midi, Audio, LeftOut, Played, Part }

    /// <summary>What became of one of Suno's parts.</summary>
    class PartMade { public string Name, Note; public Kind Kind; public double Peak; }

    /// <summary>Suno export in, Ableton project out.</summary>
    static class Converter
    {
        const double SilentPeakDb = -50;
        const int Regular = 3; // hits a drum needs in the song to be part of the kits
        public const double Headroom = 3; // dB that every rebuilt track is turned down, and the main track up again, so that no track's meter goes red
        const double DriftToFix = 0.010; // seconds; below this one steady tempo is enough

        class Loaded { public Stem Stem; public string File; public AudioInfo Info; }

        public static Result Run(string[] inputs, Options options, Action<string> say)
        {
            Action<string> tell = say;
            say = t => { if (options.Stopped()) throw new OperationCanceledException("Stopped. Nothing was kept."); tell(t); };
            string template = options.Target != Target.Ableton ? null : options.Template ?? LiveFinder.Template();
            if (template == null && options.Target == Target.Ableton) throw new FileNotFoundException("Can't find Ableton Live 12 on this PC. If you use another program, pick it under \"Make it for\" on the right.");
            string scratch = Path.Combine(Path.GetTempPath(), "SunoToAbleton-" + Guid.NewGuid().ToString("N"));
            string project = null;
            try
            {
                say("Looking through the files...");
                SunoExport export = SunoExport.Find(inputs, scratch);
                if (export.Stems.Count + export.Midi.Count == 0) throw new InvalidDataException("No Suno stems (WAV or MP3) or MIDI files found there.");
                string outer = options.OutputFolder ?? Path.GetDirectoryName(Path.GetFullPath(inputs[0]).TrimEnd('\\', '/'));
                project = NewFolder(outer, export.Song + Ending(options.Target));
                Result result = Build(export, options, template, project, say);
                tell("Done.");
                return result;
            }
            catch
            {
                if (project != null) Directory.Delete(project, true); // only ever a folder made by this run
                throw;
            }
            finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
        }

        static Result Build(SunoExport export, Options options, string template, string project, Action<string> say)
        {
            var report = new List<string>();
            var outcome = new List<PartMade>();
            Action<string, Kind, string> became = (part, kind, note) => outcome.Add(new PartMade { Name = part, Kind = kind, Note = note });
            string samples = Path.Combine(project, "Samples", "Imported");
            Directory.CreateDirectory(samples);
            bool live = options.Target == Target.Ableton, reaper = options.Target == Target.Reaper;
            if (live) Directory.CreateDirectory(Path.Combine(project, "Ableton Project Info")); // how Live recognises a project

            var stems = new List<Loaded>();
            var read = new Loaded[export.Stems.Count];
            try
            {
                Parallel.For(0, read.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, i =>
                {
                    Stem s = export.Stems[i];
                    say("Reading " + s.Part + "...");
                    string file = Path.Combine(samples, SunoExport.Clean(s.Part) + ".wav");
                    read[i] = new Loaded { Stem = s, File = file, Info = AudioFile.Import(s.Path, file) };
                });
            }
            catch (AggregateException e) { throw e.InnerException; }
            foreach (Loaded l in read)
            {
                if (l.Info.PeakDb < SilentPeakDb) { File.Delete(l.File); report.Add("Left out " + l.Stem.Part + ": it is silent."); became(l.Stem.Part, Kind.LeftOut, "silent"); }
                else stems.Add(l);
            }
            if (stems.Count > 1 && stems.Max(l => l.Info.Seconds) - stems.Min(l => l.Info.Seconds) > 0.05)
                report.Add("The stems are not all the same length. Check that they come from the same export.");
            Loaded mix = null;
            if (export.FullMix != null)
            {
                say("Reading the full song...");
                string file = Path.Combine(samples, "Full song.wav");
                mix = new Loaded { File = file, Info = AudioFile.Import(export.FullMix, file) };
            }

            var midis = new List<KeyValuePair<Stem, MidiFile>>();
            foreach (Stem m in export.Midi)
            {
                MidiFile f = MidiFile.Read(m.Path);
                if (f.Parts.Any(p => p.Notes.Count > 0)) midis.Add(new KeyValuePair<Stem, MidiFile>(m, f));
                else report.Add("Left out " + m.Part + " MIDI: it has no notes.");
            }
            if (stems.Count + midis.Count == 0) throw new InvalidDataException("Every file in there is silent or empty.");

            say("Finding the tempo and beat 1...");
            MidiFile map = midis.Select(m => m.Value).FirstOrDefault(m => m.HasTempo);
            double bpm = options.Bpm, offset = 0;
            bool placed = false;
            if (bpm <= 0 && map != null) bpm = Round(map);
            if (bpm <= 0) bpm = export.NamedBpm;

            // MIDI without a tempo counts at 120 BPM, as the MIDI standard says, whatever the song's tempo is. That is what comes straight
            // from Suno. Some programs leave the tempo out and mean the song's own, so when that is known the better fit wins.
            Func<bool, Aligner> align = standard =>
            {
                var a = new Aligner();
                foreach (var m in midis)
                {
                    Loaded audio = stems.FirstOrDefault(s => s.Stem.Part.Equals(m.Key.Part, StringComparison.OrdinalIgnoreCase));
                    if (audio != null) a.Add(audio.Info, m.Value.Parts.SelectMany(p => p.Notes).Select(n => m.Value.HasTempo || standard ? m.Value.SecondsAt(n.Beat) : n.Beat * 60 / bpm));
                }
                return a;
            };
            var aligner = align(true);
            bool byClock = map == null && midis.Count > 0;
            if (byClock && bpm > 0)
            {
                Aligner other = align(false);
                if (other.Best >= aligner.Best) { aligner = other; byClock = false; }
            }
            bool guessed = false; // whether only the beat is known, and not which one starts the bar
            List<KeyValuePair<double, double>> ties = null; // seconds after beat 1 and the beat there, when the tempo changes on the way
            if (byClock && aligner.Stems > 0 && aligner.TryGetOffset(out offset))
            {
                // The notes only say when they sound, so the beat comes from the sound of the drums, or else from the notes.
                Loaded beat = stems.FirstOrDefault(s => s.Stem.Part.StartsWith("Drums")) ?? mix;
                double found = 0, first = 0;
                var hits = midis.SelectMany(m => m.Value.Parts.SelectMany(p => p.Notes).Select(n => m.Value.SecondsAt(n.Beat))).ToList();
                if (beat != null && Aligner.EstimateBeat(beat.Info.Envelope, bpm, out found, out first)) first -= offset;
                else if (!Aligner.EstimateBeat(Aligner.Clicks(hits), bpm, out found, out first)) found = bpm;
                double[] kicks = midis.Where(m => IsDrums(m.Key.Part)).SelectMany(m => m.Value.Parts.Where(p => p.Instrument == "Drums").SelectMany(p => p.Notes)
                    .Where(n => Cutter.Pad(n.Key) == 36).Select(n => m.Value.SecondsAt(n.Beat))).OrderBy(s => s).ToArray();
                ties = options.Bpm > 0 ? null : Aligner.Follow(kicks, found);
                if (ties != null)
                {
                    // The tempo that most of the song has. A whole number where that fits, because that is what Suno makes.
                    int longest = Enumerable.Range(0, ties.Count / 2).OrderByDescending(i => ties[2 * i + 1].Key - ties[2 * i].Key).First() * 2;
                    double beats = ties[longest + 1].Value - ties[longest].Value, exact = beats * 60 / (ties[longest + 1].Key - ties[longest].Key), whole = Math.Round(exact);
                    found = Math.Abs(beats * 60 / whole - beats * 60 / exact) < 0.03 ? whole : Math.Round(exact, 2);
                    first = ties[0].Key;
                    double steady = 60 / found;
                    if (ties.All(t => Math.Abs(t.Key - first - t.Value * steady) < 0.03)) ties = null;
                }
                if (found > 0)
                {
                    bpm = found;
                    if (ties != null)
                    {
                        // Count back from the first kick to the first beat in the song.
                        double early = (ties[1].Key - ties[0].Key) / (ties[1].Value - ties[0].Value), back = Math.Floor((first + early * 0.12) / early);
                        double start = first - back * early;
                        ties = ties.Select(t => new KeyValuePair<double, double>(t.Key - start, t.Value + back)).ToList();
                        if (back > 0) ties[0] = new KeyValuePair<double, double>(0, 0); else ties[0] = new KeyValuePair<double, double>(0, ties[0].Value);
                        first = start;
                    }
                    double one = 60 / bpm, begins = first - Math.Floor((first + one * 0.12) / one) * one; // the first beat from where the MIDI starts
                    if (ties != null) begins = first;
                    else if (Math.Abs(begins) < one * 0.12) begins = 0;
                    else if (hits.Min() < begins - one * 0.12) begins -= one;
                    var clock = ties ?? Grid(null, bpm, 4, true);
                    foreach (var m in midis)
                        m.Value.Stretch(b => BeatAt(clock, m.Value.SecondsAt(b) - begins));
                    offset += begins;
                    placed = true;
                    report.Add("Suno's MIDI came without a tempo, so that was found by listening.");
                    guessed = true;
                }
            }
            if (placed) { }
            else if (aligner.Stems > 0 && bpm > 0)
            {
                placed = aligner.TryGetOffset(out offset);
                if (placed) report.Add("Beat 1 is about " + offset.ToString("0.00", CultureInfo.InvariantCulture) + " seconds into Suno's audio. The audio and MIDI are lined up to match.");
                else offset = 0;
            }
            else if (stems.Count > 0)
            {
                Loaded beat = stems.FirstOrDefault(s => s.Stem.Part.StartsWith("Drums")) ?? mix ?? stems[0];
                double found;
                if (Aligner.EstimateBeat(beat.Info.Envelope, bpm, out found, out offset)) { bpm = found; placed = guessed = true; report.Add("There was no MIDI to go by, so the beat was found by listening to " + (beat == mix ? "the full song" : beat.Stem.Part) + "."); }
            }
            if (bpm <= 0) throw new InvalidDataException("Can't work out the tempo. Type the song's BPM in the box and try again.");
            if (!placed && stems.Count > 0) report.Add("Beat 1 couldn't be found for certain, so the audio starts at the very start. Check it against the click.");

            if (guessed)
            {
                var clock = ties ?? Grid(null, bpm, 4, true);
                double one = (clock[1].Key - clock[0].Key) / (clock[1].Value - clock[0].Value), from = offset;
                int late = FirstOfBar(stems, b => from + BeatAt(clock.Select(t => new KeyValuePair<double, double>(t.Value, t.Key)).ToList(), b));
                if (late > 0)
                {
                    // The song starts part of the way through a bar, so bar 1 starts before the recording does.
                    int early = 4 - late;
                    offset -= early * one;
                    if (ties != null) { ties = ties.Select(t => new KeyValuePair<double, double>(t.Key + early * one, t.Value + early)).ToList(); ties[0] = new KeyValuePair<double, double>(0, 0); }
                    foreach (var m in midis)
                        m.Value.Stretch(b => b + early);
                }
                report.Add(late < 0 ? "Bar 1 may start on another beat of the bar than it should." : "Which beat starts the bar was judged by where the parts come in and stop, so check it against the click.");
                report.Add("Beat 1 is about " + Math.Abs(offset).ToString("0.00", CultureInfo.InvariantCulture) + (offset < 0 ? " seconds before the start of" : " seconds into") + " Suno's audio" + (midis.Count > 0 ? ". The audio and MIDI are lined up to match." : "."));
            }

            // Suno's MIDI as a whole can sit slightly off the grid. Nudge notes and audio together, so both land on it.
            double nudge = placed && midis.Count > 0 ? OffGrid(midis.SelectMany(m => m.Value.Parts).SelectMany(p => p.Notes)) : 0;
            offset += nudge * 60 / Math.Max(bpm, 1);
            foreach (MidiPart p in midis.SelectMany(m => m.Value.Parts))
                p.Notes = p.Notes.Select(n => { n.Beat -= nudge; if (n.Beat < 0) { n.Length = Math.Max(0.01, n.Length + n.Beat); n.Beat = 0; } return n; }).ToList();

            int numerator = map != null ? map.Numerator : 4, denominator = map != null ? map.Denominator : 4;
            double bar = numerator * 4.0 / denominator, perSecond = bpm / 60;
            var grid = ties ?? Grid(map, bpm, bar, options.Bpm > 0);
            if (grid.Count > 2) report.Add(!live ? "The song's tempo changes on the way. The audio is left as it is, and the project's tempo follows it." : ties != null ? "The song's tempo changes on the way, so the audio is stretched slightly to stay on the grid." : "Suno's tempo wanders a little, so the audio is tied to the grid at every bar.");

            // Keep whatever plays before beat 1 by moving the whole song along by whole bars.
            var all = mix == null ? stems : stems.Concat(new[] { mix }).ToList();
            double mixLag = mix != null && stems.Count > 0 ? Aligner.Lag(Sum(stems), mix.Info.Envelope) : 0;
            bool quietStart = offset <= 0 || all.All(l => l.Info.Envelope.Take((int)((offset + 0.004) * AudioInfo.EnvRate)).All(v => v < 0.003f));
            double shift = quietStart ? 0 : Math.Ceiling(offset * perSecond / bar) * bar;
            if (shift > 0) report.Add("The song starts at bar " + (shift / bar + 1) + ", because there is sound just before beat 1.");

            // The folder's number goes in the set's name too, so that two versions can be told apart in Live.
            string setName = export.Song + Path.GetFileName(project).Substring((export.Song + Ending(options.Target)).Length);
            var result = new Result { ProjectFolder = project, SetFile = Path.Combine(project, setName + (live ? ".als" : options.Target == Target.Logic ? ".mid" : reaper ? ".rpp" : ".dawproject")), Target = options.Target };
            Func<ISongSet> blank = () => live ? (ISongSet)new LiveSet(template, bpm, numerator, denominator) : new SongFolder(project, options.Target, bpm, numerator, denominator);
            var set = blank();
            Func<double, double> secondsAt = beat =>
            {
                int i = 1;
                while (i < grid.Count - 1 && grid[i].Value < beat) i++;
                var p = grid[i - 1]; var q = grid[i];
                return offset + p.Key + (beat - p.Value) * (q.Key - p.Key) / (q.Value - p.Value);
            };
            Func<double, double> beatOf = seconds =>
            {
                return BeatAt(grid, seconds - offset);
            };
            var sounds = new List<string>();
            var asMidi = new List<string>();
            var swaps = new List<string>();
            var missing = new List<string>();
            var byEar = new List<string>();
            var notesHeard = new List<Note>();
            var asAudio = new List<string>();
            Func<Loaded, KeyValuePair<Stem, MidiFile>?> midiFor = l => midis.Where(m => m.Key.Part.Equals(l.Stem.Part, StringComparison.OrdinalIgnoreCase)).Select(m => (KeyValuePair<Stem, MidiFile>?)m).FirstOrDefault();
            string original = live ? "the Suno original set" : "Suno's own files";
            // Every part but the voices becomes MIDI. One lone file without MIDI is a whole song, which there is nothing to split by.
            bool rebuild = set.HasRacks && stems.Any(l => !IsVocal(l.Stem.Part)) && (stems.Count > 1 || placed && stems.Any(l => midiFor(l) != null));

            if (!rebuild && stems.Any(l => !IsVocal(l.Stem.Part)))
                report.Add("Everything stays WAV, because " + (!set.HasRacks ? "this copy of Live doesn't have the drum, keys and bass racks that play the song's sounds."
                    : midis.Count == 0 ? "there is only one recording and no MIDI. Get the song's stems from Suno to have its parts as MIDI."
                    : "the MIDI doesn't fit the recording."));

            if (rebuild)
            {
                var parts = stems.Where(l => !IsVocal(l.Stem.Part)).ToList();
                var heard = new bool[parts.Count]; // the notes were found by listening
                var shown = new Loaded[parts.Count]; // the part without its faint noise, or null when there is nothing else in it
                var made = new Rebuilt[parts.Count];
                try
                {
                    Parallel.For(0, parts.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, i =>
                    {
                        string part = parts[i].Stem.Part, clean = SunoExport.Clean(part);
                        say("Rebuilding " + part + " from its own sounds...");
                        string folder = Path.Combine(samples, clean + " cuts");
                        Func<string, List<Note>, bool, bool> cut = (file, notes, kit) =>
                        {
                            made[i] = notes.Count == 0 ? null : Cutter.Rebuild(file, notes, secondsAt, kit, !kit && !part.StartsWith("Bass") && !IsDrums(part), folder, "Samples/Imported/" + clean + " cuts");
                            if (made[i] != null && made[i].Clean) return true;
                            made[i] = null;
                            if (Directory.Exists(folder)) Directory.Delete(folder, true);
                            return false;
                        };
                        shown[i] = parts[i];
                        if (placed && midiFor(parts[i]) != null && cut(parts[i].File, NotesOf(part, midiFor(parts[i]).Value.Value), IsDrums(part))) return;
                        List<double[]> loud = !options.KeepSpares && placed && stems.Count > 1 ? StandsOut(parts[i], stems, offset, bar / perSecond) : null;
                        shown[i] = loud == null ? parts[i] : loud.Count == 0 ? null : OnlyLoud(parts[i], loud);
                        if (shown[i] == null) return;
                        // No MIDI, or MIDI that doesn't fit: find the notes in the sound itself.
                        bool drums = part.StartsWith("Drums");
                        heard[i] = cut(shown[i].File, Cutter.NotesIn(shown[i].File, beatOf, drums, !IsDrums(part) && !Regex.IsMatch(part, @"^(FX|Effects|Other)\b", RegexOptions.IgnoreCase)), drums);
                    });
                }
                catch (AggregateException e) { throw e.InnerException; }

                List<Dictionary<int, DrumHit>> packs = null;
                if (options.Sounds != null)
                {
                    say("Trying your own drums in the song...");
                    int kit = parts.FindIndex(l => IsDrums(l.Stem.Part));
                    packs = kit >= 0 && made[kit] != null && Directory.Exists(options.Sounds) ? Packs.DrumKits(options.Sounds, made[kit].Typical.ToDictionary(t => t.Key, t => t.Value.File), new Beat(parts[kit].File, made[kit].Notes.Where(n => made[kit].Typical.ContainsKey(n.Key) && !made[kit].Keys.Contains(n.Key)).ToList(), secondsAt)) : new List<Dictionary<int, DrumHit>>();
                    report.Add(packs.Count > 0 ? "Drum kits made from your sounds folder: " + Math.Min(packs.Count, Packs.KitCount - 2) + (live ? ". They come after the song's own drums on the knob, most alike first." : reaper ? ". They come after the song's own drums in the Sound list, most alike first." : ". Each has its own file in the Instruments folder.") : kit >= 0 && made[kit] == null ? "No drum kits were made from your sounds folder, because the drums stay WAV." : "Your sounds folder has no single drum hits in it that this app could recognise.");
                }

                set.Finish(Headroom);
                foreach (Loaded l in stems)
                {
                    int i = parts.IndexOf(l);
                    Rebuilt r = i < 0 ? null : made[i];
                    string part = l.Stem.Part;
                    if (r == null)
                    {
                        Loaded kept = i < 0 ? l : shown[i];
                        if (kept == null)
                        {
                            became(part, Kind.LeftOut, "only faint noise under the song");
                            report.Add("Left out " + part + ": it is only faint noise under the rest of the song. It is still in " + original + ".");
                            continue;
                        }
                        AddAudio(set, kept, part, false, offset, shift, quietStart, grid, Headroom);
                        became(part, Kind.Audio, kept != l ? "only where it can be heard" : IsVocal(part) ? "Suno's own recording" : "stays WAV, no notes fitted it");
                        asAudio.Add(part + (kept != l ? " (only where it can be heard. The rest was faint noise, and is still in " + original + ")" : IsVocal(part) ? "" : " (stays WAV: " + (midiFor(l) != null ? "Suno's MIDI doesn't fit it, and finding the notes by listening didn't work either" : "Suno gave no MIDI for it, and finding the notes by listening didn't work") + ")"));
                        continue;
                    }
                    bool drumKit = IsDrums(part) && (!heard[i] || part.StartsWith("Drums"));
                    Sound sound = IsDrums(part) && !drumKit ? new Sound { Label = "percussion" } : Sound.For(part, "");
                    if (drumKit)
                    {
                        var song = OnPads(r.Zones, r.Keys);
                        sound.Kits = new List<Dictionary<int, List<Zone>>>();
                        if (packs != null && packs.Count > 0)
                        {
                            OneBackbeat(packs, r, song);
                            // One or two crashes in a whole song stand out as a strange sound when they come from another record.
                            var rare = r.Notes.Where(n => !song.ContainsKey(n.Key)).GroupBy(n => n.Key).Where(g => g.Count() < Regular).Select(g => g.Key).ToList();
                            r.Notes.RemoveAll(n => rare.Contains(n.Key));
                            foreach (int pad in rare) r.Typical.Remove(pad);
                            if (rare.Count > 0) report.Add("Left out of the kits, because the song plays them only once or twice: " + string.Join(", ", rare.OrderBy(k => k).Select(k => Cutter.DrumName(k).ToLowerInvariant())) + ". The song's own drums still have them.");
                            Tighten(r.Notes, n => !song.ContainsKey(n.Key), bpm);
                            if (!options.UnevenDrums) EvenOut(r.Notes, n => !song.ContainsKey(n.Key), bar);
                        }
                        var own = packs == null ? new List<Dictionary<int, List<Zone>>>() : packs.Take(Packs.KitCount - 1).Select(k => Copied(k, r.Typical, samples)).ToList();
                        foreach (var kit in own) Balance(kit, r.Notes.Where(n => r.Typical.ContainsKey(n.Key) && !song.ContainsKey(n.Key)).ToList(), l.File, secondsAt);
                        // Suno's drum stem has hiss and bits of the other instruments in it, and so do cuts of it. So the user's own
                        // clean hits go first, as long as they have every drum that the song plays.
                        if (own.Count > 0 && r.Typical.Keys.All(own[0].ContainsKey))
                        {
                            sound.Kits.Add(own[0].Where(p => !song.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value));
                            own.RemoveAt(0);
                            report.Add((live ? "The drums start on a clean kit from your own sounds: " : "There is a clean drum kit from your own sounds: ") + string.Join(", ", r.Typical.Keys.OrderBy(k => k).Select(k => Cutter.DrumName(k).ToLowerInvariant() + " " + sound.Kits[0][k][0].Name)) + (live ? ". One step on is the song's own drums, just as Suno made them." : (reaper ? ". The song's own drums are the second choice in the Sound list." : ". The song's own drums are the other file for that part.")));
                            if (live && options.KeepSpares) report.Add("Suno's own drum audio is on a muted track below the drums, as a spare. Mute the Drums track before you unmute it, or both will play.");
                        }
                        foreach (var kit in sound.Kits.Concat(own)) foreach (int pad in kit.Keys.ToList()) kit[pad] = Strengths(kit[pad][0]);
                        sound.Kits.Add(song);
                        // Turned down inside the rack, so that its own meter stays out of the red as well.
                        foreach (Zone z in sound.Kits.Concat(own).SelectMany(k => k.Values).SelectMany(z => z)) z.VolumeDb -= Headroom;
                        sound.SongPads = song.Keys.ToList();
                        // The music's notes are on the other pads. The kits have nothing on the pads that hold the song's cuts.
                        sound.Kits.AddRange(own.Select(k => k.Where(p => !song.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value)).Take(Packs.KitCount - sound.Kits.Count));
                    }
                    else
                    {
                        sound.Zones = r.Zones;
                        sound.HighestKey = r.HighestKey;
                        if (options.Sounds != null && Directory.Exists(options.Sounds) && !IsDrums(part))
                        {
                            string none;
                            var likeness = new Dictionary<string, double>();
                            say("Trying your sounds on " + part + "...");
                            sound.Swaps = SwapsFor(part, heard[i] ? shown[i].File : l.File, r, options.Sounds, samples, secondsAt, likeness, out none);
                            sound.Spare = false;
                            if (none != null) missing.Add(none);
                            else swaps.Add("  " + part + ": " + string.Join(", ", sound.Swaps.Select(z => z[0].Name + " (" + likeness[z[0].File].ToString("0.00", CultureInfo.InvariantCulture) + ")")));
                        }
                    }
                    double end = r.Notes.Max(n => n.Beat + n.Length), sooner = heard[i] ? shift : 0;
                    if (!heard[i]) end = Math.Max(midiFor(l).Value.Value.Beats, end);
                    else notesHeard.AddRange(IsDrums(part) ? new Note[0] : r.Notes.Where(n => n.Key <= r.HighestKey && n.Velocity > 0));
                    // Notes found by listening can come before beat 1, so their clip starts at the very start.
                    if (sooner > 0) r.Notes = r.Notes.Select(n => { n.Beat += sooner; return n; }).ToList();
                    set.AddMidi(part, Color(part), sound, false, MidiFile.Tidy(r.Notes), shift - sooner, end + sooner, r.Volume * Math.Pow(10, drumKit ? 0 : -Headroom / 20), r.Early);
                    if (live && drumKit && options.KeepSpares) AddAudio(set, l, "Suno's own " + part.ToLowerInvariant() + " (spare, muted)", true, offset, shift, quietStart, grid, Headroom);
                    asMidi.Add(part);
                    if (heard[i]) byEar.Add(part);
                    if (heard[i] && shown[i] != l) File.Delete(shown[i].File); // now that the swaps are made: its cuts have all of it
                    became(part, Kind.Midi, heard[i] ? "notes found by listening, " + (r.Likeness >= 0.75 ? "close" : "fairly close") + " to the original" : r.Likeness >= 0.75 ? "close to the original" : r.Likeness >= 0.6 ? "fairly close to the original" : "a rough match, check it by ear");
                    sounds.Add(part + ": " + r.Zones.Count + " cuts, " + (r.Likeness >= 0.75 ? "close to the original" : r.Likeness >= 0.6 ? "fairly close to the original" : "a rough match, so check this one by ear") + " (" + r.Likeness.ToString("0.00", CultureInfo.InvariantCulture) + " out of 1)");
                }
                foreach (var m in midis.Where(m => !stems.Any(l => l.Stem.Part.Equals(m.Key.Part, StringComparison.OrdinalIgnoreCase))))
                    report.Add("Left out " + m.Key.Part + " MIDI: it has no stem to take its sound from.");

                foreach (var g in byEar.GroupBy(p => midis.Any(m => m.Key.Part.Equals(p, StringComparison.OrdinalIgnoreCase))))
                    report.Add((g.Key ? "Suno's MIDI doesn't fit " : "Suno gave no MIDI for ") + string.Join(", ", g) + ", so the app found the notes by listening. They play back the song's own sound, but the keys they are on may be wrong.");
                say(live ? "Writing the Live Sets..." : "Writing the folder...");
                if (!live)
                {
                    // Without instruments the notes are silent, so every part is there as Suno's own audio too.
                    foreach (Loaded l in stems.Where(l => !parts.Contains(l) || made[parts.IndexOf(l)] != null || shown[parts.IndexOf(l)] != null)) AddAudio(set, l, l.Stem.Part, false, offset, shift, quietStart, grid);
                    if (mix != null) AddAudio(set, mix, "Full song (muted)", true, offset + mixLag, shift, quietStart, grid);
                }
                else
                {
                    // Suno's own audio goes in a second set, so the first has no muted copies to switch on by mistake.
                    var compare = blank();
                    compare.Finish(0);
                    foreach (Loaded l in stems) AddAudio(compare, l, l.Stem.Part, false, offset, shift, quietStart, grid);
                    if (mix != null) AddAudio(compare, mix, "Full song (muted)", true, offset + mixLag, shift, quietStart, grid);
                    result.CompareFile = Path.Combine(project, setName + " - Suno original.als");
                    compare.Save(result.CompareFile);
                }
            }
            else
            {
                say(live ? "Writing the Live Set..." : "Writing the folder...");
                int silent = 0;
                Action<KeyValuePair<Stem, MidiFile>> addMidi = m =>
                {
                    bool first = true;
                    foreach (MidiPart p in m.Value.Parts.Where(p => p.Notes.Count > 0).OrderByDescending(p => p.Notes.Count))
                    {
                        string name = m.Key.Part + " MIDI" + (first ? "" : " - " + p.Instrument);
                        first = false;
                        Sound sound = Sound.For(m.Key.Part, p.Instrument);
                        double length = Math.Max(m.Value.Beats, p.Notes.Max(n => n.Beat + n.Length));
                        if (set.AddMidi(name, Color(m.Key.Part), sound, stems.Count > 0, p.Notes, shift, length)) sounds.Add(name + ": " + sound.Label);
                        else silent++;
                    }
                    asMidi.Add(m.Key.Part);
                    became(m.Key.Part, Kind.Midi, stems.Count > 0 ? live ? "muted, ready to swap in" : "notes only, to play with a sound you pick" : live ? "played by Live's sounds" : "notes only, to play with a sound you pick");
                };
                // Each stem has its MIDI right below it, so it is easy to swap one for the other.
                var left = midis.ToList();
                foreach (Loaded l in stems)
                {
                    AddAudio(set, l, l.Stem.Part, false, offset, shift, quietStart, grid);
                    asAudio.Add(l.Stem.Part);
                    became(l.Stem.Part, Kind.Audio, "Suno's own recording");
                    foreach (var m in left.Where(m => m.Key.Part.Equals(l.Stem.Part, StringComparison.OrdinalIgnoreCase)).ToList()) { addMidi(m); left.Remove(m); }
                }
                foreach (var m in left) addMidi(m);
                if (mix != null) AddAudio(set, mix, "Full song (muted)", true, offset + mixLag, shift, quietStart, grid);
                if (silent > 0) report.Add(silent + " MIDI tracks have no instrument" + (live ? ", because this copy of Live doesn't have the sound" : "") + ". Drag one onto them to hear them.");
            }
            result.Key = Musical.Key(midis.SelectMany(m => m.Value.Parts.Where(p => p.Instrument != "Drums" && !IsDrums(m.Key.Part))).SelectMany(p => p.Notes).Concat(midis.Count == 0 ? notesHeard : new List<Note>()));
            if (result.Key != null) set.SetKey(result.Key);
            result.Seconds = (mix != null ? new[] { mix } : stems.ToArray()).Select(l => l.Info.Seconds).DefaultIfEmpty(midis.Count > 0 ? midis.Max(m => m.Value.Beats) / perSecond : 0).Max();
            if (stems.Count > 0 && placed)
            {
                Func<double, double> beatAt = seconds => { double b = 0; while (secondsAt(b + bar) <= seconds) b += bar; return b + (seconds - secondsAt(b)) / (secondsAt(b + bar) - secondsAt(b)) * bar; };
                foreach (var mark in Sections(stems, secondsAt, bar)) set.AddMarker(mark.Value, mark.Key + shift);
                if (options.FadeOut && (live || reaper))
                {
                    // Up to the last bar that is anywhere near full level. A last note that rings on is too soft to hear a fade in.
                    float[] whole = Sum(stems);
                    Func<int, double> level = n => whole.Skip((int)(secondsAt(n * bar) * AudioInfo.EnvRate)).Take((int)(bar / perSecond * AudioInfo.EnvRate)).Sum(v => (double)v * v);
                    var levels = Enumerable.Range(0, Math.Max(1, (int)(beatAt(whole.Length / (double)AudioInfo.EnvRate) / bar) + 1)).Select(level).ToList();
                    double end = (levels.FindLastIndex(v => v >= levels.Max() / 16) + 1) * bar + shift, from = Math.Max(0, end - FadeBars * bar);
                    set.FadeOut(from, end, bar);
                    report.Add("The song fades out from bar " + (int)(from / bar + 1) + " to bar " + (int)(end / bar + 1) + ", on the " + (live ? "main" : "master") + " track's volume.");
                }
            }
            else if (options.FadeOut && (live || reaper)) report.Add("No fade out was added, because the end of the song couldn't be found for certain.");
            set.Save(result.SetFile);
            result.Song = export.Song; result.Bpm = bpm; result.Parts = outcome;

            report.InsertRange(0, new[]
            {
                export.Song,
                "Tempo: " + bpm.ToString("0.##", CultureInfo.InvariantCulture) + " BPM",
                "Key: " + (result.Key ?? "not clear"),
                "Audio tracks: " + (asAudio.Count == 0 ? "none" : string.Join(", ", asAudio)),
                "MIDI tracks: " + (asMidi.Count == 0 ? "none" : string.Join(", ", asMidi)),
            });
            if (sounds.Count > 0)
            {
                report.Add(rebuild ? "The MIDI tracks play sounds cut from the song itself:" : "Sounds on the MIDI tracks:");
                report.AddRange(sounds.Select(s => "  " + s));
                report.Add(reaper && rebuild ? "Press FX on a track to pick another sound for it. Velocity picks which cut plays, from quiet to loud." : !live ? "The sounds are in the Instruments folder, and \"How to open it.txt\" says how to use them. Velocity picks which cut plays, from quiet to loud."
                    : rebuild ? "The first knob on each instrument swaps the song's own sounds for others. Velocity picks which cut plays, from quiet to loud."
                    : stems.Count > 0 ? "MIDI tracks start muted, so the song sounds like Suno's. To play one, mute the stem above it and unmute the MIDI track. The first knob on the drum, bass and keys racks changes the sound."
                    : "Turn the first knob on a drum, bass or keys rack to change its sound.");
            }
            if (swaps.Count > 0) { report.Add("From your sounds folder, " + (live ? "next on the same knob" : reaper ? "in the same Sound list" : "as more files in the Instruments folder") + ", shaped to sound more like the song. 1 would be the same as the song:"); report.AddRange(swaps); }
            if (missing.Count > 0) { report.Add("Parts that only have the song's own sound" + (live ? " on the knob:" : ":")); report.AddRange(missing); }
            if (rebuild && live) report.Add("To compare, open \"" + Path.GetFileName(result.CompareFile) + "\". It has Suno's own audio" + (mix != null ? ", with the full song on a muted track." : ".") + " Both sets have a limiter on the main track that catches the loudest peaks.");
            report.AddRange(export.Skipped.Select(s => "Not used: " + s));
            if (!live && !reaper && options.FadeOut) report.Add("The fade out is only made for Ableton and REAPER, so this song has none.");
            result.Report = string.Join(Environment.NewLine, report);
            File.WriteAllText(Path.Combine(project, "What was built.txt"), result.Report + Environment.NewLine, new UTF8Encoding(true));
            return result;
        }

        static Dictionary<int, List<Zone>> OnPads(List<Zone> zones, List<int> pads)
        {
            return zones.Select((z, n) => new { z, pad = pads[n] }).Where(x => x.z != null).GroupBy(x => x.pad).ToDictionary(g => g.Key, g => g.Select(x => x.z).ToList());
        }

        const double Faint = 16; // dB below the rest of the song, bar by bar

        /// <summary>The stretches of a stem, in seconds, with bars that can be heard over the other stems. Each has a bar around it for lead-ins and tails.</summary>
        static List<double[]> StandsOut(Loaded l, List<Loaded> stems, double offset, double bar)
        {
            Func<Loaded, double, double> level = (s, at) =>
            {
                float[] e = s.Info.Envelope;
                double sum = 0;
                for (int i = Math.Max(0, (int)(at * AudioInfo.EnvRate)); i < Math.Min(e.Length, (at + bar) * AudioInfo.EnvRate); i++) sum += e[i] * e[i];
                return sum;
            };
            double loudest = 0;
            for (double at = 0; at < l.Info.Seconds; at += bar) loudest = Math.Max(loudest, stems.Sum(s => level(s, at)));
            var found = new List<double[]>();
            for (double at = offset % bar - bar; at < l.Info.Seconds; at += bar)
            {
                double own = level(l, at), rest = stems.Where(s => s != l).Sum(s => level(s, at));
                if (own < loudest / 1600 || own < rest / Math.Pow(10, Faint / 10)) continue; // at the song's quiet ends, almost nothing is still nothing
                if (found.Count > 0 && at - bar <= found.Last()[1]) found.Last()[1] = at + 2 * bar;
                else found.Add(new[] { at - bar, at + 2 * bar });
            }
            return found;
        }

        /// <summary>A copy of a stem that is silent outside some stretches, or the stem itself when they cover most of it.</summary>
        static Loaded OnlyLoud(Loaded l, List<double[]> loud)
        {
            if (loud.Sum(s => s[1] - s[0]) > l.Info.Seconds * 0.8) return l;
            int rate = 0, channels = 1;
            var all = new List<float>();
            AudioFile.Read(l.File, (r, c) => { rate = r; channels = c; }, (s, n) => { for (int i = 0; i < n; i++) all.Add(s[i]); });
            const double Fade = 0.02;
            float[] made = all.ToArray();
            for (int i = 0; i < made.Length; i++)
            {
                double t = i / channels / (double)rate;
                made[i] *= (float)loud.Max(s => Math.Max(0, Math.Min(1, Math.Min(t - s[0], s[1] - t) / Fade)));
            }
            string file = Path.Combine(Path.GetDirectoryName(l.File), Path.GetFileNameWithoutExtension(l.File) + " (faint parts removed).wav");
            AudioFile.Write(file, made, channels, rate);
            return new Loaded { Stem = l.Stem, File = file, Info = AudioFile.MeasureWav(file) };
        }

        static bool IsVocal(string part) { return part.IndexOf("vocal", StringComparison.OrdinalIgnoreCase) >= 0; }
        static bool IsDrums(string part) { return part.StartsWith("Drums") || part.StartsWith("Percussion"); }

        /// <summary>The notes that belong to a stem. Suno mixes stray parts in, such as a guitar in with the drums.</summary>
        static List<Note> NotesOf(string part, MidiFile midi)
        {
            bool drums = IsDrums(part);
            var fitting = midi.Parts.Where(p => (p.Instrument == "Drums") == drums).ToList();
            if (fitting.Count == 0) fitting = midi.Parts;
            return MidiFile.Tidy(fitting.SelectMany(p => p.Notes).Select(n => { if (drums) n.Key = Cutter.Pad(n.Key); return n; }).ToList());
        }

        /// <summary>Copies one of the user's kits into the project, and sets each sound to how loud that drum is in the song.</summary>
        static Dictionary<int, List<Zone>> Copied(Dictionary<int, DrumHit> kit, Dictionary<int, Zone> typical, string samples)
        {
            return kit.ToDictionary(pad => pad.Key, pad =>
            {
                double peak = -12, seconds;
                Zone cut;
                if (typical.TryGetValue(pad.Key, out cut))
                    peak = cut.PeakDb + Math.Min(Packs.IsLow(pad.Key) ? 0 : -4, Cutter.Louder(Cutter.Hit(cut.File, out seconds), pad.Value.Sound, Packs.IsLow(pad.Key)));
                double end = cut != null && pad.Key <= 36 ? Packs.KickEnd(cut.File) : 0;
                Zone zone = Copied(pad.Value, peak, samples, end > 0 && (Cutter.Falls(pad.Value.File) > end + 0.03 || !Cutter.OneCleanHit(pad.Value.File, false)) ? end : 0);
                zone.Drum = true;
                return new List<Zone> { zone };
            });
        }

        /// <summary>
        /// Suno writes one backbeat now as a clap, now as a snare, and sometimes as both at once. In a kit those would be two
        /// different sounds, and the odd ones stick out. So they share a sample, and play it once where they hit together.
        /// </summary>
        static void OneBackbeat(List<Dictionary<int, DrumHit>> kits, Rebuilt r, Dictionary<int, List<Zone>> song)
        {
            Func<Note, bool> back = n => n.Key >= 38 && n.Key <= 40 && !song.ContainsKey(n.Key);
            var pads = r.Notes.Where(back).GroupBy(n => n.Key).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
            if (pads.Count < 2) return;
            foreach (var kit in kits)
                if (kit.ContainsKey(pads[0])) foreach (int pad in pads.Skip(1)) kit[pad] = kit[pads[0]];
            // One or two hits of another kind become the usual one, or the backbeat would be missing there.
            var usual = r.Notes.Where(n => n.Key == pads[0] && back(n)).Select(n => n.Velocity).OrderBy(v => v).ToList();
            foreach (int pad in pads.Skip(1).Where(p => usual.Count >= Regular && r.Notes.Count(n => n.Key == p) < Regular).ToList())
            {
                pads.Remove(pad);
                for (int i = r.Notes.Count - 1; i >= 0; i--)
                {
                    Note n = r.Notes[i];
                    if (n.Key != pad) continue;
                    if (r.Notes.Any(x => x.Key == pads[0] && Math.Abs(x.Beat - n.Beat) < 0.05)) { r.Notes.RemoveAt(i); continue; }
                    n.Key = pads[0]; n.Velocity = usual[usual.Count / 2];
                    r.Notes[i] = n;
                }
                r.Typical.Remove(pad);
            }
            // The rarer pad stays, since its loudness was read from just these hits.
            var together = new HashSet<Note>(r.Notes.Where(back).Where(n => r.Notes.Any(o => back(o) && pads.IndexOf(o.Key) > pads.IndexOf(n.Key) && Math.Abs(o.Beat - n.Beat) < 0.05)));
            r.Notes.RemoveAll(together.Contains);
        }

        /// <summary>
        /// Puts the kits' hits exactly on the grid. Suno plays in time, but its MIDI is written down by ear and wobbles by some
        /// 10 ms. The song's own cuts keep their times, since they are cut there. A song with a swing or other steps is left as it is.
        /// </summary>
        static void Tighten(List<Note> notes, Func<Note, bool> kit, double bpm)
        {
            const double Step = 0.25;
            double near = 0.025 * bpm / 60;
            Func<double, double> nearest = beat => Math.Round(beat / Step) * Step;
            var hits = notes.Where(kit).ToList();
            if (hits.Count(n => Math.Abs(n.Beat - nearest(n.Beat)) <= near) < hits.Count * 0.9) return;
            notes.RemoveAll(n => kit(n));
            foreach (var same in hits.Select(n => { if (Math.Abs(n.Beat - nearest(n.Beat)) <= near) n.Beat = nearest(n.Beat); return n; }).GroupBy(n => new { n.Key, n.Beat }))
                notes.Add(same.OrderByDescending(n => n.Velocity).First());
            notes.Sort((a, b) => a.Beat.CompareTo(b.Beat));
        }

        const int FadeBars = 8;

        /// <summary>
        /// Gives each drum of the kits the same strength through a stretch of eight bars, since the strengths Suno's MIDI and
        /// stems give wobble from hit to hit. Beats and the steps between them keep their own strength, so a groove stays, and
        /// so does a stretch that is clearly softer than the rest of the song.
        /// </summary>
        static void EvenOut(List<Note> notes, Func<Note, bool> kit, double bar)
        {
            Func<IEnumerable<int>, int> middle = v => { var s = v.OrderBy(x => x).ToList(); return s[s.Count / 2]; };
            Func<Note, int> step = n => (int)Math.Round(n.Beat % 1 * 4) % 4;
            var usual = notes.Where(kit).GroupBy(n => new { n.Key, Step = step(n) }).ToDictionary(g => g.Key, g => middle(g.Select(n => n.Velocity)));
            var here = notes.Where(kit).GroupBy(n => new { n.Key, Step = step(n), Part = (int)(n.Beat / (8 * bar)) }).ToDictionary(g => g.Key, g => g.Count() < 3 ? -1 : middle(g.Select(n => n.Velocity)));
            for (int i = 0; i < notes.Count; i++)
            {
                Note n = notes[i];
                if (!kit(n)) continue;
                int all = usual[new { n.Key, Step = step(n) }], part = here[new { n.Key, Step = step(n), Part = (int)(n.Beat / (8 * bar)) }];
                n.Velocity = part < 0 || part > all * 0.6 ? all : part;
                notes[i] = n;
            }
        }

        /// <summary>Where parts come in or stop, looked at every eight bars, as beats and names for markers.</summary>
        static List<KeyValuePair<double, string>> Sections(List<Loaded> stems, Func<double, double> secondsAt, double bar)
        {
            Func<Loaded, double, double, double> level = (s, from, to) =>
            {
                float[] e = s.Info.Envelope;
                int a = Math.Max(0, (int)(from * AudioInfo.EnvRate)), b = Math.Min(e.Length, (int)(to * AudioInfo.EnvRate));
                double sum = 0;
                for (int i = a; i < b; i++) sum += e[i] * e[i];
                return b > a ? sum / (b - a) : 0;
            };
            double block = 8 * bar, length = stems.Max(s => s.Info.Seconds);
            var blocks = new List<KeyValuePair<double, List<double>>>();
            for (double at = 0; secondsAt(at + bar) < length; at += block)
                blocks.Add(new KeyValuePair<double, List<double>>(at, stems.Select(s => level(s, secondsAt(at), secondsAt(at + block))).ToList()));
            var found = new List<KeyValuePair<double, string>>();
            if (blocks.Count == 0) return found;
            double loudest = blocks.Max(b => b.Value.Sum());
            HashSet<string> before = null;
            foreach (var b in blocks)
            {
                var now = new HashSet<string>(stems.Where((s, i) => b.Value[i] > loudest / 1000 && b.Value[i] > b.Value.Sum() / 100).Select(s => s.Stem.Part));
                Func<string, List<string>, string> say = (word, parts) => parts.Count == 0 ? "" : (parts.Count > 2 ? parts.Count + " parts" : string.Join(" and ", parts)) + " " + word;
                string name = before == null ? "Start" : now.Count == 0 ? "End" : string.Join(", ", new[] { say("in", now.Except(before).ToList()), say("out", before.Except(now).ToList()) }.Where(t => t != ""));
                if (name != "" && !(before != null && before.Count == 0 && now.Count == 0)) found.Add(new KeyValuePair<double, string>(b.Key, name));
                before = now;
            }
            return found;
        }

        /// <summary>Copies of a drum sample from soft to hard, each for its own velocities.</summary>
        static List<Zone> Strengths(Zone hit)
        {
            int rate = 0, channels = 1;
            var all = new List<float>();
            AudioFile.Read(hit.File, (r, c) => { rate = r; channels = c; }, (s, n) => { for (int i = 0; i < n; i++) all.Add(s[i]); });
            return Enumerable.Range(0, Zone.Strengths).Reverse().Select(k =>
            {
                string ending = k == Zone.Strengths - 1 ? "" : " (softer " + (Zone.Strengths - 1 - k) + ")", file = hit.File, relative = hit.Relative;
                if (ending != "")
                {
                    string name = Path.GetFileNameWithoutExtension(hit.File) + ending + ".wav";
                    file = Path.Combine(Path.GetDirectoryName(hit.File), name);
                    relative = hit.Relative.Substring(0, hit.Relative.LastIndexOf('/') + 1) + name;
                    float level = (float)Zone.LevelOf(k);
                    if (!File.Exists(file)) AudioFile.Write(file, all.Select(v => v * level).ToArray(), channels, rate);
                }
                var velocities = Enumerable.Range(1, 127).Where(v => Zone.StrengthOf(v) == k).ToList();
                return new Zone
                {
                    Name = hit.Name + ending, File = file, Relative = relative, Frames = all.Count / channels, Rate = rate,
                    VelMin = velocities.First(), VelMax = velocities.Last(), VolumeDb = hit.VolumeDb, PeakDb = hit.PeakDb, Drum = true
                };
            }).ToList();
        }

        /// <summary>Plays the whole part with a kit, and sets its level by the stem: kicks and toms by their deep end, which would cover the bass if it were louder, and the other drums by what is above that.</summary>
        static void Balance(Dictionary<int, List<Zone>> kit, List<Note> notes, string stem, Func<double, double> secondsAt)
        {
            int rate, other;
            float[] song = Cutter.Mono(stem, out rate), made = new float[song.Length];
            var hits = kit.Where(p => notes.Any(n => n.Key == p.Key)).ToDictionary(p => p.Key, p =>
            {
                float[] x = Cutter.Mono(p.Value[0].File, out other);
                float gain = (float)Math.Pow(10, p.Value[0].VolumeDb / 20);
                double step = other / (double)rate;
                return Enumerable.Range(0, (int)((x.Length - 1) / step)).Select(i => gain * x[(int)(i * step)]).ToArray();
            });
            Func<Func<int, bool>, float[]> play = wanted =>
            {
                var part = new float[song.Length];
                foreach (var pad in notes.Where(n => hits.ContainsKey(n.Key) && wanted(n.Key)).GroupBy(n => n.Key))
                {
                    var starts = pad.Select(n => (int)(secondsAt(n.Beat) * rate)).ToList();
                    var strength = pad.Select(n => (float)Zone.LevelOf(Zone.StrengthOf(n.Velocity))).ToList();
                    for (int n = 0; n < starts.Count; n++) // a pad plays one hit at a time
                        for (int i = 0, end = n + 1 < starts.Count ? starts[n + 1] : made.Length; i < hits[pad.Key].Length && starts[n] + i < Math.Min(end, made.Length); i++)
                            if (starts[n] + i >= 0) part[starts[n] + i] += strength[n] * hits[pad.Key][i];
                }
                return part;
            };
            Func<int, bool> low = Packs.IsLow;
            float[] deep = play(low), rest = play(k => !low(k)), songDeep = Cutter.Deep(song, rate);
            double lowGain = Ratio(songDeep, Cutter.Deep(deep, rate));
            lowGain = Math.Min(lowGain, 1 / Math.Max(1e-6, deep.Max(v => Math.Abs(v))));
            for (int i = 0; i < made.Length; i++) { deep[i] *= (float)lowGain; song[i] -= songDeep[i]; }
            // What the kicks don't already have above the deep end is left for the other drums.
            float[] deepOf = Cutter.Deep(deep, rate), restOf = Cutter.Deep(rest, rate);
            double had = 0, kicks = 0, others = 0;
            for (int i = 0; i < made.Length; i++)
            {
                double k = deep[i] - deepOf[i], o = rest[i] - restOf[i];
                had += song[i] * song[i]; kicks += k * k; others += o * o;
            }
            double restGain = others <= 0 ? 1 : Math.Min(3, Math.Sqrt(Math.Max(had - kicks, had / 4) / others));
            // The track itself is turned down by the headroom, so this peaks below full volume.
            // The other drums give way first, so that a loud snare doesn't take the kick down with it.
            const double Peak = 1.05;
            for (int tries = 0; ; tries++, restGain *= 0.9)
            {
                for (int i = 0; i < made.Length; i++) made[i] = deep[i] + (float)restGain * rest[i];
                if (tries == 8 || made.Max(v => Math.Abs(v)) <= Peak) break;
            }
            double safe = Math.Min(1, Peak / Math.Max(1e-6, made.Max(v => Math.Abs(v))));
            foreach (var pad in kit)
                foreach (Zone z in pad.Value) z.VolumeDb = Math.Max(-36, Math.Min(12, z.VolumeDb + 20 * Math.Log10(safe * (low(pad.Key) ? lowGain : restGain))));
        }

        static double Ratio(float[] song, float[] made)
        {
            double had = song.Sum(v => (double)v * v), has = made.Sum(v => (double)v * v);
            return had <= 0 || has <= 0 ? 1 : Math.Sqrt(had / has);
        }

        /// <summary>Single notes from the user's packs that suit a part, ready to play it.</summary>
        static List<List<Zone>> SwapsFor(string part, string stem, Rebuilt r, string sounds, string samples, Func<double, double> secondsAt, Dictionary<string, double> likeness, out string missing)
        {
            missing = null;
            var music = r.Notes.Where(n => n.Key <= r.HighestKey).ToList();
            var playing = music.Where(n => n.Velocity > 1).ToList();
            int usualKey = playing.GroupBy(n => n.Key).OrderByDescending(g => g.Count()).First().Key;
            var typical = Enumerable.Range(0, r.Zones.Count).Where(i => r.Keys[i] == usualKey).ToList(); // from soft to loud
            int most = typical[typical.Count / 2];
            double[] lengths = playing.Select(n => secondsAt(n.Beat + n.Length) - secondsAt(n.Beat)).OrderBy(l => l).ToArray();
            double nearest, usual = lengths[lengths.Length / 2];
            var played = new Fit.Part(stem, music, secondsAt);
            var matches = Packs.Notes(sounds, part, r.Zones[most].File, r.Keys[most], usual, LiveSet.MostSwaps, played, out nearest);
            if (matches.Count == 0)
            {
                string[] names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
                int middle = (int)played.Middle;
                missing = "  " + part + ": " + (nearest < 0 ? "no single notes of this kind" : "nothing close enough (the best was " + nearest.ToString("0.00", CultureInfo.InvariantCulture) + " out of 1)")
                    + ". A single long " + part.ToLowerInvariant() + " note around " + names[middle % 12] + (middle / 12 - 2) + " would suit it best.";
            }
            return matches.Select(m =>
            {
                string folder = Path.Combine(samples, "My sounds"), name = Path.GetFileNameWithoutExtension(m.Hit.File) + " (shaped for " + SunoExport.Clean(part) + ")";
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, name + ".wav");
                for (int n = 2; File.Exists(target); n++) target = Path.Combine(folder, name + " " + n + ".wav");
                m.WriteShaped(target);
                double level = m.SafeGain(target, played);
                AudioInfo info = AudioFile.MeasureWav(target);
                likeness[target] = m.Likeness;
                return m.KeyZones().Select(z => new Zone
                {
                    Name = Path.GetFileNameWithoutExtension(m.Hit.File), File = target, Relative = "Samples/Imported/My sounds/" + Path.GetFileName(target),
                    Frames = info.Frames, Rate = info.SampleRate, KeyMin = z[0], KeyMax = z[1], Root = z[2], VolumeDb = Math.Max(-36, Math.Min(12, level))
                }).ToList();
            }).ToList();
        }

        static Zone Copied(DrumHit hit, double peakDb, string samples, double end)
        {
            string folder = Path.Combine(samples, "My sounds"), name = Path.GetFileName(hit.File), target = Path.Combine(folder, name);
            Directory.CreateDirectory(folder);
            if (end > 0)
            {
                name = Path.GetFileNameWithoutExtension(name) + " (shortened).wav";
                target = Path.Combine(folder, name);
                for (int n = 2; File.Exists(target); n++) target = Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + " " + n + ".wav");
                Cutter.Shorten(hit.File, target, end);
                hit.Info = AudioFile.MeasureWav(target);
            }
            else for (int n = 2; File.Exists(target) && new FileInfo(target).Length != new FileInfo(hit.File).Length; n++)
                target = Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + " " + n + ".wav");
            if (!File.Exists(target)) { File.Copy(hit.File, target); File.SetAttributes(target, FileAttributes.Normal); }
            return new Zone
            {
                Name = Path.GetFileNameWithoutExtension(target), File = target, Relative = "Samples/Imported/My sounds/" + Path.GetFileName(target),
                Frames = hit.Info.Frames, Rate = hit.Info.SampleRate, VolumeDb = Math.Max(-24, Math.Min(6, peakDb - hit.Info.PeakDb))
            };
        }

        static void AddAudio(ISongSet set, Loaded l, string name, bool muted, double offset, double shift, bool quietStart, List<KeyValuePair<double, double>> grid, double down = 0)
        {
            var warp = grid.Select(g => new KeyValuePair<double, double>(g.Key + offset, g.Value)).ToList();
            double perSecond = (warp[1].Value - warp[0].Value) / (warp[1].Key - warp[0].Key);
            double start = quietStart ? Math.Max(0, offset) : 0;
            double at = shift + (start - offset) * perSecond;
            string part = l.Stem == null ? "" : l.Stem.Part;
            // Beats and Tones leave the sound untouched while the song stays at its own tempo. Complex does not.
            int mode = part.StartsWith("Drums") || part.StartsWith("Percussion") || part == "" ? 0 : 1;
            set.AddAudio(name, Color(part), muted, l.File, "Samples/Imported/" + Path.GetFileName(l.File), l.Info, start, at, warp, mode, Math.Pow(10, -down / 20));
        }

        /// <summary>Which beat of four the bars start on, from 0 to 3: the one where parts come in, stop or get louder. -1 when that isn't clear.</summary>
        static int FirstOfBar(List<Loaded> stems, Func<int, double> secondsAt)
        {
            const int Around = 8;
            double length = stems.Max(s => s.Info.Seconds);
            var times = new List<double>();
            for (int b = 0; secondsAt(b) < length; b++) times.Add(secondsAt(b) - 0.04); // a little early, so that a hit just before its beat still counts as on it
            if (times.Count < Around * 4) return -1;
            var changes = new double[times.Count];
            var edges = new int[4]; // parts that come in out of silence, by beat of the bar. Where they stop says less, because sounds ring on
            double loudest = stems.Max(s => s.Info.Envelope.Max());
            foreach (Loaded s in stems)
            {
                float[] e = s.Info.Envelope;
                double least = Math.Max(1e-6, e.Max()) / 100;
                double[] loud = Enumerable.Range(0, times.Count - 1).Select(b =>
                {
                    int from = Math.Max(0, (int)(times[b] * AudioInfo.EnvRate)), to = Math.Min(e.Length, (int)(times[b + 1] * AudioInfo.EnvRate));
                    double sum = 0;
                    for (int i = from; i < to; i++) sum += e[i] * e[i];
                    return Math.Log10(least + (to > from ? Math.Sqrt(sum / (to - from)) : 0));
                }).ToArray();
                double usual = loud.OrderBy(v => v).ElementAt(loud.Length * 9 / 10);
                Func<int, bool> plays = b => loud[b] > usual - 0.5, rests = b => loud[b] < usual - 1;
                if (e.Max() > loudest / 20)
                    for (int b = 4; b < loud.Length; b++)
                        if (plays(b) && Enumerable.Range(b - 4, 4).All(rests)) edges[b % 4]++;
                for (int b = Around; b + Around <= loud.Length; b++) changes[b] += Math.Abs(loud.Skip(b).Take(Around).Average() - loud.Skip(b - Around).Take(Around).Average());
            }
            int most = Array.IndexOf(edges, edges.Max());
            if (edges[most] >= 5 && edges.Where((n, i) => i != most).All(n => n * 2 <= edges[most])) return most;
            // When that isn't clear: music changes every 4 bars or so. All the changes laid over one another, 16 beats at a time, give one hill, and its middle is a first beat.
            double x = 0, y = 0, all = 0;
            for (int b = 0; b < changes.Length; b++) { double c = changes[b] * changes[b], turn = Math.PI * b / 8; x += c * Math.Cos(turn); y += c * Math.Sin(turn); all += c; }
            double middle = (Math.Atan2(y, x) * 8 / Math.PI + 16) % 16;
            if (all <= 0 || Math.Sqrt(x * x + y * y) < all * 0.12 || Math.Abs(middle - Math.Round(middle)) > 0.4) return -1;
            return (int)Math.Round(middle) % 4;
        }

        static double BeatAt(List<KeyValuePair<double, double>> grid, double seconds)
        {
            int i = 1;
            while (i < grid.Count - 1 && grid[i].Key < seconds) i++;
            var p = grid[i - 1]; var q = grid[i];
            return p.Value + (seconds - p.Key) * (q.Value - p.Value) / (q.Key - p.Key);
        }

        /// <summary>Pairs of (seconds after beat 1, beat). Two are enough for a steady song.</summary>
        static List<KeyValuePair<double, double>> Grid(MidiFile map, double bpm, double bar, bool fixedBpm)
        {
            var grid = new List<KeyValuePair<double, double>>();
            if (map != null && !fixedBpm)
            {
                double drift = 0;
                for (double b = 0; b <= map.Beats; b += bar)
                {
                    grid.Add(new KeyValuePair<double, double>(map.SecondsAt(b), b));
                    drift = Math.Max(drift, Math.Abs(map.SecondsAt(b) - b * 60 / bpm));
                }
                if (drift > DriftToFix && grid.Count > 2) return grid;
            }
            return new List<KeyValuePair<double, double>> { new KeyValuePair<double, double>(0, 0), new KeyValuePair<double, double>(60 / bpm, 1) };
        }

        /// <summary>How far the notes sit from the nearest 16th, in beats, when most of them agree. Otherwise 0.</summary>
        static double OffGrid(IEnumerable<Note> notes)
        {
            double[] off = notes.Select(n => n.Beat - Math.Round(n.Beat * 4) / 4).OrderBy(v => v).ToArray();
            if (off.Length < 32) return 0;
            double middle = off[off.Length / 2], spread = off[off.Length * 3 / 4] - off[off.Length / 4];
            return spread < 0.03 ? middle : 0;
        }

        static double Round(MidiFile map)
        {
            double exact = map.AverageBpm, whole = Math.Round(exact);
            bool fits = Math.Abs(map.Beats * 60 / whole - map.Beats * 60 / exact) < DriftToFix;
            return fits ? whole : Math.Round(exact, 3);
        }

        static float[] Sum(List<Loaded> stems)
        {
            var sum = new float[stems.Max(s => s.Info.Envelope.Length)];
            foreach (Loaded s in stems)
                for (int i = 0; i < s.Info.Envelope.Length; i++) sum[i] += s.Info.Envelope[i];
            return sum;
        }

        static int Color(string part)
        {
            string[] names = { "Lead", "Backing", "Vocal", "Drums", "Percussion", "Bass", "Guitar", "Key", "Piano", "Strings", "Synth", "FX", "Brass", "Woodwinds" };
            int[] colors = { 14, 28, 14, 1, 15, 9, 3, 6, 6, 11, 25, 8, 2, 5 };
            int i = Array.FindIndex(names, n => part.StartsWith(n, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? 13 : colors[i];
        }

        /// <summary>What the name of the finished folder ends with.</summary>
        static string Ending(Target target) { return target == Target.Ableton ? " Project" : target == Target.Logic ? " for Logic Pro" : target == Target.Reaper ? " for REAPER" : " for any program"; }

        static string NewFolder(string parent, string name)
        {
            string path = Path.Combine(parent, name);
            for (int n = 2; Directory.Exists(path); n++) path = Path.Combine(parent, name + " " + n);
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
