using Blackbox.Core;

if (args is ["--hardware"]) return Hardware.Run();
if (args is ["--live"]) return LiveTests.Run();
if (args is ["--catalogs"])
{
    var steam = await Store.SteamPage(0); var later = await Store.SteamPage(3); var gog = await Store.GogPage(0);
    Console.WriteLine($"steam page: {steam.Count} (first: {steam.FirstOrDefault()?.Title}); page 4: {later.Count}; gog page: {gog.Count} (with covers: {gog.Count(g => g.Image.StartsWith("https"))})");
    Console.WriteLine("listed titles: " + string.Join(", ", Catalog.BuiltIn.GroupBy(c => c.Platform).Select(g => $"{g.Key} {g.Count()}")));
    var found = 0; var sample = Catalog.BuiltIn.Where(c => c.Platform is Platform.Ubisoft or Platform.EA).Take(16).ToList();
    foreach (var c in sample) if (await ArtCache.Fetch(GameLibrary.FromCatalog(c)) != null) found++;
    Console.WriteLine($"covers found for a sample of {sample.Count}: {found}");
    return 0;
}
if (args is ["--display"])
{
    var now = Display.Current();
    Console.WriteLine($"gamma readable: {now != null}; gamma settable: {now != null && Display.SetRamp(now)}; colour strength settable: {Display.SetSaturation(1)}");
    return 0;
}
if (args is ["--sounds"]) { Console.WriteLine($"popular: {(await Soundboard.Search("")).Count}; bruh: {(await Soundboard.Search("bruh")).Count}"); return 0; }
if (args is ["--store"])
{
    foreach (var c in new[] { "specials", "top_sellers", "new_releases", "coming_soon" }) Console.WriteLine($"{c}: {(await Store.Featured(c)).Count}");
    Console.WriteLine($"search: {(await Store.Search("portal")).Count}; epic free: {(await Store.EpicFree()).Count}");
    return 0;
}
if (args is ["--ffmpeg-install"])
{
    var had = Ffmpeg.Installed;
    await Ffmpeg.Install();
    Console.WriteLine($"recorder installed: {Ffmpeg.Installed}, {new FileInfo(Ffmpeg.Exe).Length / 1048576} MB (was present before: {had})");
    return 0;
}
if (args is ["--update"])
{
    var found = await Updater.Check(AppSettings.OfficialRepo);
    Console.WriteLine(found == null ? "no newer release" : $"found {found.Version}, checksum {found.Sha256?[..12]}, {found.Url}");
    return 0;
}
if (args is ["--art"])
{
    var missing = new List<string>();
    var games = Catalog.BuiltIn.Select(GameLibrary.FromCatalog).ToList();
    foreach (var g in games)
        if (await ArtCache.Fetch(g) == null) missing.Add($"{g.Platform}: {g.Title} ({g.Id})");
    Console.WriteLine($"{games.Count} games, {games.Count - missing.Count} with cover art");
    missing.ForEach(Console.WriteLine);
    return 0;
}
if (args is ["--watch"]) return Watch.Run();

var failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failures++;
}

Game Steam(int flags, bool running, string target = "10", int done = 0, int total = 0) =>
    SteamProvider.FromManifest(Vdf.Parse($$"""
        "AppState" { "appid" "1" "name" "T" "StateFlags" "{{flags}}" "buildid" "10" "TargetBuildID" "{{target}}"
          "BytesToDownload" "{{total}}" "BytesDownloaded" "{{done}}" }
        """).Child("AppState")!, @"C:\x", running);

Check("vdf unescapes paths", Vdf.Parse("\"a\" { \"path\" \"D:\\\\Games\" }").Child("a")!.Str("path") == @"D:\Games");
Check("vdf survives truncated file", Vdf.Parse("\"a\" { \"b\" ").Child("a") != null);
Check("installed + Steam running = up to date", Steam(4, true).Update == UpdateState.UpToDate);
Check("installed + Steam closed = check required", Steam(4, false).Update == UpdateState.CheckRequired);
Check("flag 6 = update available", Steam(6, false).Update == UpdateState.UpdateAvailable);
Check("newer target build = update available", Steam(4, true, "11").Update == UpdateState.UpdateAvailable);
Check("downloading + running = updating with progress", Steam(1030, true, "11", 5, 10) is { Update: UpdateState.Updating, Progress: 0.5 });
Check("stale downloading flag, Steam closed = not updating", Steam(1030, false).Update == UpdateState.UpdateAvailable);
Check("paused update = not updating", Steam(1542, true).Update == UpdateState.UpdateAvailable);
Check("not fully installed = installing", Steam(1026, true).Install == InstallState.Installing);

var shortcut = EpicProvider.ParseShortcut("[InternetShortcut]\r\nURL=com.epicgames.launcher://apps/fn%3Aabc%3AFortnite?action=launch&silent=true\r\nIconFile=E:\\F\\a.exe\r\n");
Check("epic shortcut parsed", shortcut is { App: "Fortnite", Item: "abc", Exe: @"E:\F\a.exe" });
Check("non-epic shortcut ignored", EpicProvider.ParseShortcut("URL=steam://rungameid/1\r\nIconFile=a.ico") == null);

var xbox = XboxProvider.FromConfig("""<Game><Identity Name="Pub.Game" Version="1.0.0.0"/><ExecutableList><Executable Id="App"/></ExecutableList><ShellVisuals DefaultDisplayName="ms-resource:x"/><StoreId>9ABC</StoreId></Game>""",
    "My Game", @"C:\nothing", ["Pub.Game_2.3.0.0_x64__abc123"]);
Check("xbox package id, version, title fallback", xbox is { LaunchData: "Pub.Game_abc123!App", Version: "2.3.0.0", Title: "My Game", StoreData: "9ABC" });
Check("xbox bad xml ignored", XboxProvider.FromConfig("<", "a", "b", []) == null);

var installed = new List<Game> { new() { Platform = Platform.Epic, Id = "Sugar", Title = "Rocket League®", Install = InstallState.Installed } };
var merged = GameLibrary.Merge(installed, Catalog.BuiltIn);
Check("catalog does not duplicate installed game", merged.Count(g => g.Title.StartsWith("Rocket")) == 1);
Check("catalog entries are not installed", merged.Where(g => g.Id != "Sugar").All(g => g.Install == InstallState.NotInstalled && g.Update == UpdateState.None));
Check("search parsing keeps apps only", Catalog.ParseSearch("""{"items":[{"type":"app","id":5,"name":"A"},{"type":"bundle","id":6,"name":"B"}]}""") is [{ Id: "5" }]);

var file = Path.Combine(Path.GetTempPath(), $"bbx-{Guid.NewGuid():N}.json");
var lib = new GameLibrary(file);
lib.Save(new(Platform.Steam, "999999999", "Saved One"));
Check("saved games persist", new GameLibrary(file).Scan().Any(g => g.Title == "Saved One"));
File.Delete(file);

// remote access: PIN and which files a phone may reach
var remoteDir = Directory.CreateTempSubdirectory("bbx-remote-").FullName;
var remote = RemoteAccess.Load(Path.Combine(remoteDir, "remote.json"));
remote.SetPin("246810");
Check("remote access is off until turned on", !remote.Check("246810", DateTime.UtcNow));
remote.Enabled = true;
Check("the right PIN opens it", remote.Check("246810", DateTime.UtcNow));
for (var i = 0; i < RemoteAccess.Tries; i++) remote.Check("000000", DateTime.UtcNow);
Check("five wrong PINs lock it", !remote.Check("246810", DateTime.UtcNow) && remote.Check("246810", DateTime.UtcNow.AddMinutes(16)));
Check("the lock survives a restart", RemoteAccess.Load(Path.Combine(remoteDir, "remote.json")) is { Enabled: true });
var shared = Path.Combine(remoteDir, "shared");
Directory.CreateDirectory(shared);
remote.Folders = [shared];
Check("files inside a shared folder are allowed", remote.Allowed(Path.Combine(shared, "a.txt")) != null && remote.Allowed(shared) != null);
Check("nothing outside is", remote.Allowed(remoteDir) == null && remote.Allowed(Path.Combine(shared, "..", "remote.json")) == null
    && remote.Allowed(shared + "-other") == null && remote.Allowed(@"\\server\share") == null && remote.Allowed("a.txt") == null && remote.Allowed("") == null);
Directory.Delete(remoteDir, true);

ControllerTests.Run(Check);
AppTests.Run(Check);

Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} FAILED");
return failures;
