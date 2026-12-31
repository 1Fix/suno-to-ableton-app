using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SunoToAbleton
{
    /// <summary>A folder of songs on suno.com.</summary>
    class SunoSpace { public string Id = "", Name = ""; public int Songs; }

    class SunoSong
    {
        public string Id, Title, Made, Page;
        /// <summary>Who made it, when that isn't the user, and the lyrics, when the song was asked for by itself.</summary>
        public string By = "", Lyrics = "";
        public double Seconds;
    }

    /// <summary>Suno took the words for someone else's lyrics, so it makes no song with them.</summary>
    class WordsRefused : IOException { public WordsRefused(string why) : base(why) { } }

    /// <summary>
    /// Fetches the user's own songs through Suno's official connection for assistants and apps (MCP). The user signs in on Suno's
    /// own page in their browser, so this app never sees a password. Nothing that costs credits happens without asking.
    /// </summary>
    class SunoLibrary
    {
        // Only a server on this same computer can stand in for Suno's, for the tests.
        static readonly string test = Environment.GetEnvironmentVariable("SUNO_TEST_SERVER");
        static readonly bool testing = test != null && Regex.IsMatch(test, @"^http://127\.0\.0\.1:\d+$");
        static readonly string api = testing ? test : "https://api.suno.com";
        static readonly string address = api + "/mcp";
        const string Usual = "api:v0 profile:read library:read library:search download credits:spend offline_access";

        readonly Func<bool> stopped;
        readonly HttpClient web = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(3) }, files = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        string access, refresh, client, tokens, session, scopes = Usual;
        int calls;

        public SunoLibrary(Func<bool> stopped) { this.stopped = stopped; Restore(); }

        public bool SignedIn { get { return refresh != null || access != null; } }

        void Check() { if (stopped()) throw new OperationCanceledException("Stopped."); }
        void Wait(double seconds) { for (double t = 0; t < seconds; t += 0.2) { Check(); Thread.Sleep(200); } }

        // ---- Signing in

        /// <summary>Opens Suno's sign-in page in the browser.</summary>
        public Action<string> Browse;

        public void SignIn()
        {
            Json found = Get(api + "/.well-known/oauth-protected-resource/mcp");
            string server = Ours(found["authorization_servers"][0].Text);
            var u = new Uri(server);
            Json about;
            const string known = "/.well-known/oauth-authorization-server";
            try { about = Get(server.TrimEnd('/') + known); } // where Suno has it
            catch (IOException) { about = Get(u.GetLeftPart(UriPartial.Authority) + known + u.AbsolutePath.TrimEnd('/')); } // where the standard has it
            string authorize = Ours(about["authorization_endpoint"].Text), register = Ours(about["registration_endpoint"].Text);
            tokens = Ours(about["token_endpoint"].Text);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                string back = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/callback";
                Json made = Send(register, new StringContent("{\"client_name\":\"Suno to Ableton\",\"redirect_uris\":[" + Json.Quote(back) + "],\"grant_types\":[\"authorization_code\",\"refresh_token\"],\"response_types\":[\"code\"],\"token_endpoint_auth_method\":\"none\",\"scope\":" + Json.Quote(scopes) + "}", Encoding.UTF8, "application/json"));
                client = made["client_id"].Text;
                string secret = Random64(48), state = Random64(24), challenge;
                using (var sha = SHA256.Create()) challenge = Url64(sha.ComputeHash(Encoding.ASCII.GetBytes(secret)));
                Browse(authorize + "?" + Form("response_type", "code", "client_id", client, "redirect_uri", back, "scope", scopes, "state", state, "code_challenge", challenge, "code_challenge_method", "S256", "resource", address));
                string code = Answer(listener, state);
                Keep(Send(tokens, new FormUrlEncodedContent(Pairs("grant_type", "authorization_code", "code", code, "redirect_uri", back, "client_id", client, "code_verifier", secret, "resource", address))));
            }
            finally { listener.Stop(); }
        }

        /// <summary>Waits for the browser to come back from Suno's page with a code.</summary>
        string Answer(TcpListener listener, string state)
        {
            DateTime until = DateTime.UtcNow.AddMinutes(10);
            while (true)
            {
                while (!listener.Pending())
                {
                    if (DateTime.UtcNow > until) throw new IOException("Nobody signed in to Suno within ten minutes. Try again when you're ready.");
                    Wait(0.2);
                }
                using (TcpClient c = listener.AcceptTcpClient())
                using (NetworkStream s = c.GetStream())
                {
                    s.ReadTimeout = 5000;
                    string line;
                    try { line = new StreamReader(s, Encoding.ASCII, false, 1024, true).ReadLine(); } catch (IOException) { continue; } // a browser can open a line it never uses
                    Match m = Regex.Match(line ?? "", @"^GET /callback\?(\S*) ");
                    var q = m.Success ? m.Groups[1].Value.Split('&').Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' '))) : null;
                    bool ours = q != null && q.ContainsKey("state") && q["state"] == state, good = ours && q.ContainsKey("code");
                    string page = "<!doctype html><meta charset=utf-8><title>Suno to Ableton</title><body style=\"background:#17181b;color:#f2f3f5;font:18px 'Segoe UI',sans-serif;display:grid;place-items:center;height:90vh\"><p>" + (good ? "You're signed in. Go back to Suno to Ableton." : "Suno didn't sign you in. Go back to Suno to Ableton and try again.");
                    byte[] body = Encoding.UTF8.GetBytes(page), head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (good ? "200 OK" : "400 Bad Request") + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                    try { s.Write(head, 0, head.Length); s.Write(body, 0, body.Length); } catch (IOException) { }
                    if (good) return q["code"];
                    if (ours) throw new IOException("Suno didn't sign you in" + (q.ContainsKey("error") ? " (" + q["error"].Replace('_', ' ') + ")." : "."));
                }
            }
        }

        void Keep(Json answer)
        {
            if (answer["access_token"].Text == null) throw new IOException("Suno didn't finish the sign-in. Try again.");
            access = answer["access_token"].Text;
            refresh = answer["refresh_token"].Text ?? refresh;
            session = null;
            Save();
        }

        public void SignOut()
        {
            access = refresh = client = tokens = session = null;
            liked = null;
            if (File.Exists(Kept)) File.Delete(Kept);
        }

        static string Kept { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Suno to Ableton", "suno sign-in.dat"); } }

#if WINDOW
        /// <summary>Kept locked with Windows' own protection, so that only this user on this PC can open it.</summary>
        void Save()
        {
            if (refresh == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Kept));
            File.WriteAllBytes(Kept, ProtectedData.Protect(Encoding.UTF8.GetBytes(client + "\n" + tokens + "\n" + refresh + "\n" + scopes), null, DataProtectionScope.CurrentUser));
        }

        void Restore()
        {
            try
            {
                if (!File.Exists(Kept)) return;
                string[] parts = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Kept), null, DataProtectionScope.CurrentUser)).Split('\n');
                if (parts.Length != 4 || !Usual.Split(' ').All(parts[3].Split(' ').Contains)) return; // from a version that asked for less: sign in again
                client = parts[0]; tokens = Ours(parts[1]); refresh = parts[2]; scopes = parts[3];
            }
            catch (Exception) { client = tokens = refresh = null; } // then the user signs in again
        }
#else
        void Save() { }
        void Restore() { }
#endif

        /// <summary>Sign-in details only ever go to Suno.</summary>
        static string Ours(string url)
        {
            Uri u;
            if (url != null && Uri.TryCreate(url, UriKind.Absolute, out u) && (testing ? url.StartsWith(test + "/") : u.Scheme == "https" && u.Host.EndsWith(".suno.com"))) return url;
            throw new IOException("Suno's sign-in has moved to somewhere this app doesn't know, so it stopped.");
        }

        static string Random64(int bytes) { var b = new byte[bytes]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return Url64(b); }
        static string Url64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        static IEnumerable<KeyValuePair<string, string>> Pairs(params string[] x) { for (int i = 0; i < x.Length; i += 2) yield return new KeyValuePair<string, string>(x[i], x[i + 1]); }
        static string Form(params string[] x) { return string.Join("&", Pairs(x).Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value))); }

        Json Get(string url) { return Send(url, null); }

        Json Send(string url, HttpContent content)
        {
            using (var ask = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, url) { Content = content })
            {
                ask.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using (HttpResponseMessage r = Go(web, ask))
                {
                    string text = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (!r.IsSuccessStatusCode) throw new IOException("Suno's sign-in didn't work (" + (int)r.StatusCode + "). It may not accept this app yet, or be busy.");
                    return Json.Read(text);
                }
            }
        }

        static HttpResponseMessage Go(HttpClient by, HttpRequestMessage ask)
        {
            try { return by.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult(); }
            catch (HttpRequestException e) { throw new IOException("Can't reach Suno. Check the internet connection and try again.", e); }
            catch (System.Threading.Tasks.TaskCanceledException) { throw new IOException("Suno took too long to answer. Try again in a moment."); }
        }

        // ---- Asking Suno for things

        class NotSignedIn : Exception { }

        Json Ask(string method, string parameters, bool answered = true)
        {
            int id = ++calls;
            string body = "{\"jsonrpc\":\"2.0\"" + (answered ? ",\"id\":" + id : "") + ",\"method\":" + Json.Quote(method) + ",\"params\":" + parameters + "}";
            using (var ask = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(body, Encoding.UTF8, "application/json") })
            {
                ask.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                ask.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                if (method != "initialize") ask.Headers.Add("MCP-Protocol-Version", "2025-06-18");
                if (!string.IsNullOrEmpty(session)) ask.Headers.Add("Mcp-Session-Id", session);
                using (HttpResponseMessage r = Go(web, ask))
                {
                    if (r.StatusCode == HttpStatusCode.Unauthorized) { access = null; throw new NotSignedIn(); }
                    if (r.StatusCode == HttpStatusCode.NotFound && !string.IsNullOrEmpty(session)) { session = null; throw new NotSignedIn(); } // Suno ended this visit
                    if ((int)r.StatusCode == 429) return null;
                    if (!r.IsSuccessStatusCode) throw new IOException("Suno couldn't answer (" + (int)r.StatusCode + "). Try again in a moment.");
                    if (method == "initialize") { IEnumerable<string> v; session = r.Headers.TryGetValues("Mcp-Session-Id", out v) ? v.First() : ""; }
                    if (!answered) return null;
                    bool stream = r.Content.Headers.ContentType != null && r.Content.Headers.ContentType.MediaType == "text/event-stream";
                    using (var read = new StreamReader(r.Content.ReadAsStreamAsync().GetAwaiter().GetResult(), Encoding.UTF8))
                    {
                        if (!stream) return Json.Read(read.ReadToEnd());
                        var data = new StringBuilder();
                        string line;
                        while ((line = read.ReadLine()) != null)
                        {
                            if (line.StartsWith("data:")) data.Append(line.Substring(5).TrimStart());
                            else if (line == "" && data.Length > 0)
                            {
                                Json m = Json.Read(data.ToString());
                                if (m["id"].Number == id && m["method"].Text == null) return m;
                                data.Clear();
                            }
                        }
                        if (data.Length > 0) return Json.Read(data.ToString());
                    }
                    throw new IOException("Suno's answer broke off. Try again.");
                }
            }
        }

        Json Call(string tool, string arguments)
        {
            for (int round = 0, busy = 0, broken = 0; ;)
            {
                Check();
                try
                {
                    if (access == null) Refresh();
                    if (session == null)
                    {
                        Ask("initialize", "{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"Suno to Ableton\",\"version\":\"0.4\"}}");
                        Ask("notifications/initialized", "{}", false);
                    }
                    Json m = Ask("tools/call", "{\"name\":" + Json.Quote(tool) + ",\"arguments\":" + arguments + "}");
                    Json said = m == null ? null : m["result"]["structuredContent"].IsObject ? m["result"]["structuredContent"] : Json.Try(m["result"]["content"][0]["text"].Text);
                    if (m == null || said["reason"].Text == "rate_limited" || said["code"].Text == "rate_limited")
                    {
                        if (++busy > 8) throw new IOException("Suno is asking to slow down. Try again in a few minutes.");
                        Wait(5 * busy);
                        continue;
                    }
                    string all = (m["error"]["message"].Text ?? "") + (m["result"]["isError"].True ? m["result"]["content"][0]["text"].Text : "") + (said["id"].Text == null ? " " + said["error"].Text + " " + said["message"].Text : "");
                    Match lacks = Regex.Match(all, @"lacks (?:a required scope: |the )([a-z_]+(:[a-z0-9_]+)?)");
                    if (lacks.Success && scopes.Split(' ').Contains(lacks.Groups[1].Value)) throw new IOException("Suno doesn't let this app do that (" + lacks.Groups[1].Value + ").");
                    if (lacks.Success)
                    {
                        // Asked for only now, by those who use what needs it. The user says yes on Suno's own page.
                        SignOut();
                        scopes += " " + lacks.Groups[1].Value;
                        SignIn();
                        continue;
                    }
                    if (m["error"].IsObject) throw new IOException("Suno couldn't do that: " + m["error"]["message"].Text);
                    if (m["result"]["isError"].True || said["error"].Text != null && said["id"].Text == null) throw new IOException(Reason(said, m["result"]["content"][0]["text"].Text));
                    return said;
                }
                // Asking again is safe: a song is only ever unlocked once, and a split carries the same key.
                catch (IOException e) when (e.InnerException is HttpRequestException && broken < 2) { broken++; Wait(1); }
                catch (NotSignedIn)
                {
                    if (++round > 2) { SignOut(); throw new IOException("Suno signed you out. Press Get from Suno to sign in again."); }
                }
            }
        }

        void Refresh()
        {
            if (refresh == null) throw new IOException("Sign in to Suno first.");
            try { Keep(Send(Ours(tokens), new FormUrlEncodedContent(Pairs("grant_type", "refresh_token", "refresh_token", refresh, "client_id", client, "resource", address)))); }
            catch (IOException e) { if (e.Message.Contains("(400)") || e.Message.Contains("(401)")) { SignOut(); throw new IOException("Suno signed you out. Press Get from Suno to sign in again."); } throw; }
        }

        const string NotAllowed = "Suno says this account may not do that.";

        static string Reason(Json said, string text)
        {
            switch (said["reason"].Text)
            {
                case "quota_exhausted": return "You don't have enough Suno credits or downloads left for this.";
                case "plan_required": return "Your Suno plan doesn't include this.";
                case "daily_limit_exceeded": return "You've reached Suno's limit for today. It works again tomorrow.";
                case "no_permission": return NotAllowed;
                case "invalid_asset": return "Suno can't find that song any more.";
            }
            return "Suno couldn't do that: " + (said["error"].Text ?? said["message"].Text ?? text ?? "no reason given");
        }

        // ---- Songs

        const string PartNames = "Lead Vocals|Backing Vocals|Vocals|Drums|Bass|Guitar|Keyboard|Percussion|Strings|Synth|FX|Brass|Woodwinds|Other|Instrumental";
        static readonly Regex StemTitle = new Regex(@"^(?<song>.*) \((?<part>" + PartNames + @")\)$", RegexOptions.IgnoreCase);

        static SunoSong Song(Json s) { return new SunoSong { Id = s["id"].Text, Title = (s["title"].Text ?? "").Trim(), Made = s["created_at"].Text ?? "", Page = s["song_url"].Text, Seconds = s["metadata"]["duration"].Number }; }

        IEnumerable<SunoSong> Pages(string query, int pages)
        {
            string cursor = null;
            for (int p = 0; p < pages; p++)
            {
                Json page = Call(query == null ? "library-list" : "library-search", "{\"limit\":50" + (query == null ? "" : ",\"query\":" + Json.Quote(query.Length > 200 ? query.Substring(0, 200) : query)) + (cursor == null ? "" : ",\"cursor\":" + Json.Quote(cursor)) + "}");
                foreach (Json s in page["items"].Items) if (s["status"].Text == "complete" && s["id"].Text != null) yield return Song(s);
                cursor = page["next_cursor"].Text;
                if (cursor == null) yield break;
            }
        }

        /// <summary>The user's workspaces, the ones used last first.</summary>
        public List<SunoSpace> Spaces(string query = null)
        {
            var found = new List<SunoSpace>();
            string cursor = null;
            for (int p = 0; p < 20; p++)
            {
                var asked = new List<string>();
                if (query != null) asked.Add("\"query\":" + Json.Quote(query));
                if (cursor != null) asked.Add("\"cursor\":" + Json.Quote(cursor));
                Json page = Call("workspaces-list", "{" + string.Join(",", asked) + "}");
                foreach (Json s in page["workspaces"].Items) if (s["id"].Text != null) found.Add(new SunoSpace { Id = s["id"].Text, Name = (s["name"].Text ?? "").Trim(), Songs = (int)s["clip_count"].Number });
                cursor = page["next_cursor"].Text;
                if (cursor == null) break;
            }
            return found;
        }

        /// <summary>The user's newest songs, or the ones that match some words. Stems are left out, since they come along with their song.</summary>
        public List<SunoSong> Songs(string query) { return Pages(string.IsNullOrWhiteSpace(query) ? null : query.Trim(), 8).Where(s => !StemTitle.IsMatch(s.Title)).Take(60).ToList(); }

        /// <summary>Songs to make a cover of: the user's own first, then ones by others that they liked. Or the one that a Suno link leads to.</summary>
        public List<SunoSong> Coverable(string query)
        {
            query = (query ?? "").Trim();
            if (Regex.IsMatch(query, @"^(https?://)?(www\.)?suno\.com/", RegexOptions.IgnoreCase)) return new List<SunoSong> { One(Linked(query)) };
            List<SunoSong> mine = Songs(query);
            if (liked == null)
            {
                var found = new List<SunoSong>();
                string cursor = null;
                for (int p = 0; p < 6; p++)
                {
                    Json page = Call("library-liked", "{\"limit\":50" + (cursor == null ? "" : ",\"cursor\":" + Json.Quote(cursor)) + "}");
                    foreach (Json s in page["items"].Items) if (s["status"].Text == "complete" && s["id"].Text != null) { SunoSong song = Song(s); song.By = s["handle"].Text ?? ""; found.Add(song); }
                    cursor = page["next_cursor"].Text;
                    if (cursor == null) break;
                }
                string me = Me();
                liked = found.Where(s => s.By != "" && s.By != me).ToList();
            }
            string[] looked = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return mine.Concat(liked.Where(s => looked.All(l => (s.Title + " " + s.By).IndexOf(l, StringComparison.CurrentCultureIgnoreCase) >= 0) && mine.All(m => m.Id != s.Id))).ToList();
        }
        List<SunoSong> liked;
        /// <summary>Looks up the liked songs again next time.</summary>
        public void Forget() { liked = null; }

        /// <summary>The user's name on Suno, as it is on their newest song.</summary>
        string Me() { return Call("library-list", "{\"limit\":1}")["items"][0]["handle"].Text ?? ""; }

        /// <summary>A song with its lyrics.</summary>
        public SunoSong One(string id)
        {
            Json s = Call("audio-retrieve", "{\"id\":" + Json.Quote(id) + "}");
            if (s["status"].Text != "complete") throw new IOException("Suno hasn't finished that song yet. Try again in a few minutes.");
            SunoSong song = Song(s);
            song.Lyrics = s["metadata"]["lyrics"].Text ?? "";
            string by = s["handle"].Text ?? "";
            if (by != "" && by != Me()) song.By = by;
            return song;
        }

        const string SongId = "/song/([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})";

        /// <summary>Suno's name for the song that a link leads to. The short links from its Share button are looked up first.</summary>
        string Linked(string link)
        {
            Match m = Regex.Match(link, SongId, RegexOptions.IgnoreCase);
            Match brief = Regex.Match(link, @"suno\.com(/s/[A-Za-z0-9_-]+)", RegexOptions.IgnoreCase);
            if (!m.Success && brief.Success)
                using (var ask = new HttpRequestMessage(HttpMethod.Get, (testing ? test : "https://suno.com") + brief.Groups[1].Value))
                using (HttpResponseMessage r = Go(web, ask))
                {
                    m = Regex.Match(r.Headers.Location == null ? "" : r.Headers.Location.ToString(), SongId, RegexOptions.IgnoreCase);
                    if (!m.Success && r.IsSuccessStatusCode) m = Regex.Match(r.Content.ReadAsStringAsync().GetAwaiter().GetResult(), SongId, RegexOptions.IgnoreCase);
                }
            if (!m.Success) throw new IOException("That link doesn't lead to a song. Open the song in your browser and copy the address at the top. It has /song/ in it.");
            return m.Groups[1].Value.ToLowerInvariant();
        }

        /// <summary>The song's stems by part, from its newest split into many parts, or nothing.</summary>
        Dictionary<string, string> Stems(SunoSong song)
        {
            var found = Pages(song.Title, 6).Select(s => new { s, m = StemTitle.Match(s.Title) }).Where(x => x.m.Success && x.m.Groups["song"].Value.Trim() == song.Title && Math.Abs(x.s.Seconds - song.Seconds) < 0.5)
                .Select(x => new { x.s.Id, Part = x.m.Groups["part"].Value, Made = When(x.s.Made) }).ToList();
            while (found.Count > 0)
            {
                DateTime newest = found.Max(x => x.Made);
                var split = found.Where(x => (newest - x.Made).TotalMinutes < 3).ToList();
                // A split holds two takes, one after the other. Taking the first of every part keeps to one of them.
                var one = split.GroupBy(x => x.Part, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
                if (one.Count >= 5) return one;
                found = found.Except(split).ToList();
            }
            return new Dictionary<string, string>();
        }

        static DateTime When(string t) { DateTime d; return DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d) ? d : DateTime.MinValue; }

        /// <summary>
        /// Downloads a song's stems, their MIDI and the full song. Returns the folder that holds them.
        /// </summary>
        /// <param name="ask">Shows what it will cost, and returns whether the user wants to go on. Only called when something costs credits.</param>
        public string Fetch(SunoSong song, string home, Action<string> say, Func<string, bool> ask)
        {
            say("Looking for the stems of " + song.Title + "...");
            Dictionary<string, string> stems = Stems(song);
            Json first = Download(song.Id, false);
            string folder = FolderFor(song, home), name = SunoExport.Clean(song.Title), note = Path.Combine(folder, "Suno split.txt");
            bool started = File.Exists(note) && File.ReadAllLines(note).Length > 1; // and paid for, on an earlier try
            bool split = stems.Count == 0, buy = split && !started, pay = first["status"].Text == "requires_credit";
            Func<string, string> midi = part => Path.Combine(folder, name + " (" + part + ").mid");
            Func<string, bool> sung = part => part.IndexOf("vocal", StringComparison.OrdinalIgnoreCase) >= 0;
            bool transcribe = split || stems.Keys.Any(p => !sung(p) && !File.Exists(midi(p)));
            if (buy || pay || transcribe)
            {
                Json account = Call("account-usage", "{}")["suno_account"];
                Json prices = buy || transcribe ? Call("audio-costs", "{}") : new Json();
                double price = prices["twelve_stem_split"]["default_cost"].Number, each = prices["midi_transcription"]["default_cost"].Number;
                var costs = new List<string>();
                if (buy && !(price > 0)) throw new IOException("Suno didn't say what splitting a song costs, so nothing was started.");
                if (buy) costs.Add(price.ToString("0", CultureInfo.InvariantCulture) + " credits to split it into stems (you have " + account["credits_remaining"].Number.ToString("#,0", CultureInfo.InvariantCulture) + ")");
                if (pay) costs.Add("1 download (you have " + account["download_credits_remaining"].Number.ToString("0", CultureInfo.InvariantCulture) + " left)");
                if (costs.Count == 0) costs.Add("nothing for the song and its stems");
                string more = !transcribe ? "" : "\n\nSuno says the MIDI of stems is free. If it does charge, that's " + (each > 0 ? "up to " + each.ToString("0", CultureInfo.InvariantCulture) + " credits" : "a few credits") + " for the first part, and you're asked again before the rest.";
                if (!ask("Getting \"" + song.Title + "\" from Suno will use:\n\n" + string.Join("\n", costs) + more + "\n\nGo ahead?")) throw new OperationCanceledException();
            }
            if (split) stems = Split(song, note, say);
            if (pay) Url(song.Id, true, song.Title, say); // this unlocks the stems too

            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Suno song.txt"), song.Id);
            int n = 0;
            foreach (var stem in stems)
            {
                say("Downloading " + stem.Key + " (" + ++n + " of " + (stems.Count + 1) + ")...");
                Get(stem.Value, Path.Combine(folder, name + " (" + stem.Key + ").wav"), stem.Key, say);
            }
            say("Downloading the full song (" + ++n + " of " + (stems.Count + 1) + ")...");
            Get(song.Id, Path.Combine(folder, name + ".wav"), song.Title, say);

            var missing = new List<string>();
            var waiting = stems.Where(s => !sung(s.Key) && !File.Exists(midi(s.Key))).ToList();
            double before = waiting.Count > 0 ? Call("account-usage", "{}")["suno_account"]["credits_remaining"].Number : 0;
            double agreed = 0; // what one part may cost: nothing, until the user says yes to more
            bool known = false; // the first one shows the price, and after that the rest can go together
            // A part that fails may cost credits too, so this looks after every one.
            Action priced = () =>
            {
                double now = Call("account-usage", "{}")["suno_account"]["credits_remaining"].Number, spent = before - now;
                before = now;
                if (spent <= agreed || waiting.Count == 0) return;
                if (ask("Suno charged " + spent.ToString("0", CultureInfo.InvariantCulture) + " credits for the MIDI of one part. Get the other " + waiting.Count + " at that price as well?\n\nWithout it, those parts stay as audio.")) agreed = spent;
                else { missing.AddRange(waiting.Select(w => w.Key)); waiting.Clear(); }
            };
            DateTime until = DateTime.UtcNow.AddMinutes(10);
            while (waiting.Count > 0)
            {
                foreach (var stem in (known ? waiting : waiting.Take(1)).ToList())
                {
                    if (!waiting.Contains(stem)) continue; // the user said no meanwhile
                    say("Getting the MIDI of " + stem.Key + "...");
                    Json m;
                    try { m = Call("audio-midi", "{\"id\":" + Json.Quote(stem.Value) + "}"); }
                    catch (IOException) when (known || missing.Count < 3) { missing.Add(stem.Key); waiting.Remove(stem); priced(); continue; }
                    string status = m["status"].Text;
                    if (status == "ok") { Save(m["url"].Text, midi(stem.Key)); waiting.Remove(stem); }
                    else if (status != "processing") { missing.Add(stem.Key); waiting.Remove(stem); }
                    if (status == "processing") continue;
                    known |= status == "ok";
                    priced();
                }
                if (DateTime.UtcNow > until) { missing.AddRange(waiting.Select(w => w.Key)); break; }
                if (waiting.Count > 0) Wait(3);
            }
            if (missing.Count > 0) say("No MIDI for " + string.Join(", ", missing) + ".");
            return folder;
        }

        // The last prompt whose answer never came, and its key: sent again with the same key, Suno gives the songs it already made instead of charging twice.
        string unanswered, unansweredKey;

        /// <summary>The longest song that Suno can be asked for this way, in minutes.</summary>
        public const int MostMinutes = 6;

        /// <summary>Has Suno make songs from a prompt, two at a time, and waits until they are finished.</summary>
        /// <param name="ask">Shows what it will cost, and returns whether the user wants to go on.</param>
        public List<SunoSong> Make(PromptText p, SunoSpace into, Action<string> say, Func<string, bool> ask)
        {
            say("Sending your prompt...");
            Func<string, double> set = name => { Match m = Regex.Match(p.Settings, name + @": (\d+)"); return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0; };
            double before = Call("account-usage", "{}")["suno_account"]["credits_remaining"].Number, minutes = set("Length");
            bool filed = into != null && into.Id != "";
            if (filed && !Spaces(into.Name).Any(s => s.Id == into.Id)) throw new IOException("Suno has no workspace called " + into.Name + " any more. Pick another one and send it again.");
            string model = Regex.Match(p.Settings, "^Model: (\\S+)", RegexOptions.Multiline).Groups[1].Value.Trim();
            bool most = Regex.IsMatch(p.Settings, "^Model: \\S+ Max\\b", RegexOptions.Multiline);
            bool cover = p.Wish.Cover != "";
            if (!ask((cover ? "Have Suno make a cover of \"" + p.Wish.CoverTitle + "\"?\n\nIt makes 2 versions, which should cost about as much as a new song, about 20 credits (you have " : "Send this prompt to Suno?\n\nIt makes 2 versions of the song, which took about 20 credits the last times (you have ") + before.ToString("#,0", CultureInfo.InvariantCulture) + ")." + (most ? "\n\nMax Mode is on, which costs more: probably about 40 credits, twice as much." : "") + (minutes > MostMinutes ? "\n\nSuno takes " + MostMinutes + " minutes at most this way, so it asks for " + MostMinutes + " instead of " + minutes + "." : "") + (filed ? "\n\nIt goes into your workspace " + into.Name + "." : ""))) throw new OperationCanceledException();
            Func<string, string> part = name => (set(name) / 100).ToString("0.##", CultureInfo.InvariantCulture);
            string content = (cover ? "\"id\":" + Json.Quote(p.Wish.Cover) + "," : "") + "\"title\":" + Json.Quote(p.Wish.Title) + ",\"lyrics\":" + Json.Quote(p.Lyrics.Replace("\r", "")) + ",\"style\":" + Json.Quote(p.Style) + (p.Exclude.Trim() == "" ? "" : ",\"negative_style\":" + Json.Quote(p.Exclude))
                + ",\"model\":" + Json.Quote(model == "" ? "v6.1" : model) + (most ? ",\"max_mode\":true" : "") + ",\"duration\":" + 60 * Math.Min(MostMinutes, minutes) + "" + (cover ? "" : ",\"duration_strict\":false") + ",\"controls\":{\"variety\":" + set("Variety") + ",\"weirdness\":" + part("Weirdness") + ",\"style_influence\":" + part("Style Influence") + (cover ? ",\"audio_influence\":" + part("Audio Influence") : "") + "}" + (filed ? ",\"workspace_id\":" + Json.Quote(into.Id) : "");
            if (unanswered != content) { unanswered = content; unansweredKey = "suno-to-ableton-" + Guid.NewGuid().ToString("N"); }
            Json made;
            try { made = Call(cover ? "audio-covers-create" : "audio-create", "{" + content + ",\"idempotency_key\":" + Json.Quote(unansweredKey) + "}"); }
            catch (IOException e) when (cover && e.Message == NotAllowed) { throw new IOException("Suno doesn't allow a cover of this song. Whoever made it may have turned remixes off."); }
            catch (IOException e) when (Copyrighted(e.Message)) { throw Refused(p, before); }
            unanswered = null;
            var ids = made["clip_ids"].Items.Select(i => i.Text).ToList();
            if (ids.Count == 0 && made["id"].Text != null) ids.Add(made["id"].Text);
            if (ids.Count == 0) throw new IOException("Suno took the prompt but didn't say which songs it's making. Look in Get from Suno in a few minutes.");

            string why;
            List<SunoSong> songs = Finished(ids, "Making your song", say, out why);
            if (songs.Count == 0 && Copyrighted(why)) throw Refused(p, before);
            if (songs.Count == 0) throw new IOException(why != null ? "Suno couldn't make this song: " + why : "Suno is still making the song. Look in Get from Suno in a few minutes.");
            return songs;
        }

        /// <summary>Waits until Suno has finished songs. Gives the ones that worked, and why another one didn't.</summary>
        List<SunoSong> Finished(List<string> ids, string doing, Action<string> say, out string why)
        {
            var songs = new List<SunoSong>();
            why = null;
            ids = ids.ToList();
            DateTime until = DateTime.UtcNow.AddMinutes(12);
            while (ids.Count > 0 && DateTime.UtcNow < until)
            {
                say(doing + ": " + songs.Count + " of " + (songs.Count + ids.Count) + " finished...");
                Wait(5);
                foreach (string id in ids.ToList())
                {
                    Json s = Call("audio-retrieve", "{\"id\":" + Json.Quote(id) + "}");
                    if (s["status"].Text == "complete") { songs.Add(Song(s)); ids.Remove(id); }
                    else if (s["status"].Text == "error") { why = s["error"].Text ?? s["error"]["message"].Text ?? "no reason given"; ids.Remove(id); }
                }
            }
            return songs;
        }

        /// <summary>How long the song is that this one is a cover of, in seconds, or 0.</summary>
        public double OriginalLength(SunoSong song)
        {
            string from = Call("audio-retrieve", "{\"id\":" + Json.Quote(song.Id) + "}")["metadata"]["cover_audio_id"].Text;
            if (from == null) return 0;
            try { return Call("audio-retrieve", "{\"id\":" + Json.Quote(from) + "}")["metadata"]["duration"].Number; }
            catch (IOException) { return 0; } // it was deleted, or hidden by whoever made it
        }

        /// <summary>The shortest and longest part that Suno can add in one go, in seconds.</summary>
        public const int LeastAdded = 15, MostAdded = 360;

        static string Clock(double seconds) { return (int)(seconds / 60) + ":" + ((int)seconds % 60).ToString("00"); }

        /// <summary>Has Suno carry a song on from some point, twice, and joins each new part to what comes before it.</summary>
        /// <param name="from">Where the new part begins, in seconds. What the song had after that is left out.</param>
        /// <param name="target">How long the whole song should be, in seconds.</param>
        public List<SunoSong> Longer(SunoSong song, double from, double target, SunoSpace into, Action<string> say, Func<string, bool> ask)
        {
            if (from < 1 || from > song.Seconds) throw new IOException("Carry on from a point inside the song. It is " + Clock(song.Seconds) + " long.");
            if (target <= song.Seconds) throw new IOException("The song is " + Clock(song.Seconds) + " already. Ask for more than that.");
            if (target - from < LeastAdded || target - from > MostAdded) throw new IOException("Suno can add between 15 seconds and 6 minutes at a time. You asked for " + Clock(target - from) + ".");
            say("Sending the song...");
            double before = Call("account-usage", "{}")["suno_account"]["credits_remaining"].Number;
            Json s = Call("audio-retrieve", "{\"id\":" + Json.Quote(song.Id) + "}")["metadata"];
            if (!ask("Make \"" + song.Title + "\" longer, from " + Clock(song.Seconds) + " to about " + Clock(target) + "?\n\nSuno writes a new part from " + Clock(from) + " on, in 2 versions. That should cost about as much as a new song, about 20 credits (you have " + before.ToString("#,0", CultureInfo.InvariantCulture) + "). Joining them to the song is free.\n\nYour song stays as it is. Suno doesn't always make a part as long as asked.")) throw new OperationCanceledException();
            // In the song's own style. Suno goes on with its lyrics by itself.
            string style = s["style"].Text ?? "", not = s["negative_style"].Text ?? "", model = s["model"].Text ?? "";
            string content = "\"id\":" + Json.Quote(song.Id) + ",\"continue_at\":" + from.ToString("0.##", CultureInfo.InvariantCulture) + ",\"duration\":" + Math.Round(target - from).ToString("0", CultureInfo.InvariantCulture)
                + (style.Trim() == "" || style.Length > PromptBook.MostStyle ? "" : ",\"style\":" + Json.Quote(style)) + (not.Trim() == "" || not.Length > 1000 ? "" : ",\"negative_style\":" + Json.Quote(not))
                + ",\"model\":" + Json.Quote(PromptBook.Models.Contains(model) ? model : PromptBook.Models[0]) + ",\"controls\":{\"variety\":0}" + (into != null && into.Id != "" ? ",\"workspace_id\":" + Json.Quote(into.Id) : "");
            if (unanswered != content) { unanswered = content; unansweredKey = "suno-to-ableton-" + Guid.NewGuid().ToString("N"); }
            Json made;
            try { made = Call("audio-extensions-create", "{" + content + ",\"idempotency_key\":" + Json.Quote(unansweredKey) + "}"); }
            catch (IOException e) when (e.Message == NotAllowed) { throw new IOException("Suno doesn't allow this song to be made longer. Whoever made it may have turned remixes off."); }
            unanswered = null;
            var ids = made["clip_ids"].Items.Select(i => i.Text).ToList();
            if (ids.Count == 0 && made["id"].Text != null) ids.Add(made["id"].Text);
            string why;
            List<SunoSong> parts = Finished(ids, "Making the new part", say, out why);
            if (parts.Count == 0) throw new IOException(why != null ? "Suno couldn't make the song longer: " + why : "Suno is still making the new part. Look in Get from Suno in a few minutes.");
            say("Joining the new part to the song...");
            var whole = new List<string>();
            foreach (SunoSong part in parts)
            {
                string id = Call("audio-full-song", "{\"id\":" + Json.Quote(part.Id) + ",\"idempotency_key\":" + Json.Quote("suno-to-ableton-join-" + part.Id) + "}")["id"].Text;
                if (id != null) whole.Add(id);
            }
            List<SunoSong> songs = Finished(whole, "Joining the new part to the song", say, out why);
            if (songs.Count == 0) throw new IOException("Suno made the new part but hasn't joined it to the song" + (why != null ? ": " + why : " yet. Look in Get from Suno in a few minutes."));
            return songs;
        }

        static bool Copyrighted(string why) { return why != null && Regex.IsMatch(why, "copyright", RegexOptions.IgnoreCase) && Regex.IsMatch(why, "lyric", RegexOptions.IgnoreCase); }

        /// <summary>Says which words Suno refused, what to do about it and whether it cost anything.</summary>
        WordsRefused Refused(PromptText p, double before)
        {
            string[] sung = PromptBook.SungWords(p.Lyrics).Split('\n').Where(l => l != "").Distinct().ToArray();
            string words = sung.Length == 0
                ? "There are no words to sing in it, so something in the brackets in the Lyrics box set it off. Change the text there."
                : "The words it was sent:\n\n" + string.Join("\n", sung.Take(6).Select(l => l.Length > 60 ? l.Substring(0, 57) + "..." : l)) + (sung.Length > 6 ? "\n... and " + (sung.Length - 6) + " more" : "")
                    + "\n\nYou can change them, or make it instrumental." + (p.Wish.Cover == "" ? "" : " Or make this cover on Suno's own site: the prompt screen has the text to copy and the slider values.");
            string cost = "";
            try
            {
                double now = Call("account-usage", "{}")["suno_account"]["credits_remaining"].Number;
                cost = "\n\n" + (now >= before ? "It cost no credits." : "Your credits went from " + before.ToString("#,0", CultureInfo.InvariantCulture) + " to " + now.ToString("#,0", CultureInfo.InvariantCulture) + ".");
            }
            catch (IOException) { } // the words matter more than the price
            return new WordsRefused("Suno's check took the lyrics for copyrighted ones, so it made no song. That can happen with your own songs too.\n\n" + words + cost);
        }

        /// <summary>Has Suno split the song. What was started is written down first, so that a split that was paid for is always found again.</summary>
        Dictionary<string, string> Split(SunoSong song, string note, Action<string> say)
        {
            say("Splitting the song into stems...");
            string[] kept = File.Exists(note) ? File.ReadAllLines(note) : new string[0]; // the key, then Suno's name for the split
            string key = kept.Length > 0 ? kept[0] : "suno-to-ableton-" + Guid.NewGuid().ToString("N"), id = kept.Length > 1 ? kept[1] : null;
            if (id == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(note));
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(note), "Suno song.txt"), song.Id);
                File.WriteAllText(note, key);
                id = Call("audio-stems-create", "{\"id\":" + Json.Quote(song.Id) + ",\"mode\":\"twelve\",\"idempotency_key\":" + Json.Quote(key) + "}")["id"].Text;
                if (id == null) throw new IOException("Suno didn't start splitting the song.");
                File.WriteAllLines(note, new[] { key, id });
            }
            DateTime until = DateTime.UtcNow.AddMinutes(15);
            while (true)
            {
                Json group = Call("audio-stems-retrieve", "{\"id\":" + Json.Quote(song.Id) + ",\"group_id\":" + Json.Quote(id) + "}");
                string status = group["status"].Text;
                if (status == "error") { File.Delete(note); throw new IOException("Suno couldn't split this song into stems."); }
                if (status == "complete" || status == "partial")
                {
                    Dictionary<string, string> stems = Take(group);
                    if (stems.Count < 5) stems = Stems(song);
                    if (stems.Count > 0) return stems;
                }
                if (DateTime.UtcNow > until) throw new IOException("Suno isn't ready with the stems yet. Try again in a few minutes. It won't be charged twice.");
                Wait(5);
            }
        }

        /// <summary>The stems of one take of a split, by part. Of a part that failed in the first take, the other one.</summary>
        Dictionary<string, string> Take(Json group)
        {
            var stems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Json s in group["stems"].Items.OrderBy(s => s["take"].Number))
            {
                string id = s["audio_id"].Text, status = s["status"].Text;
                if (id == null || status == "error" || status == "failed") continue;
                string part = s.Texts.Select(t => t.Replace('_', ' ')).FirstOrDefault(t => Regex.IsMatch(t, "^(" + PartNames + ")$", RegexOptions.IgnoreCase));
                if (part == null)
                {
                    Match m = StemTitle.Match(s["title"].Text ?? Call("audio-retrieve", "{\"id\":" + Json.Quote(id) + "}")["title"].Text ?? "");
                    if (!m.Success) continue;
                    part = m.Groups["part"].Value;
                }
                part = part.Equals("fx", StringComparison.OrdinalIgnoreCase) ? "FX" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(part.ToLowerInvariant());
                if (!stems.ContainsKey(part)) stems[part] = id;
            }
            return stems;
        }

        Json Download(string id, bool confirm) { return Call("audio-download", "{\"id\":" + Json.Quote(id) + ",\"format\":\"wav\"" + (confirm ? ",\"confirm\":true" : "") + "}"); }

        /// <summary>Where a file can be fetched. Only spends a download when told that the user agreed.</summary>
        string Url(string id, bool agreed, string name, Action<string> say)
        {
            DateTime until = DateTime.UtcNow.AddMinutes(5);
            for (int locked = 0; DateTime.UtcNow < until;)
            {
                Json d = Download(id, agreed);
                string status = d["status"].Text;
                if (status == "ok") return d["url"].Text;
                if (status == "requires_credit" && ++locked > 10) throw new IOException("Suno wants another download for " + name + ", so the app stopped before spending it.");
                if (status != "requires_credit" && status != "processing") throw new IOException("Suno couldn't prepare " + name + ".");
                Wait(2);
            }
            throw new IOException("Suno is taking too long to prepare " + name + ". Try again in a few minutes.");
        }

        void Get(string id, string file, string name, Action<string> say) { if (!File.Exists(file)) Save(Url(id, false, name, say), file); }

        void Save(string url, string file)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https" && !(testing && url.StartsWith(test + "/"))) throw new IOException("Suno gave no link for " + Path.GetFileName(file) + ".");
            string part = file + ".part";
            try
            {
                using (var ask = new HttpRequestMessage(HttpMethod.Get, u))
                using (HttpResponseMessage r = Go(files, ask))
                {
                    if (!r.IsSuccessStatusCode) throw new IOException("Suno couldn't send " + Path.GetFileName(file) + " (" + (int)r.StatusCode + ").");
                    long? size = r.Content.Headers.ContentLength;
                    long got = 0;
                    using (Stream from = r.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (Stream to = File.Create(part))
                    {
                        var buffer = new byte[1 << 16];
                        int n;
                        while ((n = from.Read(buffer, 0, buffer.Length)) > 0) { Check(); to.Write(buffer, 0, n); got += n; }
                    }
                    if (size.HasValue && got != size.Value) throw new IOException("The download of " + Path.GetFileName(file) + " broke off. Try again.");
                }
                File.Move(part, file);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }

        /// <summary>A song keeps its folder, so that fetching it again only gets what is missing. Another song of the same name gets its own.</summary>
        static string FolderFor(SunoSong song, string home)
        {
            string name = SunoExport.Clean(song.Title);
            for (int n = 1; ; n++)
            {
                string folder = Path.Combine(home, n == 1 ? name : name + " " + n, "Suno files"), mark = Path.Combine(folder, "Suno song.txt");
                if (Directory.Exists(folder)) { if (File.Exists(mark) && File.ReadAllText(mark).Trim() == song.Id) return folder; continue; }
                return folder;
            }
        }
    }

    /// <summary>Just enough JSON. Asking for something that isn't there gives an empty value, never an error.</summary>
    class Json
    {
        object value;
        static readonly Json none = new Json();

        public string Text { get { return value as string; } }
        public double Number { get { return value is double ? (double)value : 0; } }
        public bool True { get { return value is bool && (bool)value; } }
        public bool IsObject { get { return value is Dictionary<string, Json>; } }
        public IEnumerable<string> Texts { get { var o = value as Dictionary<string, Json>; return o == null ? new string[0] : o.Values.Where(v => v.Text != null).Select(v => v.Text); } }
        public List<Json> Items { get { return value as List<Json> ?? new List<Json>(); } }
        public Json this[string name] { get { Json j; var o = value as Dictionary<string, Json>; return o != null && o.TryGetValue(name, out j) ? j : none; } }
        public Json this[int i] { get { var a = value as List<Json>; return a != null && i < a.Count ? a[i] : none; } }

        public static string Quote(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s) if (c == '"' || c == '\\') b.Append('\\').Append(c); else if (c < 32 || c > 126) b.Append("\\u").Append(((int)c).ToString("x4")); else b.Append(c);
            return b.Append('"').ToString();
        }

        public static Json Try(string s) { try { return s == null ? none : Read(s); } catch (IOException) { return none; } }

        public static Json Read(string s)
        {
            int at = 0;
            try { return Value(s, ref at, 0); }
            catch (Exception e) when (e is IndexOutOfRangeException || e is FormatException || e is ArgumentException) { throw new IOException("Suno's answer made no sense. Try again."); }
        }

        static void Space(string s, ref int at) { while (char.IsWhiteSpace(s[at])) at++; }

        static Json Value(string s, ref int at, int depth)
        {
            if (depth > 60) throw new FormatException();
            Space(s, ref at);
            char c = s[at];
            if (c == '"') return new Json { value = String(s, ref at) };
            if (c == '{' || c == '[')
            {
                var o = new Dictionary<string, Json>(); var a = new List<Json>();
                at++;
                Space(s, ref at);
                if (s[at] == '}' || s[at] == ']') at++;
                else
                    while (true)
                    {
                        if (c == '{')
                        {
                            Space(s, ref at);
                            string name = String(s, ref at);
                            Space(s, ref at);
                            if (s[at++] != ':') throw new FormatException();
                            o[name] = Value(s, ref at, depth + 1);
                        }
                        else a.Add(Value(s, ref at, depth + 1));
                        Space(s, ref at);
                        char next = s[at++];
                        if (next == (c == '{' ? '}' : ']')) break;
                        if (next != ',') throw new FormatException();
                    }
                return new Json { value = c == '{' ? (object)o : a };
            }
            int from = at;
            while (at < s.Length && (char.IsLetterOrDigit(s[at]) || s[at] == '-' || s[at] == '+' || s[at] == '.')) at++;
            string word = s.Substring(from, at - from);
            return new Json { value = word == "null" ? null : word == "true" ? true : word == "false" ? false : (object)double.Parse(word, NumberStyles.Float, CultureInfo.InvariantCulture) };
        }

        static string String(string s, ref int at)
        {
            if (s[at++] != '"') throw new FormatException();
            var b = new StringBuilder();
            while (s[at] != '"')
            {
                char c = s[at++];
                if (c != '\\') { b.Append(c); continue; }
                c = s[at++];
                if (c == 'u') { b.Append((char)int.Parse(s.Substring(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); at += 4; }
                else b.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c == 'r' ? '\r' : c == 'b' ? '\b' : c == 'f' ? '\f' : c);
            }
            at++;
            return b.ToString();
        }
    }
}
