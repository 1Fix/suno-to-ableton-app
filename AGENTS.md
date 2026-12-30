# For AI assistants

Read `README.md` first. It says what the app is, how to download it and how to use each part.

## Helping someone use the app

- They need only `download/Suno to Ableton.exe`, on Windows 10 or 11. They don't need to build anything or install .NET or Python.
- Ask which music program they have, and whether they already downloaded the stems from Suno. Then go one step at a time.
- The person signs in to Suno themselves, on Suno's own page. Never ask for a password.
- Making a song, splitting a song into stems and some downloads cost Suno credits. The app shows the price and asks first. Leave that yes to the person.
- `What was built.txt`, in the project that the app makes, says what became of each part. Ask for it when a result isn't right.
- On a Mac or without the app, `web/Suno prompt writer.html` opens in any browser and writes the prompts.

## Changing the app

- C# 7.3. One project builds the Windows app (net48) and a command-line version for the tests (net8.0): `dotnet build -c Release`.
- `src/options.txt`: the words of the prompt writer: genres, families, feelings, voices, extras. Most wishes for prompts only need a change here.
- `src/Prompt.cs` writes the prompt, and `web/page.html` does the same in a browser. Change both together, then run `python web/make.py`.
- `src/Window.cs`: the window. `src/Suno.cs`: the connection to Suno. `src/Converter.cs`: from stems and MIDI to a project.
  `src/Als.cs`, `src/Reaper.cs` and `src/Daw.cs` write the projects for Ableton, REAPER and the others.
- After a change in the wording, run `dotnet bin/Release/net8.0/SunoToAbleton.dll --cli --prompt check`. It must print nothing.
- The tests are in `test/test.py`. They need a template from Live 12, see Building in the README. They use a stand-in for Suno, so they cost nothing.
- Use plain words in everything the user sees, and ask before anything that costs credits.
- The licence is the GNU GPL, version 3 or later. Keep `LICENSE` and `THIRD-PARTY.txt`, and don't add code under a licence that doesn't fit it.
- Don't put Ableton's own files, sample packs, songs or sign-in details in the repository.
