using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace SunoToAbleton
{
    class Stem { public string Part, Path; }

    /// <summary>Sorts whatever came out of Suno (folders, zips, loose files) into stems, MIDI and the full mix.</summary>
    class SunoExport
    {
        public string Song, FullMix;
        public double NamedBpm;
        public List<Stem> Stems = new List<Stem>(), Midi = new List<Stem>();
        public List<string> Skipped = new List<string>();

        static readonly string[] Parts =
        {
            "Lead Vocals", "Lead Vocal", "Backing Vocals", "Backing Vocal", "Vocals", "Vocal", "Drums", "Bass", "Guitar", "Keyboard", "Keys", "Piano",
            "Percussion", "Strings", "Synth", "FX", "Brass", "Woodwinds", "Other", "Instrumental"
        };
        static readonly string PartWords = "(" + string.Join("|", Parts.Select(Regex.Escape)) + ")";
        static readonly Regex Numbered = new Regex(@"^\s*\d+[\s_.-]+" + PartWords + @"(\s*\(?\d+\)?)?$", RegexOptions.IgnoreCase);
        static readonly Regex Bracketed = new Regex(@"^(?<song>.*?)[\s_-]*[(\[]" + PartWords + @"[)\]](\s*\(?\d+\)?)?$", RegexOptions.IgnoreCase);
        static readonly Regex Bare = new Regex("^" + PartWords + @"(\s*\(?\d+\)?)?$", RegexOptions.IgnoreCase);
        static readonly Regex Trailing = new Regex(@"^(?<song>.+?)[\s_]*[-_][\s_]*" + PartWords + @"(\s*\(?\d+\)?)?$", RegexOptions.IgnoreCase);
        static readonly Regex BpmTag = new Regex(@"(\d{2,3}(?:\.\d+)?)\s*BPM", RegexOptions.IgnoreCase);

        public static SunoExport Find(IEnumerable<string> inputs, string scratch)
        {
            var files = new List<string>();
            var names = new List<string>(); // folder and zip names, which can hold the song name and BPM
            foreach (string raw in inputs)
            {
                string input = System.IO.Path.GetFullPath(raw);
                if (Directory.Exists(input)) { names.Add(System.IO.Path.GetFileName(input.TrimEnd('\\', '/'))); Walk(input, files); }
                else if (File.Exists(input)) files.Add(input);
                else throw new FileNotFoundException("Can't find " + input);
            }
            int count = 0;
            foreach (string zip in files.Where(IsZip).ToList())
            {
                names.Add(System.IO.Path.GetFileNameWithoutExtension(zip));
                string dir = System.IO.Path.Combine(scratch, (++count).ToString(), Clean(System.IO.Path.GetFileNameWithoutExtension(zip)));
                Unzip(zip, dir);
                Walk(dir, files);
            }
            files = files.Where(f => !IsZip(f)).ToList();
            names.AddRange(files.Select(f => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f))));
            names.AddRange(files.Select(System.IO.Path.GetFileNameWithoutExtension));

            var export = new SunoExport();
            foreach (string n in names)
            {
                Match m = BpmTag.Match(n);
                if (m.Success) { export.NamedBpm = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); break; }
            }
            export.Sort(files, names);
            return export;
        }

        void Sort(List<string> files, List<string> names)
        {
            var songs = new List<string>();
            var loose = new List<string>();
            var stems = new List<Stem>();
            foreach (string f in files)
            {
                string song, part = PartOf(System.IO.Path.GetFileNameWithoutExtension(f), out song);
                if (!string.IsNullOrEmpty(song)) songs.Add(song);
                bool midi = Regex.IsMatch(f, @"\.midi?$", RegexOptions.IgnoreCase);
                if (midi) Midi.Add(new Stem { Part = part ?? System.IO.Path.GetFileNameWithoutExtension(f), Path = f });
                else if (!AudioFile.IsAudio(f)) continue;
                else if (part != null) stems.Add(new Stem { Part = part, Path = f });
                else loose.Add(f);
            }

            Song = songs.GroupBy(s => s, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
                ?? names.Select(SongFromFolder).FirstOrDefault(s => s != "") ?? "Suno song";
            Song = Clean(Song);

            // The full song usually sits next to the stems under the song's own name.
            FullMix = loose.Where(f => Clean(SongFromFolder(System.IO.Path.GetFileNameWithoutExtension(f))).Equals(Song, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => IsWav(f) ? 0 : 1).FirstOrDefault();
            if (stems.Count == 0) // nothing is named like a stem, so treat every file as one
            {
                stems = loose.Where(f => f != FullMix || loose.Count == 1).Select(f => new Stem { Part = System.IO.Path.GetFileNameWithoutExtension(f), Path = f }).ToList();
                if (loose.Count == 1) FullMix = null;
            }
            else Skipped.AddRange(loose.Where(f => f != FullMix && !SameName(f, FullMix)).Select(f => System.IO.Path.GetFileName(f) + " (not named like a stem)"));

            // The same stem as both WAV and MP3: the WAV is better.
            foreach (var same in stems.GroupBy(s => s.Part, StringComparer.OrdinalIgnoreCase))
            {
                var best = same.Any(s => IsWav(s.Path)) ? same.Where(s => IsWav(s.Path)) : same;
                Stems.AddRange(best);
            }
            Number(Stems); Number(Midi);
            Stems = Stems.OrderBy(s => Order(s.Part)).ToList();
            Midi = Midi.OrderBy(s => Order(s.Part)).ToList();
        }

        /// <summary>Two takes of one part stay apart as "Vocals" and "Vocals 2".</summary>
        static void Number(List<Stem> list)
        {
            foreach (var g in list.GroupBy(s => s.Part, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
            {
                int n = 0;
                foreach (Stem s in g.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList()) if (++n > 1) s.Part += " " + n;
            }
        }

        static int Order(string part)
        {
            int i = Array.FindIndex(Parts, p => part.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? Parts.Length : i;
        }

        static string PartOf(string name, out string song)
        {
            song = null;
            foreach (Regex r in new[] { Bare, Numbered, Bracketed, Trailing })
            {
                Match m = r.Match(name);
                if (!m.Success) continue;
                song = m.Groups["song"].Value.Trim();
                string word = m.Groups[1].Value;
                return Parts.First(p => p.Equals(word, StringComparison.OrdinalIgnoreCase));
            }
            return null;
        }

        static string SongFromFolder(string name)
        {
            name = BpmTag.Replace(name, "");
            name = Regex.Replace(name, @"\(\s*\)|\[\s*\]", "");
            return Regex.Replace(name, @"[\s_-]+(stems?|midi|wav|mp3)(?=[\s_-]*$)", "", RegexOptions.IgnoreCase).Trim(' ', '_', '-');
        }

        static void Walk(string dir, List<string> files)
        {
            if (Directory.Exists(System.IO.Path.Combine(dir, "Ableton Project Info"))) return; // a Live project, not a Suno export
            foreach (string f in Directory.GetFiles(dir))
                if (AudioFile.IsAudio(f) || IsZip(f) || Regex.IsMatch(f, @"\.midi?$", RegexOptions.IgnoreCase)) files.Add(f);
            foreach (string d in Directory.GetDirectories(dir)) Walk(d, files);
        }

        static void Unzip(string zip, string dir)
        {
            string root = System.IO.Path.GetFullPath(dir) + System.IO.Path.DirectorySeparatorChar;
            using (ZipArchive z = ZipFile.OpenRead(zip))
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    if (e.Name == "" || !(AudioFile.IsAudio(e.Name) || Regex.IsMatch(e.Name, @"\.midi?$", RegexOptions.IgnoreCase))) continue;
                    string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, e.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the scratch folder
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
        }

        static bool SameName(string a, string b)
        {
            return b != null && System.IO.Path.GetFileNameWithoutExtension(a).Equals(System.IO.Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);
        }
        static bool IsZip(string f) { return f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase); }
        static bool IsWav(string f) { return f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase); }

        public static string Clean(string name)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*")) name = name.Replace(c, '_');
            name = name.Trim(' ', '.');
            return name == "" ? "Suno song" : name.Length > 80 ? name.Substring(0, 80).Trim() : name;
        }
    }
}
