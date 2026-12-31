# Suno to Ableton

A small Windows app for making better music with [Suno](https://suno.com), in two ways:

1. **Before the song: better-sounding music from Suno.** Pick a genre, feeling, key and voice, and the app writes a detailed prompt and sends it to Suno for you.
2. **After the song: a real music project you can edit.** The vocals stay as audio, and the drums, bass, synths and other parts become MIDI notes that play
   sounds cut out of the song itself. Then it masters the result.

## What it can do

- **Get better-sounding songs out of Suno.** A few words give Suno a lot to guess. The app instead describes the drums, bass, harmony, effects, mix and
  each section of the song, lists what to leave out, and sets Suno's sliders to suit the genre. There are over 40 genres, from Chicago house to ragga jungle,
  and you can add your own. It warns you when too many options may drown the genre.
- **Send it to Suno from the app.** Choose the model and the workspace, and Suno makes two versions to listen to. It always shows the cost and asks before it spends credits.
- **Make a cover or remix.** Find one of your songs, one you liked or one from a link, and have Suno remake it in any of the genres.
- **Build a project from a Suno song.** It finds the tempo, key and first beat, lines everything up and rebuilds each part. You get a
  ready project for Ableton Live 12 or REAPER, or a folder with audio, MIDI and instruments for Logic Pro and other programs.
- **Swap the sounds.** Turn a knob to change the song's own drums and instruments for ones from your own sample packs, picked to sound close.
- **Get songs straight from Suno.** Sign in on Suno's own page, pick a song, and it downloads the stems and MIDI and builds the project.
- **Master the song.** Make a loud, finished WAV from the Ableton project or from any WAV.

The prompt writer is also a [small web page](web/) that works on a phone.

![The prompt writer, with the choices on the left and the text for Suno on the right](pictures/prompt.png)

![The genre list, in coloured groups with a search box](pictures/genres.png)

**What you need:** Windows 10 or 11, and a Suno account. For the project you need Ableton Live 12 or another music program. The prompt writer needs
neither.

**This is a home-made app. It isn't made by, connected to or approved by Suno or Ableton.** Their names belong to them, and are used here only to say what the app works with.

## Getting it

1. Download [`Suno to Ableton.exe`](download/Suno%20to%20Ableton.exe): open that link and press the download button. It's in the `download` folder, which always has the newest version.
2. Put it in a folder of your own and double-click it. It is one file for Windows 10 or 11, with nothing to install.
3. If Windows says that it doesn't know the app, that's because the app isn't signed. If you trust where you got it, choose "More info" and then "Run anyway".

To update, download it again and replace the old file. Your settings and your own choices are kept. The version is shown at the top right of the window.

### Asking your own AI for help

Give your AI this page: paste its text into the chat, or connect the AI to GitHub so that it can read the repository. Then ask, for example:

> This is an app I want to use. Read the page and walk me through it one step at a time. I have Ableton Live 12, and I'm on Windows 11.

An AI that works with code can also change the app for you, in your own copy. `AGENTS.md` tells it how.

## Suggestions and your own version

- **Suggest something or report a problem:** open the **Issues** tab and press **New issue**.
- **Make your own version:** press **Fork** at the top. That gives you a copy that you can change as you like. This one stays as it is.
- **Offer a change:** change your copy and open a pull request. The owner decides what goes in.

## Using it

1. In Suno, download the stems (WAV if your plan has it) and, if you want notes, the MIDI.
2. Open `Suno to Ableton.exe` and drop the folder, zip or files on the window.
3. Watch it work through the steps. **Stop** gives up and clears away what was made so far.
4. Press **Open in Ableton**. The list shows what became of each part.

The options on the right are remembered:

- **Steady drums** gives the kit's hits an even strength. A stretch that is much softer than the rest of the song stays soft.
- **Fade out at the end** turns the main track down over the last 8 bars.
- **Leave out faint noise** skips stems that are only background noise, and the spare copy of Suno's drums. They stay in
  the Suno original set.
- **My sounds** is a folder with your own sample packs, for the drum kits and swaps.

The set also gets the song's key, and markers in the Arrangement where parts come in or stop.

The project is saved next to what you dropped in. Your Suno files are never changed, and an existing project is
never overwritten. It holds two Live Sets:

The sets carry the same number as their folder, as in `Song 2.als`.

- **Song.als**: the rebuild. Vocals stay as audio. Any other part does only when no notes fit it, and the report says why.
- **Song - Suno original.als**: Suno's own stems, to compare against.

The first knob on each instrument swaps the song's own sounds for others. The drums start on a clean kit of single hits,
because Suno's drum stem has hiss and bits of other instruments in it. One step on is the song's own drums. The kits are made from
your own sample packs, if you picked a folder with **My sounds**, or else a few of Live's. Each other
instrument has up to three single notes from your packs. The app plays the part with each one, picks the octave and tone
that come closest to the stem, and leaves out any that don't come close. Without a sounds folder there is one of Live's as a spare. The single hits
it uses are copied into the project. To pick the drums, the app plays each of your samples
in the song's own beat, in the parts where that drum plays most, and compares it with Suno's drum stem. The first kit has the closest
of each drum, and each kit after it is a little further off. Loops, fills and effects are skipped, going by their names and lengths.

## Getting a song from Suno

**Get from Suno** lists your own songs. The first time, your browser opens Suno's page, where you sign in and allow the app; the app
never sees your password. Pick a song and press **Get and build**: it downloads the stems, their MIDI and the full song to
`Music\Suno to Ableton\<song>\Suno files`, then builds the project next to them. A song that you fetch again only gets what is missing.

If a song costs a download, or has no stems yet and splitting it costs credits, the app shows the price and what you have left, and
waits for your yes. Suno says the MIDI of stems is free; the app checks that on the first part and asks before the rest if it isn't.
A split that was paid for is written down, so a second try never pays again. It uses Suno's official connection for assistants and apps (`https://api.suno.com/mcp`, in beta), one song at a time.
The sign-in is kept in `%APPDATA%\Suno to Ableton`, locked to your Windows account. **Sign out** removes it.

## Writing a Suno prompt

**Write a Suno prompt** fills in Suno's boxes from a few choices: genre, tempo, key, feeling, voice, length and extras, with room for your own
words and lyrics. One set of choices fills both Lyrics and Style, so they always agree, and nothing the prompt asks for ends up in Exclude.
Each box has a **Copy** button and can be edited. A box you edited stays as it is when you change a choice, until you press its **Rewrite** button. **Save** keeps the prompt in `Documents\Suno prompts` on this PC only, and **Open saved**
brings it back with its choices. The wording is in `src/options.txt`.

**Make me feel** changes the wording to fit the feeling and picks a key that suits it. The Key list shows the best ones first, with a word on why.

**Binaural** adds pulses between the ears, in versions from dark to uplifting. They are directions for Suno, which makes something in that spirit rather than exact frequencies.

**Arrangement** picks the genre's usual sections, a song with a chorus that comes back, or a DJ mix with a long intro and outro. In a song with a
chorus, the second block of words is the chorus, unless the blocks say what they are ("Chorus:", "Verse 1:", "Bridge:").

The house styles (1988 to 1997), the rave and club styles (1990 to 2002), the jungle styles (1993 to 1995) and Proto-trance also describe their drums, bass, harmony, effects and energy. When a voice sings and **Words to sing** is empty, it
gets a short verse and hook that come with the style; your own words replace them. The diva voices bring their own words, for any genre. The extra **Timings and mix notes** adds a start and end time to each section and
notes for the mix. Suno may not keep to those.

"No ..." or "without ..." in Anything else goes to Exclude, not into the prompt itself.

**+ Add your own**, at the end of the Genre, Make me feel, Voice, Extras and Binaural lists, adds a choice of your own from a few words, and changes or removes
the ones you added. They are kept in `%APPDATA%\Suno to Ableton\my choices.txt`, so a new version of the app doesn't lose them.

When extras, binaural, arrangement, vocal chops and a feeling or key that the genre wasn't written for add up to three or more, a line warns that the genre may get lost.

The **Genre** list has a card for each family of styles, each in its own colour, and a box to search them. The families are in `src/options.txt` too: a genre says which one it's in with `group=`.

**Workspace** picks the Suno workspace that songs you send go into. It has a box to search the list, and remembers the last choice.

**Suno model** picks v6.1, which follows the prompt best, or v6.1-wild, which varies more. Max after the name turns on Suno's Max Mode, which costs more credits.

**Weirdness**, **Style Influence** and **Audio Influence** are sliders under the text. A genre sets the first two to suit itself, and you can drag them anywhere after that. A double-click goes back
to the genre's own. Audio Influence is how close a cover stays to its song: low takes more freedom, high stays near the original. It starts at 50%, and works only for covers.

**Send to Suno** has Suno make the song, two versions at a time, after showing the usual cost and your balance and waiting for your yes. The
finished versions appear in the song list, to **Listen** to or to **Get and build**. Suno takes 6 minutes at most this way.

### Covers and remixes

**Choose a song** under Cover or remix finds the song to remake. Type part of its title or style, or paste a Suno link. The list has your own songs first, then ones by others that you liked.
**Cover** in Get from Suno does the same for the song you picked there. Then pick the genre, feeling, voice and the rest as for a new song, and press **Send to Suno**.

Suno sings a song's words only when they are sent along, so the app puts them in **Words to sing**, unless you typed your own. Pick a voice to have them sung. The length is set to the song's own, rounded up, 3 to 6 minutes.
Whoever made a song can turn remixes off, and then Suno refuses. It also refuses words that it takes for copyrighted lyrics. The app then shows which words were sent, and
you can change them, press **Make it instrumental**, or press **Open it in Suno** to make the cover on Suno's own site with the texts from the prompt screen. To go back to a new song, choose **No cover**.

### Longer songs

Suno makes 6 minutes at most in one go, and often less than asked. **Longer**, under the song list, takes a song further: type the length you want, such as 6:13. Suno carries on from shortly before the
ending, in two versions, and joins each to the song. For a cover it suggests the original's length. Each go costs about as much as a new song, and the app asks first. Your song itself stays as it is.

## The prompt writer in a browser

`web/Suno prompt writer.html` is the prompt writer as one small web page, for a phone or a PC without the app. It has the same choices and
writes the same text, with **Copy** buttons. On claude.ai it also has **Send to Suno**, which uses the viewer's own Suno connection in Claude and
asks first, but it has no covers or sliders; a copy opened from a file can't reach Suno. Prompts and your own choices stay in that browser. After a change to
`web/page.html` or `src/options.txt`, run `python web/make.py` to make it again. A test checks that the page and the app agree.

## Mastering

**Master** plays the song as it was last saved in Ableton, with your edits, and saves a finished `<song> - master.wav` next to it.
Drop an `.als` file on the window to master any other song. It moves the tone part of the way to Suno's version, sets the
loudness to -10 LUFS and keeps every peak under -1 dB. It plays everything this app puts in a set: audio, samples in racks,
faders, pans, mutes, groups, delays and volume automation. Effects and instruments added in Live can't be played without Live. The list says so when something had to be left out.
To have those in the master too, export the song from Live as a WAV and press **Master a WAV**.

## Logic Pro and other programs

**Make it for** on the right picks where the song goes. Logic Pro and "Any other program" get a folder instead of a Live Set, and need no Ableton:

- **Audio**: every part as a WAV that starts at bar 1. Nothing is stretched. Where the tempo changes, the tempo track does.
- **Song.mid**: the tempo, the notes, the key and the markers.
- **Instruments**: an SFZ file for each part, which plays the notes with the song's own sounds, and more for your own sounds.
  They open in a free player such as sforzando, on Windows and Mac.
- **Song.dawproject** ("Any other program" only): the audio, notes, tempo and markers in one file, for Cubase 14, Studio One 6.5,
  Bitwig Studio 5.0.9 and later.
- **How to open it.txt**: the steps.

**REAPER** gets a project that opens with a double-click: the vocals as audio, and every other part as MIDI with a small
sampler that plays the song's own sounds. The Sound list on it (press FX) picks another one. The samplers are JSFX text
plug-ins in the project's Effects folder, so nothing has to be installed. Tested by rendering in REAPER 7.54.

The fade out is for Ableton and REAPER, and mastering a set only for Ableton. Master other songs with **Master a WAV**. The command line has `--for ableton|logic|reaper|any`.
The DAWproject file is checked against the format's own schema, but has not been opened in those programs yet.

## What it does that dragging files in does not

- **Rebuilds each part from its own sound.** The MIDI says where every hit and note is, and every note plays its own cut
  of the stem. Velocity picks the cut. A key with more than 126 notes puts the rest on keys above the music, which only the
  song's own sound answers to. Drums that hit together share one cut, on pads that the music doesn't use. The result is
  then compared with the stem, and a part with gaps or stray noises stays as audio.
- **Finds missing notes by listening.** When Suno gave no MIDI for a part, or MIDI that doesn't fit, the hits in the stem
  become the notes. They play the song's own sound, but the keys they are on may be wrong.
- The clean kit's kicks and toms are as loud as the song's below 150 Hz, and a kick that hums on longer than the
  song's is shortened, so that it doesn't boom under the bass.
  Tracks play 3 dB down to keep their meters out of the red. Each kit sound has a copy
  for six strengths, because Live's own link from velocity to volume can play a hit louder than its sample.
- **Plays one backbeat.** Suno writes some claps as a snare, or as both at once. The kits use one sound for them,
  and leave out a drum that the song plays only once or twice. Their hits sit exactly on the 1/16 grid.
- **Silences faint stems.** Suno's Other, Percussion and Brass stems are often just hiss and bits of the other parts. A stem that
  stays audio plays only where it comes within 16 dB of the rest of the song. If that is nowhere, it is left out.
- **Keeps your own sounds in range.** A sound from a pack is never played more than 12 semitones above or 17 below its own
  pitch, its volume is set so that the loudest moment of the song doesn't overload, and overdriven sounds are left out.
- **Lines up audio and MIDI.** Suno's audio can start before beat 1 while its MIDI starts on it. On the test song
  the gap was 0.15 seconds. The app measures it by sliding the MIDI over the stems.
- **Reads the tempo** from the MIDI, then from the "(133BPM)" in Suno's names, then by listening. If all three fail it asks.
  MIDI straight from Suno has no tempo in it, so its notes only say at what second they play. The beat then comes from
  the drums. A song whose tempo changes on the way is tied to the grid by its kicks.
- **Tidies the MIDI.** Suno splits one instrument over many short tracks. They are joined back together.
- **Leaves out silent stems**, and prefers WAV when a stem is there as both WAV and MP3.

`What was built.txt` in the project says what was found, used and left out.

## Limits

- Notes that start together can't be cut apart, so one note, the lowest, plays the whole chord.
- Cuts are only as long as the notes they came from. A note drawn longer than its cut stops early.
- For an Ableton project it needs Live 12 installed: templates and presets inside Live are the starting point, so nothing of Ableton's is shipped here.
- Without a tempo from Suno it finds the beat, and judges the first of the bar by where parts come in and stop. That can be wrong.
- WAV and MP3 only. MP3s are turned into WAVs, so projects are large.
- Warp mode is Beats for drums and Tones for the rest, meant to leave the sound alone at the original tempo.
  If you change the tempo, try Complex Pro on the vocals.

## If something goes wrong

| What you see | What to do |
|---|---|
| "Can't work out the tempo" | Type the song's BPM in the Tempo box on the right and start again. |
| "No Suno stems" | Drop the folder or zip that Suno gave you for the stems, not only the finished song. |
| A part stayed as audio | The app had no notes that fit it. `What was built.txt` in the project says why. |
| Suno wants you to sign in again | Finish on Suno's page in the browser. The app carries on by itself. |
| Not enough credits, or your plan doesn't include it | Download the stems on suno.com yourself, or use the Copy buttons for a prompt. |
| Ableton won't open the project | It needs Live 12. For an older version, pick "Any other program" under **Make it for**. |

## Building

Needs the .NET SDK (8 or later), on Windows or Linux:

    dotnet build -c Release

The app is `bin/Release/net48/SunoToAbleton.exe`, one file with everything inside. `python3 test/test.py` checks the
converter against made-up songs. Give it a template from a Live 12 install as
`LIVE_SET=path`: `Resources/Core Library/Templates/Quick Start Song.als`, or `Resources/Builtin/Templates/DefaultLiveSet.als`
for the case without instruments, where each stem stays as audio with its MIDI beside it.

MP3 decoding is [NLayer](https://github.com/naudio/NLayer) (MIT licence, see [`THIRD-PARTY.txt`](THIRD-PARTY.txt)).

## Mastering an export

`python mastering/master.py EXPORT.wav REFERENCE.wav MASTER.wav [LUFS]` needs only numpy. It removes rumble, moves the tone half of the way to the
reference (at most 3 dB), and limits to -1 dBTP. Use `-` for no reference. The default loudness is -10 LUFS.

## Licence

Copyright (C) 2026 1Fix. This program is free software: you can use, share and change it under the
[GNU General Public License](LICENSE), version 3 or any later version. If you share your own version, you have to share its code under the same licence.
It comes without any warranty. The music you make with it is yours as far as this licence goes; Suno has its own terms.
