using System.Text.Json;
using Blackbox.Core;

static class AppTests
{
    public static void Run(Action<string, bool> Check)
    {
        var dir = Directory.CreateTempSubdirectory("bbx-app-").FullName;
        var file = Path.Combine(dir, "stats.json");
        var stats = new StatsStore(file);
        var running = new List<(string, string)> { ("epic:sugar", "Rocket League") };
        var t = new DateTime(2026, 1, 1, 12, 0, 0);
        for (var i = 0; i <= 30; i++) stats.Tick(running, t.AddSeconds(i * 2));
        Check("playtime accumulates", stats.For("epic:sugar").TotalSeconds == 60);
        stats.Tick(running, t.AddHours(3));
        Check("sleep gap is not counted", stats.For("epic:sugar").TotalSeconds == 60);
        stats.Sample("epic:sugar", 100, 60, 20, 50, 70);
        stats.Sample("epic:sugar", 200, 80, 40, 70, 75);
        stats.Tick([], t.AddHours(3).AddSeconds(2));
        var saved = new StatsStore(file).For("epic:sugar");
        Check("session history persists", saved is { TotalSeconds: 60, Sessions: [{ AvgFps: 150, LowFps: 70, MaxGpuTemp: 75 }] });
        Check("categories suggested", stats.Categories("epic:sugar", "Rocket League®").Contains("Competitive"));
        stats.SetCategory("epic:sugar", "Rocket League", "Competitive", false);
        Check("categories editable", !new StatsStore(file).Categories("epic:sugar", "Rocket League").Contains("Competitive"));

        var frames = FrameMonitor.Summarize(Enumerable.Repeat(10f, 198).Append(50f).Append(10f).ToArray());
        Check("fps and 1% low from frame times", frames.Fps is > 90 and < 100 && frames.LowFps is > 30 and < 40);

        var hardware = new Sensors();
        hardware.Read();
        Thread.Sleep(300);
        var s = hardware.Read();
        Console.WriteLine($"      sensors: CPU {s.Cpu:0}% RAM {s.RamUsedGb:0.0}/{s.RamTotalGb:0.0} GB GPU {s.GpuName} {s.Gpu}% {s.GpuTemp}C");
        Check("CPU and memory readable", s.Cpu is >= 0 and <= 100 && s.RamTotalGb > 1 && s.RamUsedGb < s.RamTotalGb);

        var zip = Path.Combine(dir, "b.zip");
        Backup.Create(zip, dir);
        File.WriteAllText(file, "{}");
        Check("backup restores", Backup.Restore(zip, dir) == 1 && new StatsStore(file).For("epic:sugar").TotalSeconds == 60);
        var bad = Path.Combine(dir, "bad.zip");
        using (var z = System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry("..\\evil.json").Open())) w.Write("{}");
        var rejected = false;
        try { Backup.Restore(bad, dir); } catch (InvalidDataException) { rejected = true; }
        Check("foreign archive rejected", rejected);

        using var doc = JsonDocument.Parse("""{"tag_name":"v3.0.0","assets":[{"name":"BLACKBOX-Setup.exe","browser_download_url":"https://github.com/a/b/releases/download/v3/BLACKBOX-Setup.exe","digest":"sha256:ab"}]}""");
        Check("update detected only when newer and from the repo",
            Updater.Parse(doc.RootElement, "a/b", new Version(2, 0)) is { Sha256: "ab" }
            && Updater.Parse(doc.RootElement, "a/b", new Version(3, 1)) == null
            && Updater.Parse(doc.RootElement, "other/repo", new Version(2, 0)) == null);
        Check("repo name validated", Updater.ValidRepo("me/blackbox") && !Updater.ValidRepo("https://x/y") && !Updater.ValidRepo("../x"));
        Game RL(string id, Platform p = Platform.Epic) => new() { Platform = p, Id = id, Title = "t", InstallDir = dir, Install = InstallState.Installed };
        Check("no-anti-cheat option only where the launcher supports it",
            LaunchOptions.For(RL("Sugar")) is [{ Target: "com.epicgames.launcher://library", Steps: null }] && LaunchOptions.For(RL("Fortnite")).Count == 0);
        Check("steam games open Steam's option dialog", LaunchOptions.For(RL("252950", Platform.Steam)) is [{ Target: "steam://launch/252950/dialog" }]);
        var all = Catalog.BuiltIn;
        Check($"catalog has many games ({all.Length}) and no duplicates",
            all.Length > 150 && all.Select(c => (c.Platform, c.Id)).Distinct().Count() == all.Length
            && all.Select(c => Game.Normalize(c.Title)).Distinct().Count() == all.Length);
        var onSteam = new List<Game> { new() { Platform = Platform.Steam, Id = "1", Title = "Cyberpunk 2077", Install = InstallState.Installed } };
        Check("installed on one store is not offered by another", GameLibrary.Merge(onSteam, all).Count(g => g.Title == "Cyberpunk 2077") == 1);
        Check("wikipedia redirects resolve to the requested name", ArtCache.ParseWiki(
            """{"query":{"redirects":[{"from":"Valorant x","to":"Valorant"}],"pages":{"1":{"title":"Valorant","thumbnail":{"source":"https://upload.wikimedia.org/a.png"}}}}}""",
            ["Valorant x"]).ContainsKey("Valorant x"));
        Check("only wikimedia image hosts accepted", ArtCache.IsWikimedia("https://thumb.wikimedia.org/a.png")
            && !ArtCache.IsWikimedia("https://wikimedia.org.evil.com/a.png") && !ArtCache.IsWikimedia("http://upload.wikimedia.org/a.png"));
        Check("empty saved update source falls back to the official one",
            AppSettings.Parse("""{"UpdateRepo":""}""").UpdateRepo == AppSettings.OfficialRepo && AppSettings.Parse("""{"UpdateRepo":"a/b"}""").UpdateRepo == "a/b");
        var listing = "Alias name x\r\nMembers\r\n\r\n-------\r\nsam\r\nPC\\alex\r\nThe command completed successfully.\r\n";
        Check("group membership detected", FrameMonitor.IsMember(listing, "PC\\sam") && FrameMonitor.IsMember(listing, "PC\\alex") && !FrameMonitor.IsMember(listing, "PC\\kim"));
        Console.WriteLine($"      FPS permission on this PC: {FrameMonitor.Permission()}");
        // The helper protocol, run unelevated: it must connect, answer and end with the app.
        Task? helper = null;
        var remote = ElevatedFrames.Start(name => helper = Task.Run(() => ElevatedFrames.RunHelper(name))).GetAwaiter().GetResult();
        remote?.Watch([1234]);
        Thread.Sleep(1500);
        var answered = remote is { Connected: true, Latest: null };
        remote?.Dispose();
        Check("frame helper connects, answers and exits with the app", answered && helper!.Wait(5000));
        var spots = Enum.GetValues<OverlayPosition>().Select(x => OverlayLayout.Place(x, 1920, 1080, 200, 30)).ToList();
        Check("eight overlay positions, all on screen", spots.Distinct().Count() == 8 && spots.All(s => s.X >= 0 && s.X <= 1720 && s.Y >= 0 && s.Y <= 1050)
            && OverlayLayout.Place(OverlayPosition.TopCenter, 1920, 1080, 200, 30) == (860, 12)
            && OverlayLayout.Place(OverlayPosition.BottomRight, 1920, 1080, 200, 30) == (1708, 1038));
        Check("song times", MusicTime.Format(TimeSpan.FromSeconds(83)) == "1:23" && MusicTime.Format(TimeSpan.FromSeconds(-5)) == "0:00"
            && MusicTime.Format(TimeSpan.FromSeconds(3725)) == "1:02:05");
        Check("player audio matched to its app", Volume.Matches("Spotify.exe", "Spotify") && Volume.Matches("AppleInc.AppleMusicWin_x!App", "AppleMusic")
            && Volume.Matches("308046B0AF4A39CB", "firefox") && !Volume.Matches("Spotify.exe", "RocketLeague") && !Volume.Matches("Spotify.exe", "a"));
        var now = Volume.Get("");
        if (now is var (level, _)) Volume.Set("", level); // writes back the same level
        Check("Windows volume readable and unchanged", now != null && Volume.Get("") is var (after, _) && Math.Abs(after - now.Value.Level) < 0.02);
        var lrc = Lyrics.Parse("[ar:someone]\n[00:12.50]alpha\n[00:05.00][00:20.00]beta\n[00:30.00]");
        Check("lyric timings parsed and ordered", lrc.Select(l => l.Text).SequenceEqual(["beta", "alpha", "beta", ""]) && lrc[1].At == TimeSpan.FromSeconds(12.5));
        Check("current lyric line follows the song", Lyrics.IndexAt(lrc, TimeSpan.FromSeconds(1)) == -1 && Lyrics.IndexAt(lrc, TimeSpan.FromSeconds(13)) == 1);
        Check("video title extras removed", Lyrics.Clean("Band - Tune (Official Video)", "BandVEVO") == ("Tune", "Band")
            && Lyrics.Clean("Tune", "Band - Topic") == ("Tune", "Band"));
        using var found = JsonDocument.Parse("""[{"duration":300,"syncedLyrics":"[00:01.00]long edit"},{"duration":201,"syncedLyrics":"[00:01.00]right one"},{"duration":200,"syncedLyrics":null}]""");
        Check("closest synced version chosen", Lyrics.Pick(found.RootElement, TimeSpan.FromSeconds(200)) is [{ Text: "right one" }]
            && Lyrics.Pick(found.RootElement, TimeSpan.FromSeconds(100)).Count == 0);
        var exe = Path.Combine(dir, "Game.exe");
        File.WriteAllText(exe, "x");
        var own = new CustomProvider(Path.Combine(dir, "custom.json"));
        var added = own.Add("", exe);
        own.Add("My Game", exe); // same program again only renames it
        var mine = own.Scan([]).ToList();
        Check("own game added once", mine is [{ Title: "My Game", Install: InstallState.Installed }] && mine[0].Id == added.Id);
        Check("own game matched only by its own program",
            Blackbox.Core.Controllers.RunningGames.Find(mine, [exe]).Count == 1
            && Blackbox.Core.Controllers.RunningGames.Find(mine, [Path.Combine(dir, "Other.exe")]).Count == 0);
        var refused = false;
        try { own.Add("x", Path.Combine(dir, "missing.exe")); } catch (InvalidDataException) { refused = true; }
        Check("missing program refused", refused);
        own.Remove(added.Id);
        Check("own game removed, file kept", !own.Scan([]).Any() && File.Exists(exe));
        var fav = new StatsStore(Path.Combine(dir, "fav.json"));
        fav.ToggleFavorite("steam:1", "A");
        Check("favorite remembered", new StatsStore(Path.Combine(dir, "fav.json")).IsFavorite("steam:1"));
        Check("program list filters clutter", InstalledPrograms.IsCandidate("BakkesMod", @"E:\BakkesMod\BakkesMod.exe")
            && !InstalledPrograms.IsCandidate("Uninstall Thing", @"C:\x\a.exe") && !InstalledPrograms.IsCandidate("Manual", @"C:\x\manual.pdf")
            && !InstalledPrograms.IsCandidate("Notepad", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe")));
        var programs = InstalledPrograms.List();
        Console.WriteLine($"      programs found on this PC: {programs.Count}");
        Check("installed programs found, each once", programs.Count > 0 && programs.Select(p => p.Exe.ToLowerInvariant()).Distinct().Count() == programs.Count);
        var opts = new ClipOptions(30, 120, ClipResolution.P2160, ClipQuality.High, true);
        var argline = string.Join(" ", Recorder.Arguments(opts, "hevc_nvenc", "b", "pipe", (48000, 2)));
        Check("4K 120 arguments", argline.Contains("max_framerate=120") && argline.Contains("width=3840:height=2160") && argline.Contains("-segment_wrap 19"));
        var tall = new ScreenInfo("x", (IntPtr)77, 1, false, 1920, 0, 1080, 1920, 60);
        var second = string.Join(" ", Recorder.Arguments(opts with { Resolution = ClipResolution.P1080 }, "h264_nvenc", "b", null, (0, 0), screen: tall));
        Check("the chosen screen is recorded, upright if it is upright", second.Contains("hmonitor=77") && second.Contains("width=1080:height=1920"));
        Check("native resolution stays on the graphics card", !string.Join(" ", Recorder.Arguments(opts with { Resolution = ClipResolution.Screen }, "h264_nvenc", "b", null, (0, 0))).Contains("hwdownload"));
        Check("folder size", FolderSize.Of(dir) > 0 && FolderSize.Of(Path.Combine(dir, "none")) == 0);
        var ff = Environment.GetEnvironmentVariable("BLACKBOX_TEST_FFMPEG");
        if (ff != null)
            foreach (var (label, resolution, fps) in new[] { ("screen 60", ClipResolution.Screen, 60), ("4K 120", ClipResolution.P2160, 120) })
            {
                using var recorder = new Recorder(ff);
                var started = recorder.Start(new ClipOptions(15, fps, resolution, ClipQuality.High, true), dir).GetAwaiter().GetResult();
                Thread.Sleep(9000);
                var clipFile = started ? recorder.Save(Path.Combine(dir, "Clips"), "test").GetAwaiter().GetResult() : "";
                recorder.Stop();
                var info = new System.Diagnostics.ProcessStartInfo(ff) { RedirectStandardError = true, UseShellExecute = false };
                info.ArgumentList.Add("-i"); info.ArgumentList.Add(clipFile);
                var probe = started ? System.Diagnostics.Process.Start(info)!.StandardError.ReadToEnd() : recorder.Problem;
                Console.WriteLine($"      {label}: " + string.Join(" | ", probe.Split('\n').Where(l => l.Contains("Duration") || l.Contains("Stream")).Select(l => l.Trim())));
                Check($"real clip recorded with sound ({label})", started && probe.Contains("Video:") && probe.Contains("Audio: aac"));
                Thread.Sleep(1100);
            }
        Check("game folder found above Unreal binaries", FolderSize.GameRoot(@"E:\Fortnite\FortniteGame\Binaries\Win64") == @"E:\Fortnite"
            && FolderSize.GameRoot(@"E:\Games\rl\Binaries\Win64") == @"E:\Games\rl" && FolderSize.GameRoot(@"E:\Steam\common\Game") == @"E:\Steam\common\Game");
        Check("any key can be a shortcut", Shortcut.Problem(0, 0x26) == null && Shortcut.Problem(0, 'H') == null && Shortcut.Problem(4, 0x25) == null && Shortcut.Problem(2, 'C') == null);
        Check("keys Windows needs are refused", Shortcut.Problem(1, 0x73) != null && Shortcut.Problem(1, 0x09) != null && Shortcut.Problem(3, 0x2E) != null
            && Shortcut.Problem(8, 'L') != null && Shortcut.Problem(2, 0xA2) != null && Shortcut.Problem(0, 0x1B) != null);
        Check("shortcut described", Shortcut.Describe(3, "H") == "Ctrl+Alt+H" && Shortcut.Describe(0, "F9") == "F9");
        Check("recorder download addresses", Ffmpeg.IsOfficialUrl("https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/latest/a.zip")
            && !Ffmpeg.IsOfficialUrl("https://github.com/someone/FFmpeg-Builds/releases/download/latest/a.zip"));
        var clip = new ClipOptions(30, 60, ClipResolution.P1080, ClipQuality.High, true);
        Check("size estimate grows with settings", Recorder.EstimateMegabytes(clip) is > 100 and < 125
            && Recorder.EstimateMegabytes(clip with { Fps = 120, Resolution = ClipResolution.P2160 }) is > 420 and < 470
            && Recorder.EstimateMegabytes(clip with { Seconds = 60 }) is > 210 and < 240);
        Check("voice phrase rules", VoiceClip.Accepts("core clip that", 0.9f) && !VoiceClip.Accepts("core clip that", 0.4f) && !VoiceClip.Accepts("clip", 0.99f));
        foreach (var (spoken, expected) in new[] { ("core clip that", true), ("that was a great game", false) })
        {
            var wav = Path.Combine(dir, "say.wav");
            using (var voice = new System.Speech.Synthesis.SpeechSynthesizer()) { voice.SetOutputToWaveFile(wav); voice.Speak(spoken); }
            using var engine = VoiceClip.CreateEngine();
            engine.SetInputToWaveFile(wav);
            var result = engine.Recognize();
            Console.WriteLine($"      said \"{spoken}\": heard \"{result?.Text}\" at {result?.Confidence:0.00}");
            Check($"speech recognizer {(expected ? "hears the command" : "ignores other talk")}", (result != null && VoiceClip.Accepts(result.Text, result.Confidence)) == expected);
        }
        var chime = Chime.Wave();
        var peak = Enumerable.Range(0, (chime.Length - 44) / 2).Max(i => Math.Abs((int)BitConverter.ToInt16(chime, 44 + i * 2)));
        Check("chime is a valid, soft sound", chime.Length is > 40000 and < 70000 && peak is > 1000 and < 9000);
        // Expected value worked out separately from the app's own code.
        Check("spotify sign-in challenge", Spotify.Challenge("abcdefghijklmnopqrstuvwxyzABCDEFGHIJ0123456") == "IeThmbsK3EjPh47vIASAjzqgd6UVkkjokbmHy1-gHBw");
        Check("spotify client id shape", Spotify.LooksLikeClientId(new string('a', 32)) && !Spotify.LooksLikeClientId("hello"));
        Check("spotify callback read", Spotify.CallbackValues("GET /callback?code=abc&state=s%3D1 HTTP/1.1") is var v && v["code"] == "abc" && v["state"] == "s=1"
            && Spotify.CallbackValues("GET /favicon.ico HTTP/1.1").Count == 0);
        Check("spotify results read", Spotify.ParseSongs("""{"tracks":{"items":[{"name":"Maps","uri":"spotify:track:1","artists":[{"name":"A"},{"name":"B"}]},null]}}""")
            is [{ Title: "Maps", Artist: "A, B", Uri: "spotify:track:1" }]);
        Check("spotify picks the playing device, then a PC", Spotify.PickDevice("""{"devices":[{"id":"p","is_active":false,"type":"Smartphone"},{"id":"c","is_active":false,"type":"Computer"}]}""") == "c"
            && Spotify.PickDevice("""{"devices":[{"id":"p","is_active":true,"type":"Smartphone"},{"id":"c","is_active":false,"type":"Computer"}]}""") == "p"
            && Spotify.PickDevice("""{"devices":[]}""") == null);
        var red = Hsv.ToRgb(0, 1, 1);
        var violet = Hsv.FromRgb(139, 44, 255);
        var back = Hsv.ToRgb(violet.Hue, violet.Saturation, violet.Value);
        Check("colour wheel maths", red == (255, 0, 0) && back == (139, 44, 255) && Hsv.ToRgb(0, 0, 0) == (0, 0, 0));
        var shop = Store.ParseFeatured("""{"specials":{"items":[{"id":10,"name":"A","final_price":499,"currency":"USD","discount_percent":50,"header_image":"https://x/a.jpg"},{"id":10,"name":"A"}]}}""", "specials");
        Check("store deals read once each", shop is [{ Title: "A", Price: "$4.99", Discount: 50 }] && shop[0].Url == "https://store.steampowered.com/app/10/");
        Check("store search read", Store.ParseSearch("""{"items":[{"type":"app","id":7,"name":"B","price":{"currency":"USD","initial":1000,"final":750}}]}""") is [{ Price: "$7.50", Discount: 25 }]);
        Check("store epic freebies read", Store.ParseEpicFree("""{"data":{"Catalog":{"searchStore":{"elements":[{"title":"C","keyImages":[],"offerMappings":[{"pageSlug":"c-game"}],"promotions":{"promotionalOffers":[{"promotionalOffers":[{"discountSetting":{"discountPercentage":0}}]}]}},{"title":"D","keyImages":[],"promotions":null}]}}}}""") is [{ Title: "C", Url: "https://store.epicgames.com/p/c-game" }]);
        Check("english speech recognizers are recognised", SpeechSetup.IsEnglish("409;9") && SpeechSetup.IsEnglish("809") && !SpeechSetup.IsEnglish("407;7"));
        Check("this PC reports its recognizer", SpeechSetup.Installed);
        var heard = Soundboard.Parse("<button class=\"small-button\" onclick=\"play('/media/sounds/a.mp3', 'loader-1', 'a')\" title=\"Play A &amp; B sound\" type=\"button\"></button>");
        Check("myinstants results read", heard is [{ Name: "A & B", Url: "https://www.myinstants.com/media/sounds/a.mp3" }]);
        Check("only the site's own audio is downloaded", !Soundboard.IsSoundUrl("https://example.com/a.mp3") && !Soundboard.IsSoundUrl(Soundboard.Site + "/media/sounds/a.exe")
            && !Soundboard.IsSoundUrl(Soundboard.Site + "/media/sounds/../a.mp3"));
        var vol = 0f; var ticks = 0;
        while (vol < 1f && ticks < 1000) { vol = VolumeRamp.Next(vol, 1f, 2, 0.025); ticks++; }
        Check("volume ramps up gradually", vol == 1f && ticks is >= 79 and <= 82 && VolumeRamp.Next(0.8f, 0.2f, 0, 0.025) == 0.2f && VolumeRamp.Next(0.8f, 0.2f, 2, 0.025) < 0.8f);
        var keys = new AppSettings { VolumePresets = [new VolumePreset { Modifiers = 3, Key = '1' }] };
        Check("a key is given to one thing only", UsedKeys.Taken(keys, 3, 'P') && UsedKeys.Taken(keys, 3, '1') && !UsedKeys.Taken(keys, 3, '1', keys.VolumePresets[0]) && !UsedKeys.Taken(keys, 3, '9'));
        var flat = Display.Ramp(new DisplayColors());
        var movie = Display.Ramp(Display.Presets.First(p => p.Name == "Movie").Colors);
        var lifted = Display.Ramp(Display.Presets.First(p => p.Name == "See in the dark").Colors);
        Check("normal colours are a straight line", flat[0] == 0 && flat[255] == 65535 && Math.Abs(flat[128] - 32896) < 3);
        Check("movie darkens shadows, the other lifts them", movie[40] < flat[40] && lifted[40] > flat[40] && movie[255] > 60000);
        Check("colour curves never fall", Display.Presets.All(p => { var r = Display.Ramp(p.Colors); return Enumerable.Range(1, 255).All(i => r[i] >= r[i - 1]); }));
        var same = Display.Matrix(1);
        Check("normal colour strength changes nothing", same[0] == 1 && same[1] == 0 && same[6] == 1 && same[18] == 1 && same[24] == 1);
        var k = Account.Key("Sam", "correct horse");
        Check("the password is not what gets sent", k.Length == 64 && !k.Contains("horse") && k == Account.Key("sam", "correct horse") && k != Account.Key("sam", "correct horses") && k != Account.Key("pat", "correct horse"));
        var seen = new List<double>();
        var copied = new MemoryStream();
        Updater.Copy(new MemoryStream(new byte[1_000_000]), copied, 1_000_000, new Now(seen.Add)).GetAwaiter().GetResult();
        Check("download progress climbs to 100%", copied.Length == 1_000_000 && seen.Count > 3 && seen.SequenceEqual(seen.OrderBy(v => v)) && seen[^1] == 1.0);
        var cut = false;
        try { Updater.Copy(new MemoryStream(new byte[10]), new MemoryStream(), 100, null).GetAwaiter().GetResult(); }
        catch (IOException) { cut = true; }
        Check("a download that stops early is an error", cut);
        var rows = Store.ParseSteamRows("<a href=\"https://store.steampowered.com/app/10/x\" data-discount=\"20\"><img src=\"https://s/capsule.jpg\"><span class=\"title\">A &amp; B</span><div class=\"discount_final_price\">$11.99</div></a>");
        Check("steam catalogue rows read", rows is [{ Title: "A & B", Price: "$11.99", Fallback: "https://s/capsule.jpg" }] && rows[0].Url == "https://store.steampowered.com/app/10/");
        Check("gog catalogue read", Store.ParseGog("""{"products":[{"title":"C","storeLink":"https://www.gog.com/en/game/c","coverHorizontal":"https://i/c.png","price":{"final":"$4.99","discount":"-50%"}},{"title":"bad","storeLink":"http://evil"}]}""") is [{ Title: "C", Discount: 50 }]);
        var drift = new Blackbox.Core.Controllers.DriftTest();
        for (var i = 0; i < 100; i++) drift.Add(0.01f, 0, i == 50 ? 0.09f : 0.02f, 0);
        Check("drift test finds each stick's resting offset", drift.Samples == 100 && !drift.Moved && drift.Left.Verdict == "Healthy" && Math.Abs(drift.Left.Deadzone - 0.03) < 1e-6
            && drift.Right.Verdict == "Noticeable drift" && Math.Abs(drift.Right.Deadzone - 0.11) < 1e-6);
        drift.Add(0.8f, 0, 0, 0);
        Check("drift test notices a touched stick", drift.Moved && drift.Samples == 100);
        var watch = new SessionWatch();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        watch.Update([("k", "Game")], t0);
        watch.Update([("k", "Game")], t0.AddMinutes(30));
        var blink = watch.Update([], t0.AddMinutes(30).AddSeconds(4));
        watch.Update([("k", "Game")], t0.AddMinutes(31));
        var over = watch.Update([], t0.AddMinutes(31).AddSeconds(15));
        Check("a session ends once, after the game is really gone", blink.Count == 0 && over is [{ Title: "Game", Played.TotalMinutes: 31 }] && watch.Update([], t0.AddHours(2)).Count == 0);
        var releases = """[{"tag_name":"v2.0.0","body":"Two.\n\nDownload STXCORE-Setup.exe. (BLACKBOX-Setup.exe is the same file, kept so older versions can update.)"},{"tag_name":"v1.5.0","body":"Mid."},{"tag_name":"v1.0.0","body":"One."},{"tag_name":"v3.0.0","body":"Future."}]""";
        Check("what's new lists only what changed since last time", ReleaseNotes.Since(releases, "1.0.0", new Version(2, 0, 0, 0)).Select(r => r.Notes).SequenceEqual(["Two.", "Mid."])
            && ReleaseNotes.Since(releases, "", new Version(2, 0, 0, 0)) is [{ Notes: "Two." }]);
        var clean = ProblemReport.Scrub(@"C:\Users\Pat\x.txt c:/users/pat/y PAT-PC pat Patrick", @"C:\Users\Pat", "Pat", "PAT-PC");
        Check("a problem report has no account or PC name", clean == @"%USERPROFILE%\x.txt %USERPROFILE%/y <pc> <user> Patrick");
        var padWatch = new ShortcutWatcher();
        var usual = new Dictionary<string, Blackbox.Core.Controllers.Pad>();
        var psButton = Blackbox.Core.Controllers.Pad.Guide;
        var triangle = Blackbox.Core.Controllers.Pad.North;
        var tapped = padWatch.Update(triangle, psButton, usual);
        padWatch.Update(psButton, psButton, usual);
        var combo = padWatch.Update(psButton | triangle, psButton, usual);
        var stillDown = padWatch.Update(psButton | triangle, psButton, usual);
        Check("a controller shortcut fires once, only with the hold button", tapped.Count == 0 && combo is ["clip"] && stillDown.Count == 0);
        Check("low disk space is said plainly", DiskSpace.Describe(0, 5L << 30).Contains("Only 5.0 GB") && !DiskSpace.Describe(0, 50L << 30).Contains("Only"));
        Check("clips are never recorded faster than the screen", Recorder.Rounded(74) == 75 && Recorder.Rate(120, 75) == 75 && Recorder.Rate(60, 144) == 60 && Recorder.Rate(120, 0) == 120);
        var big = new ClipOptions(30, 75, ClipResolution.P1440, ClipQuality.High, false);
        var captured = string.Join(" ", Recorder.Arguments(Recorder.Fit(big, 1080), "h264_nvenc", "b", null, (0, 0)));
        Check("clips are never enlarged and stay on the graphics card", Recorder.Fit(big, 1080).Resolution == ClipResolution.Screen
            && Recorder.Fit(big, 2160).Resolution == ClipResolution.P1440 && captured.Contains("gfxcapture") && !captured.Contains("hwdownload") && !captured.Contains("width="));
        Check("store pages open in Steam and Epic when they are there", StoreLinks.InApp("https://store.steampowered.com/app/730/", _ => true) == "steam://store/730"
            && StoreLinks.InApp("https://store.epicgames.com/p/some-game", _ => true) == "com.epicgames.launcher://store/p/some-game"
            && StoreLinks.InApp("https://store.steampowered.com/app/730/", _ => false) == "https://store.steampowered.com/app/730/"
            && StoreLinks.InApp("https://www.gog.com/game/x", _ => true) == "https://www.gog.com/game/x");
        var sum = new string('a', 64);
        var newer = Updater.ParseLatest("4.40.1 " + sum + "\n", "o/r", new Version(4, 40, 0, 0));
        Check("the update file is read, and only newer versions count", newer is { Url: "https://github.com/o/r/releases/download/v4.40.1/BLACKBOX-Setup.exe" } && newer.Sha256 == sum
            && Updater.ParseLatest("4.40.0 " + sum, "o/r", new Version(4, 40, 0, 0)) == null && Updater.ParseLatest("<html>", "o/r", new Version(1, 0)) == null
            && Updater.ParseLatest("4.41.0 nothex", "o/r", new Version(1, 0)) == null);
        var news = new FriendNews();
        var first = news.Update(new([new("sam", true, "Fortnite"), new("kim", true, "")], ["lee"], []));
        var asked = news.NewRequests;
        var next = news.Update(new([new("sam", true, "Fortnite"), new("kim", true, "Rocket League", Since: DateTimeOffset.UtcNow.ToUnixTimeSeconds())], ["lee"], []));
        var quiet = news.Update(new([new("sam", false, ""), new("kim", true, "Rocket League")], [], []));
        Check("a pop-up only when a friend starts something new", first.Count == 0 && asked is ["lee"] && news.NewRequests.Count == 0 && next is ["kim is playing Rocket League"] && quiet.Count == 0);
        var old = news.Update(new([new("kim", true, "Fortnite", Since: DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600)], [], []));
        Check("nothing about a game they opened long ago", old.Count == 0);
        Directory.Delete(dir, true);
    }
}

/// <summary>Progress reported at once, on this thread.</summary>
sealed class Now(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }
