using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SunoToAbleton
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += LoadBuiltIn;
            if (args.Length > 0 && args[0] == "--cli") return Cli(args);
#if WINDOW
            if (args.Length > 1 && args[0] == "--pictures") { Window.Pictures(args[1]); return 0; }
            Window.Open(args);
            return 0;
#else
            return Cli(new[] { "--cli" });
#endif
        }

        /// <summary>The MP3 reader travels inside the exe, so there is only one file to keep.</summary>
        static Assembly LoadBuiltIn(object sender, ResolveEventArgs e)
        {
            if (!e.Name.StartsWith("NLayer,")) return null;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("NLayer.dll"))
            {
                var bytes = new byte[s.Length];
                int got = 0;
                while (got < bytes.Length) got += s.Read(bytes, got, bytes.Length - got);
                return Assembly.Load(bytes);
            }
        }

        static int Cli(string[] args)
        {
            var options = new Options();
            var inputs = new List<string>();
            bool master = false, yes = false, once = false;
            string suno = null, make = null, space = null, cover = null, longer = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--bpm") options.Bpm = double.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--out") options.OutputFolder = Path.GetFullPath(args[++i]);
                else if (args[i] == "--template") options.Template = args[++i];
                else if (args[i] == "--sounds") options.Sounds = Path.GetFullPath(args[++i]);
                else if (args[i] == "--fade") options.FadeOut = true;
                else if (args[i] == "--uneven-drums") options.UnevenDrums = true;
                else if (args[i] == "--keep-spares") options.KeepSpares = true;
                else if (args[i] == "--for") options.Target = (Target)Enum.Parse(typeof(Target), args[++i], true);
                else if (args[i] == "--master") master = true;
                else if (args[i] == "--prompt")
                {
                    // For the tests: checks the wording, or writes the prompt that a saved file asks for.
                    var book = new PromptBook();
                    if (args[++i] == "check") { var wrong = book.Problems(); wrong.ForEach(Console.WriteLine); return wrong.Count > 0 ? 1 : 0; }
                    PromptText p = PromptText.Read(File.ReadAllText(args[i]));
                    if (book.Crowded(p.Wish)) Console.Error.WriteLine("Many options: the genre may get lost");
                    Console.Write(book.Write(p.Wish).All);
                    return 0;
                }
                else if (args[i] == "--own")
                {
                    // For the tests: adds a choice of the user's own, changes the one named after it, or removes it.
                    var book = new PromptBook();
                    var o = new OwnChoice();
                    string before = null;
                    foreach (string f in args.Skip(i + 1))
                    {
                        string key = f.Split('=')[0], value = f.Substring(key.Length + 1);
                        if (key == "before") before = value; else typeof(OwnChoice).GetField(key).SetValue(o, value);
                    }
                    if (o.Name == "" && before != null) { book.Remove(o.Kind, before); return 0; }
                    try { Console.WriteLine(book.Save(o, before)); return 0; }
                    catch (ArgumentException x) { Console.WriteLine(x.Message); return 1; }
                }
                else if (args[i] == "--make") make = args[++i];
                else if (args[i] == "--longer") longer = args[++i]; // the length to make the song from --suno
                else if (args[i] == "--cover") cover = args[++i];
                else if (args[i] == "--workspace") space = args[++i];
                else if (args[i] == "--suno") suno = args[++i];
                else if (args[i] == "--yes" || args[i] == "--yes-once") { yes = true; once = args[i] == "--yes-once"; }
                else inputs.Add(args[i]);
            }
            if (suno != null || make != null)
            {
                try
                {
                    var library = new SunoLibrary(() => false);
                    library.Browse = url => Console.WriteLine("Sign in at " + url);
                    library.SignIn();
                    if (make != null)
                    {
                        PromptText p = PromptText.Read(File.ReadAllText(make));
                        SunoSpace into = null;
                        if (cover != null)
                        {
                            List<SunoSong> found = library.Coverable(cover);
                            foreach (SunoSong s in found) Console.WriteLine("Found: " + s.Title + (s.By == "" ? "" : " by " + s.By));
                            if (found.Count == 0) throw new IOException("There is no song called " + cover + ".");
                            SunoSong source = library.One(found[0].Id);
                            Console.WriteLine("Words: " + PromptBook.SungWords(source.Lyrics).Replace("\n", " / "));
                            p.Wish.Cover = source.Id; p.Wish.CoverTitle = source.Title;
                        }
                        if (space != null)
                        {
                            var spaces = library.Spaces();
                            foreach (SunoSpace s in spaces) Console.WriteLine("Workspace: " + s.Name + ", " + s.Songs);
                            into = spaces.Find(s => s.Name == space) ?? new SunoSpace { Id = "gone", Name = space };
                        }
                        foreach (SunoSong s in library.Make(new PromptBook().Write(p.Wish), into, Console.WriteLine, question => { Console.WriteLine(question); return yes; })) Console.WriteLine("Made: " + s.Title + " " + s.Page);
                        return 0;
                    }
                    foreach (SunoSong s in library.Songs(null)) Console.WriteLine("Song: " + s.Title);
                    SunoSong song = library.Songs(suno).Find(s => s.Title == suno);
                    if (song == null) throw new IOException("There is no song called " + suno + ".");
                    if (longer != null)
                    {
                        Console.WriteLine("Original: " + library.OriginalLength(song).ToString("0", CultureInfo.InvariantCulture));
                        foreach (SunoSong s in library.Longer(song, song.Seconds - 25, PromptBook.Seconds(longer), null, Console.WriteLine, question => { Console.WriteLine(question); return yes; })) Console.WriteLine("Longer: " + s.Title + " " + s.Page);
                        return 0;
                    }
                    inputs.Add(library.Fetch(song, options.OutputFolder ?? ".", Console.WriteLine, question => { Console.WriteLine(question); bool said = yes; if (once) yes = false; return said; }));
                }
                catch (Exception e) { Console.Error.WriteLine(e is IOException || e is OperationCanceledException ? e.Message : e.ToString()); return 1; }
            }
            if (inputs.Count == 0) { Console.Error.WriteLine("Usage: SunoToAbleton --cli [--bpm N] [--out FOLDER] [--template SET.als] [--sounds FOLDER] [--fade] [--uneven-drums] [--keep-spares] [--for ableton|logic|reaper|any] FILES...\n       SunoToAbleton --cli --master SET.als|SONG.wav|SONG.mp3\n       SunoToAbleton --cli --suno TITLE [--yes] [--out FOLDER]"); return 2; }
            try
            {
                Result r = master ? Master.Run(inputs[0], options, Console.WriteLine) : Converter.Run(inputs.ToArray(), options, Console.WriteLine);
                Console.WriteLine(r.Report);
                Console.WriteLine(r.SetFile);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e is IOException || e is InvalidDataException ? e.Message : e.ToString()); return 1; }
        }
    }
}
