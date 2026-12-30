using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace SunoToAbleton
{
    /// <summary>
    /// Chooses an instrument for a MIDI part, out of what comes with the user's own copy of Live.
    /// Nothing of Ableton's travels with this app.
    /// </summary>
    class Sound
    {
        public string Label;
        public string Rack;     // name of a track in Live's "Quick Start Song" template whose rack to use
        public int Choice;      // which sound on that rack's first knob, from 1
        public string Preset;   // or a preset, inside Core Library/Devices/Instruments

        /// <summary>Cuts from the song to put first on the rack, or drum kits of pad number and samples.</summary>
        public List<Zone> Zones;
        /// <summary>Single notes from the user's packs to go after those, one to a turn of the knob.</summary>
        public List<List<Zone>> Swaps = new List<List<Zone>>();
        /// <summary>The highest note of the part. Any above it are not music: they only trigger cuts.</summary>
        public int HighestKey = 127;
        /// <summary>Whether to add one of Live's own sounds after those.</summary>
        public bool Spare = true;
        public List<Dictionary<int, List<Zone>>> Kits;
        /// <summary>The drum pads that hold the song's cuts. Only the song's own positions of the knob play them.</summary>
        public List<int> SongPads = new List<int>();

        static Sound FromRack(string label, string rack, int choice) { return new Sound { Label = label, Rack = rack, Choice = choice }; }
        static Sound FromPreset(string label, string path) { return new Sound { Label = label, Preset = path }; }

        /// <summary>Suno's MIDI names a likely instrument for each track. Go by that first, then by the stem's name.</summary>
        public static Sound For(string part, string instrument)
        {
            return Match(instrument) ?? Match(part) ?? FromRack("electric piano", "Keys", 2);
        }

        static Sound Match(string name)
        {
            Func<string, bool> has = words => Regex.IsMatch(name ?? "", words, RegexOptions.IgnoreCase);
            if (has("drum|percussion")) return FromRack("drum kit", "Drums", 2);
            if (has("synth bass")) return FromRack("sub bass", "Bass", 3);
            if (has("bass")) return FromRack("electric bass", "Bass", 2);
            if (has("guitar|banjo|sitar")) return FromPreset("clean guitar", "Tension/Guitar & Plucked/Clean Basic Guitar.adv");
            if (has("organ|accordion")) return FromRack("organ", "Keys", 1);
            if (has("electric piano|clav")) return FromRack("electric piano", "Keys", 2);
            if (has("piano|key|harpsichord")) return FromRack("grand piano", "Keys", 3);
            if (has("pad|voice|vocal|choir|fx")) return FromPreset("soft pad", "Wavetable/Synth Pad/Simple Pad.adv");
            if (has("string|violin|viola|cello")) return FromPreset("strings", "Tension/Strings/Ensemble Strings.adv");
            if (has("brass|trumpet|trombone|horn|tuba|sax")) return FromPreset("brass", "Operator/Brass/Plain & Simple Brass.adv");
            if (has("flute|wind|pipe|clarinet|oboe|bassoon|piccolo|recorder|whistle")) return FromPreset("flute", "Operator/Winds/Flute Basic.adv");
            if (has("marimba|vibraphone|xylophone|glocken|celesta|music box|bell|kalimba")) return FromPreset("marimba", "Collision/Mallets/Marimba Classic.adv");
            if (has("lead|synth|saw|square")) return FromPreset("synth lead", "Wavetable/Synth Lead/Bright SAW Lead.adv");
            return null;
        }

        /// <summary>The device inside a preset file, or null when it isn't there or belongs to another version of Live.</summary>
        public static XmlElement LoadPreset(string file, string version)
        {
            if (!File.Exists(file)) return null;
            var preset = new XmlDocument();
            using (var z = new GZipStream(File.OpenRead(file), CompressionMode.Decompress)) preset.Load(z);
            if (preset.DocumentElement.GetAttribute("MinorVersion") != version) return null;
            return preset.DocumentElement.ChildNodes.OfType<XmlElement>().FirstOrDefault();
        }
    }
}
