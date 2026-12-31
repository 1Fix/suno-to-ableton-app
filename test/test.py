"""Builds small made-up Suno exports with a known answer and checks what the converter makes of them."""
import base64, gzip, hashlib, http.server, json, math, os, random, re, shutil, struct, subprocess, sys, tempfile, threading, unittest, urllib.parse, urllib.request, wave, zipfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
APP = os.path.join(HERE, "..", "bin", "Release", "net8.0", "SunoToAbleton.dll")
LIVE_SET = os.environ.get("LIVE_SET")
RATE = 16000


def song(beats, seed=1):
    """Drum hits, as beats, with gaps so that only one alignment fits."""
    r = random.Random(seed)
    return [b / 4 for b in range(16, beats * 4) if (b // 32) % 3 != 1 and (b % 4 == 0 or r.random() < 0.3)]


def write_wav(path, seconds, length, level=0.8):
    data = [0] * int(length * RATE)
    for s in seconds:
        for i in range(400):
            k = int(s * RATE) + i
            if k < len(data):
                data[k] = int(32767 * level * (1 - i / 400) * (1 if i % 8 < 4 else -1))
    with wave.open(path, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
        w.writeframes(struct.pack("<%dh" % len(data), *data))


def tone(key, seconds, level=0.6):
    """A plucked note with a few overtones."""
    f = 440 * 2 ** ((key - 69) / 12)
    n = int(seconds * RATE)
    return [level * (1 - i / n) * sum(math.sin(2 * math.pi * f * h * i / RATE) / h for h in range(1, 5)) / 2 for i in range(n)]


def write_samples(path, data):
    with wave.open(path, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
        w.writeframes(struct.pack("<%dh" % len(data), *(int(32767 * max(-1, min(1, v))) for v in data)))


def var(v):
    out = [v & 127]
    while v > 127:
        v >>= 7
        out.insert(0, v & 127 | 128)
    return bytes(out)


def write_midi(path, beats, tempos, notes=()):
    """Drum hits on beats, or notes as (beat, length, key)."""
    events = [(int(b * 480), b"\x99\x24\x64") for b in beats] + [(int(b * 480) + 60, b"\x89\x24\x00") for b in beats]
    events += [(int(b * 480), bytes([0x90, k, 100])) for b, _, k in notes] + [(int((b + n) * 480) - 1, bytes([0x80, k, 0])) for b, n, k in notes]
    events += [(int(b * 480), b"\xff\x51\x03" + struct.pack(">I", round(6e7 / bpm))[1:]) for b, bpm in tempos]
    data, last = b"", 0
    for t, e in sorted(events):
        data += var(t - last) + e
        last = t
    data += b"\x00\xff\x2f\x00"
    with open(path, "wb") as f:
        f.write(b"MThd" + struct.pack(">IHHH", 6, 0, 1, 480) + b"MTrk" + struct.pack(">I", len(data)) + data)


ELSE_ID = "0a1b2c3d-1111-2222-3333-444455556666"  # a song by someone else


class FakeSuno(http.server.BaseHTTPRequestHandler):
    """Stands in for Suno's sign-in and song library."""
    def log_message(self, *a): pass

    def give(self, body, code=200, kind="application/json", **headers):
        body = body if isinstance(body, bytes) else json.dumps(body).encode()
        self.send_response(code)
        for k, v in {"Content-Type": kind, "Content-Length": str(len(body)), "Connection": "close", **{k.replace("_", "-"): v for k, v in headers.items()}}.items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        s, u = self.server, urllib.parse.urlparse(self.path)
        if u.path == "/.well-known/oauth-protected-resource/mcp":
            return self.give({"authorization_servers": [s.url + "/oauth"]})
        if u.path == "/.well-known/oauth-authorization-server/oauth":
            return self.give({k + "_endpoint": s.url + "/oauth/" + k for k in ("authorization", "token", "registration")})
        if u.path == "/oauth/.well-known/oauth-authorization-server":
            return self.give({}, 404)
        if u.path == "/oauth/authorization":
            q = dict(urllib.parse.parse_qsl(u.query))
            assert q["redirect_uri"] == s.back and q["client_id"] == "app1" and q["code_challenge_method"] == "S256"
            s.challenge, s.scopes = q["code_challenge"], q["scope"].split()
            self.send_response(302)
            self.send_header("Location", s.back + "?code=c0de&state=" + q["state"])
            return self.end_headers()
        if u.path.startswith("/s/"):
            return self.give(b"", 307, Location="/song/%s?sh=abc" % ELSE_ID) if u.path == "/s/short" else self.give({}, 404)
        name = urllib.parse.unquote(u.path[7:])
        with open(os.path.join(s.src, name), "rb") as f:
            self.give(f.read(), kind="application/octet-stream")

    def do_POST(self):
        s, body = self.server, self.rfile.read(int(self.headers["Content-Length"]))
        if self.path == "/oauth/registration":
            s.back = json.loads(body)["redirect_uris"][0]
            return self.give({"client_id": "app1"}, 201)
        if self.path == "/oauth/token":
            q = dict(urllib.parse.parse_qsl(body.decode()))
            if q["grant_type"] == "authorization_code":
                assert q["code"] == "c0de" and base64.urlsafe_b64encode(hashlib.sha256(q["code_verifier"].encode()).digest()).decode().rstrip("=") == s.challenge
            else:
                assert q["refresh_token"] == "r1"
                s.log.append("refresh")
            s.tokens += 1
            return self.give({"access_token": "t%d" % s.tokens, "refresh_token": "r1"})
        if self.headers["Authorization"] != "Bearer t%d" % s.tokens or s.expire_after == s.asked:
            s.expire_after = -1
            return self.give({"error": "sign in"}, 401)
        m = json.loads(body)
        if m["method"] == "initialize":
            return self.give({"jsonrpc": "2.0", "id": m["id"], "result": {}}, Mcp_Session_Id="s1")
        assert self.headers["Mcp-Session-Id"] == "s1"
        if "id" not in m:
            return self.give(b"", 202)
        s.asked += 1
        if s.asked == s.drop:
            return  # the line goes dead
        a = m["params"]["arguments"]
        s.log.append((m["params"]["name"], a))
        name = m["params"]["name"]
        needs = {"account-usage": "profile:read", "library-list": "library:read", "library-search": "library:search", "audio-download": "download", "workspaces-list": "library:write", "library-liked": "library:read", "audio-create": "credits:spend", "audio-covers-create": "credits:spend", "audio-extensions-create": "credits:spend", "audio-midi": "credits:spend", "audio-stems-create": "credits:spend"}.get(name, "api:v0")
        if name == "audio-create" and s.lacks == "generate_music":
            needs = s.lacks if s.lacks not in s.scopes else needs
        answer = self.tool(name, a) if needs in s.scopes and (needs != s.lacks) else {"error": "this access token lacks the %s scope; sign in with Suno again to grant it" % needs if name == "workspaces-list" else "access token lacks a required scope: " + needs}
        text = json.dumps({"jsonrpc": "2.0", "id": m["id"], "result": {"content": [{"type": "text", "text": json.dumps(answer)}], "isError": "error" in answer and "id" not in answer}})
        self.give(("event: message\ndata: " + text + "\n\n").encode(), kind="text/event-stream")

    def tool(self, name, a):
        s = self.server
        song = lambda id, title, made="2026-11-05T18:17:34.951Z": {"id": id, "title": title, "status": "complete", "error": None, "created_at": made, "handle": "me", "metadata": {"duration": 65.9}}
        if name == "library-liked":
            return {"items": [song("full", "My Song"), {**song(ELSE_ID, "Night Drive"), "handle": "someone"}], "next_cursor": None}
        if name == "library-search" and "song" not in a["query"].lower():
            return {"items": [], "next_cursor": None}
        if name in ("library-list", "library-search"):
            whole, parts = [song("full", "My Song")], [song(p + take, "My Song (%s)" % p) for take in "12" for p in s.parts] if s.split else []
            return {"items": whole, "next_cursor": None} if a.get("cursor") else {"items": parts, "next_cursor": "more"}
        if name == "account-usage":
            return {"suno_account": {"credits_remaining": s.credits, "download_credits_remaining": 63}}
        if name == "audio-costs":
            return {"twelve_stem_split": {"default_cost": 50}, "midi_transcription": {"default_cost": 10}}
        if name == "audio-stems-create":
            s.credits -= 50
            return {"id": "g1", "status": "pending"}
        if name == "audio-stems-retrieve":
            if s.stuck:
                return {"id": "g1", "status": "error"} if s.stuck == "error" else {"gone": 1}
            s.split = s.titled
            return {"id": "g1", "status": "complete", "stems": [{"audio_id": p + str(take), "take": take, "name": p.lower()} for p in s.parts for take in (2, 1)]}
        if name == "audio-download":
            if not s.unlocked and not a.get("confirm"):
                return {"status": "requires_credit", "credits_remaining": 63}
            s.unlocked = True
            part = a["id"][:-1] if a["id"] != "full" else None
            return {"status": "ok", "url": s.url + "/files/" + ("Full.wav" if part is None else part + ".wav" if os.path.exists(os.path.join(s.src, part + ".wav")) else "Silent.wav")}
        if name == "workspaces-list":
            fit = [w for w in s.spaces if a.get("query", "").lower() in w["name"].lower()]
            return {"workspaces": fit[1:]} if a.get("cursor") else {"workspaces": fit[:1], "next_cursor": "more"}
        if name == "audio-extensions-create":
            s.credits -= 20
            return {"id": "part1", "clip_ids": ["part1", "part2"], "status": "queued"}
        if name == "audio-full-song":
            return {"id": "whole-" + a["id"], "status": "queued"}
        if name == "audio-covers-create" and s.closed:
            return {"error": "not remixable", "reason": "no_permission"}
        if name in ("audio-create", "audio-covers-create"):
            if a["idempotency_key"] not in s.keys:
                s.keys.add(a["idempotency_key"])
                s.credits -= 20
            return {"id": "new1", "clip_ids": ["new1", "new2"], "status": "queued"}
        if name == "audio-retrieve" and a["id"] in ("full", ELSE_ID):
            s_ = song(a["id"], "My Song" if a["id"] == "full" else "Night Drive")
            s_["metadata"]["lyrics"] = "[GLOBAL]\n[Deep [tech]\n\n[Verse]\nMade-up line\n[soft] Another one\n\n[Drop]\n[Loud,\nheavy]\n>>> ___\n\nSing it (hey)\n\n[End]"
            s_["metadata"].update({"style": "Some style", "model": "Remaster", "cover_audio_id": ELSE_ID} if a["id"] == "full" else {"duration": 372.6})
            return {**s_, "handle": "me" if a["id"] == "full" else "someone"}
        if name == "audio-retrieve":
            s.started.add(a["id"]) if a["id"] in s.waited else s.waited.add(a["id"])
            if a["id"] in s.started and s.refuse:
                return {"id": a["id"], "status": "error", "error": s.refuse if isinstance(s.refuse, str) else "Style is not allowed"}
            return {**song(a["id"], "T"), "status": "complete" if a["id"] in s.started else "streaming", "song_url": "https://suno.com/song/" + a["id"]}
        if name == "audio-midi":
            if a["id"] not in s.started:
                s.started.add(a["id"])
                return {"status": "processing"}
            s.credits -= s.midi_price
            part = a["id"][:-1]
            return {"status": "ok", "url": s.url + "/files/" + part + ".mid"} if os.path.exists(os.path.join(s.src, part + ".mid")) else {"status": "failed"}


class ConverterTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.src = os.path.join(self.tmp.name, "My Song")
        os.mkdir(self.src)

    def path(self, name):
        return os.path.join(self.src, name)

    def convert(self, *args, ok=True):
        r = subprocess.run(["dotnet", APP, "--cli", "--template", LIVE_SET, "--out", self.tmp.name, *(args or [self.src])],
                           capture_output=True, text=True)
        self.assertEqual(r.returncode == 0, ok, r.stdout + r.stderr)
        if not ok:
            return r.stderr
        self.report = r.stdout
        with gzip.open(r.stdout.strip().splitlines()[-1]) as f:
            self.set = ET.parse(f).getroot().find("LiveSet")
        self.folder = os.path.dirname(r.stdout.strip().splitlines()[-1])
        self.tracks = {t.find("Name/EffectiveName").get("Value"): t for t in self.set.find("Tracks") if t.tag != "ReturnTrack"}
        ids = [e.get("Id") for e in self.set.iter() if e.get("Id") and (e.tag == "Pointee" or e.tag.endswith("Target"))]
        self.assertEqual(len(ids), len(set(ids)), "two controls share a number, which Live refuses")
        for t in [*self.tracks.values(), *self.original().values()]:
            for clip in t.iter("AudioClip"):
                ties = [float(m.get("SecTime")) for m in clip.iter("WarpMarker")]
                self.assertGreaterEqual(ties[0], 0, "a marker before the recording starts")
                self.assertGreaterEqual(len(ties), 2)
                self.assertEqual(ties, sorted(set(ties)))

    def tempo(self):
        return float(self.set.find("MainTrack/DeviceChain/Mixer/Tempo/Manual").get("Value"))

    def original(self):
        """Looks at the set that holds Suno's own audio, when there is one."""
        for n in os.listdir(self.folder):
            if n.endswith(" - Suno original.als"):
                with gzip.open(os.path.join(self.folder, n)) as f:
                    other = ET.parse(f).getroot().find("LiveSet")
                return {t.find("Name/EffectiveName").get("Value"): t for t in other.find("Tracks") if t.tag != "ReturnTrack"}
        return self.tracks

    def zones(self, track, pad):
        """The samples behind one pad of the first kit."""
        rack = self.tracks[track].find("DeviceChain/DeviceChain/Devices/DrumGroupDevice")
        for b in rack.find("Branches"):
            if 128 - int(b.find("BranchInfo/ReceivingNote").get("Value")) == pad:
                return b.find("DeviceChain/*/Devices/InstrumentGroupDevice/Branches")

    def song_pads(self, position):
        """The velocities each pad of the song's own cuts answers to, and the notes that play them as (16th, pad, velocity)."""
        rack = self.tracks["Drums"].find("DeviceChain/DeviceChain/Devices/DrumGroupDevice")
        cuts = {}
        for b in rack.find("Branches"):
            if b.find("Name/EffectiveName").get("Value").startswith("Song "):
                parts = b.find("DeviceChain/*/Devices/InstrumentGroupDevice/Branches")[position].iter("MultiSamplePart")
                cuts[128 - int(b.find("BranchInfo/ReceivingNote").get("Value"))] = [tuple(int(p.find("VelocityRange/" + e).get("Value")) for e in ("Min", "Max")) for p in parts]
        notes = [(round(float(n.get("Time")) * 4), pad, int(n.get("Velocity"))) for t in self.tracks["Drums"].iter("KeyTrack")
                 for pad in [int(t.find("MidiKey").get("Value"))] if pad in cuts for n in t.iter("MidiNoteEvent")]
        return cuts, notes

    def beat_of(self, track, second):
        """Where a moment in the file plays in the song."""
        clip = self.original()[track].find(".//AudioClip")
        m = [(float(w.get("SecTime")), float(w.get("BeatTime"))) for w in clip.iter("WarpMarker")]
        i = 1
        while i < len(m) - 1 and m[i][0] < second:
            i += 1
        (s0, b0), (s1, b1) = m[i - 1], m[i]
        return b0 + (second - s0) * (b1 - b0) / (s1 - s0) + float(clip.get("Time")) - float(clip.find("Loop/LoopStart").get("Value"))

    def midi_start(self, track):
        track = track if track in self.tracks else track.replace(" MIDI", "")
        return float(self.tracks[track].find(".//MidiClip").get("Time"))

    def test_audio_and_midi_line_up(self):
        for gap in (0.148, 0.702, 0.0):
            with self.subTest(gap=gap):
                beats = song(128)
                write_wav(self.path("0 Drums.wav"), [gap + b * 60 / 133 for b in beats], 60)
                write_midi(self.path("My Song (Drums).mid"), beats, [(0, 133)])
                self.convert()
                self.assertEqual(self.tempo(), 133)
                at = self.beat_of("Drums", gap + beats[0] * 60 / 133)
                self.assertAlmostEqual(at, self.midi_start("Drums MIDI") + beats[0], delta=0.01)

    def test_wandering_tempo_stays_on_the_grid(self):
        tempos = [(0, 120), (64, 126), (96, 117)]
        def sec(b):
            return min(b, 64) * .5 + max(0, min(b, 96) - 64) * 60 / 126 + max(0, b - 96) * 60 / 117
        beats = song(128)
        write_wav(self.path("Drums.wav"), [0.2 + sec(b) for b in beats], 66)
        write_midi(self.path("Drums.mid"), beats, tempos)
        self.convert()
        for b in (beats[0], beats[len(beats) // 2], beats[-1]):
            self.assertAlmostEqual(self.beat_of("Drums", 0.2 + sec(b)), self.midi_start("Drums MIDI") + b, delta=0.02)

    def test_tempo_by_listening(self):
        write_wav(self.path("Drums.wav"), [0.1 + b * 60 / 97 for b in range(150)], 95)
        self.convert()
        self.assertEqual(self.tempo(), 97)
        self.assertAlmostEqual(self.beat_of("Drums", 0.1) % 1, 0, delta=0.02)

    def test_zip_silent_stem_and_full_mix(self):
        hits = [b * 60 / 120 for b in range(100)]
        write_wav(self.path("0 Drums.wav"), hits, 51)
        write_wav(self.path("1 Woodwinds.wav"), [], 51)
        write_wav(self.path("Night Drive.wav"), hits, 51)
        z = os.path.join(self.tmp.name, "Night Drive Stems (120BPM).zip")
        with zipfile.ZipFile(z, "w") as f:
            for n in os.listdir(self.src):
                f.write(self.path(n), n)
            f.writestr("../../escape.wav", b"no")
        self.convert(z)
        self.assertEqual(sorted(self.tracks), ["Drums", "Full song (muted)"])
        self.assertEqual(self.tracks["Full song (muted)"].find("DeviceChain/Mixer/Speaker/Manual").get("Value"), "false")
        self.assertIn("Left out Woodwinds", self.report)

    def test_rebuilds_all_but_the_vocals(self):
        beats = song(64)
        write_wav(self.path("Drums.wav"), [b / 2 for b in beats], 34)
        write_wav(self.path("Vocals.wav"), [b / 2 for b in beats], 34)
        write_midi(self.path("Drums.mid"), beats, [(0, 120)])
        write_midi(self.path("Vocals.mid"), beats, [(0, 120)])
        packs = os.path.join(self.tmp.name, "Packs", "Big Pack")
        os.makedirs(packs)
        for name in ("BP_kick_low.wav", "BP_snare_fat.wav", "BP_120_snare_loop.wav", "BP_174_snare_roller.wav"):
            write_wav(os.path.join(packs, name), [0], 1.2 if "120" in name or "174" in name else 0.4)
        # Alphabetically first, but nothing like the song's kick.
        write_wav(os.path.join(packs, "AA_kick_thin.wav"), [i / RATE * 3 for i in range(900)], 0.4)
        write_wav(os.path.join(packs, "AA_fx_kick_reverse_riser.wav"), [0], 0.4)
        self.convert("--sounds", os.path.dirname(packs), self.src)
        self.assertFalse(self.set.findall(".//ClipSlotList//MidiClip"), "clips left over from the template")
        if "Quick Start Song" not in LIVE_SET:  # the blank set has no instruments to offer
            self.assertEqual(list(self.tracks), ["Vocals", "Vocals MIDI", "Drums", "Drums MIDI"])
            self.assertIn("2 MIDI tracks have no instrument", self.report)
            return
        self.assertEqual({n: t.tag for n, t in self.tracks.items()}, {"Vocals": "AudioTrack", "Drums": "MidiTrack"})
        self.assertEqual(set(self.original()), {"Vocals", "Drums"})
        self.assertEqual({t.tag for t in self.original().values()}, {"AudioTrack"})
        for name, t in self.tracks.items():
            self.assertEqual(t.find("DeviceChain/Mixer/Speaker/Manual").get("Value"), "false" if "spare" in name else "true")
        main = self.set.find("MainTrack/DeviceChain")
        self.assertEqual([d.tag for d in main.find("DeviceChain/Devices")], ["Limiter"])
        self.assertEqual(float(main.find("Mixer/Volume/Manual").get("Value")), 1)
        kits = self.zones("Drums", 36), self.zones("Drums", 38)
        self.assertEqual(kits[0][0].find("Name/EffectiveName").get("Value"), "BP_kick_low")
        self.assertEqual(kits[1][0].find("Name/EffectiveName").get("Value"), "BP_snare_fat")
        self.assertEqual(kits[0][2].find("Name/EffectiveName").get("Value")[:12], "AA_kick_thin")
        self.assertEqual(self.zones("Drums", 39)[0].find("Name/EffectiveName").get("Value"), "BP_snare_fat")
        for pad in range(36, 52):  # whatever is left has to answer to the whole turn of the knob
            spans = sorted([int(c.find("BranchSelectorRange/" + e).get("Value")) for e in ("Min", "Max")] for c in self.zones("Drums", pad))
            self.assertIn(spans[0][0], (0, 1))
            self.assertIn(spans[-1][1], (6, 127))
            for a, b in zip(spans, spans[1:]):
                self.assertEqual(a[1] + 1, b[0])
        files = [f.get("Value") for f in self.set.findall(".//MultiSamplePart/SampleRef/FileRef/RelativePath") if f.get("Value").startswith("Samples/Imported")]
        self.assertTrue(files)
        for f in files:
            self.assertTrue(os.path.isfile(os.path.join(self.folder, f)), f)

    def test_every_note_plays_one_cut(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        beats = song(128)
        write_wav(self.path("Drums.wav"), [b * 60 / 133 for b in beats], 60)
        write_midi(self.path("Drums.mid"), beats, [(0, 133)])
        self.convert()
        cuts, triggers = self.song_pads(0)
        self.assertGreater(len(triggers), len(beats) * 0.95)
        for pad, spans in cuts.items():
            self.assertEqual((spans[0][0], spans[-1][1]), (1, 127))
            for a, b in zip(spans, spans[1:]):
                self.assertEqual(a[1] + 1, b[0])
        self.assertEqual(len(triggers), len({(pad, velocity) for _, pad, velocity in triggers}))  # each has a cut of its own

    def test_own_notes_play_a_part(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        # A chord with C in the bass, then one with F.
        notes = [(b, 1, k + (5 if b % 2 else 0)) for b in range(4, 100) if (b // 8) % 3 != 1 for k in (48, 55, 64)]
        data = [0.0] * (55 * RATE)
        for b, _, k in notes:
            for i, v in enumerate(tone(k, 0.48, 0.3)):
                data[int(b * 0.5 * RATE) + i] += v
        write_samples(self.path("Synth.wav"), data)
        write_midi(self.path("Synth.mid"), [], [(0, 120)], notes)
        packs = os.path.join(self.tmp.name, "Packs")
        os.mkdir(packs)
        write_samples(os.path.join(packs, "XX_Synth_Lead_One_Shot_Ride_G.wav"), tone(55, 1))
        write_samples(os.path.join(packs, "XX_Synth_Stab_Cmin.wav"), tone(48, 1))
        write_samples(os.path.join(packs, "XX_Vocal_Lead_G.wav"), tone(55, 1))
        write_samples(os.path.join(packs, "XX_Synth_Lead_One_Shot_Ride_G_copy.wav"), tone(55, 1, 0.5))
        write_samples(os.path.join(packs, "XX_Synth_Slide_G.wav"), tone(55, 0.45) + tone(53, 0.8))
        self.convert("--sounds", packs, self.src)
        self.assertEqual(self.tracks["Synth"].tag, "MidiTrack", self.report)
        chains = self.tracks["Synth"].findall("DeviceChain/DeviceChain/Devices/InstrumentGroupDevice/Branches/InstrumentBranch")
        names = [c.find("Name/EffectiveName").get("Value") for c in chains]
        self.assertEqual(names[0], "This song")
        self.assertTrue(names[1].startswith("XX_Synth_Lead_One_Shot_Ride_G"), names)  # either of the two alike
        self.assertEqual(len(chains), 2)  # none of Live's, which would be further from the song
        shaped = chains[1].find(".//SampleRef/FileRef/RelativePath").get("Value")
        self.assertIn("shaped for Synth", shaped)
        self.assertTrue(os.path.isfile(os.path.join(self.folder, shaped)))
        self.assertIn("55", [r.get("Value") for r in chains[1].findall(".//MultiSamplePart/RootKey")])
        # Every note of the chords is there, and only the lowest plays a cut.
        keys = {int(t.find("MidiKey").get("Value")): [int(n.get("Velocity")) for n in t.iter("MidiNoteEvent")] for t in self.tracks["Synth"].iter("KeyTrack")}
        self.assertEqual(sorted(keys), [48, 53, 55, 60, 64, 69])
        self.assertGreater(min(keys[48] + keys[53]), 1)
        self.assertEqual({v for k in (55, 60, 64, 69) for v in keys[k]}, {1})
        self.assertGreater(min(int(p.find("VelocityRange/Min").get("Value")) for p in chains[0].iter("MultiSamplePart")), 1)

    def test_a_busy_key_gets_a_cut_for_every_note(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        notes = [(b / 2, 0.5, 57) for b in range(8, 308)]
        data = [0.0] * (80 * RATE)
        for n, (b, _, k) in enumerate(notes):
            for i, v in enumerate(tone(k, 0.24, 0.2 + 0.4 * (n * 37 % 100) / 100)):
                data[int(b * 0.5 * RATE) + i] += v
        write_samples(self.path("Synth.wav"), data)
        write_midi(self.path("Synth.mid"), [], [(0, 120)], notes)
        self.convert()
        track = self.tracks["Synth"]
        keys = {int(t.find("MidiKey").get("Value")): [int(n.get("Velocity")) for n in t.iter("MidiNoteEvent")] for t in track.iter("KeyTrack")}
        self.assertEqual(sorted(keys), [57, 126, 127])
        self.assertEqual(len(keys[57]), len(notes))  # the music is all there
        rack = track.find("DeviceChain/DeviceChain/Devices/InstrumentGroupDevice")
        chains = rack.findall("Branches/InstrumentBranch")
        cuts = [[int(p.find(r + "/" + e).get("Value")) for r in ("KeyRange", "VelocityRange") for e in ("Min", "Max")] for p in chains[0].iter("MultiSamplePart")]
        self.assertEqual(len(cuts), len(notes))
        played = [[i for i, (a, b, c, d) in enumerate(cuts) if a <= k <= b and c <= v <= d] for k in keys for v in keys[k] if v > 1]
        self.assertEqual(sorted(sum(played, [])), list(range(len(cuts))))
        self.assertEqual({c.find("ZoneSettings/KeyRange/Max").get("Value") for c in chains[1:]}, {"57"})
        # Nothing of Live's own rack is left to change the sound.
        self.assertFalse(rack.findall(".//MacroSnapshot"))
        self.assertEqual(rack.find("NumVisibleMacroControls").get("Value"), "1")

    def test_drums_that_hit_together_play_one_cut(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        beats = song(128)
        write_wav(self.path("Drums.wav"), [b / 2 for b in beats], 66)
        # A hi-hat with every kick, and more in between, where the stem is silent.
        notes = [(b, 0.2, k) for b in beats for k in (36, 42)] + [(b + 0.5, 0.2, 42) for b in beats]
        write_midi(self.path("Drums.mid"), [], [(0, 120)], notes)
        self.convert()
        self.assertEqual(self.tracks["Drums"].tag, "MidiTrack", self.report)
        cuts = [t for t, _, _ in self.song_pads(0)[1]]
        self.assertEqual(len(cuts), len(set(cuts)))
        effects = self.tracks["Drums"].findall(".//DrumGroupDevice/ReturnBranches/*/DeviceChain/*/Devices/*")
        self.assertEqual({e.find("On/Manual").get("Value") for e in effects}, {"false"})
        self.assertLessEqual(len(cuts), len(beats))

    def test_starts_on_a_clean_kit(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        beats = list(range(4, 128))
        data = [0.0] * (66 * RATE)
        hiss = random.Random(1)
        for b in beats:
            kick, clap = tone(33, 0.2, 0.5), b % 4 == 2
            for i, v in enumerate(kick):
                data[int(b / 2 * RATE) + i] += v + (hiss.uniform(-0.3, 0.3) * (1 - i / len(kick)) if clap else 0)
        write_samples(self.path("Drums.wav"), data)
        write_midi(self.path("Drums.mid"), [], [(0, 120)], [(b + 0.01 * (b % 3 - 1), 0.2, 36) for b in beats] + [(b, 0.2, 39) for b in beats if b % 4 == 2 and b != 62] + [(b, 0.2, k) for b, k in ((14, 38), (30, 38), (46, 38), (22, 40), (62, 40))] + [(8, 0.2, 49)])
        packs = os.path.join(self.tmp.name, "Packs")
        os.mkdir(packs)
        write_samples(os.path.join(packs, "XX_Clap_Clean.wav"), [hiss.uniform(-0.8, 0.8) * (1 - i / 6000) for i in range(6000)])
        write_samples(os.path.join(packs, "XX_Kick_Clean.wav"), tone(33, 0.2, 0.5))
        write_samples(os.path.join(packs, "XX_Kick_Click.wav"), tone(90, 0.02, 0.9))
        self.convert("--sounds", packs, self.src)
        self.assertIn("clean kit from your own sounds: kick XX_Kick_Clean, snare XX_Clap_Clean, clap XX_Clap_Clean", self.report)
        # The kit first, then the song's own drums, each silent on the other's pads.
        for pad, name in ((36, "XX_Kick_Clean"), (39, "XX_Clap_Clean")):
            self.assertEqual([c.find("Name/EffectiveName").get("Value") for c in self.zones("Drums", pad)][:2], [name, "Silent"])
        # Now and then Suno writes the clap as a snare too. That is one hit, on one sound.
        self.assertEqual(self.zones("Drums", 38)[0].find("Name/EffectiveName").get("Value"), "XX_Clap_Clean")
        hits = [(float(e.get("Time")), int(k.find("MidiKey").get("Value"))) for k in self.tracks["Drums"].iter("KeyTrack") for e in k.iter("MidiNoteEvent")]
        backbeat = [round(t) for t, k in hits if k in (38, 39)]
        self.assertEqual(len(backbeat), len(set(backbeat)))
        # An odd snare doesn't take a clap away. The loop could start on any beat, and the app's guess leaves the last two out.
        self.assertEqual(sorted(backbeat), [b for b in beats if b % 4 == 2 and b < 126])
        self.assertFalse([t for t, k in hits if k in (36, 38, 39) and t * 4 != round(t * 4)])
        self.assertNotIn(49, [k for t, k in hits])  # a single crash in the whole song
        # Every strength has its own copy, because Live's link from velocity to volume can go above the sample's own level.
        kick = self.zones("Drums", 36)[0]
        spans = sorted([int(p.find("VelocityRange/" + e).get("Value")) for e in ("Min", "Max")] for p in kick.iter("MultiSamplePart"))
        self.assertEqual((len(spans), spans[0][0], spans[-1][1]), (6, 1, 127))
        self.assertTrue(all(a[1] + 1 == b[0] for a, b in zip(spans, spans[1:])))
        self.assertEqual(float(kick.find(".//VolumeAndPan/VolumeVelScale/Manual").get("Value")), 0)
        self.assertFalse(any(self.song_pads(0)[0].values()))
        strengths = {e.get("Velocity") for k in self.tracks["Drums"].iter("KeyTrack") if k.find("MidiKey").get("Value") == "36" for e in k.iter("MidiNoteEvent")}
        self.assertEqual(len(strengths), 1)
        cuts, triggers = self.song_pads(1)
        self.assertGreater(sum(map(len, cuts.values())), len(beats) * 0.95)

    def test_picks_drums_by_playing_them_in_the_song(self):
        """The kick rings on under a hat, so one hit on its own doesn't say which sample fits."""
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        def kick(key, long, click=0.0, seconds=0.6):
            f = 440 * 2 ** ((key - 69) / 12)
            return [math.exp(-i / RATE / long) * 0.7 * math.sin(2 * math.pi * f * i / RATE) + click * math.exp(-i / 60) * math.sin(i * 1.1) for i in range(int(seconds * RATE))]
        beats, data, hiss = list(range(4, 128)), [0.0] * (66 * RATE), random.Random(1)
        for b in beats:
            for i, v in enumerate(kick(31, 0.12)[:int(0.45 * RATE)]):
                data[int(b / 2 * RATE) + i] += v
            for i in range(1500):  # a hat on every kick, which the kicks shouldn't be judged by
                data[int(b / 2 * RATE) + i] += hiss.uniform(-0.15, 0.15) * (1 - i / 1500)
        write_samples(self.path("Drums.wav"), data)
        write_midi(self.path("Drums.mid"), [], [(0, 120)], [(b, 0.2, 36) for b in beats])
        packs = os.path.join(self.tmp.name, "Packs")
        os.mkdir(packs)
        write_samples(os.path.join(packs, "A_Kick_Short.wav"), kick(31, 0.02))
        write_samples(os.path.join(packs, "B_Kick_High.wav"), kick(50, 0.12))
        write_samples(os.path.join(packs, "C_Kick_Right.wav"), kick(31, 0.12, 0.1))
        again = kick(31, 0.12)
        for i, v in enumerate(kick(31, 0.12)[:int(0.5 * RATE)]):  # the right sound, but it hits twice
            again[int(0.1 * RATE) + i] += v
        write_samples(os.path.join(packs, "D_Kick_Twice.wav"), again)
        self.convert("--sounds", packs, self.src)
        names = [c.find("Name/EffectiveName").get("Value") for c in self.zones("Drums", 36)]
        self.assertEqual([n[:6] for n in names if n != "Silent"][0], "C_Kick", names)
        self.assertEqual(names[-1][:6], "D_Kick", names)

    def test_faint_stems_are_silenced(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        beats = list(range(4, 128))
        data = [0.0] * (66 * RATE)
        hiss = random.Random(1)
        for b in beats:
            for i, v in enumerate(tone(33, 0.2, 0.5)):
                data[int(b / 2 * RATE) + i] += v + (hiss.uniform(-0.3, 0.3) * (1 - i / (0.2 * RATE)) if b % 4 == 2 else 0)
        write_samples(self.path("Drums.wav"), data)
        write_midi(self.path("Drums.mid"), [], [(0, 120)], [(b, 0.2, 36) for b in beats] + [(b, 0.2, 39) for b in beats if b % 4 == 2])
        faint = [hiss.uniform(-0.004, 0.004) for _ in range(66 * RATE)]
        write_samples(self.path("Other.wav"), faint)
        for i, v in enumerate(tone(40, 1.5, 0.8)):
            faint[40 * RATE + i] += v
        write_samples(self.path("Percussion.wav"), faint)
        self.convert(self.src)
        self.assertEqual(set(self.tracks), {"Drums", "Percussion"})
        self.assertIn("Other", self.original())
        # Suno gave no MIDI for Percussion, so its note is found by listening, 40 seconds in. The hiss long before and after has none.
        notes = [float(n.get("Time")) + self.midi_start("Percussion") for n in self.tracks["Percussion"].iter("MidiNoteEvent")]
        at = self.beat_of("Percussion", 40)
        self.assertLess(min(abs(n - at) for n in notes), 0.1)
        self.assertLess(max(abs(n - at) for n in notes), 12)
        self.assertIn("Suno gave no MIDI for Percussion", self.report)
        def sounds(at):
            path = self.original()["Percussion"].find(".//AudioClip/SampleRef/FileRef/RelativePath").get("Value")
            with wave.open(os.path.join(self.folder, path)) as w:
                data, size, rate = w.readframes(w.getnframes()), w.getsampwidth() * w.getnchannels(), w.getframerate()
            return any(data[at * rate * size:(at + 1) * rate * size])
        self.convert("--keep-spares", self.src)
        muted = {n: t.find("DeviceChain/Mixer/Speaker/Manual").get("Value") for n, t in self.tracks.items()}
        self.assertEqual(muted, {"Drums": "true", "Suno's own drums (spare, muted)": "false", "Other": "true", "Percussion": "true"})
        self.assertEqual((sounds(20), sounds(40)), (True, True))  # nothing is taken out when the user doesn't want that

    def test_own_sounds_on_a_part_found_by_listening(self):
        """Hard Techno's FX: mostly faint, no MIDI that fits, and a sounds folder to try on it."""
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        hiss, drums, fx = random.Random(1), [0.0] * (66 * RATE), []
        for b in range(4, 128):
            for i, v in enumerate(tone(33, 0.2, 0.5)):
                drums[int(b / 2 * RATE) + i] += v
        fx = [hiss.uniform(-0.002, 0.002) for _ in drums]
        for s in range(40, 52):
            for i, v in enumerate(tone(57, 0.4, 0.7)):
                fx[s * RATE + i] += v
        write_samples(self.path("Drums.wav"), drums)
        write_samples(self.path("FX.wav"), fx)
        write_samples(self.path("Synth.wav"), fx)
        write_midi(self.path("Drums.mid"), [], [(0, 120)], [(b, 0.2, 36) for b in range(4, 128)])
        packs = os.path.join(self.tmp.name, "Packs")
        os.mkdir(packs)
        write_samples(os.path.join(packs, "XX_Synth_Stab_A.wav"), tone(57, 0.5))
        write_samples(os.path.join(packs, "XX_FX_One_Shot_A.wav"), tone(57, 0.5))
        self.convert("--sounds", packs, self.src)
        self.assertEqual({n: t.tag for n, t in self.tracks.items()}, {"Drums": "MidiTrack", "FX": "MidiTrack", "Synth": "MidiTrack"})
        self.assertFalse([f for _, _, files in os.walk(self.folder) for f in files if "faint parts removed" in f])

    def test_midi_without_a_tempo(self):
        """Suno's own MIDI doesn't say how fast the song is, and then its notes are timed as if it were 120 BPM."""
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        one, gap = 60 / 150, 0.1
        beats = [b for b in range(160) if b % 32 != 31]
        data = [0.0] * (68 * RATE)
        for b in beats:
            for i, v in enumerate(tone(33, 0.2, 0.7)):
                data[int((gap + b * one) * RATE) + i] += v
        write_samples(self.path("Drums.wav"), data)
        data = [0.0] * (68 * RATE)
        for b in beats:
            for i, v in enumerate(tone(45, 0.15, 0.6)):
                data[int((gap + (b + 0.5) * one) * RATE) + i] += v
        write_samples(self.path("Bass.wav"), data)
        clock = 2 * one  # beats at 120 BPM in one beat of the song
        write_midi(self.path("Drums.mid"), [], [], [(b * clock, 0.2, 36) for b in beats])
        write_midi(self.path("Bass.mid"), [], [], [((b + 0.5) * clock, 0.3, 45) for b in beats])
        self.convert()
        self.assertEqual(self.tempo(), 150)
        self.assertIn("MIDI tracks: Drums, Bass", self.report)
        self.assertIn("without a tempo", self.report)
        self.assertNotIn("by listening. They", self.report)
        for name, late in (("Drums", 0), ("Bass", 0.5)):
            first = min(float(n.get("Time")) for n in self.tracks[name].iter("MidiNoteEvent"))
            self.assertAlmostEqual((first + self.midi_start(name)) % 1, late, delta=0.05)

    def test_midi_whose_tempo_changes(self):
        """Hard Techno went from 148 to 150 BPM after a quiet stretch, with nothing in the MIDI to say so."""
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        slow = [b * 60 / 148 for b in range(1, 149)]
        fast = [80.1 + b * 0.4 for b in range(200)]
        data = [0.0] * (162 * RATE)
        for s in slow + fast:
            for i, v in enumerate(tone(33, 0.2, 0.7)):
                data[int(s * RATE) + i] += v
        write_samples(self.path("Drums.wav"), data)
        write_midi(self.path("Drums.mid"), [s * 2 for s in slow + fast], [])
        self.convert()
        self.assertEqual(self.tempo(), 150)
        self.assertIn("MIDI tracks: Drums", self.report)
        self.assertIn("tempo changes on the way", self.report)
        for s in (slow[0], slow[70], slow[-1], fast[0], fast[-1]):
            at = self.beat_of("Drums", s)
            self.assertAlmostEqual(at, round(at), delta=0.03)
        times = [float(n.get("Time")) for k in self.tracks["Drums"].iter("KeyTrack") for n in k.iter("MidiNoteEvent")]
        self.assertLess(max(abs(t - round(t)) for t in times), 0.05)
        self.assertGreater(len(times), 340)

    def test_for_other_programs(self):
        """A folder for Logic Pro or any program: WAVs from bar 1, the tempo in the MIDI, and instruments with every sound."""
        slow, fast = [b * 60 / 148 for b in range(1, 149)], [80.1 + b * 0.4 for b in range(200)]
        data = [0.0] * (162 * RATE)
        for s in slow + fast:
            for i, v in enumerate(tone(33, 0.2, 0.7)):
                data[int(s * RATE) + i] += v
        write_samples(self.path("Drums.wav"), data)
        write_samples(self.path("Vocals.wav"), data)
        write_midi(self.path("Drums.mid"), [s * 2 for s in slow + fast], [])
        for target, ending in (("logic", ".mid"), ("any", ".dawproject")):
            r = subprocess.run(["dotnet", APP, "--cli", "--for", target, "--out", self.tmp.name, self.src], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            made = r.stdout.strip().splitlines()[-1]
            self.assertTrue(made.endswith(ending))
            folder = os.path.dirname(made)
            self.assertEqual(sorted(os.listdir(os.path.join(folder, "Audio"))), ["Drums.wav", "Vocals.wav"])
            self.assertFalse(os.path.exists(os.path.join(folder, "Samples")))
            self.assertNotIn("Live", r.stdout)
            self.assertNotIn("stretched", r.stdout)
            tempos, notes = self.read_midi(os.path.join(folder, "My Song.mid"))
            self.assertAlmostEqual(60 / tempos[0][1], 148, places=1)
            self.assertAlmostEqual(60 / tempos[-1][1], 150, places=1)
            def second(beat):
                s = 0
                for (a, t), (b, _) in zip(tempos, tempos[1:] + [(1e9, 0)]):
                    if beat <= b:
                        return s + (beat - a) * t
                    s += (b - a) * t
            with wave.open(os.path.join(folder, "Audio", "Drums.wav")) as w:
                moved = w.getnframes() / w.getframerate() - 162  # silence put in front of the recording, or taken off
            heard = sorted({round(second(b), 3) for b, _, _ in notes})
            for s in (slow[0], slow[70], slow[-1], fast[0], fast[-1]):
                self.assertLess(min(abs(h - s - moved) for h in heard), 0.012)
            # Every sound in the instruments is there, and every hit plays exactly one.
            for name in os.listdir(os.path.join(folder, "Instruments")):
                if not name.endswith(".sfz"):
                    continue
                with open(os.path.join(folder, "Instruments", name)) as f:
                    regions = [l.strip().split(" sample=") for l in f if l.startswith("<region>")]
                for _, sample in regions:
                    self.assertTrue(os.path.isfile(os.path.join(folder, "Instruments", sample)), sample)
                fields = [dict(x.split("=") for x in l.split()[1:]) for l, _ in regions]
                played = [sum(int(f["key"]) == k and int(f["lovel"]) <= v <= int(f["hivel"]) for f in fields) for _, k, v in notes]
                self.assertLessEqual(max(played), 1)
                self.assertGreater(sum(played), 340)
            if target == "any":
                with zipfile.ZipFile(made) as z:
                    self.assertEqual({n for n in z.namelist() if n.startswith("audio/")}, {"audio/Drums.wav", "audio/Vocals.wav"})
                    project = ET.fromstring(z.read("project.xml"))
                self.assertEqual({t.get("name") for t in project.find("Structure")}, {"Vocals", "Drums MIDI", "Drums", "Master"})
                self.assertGreater(len(project.findall("Arrangement/TempoAutomation/RealPoint")), 1)

    def test_for_reaper(self):
        """One project file, with a sampler for each MIDI part that has every sound it needs, and the vocals as audio."""
        slow, fast = [b * 60 / 148 for b in range(1, 149)], [80.1 + b * 0.4 for b in range(200)]
        data = [0.0] * (162 * RATE)
        for s in slow + fast:
            for i, v in enumerate(tone(33, 0.2, 0.7)):
                data[int(s * RATE) + i] += v
        write_samples(self.path("Drums.wav"), data)
        write_samples(self.path("Vocals.wav"), data)
        write_midi(self.path("Drums.mid"), [s * 2 for s in slow + fast], [])
        r = subprocess.run(["dotnet", APP, "--cli", "--for", "reaper", "--fade", "--out", self.tmp.name, self.src], capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertNotIn("Live", r.stdout)
        made = r.stdout.strip().splitlines()[-1]
        self.assertTrue(made.endswith(".rpp"))
        folder = os.path.dirname(made)
        self.assertEqual(os.listdir(os.path.join(folder, "Audio")), ["Vocals.wav"])
        self.assertEqual(sorted(os.listdir(os.path.join(folder, "Effects"))), ["Drums 1.txt", "Drums 1.wav", "Drums.jsfx"])
        self.assertFalse(os.path.exists(os.path.join(folder, "Samples")) or os.path.exists(os.path.join(folder, "Instruments")))
        with open(made, encoding="utf-8") as f:
            lines = [l.strip() for l in f]
        depth = 0
        for l in lines:
            depth += 1 if l.startswith("<") else -1 if l == ">" else 0
            self.assertGreaterEqual(depth, 0)
        self.assertEqual(depth, 0)
        self.assertIn('<JS "<Project>/Drums.jsfx" ""', lines)
        self.assertIn('FILE "Audio/Vocals.wav"', lines)
        envelope = lines[lines.index("<TEMPOENVEX"):]
        tempos = [[float(x) for x in l.split()[1:3]] for l in envelope[:envelope.index(">")] if l.startswith("PT ")]
        self.assertAlmostEqual(tempos[0][1], 148, places=1)
        self.assertAlmostEqual(tempos[-1][1], 150, places=1)
        self.assertIn("<MASTERVOLENV2", lines)
        ticks, played = 0, []
        for l in lines:
            if l.startswith("E "):
                _, wait, kind, key, velocity = l.split()
                ticks += int(wait)
                if kind == "90":
                    played.append((ticks / 960, int(key, 16), int(velocity, 16)))
        # Seconds of each note by the tempo points, against the hits in the sound.
        def second(beat):
            for i, (at, bpm) in enumerate(tempos):
                until = tempos[i + 1][0] if i + 1 < len(tempos) else 1e9
                if beat <= (until - at) * bpm / 60:
                    return at + beat * 60 / bpm
                beat -= (until - at) * bpm / 60
        with wave.open(os.path.join(folder, "Audio", "Vocals.wav")) as w:
            moved = w.getnframes() / w.getframerate() - 162
        heard = sorted({second(b) for b, _, _ in played})
        for s in (slow[0], slow[70], slow[-1], fast[0], fast[-1]):
            self.assertLess(min(abs(h - s - moved) for h in heard), 0.012)
        with open(os.path.join(folder, "Effects", "Drums 1.txt")) as f:
            zones = [[float(x) for x in l.split(",")] for l in f]
        with wave.open(os.path.join(folder, "Effects", "Drums 1.wav")) as w:
            self.assertEqual(w.getnchannels(), 2)
            for z in zones:
                self.assertEqual(len(z), 10)
                self.assertLessEqual(z[7] + z[8], w.getnframes())
        found = [sum(z[0] <= k <= z[1] and z[2] <= v <= z[3] for z in zones) for _, k, v in played]
        self.assertLessEqual(max(found), 1)
        self.assertGreater(sum(found), 340)

    def read_midi(self, path):
        """The tempos as (beat, seconds per beat) and the notes as (beat, key, velocity)."""
        with open(path, "rb") as f:
            b = f.read()
        div, at, tempos, notes = struct.unpack(">H", b[12:14])[0], 14, [], []
        while at < len(b):
            end, i, tick = at + 8 + struct.unpack(">I", b[at + 4:at + 8])[0], at + 8, 0
            while i < end:
                v = 0
                while True:
                    c = b[i]; i += 1; v = v << 7 | c & 127
                    if c < 128:
                        break
                tick += v
                if b[i] == 0xFF:
                    if b[i + 1] == 0x51:
                        tempos.append((tick / div, int.from_bytes(b[i + 3:i + 6], "big") / 1e6))
                    i += 3 + b[i + 2]
                else:
                    if b[i] >> 4 == 9:
                        notes.append((tick / div, b[i + 1], b[i + 2]))
                    i += 3
            at = end
        return tempos, notes

    def test_bars_start_where_parts_come_in(self):
        """The first sound of Hard Techno is on the second beat of what the MIDI counts from."""
        beats, one = range(1, 150), 60 / 150
        for name, plays in (("Drums", lambda b: True), ("Bass", lambda b: b >= 17 and b < 81 or b >= 97), ("Synth", lambda b: 33 <= b < 65 or b >= 113)):
            data = [0.0] * (62 * RATE)
            for b in beats:
                if plays(b):
                    for i, v in enumerate(tone(33 if name == "Drums" else 57, 0.3, 0.7)):
                        data[int(b * one * RATE) + i] += v
            write_samples(self.path(name + ".wav"), data)
            write_midi(self.path(name + ".mid"), [b * one * 2 for b in beats if plays(b)] if name == "Drums" else [], [], [] if name == "Drums" else [(b * one * 2, 0.4, 57) for b in beats if plays(b)])
        self.convert()
        self.assertEqual(self.tempo(), 150)
        for b in (1, 17, 145):
            at = self.beat_of("Drums", b * one)
            self.assertAlmostEqual((at + 0.1) % 4, 0.1, delta=0.05)
        first = min(float(n.get("Time")) for n in self.tracks["Drums"].iter("MidiNoteEvent"))
        if "Drums MIDI" not in self.tracks:
            self.assertAlmostEqual((first + self.midi_start("Drums") + 0.1) % 4, 0.1, delta=0.05)

    def test_key_fade_and_markers(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        bass, drums = [0.0] * (66 * RATE), [0.0] * (66 * RATE)
        notes = [(b, 1, (45, 48, 52, 50, 45, 47, 52, 53)[b // 2 % 8]) for b in range(0, 120, 2) if b % 14]
        beats = [b for b in range(64, 120) if b % 5]
        for b, _, k in notes:
            for i, v in enumerate(tone(k, 0.45)):
                bass[int(b / 2 * RATE) + i] += v
        for b in beats:
            for i, v in enumerate(tone(33, 0.2)):
                drums[int(b / 2 * RATE) + i] += v
        write_samples(self.path("Bass.wav"), bass)
        write_samples(self.path("Drums.wav"), drums)
        write_midi(self.path("Bass.mid"), [], [(0, 120)], notes)
        write_midi(self.path("Drums.mid"), beats, [(0, 120)])
        self.convert("--fade", self.src)
        self.assertIn("Key: A minor", self.report)
        scale = self.set.find("ScaleInformation")
        self.assertEqual((scale.find("Root").get("Value"), scale.find("Name").get("Value")), ("9", "1"))
        marks = [(float(m.find("Time").get("Value")), m.find("Name").get("Value")) for m in self.set.find("Locators/Locators")]
        self.assertEqual(marks[0][1], "Start")
        self.assertIn("Drums in", marks[1][1])
        self.assertEqual(marks[1][0] - marks[0][0], 64)
        main = self.set.find("MainTrack")
        target = main.find("DeviceChain/Mixer/Volume/AutomationTarget").get("Id")
        fades = [e for e in main.find("AutomationEnvelopes/Envelopes") if e.find("EnvelopeTarget/PointeeId").get("Value") == target]
        self.assertEqual(len(fades), 1)
        points = [(float(e.get("Time")), float(e.get("Value"))) for e in fades[0].iter("FloatEvent")]
        self.assertEqual(points, sorted(points, key=lambda p: (p[0], -p[1])))
        self.assertEqual((points[-1][0] - points[1][0], points[1][1]), (32, 1))
        self.assertLess(points[-1][1], 0.001)
        self.assertAlmostEqual(points[-1][0] - marks[0][0], 120, delta=4)

    def test_masters_the_edited_song(self):
        if "Quick Start Song" not in LIVE_SET:
            self.skipTest("needs Live's racks")
        bass, vocals = [0.0] * (40 * RATE), [0.0] * (40 * RATE)
        notes = [(b, 1, 40 + b % 7) for b in range(4, 72)]
        for b, _, k in notes:
            for i, v in enumerate(tone(k, 0.4, 0.4)):
                bass[int(b / 2 * RATE) + i] += v
        for i in range(10 * RATE, 14 * RATE):
            vocals[i] = 0.2 * math.sin(i * 2 * math.pi * 700 / RATE)
        write_samples(self.path("Bass.wav"), bass)
        write_samples(self.path("Vocals.wav"), vocals)
        write_midi(self.path("Bass.mid"), [], [(0, 120)], notes)
        self.convert(self.src)
        made = os.path.join(self.folder, "My Song.als")

        def master(name, change=lambda tracks: None):
            with gzip.open(made) as f:
                tree = ET.parse(f)
            change({t.find("Name/EffectiveName").get("Value"): t for t in tree.getroot().find("LiveSet/Tracks")})
            with gzip.open(os.path.join(self.folder, name + ".als"), "wb") as f:
                tree.write(f, encoding="UTF-8", xml_declaration=True)
            r = subprocess.run(["dotnet", APP, "--cli", "--master", os.path.join(self.folder, name + ".als")], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
            with wave.open(r.stdout.strip().splitlines()[-1]) as w:
                data = w.readframes(w.getnframes())
                self.assertEqual((w.getsampwidth(), w.getnchannels(), w.getframerate()), (3, 2, RATE))
            return r.stdout, [int.from_bytes(data[i:i + 3], "little", signed=True) / 2 ** 23 for i in range(0, len(data), 6)]

        def level(x, at):
            """How much of the vocal's tone there is a second into, or before, the vocal."""
            start = next(i for i, v in enumerate(x) if abs(v) > 0.01) + int((at - 2) * RATE)
            part = x[start:start + RATE // 2]
            return abs(sum(v * complex(math.cos(i * 2 * math.pi * 700 / RATE), math.sin(i * 2 * math.pi * 700 / RATE)) for i, v in enumerate(part))) / len(part)

        said, whole = master("whole")
        self.assertIn("Loudness -10.0 LUFS", said)
        self.assertLess(max(map(abs, whole)), 10 ** (-1 / 20))
        self.assertGreater(level(whole, 11), 5 * level(whole, 8))
        peak = lambda text, name: float(text.split("  " + name + ": ")[1].split("(peak ")[1].split(" dB")[0])

        def quieter(tracks):
            volume = tracks["Bass"].find("DeviceChain/Mixer/Volume/Manual")
            volume.set("Value", str(float(volume.get("Value")) / 2))
            tracks["Vocals"].find("DeviceChain/Mixer/Speaker/Manual").set("Value", "false")
        said2, edited = master("edited", quieter)
        self.assertAlmostEqual(peak(said, "Bass") - peak(said2, "Bass"), 6.0, delta=0.15)
        self.assertIn("Vocals: switched off in your song", said2)
        self.assertLess(level(edited, 11), 2 * level(edited, 8))

        def stranger(tracks):
            devices = tracks["Bass"].find("DeviceChain/DeviceChain/Devices")
            on = ET.SubElement(ET.SubElement(ET.SubElement(devices, "Eq8"), "On"), "Manual")
            on.set("Value", "true")
        self.assertIn("EQ Eight on Bass is not in it.", master("stranger", stranger)[0])

        def higher(tracks):  # the chain's keys end below the music, so nothing reaches its sound
            for c in tracks["Bass"].iter("InstrumentBranch"):
                c.find("ZoneSettings/KeyRange/Max").set("Value", "30")
        self.assertNotIn("  Bass: just as in your song (peak", master("higher", higher)[0])
        self.assertIn("  Bass: just as in your song (peak", said)
        self.assertTrue(master("whole")[0].strip().endswith("whole - master 2.wav"))
        r = subprocess.run(["dotnet", APP, "--cli", "--master", self.path("Bass.wav")], capture_output=True, text=True)
        self.assertRegex(r.stdout, r"Loudness -(9\.9|10\.[01]) LUFS", r.stderr)
        self.assertTrue(r.stdout.strip().endswith("Bass - master.wav"))

    def fetch(self, *args, make=None, **state):
        """Fetches My Song from the stand-in for Suno. Returns the exit code, what the app said, and what it asked Suno for."""
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), FakeSuno)
        server.url = "http://127.0.0.1:%d" % server.server_port
        server.src, server.parts = self.src, ["Synth", "Bass", "Guitar", "Strings", "Drums", "Vocals"]
        server.tokens = server.asked = server.midi_price = 0
        server.stuck, server.titled = None, True
        server.keys, server.waited, server.refuse, server.lacks, server.closed = set(), set(), False, None, False
        server.spaces = [{"id": "w1", "name": "Old", "clip_count": 3, "description": "", "shared": False}, {"id": "w2", "name": "Night drives", "clip_count": 10, "description": "", "shared": False}]
        server.log, server.started, server.credits, server.split, server.unlocked, server.expire_after, server.drop = [], set(), 1000, True, True, -1, -1
        for k, v in state.items():
            setattr(server, k, v)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        p = subprocess.Popen(["dotnet", APP, "--cli", "--template", LIVE_SET, "--out", self.tmp.name, *(["--make", make] if make else ["--suno", "My Song"]), *args], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, env={**os.environ, "SUNO_TEST_SERVER": server.url})
        said = p.stdout.readline()
        self.assertTrue(said.startswith("Sign in at " + server.url), said)
        self.assertNotIn("library:write", said)
        self.assertIn(b"signed in", urllib.request.urlopen(said.split(" at ")[1].strip()).read())
        late = threading.Timer(100, p.kill)
        late.start()
        lines = []
        for line in p.stdout:
            lines.append(line)
            if line.startswith("Sign in at "):  # once more, for a permission it lacked
                urllib.request.urlopen(line.split(" at ")[1].strip()).read()
        late.cancel()
        return p.wait(), "".join(lines), server

    def suno_song(self):
        beats = song(120)
        for n in ("Drums", "Full"):
            write_wav(self.path(n + ".wav"), [0.1 + b / 2 for b in beats], 65.9)
        write_wav(self.path("Silent.wav"), [], 65.9)
        write_midi(self.path("Drums.mid"), beats, [(0, 120)])

    def test_gets_a_song_from_suno(self):
        self.suno_song()
        code, said, suno = self.fetch("--yes", expire_after=4, drop=7)
        self.assertEqual(code, 0, said)
        self.assertIn("Song: My Song\n", said)
        self.assertNotIn("Song: My Song (", said)
        self.assertIn("nothing for the song and its stems", said)
        self.assertEqual(sorted(os.listdir(os.path.join(self.tmp.name, "My Song", "Suno files"))), sorted(["My Song.wav", "My Song (Drums).mid", "Suno song.txt"] + ["My Song (%s).wav" % p for p in suno.parts]))
        self.assertIn("Tempo: 120 BPM", said)
        self.assertIn("No MIDI for", said)
        self.assertIn("refresh", suno.log)
        asked = [x for x in suno.log if x != "refresh"]
        self.assertFalse([a for n, a in asked if a.get("confirm") or n == "audio-stems-create"])
        self.assertFalse([a for n, a in asked if a.get("id", "").endswith("2")], "mixed two takes")
        self.assertNotIn(("audio-midi", {"id": "Vocals1"}), asked)

    def test_asks_before_spending_at_suno(self):
        self.suno_song()
        code, said, suno = self.fetch(split=False, unlocked=False)
        self.assertEqual(code, 1)
        self.assertIn("50 credits to split it into stems (you have 1,000)", said)
        self.assertIn("1 download (you have 63 left)", said)
        self.assertEqual((suno.credits, suno.unlocked), (1000, False))
        code, said, suno = self.fetch("--yes", split=False, unlocked=False)
        self.assertEqual(code, 0, said)
        self.assertEqual([a["id"] for n, a in suno.log if a.get("confirm")], ["full"])
        self.assertEqual((suno.credits, sum(n == "audio-stems-create" for n, a in suno.log)), (950, 1))

    def test_never_pays_twice_for_a_split(self):
        self.suno_song()
        code, said, suno = self.fetch("--yes", split=False, stuck="error")
        self.assertEqual((code, suno.credits), (1, 950), said)
        note = os.path.join(self.tmp.name, "My Song", "Suno files", "Suno split.txt")
        self.assertFalse(os.path.exists(note))  # a split that failed isn't charged for, and may be tried again
        with open(note, "w") as f:
            f.write("key\ng1\n")  # as when the app was closed while Suno was busy
        code, said, suno = self.fetch("--yes", split=False, titled=False)
        self.assertEqual((code, suno.credits), (0, 1000), said)
        self.assertNotIn("to split it", said)
        self.assertFalse([1 for n, a in suno.log if n == "audio-stems-create"])
        self.assertIn(("audio-midi", {"id": "Drums1"}), suno.log)
        self.assertFalse([a for n, a in suno.log if a.get("id", "").endswith("2")], "mixed two takes")

    def test_stops_when_midi_turns_out_to_cost(self):
        self.suno_song()
        write_midi(self.path("Synth.mid"), [4, 8], [(0, 120)])
        code, said, suno = self.fetch(midi_price=10)  # says no to everything
        self.assertEqual((code, suno.credits), (1, 1000), said)
        self.assertIn("up to 10 credits for the first part", said)
        self.assertFalse([1 for n, a in suno.log if n == "audio-midi"])
        self.assertFalse(os.path.exists(os.path.join(self.tmp.name, "My Song", "Suno files")))
        code, said, suno = self.fetch("--yes-once", midi_price=10)
        self.assertEqual(code, 0, said)
        self.assertIn("Suno charged 10 credits", said)
        self.assertEqual(suno.credits, 990)

    def test_stops_when_midi_that_fails_costs(self):
        self.suno_song()  # Suno has no MIDI for the first part, and takes credits all the same
        code, said, suno = self.fetch("--yes-once", midi_price=10)
        self.assertEqual(code, 0, said)
        self.assertIn("Suno charged 10 credits", said)
        self.assertEqual(suno.credits, 990)

    def prompt(self, **pick):
        with open(self.path("wish.txt"), "w", encoding="utf-8") as f:
            f.write("=== TITLE ===\nT\n\n=== ANYTHING ELSE ===\n%s\n\n=== WORDS TO SING ===\n%s\n\n=== CHOICES ===\n%s\n" % (pick.pop("own", ""), pick.pop("words", ""), "\n".join("%s=%s" % p for p in pick.items())))
        r = subprocess.run(["dotnet", APP, "--cli", "--prompt", self.path("wish.txt")], capture_output=True, text=True, env=getattr(self, "env", None))
        out, self.said = r.stdout, r.stderr
        parts = re.split(r"^=== (.*) ===\n", out, flags=re.M)
        return out, {k: v.strip() for k, v in zip(parts[1::2], parts[2::2])}

    def test_writes_suno_prompts(self):
        p = subprocess.run(["dotnet", APP, "--cli", "--prompt", "check"], stdout=subprocess.PIPE, text=True)
        self.assertEqual((p.returncode, p.stdout), (0, ""))
        out, p = self.prompt(Genre="Liquid drum and bass", Tempo="172", Key="F minor", Voice="Whispered female", Minutes="4", Extras="Tape-worn, Smooth and clean", own="a [siren] before the drop.", words="One\nline\n\nTwo\n\nThree\n\nFour")
        self.assertTrue(p["STYLE"].startswith("Liquid drum and bass, 172 BPM, F minor, whispered"))
        self.assertIn("deep smooth sub", p["STYLE"])
        dark = self.prompt(Genre="Liquid drum and bass", Mood="Aggressive")[1]
        self.assertIn("deep growling sub", dark["STYLE"])
        self.assertIn("[Kick hard and punchy]", dark["LYRICS"])
        self.assertIn("[172 BPM]\n[F minor]", p["LYRICS"])
        self.assertIn("[A siren before the drop]", p["LYRICS"])
        self.assertIn("A siren before the drop" .lower(), p["STYLE"])
        dark = self.prompt(Genre="Deep tech", Tempo="138", Binaural="Dark and deep")[1]["LYRICS"]
        self.assertIn("[Heartbeat at 69 BPM under the groove]", dark)  # half the tempo
        self.assertIn("22 Hz first, 2 Hz last]\n[Heartbeat alone at the end]\n\n[End]", dark)
        self.assertNotIn("BINAURAL", p["LYRICS"])
        # What the user doesn't want goes in Exclude only, and stays there.
        no = self.prompt(Genre="Deep tech", Voice="Instrumental", own="no vocals and no claps, warm piano but no snare rolls")[1]
        self.assertTrue(no["EXCLUDE"].startswith("vocals, claps, snare rolls"), no["EXCLUDE"])
        self.assertIn("[Warm piano]", no["LYRICS"])
        self.assertNotIn("No vocals", no["LYRICS"] + no["STYLE"])
        choir = self.prompt(Genre="Deep tech", Voice="Instrumental", own="soft female choir")[1]
        self.assertNotIn("vocals", choir["EXCLUDE"])
        self.assertIn("[No lead singer]", choir["LYRICS"])
        for v in ("Wordless voices", "Vocal chops"):
            self.assertNotIn("La la", self.prompt(Genre="Deep tech", Voice=v, words="La la")[1]["LYRICS"])
        rot = self.prompt(Genre="Deep tech", Binaural="Brain rot")[1]
        self.assertNotIn("alone at the end", rot["LYRICS"])  # only one ending
        self.assertNotIn("busy melodies", rot["EXCLUDE"])
        # Arrangements, and words that say where they go.
        song = self.prompt(Genre="Deep tech", Voice="Deep male", Arrangement="With a chorus", words="Verse 1:\nA\n\n[Chorus]\nB\n\nVerse 2\nC\n\nBridge:\nD")[1]["LYRICS"]
        self.assertEqual([l for l in song.split("\n") if l and l[0] != "["], list("ABCBDB"))
        self.assertEqual([l for l in self.prompt(Genre="Deep tech", Voice="Deep male", Arrangement="With a chorus", words="A\n\nB\n\nC")[1]["LYRICS"].split("\n") if l and l[0] != "["], list("ABCBB"))
        mix = self.prompt(Genre="Hard techno", Arrangement="DJ mix")[1]["LYRICS"]
        self.assertTrue("[Mix In]" in mix and "[Drop]" in mix and "[Intro]" not in mix and "easy to mix out]" in mix)
        lengths = {n: self.prompt(Genre="Deep tech", Minutes=n)[1]["LYRICS"] for n in (3, 4, 5, 7)}
        self.assertEqual(len(set(lengths.values())), 4)
        self.assertNotIn("Second Drop", p["LYRICS"])  # only in longer songs
        self.assertEqual([l for l in p["LYRICS"].split("\n") if l and l[0] != "["], ["One", "line", "Two", "Three", "Four"])
        sung = {g.split("\n")[0]: g for g in p["LYRICS"].split("\n\n")}
        self.assertTrue(sung["[Groove]"].endswith("One\nline"))
        self.assertTrue(sung["[Build]"].endswith("]"))
        self.assertNotIn("hiss", p["EXCLUDE"])  # tape has some
        self.assertIn("shimmer", p["EXCLUDE"])
        with open(self.path("wish.txt"), "w") as f:  # what is saved opens again as it was
            f.write(out)
        self.assertEqual(subprocess.run(["dotnet", APP, "--cli", "--prompt", self.path("wish.txt")], stdout=subprocess.PIPE, text=True).stdout, out)

    def test_house_styles_go_deeper(self):
        pick = dict(Genre="Piano house 1990", Mood="Uplifting", Voice="Soulful female", Minutes="6")
        p = self.prompt(**pick)[1]["LYRICS"]
        for part in ("DRUMS", "BASS", "HARMONY", "EFFECTS"):
            self.assertIn("[%s]\n[" % part, p)
        self.assertIn("[Gritty organ-style sub]", p)  # its own mood leaves its words alone
        sung = lambda text: [l for l in text.split("\n") if l and l[0] != "["]
        self.assertEqual(len(sung(p)), 6)  # a verse, and the hook in both drops
        self.assertNotIn(" to 0:40]", p)
        self.assertEqual(sung(self.prompt(words="My own line", **pick)[1]["LYRICS"]), ["My own line"])
        self.assertEqual(sung(self.prompt(**dict(pick, Voice="Instrumental"))[1]["LYRICS"]), [])
        for genre in ("Breakbeat hardcore 1992", "Club trance 2000", "Proto-trance"):  # so do the rave and club styles
            rave = self.prompt(Genre=genre, Voice="Soulful female", Minutes="6")[1]["LYRICS"]
            self.assertIn("[DRUMS]\n[", rave)
            self.assertEqual(len(sung(rave)), 6 if "Second Drop" in rave else 4)
        for genre in ("Italian piano house 1990", "Piano rave and crossover anthems 1990", "Piano rave 1992"):  # the piano leads, and a synth can't take its place
            p = self.prompt(Genre=genre, Voice="Soulful female", Minutes="5")[1]
            self.assertLess(p["STYLE"].index("piano", len(genre)), p["STYLE"].index("kick"))
            self.assertIn("synth leads", p["EXCLUDE"])
        for genre in ("Darkside jungle", "Tribal jungle 1993", "Amen jungle 1994", "Ragga jungle 1994", "Piano jungle 1994", "Atmospheric jungle 1995"):  # the breaks lead, and no mood changes the sounds
            usual, chaotic, happy = (self.prompt(Genre=genre, Voice="Instrumental", Minutes="5", **m)[1] for m in ({}, dict(Mood="Chaotic"), dict(Mood="Happy")))
            for part in ("DRUMS", "INSTRUMENTS"):
                of = lambda p: p["LYRICS"].split("[%s]" % part)[1].split("\n\n")[0]
                self.assertEqual(of(usual), of(chaotic))
                self.assertEqual(of(usual), of(happy))
            self.assertIn("Chaotic", chaotic["STYLE"])
            self.assertLess(usual["STYLE"].index("break", len(genre)), usual["STYLE"].index("bass"))
            self.assertIn("half-time beat", usual["EXCLUDE"])
        self.assertIn("Run the sound, run it (Run it)", sung(self.prompt(Genre="Ragga jungle 1994", Voice="Ragga MC", Minutes="5")[1]["LYRICS"]))
        for genre in ("Piano house 1990", "Deep tech"):  # a diva brings her own words, whether the genre has any or not
            diva = self.prompt(Genre=genre, Voice="Gospel diva", Minutes="5")[1]
            self.assertIn("Raise it up, raise it up (Raise it up)", sung(diva["LYRICS"]))
            self.assertIn("huge church-trained female gospel diva", diva["STYLE"])
            self.assertNotIn("Raise it up", self.prompt(Genre=genre, Voice="Gospel diva", words="My own line")[1]["LYRICS"])
        timed = self.prompt(Extras="Timings and mix notes", **pick)[1]["LYRICS"]
        self.assertIn("[Intro]\n[0:00 to 0:40]", timed)
        self.assertIn("[Outro]\n[5:20 to 6:00]", timed)

    def own(self, **o):
        p = subprocess.run(["dotnet", APP, "--cli", "--own"] + ["%s=%s" % f for f in o.items()], stdout=subprocess.PIPE, text=True, env=self.env)
        return p.returncode, p.stdout.strip()

    def test_adds_own_choices(self):
        self.env = {**os.environ, "HOME": self.tmp.name, "XDG_CONFIG_HOME": self.path("config")}
        os.makedirs(self.path("config"))
        file = os.path.join(self.path("config"), "Suno to Ableton", "my choices.txt")
        self.assertEqual(self.own(Kind="mood", Name="Rainy, [night]", Words="rain-soaked, {lonely}.", Like="Aggressive"), (0, "Rainy night"))
        self.assertEqual(self.own(Kind="voice", Name="Raspy", Words="raspy female, close and quiet"), (0, "Raspy"))
        self.assertEqual(self.own(Kind="extra", Name="Church bells", Words="far away church bells"), (0, "Church bells"))
        garage = dict(Kind="genre", Name="UK garage", Bpm="132", Key="D minor", Mood="Rainy night", Words="shuffled drums, warm = wobbly bass, bright organ", Exclude="heavy guitars, drums")
        self.assertEqual(self.own(**garage), (0, "UK garage"))
        for wrong in [dict(Name="uk GARAGE"), dict(Name="deep tech"), dict(Name=" [] "), dict(Name="A", Bpm="fast"), dict(Name="A", Words=" , ")]:
            self.assertEqual(self.own(**{**garage, **wrong})[0], 1, wrong)
        p = subprocess.run(["dotnet", APP, "--cli", "--prompt", "check"], stdout=subprocess.PIPE, text=True, env=self.env)
        self.assertEqual((p.returncode, p.stdout), (0, ""))  # own choices with all the others, too
        out, p = self.prompt(Genre="UK garage", Mood="Rainy night", Voice="Raspy", Minutes="7", Extras="Church bells", words="Hello")
        self.assertTrue(p["STYLE"].startswith("UK garage, 132 BPM, D minor, raspy female, close and quiet vocal. Shuffled drums, warm = wobbly bass, bright organ. Rain-soaked, lonely mood."), p["STYLE"])
        self.assertIn("[Warm = wobbly bass]", p["LYRICS"])  # just as typed
        self.assertIn("[Far away church bells]", p["LYRICS"])
        self.assertIn("\nHello", p["LYRICS"])
        self.assertEqual(p["EXCLUDE"], "heavy guitars")  # the drums were asked for
        self.assertIn("[Raw = wobbly bass]", self.prompt(Genre="UK garage", Mood="Aggressive")[1]["LYRICS"])
        self.assertIn("[Kick hard and punchy]", self.prompt(Genre="Liquid drum and bass", Mood="Rainy night")[1]["LYRICS"])
        # chopped vocals can't be completely instrumental
        self.assertEqual(self.own(**{**garage, "Name": "2-step", "Words": "chopped vocals", "before": "UK garage"}), (0, "2-step"))
        p = self.prompt(Genre="2-step", Voice="Instrumental")[1]
        self.assertNotIn("nstrumental", p["LYRICS"] + p["STYLE"])
        self.assertNotIn("vocals", p["EXCLUDE"])
        self.own(Kind="mood", Name="Wet", Words="wet", before="Rainy night")
        with open(file, encoding="utf-8-sig") as f:
            text = f.read()
        self.assertNotIn("UK garage", text)
        self.assertIn("mood=Wet", text)
        with open(file, "w") as f:  # changed by hand, with mistakes
            f.write("oops\n" + text + "\nrubbish\n[extra] Empty\n")
        self.own(Kind="voice", before="Raspy")
        with open(file, encoding="utf-8-sig") as f:
            text = f.read()
        self.assertNotIn("Raspy", text)
        self.assertIn("Church bells", text)
        self.assertEqual(len(os.listdir(os.path.dirname(file))), 2)  # the one with mistakes was kept

    @unittest.skipUnless(shutil.which("node"), "needs Node")
    def test_web_page_writes_the_same_prompts(self):
        self.env = {**os.environ, "HOME": self.tmp.name, "XDG_CONFIG_HOME": self.path("config")}
        os.makedirs(self.path("config"))
        mine = [dict(kind="mood", name="Rainy [night]", words="rain-soaked, {lonely}.", like="Aggressive"),
                dict(kind="voice", name="Raspy", words="raspy female, close", exclude="autotune"),
                dict(kind="extra", name="Choir", words="far away choir, bells"),
                dict(kind="genre", name="UK garage", bpm="0132", key="D minor", mood="Rainy night", words="shuffled soft drums, warm = bass\nbright organ", exclude="guitars, drums"),
                dict(kind="binaural", name="Circles", words="10 Hz pulse, slow circles"),
                dict(kind="genre", name="2-step", bpm="130", mood="Gone", words="chopped vocals")]
        for o in mine:
            code, said = self.own(**{k.capitalize(): v for k, v in o.items()})
            self.assertEqual(code, 0, said)
        with open(os.path.join(os.path.dirname(__file__), "..", "src", "options.txt"), encoding="utf-8") as f:
            names = re.findall(r"^\[(\w+)\] (.+)$", f.read(), re.M)
        of = lambda kind: [n for k, n in names if k == kind]
        extras, genres, moods, voices = of("extra") + ["Choir"], of("genre") + ["UK garage", "2-step"], of("mood") + ["Rainy night"], of("voice") + ["Raspy"]
        binaural = of("binaural") + ["Circles", ""]
        wishes = [dict(genre=g, mood=moods[(i + j * 3) % len(moods)], voice=voices[(i + j) % len(voices)], minutes=3 + (i + j) % 6, binaural=binaural[(i + j * 2) % len(binaural)], arrangement=["With a chorus", "Usual", "DJ mix", "", "With a chorus"][(i + j) % 5], bpm="" if j else "141", key="" if j else "F# minor",
                       extras=extras[i % 5:i % 5 + j * 4], own=["", " a [siren], before the drop., ", "no vocals or Drums; deep\nbass. Rain without thunder, no more than two chords", "Don\u2019t use claps and soft choir with no reverb"][(i + j) % 4], words=["One\nline\n\nTwo\n \nThree\n\nFour\n\nFive\n\nSix\n\nSeven", "Chorus:\nHook\n\nVerse 1\nA\n\nB\n\nBridge\nC\n\n[Chorus 2]\nHook 2", "vocals only", "Verse\nA\n\nB"][(i + j * 3) % 4])
                  for i, g in enumerate(genres) for j in range(4)]
        wishes += [dict(wishes[0], genre=g, mood=m, own="", extras=[]) for g in ("UK garage", "Hard techno", "Ambient") for m in moods]
        wishes += [dict(wishes[0], genre=g, mood=m, voice=v, minutes=n, arrangement=a, own="", words="", extras=["Timings and mix notes"][:n % 2])
                   for g, m in (("Piano house 1990", "Uplifting"), ("Speed garage 1997", "Sad")) for v in ("Deep male", "Vocal chops", "Husky diva") for n, a in ((3, ""), (7, ""), (5, "With a chorus"), (8, "DJ mix"))]
        for i, w in enumerate(wishes):
            w["model"] = ["", "v6.1", "v6.1-wild", "v6.1 Max", "v6.1-wild Max", "gone"][i % 6]
        sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "web"))
        import make
        page = make.page()
        with open(os.path.join(os.path.dirname(make.__file__), "Suno prompt writer.html"), encoding="utf-8") as f:
            self.assertEqual(f.read(), page, "run web/make.py")
        script = "const options=%s,mine=[];\n%s\nlet b=PromptBook(options,mine);for(const o of %s){const c=b.clean(o);const w=b.wrong(c,null);if(w)throw w;mine.push(c)}\nconsole.log(JSON.stringify(%s.map(w=>({...b.write(w),many:b.crowded(w)}))))" % (
            json.dumps(re.search(r'id="options">(.*?)</script>', page, re.S).group(1)), re.search(r'<script id="core">(.*?)</script>', page, re.S).group(1), json.dumps(mine), json.dumps(wishes))
        with open(self.path("page.js"), "w", encoding="utf-8") as f:
            f.write(script)
        out = subprocess.run(["node", self.path("page.js")], stdout=subprocess.PIPE, text=True, check=True).stdout
        for m in ("Happy", "Sad", "Depressed", "Chaotic"):  # the feelings that were asked for
            self.assertIn(m, moods)
        crowded = set()
        for w, web in zip(wishes, json.loads(out)):
            many = web.pop("many")
            crowded.add(many)
            app = self.prompt(Genre=w["genre"], Mood=w["mood"], Voice=w["voice"], Minutes=w["minutes"], Binaural=w["binaural"], Arrangement=w["arrangement"], Model=w.get("model", ""), Tempo=w["bpm"], Key=w["key"], Extras=", ".join(w["extras"]), own=w["own"], words=w["words"])[1]
            self.assertEqual({k.upper(): v.strip() for k, v in web.items()}, {k: app[k] for k in ("LYRICS", "STYLE", "EXCLUDE", "SETTINGS")}, w)
            self.assertEqual("Many options" in self.said, many, w)
        self.assertEqual(crowded, {True, False})

    def test_sends_a_prompt_to_suno(self):
        out, p = self.prompt(Genre="Deep tech", Tempo="138", Key="G minor", Mood="Dark and warm", Voice="Instrumental", Minutes="7", own='a "quoted" caf\u00e9')
        wish = self.path("wish.txt")
        code, said, suno = self.fetch(make=wish)
        self.assertEqual((code, suno.credits), (1, 1000), said)
        self.assertIn("2 versions", said)
        self.assertIn("(you have 1,000)", said)
        self.assertNotIn("audio-create", [n for n, a in suno.log])
        code, said, suno = self.fetch("--yes", make=wish, drop=2)  # the line goes dead just as it is sent
        self.assertEqual((code, suno.credits), (0, 980), said)
        self.assertIn("Made: T https://suno.com/song/new1\nMade: T https://suno.com/song/new2", said)
        sent = [a for n, a in suno.log if n == "audio-create"][0]
        self.assertEqual((sent["lyrics"], sent["style"], sent["negative_style"], sent["title"]), (p["LYRICS"], p["STYLE"], p["EXCLUDE"], "T"))
        self.assertEqual((sent["duration"], sent["controls"]), (360, {"variety": 0, "weirdness": 0.35, "style_influence": 0.7}))
        self.assertNotIn("description", sent)  # or Suno would write its own
        self.assertEqual((sent["model"], "max_mode" in sent), ("v6.1", False))
        self.assertNotIn("Max Mode", said)
        self.assertNotIn("workspace", said + str(suno.log))
        code, said, suno = self.fetch("--yes", "--workspace", "Night drives", make=wish)
        self.assertEqual(code, 0, said)
        self.assertEqual(said.count("Sign in at "), 1)  # once more, for the workspaces
        self.assertIn("library:write", urllib.parse.unquote(said))
        self.assertIn("Workspace: Old, 3\nWorkspace: Night drives, 10", said)
        self.assertIn("It goes into your workspace Night drives.", said)
        self.assertEqual([a["workspace_id"] for n, a in suno.log if n == "audio-create"], ["w2"])
        code, said, suno = self.fetch("--yes", "--workspace", "Gone", make=wish)  # nothing is sent, so nothing is charged
        self.assertEqual((code, suno.credits), (1, 1000), said)
        self.assertIn("no workspace called Gone", said)
        wish = self.prompt(Genre="Deep tech", Model="v6.1-wild Max")[1]
        self.assertIn("Model: v6.1-wild Max\n", wish["SETTINGS"])
        wish = self.path("wish.txt")
        code, said, suno = self.fetch("--yes", make=wish)
        self.assertIn("Max Mode is on, which costs more", said)
        sent = [a for n, a in suno.log if n == "audio-create"][0]
        self.assertEqual((sent["model"], sent["max_mode"]), ("v6.1-wild", True))
        self.prompt(Genre="Deep tech", Tempo="138", Key="G minor", Model="made up")
        code, said, suno = self.fetch("--yes", make=wish, lacks="generate_music")
        self.assertEqual((code, said.count("Sign in at "), suno.credits), (0, 1, 980), said)  # signs in for it and carries on
        code, said, suno = self.fetch("--yes", make=wish, lacks="profile:read")
        self.assertIn("doesn't let this app do that", said)  # asked for and refused, so no use signing in again
        code, said, suno = self.fetch("--yes", make=wish, refuse=True)
        self.assertEqual(code, 1)
        self.assertIn("Style is not allowed", said)

    def test_covers_a_song(self):
        out, p = self.prompt(Genre="Deep tech", Minutes="4", **{"Weirdness": "20", "Style Influence": "0", "Audio Influence": "65"})
        self.assertIn("Weirdness: 20%\nStyle Influence: 0%\nLength: 4:00", p["SETTINGS"])  # Audio Influence needs a song
        wish = self.path("wish.txt")
        code, said, suno = self.fetch("--cover", "my song", make=wish)
        self.assertEqual((code, suno.credits), (1, 1000), said)
        self.assertIn('make a cover of "My Song"', said)
        self.assertIn("Found: My Song\n", said)
        self.assertNotIn("Found: My Song (", said)
        code, said, suno = self.fetch("--yes", "--cover", "my song", make=wish)
        self.assertEqual((code, suno.credits), (0, 980), said)
        self.assertIn("Words: Made-up line / Another one /  / Sing it (hey)\n", said)
        sent = [a for n, a in suno.log if n == "audio-covers-create"][0]
        self.assertEqual((sent["id"], sent["lyrics"], sent["style"], sent["negative_style"]), ("full", p["LYRICS"], p["STYLE"], p["EXCLUDE"]))
        self.assertEqual(sent["controls"], {"variety": 0, "weirdness": 0.2, "style_influence": 0, "audio_influence": 0.65})
        self.assertEqual((sent["duration"], "duration_strict" in sent), (240, False))  # covers don't know that one
        self.assertNotIn("audio-create", [n for n, a in suno.log])
        # Songs by others: liked ones by title or maker, and links, short ones too.
        for look in ("night", "someone", "https://suno.com/song/%s?sh=x" % ELSE_ID, "suno.com/s/short"):
            code, said, suno = self.fetch("--cover", look, make=wish)
            self.assertIn("Found: Night Drive by someone\n", said)
            self.assertIn('make a cover of "Night Drive"', said)
        code, said, suno = self.fetch("--cover", "https://suno.com/@someone", make=wish)
        self.assertIn("doesn't lead to a song", said)
        code, said, suno = self.fetch("--yes", "--cover", "night", make=wish, closed=True)
        self.assertEqual((code, suno.credits), (1, 1000), said)
        self.assertIn("doesn't allow a cover", said)
        # Suno refuses words that it takes for someone else's. The app shows them, and says whether that cost anything.
        self.prompt(Genre="Deep tech", Voice="Soulful female", words="Made-up line\n\nAnother one")
        code, said, suno = self.fetch("--yes", "--cover", "my song", make=wish, refuse="Your lyrics contain copyrighted material. Please change it and try again.")
        self.assertEqual(code, 1, said)
        self.assertIn("The words it was sent:\n\nMade-up line\nAnother one\n\n", said)
        self.assertIn("from 1,000 to 980", said)
        # An instrumental never sends any words, even when some are typed.
        self.prompt(Genre="Deep tech", Voice="Instrumental", words="Made-up line\n\nAnother one")
        code, said, suno = self.fetch("--yes", "--cover", "my song", make=wish)
        self.assertNotIn("Made-up", [a for n, a in suno.log if n == "audio-covers-create"][0]["lyrics"])
        # A cover with vocal chops chops the song's own words, not the genre's.
        self.prompt(Genre="Acid house 1988", Voice="Vocal chops", words='"Made-up line"\n"Another one"')
        code, said, suno = self.fetch("--yes", "--cover", "my song", make=wish)
        self.assertIn("[Chop these words: Made-up line, Another one]", [a for n, a in suno.log if n == "audio-covers-create"][0]["lyrics"])
        # Without a cover there is nothing for Audio Influence to work on, and Suno refuses it.
        code, said, suno = self.fetch("--yes", make=wish)
        self.assertNotIn("audio_influence", [a for n, a in suno.log if n == "audio-create"][0]["controls"])

    def test_makes_a_song_longer(self):
        code, said, suno = self.fetch("--longer", "6.13")
        self.assertEqual((code, suno.credits), (1, 1000), said)
        self.assertIn("Original: 373\n", said)
        self.assertIn("from 1:05 to about 6:13", said)
        code, said, suno = self.fetch("--yes", "--longer", "6:13")
        self.assertEqual((code, suno.credits), (0, 980), said)
        sent = [a for n, a in suno.log if n == "audio-extensions-create"][0]
        self.assertEqual((sent["id"], sent["continue_at"], sent["duration"], sent["style"], sent["model"], "lyrics" in sent), ("full", 40.9, 332, "Some style", "v6.1", False))
        self.assertEqual([a["id"] for n, a in suno.log if n == "audio-full-song"], ["part1", "part2"])
        self.assertIn("Longer: T https://suno.com/song/whole-part1\nLonger: T https://suno.com/song/whole-part2", said)
        for length, why in (("1:00", "already"), ("9", "6 minutes at a time")):
            code, said, suno = self.fetch("--yes", "--longer", length)
            self.assertEqual((code, suno.credits), (1, 1000), said)
            self.assertIn(why, said)

    def test_never_overwrites(self):
        write_wav(self.path("Drums.wav"), [b / 2 for b in range(60)], 31)
        self.convert("--bpm", "120", self.src)
        self.convert("--bpm", "120", self.src)
        self.assertTrue(os.path.isfile(os.path.join(self.tmp.name, "My Song Project 2", "My Song 2.als")))

    def test_bad_input_leaves_nothing_behind(self):
        self.assertIn("No Suno stems", self.convert(ok=False))
        with open(self.path("Drums.wav"), "wb") as f:
            f.write(b"not audio")
        self.assertIn("not a normal WAV", self.convert(ok=False))
        self.assertEqual(os.listdir(self.tmp.name), ["My Song"])


if __name__ == "__main__":
    if not LIVE_SET:
        sys.exit("Set LIVE_SET to Quick Start Song.als or DefaultLiveSet.als from Live 12.")
    unittest.main()
