using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SunoToAbleton
{
    /// <summary>
    /// A REAPER project that opens with one click. REAPER runs small text plug-ins of its own (JSFX), also from the Effects folder
    /// beside a project, so each MIDI part gets a little sampler that plays its sounds. Nothing has to be installed.
    /// </summary>
    static class Reaper
    {
        /// <summary>A sound to pick with the slider, and the keys and velocities that play each of its samples.</summary>
        public class Choice { public string Name; public double GainDb; public List<Cut> Cuts; }
        public class Cut { public Zone Zone; public int KeyMin, KeyMax; public bool Hit; }

        public class Track
        {
            public string Name, File; // an audio file inside the project folder, or null for notes
            public double Seconds;
            public List<Note> Notes;
            public List<Choice> Choices = new List<Choice>();
        }

        static string Num(double v) { return v.ToString("0.############", CultureInfo.InvariantCulture); }
        static string Quoted(string s) { s = s.Replace('\n', ' ').Replace('\r', ' '); return !s.Contains("\"") ? "\"" + s + "\"" : !s.Contains("'") ? "'" + s + "'" : "`" + s.Replace('`', '\'') + "`"; }

        /// <summary>Puts a part's sampler in the Effects folder: the plug-in, and for each choice one WAV with every sample and a list of where they are.</summary>
        public static void WriteSampler(string folder, Track track, Func<Zone, string> fileOf)
        {
            Directory.CreateDirectory(folder);
            string name = SunoExport.Clean(track.Name);
            long most = 0;
            for (int n = 0; n < track.Choices.Count; n++)
            {
                Choice choice = track.Choices[n];
                var sound = new List<float[]>();
                var at = new Dictionary<string, long[]>(); // where it starts, its frames and its rate
                long total = 0;
                var lines = new List<string>();
                foreach (Cut c in choice.Cuts)
                {
                    string file = fileOf(c.Zone);
                    long[] place;
                    if (!at.TryGetValue(file, out place))
                    {
                        int rate = 0, channels = 1;
                        var kept = new List<float>();
                        AudioFile.Read(file, (r, ch) => { rate = r; channels = ch; }, (s, count) =>
                        {
                            for (int i = 0; i + channels <= count; i += channels) { kept.Add(s[i]); kept.Add(s[channels > 1 ? i + 1 : i]); }
                        });
                        at[file] = place = new[] { total, kept.Count / 2, rate };
                        sound.Add(kept.ToArray());
                        total += kept.Count / 2;
                    }
                    double gain = Math.Pow(10, (choice.GainDb + c.Zone.VolumeDb) / 20);
                    lines.Add(string.Join(",", new[] { c.KeyMin, c.KeyMax, c.Zone.VelMin, c.Zone.VelMax, c.Zone.Root, c.Hit ? 1 : 0 }.Select(v => v.ToString()).Concat(new[] { gain.ToString("0.########", CultureInfo.InvariantCulture), place[0].ToString(), place[1].ToString(), place[2].ToString() })));
                }
                most = Math.Max(most, total);
                float[] all = new float[total * 2];
                long to = 0;
                foreach (float[] s in sound) { s.CopyTo(all, to); to += s.Length; }
                sound.Clear();
                AudioFile.Write(Path.Combine(folder, name + " " + (n + 1) + ".wav"), all, 2, (int)at.Values.First()[2]);
                File.WriteAllLines(Path.Combine(folder, name + " " + (n + 1) + ".txt"), lines, new UTF8Encoding(false));
            }
            string names = string.Join(",", track.Choices.Select(c => string.Concat(c.Name.Select(ch => ",{}<>".IndexOf(ch) >= 0 ? ' ' : ch)).Trim()));
            string script = Script.Replace("$NAME", track.Name.Replace('\n', ' '))
                .Replace("$SLIDER", track.Choices.Count > 1 ? "slider1:0<0," + (track.Choices.Count - 1) + ",1{" + names + "}>Sound" : "")
                .Replace("$MEMORY", (Math.Min(128000000, most + 400000)).ToString())
                .Replace("$FILE", name.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%"));
            File.WriteAllText(Path.Combine(folder, name + ".jsfx"), script, new UTF8Encoding(false));
        }

        /// <summary>
        /// The sampler. A stereo frame is kept in one number, 25 bits a side, which halves the memory. A sample at its own pitch
        /// plays untouched. Velocity only picks the sample. Hits play to their end, notes stop with a 10 ms fade.
        /// </summary>
        const string Script = @"desc:$NAME (Suno to Ableton)
// Plays the sounds of this part. Made by Suno to Ableton. Keep the files beside it.
$SLIDER
in_pin:none
out_pin:Left
out_pin:Right
options:maxmem=$MEMORY

@init
ext_noinit = 1; // the sounds stay loaded when playback starts
VOICES = 128; QUEUE = 4096; ZONES = 16384; MAXZONES = 8192; TEMP = 131072; SOUNDS = 262144;
SIDE = 33554432; // 2^25
HALF = 8388608;  // 2^23
have = -1; count = 0; waiting = 0; next = 0; now = 0; top = 0;
memset(0, 0, VOICES * 9);

function load(n) local(h, i, k, got, to, left, ch, rate) (
  count = 0; top = 0;
  memset(0, 0, VOICES * 9);
  sprintf(#file, ""$FILE %d.txt"", n + 1);
  h = file_open(#file);
  h >= 0 ? (
    file_text(h);
    while (count < MAXZONES && file_avail(h) > 0) (
      i = 0;
      loop(10, file_var(h, ZONES[count * 10 + i]); i += 1;);
      count += 1;
    );
    file_close(h);
    // A last line break can read as one more, empty, line.
    while (count > 0 && ZONES[(count - 1) * 10 + 8] < 1) ( count -= 1; );
  );
  sprintf(#file, ""$FILE %d.wav"", n + 1);
  h = file_open(#file);
  h >= 0 ? (
    file_riff(h, ch, rate);
    ch == 2 ? (
      to = SOUNDS;
      left = file_avail(h);
      while (left > 1) (
        got = file_mem(h, TEMP, min(left, 65536));
        got < 2 ? left = 0 : (
          i = TEMP; k = floor(got / 2);
          loop(k,
            to[0] = floor((i[0] + 1) * HALF + 0.5) + floor((i[1] + 1) * HALF + 0.5) * SIDE;
            to += 1; i += 2;
          );
          left -= got;
        );
      );
    );
    file_close(h);
  );
  have = n;
);

function left_of(v) ( (v - floor(v / SIDE) * SIDE) / HALF - 1; );
function right_of(v) ( floor(v / SIDE) / HALF - 1; );

// A voice: 0 on, 1 position, 2 step, 3 frames, 4 gain, 5 key, 6 hit, 7 fade, 8 where its sound starts
function start(key, vel) local(z, v, k, best, far) (
  z = ZONES;
  loop(count,
    key >= z[0] && key <= z[1] && vel >= z[2] && vel <= z[3] ? (
      // A free voice, or else the one that is furthest on.
      v = 0; best = 0; far = -1; k = 0;
      while (k < VOICES && far < 1000000000) (
        v[0] == 0 ? ( best = v; far = 1000000000; ) : v[1] > far ? ( best = v; far = v[1]; );
        v += 9; k += 1;
      );
      best[0] = 1; best[1] = 0;
      best[2] = (z[5] ? 1 : 2 ^ ((key - z[4]) / 12)) * z[9] / srate;
      best[3] = z[8]; best[4] = z[6]; best[5] = key; best[6] = z[5]; best[7] = 1; best[8] = SOUNDS + z[7];
      top = max(top, best / 9 + 1);
    );
    z += 10;
  );
);

function stop(key) local(v) (
  v = 0;
  loop(top, v[0] == 1 && v[6] == 0 && (key < 0 || v[5] == key) ? v[0] = 2; v += 9;);
);

function quiet() local(v) (
  v = 0;
  loop(top, v[0] ? v[0] = 2; v += 9;);
);

function event(e) local(kind) (
  kind = e[1] & 240;
  kind == 144 && e[3] > 0 ? start(e[2], e[3]) :
  kind == 128 || kind == 144 ? stop(e[2]) :
  kind == 176 && (e[2] == 120 || e[2] == 123) ? quiet();
);

@slider
have != slider1 ? load(slider1);

@block
have != slider1 ? load(slider1); // for a part with one sound, which has no slider
while (next < waiting) ( event(QUEUE + next * 4); next += 1; );
waiting = 0; next = 0; now = 0;
while (waiting < 2000 && midirecv(offset, m1, m2, m3)) (
  q = QUEUE + waiting * 4;
  q[0] = offset; q[1] = m1; q[2] = m2; q[3] = m3;
  waiting += 1;
);
fall = 1 / (0.01 * srate);

@sample
while (next < waiting && QUEUE[next * 4] <= now) ( event(QUEUE + next * 4); next += 1; );
now += 1;
L = 0; R = 0; v = 0;
loop(top,
  v[0] ? (
    p = v[1];
    p >= v[3] ? v[0] = 0 : (
      i = floor(p); f = p - i; s = v[8] + i;
      b = s[0]; bl = left_of(b); br = right_of(b);
      f > 0 ? (
        // Between two samples: a curve through the four around it.
        i + 1 < v[3] ? ( cl = left_of(s[1]); cr = right_of(s[1]); ) : ( cl = 0; cr = 0; );
        i + 2 < v[3] ? ( dl = left_of(s[2]); dr = right_of(s[2]); ) : ( dl = 0; dr = 0; );
        i > 0 ? ( al = left_of(s[-1]); ar = right_of(s[-1]); ) : ( al = bl; ar = br; );
        bl += 0.5 * f * (cl - al + f * (2 * al - 5 * bl + 4 * cl - dl + f * (3 * (bl - cl) + dl - al)));
        br += 0.5 * f * (cr - ar + f * (2 * ar - 5 * br + 4 * cr - dr + f * (3 * (br - cr) + dr - ar)));
      );
      g = v[4] * v[7];
      L += bl * g; R += br * g;
      v[1] = p + v[2];
      v[0] == 2 ? ( v[7] -= fall; v[7] <= 0 ? v[0] = 0; );
    );
  );
  v += 9;
);
while (top > 0 && ((top - 1) * 9)[0] == 0) ( top -= 1; );
spl0 += L; spl1 += R;
";

        /// <summary>Colours for the tracks, by the start of their names.</summary>
        static int Color(string name)
        {
            string[] names = { "Lead", "Backing", "Vocal", "Drums", "Percussion", "Bass", "Guitar", "Key", "Piano", "Strings", "Synth", "FX", "Brass", "Woodwinds" };
            int[] colors = { 0xE0607E, 0xC77DBB, 0xE0607E, 0xE8923A, 0xD9B43C, 0x5B8DEF, 0x7DBB57, 0x45B5AA, 0x45B5AA, 0x9A7BE0, 0x4FA3D9, 0x8A97A8, 0xC98B5A, 0x6FAF8E };
            int i = Array.FindIndex(names, n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)), c = i < 0 ? 0x8A97A8 : colors[i];
            return 0x1000000 | (c & 0xFF) << 16 | c & 0xFF00 | c >> 16; // REAPER on Windows keeps blue first
        }

        /// <param name="tempo">From which beat, and seconds per beat.</param>
        /// <param name="fade">The seconds in which the song fades out, or null.</param>
        public static void WriteProject(string path, List<Track> tracks, List<KeyValuePair<double, double>> tempo, int numerator, int denominator, Func<double, double> secondsAt, List<KeyValuePair<string, double>> markers, double[] fade, int rate)
        {
            const double Master = 0.5; // Suno's stems add up to more than full volume
            Func<double, double> speed = seconds => 60 / seconds * denominator / 4; // REAPER counts in the lower number of the time signature
            var o = new List<string>
            {
                "<REAPER_PROJECT 0.1 \"7.0\" 0",
                "  SAMPLERATE " + rate + " 1 0",
                "  TEMPO " + Num(speed(tempo[0].Value)) + " " + numerator + " " + denominator,
                "  PLAYRATE 1 0 0.25 4",
                "  RENDER_FILE \"\"", // a folder: none means beside the project
                "  RENDER_PATTERN " + Quoted(Path.GetFileNameWithoutExtension(path).Replace("$", "") + " - from REAPER"),
                "  RENDER_FMT 0 2 " + rate,
                "  RENDER_RANGE 1 0 0 0 1000",
                "  <RENDER_CFG",
                "    ZXZhdxgAAA==",
                "  >",
                "  MASTER_VOLUME " + Num(Master) + " 0 -1 -1 1",
                "  <TEMPOENVEX",
                "    ACT 1 -1",
                "    VIS 1 0 1",
                "    LANEHEIGHT 0 0",
                "    ARM 0",
                "    DEFSHAPE 1 -1 -1",
            };
            for (int i = 0; i < tempo.Count; i++) o.Add("    PT " + Num(secondsAt(tempo[i].Key)) + " " + Num(speed(tempo[i].Value)) + " 1" + (i == 0 ? " " + (65536 * denominator + numerator) + " 0 1" : ""));
            o.Add("  >");
            for (int i = 0; i < markers.Count; i++) o.Add("  MARKER " + (i + 1) + " " + Num(secondsAt(markers[i].Value)) + " " + Quoted(markers[i].Key) + " 0");
            if (fade != null)
            {
                o.AddRange(new[] { "  <MASTERVOLENV2", "    ACT 1 -1", "    VIS 1 1 1", "    LANEHEIGHT 0 0", "    ARM 0", "    DEFSHAPE 0 -1 -1", "    VOLTYPE 1", "    PT 0 1 0" });
                double[] shape = { 1, 0.86, 0.72, 0.58, 0.44, 0.31, 0.19, 0.08, 0 };
                for (int i = 0; i < shape.Length; i++) o.Add("    PT " + Num(fade[0] + (fade[1] - fade[0]) * i / (shape.Length - 1)) + " " + Num(shape[i]) + " 0");
                o.Add("  >");
            }
            foreach (Track t in tracks)
            {
                o.Add("  <TRACK");
                o.Add("    NAME " + Quoted(t.Name));
                o.Add("    PEAKCOL " + Color(t.Name));
                o.Add("    VOLPAN 1 0 -1 -1 1");
                o.Add("    NCHAN 2");
                if (t.Choices.Count > 0)
                {
                    o.AddRange(new[]
                    {
                        "    <FXCHAIN", "      SHOW 0", "      LASTSEL 0", "      DOCKED 0", "      BYPASS 0 0 0",
                        "      <JS " + Quoted("<Project>/" + SunoExport.Clean(t.Name) + ".jsfx") + " \"\"",
                        "        0" + string.Concat(Enumerable.Repeat(" -", 63)),
                        "      >", "      WAK 0 0", "    >",
                    });
                }
                o.Add("    <ITEM");
                o.Add("      POSITION 0");
                double beats = t.Notes == null ? 0 : Math.Ceiling(t.Notes.Max(n => n.Beat + n.Length));
                o.Add("      LENGTH " + Num(t.Notes == null ? t.Seconds : secondsAt(beats)));
                o.Add("      LOOP 0");
                o.Add("      NAME " + Quoted(t.Name));
                if (t.Notes == null) o.AddRange(new[] { "      <SOURCE WAVE", "        FILE " + Quoted(t.File) , "      >" });
                else
                {
                    o.Add("      <SOURCE MIDI");
                    o.Add("        HASDATA 1 960 QN");
                    const int quarter = 960; // ticks in a beat
                    var events = new List<long[]>();
                    foreach (Note n in t.Notes)
                    {
                        long on = (long)Math.Round(n.Beat * quarter), off = Math.Max(on + 1, (long)Math.Round((n.Beat + n.Length) * quarter));
                        events.Add(new long[] { on, 0x90, n.Key, n.Velocity });
                        events.Add(new long[] { off, 0x80, n.Key, 0 });
                    }
                    long last = 0;
                    foreach (long[] e in events.OrderBy(e => e[0]).ThenBy(e => e[1])) // a note that ends where the next one starts has to end first
                    {
                        o.Add("        E " + (e[0] - last) + " " + e[1].ToString("x2") + " " + e[2].ToString("x2") + " " + e[3].ToString("x2"));
                        last = e[0];
                    }
                    o.Add("        E " + Math.Max(0, (long)Math.Round(beats * quarter) - last) + " b0 7b 00");
                    o.Add("      >");
                }
                o.Add("    >");
                o.Add("  >");
            }
            o.Add(">");
            File.WriteAllText(path, string.Join("\r\n", o) + "\r\n", new UTF8Encoding(false));
        }
    }
}
