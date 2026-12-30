using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SunoToAbleton
{
    /// <summary>One drum hit or single note out of the user's own sample packs.</summary>
    class DrumHit { public string File, Kind; public AudioInfo Info; public float[] Sound; public int Root; }

    /// <summary>Makes drum kits out of a folder of sample packs, such as the Splice folder.</summary>
    static class Packs
    {
        public const int KitCount = 6; // Live's drum rack template holds six kits on one knob
        const int MostToHear = 400;    // of each kind, so that a huge sample folder stays quick
        const double Thin = 3;         // dB of deep end that a kick may lack
        const double LongestWithTempo = 0.9; // a sound with a tempo in its name that is longer than this is a loop

        // First match wins, so the narrower names come first. Longest a single hit of each kind should be, in seconds.
        static readonly KeyValuePair<string, double>[] Kinds =
        {
            Kind("open hat", 3), Kind("closed hat", 1.5), Kind("crash", 8), Kind("ride", 8), Kind("rim", 2), Kind("clap", 2.5),
            Kind("snare", 2.5), Kind("kick", 2.5), Kind("tom", 3), Kind("perc", 3)
        };
        static readonly Dictionary<string, string> Words = new Dictionary<string, string>
        {
            { "open hat", @"\bopen\b.*\b(hi ?)?hats?\b|\b(hi ?)?hats?\b.*\bopen\b|\boh\b" },
            { "closed hat", @"hi[ _-]*hats?\b|\bhats?\b|\bhh\b|\bch\b" },
            { "crash", @"crash|cymbal" }, { "ride", @"\brides?\b" }, { "rim", @"\brim(shot)?s?\b|side[ _-]*stick" }, { "clap", @"\bclaps?\b|\bsnaps?\b" },
            { "snare", @"\bsnares?\b|\bsnr\b" }, { "kick", @"\bkicks?\b|\bkik\b|bass[ _-]*drum|\bbd\b" }, { "tom", @"\btoms?\b" },
            { "perc", @"\bperc(ussion)?s?\b|shaker|tambourine|\bcong[ao]s?\b|bongo|cowbell" }
        };

        /// <summary>Which kinds of hit suit each pad. Suno often writes the backbeat as claps, so snares suit that pad too.</summary>
        static readonly Dictionary<int, string[]> Pads = new Dictionary<int, string[]>
        {
            { 36, new[] { "kick" } }, { 37, new[] { "rim" } }, { 38, new[] { "snare" } }, { 39, new[] { "snare", "clap" } }, { 40, new[] { "snare" } },
            { 42, new[] { "closed hat" } }, { 44, new[] { "closed hat" } }, { 46, new[] { "open hat" } }, { 49, new[] { "crash" } }, { 51, new[] { "ride" } },
            { 41, new[] { "tom" } }, { 43, new[] { "tom" } }, { 45, new[] { "tom" } }, { 47, new[] { "tom" } }, { 48, new[] { "perc" } }, { 50, new[] { "tom" } }
        };

        static KeyValuePair<string, double> Kind(string name, double longest) { return new KeyValuePair<string, double>(name, longest); }

        /// <summary>Up to five kits, each a set of pad number and sound. The first has the sounds most like the song's own.</summary>
        /// <param name="played">For each pad the song uses, the file of the cut it plays most.</param>
        /// <param name="beat">The song's drums, to try each sound in.</param>
        public static List<Dictionary<int, DrumHit>> DrumKits(string folder, Dictionary<int, string> played, Beat beat)
        {
            var hits = Files(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(f => { bool tempo; string kind = KindOf(folder, f, out tempo); return new { File = f, Kind = kind, Tempo = tempo }; })
                .Where(f => f.Kind != null).GroupBy(f => f.Kind)
                .ToDictionary(g => g.Key, g => Spread(g.ToList(), MostToHear).AsParallel().AsOrdered().Select(f => Hear(f.File, f.Kind, f.Tempo)).Where(h => h != null).ToList());
            var kits = new List<Dictionary<int, DrumHit>>();
            if (hits.Values.All(h => h.Count == 0)) return kits;

            var ranked = new Dictionary<int, List<DrumHit>>();
            foreach (var pad in Pads)
            {
                var fitting = pad.Value.Where(hits.ContainsKey).SelectMany(k => hits[k]).ToList();
                if (fitting.Count == 0) continue;
                string cut;
                if (played.TryGetValue(pad.Key, out cut))
                {
                    double end = pad.Key <= 36 ? KickEnd(cut) : 0;
                    Beat.Drum drum = beat.For(pad.Key, end);
                    if (drum != null)
                        fitting = fitting.AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2))).Select(h => new { Hit = h, Like = Beat.Likeness(h.File, drum) }).OrderByDescending(h => h.Like).Select(h => h.Hit).ToList();
                    else
                    {
                        double seconds;
                        float[] song = Cutter.Hit(cut, out seconds);
                        // A cut stops at the next hit, so only compare for as long as it lasts.
                        int windows = Math.Max(1, Math.Min(Cutter.Windows, (int)(seconds * 22050 / Cutter.Window)));
                        fitting = fitting.OrderBy(h => Cutter.Apart(h.Sound, song, windows, IsLow(pad.Key))).ToList();
                    }
                    var clean = fitting.Where(h => Cutter.OneCleanHit(h.File, pad.Key == 42 || pad.Key == 44, end)).Take(MostToTry).ToList();
                    if (pad.Key <= 36)
                    {
                        // The kick carries the deep end, so one that is thin next to the song's goes last. It is quiet however loud it peaks.
                        double full = Cutter.Fullness(cut, end) - 2;
                        clean = clean.OrderBy(h => Math.Max(0, full - Cutter.Fullness(h.File, end) - Thin)).ToList();
                    }
                    fitting = clean.Concat(fitting).Distinct().ToList();
                }
                ranked[pad.Key] = fitting;
            }
            int most = Math.Min(KitCount - 1, ranked.Values.Max(r => r.Count));
            for (int k = 0; k < most; k++)
                kits.Add(ranked.ToDictionary(r => r.Key, r => r.Value[(k + (played.ContainsKey(r.Key) ? 0 : r.Key)) % r.Value.Count]));
            return kits;
        }

        /// <summary>When the song's kick is over, in seconds. A kick that hums on after that makes the bass boom.</summary>
        public static double KickEnd(string cut) { return Math.Max(0.1, Math.Min(0.25, Cutter.Falls(cut) - 0.03)); }

        /// <summary>Kicks and toms. The other drums are judged by their higher bands, because the song often has a kick under them.</summary>
        public static bool IsLow(int pad) { return pad <= 36 || pad == 41 || pad == 43 || pad == 45 || pad == 47 || pad == 50; }

        static readonly string[] Pitches = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        static readonly Dictionary<string, string> NoteWords = new Dictionary<string, string>
        {
            { "bass", @"\bbass\b|\b808s?\b|\bsub\b|\breese\b" }, { "keys", @"\bpianos?\b|\bkeys\b|\brhodes\b|\borgans?\b" }, { "strings", @"\bstrings?\b|\bviolins?\b|\bcellos?\b" },
            { "guitar", @"\bguitars?\b" }, { "brass", @"\bbrass\b|\btrumpets?\b|\bsax\b|\bhorns?\b" }, { "pad", @"\bpads?\b" }, { "synth", @"\bsynths?\b|\bleads?\b|\bplucks?\b|\bstabs?\b" }
        };

        /// <summary>Which kinds of single note can stand in for a part, best kind first.</summary>
        static string[] NotesFor(string part)
        {
            return part.StartsWith("Bass") ? new[] { "bass" } : part.StartsWith("Synth") ? new[] { "synth", "pad" } : part.StartsWith("Key") || part.StartsWith("Piano") ? new[] { "keys", "synth" }
                : part.StartsWith("Strings") ? new[] { "strings", "pad" } : part.StartsWith("Guitar") ? new[] { "guitar" } : part.StartsWith("Brass") ? new[] { "brass" } : new string[0];
        }

        const int MostToTry = 40;        // of the sounds most like the song's, how many to play the part with
        const double CloseEnough = 0.65;  // likeness

        /// <summary>
        /// Single notes from the user's packs that play a part and come out close to the song, closest first.
        /// </summary>
        /// <param name="cut">The file of the cut the part plays most, and <paramref name="key"/> its note.</param>
        /// <param name="length">How long the part's notes usually are, in seconds.</param>
        /// <param name="nearest">How close the best one came, or -1 when there was none to try.</param>
        public static List<Fit> Notes(string folder, string part, string cut, int key, double length, int most, Fit.Part played, out double nearest)
        {
            string[] kinds = NotesFor(part);
            nearest = -1;
            var files = Files(folder).Select(f => { int pitch; string kind = NoteKindOf(folder, f, out pitch); return new { File = f, Kind = kind, Pitch = pitch }; })
                .Where(f => kinds.Contains(f.Kind)).OrderBy(f => f.File, StringComparer.OrdinalIgnoreCase).ToList();
            double seconds;
            if (files.Count == 0) return new List<Fit>();
            float[] song = Cutter.Hit(cut, out seconds);
            var likely = kinds.SelectMany(kind => Spread(files.Where(f => f.Kind == kind).ToList(), MostToHear).AsParallel().AsOrdered().Select(f => HearNote(f.File, f.Kind, f.Pitch, length)).Where(h => h != null)
                .OrderBy(h => Cutter.Apart(h.Sound, song, (key - h.Root) / 12.0)).Take(MostToTry)).ToList();
            var tried = likely.AsParallel().AsOrdered().Select(h => Fit.Try(h, played)).Where(m => m != null).OrderByDescending(m => m.Likeness).ToList();
            if (tried.Count > 0) nearest = tried[0].Likeness;
            var best = new List<Fit>();
            foreach (Fit m in tried.Where(m => m.Likeness >= CloseEnough)) // packs often hold two versions of one sound
                if (best.Count < most && !best.Any(b => Same(b, m)) && Cutter.Steady(m.Hit.File, m.Hit.Root) && !Cutter.Overdriven(m.Hit.File)) best.Add(m);
            return best;
        }

        static bool Same(Fit a, Fit b)
        {
            string x = Path.GetFileNameWithoutExtension(a.Hit.File), y = Path.GetFileNameWithoutExtension(b.Hit.File);
            return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase)
                || a.Root == b.Root && Cutter.Apart(a.Hit.Sound, b.Hit.Sound, a.Hit.Sound.Length) < 0.05 * a.Hit.Sound.Length;
        }

        static DrumHit HearNote(string file, string kind, int pitch, double length)
        {
            double seconds;
            try
            {
                var hit = new DrumHit { File = file, Kind = kind, Info = AudioFile.MeasureWav(file) };
                if (hit.Info.Seconds < Math.Max(0.3, Math.Min(1, length)) || hit.Info.Seconds > 12 || hit.Info.PeakDb < -40) return null;
                hit.Sound = Cutter.Hit(file, out seconds);
                hit.Root = Cutter.PitchOf(file, pitch, kind == "bass");
                return hit.Root < 0 ? null : hit;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException) { return null; }
        }

        /// <summary>What kind of single note a file is, going by its name. Null for chords, loops, effects and drums.</summary>
        /// <param name="pitch">0 for C to 11 for B, or -1 when the name doesn't say.</param>
        static string NoteKindOf(string root, string file, out int pitch)
        {
            pitch = -1;
            string name = Spaced(Path.GetFileNameWithoutExtension(file)), folder = Spaced(Path.GetFileName(Path.GetDirectoryName(file)));
            string folders = Spaced((Path.GetDirectoryName(file) ?? "").Substring(root.TrimEnd('\\', '/').Length));
            const RegexOptions Any = RegexOptions.IgnoreCase;
            if (Regex.IsMatch(name + " " + folders, @"\b(loops?|vocals?|vox|acapp?ellas?|stems?|foley|fx|sfx|songstarters?)\b", Any)) return null;
            if (Regex.IsMatch(name, @"\b(chords?|drones?|textures?|drops?|impacts?|risers?|sweeps?|swells?|reversed?|fills?|toploops?|phrase|riff|melody|bass ?drum|kicks?)\b|\d\s*bpm", Any)) return null;
            if (Regex.IsMatch(name, @"(?<!\S)[A-G][#b]?(m|mi|min|maj|m7|maj7|min7)(?!\S)")) return null; // a chord, by its name
            Match tempo = Regex.Match(name, @"(?<!\S)(\d{2,3})(?!\S)");
            int bpm;
            if (tempo.Success && int.TryParse(tempo.Value, out bpm) && bpm >= 60 && bpm <= 200) return null;
            Match note = Regex.Match(name, @"(?<!\S)([A-G])([#b]?)-?\d?(?!\S)", RegexOptions.RightToLeft);
            if (note.Success) pitch = (Array.IndexOf(Pitches, note.Groups[1].Value) + (note.Groups[2].Value == "#" ? 1 : note.Groups[2].Value == "b" ? 11 : 0)) % 12;
            foreach (string text in new[] { name, folder })
                foreach (var kind in NoteWords)
                    if (Regex.IsMatch(text, kind.Value, Any)) return kind.Key;
            return null;
        }

        static List<T> Spread<T>(List<T> all, int most) { return all.Count <= most ? all : Enumerable.Range(0, most).Select(i => all[(int)((long)i * all.Count / most)]).ToList(); }

        /// <summary>Reads one sound. Null when it can't be read, or isn't a single hit.</summary>
        static DrumHit Hear(string file, string kind, bool tempo)
        {
            double longest = tempo ? LongestWithTempo : Kinds.First(k => k.Key == kind).Value, seconds;
            try
            {
                var hit = new DrumHit { File = file, Kind = kind, Info = AudioFile.MeasureWav(file) };
                if (hit.Info.Seconds > longest || hit.Info.Frames < 64 || hit.Info.PeakDb < -40) return null;
                hit.Sound = Cutter.Hit(file, out seconds);
                return hit;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException) { return null; }
        }

        /// <summary>What a file is, from its name or else its folder. Null for loops, effects and anything that isn't a drum.</summary>
        /// <param name="tempo">Whether a tempo in the name says it may be a loop.</param>
        static string KindOf(string root, string file, out bool tempo)
        {
            tempo = false;
            string name = Spaced(Path.GetFileNameWithoutExtension(file));
            string folders = Spaced((Path.GetDirectoryName(file) ?? "").Substring(root.TrimEnd('\\', '/').Length));
            if (Regex.IsMatch(name + " " + folders, @"\b(loops?|toploops?|fills?|tops?|stems?|songstarters?)\b", RegexOptions.IgnoreCase)) return null;
            if (Regex.IsMatch(name + " " + folders, @"\b(vocals?|vox|acapp?ellas?)\b", RegexOptions.IgnoreCase)) return null;
            if (Regex.IsMatch(name, @"\b(bass(?! ?drum)|synths?|leads?|pianos?|pads?)\b", RegexOptions.IgnoreCase)) return null; // a note, whatever else its name says
            if (Regex.IsMatch(name, @"\b(reversed?|risers?|sweeps?|swells?|downlifters?|uplifters?|ghosts?)\b", RegexOptions.IgnoreCase)) return null;
            // "SM_90_kick_rocker" is at 90 BPM. A number after the word, as in "kick 90", is not a tempo.
            Match number = Regex.Match(name, @"(?<!\S)(\d{2,3})(?=\s+\D)|\b\d{2,3}\s*bpm\b", RegexOptions.IgnoreCase);
            foreach (string text in new[] { name, folders })
                // The word that comes first says what it is. Percussion is only a last resort.
                foreach (var kind in Kinds.OrderBy(k => { Match m = Regex.Match(text, Words[k.Key], RegexOptions.IgnoreCase); return k.Key == "perc" ? 9999 : m.Success ? m.Index : 9998; }))
                {
                    Match m = Regex.Match(text, Words[kind.Key], RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    int bpm;
                    bool beforeWord = number.Success && (text != name || number.Index < m.Index);
                    bool machine = Regex.IsMatch(number.Value, "^(606|707|808|909|505)$");
                    tempo = number.Value.ToLowerInvariant().Contains("bpm")
                        || (beforeWord && !machine && int.TryParse(number.Groups[1].Value, out bpm) && bpm >= 60 && bpm <= 200);
                    return kind.Key;
                }
            return null;
        }

        static string Spaced(string s) { return Regex.Replace(Regex.Replace(s, @"[_\-.\\/()\[\]]+", " "), "(?<=[a-z])(?=[A-Z])", " ").Trim(); }

        static IEnumerable<string> Files(string folder)
        {
            var waiting = new Stack<string>(new[] { Path.GetFullPath(folder) });
            while (waiting.Count > 0)
            {
                string dir = waiting.Pop();
                string[] files, dirs;
                try { files = Directory.GetFiles(dir, "*.wav"); dirs = Directory.GetDirectories(dir); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { continue; }
                foreach (string f in files) if (!Path.GetFileName(f).StartsWith("._")) yield return f;
                foreach (string d in dirs) if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) waiting.Push(d);
            }
        }
    }
}
