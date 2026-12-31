using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SunoToAbleton
{
    /// <summary>What was picked on the prompt screen. An empty tempo, key or slider (in %) takes the genre's own. Cover is Suno's name for the song to make a cover of.</summary>
    class PromptWish { public string Genre = "", Bpm = "", Key = "", Mood = "", Voice = "", Title = "", Own = "", Words = "", Binaural = "", Arrangement = "", Model = "", Weirdness = "", Influence = "", Audio = "", Cover = "", CoverTitle = ""; public int Minutes = 5; public string[] Extras = new string[0]; }

    /// <summary>A finished prompt, one text for each of Suno's boxes, and the choices that made it.</summary>
    class PromptText
    {
        public PromptWish Wish = new PromptWish();
        public string Lyrics = "", Style = "", Exclude = "", Settings = "";
        /// <summary>The boxes that the user changed by hand. Null in files from before 0.10, which don't say.</summary>
        public string Edited;

        static readonly string[] Heads = { "TITLE", "LYRICS", "STYLE", "EXCLUDE", "SETTINGS", "ANYTHING ELSE", "WORDS TO SING", "CHOICES" };

        /// <summary>The text as it is kept in a file, easy to read and to open again.</summary>
        public string All
        {
            get
            {
                var texts = new[] { Wish.Title, Lyrics, Style, Exclude, Settings, Wish.Own, Wish.Words, string.Join("\n", "Genre=" + Wish.Genre, "Tempo=" + Wish.Bpm, "Key=" + Wish.Key, "Mood=" + Wish.Mood, "Voice=" + Wish.Voice, "Minutes=" + Wish.Minutes, "Extras=" + string.Join(", ", Wish.Extras), "Binaural=" + Wish.Binaural, "Arrangement=" + Wish.Arrangement, "Model=" + Wish.Model, "Weirdness=" + Wish.Weirdness, "Style Influence=" + Wish.Influence, "Audio Influence=" + Wish.Audio, "Cover=" + Wish.Cover, "Cover title=" + Wish.CoverTitle, "Edited=" + Edited) };
                return string.Join("\n\n", Heads.Zip(texts, (h, t) => "=== " + h + " ===\n" + t.Replace("\r", "").Trim())) + "\n";
            }
        }

        public static PromptText Read(string text)
        {
            var parts = new Dictionary<string, string>();
            foreach (string h in Heads) parts[h] = "";
            MatchCollection at = Regex.Matches(text.Replace("\r", ""), @"^=== (" + string.Join("|", Heads) + @") ===$", RegexOptions.Multiline);
            if (at.Count == 0) throw new IOException("That file isn't a prompt saved by this app.");
            text = text.Replace("\r", "");
            for (int i = 0; i < at.Count; i++) { int from = at[i].Index + at[i].Length; parts[at[i].Groups[1].Value] = text.Substring(from, (i + 1 < at.Count ? at[i + 1].Index : text.Length) - from).Trim(); }
            Func<string, string> choice = name => Regex.Match(parts["CHOICES"], "^" + name + "=(.*)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            int minutes;
            return new PromptText
            {
                Lyrics = parts["LYRICS"], Style = parts["STYLE"], Exclude = parts["EXCLUDE"], Settings = parts["SETTINGS"],
                Edited = Regex.IsMatch(parts["CHOICES"], "^Edited=", RegexOptions.Multiline) ? choice("Edited") : null,
                Wish = new PromptWish { Title = parts["TITLE"], Own = parts["ANYTHING ELSE"], Words = parts["WORDS TO SING"], Genre = choice("Genre"), Bpm = choice("Tempo"), Key = choice("Key"), Mood = choice("Mood"), Voice = choice("Voice"), Binaural = choice("Binaural"), Arrangement = choice("Arrangement"), Model = choice("Model"), Weirdness = choice("Weirdness"), Influence = choice("Style Influence"), Audio = choice("Audio Influence"), Cover = choice("Cover"), CoverTitle = choice("Cover title"), Minutes = int.TryParse(choice("Minutes"), out minutes) ? minutes : 5, Extras = choice("Extras").Split(',').Select(e => e.Trim()).Where(e => e != "").ToArray() }
            };
        }
    }

    /// <summary>A choice that the user added: a genre, mood, voice, extra or binaural version, in their own words.</summary>
    class OwnChoice { public string Kind = "", Name = "", Words = "", Bpm = "", Key = "", Mood = "", Exclude = "", Like = ""; }

    /// <summary>Writes a Suno prompt from the wording in options.txt and the user's own choices. Nothing here goes to the internet.</summary>
    class PromptBook
    {
        /// <summary>Suno's own limits, in characters.</summary>
        public const int MostStyle = 1000, MostLyrics = 5000;

        /// <summary>The Suno models to pick from, the usual one first. Max Mode makes a song more consistent and costs more.</summary>
        public static readonly string[] Models = { "v6.1", "v6.1-wild", "v6.1 Max", "v6.1-wild Max" };

        class Entry
        {
            public string Kind, Name;
            public bool Own;
            public readonly List<KeyValuePair<string, string>> Lines = new List<KeyValuePair<string, string>>();
            public string this[string key] { get { return Lines.Where(l => l.Key == key).Select(l => l.Value).FirstOrDefault() ?? ""; } }
        }

        readonly List<Entry> entries = new List<Entry>();

        public PromptBook()
        {
            string text;
            using (Stream s = typeof(PromptBook).Assembly.GetManifestResourceStream("options.txt")) using (var r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
            entries.AddRange(Parse(text));
            builtIn = entries.Count;
            try { Load(); }
            catch (IOException) { Unread = true; }
            catch (UnauthorizedAccessException) { Unread = true; }
        }

        /// <summary>Reads the entries in a text. A line that isn't right is left out and counted.</summary>
        static List<Entry> Parse(string text) { int bad; return Parse(text, out bad); }
        static List<Entry> Parse(string text, out int bad)
        {
            var found = new List<Entry>();
            bad = 0;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (line == "" || line[0] == '#') continue;
                Match m = Regex.Match(line, @"^\[(family|genre|mood|voice|extra|binaural|arrangement)\]\s*(.+)$");
                if (m.Success) { found.Add(new Entry { Kind = m.Groups[1].Value, Name = m.Groups[2].Value }); continue; }
                int i = line.IndexOf('=');
                if (i < 1 || found.Count == 0) { bad++; continue; }
                found.Last().Lines.Add(new KeyValuePair<string, string>(line.Substring(0, i).Trim(), line.Substring(i + 1).Trim()));
            }
            return found;
        }

        // ---- The user's own choices, kept outside the app so that a new version doesn't lose them

        readonly int builtIn;
        readonly List<OwnChoice> mine = new List<OwnChoice>();
        /// <summary>True when some of the user's own choices couldn't be read.</summary>
        public bool Unread { get; private set; }

        public static string OwnFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Suno to Ableton", "my choices.txt"); } }

        public OwnChoice[] Mine(string kind) { return mine.Where(o => o.Kind == kind).ToArray(); }

        void Load()
        {
            string text = File.Exists(OwnFile) ? File.ReadAllText(OwnFile) : "";
            int bad;
            var read = Parse(text, out bad);
            mine.Clear();
            entries.RemoveRange(builtIn, entries.Count - builtIn);
            foreach (Entry e in read)
            {
                OwnChoice o = Clean(new OwnChoice { Kind = e.Kind, Name = e.Name, Words = e["words"], Bpm = e["bpm"], Key = e["key"], Mood = e["mood"], Exclude = e["exclude"], Like = e["like"] });
                if (Wrong(o, null) != null) { bad++; continue; }
                mine.Add(o);
                entries.Add(Full(o));
            }
            Unread = bad > 0;
        }

        /// <summary>Adds a choice, or changes the one that was called <paramref name="before"/>.</summary>
        public string Save(OwnChoice o, string before = null)
        {
            Load(); // another window may have added some
            o = Clean(o);
            string wrong = Wrong(o, before);
            if (wrong != null) throw new ArgumentException(wrong);
            int at = mine.FindIndex(x => x.Kind == o.Kind && x.Name == before);
            if (at < 0) mine.Add(o); else mine[at] = o;
            if (o.Kind == "mood") foreach (OwnChoice g in mine.Where(x => x.Kind == "genre" && x.Mood == before)) g.Mood = o.Name;
            Store();
            return o.Name;
        }

        public void Remove(string kind, string name)
        {
            Load();
            mine.RemoveAll(o => o.Kind == kind && o.Name == name);
            Store();
        }

        void Store()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OwnFile));
            if (Unread) File.Copy(OwnFile, Path.Combine(Path.GetDirectoryName(OwnFile), "my choices, with lines that could not be read.txt"), true);
            var lines = new List<string> { "# Your own choices for Write a Suno prompt." };
            foreach (OwnChoice o in mine)
            {
                lines.Add("");
                lines.Add("[" + o.Kind + "] " + o.Name);
                foreach (var l in new[] { new[] { "words", o.Words }, new[] { "bpm", o.Bpm }, new[] { "key", o.Key }, new[] { "mood", o.Mood }, new[] { "exclude", o.Exclude }, new[] { "like", o.Like } }) if (l[1] != "") lines.Add(l[0] + "=" + l[1]);
            }
            string fresh = OwnFile + ".new"; // so that a full disk can't leave half a file
            File.WriteAllLines(fresh, lines, new UTF8Encoding(true));
            if (File.Exists(OwnFile)) File.Replace(fresh, OwnFile, null); else File.Move(fresh, OwnFile);
            Load();
        }

        /// <summary>Takes out the signs that have a meaning in the file or in Suno's Lyrics box.</summary>
        static OwnChoice Clean(OwnChoice o)
        {
            Func<string, string> list = t => string.Join(", ", Regex.Replace(t, @"[\[\]{}|]+", " ").Split(',', '\n').Select(p => Regex.Replace(p, @"\s+", " ").Trim().TrimEnd('.')).Where(p => p != ""));
            return new OwnChoice { Kind = o.Kind, Name = Regex.Replace(o.Name, @"[\[\]{}|,=\s]+", " ").Trim(), Words = list(o.Words), Bpm = o.Bpm.Trim(), Key = o.Key.Trim(), Mood = o.Mood.Trim(), Exclude = list(o.Exclude), Like = o.Like.Trim() };
        }

        string Wrong(OwnChoice o, string before)
        {
            int bpm;
            if (o.Name == "") return "Give it a name first.";
            if (o.Name.Length > 40) return "That name is too long. Use 40 letters at most.";
            if (o.Words == "") return o.Kind == "genre" ? "Type the sounds you want in it first." : "Describe it in a few words first.";
            if (o.Words.Length > 300 || o.Exclude.Length > 200) return "That's too long. Suno has room for about 300 letters here, and 200 to leave out.";
            if (o.Kind == "genre" && !(int.TryParse(o.Bpm, out bpm) && bpm >= 20 && bpm <= 300)) return "Type a tempo between 20 and 300.";
            if (entries.Take(builtIn).Any(e => e.Kind == o.Kind && Same(e.Name, o.Name)) || mine.Any(x => x.Kind == o.Kind && x.Name != before && Same(x.Name, o.Name))) return "\"" + o.Name + "\" is already in the list. Give yours another name.";
            return null;
        }
        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        const string Voices = @"\b(vocals?|voices?|choirs?|sung|sing(ing|ers?)?|rap(per|ping|s)?|spoken|speech|speaking|chants?|chanting|whisper(s|ed|ing)?)\b";
        static bool HasVoices(string text) { return Regex.IsMatch(text, Voices, RegexOptions.IgnoreCase); }

        /// <summary>Works a few words out into all that a prompt needs. The added words suit any genre, and are swapped to fit a mood like the others.</summary>
        Entry Full(OwnChoice o)
        {
            var e = new Entry { Kind = o.Kind, Name = o.Name, Own = true };
            Action<string, string> add = (k, v) => e.Lines.Add(new KeyValuePair<string, string>(k, v));
            if (o.Kind == "genre")
            {
                string[] s = o.Words.Split(',').Select(x => x.Trim()).ToArray();
                string first = s[0], second = s.Length > 1 ? s[1] : "the rhythm", third = s.Length > 2 ? s[2] : "a new layer";
                add("bpm", int.Parse(o.Bpm).ToString()); add("key", o.Key == "" ? "A minor" : o.Key); add("mood", o.Mood);
                add("want", string.Join(s.Length > 2 ? ", " : " and ", s.Take(Math.Min(2, s.Length))) + (s.Length > 2 ? " and " + third : "") + " working together as one groove");
                add("instruments", o.Words);
                add("mix", "clear low end, every part in its own space, wide and balanced");
                add("section", "Intro | " + first + " on its own | hints of the other parts");
                add("section", "Groove | " + second + " joins " + first + " | the main pattern settles in");
                add("section", "Development | " + third + " comes in | small changes every eight bars");
                add("section+", "Breakdown | the rhythm thins out | " + s.Last() + " up front");
                add("section", "Build | parts return one at a time | energy keeps rising");
                add("section", "Main Section | every part playing | fullest point of the track");
                add("section+", "Variation | " + first + " changes its pattern | the full groove returns");
                add("section", "Outro | parts leave one at a time | " + first + " alone at the end");
                add("style", o.Name + ", {bpm} BPM, {key}, {voice}. " + Cap(o.Words) + ". {mood}. Clear low end, every part in its own space. {extras}");
                add("exclude", o.Exclude); add("weirdness", "35"); add("influence", "70");
            }
            else if (o.Kind == "mood")
            {
                Entry like = Find("mood", o.Like);
                add("lyrics", o.Words); add("style", Cap(o.Words) + (Regex.IsMatch(o.Words, @"\bmood$", RegexOptions.IgnoreCase) ? "" : " mood"));
                add("keys", like["keys"]); add("swap", like["swap"]); add("drop", like["drop"]);
            }
            else if (o.Kind == "binaural")
            {
                add("layers", o.Words.Replace(", ", " | ")); add("peak", "all binaural layers together");
                add("style", o.Words + (Regex.IsMatch(o.Words, "binaural", RegexOptions.IgnoreCase) ? "" : ", binaural 3D sound")); add("exclude", o.Exclude);
            }
            else
            {
                add("lyrics", o.Words.Replace(", ", " | "));
                add("style", o.Words + (o.Kind == "voice" && !HasVoices(o.Words) ? " vocal" : ""));
                add("exclude", o.Exclude);
            }
            return e;
        }

        public string[] Names(string kind) { return entries.Where(e => e.Kind == kind).Select(e => e.Name).ToArray(); }
        /// <summary>Whether so many options are added that they can drown the genre: extras, a binaural version, another arrangement or
        /// vocal chops, and a feeling or a major or minor key that the genre wasn't written for.</summary>
        public bool Crowded(PromptWish w)
        {
            Entry genre = Find("genre", w.Genre);
            int added = w.Extras.Length + (w.Binaural != "" && w.Binaural != "None" ? 1 : 0) + (w.Arrangement != "" && w.Arrangement != "Usual" ? 1 : 0) + (Find("voice", w.Voice)["chops"] != "" ? 1 : 0);
            if (!genre.Own && w.Mood != "" && w.Mood != genre["mood"]) added++;
            if (!genre.Own && w.Key != "" && w.Key.EndsWith("minor") != genre["key"].EndsWith("minor")) added++;
            return added >= 3;
        }

        public const string OwnFamily = "Your own";
        /// <summary>The family that a genre is under in the list.</summary>
        public string Family(string genre) { return Find("genre", genre).Own ? OwnFamily : Find("genre", genre)["group"]; }
        /// <summary>A family's colour, as in #86b4ff.</summary>
        public string Colour(string family) { string c = Find("family", family)["colour"]; return c == "" ? "#c3c8d1" : c; }
        public string Default(string genre, string key)
        {
            string own = Find("genre", genre)[key];
            return key == "mood" && Find("mood", own).Name == "" ? Names("mood")[0] : own; // a mood of the user's that was removed
        }

        /// <summary>The keys that suit a mood, best first, each with a word on why.</summary>
        public KeyValuePair<string, string>[] Keys(string mood)
        {
            return Find("mood", mood)["keys"].Split(';').Select(k => k.Split(':')).Where(k => k.Length == 2).Select(k => new KeyValuePair<string, string>(k[0].Trim(), k[1].Trim())).ToArray();
        }

        Entry Find(string kind, string name) { return entries.FirstOrDefault(e => e.Kind == kind && e.Name == name) ?? new Entry { Kind = kind, Name = "" }; }

        static string Cap(string s) { return s == "" ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }
        static IEnumerable<string> Brackets(string text, char at) { return text.Split(at).Select(p => p.Trim()).Where(p => p != "").Select(p => "[" + Cap(p) + "]"); }

        /// <summary>Changes a genre's words to fit a mood, all in one go, so that a new word isn't changed again.</summary>
        static string Fit(string text, Entry mood)
        {
            var swaps = mood["swap"].Split(';').Select(s => s.Split('>')).Where(s => s.Length == 2).ToDictionary(s => s[0].Trim(), s => s[1].Trim(), StringComparer.OrdinalIgnoreCase);
            if (swaps.Count == 0) return text;
            text = Regex.Replace(text, @"\b(" + string.Join("|", swaps.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @")\b", m => char.IsUpper(m.Value[0]) ? Cap(swaps[m.Value]) : swaps[m.Value], RegexOptions.IgnoreCase);
            return Regex.Replace(text, @"\b(\w+)(,| and)? \1\b", "$1", RegexOptions.IgnoreCase); // "dark dark"
        }

        /// <summary>Whether a voice brings its own words to sing.</summary>
        public bool OwnWords(string voice) { return Find("voice", voice)["hook"] != ""; }

        /// <summary>Whether a voice sings words, and not only sounds.</summary>
        public bool Sings(string voice) { Entry v = Find("voice", voice); return v["lyrics"] != "" && v["words"] != "none"; }

        /// <summary>Takes "no drums" and the like out of the user's own words. Those belong in Exclude: Suno may add what it only sees mentioned.</summary>
        static string Wanted(string own, List<string> not)
        {
            var wanted = new List<string>();
            foreach (string part in Regex.Split(own.Replace("\r", ""), @"[,;\n]+|\.\s+|\s+(?:but|with|and)\s+(?=(?:no|without)\s)|\s+(?=without\s)", RegexOptions.IgnoreCase))
            {
                // A bracket would end a direction early, and Suno would sing what is left.
                string p = Regex.Replace(part, @"[\[\]\s]+", " ").Trim().TrimEnd('.', ',');
                Match m = Regex.Match(p, "^(?:no|without|avoid|don['\u2019]t use|do not use) (?!more |less |longer |one |matter )(.+)$", RegexOptions.IgnoreCase);
                if (m.Success) not.AddRange(Regex.Split(m.Groups[1].Value, " (?:and|or) (?:no )?", RegexOptions.IgnoreCase).Select(x => x.Trim().ToLowerInvariant()).Where(x => x != ""));
                else if (p != "") wanted.Add(p);
            }
            return string.Join(", ", wanted);
        }

        /// <summary>The user's words for each section of a song with a chorus. Blocks can say what they are, as in "Chorus:". If none does, the second is the chorus.</summary>
        static Dictionary<int, string> Sung(string[] blocks, List<string> names)
        {
            var chorus = new List<string>(); var verse = new List<string>(); var bridge = new List<string>(); var plain = new List<string>();
            foreach (string block in blocks)
            {
                Match m = Regex.Match(block, @"^\[?(chorus|hook|verse|bridge)( \d+)?\]?:?[ ]*\n\s*(\S[\s\S]*)$", RegexOptions.IgnoreCase);
                string kind = m.Groups[1].Value.ToLowerInvariant();
                (kind == "chorus" || kind == "hook" ? chorus : kind == "bridge" ? bridge : kind == "verse" ? verse : plain).Add(m.Success ? m.Groups[3].Value : block);
            }
            if (chorus.Count == 0 && plain.Count > 0 && (plain.Count > 1 || verse.Count > 0)) { int at = verse.Count > 0 ? 0 : 1; chorus.Add(plain[at]); plain.RemoveAt(at); }
            else if (chorus.Count == 0 && plain.Count == 1 && bridge.Count == 0) { chorus.Add(plain[0]); plain.Clear(); }
            verse.AddRange(plain);
            var words = new Dictionary<int, string>();
            var places = Enumerable.Range(0, names.Count).Where(i => names[i].EndsWith("Chorus")).ToList();
            for (int i = 0; i < places.Count && chorus.Count > 0; i++) words[places[i]] = i == places.Count - 1 && chorus.Count > places.Count ? string.Join("\n\n", chorus.Skip(i)) : chorus[Math.Min(i, chorus.Count - 1)];
            if (verse.Count > 0) words[names.IndexOf("Verse 1")] = verse[0];
            if (verse.Count > 1) words[names.IndexOf("Verse 2")] = verse[1];
            bridge.AddRange(verse.Skip(2));
            if (bridge.Count > 0) words[names.IndexOf("Bridge")] = string.Join("\n\n", bridge);
            return words;
        }

        public PromptText Write(PromptWish w)
        {
            Entry genre = Find("genre", w.Genre), mood = Find("mood", w.Mood), voice = Find("voice", w.Voice), ears = Find("binaural", w.Binaural), plan = Find("arrangement", w.Arrangement);
            if (genre.Name == "") throw new ArgumentException("There is no genre called " + w.Genre + ".");
            var extras = w.Extras.Select(x => Find("extra", x)).Where(x => x.Name != "").ToList();
            string bpm = w.Bpm.Trim() == "" ? genre["bpm"] : w.Bpm.Trim(), key = w.Key == "" ? genre["key"] : w.Key;
            var not = new List<string>();
            string own = Wanted(w.Own, not);
            bool sung = voice["lyrics"] != "";
            int beats;
            string half = ((int.TryParse(bpm, out beats) ? beats : int.Parse(genre["bpm"])) + 1) / 2 + "";
            Func<string, IEnumerable<string>> pulses = part => Brackets(ears[part].Replace("{half}", half), '|');
            // Sounds that the user described can be voices themselves, such as chopped vocals.
            bool voices = !sung && (HasVoices(own) || genre.Own && HasVoices(genre["instruments"]) || extras.Any(x => x.Own && HasVoices(x["lyrics"])));
            // The user's own words stay as they typed them, until they pick a mood other than the genre's own.
            // So do the words of a genre with its own drums, bass and so on, which was written for its mood.
            // A genre that says so keeps its own sounds in every mood, or a frantic mood makes its pads harsh. The mood then only has its own line.
            bool deep = genre["drums"] != "", keep = genre["keep"] != "";
            Func<string, string> fit = t => keep || (genre.Own || deep) && w.Mood == genre["mood"] ? t : Fit(t, mood);

            // One short idea in a bracket, one bracket on a line, an empty line between groups.
            var groups = new List<List<string>>();
            Action<string, IEnumerable<string>> group = (head, lines) => { var all = lines.ToList(); if (all.Count > 0) groups.Add(new[] { "[" + head + "]" }.Concat(all).ToList()); };
            group("GLOBAL", new[] { "[" + genre.Name + "]", "[" + bpm + " BPM]", "[" + key + "]" }.Concat(mood["lyrics"] == "" ? new string[0] : new[] { "[" + Cap(mood["lyrics"]) + "]" })
                .Concat(new[] { sung ? "[With vocals]" : voices ? "[No lead singer]" : "[Completely instrumental]", "[Most important: " + fit(genre["want"]) + "]" }).Concat(own == "" ? new string[0] : new[] { "[" + Cap(own) + "]" }).Concat(w.Minutes <= 3 ? new[] { "[Short version, straight to the point]" } : new string[0]).Concat(genre["energy"] != "" && plan["section"] == "" ? new[] { "[Energy: " + genre["energy"] + "]" } : new string[0]));
            group("INSTRUMENTS", Brackets(fit(genre["instruments"]), ','));
            foreach (string part in new[] { "drums", "bass", "harmony", "effects" }) group(part.ToUpperInvariant(), Brackets(fit(genre[part]), '|'));
            group("EXTRAS", extras.SelectMany(x => Brackets(x["lyrics"], '|')));
            group("BINAURAL LAYERS", pulses("layers"));
            group("SPACE", pulses("space"));
            group("MIX", Brackets(fit(genre["mix"]), ','));
            // A cover chops the words of its own song, not the genre's.
            string ownChops = w.Cover == "" ? "" : string.Join(", ", SungWords(w.Words).Split('\n').Select(l => Regex.Replace(l, @"[\[\]()""\u201c\u201d]+", "").Trim()).Where(l => l != "").Distinct().Take(4));
            group("VOCAL CHARACTER", Brackets(voice["lyrics"], '|').Concat(voice["chops"] != "" && (genre["hook"] != "" || ownChops != "") ? new[] { "[Chop these words: " + (ownChops != "" ? ownChops : genre["hook"].Replace(" / ", ", ").Replace("(", "").Replace(")", "")) + "]" } : new string[0]));

            string[] verses = Sings(w.Voice) ? Regex.Split(w.Words.Replace("\r", ""), @"\n\s*\n").Select(v => v.Trim()).Where(v => v != "").ToArray() : new string[0];
            List<string[]> sections = genre.Lines.Where(l => l.Key == "section" || l.Key == "section+" && w.Minutes >= 5).Select(l => l.Value.Split('|')).ToList();
            if (plan["section"] != "")
            {
                var usual = sections;
                sections = plan.Lines.Where(l => l.Key == "section" || l.Key == "section+" && w.Minutes >= 5).SelectMany(l => l.Value == "@first" ? usual.Take(1) : l.Value == "@last" ? usual.Skip(usual.Count - 1) : l.Value == "@middle" ? usual.Skip(1).Take(usual.Count - 2) : new[] { l.Value.Split('|') }).ToList();
            }
            int fullest = Math.Max(1, sections.FindIndex(s => Regex.IsMatch(s[0].Trim(), "^(Core|Drop|Peak|Return|Centre|Main Section|Final Chorus)$")));
            if (w.Minutes >= 7) sections.Insert(fullest + 1, new[] { "Extended", "the main idea carries on for longer", "small changes every 16 bars" });
            var names = sections.Select(s => s[0].Trim()).ToList();
            // Without words of the user's own, a voice sings its own lines if it has them, or the genre's.
            Entry from = voice["hook"] != "" ? voice : genre;
            string verse = from["verse"].Replace(" / ", "\n"), hook = from["hook"].Replace(" / ", "\n");
            bool ready = hook != "" && verses.Length == 0 && Sings(w.Voice);
            var words = names.Contains("Final Chorus") ? Sung(ready ? new[] { "Verse:\n" + verse, "Chorus:\n" + hook } : verses, names) : null;
            // Nobody sings in the first and last section or in a build-up. Verses beyond the last place all go there.
            var places = Enumerable.Range(1, sections.Count - 2).Where(i => sections[i][0].Trim() != "Build").ToList();
            if (ready && words == null)
            {
                words = new Dictionary<int, string>();
                var before = places.Where(i => i < fullest).ToList();
                if (before.Count > 0) words[names.Contains("Verse") ? names.IndexOf("Verse") : before[Math.Min(1, before.Count - 1)]] = verse;
                foreach (int i in places.Where(i => i == fullest || names[i] == "Second Drop" || names[i] == "Final Drop")) words[i] = hook;
            }
            // Where each section starts, to the nearest 5 seconds, for the extra that asks for it.
            Func<int, string> clock = i => { int s = w.Minutes * 60 * i / names.Count / 5 * 5; return s / 60 + ":" + (s % 60).ToString("00"); };
            bool timed = extras.Any(x => x["times"] != "");
            for (int i = 0; i < sections.Count; i++)
            {
                group(sections[i][0].Trim(), (timed ? new[] { "[" + clock(i) + " to " + clock(i + 1) + "]" } : new string[0]).Concat(sections[i].Skip(1).Take(i == sections.Count - 1 && ears["close"] != "" ? 1 : 9).SelectMany(p => Brackets(fit(p), '|')).Concat(i == 0 ? pulses("open") : i == fullest ? pulses("peak") : i == sections.Count - 1 ? pulses("close") : new string[0])));
                int place = words == null ? places.IndexOf(i) : -1;
                if (words != null && words.ContainsKey(i)) groups.Last().Add(words[i]);
                if (place >= 0 && place < verses.Length) groups.Last().Add(place == places.Count - 1 ? string.Join("\n\n", verses.Skip(place)) : verses[place]);
            }
            groups.Add(new List<string> { "[End]" });
            string lyrics = string.Join("\n\n", groups.Select(g => string.Join("\n", g)));

            string more = string.Join(", ", extras.Select(x => x["style"]).Concat(new[] { ears["style"], plan["style"], own }).Where(x => x != ""));
            var fill = new Dictionary<string, string> { { "bpm", bpm }, { "key", key }, { "mood", mood["style"] }, { "voice", voices ? "no lead singer" : voice["style"] }, { "extras", more == "" ? "" : Cap(more) + "." } };
            string style = Regex.Replace(genre.Name + fit(genre["style"].Substring(genre.Name.Length)), @"\{(\w+)\}", m => fill[m.Groups[1].Value]).Replace(" .", "").Trim();

            // Asking for a thing and ruling it out would confuse Suno.
            string asked = (style + "\n" + string.Join("\n", lyrics.Split('\n').Where(l => l.StartsWith("[")))).ToLowerInvariant();
            var never = not.Where(x => !sung || !Regex.IsMatch(x, "^(vocals?|voices?|singing)$")).ToList();
            var exclude = new[] { voices ? "" : voice["exclude"] }.Concat(never).Concat(new[] { genre["exclude"] }).Concat(extras.Select(x => x["exclude"])).Concat(new[] { ears["exclude"] }).SelectMany(x => x.Split(',')).Select(x => x.Trim()).Distinct().Where(x => x != "" && (never.Contains(x) || !asked.Contains(x) && !(mood["drop"] + "," + ears["drop"]).Split(',').Any(d => d.Trim() == x)));
            return new PromptText { Wish = w, Lyrics = lyrics, Style = style, Exclude = string.Join(", ", exclude), Settings = "Model: " + (Models.Contains(w.Model) ? w.Model : Models[0]) + "\nVariety: 0\nWeirdness: " + Percent(w.Weirdness, genre["weirdness"]) + "%\nStyle Influence: " + Percent(w.Influence, genre["influence"]) + (w.Cover == "" ? "" : "%\nAudio Influence: " + Percent(w.Audio, UsualAudio)) + "%\nLength: " + w.Minutes + ":00 (Suno may come in shorter)" };
        }

        /// <summary>How close a cover stays to its song when the user didn't say, in %: about half way.</summary>
        public const string UsualAudio = "50";
        static string Percent(string picked, string usual) { int p; return int.TryParse(picked, out p) && p >= 0 && p <= 100 ? p.ToString() : usual; }

        /// <summary>Reads a length as people type it: 6:13, 6.13 or 6 for minutes. Gives seconds, or 0 when it isn't one.</summary>
        public static int Seconds(string typed)
        {
            Match m = Regex.Match(typed.Trim(), @"^(\d{1,2})(?:[:.,]([0-5]\d))?$");
            return m.Success ? int.Parse(m.Groups[1].Value) * 60 + (m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0) : 0;
        }

        /// <summary>The words that are sung in a song's lyrics, without the directions in brackets, a blank line between verses.</summary>
        public static string SungWords(string lyrics)
        {
            string open = Regex.Replace((lyrics ?? "").Replace("\r", ""), @"\[[^\]]*\]", "");
            var lines = open.Split('\n').Select(l => l.Trim()).Select(l => l != "" && !l.Any(char.IsLetter) ? "" : l);
            return Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
        }

        /// <summary>Everything wrong with the wording: every genre, mood and voice is tried, with each extra and with all of them.</summary>
        public List<string> Problems()
        {
            var wrong = new List<string>();
            string[] all = Names("extra");
            foreach (string g in Names("genre"))
            {
                string[] ours = Names("voice").Select(v => Find("voice", v)).Concat(new[] { Find("genre", g) }).SelectMany(e => (e["verse"] + " / " + e["hook"]).Split(new[] { " / " }, StringSplitOptions.None)).ToArray();
                if (Family(g) != OwnFamily && !Regex.IsMatch(Find("family", Family(g))["colour"], "^#[0-9a-f]{6}$")) wrong.Add(g + " isn't in a family with a colour.");
                if (Find("mood", Find("genre", g)["mood"]).Name == "") wrong.Add(g + " has no mood of its own.");
                if (!Find("genre", g)["style"].StartsWith(g)) wrong.Add(g + "'s style must start with its name.");
                if (!Find("genre", g).Own && Find("genre", g)["keep"] == "") foreach (var clash in new Dictionary<string, string> { { "Aggressive", "soft|smooth|gentle|gently|relaxed|dreamy|calm|peaceful|warm|warmth" }, { "Dark and tense", "gentle|gently|relaxed|dreamy|calm|peaceful|happy|warm|warmth" }, { "Peaceful", "heavy|hard|relentless|menacing|frantic|tense|raw|gritty|growling|dark" }, { "Dreamy", "heavy|hard|relentless|menacing|frantic|tense|raw|gritty|growling|dark" },
                    { "Happy", "dark|cold|eerie|menacing|tense|uneasy|sad|sadder|gritty|growling|growl|raw|frantic|emotional" }, { "Uplifting", "dark|cold|eerie|menacing|tense|uneasy|sad|sadder|gritty|growling|growl|raw|frantic|emotional" }, { "Sad", "happy|playful|euphoric|lifting|relaxed|glowing|safe|peaceful" }, { "Depressed", "happy|playful|euphoric|lifting|rising|relaxed|glowing|safe|peaceful|dreamy|warm|warmth" }, { "Chaotic", "soft|smooth|gentle|gently|relaxed|dreamy|calm|peaceful|steady|simple|warm|warmth|patient|safe" } })
                {
                    if (clash.Key == Find("genre", g)["mood"] && Find("genre", g)["drums"] != "") continue; // written for it
                    PromptText p = Write(new PromptWish { Genre = g, Mood = clash.Key, Voice = "Instrumental", Minutes = 8 });
                    foreach (Match m in Regex.Matches((p.Style + "\n" + p.Lyrics).Replace(g, ""), @".{0,30}\b(" + clash.Value + @")\b.{0,20}", RegexOptions.IgnoreCase)) wrong.Add(g + " doesn't fit " + clash.Key + ": " + m.Value);
                }
                foreach (string m in Names("mood"))
                    if (!Find("mood", m).Own && Keys(m).Length < 3) wrong.Add(m + " needs three keys or more.");
                foreach (string a in Names("arrangement"))
                    foreach (string m in Names("mood"))
                        foreach (int minutes in new[] { 3, 4, 5, 7 })
                        {
                            PromptText p = Write(new PromptWish { Genre = g, Mood = m, Voice = "Deep male", Words = "one\n\ntwo", Binaural = "Dark and deep", Arrangement = a, Extras = all, Minutes = minutes });
                            if (p.Style.Length > MostStyle || p.Lyrics.Length > MostLyrics || p.Lyrics.Contains("@") || Regex.Matches(p.Lyrics, "^two$", RegexOptions.Multiline).Count != (a == "With a chorus" ? 3 : 1)) wrong.Add(g + ", " + m + ", " + a + ", " + minutes + " minutes: not right.");
                        }
                foreach (string b in Names("binaural"))
                    foreach (string m in Names("mood"))
                        foreach (string v in Names("voice"))
                        {
                            PromptText p = Write(new PromptWish { Genre = g, Mood = m, Voice = v, Binaural = b, Extras = all, Minutes = 8 });
                            string where = g + ", " + m + ", " + v + ", " + b + ": ";
                            if (p.Style.Length > MostStyle || p.Lyrics.Length > MostLyrics) wrong.Add(where + "too long for Suno.");
                            if (Regex.IsMatch(p.Style + p.Lyrics, @"[{}]|: ?\]|\[\]|,,|, ?\.|\.\.|  ") || p.Lyrics.Split('\n').Any(l => l != "" && !Regex.IsMatch(l, @"^\[[^\[\]]+\]$") && !(Sings(v) && ours.Contains(l)))) wrong.Add(where + "something is missing.");
                            if (b != "None" && !Find("binaural", b).Own && !(p.Lyrics.Contains("[SPACE]") && Regex.Matches(p.Lyrics, "(?i)pulse|layer|glitch").Count >= 5)) wrong.Add(where + "parts of it aren't used.");
                        }
                foreach (string m in Names("mood"))
                    foreach (string v in Names("voice"))
                        foreach (var x in all.Select(e => new[] { e }).Concat(new[] { new string[0], all }))
                        {
                            PromptText p = Write(new PromptWish { Genre = g, Mood = m, Voice = v, Extras = x, Minutes = 8 });
                            string where = g + ", " + m + ", " + v + ", " + string.Join(" + ", x) + ": ";
                            if (p.Style.Length > MostStyle || p.Lyrics.Length > MostLyrics) wrong.Add(where + "too long for Suno.");
                            if (Regex.IsMatch(p.Style + p.Lyrics + p.Exclude + p.Settings, @"[{}]|: ?\]|\[\]|,,|, ?\.|\.\.|  |: %")) wrong.Add(where + "something was left empty.");
                            if (p.Lyrics.Split('\n').Any(l => l != "" && !Regex.IsMatch(l, @"^\[[^\[\]]+\]$") && !(Sings(v) && ours.Contains(l)))) wrong.Add(where + "words outside brackets would be sung.");
                            if (v == "Instrumental" && !p.Exclude.StartsWith("vocals")) wrong.Add(where + "vocals aren't excluded.");
                        }
            }
            return wrong;
        }
    }
}
