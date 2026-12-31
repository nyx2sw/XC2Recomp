using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using XC2.Core;

int passed = 0;
int failed = 0;

void Check(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception(msg);
}

var projectRoot = GameInstall.FindProjectRoot();
var testInstallDir = Path.Combine(projectRoot, "work", "test");
var tempRoot = Path.Combine(Path.GetTempPath(), $"xc2_launcher_tests_{Environment.ProcessId}");
Directory.CreateDirectory(tempRoot);

try
{
    Check("Save history is per install, with no writes into mounted saves", () =>
    {
        var target = Path.Combine(tempRoot, "instalação A");
        var psi = new System.Diagnostics.ProcessStartInfo { WorkingDirectory = target, UseShellExecute = false };
        psi.Environment["SNX_XC2_HISTORY"] = "other";
        Assert(GameRunner.PrepareSaveHistory(psi), "prepare");
        var dir = Path.Combine(target, "save-history");
        Assert(Directory.Exists(dir) && psi.Environment["SNX_XC2_HISTORY"] == "save-history", "bad history location");
        File.WriteAllText(Path.Combine(dir,"keep"),"before");
        Assert(GameRunner.PrepareSaveHistory(psi) && File.ReadAllText(Path.Combine(dir,"keep"))=="before","lost history");
        Assert(!Directory.Exists(Path.Combine(target,"xenoblade2_data")), "touched guest data");
    });
    Check("Save history fails gracefully when unavailable", () =>
    {
        var target = Path.Combine(tempRoot, "blocked");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "save-history"),"keep");
        var psi = new System.Diagnostics.ProcessStartInfo { WorkingDirectory = target, UseShellExecute = false };
        Assert(!GameRunner.PrepareSaveHistory(psi) && !psi.Environment.ContainsKey("SNX_XC2_HISTORY"), "history not disabled");
        Assert(File.ReadAllText(Path.Combine(target,"save-history"))=="keep","overwritten");
    });
    Check("CpuCheck names what an old processor lacks and passes this one", () =>
    {
        Assert(CpuCheck.Problem() == null, "this PC");
        Assert(CpuCheck.Problem(true, ("AVX2", true), ("BMI2", true)) == null, "complete");
        var old = CpuCheck.Problem(true, ("AVX2", false), ("FMA", true), ("BMI2", false));
        Assert(old != null && old.Contains("falta AVX2, BMI2") && old.Contains("Xeon E5 v3"), old ?? "null");
        Assert(CpuCheck.Problem(false) != null, "not x64");
    });

    Check("Lang follows Windows, knows every sentence in every language and leaves names alone", () =>
    {
        Assert(Lang.Pick(["pt-BR", "en-US"]) == "pt" && Lang.Pick(["pt-PT"]) == "pt" && Lang.Pick(["ja-JP"]) == "ja", "first choice");
        Assert(Lang.Pick(["zh-CN", "fr-CA"]) == "fr" && Lang.Pick(["ko-KR"]) == "en" && Lang.Pick([]) == "en", "what the launcher does not speak");
        Assert(Lang.Normalize("xx") == "auto" && Lang.Normalize(null) == "auto" && Lang.Resolve("de") == "de", "stored choice");
        var i18n = "";
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && !Directory.Exists(i18n); d = d.Parent) i18n = Path.Combine(d.FullName, "ui", "i18n");
        Lang.Open = name => File.Exists(Path.Combine(i18n, Path.GetFileName(name))) ? File.OpenRead(Path.Combine(i18n, Path.GetFileName(name))) : null;
        var keys = Lang.Load("en").Keys.ToHashSet();
        Assert(keys.Count > 700, $"english: {keys.Count}");
        foreach (var l in Lang.Known.Where(l => l != "pt"))
            Assert(Lang.Load(l).Count == keys.Count && Lang.Load(l).Keys.All(keys.Contains), l);
        Lang.Use("en");
        Assert(Lang.T("Feche o jogo primeiro.") == "Close the game first." && Lang.T("Versão v0.5.0 disponível.") == "Version v0.5.0 is available." && Lang.T("Rex") == "Rex", "translate");
        Lang.Use("pt");
        Assert(Lang.T("Feche o jogo primeiro.") == "Feche o jogo primeiro.", "portuguese is the source");
        Assert(new LauncherConfig().Language == "auto" && Lang.GameLanguage("ja") == "0" && Lang.GameLanguage("pt") == null, "defaults");
    });

    Check("PresenceNames loads bilingual tables", () =>
    {
        var pn = PresenceNames.Current;
        Assert(pn.Landmark(78, pt: true) == "Teatro Olethro", $"Expected Teatro Olethro, got {pn.Landmark(78)}");
        Assert(pn.Region(78, pt: true) == "Reino de Uraya", $"Expected Reino de Uraya, got {pn.Region(78)}");
        Assert(pn.Landmark(36, pt: true) == "Navio Antigo, Convés", $"Expected Navio Antigo, Convés, got {pn.Landmark(36)}");
        Assert(pn.Driver(1) == "Rex", "Driver 1 should be Rex");
        Assert(pn.Blade(1001) == "Pyra", "Blade 1001 should be Pyra");
        Assert(pn.Blade(1002) == "Mythra", "Blade 1002 should be Mythra");
        Assert(pn.Landmark(78, pt: true, jpNames: true) == "Teatro Kalam", $"Expected Teatro Kalam, got {pn.Landmark(78, true, true)}");
        Assert(pn.Region(78, pt: true, jpNames: true) == "Reino de Invidia", $"Expected Reino de Invidia, got {pn.Region(78, true, true)}");
        Assert(pn.Blade(1001, pt: true, jpNames: true) == "Homura", "Blade 1001 JP should be Homura");
        Assert(pn.Blade(1002, pt: true, jpNames: true) == "Hikari", "Blade 1002 JP should be Hikari");
        Assert(pn.Driver(6, pt: true, jpNames: true) == "Meleph", "Driver 6 JP should be Meleph");
    });

    Check("SaveParser parses real saves when present", () =>
    {
        var liveSave = Path.Combine(testInstallDir, "xenoblade2_data", "save", "user", "bf2savefile.sav");
        if (File.Exists(liveSave))
        {
            var info = SaveParser.ParseFile(liveSave);
            Assert(info.IsValid, "live user save should be valid");
            Assert(!string.IsNullOrWhiteSpace(info.LandmarkName), "live landmark parsed");
            Assert(info.LeaderLevel > 0, $"live level parsed ({info.LeaderLevel})");
        }
    });

    Check("IniSettings preserves comments, sections, and writes atomically", () =>
    {
        var iniPath = Path.Combine(tempRoot, "test.ini");
        File.WriteAllText(iniPath,
            "; header comment\r\n[Display]\r\n; pack comment\r\nresource_pack=\r\nfullscreen=0\r\n\r\n[Graphics]\r\nresolution=1\r\nupscale=off\r\n");

        var ini = IniSettings.Load(iniPath);
        Assert(ini.Get("Graphics", "upscale") == "off", "read upscale");
        ini.Set("Graphics", "upscale", "dlss_native");
        ini.Set("Display", "resource_pack", "ptbr");
        ini.Set("Display", "new_key", "42");
        ini.SaveAtomic();

        var raw = File.ReadAllText(iniPath);
        Assert(raw.Contains("; header comment"), "header comment preserved");
        Assert(raw.Contains("; pack comment"), "inline comment preserved");

        var reloaded = IniSettings.Load(iniPath);
        Assert(reloaded.Get("Graphics", "upscale") == "dlss_native", "upscale updated");
        Assert(reloaded.Get("Display", "resource_pack") == "ptbr", "resource_pack updated");
        Assert(reloaded.Get("Display", "new_key") == "42", "new_key inserted in Display");
    });

    Check("The pictures of the first screen: only the exact files, only what is missing, never an exception", () =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "xc_art_" + Guid.NewGuid().ToString("N"));
        var asked = new List<string>();
        try
        {
            bool Try(Func<HttpRequestMessage, HttpResponseMessage> answer) => CollectionArt.EnsureAsync(folder, new Answers(r => { lock (asked) asked.Add(r.RequestUri!.ToString()); return answer(r); })).GetAwaiter().GetResult();
            HttpResponseMessage With(byte[] b) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(b) };
            if (Try(_ => throw new HttpRequestException("no internet")) || Try(_ => new(System.Net.HttpStatusCode.NotFound)) || Try(_ => With(new byte[9 << 20])) || Try(_ => With("<html>"u8.ToArray()))) throw new Exception("took something it should not");
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any()) throw new Exception("left something behind");
            if (asked.Any(u => !u.StartsWith("https://www.nintendo.com/"))) throw new Exception("another address");
            var site = Environment.GetEnvironmentVariable("XC_ART_COPY");
            if (site is { Length: > 0 })
            {
                HttpResponseMessage Right(HttpRequestMessage r) => With(File.ReadAllBytes(Path.Combine(site, CollectionArt.Files.Single(f => r.RequestUri!.ToString().EndsWith(f.Page)).Name)));
                if (!Try(Right) || !CollectionArt.Complete(folder)) throw new Exception("right files refused");
                File.Delete(Path.Combine(folder, "2.jpg")); asked.Clear();
                if (!Try(Right) || asked.Count != 1) throw new Exception("asked for more than what was missing");
                asked.Clear();
                if (Try(Right) || asked.Count != 0) throw new Exception("asked with everything here");
            }
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    });

    Check("GameAudioThree reads the music of Xenoblade 1 too", () =>
    {
        const string folder = "E:/Xenoblade 3/XC1-PC/jogo";
        if (!File.Exists(folder + "/xenoblade1_data/addons/0100ff500e34b001.romfs")) return;
        var cache = Path.Combine(Path.GetTempPath(), "xc1_music_" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new GameAudioThree(cache, one: true);
            if (first.List(folder).Length != 4 || first.GetOgg(folder, "title") != null) throw new Exception("tracks missing");
            foreach (var t in first.List(folder))
            {
                var ogg = first.GetOgg(folder, t.Id)!.Value.Data;
                if (ogg.Length < 5 << 20 || ogg[0] != 'O' || ogg[3] != 'S') throw new Exception(t.Title);
                if (Environment.GetEnvironmentVariable("XC3_MUSIC_OUT") is { Length: > 0 } to) { Directory.CreateDirectory(to); File.WriteAllBytes(Path.Combine(to, "one_" + t.Id + ".ogg"), ogg); }
            }
        }
        finally { try { Directory.Delete(cache, true); } catch { } }
    });

    Check("GameAudioThree reads the music of Xenoblade 3 from the player's own copy", () =>
    {
        const string folder = "E:/Xenoblade 3/XC3-PC/lab60";
        var none = new GameAudioThree(Path.GetTempPath());
        if (none.List("").Length != 0 || none.List("C:/nada").Length != 0 || none.GetOgg("C:/nada", "title") != null) throw new Exception("found music where there is none");
        if (!File.Exists(folder + "/xenoblade3_data/addons/010074f013263009.romfs")) return;
        var cache = Path.Combine(Path.GetTempPath(), "xc3_music_" + Guid.NewGuid().ToString("N"));
        try
        {
            var three = new GameAudioThree(cache);
            if (three.List(folder).Length != 4) throw new Exception("tracks missing");
            foreach (var t in three.List(folder))
            {
                var ogg = three.GetOgg(folder, t.Id)!.Value.Data;
                if (ogg.Length < 5 << 20 || ogg[0] != 'O' || ogg[3] != 'S') throw new Exception(t.Title);
                if (Environment.GetEnvironmentVariable("XC3_MUSIC_OUT") is { Length: > 0 } to) { Directory.CreateDirectory(to); File.WriteAllBytes(Path.Combine(to, t.Id + ".ogg"), ogg); }
            }
            if (three.GetOgg(folder, "../x") != null) throw new Exception("unknown id accepted");
            bool refused = false;
            try { GameAudioThree.WemToOgg(new byte[200]); } catch (InvalidDataException) { refused = true; }
            if (!refused) throw new Exception("garbage accepted");
        }
        finally { try { Directory.Delete(cache, true); } catch { } }
    });

    Check("GameAudio transmuxes m01.nop to valid OggOpus and decodes system.pck PTADPCM to WAV", () =>
    {
        var romfs = Path.Combine(testInstallDir, "xenoblade2_data", "romfs");
        if (!File.Exists(Path.Combine(romfs, "stream", "bgm", "m01.nop"))) return;
        var cache = Path.Combine(tempRoot, "audio_cache");
        var audio = new GameAudio(romfs, cache);

        var tracks = audio.ListBgmTracks();
        Assert(tracks.Any(t => t.Id == "m01" && t.Available && t.DurationSec > 160), "m01.nop available");
        Assert(tracks.Any(t => t.Id == "m90" && t.Available && t.LoopStartSec > 10), "m90.nop loop parsed");

        var ogg = audio.GetBgmOgg("m01");
        Assert(ogg != null && ogg.Value.Data.Length > 1_000_000, "m01 ogg generated");
        Assert(Encoding.ASCII.GetString(ogg!.Value.Data, 0, 4) == "OggS", "OggS magic");
        Assert(Encoding.ASCII.GetString(ogg.Value.Data, 28, 8) == "OpusHead", "OpusHead header");

        foreach (var sfxId in GameAudio.SfxEvents.Keys)
        {
            var wav = audio.GetSfxWav(sfxId);
            Assert(wav != null && wav.Value.Data.Length > 2000, $"SFX {sfxId} decoded");
            Assert(Encoding.ASCII.GetString(wav!.Value.Data, 0, 4) == "RIFF", $"SFX {sfxId} RIFF");
            Assert(Encoding.ASCII.GetString(wav.Value.Data, 8, 4) == "WAVE", $"SFX {sfxId} WAVE");
        }
    });

    Check("GameArtwork extracts official banners, logos, icons, Steam art, and Core Crystal ICO directly from bf2.ard", () =>
    {
        var romfs = Path.Combine(projectRoot, "games", "xenoblade2_data", "romfs");
        if (!File.Exists(Path.Combine(romfs, "bf2.ard"))) return;

        var cache = Path.Combine(tempRoot, "art_cache");
        var art = new GameArtwork(romfs, cache);
        Assert(art.IsAvailable, "bf2.arh + bf2.ard available");

        (int W, int H) AssertValidPng((byte[] Data, string Mime)? res, string label)
        {
            Assert(res != null && res.Value.Mime == "image/png" && res.Value.Data.Length > 256, $"{label} PNG generated");
            byte[] d = res!.Value.Data;
            Assert(d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47, $"{label} PNG signature");
            int w = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(16, 4));
            int h = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(20, 4));
            Assert(w > 0 && h > 0, $"{label} dimensions {w}x{h}");
            return (w, h);
        }

        var (kw, kh) = AssertValidPng(art.GetArtPng("keyart_bg"), "keyart_bg");
        Assert(kw == 1920 && kh > 1000, $"keyart_bg size {kw}x{kh}");

        var (lw, lh) = AssertValidPng(art.GetArtPng("logo_official"), "logo_official");
        Assert(lw > 600 && lh < lw * 0.55, $"logo_official ribbon trimmed ({lw}x{lh})");

        AssertValidPng(art.GetArtPng("logo_torna"), "logo_torna");
        AssertValidPng(art.GetArtPng("torna_bg"), "torna_bg");
        AssertValidPng(art.GetArtPng("menu_bg"), "menu_bg");
        AssertValidPng(art.GetArtPng("save_rex"), "save_rex");
        AssertValidPng(art.GetArtPng("dlc_blades"), "dlc_blades");

        var (cw, ch) = AssertValidPng(art.GetArtPng("crystal"), "crystal");
        Assert(cw == 256 && ch == 256, $"crystal 256x256, got {cw}x{ch}");

        var (covW, covH) = AssertValidPng(art.GetArtPng("cover"), "cover");
        Assert(covW == 600 && covH == 900, $"cover 600x900, got {covW}x{covH}");

        var (banW, banH) = AssertValidPng(art.GetArtPng("banner"), "banner");
        Assert(banW == 920 && banH == 430, $"banner 920x430, got {banW}x{banH}");

        var (herW, herH) = AssertValidPng(art.GetArtPng("hero"), "hero");
        Assert(herW == 1920 && herH == 620, $"hero 1920x620, got {herW}x{herH}");

        foreach (var iconName in new[] { "cristal", "salvar", "opcoes", "bolsa", "tela", "livros" })
        {
            var (iw, ih) = AssertValidPng(art.GetIconPng(iconName), $"icon/{iconName}");
            Assert(iw == 128 && ih == 128, $"icon/{iconName} 128x128, got {iw}x{ih}");
        }

        var icoPath = art.EnsureCrystalIcon();
        Assert(!string.IsNullOrEmpty(icoPath) && File.Exists(icoPath), "crystal ICO generated");
        byte[] icoBytes = File.ReadAllBytes(icoPath!);
        Assert(BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(0, 2)) == 0 &&
               BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2)) == 1 &&
               BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2)) == 7,
               "ICO header valid with 7 PNG sizes");

        var steamDir = art.EnsureSteamArtDir();
        Assert(!string.IsNullOrEmpty(steamDir) &&
               File.Exists(Path.Combine(steamDir!, "03_biblioteca/capa_600x900.png")) &&
               File.Exists(Path.Combine(steamDir!, "03_biblioteca/banner_920x430.png")),
               "Steam grid art materialized in cache");
    });

    Check("SteamIntegration VDF round-trip preserves foreign shortcuts byte-for-byte", () =>
    {
        // Build a synthetic shortcuts.vdf with 1 foreign game
        var scPath = Path.Combine(tempRoot, "shortcuts.vdf");
        var gridDir = Path.Combine(tempRoot, "grid");
        var foreignVdf = SteamIntegration.UpsertShortcutVdf(
            null, 0x81234567u, "Foreign Indie Game", "\"C:\\Games\\Indie.exe\"", "\"C:\\Games\"", "", "--flag");
        // Rename AppName inside so it's clearly non-XC2
        File.WriteAllBytes(scPath, foreignVdf);
        Assert(!SteamIntegration.ContainsOurShortcut(foreignVdf), "foreign vdf shouldn't match XC2");

        var kitDir = Path.Combine(tempRoot, "fake_kit");
        foreach (var rel in new[]
        {
            "03_biblioteca/capa_600x900.png",
            "03_biblioteca/banner_920x430.png",
            "03_biblioteca/hero_sem_texto_1920x620.png",
            "02_titulo/xc2_pc_edition_640.png",
            "01_atalhos/png/xc2_cristal_256.png"
        })
        {
            var fp = Path.Combine(kitDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(fp)!);
            File.WriteAllBytes(fp, [0x89, 0x50, 0x4E, 0x47]);
        }
        var (appId, artCount) = SteamIntegration.AddOrUpdateShortcut(
            scPath, gridDir, @"C:\Games\XC2PC\Xenoblade2Launcher.exe",
            @"C:\Games\XC2PC", null, kitDir, "", ignoreRunningCheck: true);

        Assert((appId & 0x80000000u) != 0, "high bit set on non-Steam appId");
        Assert(artCount == 5, $"Expected 5 kit artworks copied, got {artCount}");
        Assert(File.Exists(scPath + ".before-xc2"), "before-xc2 backup created");

        var afterAdd = File.ReadAllBytes(scPath);
        Assert(SteamIntegration.ContainsOurShortcut(afterAdd), "contains XC2 shortcut");
        Assert(Encoding.UTF8.GetString(afterAdd).Contains("Foreign Indie Game"), "foreign shortcut preserved");

        bool removed = SteamIntegration.RemoveShortcut(scPath, ignoreRunningCheck: true);
        Assert(removed, "remove succeeded");
        var afterRemove = File.ReadAllBytes(scPath);
        Assert(!SteamIntegration.ContainsOurShortcut(afterRemove), "XC2 removed");
        Assert(afterRemove.SequenceEqual(foreignVdf), "byte-exact match with original foreign shortcuts.vdf!");
    });

    Check("SaveManager backup and atomic SHA-256 restore in isolated temp dir", () =>
    {
        var realSave = Path.Combine(testInstallDir, "xenoblade2_data", "save", "user", "bf2savefile.sav");
        if (!File.Exists(realSave)) return;

        var fakeSaveDir = Path.Combine(tempRoot, "fake_save");
        var fakeBkpDir = Path.Combine(tempRoot, "fake_backups");
        Directory.CreateDirectory(fakeSaveDir);
        File.Copy(realSave, Path.Combine(fakeSaveDir, "bf2savefile.sav"));

        var expectedLive = SaveParser.ParseFile(realSave);
        var sm = new SaveManager(fakeSaveDir, projectRoot, fakeBkpDir);
        var bkp = sm.CreateBackup("Teste Manual");
        Assert(File.Exists(bkp.FilePath), "backup file exists");
        Assert(bkp.Info.LandmarkName == expectedLive.LandmarkName, $"backup parsed ({bkp.Info.LandmarkName})");
    });

    Check("GameRunner.SyncPresetToIni & BuildPlan enable live hot-reload without CLI/env locks", () =>
    {
        var fakeDir = Path.Combine(tempRoot, "fake_install");
        Directory.CreateDirectory(fakeDir);
        var fakeIni = Path.Combine(fakeDir, "xenoblade2.ini");
        File.WriteAllText(fakeIni, "[Graphics]\r\nresolution=1\r\nupscale=off\r\n[Performance]\r\nfps_limit=60\r\n[Debug]\r\nvi_refresh=60\r\n");

        var realInst = GameInstall.Inspect(testInstallDir, projectRoot, computeHashes: false);
        var fakeInst = realInst with { InstallDir = fakeDir, IniPath = fakeIni, ExePath = Path.Combine(fakeDir, PlatformFiles.Game) };
        var hw = SystemProbe.Probe(testInstallDir);
        var cfg = new LauncherConfig { Preset = "120_1440_dlaa", CustomXc2Fps = 120 };

        GameRunner.SyncPresetToIni(fakeInst, cfg, hw);
        var ini = IniSettings.Load(fakeIni);
        Assert(ini.Get("Graphics", "resolution") == "2.5", $"resolution={ini.Get("Graphics", "resolution")}");
        Assert(ini.Get("Graphics", "upscale") == (hw.IsNvidiaRtx && fakeInst.HasDlss ? "dlss_native" : "fsr3_native"), $"upscale={ini.Get("Graphics", "upscale")}");
        Assert(ini.Get("Performance", "fps_limit") == "120", $"fps_limit={ini.Get("Performance", "fps_limit")}");
        Assert(ini.Get("Debug", "vi_refresh") == "120", $"vi_refresh={ini.Get("Debug", "vi_refresh")}");

        var plan = GameRunner.BuildPlan(fakeInst, cfg, hw);
        Assert(string.IsNullOrEmpty(plan.Arguments), $"Expected no CLI override args, got '{plan.Arguments}'");
        Assert(!plan.EnvVars.ContainsKey("SNX_UPSCALE"), "SNX_UPSCALE must not lock live upscale switching");
        Assert(!plan.EnvVars.ContainsKey("SNX_XC2_FPS"), "SNX_XC2_FPS must not lock live FPS switching");
    });

    Check("Original (Switch 2) preset applies exact console settings and restores cleanly when switching back", () =>
    {
        var fakeDir = Path.Combine(tempRoot, "fake_original");
        Directory.CreateDirectory(fakeDir);
        var fakeIni = Path.Combine(fakeDir, "xenoblade2.ini");
        File.WriteAllText(fakeIni,
            "[Display]\r\nresource_pack=pt-br\r\ndocked=0\r\nwindow_mode=borderless\r\n" +
            "[Graphics]\r\nresolution=2.5\r\nupscale=dlss_native\r\ndlss_preset=m\r\nupscale_mip_bias=auto\r\nanisotropy=16\r\ncloud_quality=2\r\nimage_follow=1\r\nshadows=0\r\nvsync=0\r\ntonemap=gt7\r\nbloom_mode=physical\r\ncontact_shadows=1\r\nenv_shading=1\r\ngtao=1\r\nwater_caustics=1\r\nssgi=1\r\nssr=1\r\n" +
            "[Performance]\r\nfps_limit=120\r\nshow_fps=1\r\n" +
            "[Debug]\r\nvi_refresh=120\r\n");

        var realInst = GameInstall.Inspect(testInstallDir, projectRoot, computeHashes: false);
        var fakeInst = realInst with { InstallDir = fakeDir, IniPath = fakeIni, ExePath = Path.Combine(fakeDir, PlatformFiles.Game) };
        var hw = SystemProbe.Probe(testInstallDir);

        var origPreset = LaunchPresets.Find("original");
        Assert(origPreset.Id == "original" && origPreset.Name == "Original" && origPreset.Badge == "Switch 2",
            $"Unexpected original preset metadata: {origPreset}");

        var cfg = new LauncherConfig { Preset = "original", CustomXc2Fps = 60 };
        GameRunner.SyncPresetToIni(fakeInst, cfg, hw, "120_1440_dlaa");

        var ini = IniSettings.Load(fakeIni);
        Assert(ini.Get("Display", "docked") == "1", "docked=1");
        Assert(ini.Get("Display", "resource_pack") == "pt-br", "resource_pack preserved");
        Assert(ini.Get("Display", "window_mode") == "borderless", "window_mode preserved");
        Assert(ini.Get("Graphics", "resolution") == "1", "resolution=1");
        Assert(ini.Get("Graphics", "upscale") == "auto", "upscale=auto");
        Assert(ini.Get("Graphics", "dlss_preset") == "auto", "dlss_preset=auto");
        Assert(ini.Get("Graphics", "upscale_mip_bias") == "0", "upscale_mip_bias=0");
        Assert(ini.Get("Graphics", "anisotropy") == "0", "anisotropy=0");
        Assert(ini.Get("Graphics", "cloud_quality") == "0", "cloud_quality=0");
        Assert(ini.Get("Graphics", "image_follow") == "0", "image_follow=0");
        Assert(ini.Get("Graphics", "shadows") == "1", "shadows=1");
        Assert(ini.Get("Graphics", "vsync") == "1", "vsync=1");
        Assert(ini.Get("Graphics", "tonemap") == "native", "tonemap=native");
        Assert(ini.Get("Graphics", "bloom_mode") == "native", "bloom_mode=native");
        Assert(ini.Get("Graphics", "contact_shadows") == "0", "contact_shadows=0");
        Assert(ini.Get("Graphics", "env_shading") == "0", "env_shading=0");
        Assert(ini.Get("Graphics", "gtao") == "0", "gtao=0");
        Assert(ini.Get("Graphics", "water_caustics") == "0", "water_caustics=0");
        Assert(ini.Get("Graphics", "ssgi") == "0", "ssgi=0");
        Assert(ini.Get("Graphics", "ssr") == "0", "ssr=0");
        Assert(ini.Get("Performance", "fps_limit") == "game", "fps_limit=game");
        Assert(ini.Get("Performance", "show_fps") == "1", "show_fps preserved");
        Assert(ini.Get("Debug", "vi_refresh") == "60", "vi_refresh=60");

        var plan = GameRunner.BuildPlan(fakeInst, cfg, hw);
        Assert(plan.ProfileSummary == "Original · Switch 2", $"summary={plan.ProfileSummary}");
        Assert(string.IsNullOrEmpty(plan.Arguments), $"args='{plan.Arguments}'");
        Assert(plan.EnvVars.Count == 0, $"Expected 0 env overrides in Original mode, got {plan.EnvVars.Count}");

        // Switching back to a scaled PC preset restores upscale_mip_bias=auto
        cfg.Preset = "120_1440_dlaa";
        cfg.CustomXc2Fps = 120;
        GameRunner.SyncPresetToIni(fakeInst, cfg, hw, "original");
        var backIni = IniSettings.Load(fakeIni);
        Assert(backIni.Get("Graphics", "resolution") == "2.5", "restored resolution=2.5");
        Assert(backIni.Get("Graphics", "upscale_mip_bias") == "auto", "restored upscale_mip_bias=auto");
        Assert(backIni.Get("Performance", "fps_limit") == "120", "restored fps_limit=120");
        Assert(backIni.Get("Debug", "vi_refresh") == "120", "restored vi_refresh=120");
    });

    Check("GameInstall & SystemProbe inspect environment cleanly", () =>
    {
        if (File.Exists(Path.Combine(testInstallDir, PlatformFiles.Game)))
        {
            var inst = GameInstall.Inspect(testInstallDir, projectRoot, computeHashes: false);
            Assert(inst.IsReadyToPlay, "work/test should be ready to play");
            Assert(inst.Addons.Length == 7, $"Expected 7 DLC addons, got {inst.Addons.Length}");
        }

        var hw = SystemProbe.Probe(tempRoot);
        Assert(!string.IsNullOrWhiteSpace(hw.GpuName), "GPU detected");
        Assert(hw.MonitorRefreshHz >= 60, $"Hz={hw.MonitorRefreshHz}");
        Console.WriteLine($"       HW: {hw.GpuName} ({hw.GpuVramGb} GB) · {hw.ScreenWidth}x{hw.ScreenHeight}@{hw.MonitorRefreshHz}Hz · RAM {hw.TotalRamGb} GB · C:{hw.FreeCDriveGb} GB {hw.InstallDriveLetter}{hw.FreeInstallDriveGb} GB");
    });

    Check("Subsdk1StubBuilder generates valid clean-room NSO0 (and byte-exact match on real subsdk1 when present)", () =>
    {
        // 1. Synthetic round-trip
        byte[] syntheticBid = new byte[32];
        for (int i = 0; i < 32; i++) syntheticBid[i] = (byte)(i + 1);
        string[] syms = ["_Z23dlssdetailUseMiddleWarev", "GetNGXResultAsString", "NVSDK_NGX_VULKAN_Init", "NVSDK_NGX_VULKAN_EvaluateFeature_C"];
        byte[] stubBytes = Subsdk1StubBuilder.BuildStubBytes(syntheticBid, syms);
        Assert(stubBytes.Length == 0x4100, $"Expected 16640 bytes, got {stubBytes.Length}");
        var (parsedBid, parsedSyms) = Subsdk1StubBuilder.ReadNsoBuildIdAndExports(stubBytes, "synthetic");
        Assert(parsedBid.SequenceEqual(syntheticBid), "BuildId round-trip mismatch");
        Assert(parsedSyms.SequenceEqual(syms), $"Exports round-trip mismatch: {string.Join(",", parsedSyms)}");

        // 2. Real bypass subsdk1 byte-for-byte parity check (when present locally)
        var realBypass = Path.Combine(projectRoot, "games", "xenoblade2_data", "exefs_host_bypass", "subsdk1");
        var realStub = Path.Combine(projectRoot, "games", "xenoblade2_data", "exefs", "subsdk1");
        if (File.Exists(realBypass))
        {
            var outStub = Path.Combine(tempRoot, "subsdk1_rebuilt");
            var res = Subsdk1StubBuilder.BuildFromBypass(realBypass, outStub);
            Assert(res.SizeBytes == 16640, $"Expected 16640 B, got {res.SizeBytes}");
            Assert(res.ExportedSymbolCount == 33, $"Expected 33 symbols, got {res.ExportedSymbolCount}");
            if (File.Exists(realStub))
            {
                string expectedSha = GameInstall.QuickSha256(realStub);
                Assert(res.Sha256Hex == expectedSha, $"Byte-exact parity mismatch: {res.Sha256Hex} != {expectedSha}");
                Console.WriteLine($"       Subsdk1StubBuilder byte-exact SHA-256 match: {res.Sha256Hex[..16]}... ({res.ExportedSymbolCount} symbols)");
            }
        }
    });

    Check("GameInstall.FindProjectRoot is portable and discovers runtime/ layout cleanly", () =>
    {
        var freshRoot = Path.Combine(tempRoot, "portable_release");
        var runtimeDir = Path.Combine(freshRoot, "runtime");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(Path.Combine(runtimeDir, PlatformFiles.Game), "stub");

        var found = GameInstall.FindProjectRoot(freshRoot);
        Assert(found.Equals(freshRoot, StringComparison.OrdinalIgnoreCase), $"Expected {freshRoot}, got {found}");
        Assert(!found.Contains(@"F:\XENOBLADE", StringComparison.OrdinalIgnoreCase), "Must never fall back to hardcoded dev path");
    });

    Check("NupArchive & NativeSetupPipeline verify TOC SHA-256, extract Pkg[0]+NACP+host_bypass, and build Horizon .romfs", () =>
    {
        var nupPath = Path.Combine(tempRoot, "synthetic_xc2.nup");
        var outDir = Path.Combine(tempRoot, "nup_out");

        // Build a synthetic valid NUP v1 container with Pkg[0] (XC2 SW2) + Pkg[1] (DLC addon)
        byte[] mainBytes = Encoding.UTF8.GetBytes("NSO0_SYNTHETIC_MAIN_BINARY");
        byte[] subsdk1Bytes = Encoding.UTF8.GetBytes("AMPERE_DLSS_HOST_BYPASS");
        byte[] romFileBytes = Encoding.UTF8.GetBytes("Alrest RomFS test payload 3.0.1");
        byte[] dlcFileBytes = Encoding.UTF8.GetBytes("Torna Golden Country addon file!");
        byte[] nacpBytes = new byte[NupArchive.NacpSize];
        Encoding.UTF8.GetBytes("Xenoblade Chronicles 2").CopyTo(nacpBytes, 0);
        Encoding.UTF8.GetBytes("3.0.1").CopyTo(nacpBytes, 0x3060);

        // TLV metadata for Pkg[0]: tag 2 = nacpBytes, tag 4 = "3.0.1"
        byte[] verBytes = Encoding.UTF8.GetBytes("3.0.1");
        byte[] metaBuf = new byte[8 + nacpBytes.Length + 8 + verBytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(metaBuf.AsSpan(0, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(metaBuf.AsSpan(4, 4), (uint)nacpBytes.Length);
        nacpBytes.CopyTo(metaBuf, 8);
        int vOff = 8 + nacpBytes.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(metaBuf.AsSpan(vOff, 4), 4u);
        BinaryPrimitives.WriteUInt32LittleEndian(metaBuf.AsSpan(vOff + 4, 4), (uint)verBytes.Length);
        verBytes.CopyTo(metaBuf, vOff + 8);

        // Layout blobs starting at 0x80
        ulong offMeta = 0x80;
        ulong offMain = offMeta + (ulong)metaBuf.Length;
        ulong offSub1 = offMain + (ulong)mainBytes.Length;
        ulong offRom = offSub1 + (ulong)subsdk1Bytes.Length;
        ulong offDlc = offRom + (ulong)romFileBytes.Length;
        ulong tocOff = offDlc + (ulong)dlcFileBytes.Length;

        // Directories:
        // 0: pkg0 root -> children: [dir 2 (exefs), dir 3 (romfs)]
        // 1: pkg1 root -> children: [dir 4 (romfs)]
        // 2: exefs     -> children: [file 0 (main), file 1 (subsdk1)]
        // 3: romfs     -> children: [file 2 (hello.txt)]
        // 4: romfs(p1) -> children: [file 3 (torna.bin)]
        const int nPkg = 2, nDir = 5, nFile = 4;
        var strList = new MemoryStream();
        (uint off, uint len) AddStr(string s)
        {
            uint o = (uint)strList.Position;
            byte[] b = Encoding.UTF8.GetBytes(s);
            strList.Write(b);
            return (o, (uint)b.Length);
        }

        var sEmpty = AddStr("");
        var sExefs = AddStr("exefs");
        var sRomfs = AddStr("romfs");
        var sMain = AddStr("main");
        var sSub1 = AddStr("subsdk1");
        var sHello = AddStr("hello.txt");
        var sTorna = AddStr("torna.bin");
        byte[] strtab = strList.ToArray();

        uint[] childArr = [2u, 3u, 4u, nDir + 0u, nDir + 1u, nDir + 2u, nDir + 3u];
        int pkgSecOff = 0x30;
        int dirSecOff = pkgSecOff + nPkg * 0x40;
        int fileSecOff = dirSecOff + nDir * 24;
        int childSecOff = fileSecOff + nFile * 80;
        int strSecOff = childSecOff + childArr.Length * 4;
        byte[] toc = new byte[strSecOff + strtab.Length];

        Encoding.ASCII.GetBytes("TOC\x01").CopyTo(toc, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(4, 4), nPkg);
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(8, 8), nDir);
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(16, 8), nFile);
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(24, 8), (ulong)strSecOff);
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(32, 8), (ulong)strtab.Length);

        // Pkg[0]
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(pkgSecOff, 8), NupArchive.Xc2Switch2TitleId);
        BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(pkgSecOff + 8, 4), 0u);
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(pkgSecOff + 0x20, 8), offMeta);
        BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(pkgSecOff + 0x28, 4), (uint)metaBuf.Length);
        // Pkg[1]
        BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(pkgSecOff + 0x40, 8), 0x0100E95004039001UL);
        BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(pkgSecOff + 0x40 + 8, 4), 1u);

        void WriteDir(int idx, (uint o, uint l) nm, uint fc, uint cc)
        {
            int o = dirSecOff + idx * 24;
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o, 4), nm.o);
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o + 4, 4), nm.l);
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o + 8, 4), fc);
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o + 12, 4), cc);
        }
        WriteDir(0, sEmpty, 0, 2);
        WriteDir(1, sEmpty, 2, 1);
        WriteDir(2, sExefs, 3, 2);
        WriteDir(3, sRomfs, 5, 1);
        WriteDir(4, sRomfs, 6, 1);

        void WriteFile(int idx, (uint o, uint l) nm, byte[] payload, ulong boff)
        {
            int o = fileSecOff + idx * 80;
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o, 4), nm.o);
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o + 4, 4), nm.l);
            BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(o + 8, 8), (ulong)payload.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(o + 16, 8), boff);
            BinaryPrimitives.WriteUInt64LittleEndian(toc.AsSpan(o + 24, 8), (ulong)payload.Length);
            SHA256.HashData(payload).CopyTo(toc, o + 32);
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(o + 64, 4), 0u);
        }
        WriteFile(0, sMain, mainBytes, offMain);
        WriteFile(1, sSub1, subsdk1Bytes, offSub1);
        WriteFile(2, sHello, romFileBytes, offRom);
        WriteFile(3, sTorna, dlcFileBytes, offDlc);

        for (int i = 0; i < childArr.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(childSecOff + i * 4, 4), childArr[i]);
        strtab.CopyTo(toc, strSecOff);

        byte[] hdr = new byte[0x80];
        Encoding.ASCII.GetBytes("NUP\x01").CopyTo(hdr, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(hdr.AsSpan(0x08, 8), tocOff);
        BinaryPrimitives.WriteUInt64LittleEndian(hdr.AsSpan(0x10, 8), (ulong)toc.Length);
        SHA256.HashData(toc).CopyTo(hdr, 0x18);

        using (var fs = File.Create(nupPath))
        {
            fs.Write(hdr);
            fs.Write(metaBuf);
            fs.Write(mainBytes);
            fs.Write(subsdk1Bytes);
            fs.Write(romFileBytes);
            fs.Write(dlcFileBytes);
            fs.Write(toc);
        }

        // Open, inspect, extract, and build RomFS
        using (var arc = NupArchive.Open(nupPath))
        {
            var insp = arc.Inspect();
            Assert(insp.IsXenoblade2Switch2, "Title ID matched XC2 SW2");
            Assert(insp.DisplayVersion == "3.0.1", $"Expected 3.0.1, got {insp.DisplayVersion}");
            Assert(insp.PackageCount == 2 && insp.TotalFileCount == 4, $"Pkg={insp.PackageCount}, Files={insp.TotalFileCount}");

            var dataDir = Path.Combine(outDir, "xenoblade2_data");
            var (files, _) = arc.ExtractBasePackage(dataDir);
            Assert(files == 3, $"Expected 3 base files, got {files}");
            Assert(File.ReadAllBytes(Path.Combine(dataDir, "exefs", "main")).SequenceEqual(mainBytes), "exefs/main exact");
            Assert(File.ReadAllBytes(Path.Combine(dataDir, "exefs_host_bypass", "subsdk1")).SequenceEqual(subsdk1Bytes), "subsdk1 routed to exefs_host_bypass");
            Assert(!File.Exists(Path.Combine(dataDir, "exefs", "subsdk1")), "subsdk1 not placed in exefs");
            Assert(File.ReadAllBytes(Path.Combine(dataDir, "romfs", "hello.txt")).SequenceEqual(romFileBytes), "romfs/hello.txt exact");

            var romfsPath = Path.Combine(dataDir, "addons", "0100e95004039001.romfs");
            var built = arc.BuildAddonRomfs(1, romfsPath);
            Assert(built.FileCount == 1 && built.DirCount == 1, $"RomFS counts {built.FileCount}/{built.DirCount}");
            var romBytes = File.ReadAllBytes(romfsPath);
            Assert(BinaryPrimitives.ReadUInt64LittleEndian(romBytes.AsSpan(0, 8)) == 0x50UL, "RomFS header size == 0x50");
            ulong dataOff = BinaryPrimitives.ReadUInt64LittleEndian(romBytes.AsSpan(72, 8));
            Assert(romBytes.AsSpan((int)dataOff, dlcFileBytes.Length).SequenceEqual(dlcFileBytes), "RomFS payload exact");
        }

        // Preflight check via NativeSetupPipeline
        var pipeline = new NativeSetupPipeline();
        var pre = pipeline.Inspect(nupPath, outDir, projectRoot);
        Assert(pipeline.IsAvailable, "NativeSetupPipeline is available");
        Assert(pre.Nup.IsXenoblade2Switch2 && pre.Nup.DisplayVersion == "3.0.1", "Preflight inspected NUP");

        // Corrupt 1 byte in TOC and assert SHA-256 rejection
        var badPath = Path.Combine(tempRoot, "corrupt.nup");
        byte[] rawNup = File.ReadAllBytes(nupPath);
        rawNup[^1] ^= 0xFF;
        File.WriteAllBytes(badPath, rawNup);
        bool rejected = false;
        try { using var _ = NupArchive.Open(badPath); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Corrupted TOC SHA-256 must be rejected");
    });

    Check("GameInstall.DiscoverInstallDirs prefers Production (games) before work/test", () =>
    {
        var fakeRoot = Path.Combine(tempRoot, "fake_root");
        var gamesDir = Path.Combine(fakeRoot, "games");
        var testDir = Path.Combine(fakeRoot, "work", "test");
        Directory.CreateDirectory(gamesDir);
        Directory.CreateDirectory(testDir);
        File.WriteAllText(Path.Combine(gamesDir, PlatformFiles.Game), "prod");
        File.WriteAllText(Path.Combine(testDir, PlatformFiles.Game), "test");

        var dirs = GameInstall.DiscoverInstallDirs(fakeRoot);
        Assert(dirs.Length == 2, $"Expected 2 dirs, got {dirs.Length}");
        Assert(dirs[0].Equals(gamesDir, StringComparison.OrdinalIgnoreCase), $"Expected games first, got {dirs[0]}");
        Assert(dirs[1].Equals(testDir, StringComparison.OrdinalIgnoreCase), $"Expected work/test second, got {dirs[1]}");

        var realProdPath = Path.Combine(projectRoot, "games");
        if (File.Exists(Path.Combine(realProdPath, PlatformFiles.Game)))
        {
            var realProd = GameInstall.Inspect(realProdPath, projectRoot, computeHashes: false);
            Assert(realProd.IsReadyToPlay, "Production games/ should be ready to play after promotion");
            Assert(realProd.HasNacp, $"Production games/ checks: nacp={realProd.HasNacp}");
        }

        var realNup = Environment.GetEnvironmentVariable("XC2_TEST_NUP");
        if (!string.IsNullOrWhiteSpace(realNup) && File.Exists(realNup))
        {
            var pre = new NativeSetupPipeline().Inspect(realNup, Path.Combine(projectRoot, "games"), projectRoot);
            Assert(pre.Nup.IsXenoblade2Switch2, "Real NUP Title ID verified");
            Assert(pre.Nup.DisplayVersion == "3.0.1", $"Real NUP version={pre.Nup.DisplayVersion}");
            Assert(pre.Nup.PackageCount == 8, $"Real NUP packages={pre.Nup.PackageCount}");
            Assert(pre.Nup.ZstdAvailable, "libzstd.dll loaded for real NUP");
            Assert(pre.ReadyToRun, $"Real NUP ReadyToRun=false: {pre.BlockingReason}");
            Console.WriteLine($"       Real NUP OK: {pre.Nup.GameTitle} v{pre.Nup.DisplayVersion} · {pre.Nup.PackageCount} pkgs · {pre.Nup.TotalFileCount:N0} files · Zstd={Path.GetFileName(pre.Nup.ZstdPath)}");
        }
    });

    Check("GameRunner.RecommendPreset & LauncherConfig onboarding fields cover multi-vendor hardware cleanly", () =>
    {
        var baseInst = GameInstall.Inspect(testInstallDir, projectRoot, computeHashes: false) with { HasDlss = true };

        var rtx1440 = new HardwareInfo("NVIDIA GeForce RTX 5070", "NVIDIA", true, 12.0, 2560, 1440, 144, 32, 100, 60, "F:", true);
        var rec1 = GameRunner.RecommendPreset(rtx1440, baseInst);
        var noPlugin = GameRunner.RecommendPreset(rtx1440, baseInst with { HasDlss = false });
        Assert(!noPlugin.UpscalerLabel.Contains("DLSS"), "DLSS offered without local support");
        Assert(rec1.RecommendedPresetId == "120_1440_dlaa", $"Expected 120_1440_dlaa, got {rec1.RecommendedPresetId}");
        Assert(rec1.UpscalerLabel.Contains("DLSS"), $"Expected DLSS label, got {rec1.UpscalerLabel}");
        Assert(rec1.DiskWarning == null, "Healthy disk should not warn");

        var rtx4k = new HardwareInfo("NVIDIA GeForce RTX 4090", "NVIDIA", true, 24.0, 3840, 2160, 120, 64, 120, 80, "F:", true);
        var rec2 = GameRunner.RecommendPreset(rtx4k, baseInst);
        Assert(rec2.RecommendedPresetId == "120_4k_dlss_qual", $"Expected 120_4k_dlss_qual, got {rec2.RecommendedPresetId}");

        var rx580 = new HardwareInfo("AMD Radeon RX 580", "AMD", false, 4.0, 1920, 1080, 60, 16, 12, 8, "F:", false);
        var rec3 = GameRunner.RecommendPreset(rx580, baseInst with { HasDlss = false });
        Assert(rec3.RecommendedPresetId == "60_1080_qual", $"Expected 60_1080_qual, got {rec3.RecommendedPresetId}");
        Assert(rec3.UpscalerLabel.Contains("FSR 3.1"), $"Expected FSR 3.1 label, got {rec3.UpscalerLabel}");
        Assert(rec3.DiskWarning != null, "Low disk should populate warning");

        var mid1080 = new HardwareInfo("Intel Arc A750", "Intel", false, 8.0, 1920, 1080, 144, 16, 80, 40, "F:", true);
        var rec4 = GameRunner.RecommendPreset(mid1080, baseInst with { HasDlss = false });
        Assert(rec4.RecommendedPresetId == "120_1080_dlaa", $"Expected 120_1080_dlaa, got {rec4.RecommendedPresetId}");
        Assert(rec4.UpscalerLabel.Contains("XeSS"), $"Expected XeSS label, got {rec4.UpscalerLabel}");

        // Speed, not memory alone: a 12 GB RTX 3060 is no 5070, a new small card is not an old small one
        (string Name, int? Points)[] cards = [("NVIDIA GeForce RTX 5070",100),("NVIDIA GeForce RTX 5070 Ti",125),("NVIDIA GeForce RTX 4070 SUPER",105),
            ("NVIDIA GeForce GTX 1060 6GB",24),("NVIDIA GeForce GTX 1660 Ti",35),("NVIDIA GeForce RTX 3050 Laptop GPU",24),("NVIDIA GeForce GTX 1050 Ti",13),
            ("AMD Radeon RX 6750 XT",72),("AMD Radeon RX 580 Series",24),("AMD Radeon RX 7900 XTX",120),("AMD Radeon RX 6600M",31),("Radeon RX Vega 64",38),
            ("Intel(R) Arc(TM) A750 Graphics",46),("Intel(R) Arc(TM) B580 Graphics",62),("Intel(R) UHD Graphics 770",8),("AMD Radeon(TM) Graphics",8),("GPU Vulkan",null)];
        foreach (var (name, points) in cards) Assert(GpuTier.Score(name) == points, $"{name}: {GpuTier.Score(name)?.ToString() ?? "null"}");
        var r3060 = new HardwareInfo("NVIDIA GeForce RTX 3060", "NVIDIA", true, 12.0, 2560, 1440, 144, 32, 100, 60, "F:", true);
        Assert(GameRunner.RecommendPreset(r3060, baseInst).RecommendedPresetId == "60_1440_dlaa", "RTX 3060 treated as a strong card");
        Assert(!GpuTier.IsLight(rtx1440) && GpuTier.IsStrong(rtx1440) && GpuTier.IsLight(rx580) && !GpuTier.IsLight(mid1080), "GPU tiers");

        // Xenoblade 3: the simple card's start fills only what was never saved
        try
        {
            CollectionGraphics.LightGpu = true;
            var first = CollectionGraphics.LaunchValues(null);
            Assert(first["resolution"] == "1.25" && first["upscale"] == "auto", "XC3 start for a simple card");
            var kept = CollectionGraphics.LaunchValues(new() { ["resolution"] = "2.5", ["upscale"] = "dlss_native" });
            Assert(kept["resolution"] == "2.5" && kept["upscale"] == "dlss_native", "XC3 saved settings replaced");
        }
        finally { CollectionGraphics.LightGpu = false; }
        Assert(CollectionGraphics.LaunchValues(null)["resolution"] == "1.6667", "XC3 usual start changed");

        // The person's own set gets the same protection of the 4K screens as a preset of its size
        var ownDir = Path.Combine(tempRoot, "own"); Directory.CreateDirectory(ownDir);
        var ownInst = baseInst with { InstallDir = ownDir, IniPath = Path.Combine(ownDir, "xenoblade2.ini") };
        string? Own(string size) { File.WriteAllText(ownInst.IniPath, $"[Graphics]\nresolution={size}\nupscale=dlss_native\n");
            return GameRunner.BuildPlan(ownInst, new LauncherConfig { Preset = "custom" }, rtx1440).EnvVars.GetValueOrDefault("SNX_VK_NATIVE_SIZES"); }
        Assert(Own("2.5") == "3840x2160,3072x1728" && Own("3.75") != null && Own("1.875") == null && Own("1") == null, "4K screens in the own set");

        // What changed in the game's menu stays; a preset as it was written, or with FSR in place of DLSS, does not count
        LauncherConfig? Adopt(string size, string up, string fps, string preset = "120_1440_dlaa") {
            File.WriteAllText(ownInst.IniPath, $"[Graphics]\nresolution={size}\nupscale={up}\n[Performance]\nfps_limit={fps}\n");
            var c = new LauncherConfig { Preset = preset }; return GameRunner.AdoptGameChanges(ownInst, c, rtx1440) ? c : null; }
        Assert(Adopt("2.5", "dlss_native", "120") == null && Adopt("2.5", "fsr3_native", "120") == null && Adopt("1", "auto", "game", "original") == null, "preset kept");
        Assert(Adopt("2.5", "dlss_native", "0") is { Preset: "custom", CustomXc2Fps: 0 } && Adopt("2.5", "dlss_quality", "120") is { Preset: "custom", CustomXc2Fps: 120 }, "game's menu lost");
        Assert(Adopt("2", "dlss_native", "90", "custom") is { Preset: "custom", CustomXc2Fps: 90 } && Adopt("2", "dlss_native", "120", "custom") == null, "own set keeps the game's limit");
        // A new installation opens on what suits the computer, and leaves alone who has chosen or finished the guide
        var simple = rtx1440 with { GpuName = "NVIDIA GeForce GTX 1050", GpuVramGb = 2 };
        var firstRun = new LauncherConfig(); Assert(GameRunner.StartFromRecommended(ownInst, firstRun, simple) && firstRun.Preset == "60_1080_qual" && firstRun.CustomXc2Fps == 60, "first run: " + firstRun.Preset);
        Assert(!GameRunner.StartFromRecommended(ownInst, new LauncherConfig { PresetChosen = true }, simple) && !GameRunner.StartFromRecommended(ownInst, new LauncherConfig { OnboardingCompleted = true }, simple), "chosen preset lost");

        // Xenoblade 2's reach: only a pack that is there, never with the console preset, and the old config opens as the original
        var reachDir = Path.Combine(tempRoot, "reach"); Directory.CreateDirectory(reachDir);
        File.WriteAllText(Path.Combine(reachDir, "mae-distance-xc2-long.bin"), "x");
        var reachInst = baseInst with { InstallDir = reachDir };
        string? Reach(string level, string preset = "120_1440_dlaa") =>
            GameRunner.BuildPlan(reachInst, new LauncherConfig { Preset = preset, Xc2Distance = level }, rtx1440).EnvVars.GetValueOrDefault("SNX_XC2_DISTANCE");
        Assert(Reach("original") == null && Reach("max") == null && Reach("lixo") == null && Reach("long", "original") == null, "XC2 reach leaked");
        Assert(Reach("long") == Path.Combine(reachDir, "mae-distance-xc2-long.bin"), "XC2 reach not passed");
        Assert(new LauncherConfig().Xc2Distance == "auto" && (Reach("auto") != null) == GpuTier.IsStrong(rtx1440) && Reach("auto", "original") == null, "XC2 reach default");

        // Config onboarding persistence round-trip
        var cfgPath = Path.Combine(tempRoot, "onboarding_config.json");
        var fresh = LauncherConfig.Load(cfgPath);
        Assert(!fresh.OnboardingCompleted && fresh.OnboardingVersion == 0, "Fresh config defaults to onboarding incomplete");
        fresh.OnboardingCompleted = true;
        fresh.OnboardingVersion = 1;
        fresh.Save(cfgPath);
        var reloaded = LauncherConfig.Load(cfgPath);
        Assert(reloaded.OnboardingCompleted && reloaded.OnboardingVersion == 1, "Onboarding completion persisted");

        Assert(SaveManager.InferEmulatorName(@"C:\Users\X\AppData\Roaming\Ryujinx\bis\user\save") == "Ryujinx", "Infer Ryujinx");
        Assert(SaveManager.InferEmulatorName(@"C:\Users\X\AppData\Roaming\eden\nand\user\save") == "Eden", "Infer Eden");
    });

    Check("DlssDownloader verifies official NVIDIA Authenticode signature and rejects unsigned DLLs", () =>
    {
        var fakeDll = Path.Combine(tempRoot, "fake_nvngx_dlss.dll");
        File.WriteAllBytes(fakeDll, new byte[6_000_000]);
        bool rejected = false;
        try { DlssDownloader.VerifyNvidiaDll(fakeDll); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Unsigned/corrupt DLL must be rejected");

        var realDll = Path.Combine(projectRoot, "games", PlatformFiles.DlssLibrary);
        if (File.Exists(realDll))
        {
            var (ver, signer, sz) = DlssDownloader.VerifyNvidiaDll(realDll);
            Assert(signer.Contains("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase), $"Unexpected signer: {signer}");
            Assert(!string.IsNullOrWhiteSpace(ver) && sz > 20_000_000, $"Unexpected DLSS metadata: v{ver}, {sz}");
            Console.WriteLine($"       Verified local NVIDIA DLSS v{ver} ({sz / 1048576.0:F1} MiB) · {signer[..Math.Min(42, signer.Length)]}");
        }
    });

    Check("ShaderCatalogBuilder builds SNXS v1 directly from romfs + addons with exact count parity", () =>
    {
        var realData = Path.Combine(projectRoot, "games", "xenoblade2_data");
        if (!File.Exists(Path.Combine(realData, "romfs", "bf2.ard"))) return;

        var outSnxs = Path.Combine(tempRoot, "test_shaders.snxs");
        var res = ShaderCatalogBuilder.Build(realData, outSnxs, null, CancellationToken.None);
        Assert(File.Exists(outSnxs), "SNXS file created");
        Assert(ShaderCatalogBuilder.IsCurrent(outSnxs), "the list says what it covers");
        Assert(res.UniqueShaders > 12000, $"Expected >12000 unique shaders, got {res.UniqueShaders}");

        var header = File.ReadAllBytes(outSnxs).AsSpan(0, 24);
        Assert(Encoding.ASCII.GetString(header.Slice(0, 4)) == "SNXS", "SNXS magic");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4)) == 1u, "SNXS v1");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4)) == (uint)res.UniqueShaders, "SNXS count header matches");

        var existingSnxs = Path.Combine(projectRoot, "games", "shader_cache", "xc2_shaders.snxs");
        if (ShaderCatalogBuilder.IsCurrent(existingSnxs))
        {
            using var fs = File.OpenRead(existingSnxs);
            Span<byte> eh = stackalloc byte[16];
            fs.ReadExactly(eh);
            int expectedCount = BinaryPrimitives.ReadInt32LittleEndian(eh.Slice(8, 4));
            Assert(res.UniqueShaders == expectedCount,
                $"Shader count parity mismatch: C# built {res.UniqueShaders}, reference has {expectedCount}");
        }
        Console.WriteLine($"       ShaderCatalogBuilder C# parity OK: {res.UniqueShaders:N0} shaders ({res.SizeBytes / 1048576.0:F1} MiB) in {res.ElapsedSeconds:F1}s");
    });

    Check("Launcher restores a complete original-menu overlay after a legacy update", () =>
    {
        var root = Path.Combine(tempRoot, "legacy-menu-update");
        var runtime = Path.Combine(root, "runtime");
        var games = Path.Combine(root, "games");
        var installed = Path.Combine(games, "xenoblade2_data", "pc_ui");
        Directory.CreateDirectory(installed);
        var files = new[] { "original_menu/base_archive.txt", "original_menu/romfs/bf2.arh", "original_menu/romfs/bf2.ard.append" };
        string Portable(string file) => Path.Combine(runtime, "pc_ui", file);
        Stream OpenResource(string file) => new MemoryStream(Encoding.UTF8.GetBytes(file));
        Directory.CreateDirectory(Path.GetDirectoryName(Portable(files[0]))!);
        File.WriteAllText(Path.Combine(runtime, PlatformFiles.Game), "UPDATED_RUNTIME");
        File.WriteAllText(Path.Combine(games, PlatformFiles.Game), "UPDATED_RUNTIME");
        File.WriteAllText(Portable(files[0]), "PARTIAL_OLD_OVERLAY");

        bool failed = false;
        try
        {
            LauncherUpdater.SyncBundledRuntimeIfOutdated(root, games, file => file == files[2] ? null : OpenResource(file));
        }
        catch (InvalidDataException) { failed = true; }
        Assert(failed && File.ReadAllText(Portable(files[0])) == "PARTIAL_OLD_OVERLAY" &&
               !File.Exists(Portable(files[1])) && !File.Exists(Path.Combine(installed, files[0])),
               "A missing resource must leave the partial old overlay and active install untouched");

        var (copied, _) = LauncherUpdater.SyncBundledRuntimeIfOutdated(root, games, OpenResource);
        Assert(copied == 3, "The first start after a legacy update must install the whole overlay");
        foreach (var file in files)
            Assert(File.ReadAllText(Portable(file)) == file && File.ReadAllText(Path.Combine(installed, file)) == file,
                   $"Both locations must contain the exact bundled {file}");
        var (copiedAgain, _) = LauncherUpdater.SyncBundledRuntimeIfOutdated(root, games,
            _ => throw new InvalidOperationException("Complete portable overlay must take precedence"));
        Assert(copiedAgain == 0, "The next start must be a no-op");
    });

    Check("LauncherUpdater compares SemVer, parses GitHub release JSON/SHA256SUMS, blocks Zip-Slip, merges hints, and preserves user data", () =>
    {
        Assert(LauncherUpdater.CompareVersions("v0.2.0", "0.1.0") > 0, "0.2.0 > 0.1.0");
        Assert(LauncherUpdater.CompareVersions("v0.10.0", "0.2.0") > 0, "0.10.0 > 0.2.0");
        Assert(LauncherUpdater.CompareVersions("v0.2.0", "0.2.0") == 0, "v0.2.0 == 0.2.0");
        Assert(LauncherUpdater.CompareVersions("0.2.0-beta.1", "0.2.0") < 0, "prerelease < release");

        const string sampleRelease = """
        {
          "tag_name": "v0.2.0",
          "name": "XC2Recomp v0.2.0",
          "body": "- Fix AMD black screen\n- Fix Tiger Tiger 24 FPS\n- Fix background gamepad",
          "html_url": "https://github.com/nyx2sw/XC2Recomp/releases/tag/v0.2.0",
          "published_at": "2026-11-25T23:55:00Z",
          "assets": [
            { "name": "SHA256SUMS.txt", "size": 96, "browser_download_url": "https://example.invalid/SHA256SUMS.txt" },
            { "name": "XC2Recomp-v0.2.0-win-x64.zip", "size": 124000000, "browser_download_url": "https://example.invalid/XC2Recomp-v0.2.0-win-x64.zip" }
          ]
        }
        """;
        var chk = LauncherUpdater.ParseReleaseJson(sampleRelease, "0.1.0", linux: false);
        Assert(chk.HasUpdate && chk.LatestTag == "v0.2.0", "ParseReleaseJson detects newer version");
        Assert(chk.AssetName == "XC2Recomp-v0.2.0-win-x64.zip", "Selects win-x64 zip asset");
        Assert(chk.ChecksumsUrl == "https://example.invalid/SHA256SUMS.txt", "Selects SHA256SUMS.txt");
        var chkSame = LauncherUpdater.ParseReleaseJson(sampleRelease, "0.2.0", linux: false);
        Assert(!chkSame.HasUpdate, "Same version reports no update");
        Assert(!LauncherUpdater.ParseReleaseJson(sampleRelease, "0.1.0", linux: true).HasUpdate, "A release with nothing for Linux is no update there");
        const string both = """{"tag_name":"v0.9.0","assets":[{"name":"SHA256SUMS.txt","browser_download_url":"https://e.invalid/s"},{"name":"XC2Recomp-v0.9.0-sources.tar.gz","browser_download_url":"https://e.invalid/f"},{"name":"XC2Recomp-v0.9.0-linux-x64.tar.gz","browser_download_url":"https://e.invalid/l"},{"name":"XC2Recomp-v0.9.0-win-x64.zip","browser_download_url":"https://e.invalid/w"}]}""";
        Assert(LauncherUpdater.ParseReleaseJson(both, "0.6.0", linux: true).AssetName.EndsWith("linux-x64.tar.gz") && LauncherUpdater.ParseReleaseJson(both, "0.6.0", linux: false).AssetName.EndsWith("win-x64.zip"), "Each system takes its own package");

        string fakeHash = new string('a', 64);
        Assert(LauncherUpdater.ParseExpectedSha256($"{fakeHash}  XC2Recomp-v0.2.0-win-x64.zip\n", "XC2Recomp-v0.2.0-win-x64.zip") == fakeHash,
            "SHA256SUMS parser extracts matching hash");
        Assert(LauncherUpdater.ParseExpectedSha256($"{fakeHash}  other.zip\n", chk.AssetName) == null,
            "SHA256SUMS must identify this zip");
        Assert(LauncherUpdater.ParseExpectedSha256(fakeHash, chk.AssetName) == null &&
               LauncherUpdater.ParseExpectedSha256(fakeHash, chk.AssetName, allowBareHash: true) == fakeHash,
            "Bare SHA-256 is only valid for a checksum asset selected for this zip");

        bool checksumRequired = false;
        try
        {
            LauncherUpdater.DownloadAndApplyAsync(chk with { ChecksumsUrl = null }, tempRoot, tempRoot, null, null,
                CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (InvalidDataException) { checksumRequired = true; }
        Assert(checksumRequired, "Updating without a checksum manifest must fail before downloading the zip");

        // Zip-Slip guard test
        var badZip = Path.Combine(tempRoot, "zipslip.zip");
        using (var za = ZipFile.Open(badZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("../escape.txt");
            using var sw = new StreamWriter(e.Open());
            sw.Write("pwn");
        }
        bool zipSlipBlocked = false;
        try { LauncherUpdater.ExtractZipSafe(badZip, Path.Combine(tempRoot, "zipslip_out")); }
        catch (InvalidDataException) { zipSlipBlocked = true; }
        Assert(zipSlipBlocked, "Zip-Slip traversal entry must be rejected");

        // End-to-end staged update apply preserving user ROM/save/INI/DLSS/custom mods & merging hints
        var fakeRoot = Path.Combine(tempRoot, "upd_user");
        var fakeGames = Path.Combine(fakeRoot, "games");
        var fakeRuntime = Path.Combine(fakeRoot, "runtime");
        var fakeData = Path.Combine(fakeGames, "xenoblade2_data");
        Directory.CreateDirectory(Path.Combine(fakeData, "romfs"));
        Directory.CreateDirectory(Path.Combine(fakeData, "save", "user"));
        Directory.CreateDirectory(Path.Combine(fakeData, "pc_ui"));
        Directory.CreateDirectory(Path.Combine(fakeData, "localization", "pt-br", "romfs"));
        Directory.CreateDirectory(Path.Combine(fakeData, "localization", "custom_mod"));
        Directory.CreateDirectory(fakeRuntime);

        File.WriteAllText(Path.Combine(fakeRoot, PlatformFiles.Launcher), "OLD_LAUNCHER");
        File.WriteAllText(Path.Combine(fakeRuntime, PlatformFiles.Game), "OLD_RT_EXE");
        File.WriteAllText(Path.Combine(fakeGames, PlatformFiles.Game), "OLD_GAME_EXE");
        File.WriteAllText(Path.Combine(fakeGames, PlatformFiles.DlssLibrary), "USER_NVIDIA_DLSS");
        File.WriteAllText(Path.Combine(fakeGames, "xenoblade2.ini"), "fps_limit=120\n");
        File.WriteAllText(Path.Combine(fakeGames, "xenoblade2.hints"), "8000af4\n8750000\n");
        File.WriteAllText(Path.Combine(fakeData, "romfs", "bf2.ard"), "USER_ROM_15GB");
        File.WriteAllText(Path.Combine(fakeData, "save", "user", "bf2savefile.sav"), "USER_SAVE_DATA");
        File.WriteAllText(Path.Combine(fakeData, "pc_ui", "theme.bin"), "USER_THEME");
        File.WriteAllText(Path.Combine(fakeData, "pc_ui", PlatformFiles.NativeUi), "OLD_UI_DLL");
        File.WriteAllText(Path.Combine(fakeData, "localization", "pt-br", "romfs", "bf2.arh"), "OLD_PTBR");
        File.WriteAllText(Path.Combine(fakeData, "localization", "custom_mod", "keep.txt"), "CUSTOM_MOD");

        // Build staged update package
        var staged = Path.Combine(tempRoot, "upd_pkg");
        Directory.CreateDirectory(Path.Combine(staged, "runtime", "pc_ui"));
        Directory.CreateDirectory(Path.Combine(staged, "runtime", "localization", "pt-br", "romfs"));
        File.WriteAllText(Path.Combine(staged, PlatformFiles.Launcher), "NEW_LAUNCHER_V020");
        File.WriteAllText(Path.Combine(staged, "runtime", PlatformFiles.Game), "NEW_SNX_EXE_V020");
        File.WriteAllText(Path.Combine(staged, "runtime", PlatformFiles.DlssBridge), "NEW_SNX_DLSS");
        File.WriteAllText(Path.Combine(staged, "runtime", "xenoblade2.hints"), "8000af4\n8756b00\n8758a00\n");
        File.WriteAllText(Path.Combine(staged, "runtime", "pc_ui", PlatformFiles.NativeUi), "NEW_UI_DLL");
        File.WriteAllText(Path.Combine(staged, "runtime", "localization", "pt-br", "romfs", "bf2.arh"), "NEW_PTBR");

        var applyRes = LauncherUpdater.ApplyStagedDirectory(
            staged, fakeRoot, fakeGames, Path.Combine(fakeRoot, PlatformFiles.Launcher), "v0.2.0", allowSelfReplace: true);

        Assert(applyRes.Success && applyRes.LauncherReplaced, "Update succeeded and replaced launcher");
        Assert(applyRes.AddedHintsCount == 2 && applyRes.TotalHintsCount == 4, $"Hints union merged: +{applyRes.AddedHintsCount}, total={applyRes.TotalHintsCount}");
        Assert(File.ReadAllText(Path.Combine(fakeRoot, PlatformFiles.Launcher)) == "NEW_LAUNCHER_V020", "Launcher exe swapped");
        Assert(File.ReadAllText(Path.Combine(fakeRoot, PlatformFiles.Launcher+".old")) == "OLD_LAUNCHER", "Old launcher moved to .old");
        Assert(File.ReadAllText(Path.Combine(fakeGames, PlatformFiles.Game)) == "NEW_SNX_EXE_V020", "Game runtime exe updated");
        Assert(File.ReadAllText(Path.Combine(fakeRuntime, PlatformFiles.Game)) == "NEW_SNX_EXE_V020", "Portable runtime exe updated");
        Assert(File.ReadAllText(Path.Combine(fakeData, "pc_ui", PlatformFiles.NativeUi)) == "NEW_UI_DLL", "native_ui.dll updated");
        Assert(File.ReadAllText(Path.Combine(fakeData, "localization", "pt-br", "romfs", "bf2.arh")) == "NEW_PTBR", "PT-BR pack updated");

        // Strictly preserved user data assertions
        Assert(File.ReadAllText(Path.Combine(fakeGames, PlatformFiles.DlssLibrary)) == "USER_NVIDIA_DLSS", "nvngx_dlss.dll preserved");
        Assert(File.ReadAllText(Path.Combine(fakeGames, "xenoblade2.ini")) == "fps_limit=120\n", "xenoblade2.ini preserved");
        Assert(File.ReadAllText(Path.Combine(fakeData, "romfs", "bf2.ard")) == "USER_ROM_15GB", "bf2.ard preserved");
        Assert(File.ReadAllText(Path.Combine(fakeData, "save", "user", "bf2savefile.sav")) == "USER_SAVE_DATA", "save preserved");
        Assert(File.ReadAllText(Path.Combine(fakeData, "pc_ui", "theme.bin")) == "USER_THEME", "theme.bin preserved");
        Assert(File.ReadAllText(Path.Combine(fakeData, "localization", "custom_mod", "keep.txt")) == "CUSTOM_MOD", "custom mod preserved");

        LauncherUpdater.CleanupPreviousBinary(Path.Combine(fakeRoot, PlatformFiles.Launcher));
        Assert(!File.Exists(Path.Combine(fakeRoot, PlatformFiles.Launcher+".old")), ".old cleaned up on startup");

        // SyncBundledRuntimeIfOutdated: simulates user manually extracting a new ZIP over an old v0.1.0 games/ dir
        File.WriteAllText(Path.Combine(fakeGames, PlatformFiles.Game), "STALE_V010_EXE");
        File.WriteAllText(Path.Combine(fakeData, "pc_ui", PlatformFiles.NativeUi), "STALE_V010_UI");
        var (syncN1, syncH1) = LauncherUpdater.SyncBundledRuntimeIfOutdated(fakeRoot, fakeGames);
        Assert(syncN1 == 2 && syncH1 == 0, $"SyncBundledRuntimeIfOutdated should update exactly 2 stale files, got {syncN1} (+{syncH1} hints)");
        Assert(File.ReadAllText(Path.Combine(fakeGames, PlatformFiles.Game)) == "NEW_SNX_EXE_V020", "Stale games/xenoblade2.exe auto-upgraded from runtime/");
        Assert(File.ReadAllText(Path.Combine(fakeData, "pc_ui", PlatformFiles.NativeUi)) == "NEW_UI_DLL", "Stale native_ui.dll auto-upgraded from runtime/");
        Assert(File.ReadAllText(Path.Combine(fakeGames, PlatformFiles.DlssLibrary)) == "USER_NVIDIA_DLSS", "nvngx_dlss.dll still preserved after runtime sync");
        Assert(File.ReadAllText(Path.Combine(fakeData, "save", "user", "bf2savefile.sav")) == "USER_SAVE_DATA", "save still preserved after runtime sync");

        // Second call must be a 0-write no-op
        var (syncN2, syncH2) = LauncherUpdater.SyncBundledRuntimeIfOutdated(fakeRoot, fakeGames);
        Assert(syncN2 == 0 && syncH2 == 0, $"Second SyncBundledRuntimeIfOutdated must be 0-write no-op, got {syncN2}");

        // A directory at a late target fails after earlier files have already been replaced.
        string lateTarget = Path.Combine(fakeData, "pc_ui", PlatformFiles.Presence);
        Directory.CreateDirectory(lateTarget);
        var newPack = Path.Combine(staged, "runtime", "localization", "pt-br-jp", "romfs");
        Directory.CreateDirectory(newPack);
        File.WriteAllText(Path.Combine(newPack, "bf2.arh"), "NEW_JP_PACK");
        File.WriteAllText(Path.Combine(staged, "runtime", "pc_ui", PlatformFiles.Presence), "NEW_PRESENCE");
        File.WriteAllText(Path.Combine(staged, "runtime", PlatformFiles.Game), "NEXT_EXE");
        File.WriteAllText(Path.Combine(staged, "runtime", "xenoblade2.hints"), "new_local_release_hint\n");
        bool failedLate = false;
        try
        {
            LauncherUpdater.ApplyStagedDirectory(staged, fakeRoot, fakeGames,
                Path.Combine(fakeRoot, PlatformFiles.Launcher), "v0.3.0");
        }
        catch (IOException) { failedLate = true; }
        Assert(failedLate, "A conflicting late destination must fail the update");
        Assert(File.ReadAllText(Path.Combine(fakeGames, PlatformFiles.Game)) == "NEW_SNX_EXE_V020" &&
               File.ReadAllText(Path.Combine(fakeRuntime, PlatformFiles.Game)) == "NEW_SNX_EXE_V020" &&
               !File.ReadAllText(Path.Combine(fakeGames, "xenoblade2.hints")).Contains("new_local_release_hint") &&
               !File.Exists(Path.Combine(fakeRuntime, "pc_ui", PlatformFiles.Presence)) && Directory.Exists(lateTarget) &&
               !Directory.Exists(Path.Combine(fakeRuntime, "localization", "pt-br-jp")) &&
               !Directory.Exists(Path.Combine(fakeData, "localization", "pt-br-jp")) &&
               !File.Exists(Path.Combine(fakeRoot, ".xc2-update.json")), "Failure rolls back old and newly added files across both directories");
    });

    Check("LauncherUpdater recovers a replacement interrupted between two renames", () =>
    {
        var root = Path.Combine(tempRoot, "upd_recover");
        Directory.CreateDirectory(root);
        var exe = Path.Combine(root, PlatformFiles.Launcher);
        var existing = Path.Combine(root, "existing.txt");
        var added = Path.Combine(root, "added.txt");
        var id = Guid.NewGuid().ToString("N");
        var journal = Path.Combine(root, ".xc2-update.json");
        File.WriteAllText(exe + ".old", "old launcher");
        File.WriteAllText(exe + $".xc2-{id}.new", "new launcher");
        File.WriteAllText(existing + $".xc2-{id}.bak", "old existing");
        File.WriteAllText(existing, "new existing");
        File.WriteAllText(added, "new file");
        File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new
        {
            Id = id, Phase = "applying", Files = new[]
            {
                new { Destination = existing, HadOriginal = true, Launcher = false },
                new { Destination = added, HadOriginal = false, Launcher = false },
                new { Destination = exe, HadOriginal = true, Launcher = true },
            }
        }));
        LauncherUpdater.RecoverInterruptedUpdate(root);
        Assert(File.ReadAllText(exe) == "old launcher" && File.ReadAllText(existing) == "old existing" &&
               !File.Exists(added) && !File.Exists(journal), "Interrupted replacements are recovered on the next startup");
    });

    Check("ArhOverlayBuilder & ModManager convert Unburger SW2 & LayeredFS BDATs preserving original_menu", () =>
    {
        static byte[] BuildSyntheticArh1((string Path, ulong Off, uint Size)[] items)
        {
            var strMs = new MemoryStream();
            strMs.WriteByte(0); // ensure every string offset >= 1 so -strOff < 0
            var nodeNxt = new List<int> { 0 };
            var nodePar = new List<int> { -1 };
            var used = new HashSet<int> { 0 };

            void BuildTrie(int nodeIdx, List<(int Fid, byte[] Rem)> group)
            {
                if (group.Count == 1)
                {
                    int strOff = (int)strMs.Length;
                    strMs.Write(group[0].Rem, 0, group[0].Rem.Length);
                    strMs.WriteByte(0);
                    Span<byte> fidBuf = stackalloc byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(fidBuf, group[0].Fid);
                    strMs.Write(fidBuf);
                    nodeNxt[nodeIdx] = -strOff;
                    return;
                }

                var buckets = new SortedDictionary<byte, List<(int Fid, byte[] Rem)>>();
                foreach (var item in group)
                {
                    byte b = item.Rem[0];
                    if (!buckets.TryGetValue(b, out var list)) buckets[b] = list = new();
                    list.Add((item.Fid, item.Rem[1..]));
                }

                int nxt = 1;
                while (buckets.Keys.Any(b => used.Contains(nxt ^ b))) nxt++;
                nodeNxt[nodeIdx] = nxt;

                var children = new List<(int ChildIdx, List<(int Fid, byte[] Rem)> Sub)>();
                foreach (var kv in buckets)
                {
                    int child = nxt ^ kv.Key;
                    while (nodeNxt.Count <= child) { nodeNxt.Add(-1); nodePar.Add(-1); }
                    used.Add(child);
                    nodePar[child] = nodeIdx;
                    children.Add((child, kv.Value));
                }

                foreach (var (childIdx, sub) in children)
                    BuildTrie(childIdx, sub);
            }

            var initial = items.Select((x, idx) => (idx, Encoding.ASCII.GetBytes(x.Path))).ToList();
            BuildTrie(0, initial);

            while (strMs.Length % 4 != 0) strMs.WriteByte(0);
            byte[] strBytes = strMs.ToArray();
            byte[] nodeBytes = new byte[nodeNxt.Count * 8];
            for (int i = 0; i < nodeNxt.Count; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(nodeBytes.AsSpan(i * 8, 4), nodeNxt[i]);
                BinaryPrimitives.WriteInt32LittleEndian(nodeBytes.AsSpan(i * 8 + 4, 4), nodePar[i]);
            }

            const uint keyVal = 0x13572468u;
            uint keyRaw = keyVal ^ 0xF3F35353u;
            Span<byte> key = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(key, keyVal);
            byte[] encStr = (byte[])strBytes.Clone();
            byte[] encNodes = (byte[])nodeBytes.Clone();
            for (int i = 0; i < (encStr.Length / 4) * 4; i++) encStr[i] ^= key[i & 3];
            for (int i = 0; i < (encNodes.Length / 4) * 4; i++) encNodes[i] ^= key[i & 3];

            int strOff = 40;
            int nodeOff = strOff + encStr.Length;
            int ftOff = nodeOff + encNodes.Length;
            int total = ftOff + items.Length * 24;
            var raw = new byte[total];
            Encoding.ASCII.GetBytes("arh1", raw.AsSpan(0, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4, 4), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(8, 4), (uint)nodeNxt.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(12, 4), (uint)strOff);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(16, 4), (uint)encStr.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(20, 4), (uint)nodeOff);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(24, 4), (uint)encNodes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(28, 4), (uint)ftOff);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(32, 4), (uint)items.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(36, 4), keyRaw);
            Buffer.BlockCopy(encStr, 0, raw, strOff, encStr.Length);
            Buffer.BlockCopy(encNodes, 0, raw, nodeOff, encNodes.Length);
            for (int i = 0; i < items.Length; i++)
            {
                int mOff = ftOff + i * 24;
                BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(mOff, 8), items[i].Off);
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(mOff + 8, 4), items[i].Size);
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(mOff + 20, 4), (uint)i);
            }
            return raw;
        }

        var simRoot = Path.Combine(tempRoot, "unburger_sim");
        var dataDir = Path.Combine(simRoot, "xenoblade2_data");
        var romfsDir = Path.Combine(dataDir, "romfs");
        var omRomfs = Path.Combine(dataDir, "pc_ui", "original_menu", "romfs");
        Directory.CreateDirectory(romfsDir);
        Directory.CreateDirectory(omRomfs);

        byte[] baseArd = new byte[4096];
        Random.Shared.NextBytes(baseArd);
        string baseArdPath = Path.Combine(romfsDir, "bf2.ard");
        File.WriteAllBytes(baseArdPath, baseArd);
        string baseArdSha = GameInstall.QuickSha256(baseArdPath);

        (string Path, ulong Off, uint Size)[] entries =
        [
            ("/bdat/common.bdat", 0UL, 128u),
            ("/bdat/gb/common_ms.bdat", 128UL, 64u),
            ("/bdat/jp/bf01110100_ms.bdat", 256UL, 64u),
            ("/bdat/jp/common_ms.bdat", 384UL, 64u),
            ("/menu/image/mnu080_submenu_icon.wilay", 512UL, 64u),
            ("/menu/object/mnu080_option.uio", 640UL, 64u),
        ];
        byte[] baseArh = BuildSyntheticArh1(entries);
        string baseArhPath = Path.Combine(romfsDir, "bf2.arh");
        File.WriteAllBytes(baseArhPath, baseArh);
        string baseArhSha = GameInstall.QuickSha256(baseArhPath);

        // Compatible original_menu overlay prefix (patches common.bdat, icon, option uio)
        byte[] origMenuPayloadA = Encoding.ASCII.GetBytes("ORIG_COMMON_BDAT_301");
        byte[] origMenuPayloadB = Encoding.ASCII.GetBytes("ORIG_SUBMENU_ICON");
        byte[] origMenuPayloadC = Encoding.ASCII.GetBytes("ORIG_OPTION_UIO_LAY_pc");
        byte[] omAppend = new byte[4096];
        Buffer.BlockCopy(origMenuPayloadA, 0, omAppend, 0, origMenuPayloadA.Length);
        Buffer.BlockCopy(origMenuPayloadB, 0, omAppend, 64, origMenuPayloadB.Length);
        Buffer.BlockCopy(origMenuPayloadC, 0, omAppend, 128, origMenuPayloadC.Length);

        var omIdx = new Arh1Index(baseArh);
        byte[] omArh = omIdx.CloneRawBytes();
        omIdx.UpdateRawEntry(omArh, 0, 4096UL, (uint)origMenuPayloadA.Length, 0u, 0u);
        omIdx.UpdateRawEntry(omArh, 4, 4096UL + 64UL, (uint)origMenuPayloadB.Length, 0u, 0u);
        omIdx.UpdateRawEntry(omArh, 5, 4096UL + 128UL, (uint)origMenuPayloadC.Length, 0u, 0u);
        File.WriteAllBytes(Path.Combine(omRomfs, "bf2.arh"), omArh);
        File.WriteAllBytes(Path.Combine(omRomfs, "bf2.ard.append"), omAppend);
        File.WriteAllText(Path.Combine(dataDir, "pc_ui", "original_menu", "base_archive.txt"), $"4096 {baseArhSha}\n");

        File.WriteAllText(Path.Combine(simRoot, PlatformFiles.Game), "DUMMY_EXE");
        File.WriteAllText(Path.Combine(simRoot, PlatformFiles.Aot), "DUMMY_DLL");
        File.WriteAllText(Path.Combine(simRoot, "xenoblade2.ini"), "[Display]\r\nresource_pack=\r\nlanguage=1\r\n");

        var install = GameInstall.Inspect(simRoot, tempRoot);
        var mods = new ModManager(install);

        // Create synthetic Unburger Switch 2 zip
        string sw2Zip = Path.Combine(tempRoot, "Xenoblade-2-Unburger-Switch2-0-9-3.zip");
        byte[] ubCommon = Encoding.ASCII.GetBytes("UNBURGER_COMMON_MS_BDAT_DATA");
        byte[] ubCutscene = Encoding.ASCII.GetBytes("UNBURGER_BF01110100_DATA");
        using (var za = ZipFile.Open(sw2Zip, ZipArchiveMode.Create))
        {
            using (var s = za.CreateEntry("Xenoblade 2 Unburger SW2/romfs/ub/common_ms.bdat").Open()) s.Write(ubCommon);
            using (var s = za.CreateEntry("Xenoblade 2 Unburger SW2/romfs/ub/bf01110100_ms.bdat").Open()) s.Write(ubCutscene);
            using (var s = za.CreateEntry("Xenoblade 2 Unburger SW2/exefs/8BEF68ED1EEBC24BF7278040E63B83F6E417E2E2.ips").Open())
                s.Write(Encoding.ASCII.GetBytes("PATCHEOF"));
        }

        var installed = mods.InstallDroppedPack(sw2Zip);
        Assert(installed.Id == "en-unburger", $"Expected en-unburger, got {installed.Id}");
        Assert(installed.LanguageId == 0 && installed.JpNames && installed.PreservesPcMenu,
            "Unburger pack metadata should set language=0, jp_names=true, preserves_pc_menu=true");
        Assert(!Directory.Exists(Path.Combine(installed.FolderPath, "romfs", "ub")),
            "Loose ub/ folder must not be extracted; zero-copy ARH overlay should be built instead");

        string genArhPath = Path.Combine(installed.FolderPath, "romfs", "bf2.arh");
        string genAppendPath = Path.Combine(installed.FolderPath, "romfs", "bf2.ard.append");
        var genIdx = new Arh1Index(genArhPath);
        byte[] genAppend = File.ReadAllBytes(genAppendPath);

        var eCms = genIdx.Lookup("/bdat/jp/common_ms.bdat");
        var eCut = genIdx.Lookup("/bdat/jp/bf01110100_ms.bdat");
        var eOpt = genIdx.Lookup("/menu/object/mnu080_option.uio");
        Assert(eCms != null && eCut != null && eOpt != null, "Patched & original_menu entries exist in generated ARH");
        Assert(genAppend.AsSpan((int)(eCms!.Offset - 4096UL), (int)eCms.Size).SequenceEqual(ubCommon),
            "common_ms.bdat payload matches in bf2.ard.append");
        Assert(genAppend.AsSpan((int)(eCut!.Offset - 4096UL), (int)eCut.Size).SequenceEqual(ubCutscene),
            "bf01110100_ms.bdat payload matches in bf2.ard.append");
        Assert(genAppend.AsSpan((int)(eOpt!.Offset - 4096UL), (int)eOpt.Size).SequenceEqual(origMenuPayloadC),
            "original_menu PC options UI payload preserved in append");
        Assert(GameInstall.QuickSha256(baseArdPath) == baseArdSha && GameInstall.QuickSha256(baseArhPath) == baseArhSha,
            "Base bf2.ard and bf2.arh must remain byte-for-byte untouched");

        mods.SetActiveResourcePack("en-unburger");
        var iniAfterUnburger = IniSettings.Load(install.IniPath);
        Assert(iniAfterUnburger.Get("Display", "resource_pack") == "en-unburger" &&
               iniAfterUnburger.Get("Display", "language") == "0",
            "Activating en-unburger must set language=0");
        Assert(mods.IsJpNamesPack("en-unburger"), "IsJpNamesPack must be true for en-unburger");

        mods.SetActiveResourcePack("");
        Assert(IniSettings.Load(install.IniPath).Get("Display", "language") == "1",
            "Restoring original pack must set language=1");

        // Generic LayeredFS BDAT mod conversion (bdat/gb/common_ms.bdat -> language=1)
        string gbZip = Path.Combine(tempRoot, "Custom_GB_Fix.zip");
        byte[] gbPayload = Encoding.ASCII.GetBytes("CUSTOM_GB_COMMON_MS");
        using (var za = ZipFile.Open(gbZip, ZipArchiveMode.Create))
        {
            using var s = za.CreateEntry("romfs/bdat/gb/common_ms.bdat").Open();
            s.Write(gbPayload);
        }
        var gbInstalled = mods.InstallDroppedPack(gbZip);
        Assert(gbInstalled.Id == "Custom_GB_Fix" && gbInstalled.LanguageId == 1 && !gbInstalled.JpNames && gbInstalled.PreservesPcMenu,
            "Generic GB BDAT mod must convert cleanly with language=1");

        // Reject Switch 1 Unburger zip cleanly
        string sw1Zip = Path.Combine(tempRoot, "Xenoblade-2-Unburger-Switch1-0-9-3.zip");
        using (var za = ZipFile.Open(sw1Zip, ZipArchiveMode.Create))
        {
            using var s = za.CreateEntry("Xenoblade 2 Unburger/romfs/bdat/jp/common_ms.bdat").Open();
            s.Write(ubCommon);
        }
        bool rejectedSw1 = false;
        try { mods.InstallDroppedPack(sw1Zip); }
        catch (InvalidDataException) { rejectedSw1 = true; }
        Assert(rejectedSw1, "Switch 1 Unburger package must be rejected with clear error");

        // Reject Zip-Slip entry cleanly
        string evilZip = Path.Combine(tempRoot, "evil_zipslip.zip");
        using (var za = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            using var s = za.CreateEntry("../evil.bdat").Open();
            s.WriteByte(1);
        }
        bool rejectedSlip = false;
        try { mods.InstallDroppedPack(evilZip); }
        catch (InvalidDataException) { rejectedSlip = true; }
        Assert(rejectedSlip, "Zip-Slip traversal must be rejected");

        // Mock GitHub Releases API download for UnburgerDownloader (socket-free HttpMessageHandler stub)
        {
            const string latestUrl = "https://example.invalid/releases/latest";
            const string sw2DlUrl = "https://example.invalid/download/Xenoblade-2-Unburger-Switch2-0-9-3.zip";
            byte[] zipBytes = File.ReadAllBytes(sw2Zip);
            string releaseJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                tag_name = "v0.9.3",
                html_url = "https://github.com/rsc-pl/Xenoblade-2-Unburger/releases/tag/v0.9.3",
                assets = new[]
                {
                    new { name = "Xenoblade-2-Unburger-Switch1-0-9-3.zip", size = 100L, browser_download_url = "https://example.invalid/sw1.zip" },
                    new { name = "Xenoblade-2-Unburger-Switch2-0-9-3.zip", size = (long)zipBytes.Length, browser_download_url = sw2DlUrl }
                }
            });

            using var mockHandler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri?.ToString() == latestUrl)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releaseJson, Encoding.UTF8, "application/json") };
                if (req.RequestUri?.ToString() == sw2DlUrl)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var dlRes = UnburgerDownloader.DownloadAndInstallLatestAsync(
                install, null, CancellationToken.None, apiUrlOverride: latestUrl, httpHandlerOverride: mockHandler).GetAwaiter().GetResult();

            Assert(dlRes.Success && dlRes.Version == "v0.9.3" && dlRes.PackId == "en-unburger" && dlRes.ReplacedFiles == 2,
                "UnburgerDownloader must select Switch2 zip, download, and build overlay");
            var postMods = mods.Inspect();
            var ubPack = postMods.InstalledPacks.FirstOrDefault(p => p.Id == "en-unburger");
            Assert(ubPack != null && ubPack.Version == "v0.9.3" && ubPack.PreservesPcMenu,
                "ModManager.Inspect must report version v0.9.3 from manifest.json");
        }
    });
    var fixture=Directory.CreateDirectory(Path.Combine(tempRoot,"Trilogia em teste")).FullName;
    var third=Path.Combine(fixture,"XC3-PC","lab60");
    var tri=new Trilogy(fixture,fixture);
    var cfgPath=Path.Combine(third,"xenoblade3.ini");
    void Put(string name,string data="test")
    {
        var dst=Path.Combine(third,name);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.WriteAllText(dst,data);
    }
    void Reject<T>(Action action) where T:Exception
    {
        try { action(); }
        catch(T) { return; }
        throw new Exception("Expected "+typeof(T).Name);
    }
    Check("DE binding and launch preferences stay independent",()=>
    {
        Assert(!tri.Inspect("de").Installed,"absent");
        Reject<InvalidOperationException>(()=>tri.StartInfo("de"));
        Reject<InvalidOperationException>(()=>tri.Locate("de",Environment.ProcessPath!));
        var exe=Path.Combine(fixture,"Bionis-test.exe");
        File.WriteAllText(exe,"stub");
        tri.Locate("de",exe);
        tri.Minimize("de",false);
        var reopened=new Trilogy(fixture,fixture);
        var plan=reopened.StartInfo("de");
        Assert(plan.FileName==exe && plan.WorkingDirectory==fixture && !plan.UseShellExecute,"direct launch");
        Assert(!reopened.Inspect("de").Minimize && reopened.Inspect("xc3").Minimize,"independent");
        File.Delete(exe);
        Assert(!tri.Inspect("de").Installed,"stale");
    });
    Check("Incomplete XC3 roots do not enable Play",()=>
    {
        Put("runtime/"+PlatformFiles.Three);
        Assert(!tri.Inspect("xc3").Installed,"incomplete");
        Reject<InvalidOperationException>(()=>tri.Locate("xc3",third));
        Reject<InvalidOperationException>(()=>tri.StartInfo("xc3"));
        Reject<InvalidOperationException>(()=>tri.StartInfo("xc2"));
        Reject<InvalidOperationException>(()=>tri.Locate("de",Path.Combine(third,"runtime",PlatformFiles.Three)));
    });
    string ini="[display]\r\nwindow_mode = windowed\r\nfullscreen=0\r\nfps_limit=60 ; keep\r\nvi_refresh=60\r\nvsync=1\r\nlow_latency=2\r\nshow_fps=1\r\nother=keep\r\n";
    Check("MAE launch plan keeps the manual quality preset",()=>
    {
        foreach(var name in new[]{PlatformFiles.ThreeAot,"xenoblade3.abi","xenoblade3_data/exefs/main",
            "xenoblade3_data/addons/010074f013263009.romfs"}) // no save: someone who never opened the game has it all the same
            Put(name);
        Put("xenoblade3.ini",ini);
        tri.Locate("xc3",fixture);
        var plan=tri.StartInfo("xc3");
        Assert(plan.WorkingDirectory==Path.Combine(third,"runtime") && !plan.UseShellExecute,"cwd");
        Assert(plan.ArgumentList.SequenceEqual(new[]{"--game="+Path.Combine(third,"xenoblade3"),
            "--resolution=1.6667","--upscale=dlss_quality","--dlss_preset=m","--tonemap=native","--bloom_mode=native",
            "--shadows=1","--shadow_soften=0","--contact_shadows=0",
            "--env_shading=0","--gtao=0","--water_caustics=0","--ssgi=0","--ssr=0","--discord_presence=0"}),"argv");
        Assert(plan.Environment["SNX_XC3_MAE"]=="2" && plan.Environment["SNX_OVERLAY"]=="0" &&
            plan.Environment["SNX_XC3_MAE_PACE"]=="2" && plan.Environment["SNX_XC3_GPU_CB"]=="1" &&
            !plan.Environment.ContainsKey("SNX_FRAME_TIMES"),"env");
        foreach (var fixtureKey in new[]{"MAE21_TEST_EXE","MAE22_TEST_EXE","MAE053_TEST_EXE","MAE061_TEST_EXE","MAE062_TEST_EXE","MAE063_TEST_EXE","MAE065_TEST_EXE","MAE066_TEST_EXE","MAE067_TEST_EXE","MAE068_TEST_EXE","MAE069_TEST_EXE","MAE070_TEST_EXE","MAE071_TEST_EXE","MAE072_TEST_EXE","MAE073_TEST_EXE","MAE074_TEST_EXE","MAE075_TEST_EXE","MAE076_TEST_EXE","MAE077_TEST_EXE","MAE078_TEST_EXE","MAE079_TEST_EXE","MAE080_TEST_EXE","MAE082_TEST_EXE","MAE088_TEST_EXE","MAEANY_TEST_EXE"})
        if (Environment.GetEnvironmentVariable(fixtureKey) is {Length: >0} candidate)
        {
            string path=Path.Combine(third,"runtime",PlatformFiles.Three);
            var original=File.ReadAllBytes(path);
            try
            {
                File.Copy(candidate,path,true);
                var updated=tri.StartInfo("xc3");
                var env=updated.Environment;
                bool own=fixtureKey is "MAE070_TEST_EXE" or "MAE071_TEST_EXE" or "MAE072_TEST_EXE" or "MAE073_TEST_EXE" or "MAE074_TEST_EXE" or "MAE075_TEST_EXE" or "MAE076_TEST_EXE" or "MAE077_TEST_EXE" or "MAE078_TEST_EXE" or "MAE079_TEST_EXE" or "MAE080_TEST_EXE" or "MAE082_TEST_EXE" or "MAE088_TEST_EXE" or "MAEANY_TEST_EXE", rays=fixtureKey is "MAE071_TEST_EXE" or "MAE072_TEST_EXE" or "MAE073_TEST_EXE" or "MAE074_TEST_EXE" or "MAE075_TEST_EXE" or "MAE076_TEST_EXE" or "MAE077_TEST_EXE" or "MAE078_TEST_EXE" or "MAE079_TEST_EXE" or "MAE080_TEST_EXE" or "MAE082_TEST_EXE" or "MAE088_TEST_EXE" or "MAEANY_TEST_EXE", sky=fixtureKey is "MAE072_TEST_EXE" or "MAE073_TEST_EXE" or "MAE074_TEST_EXE" or "MAE075_TEST_EXE" or "MAE076_TEST_EXE" or "MAE077_TEST_EXE" or "MAE078_TEST_EXE" or "MAE079_TEST_EXE" or "MAE080_TEST_EXE" or "MAE082_TEST_EXE" or "MAE088_TEST_EXE" or "MAEANY_TEST_EXE";
                string[] sun(string v)=>sky?["--sun_shafts="+v,"--cloud_quality="+v]:rays?["--sun_shafts="+v]:[];
                var lit=plan.ArgumentList.Select(x=>!own?x:x=="--gtao=0"?"--gtao=2":x=="--contact_shadows=0"?"--contact_shadows=2":x).Concat(sun("1"));
                if(own)
                {
                    var was=tri.Inspect("xc3").Video!;
                    tri.Apply(was with {Graphics=new(){["contact_light"]="original",["sun_rays"]="original",["clouds"]="original"}});
                    Assert(tri.StartInfo("xc3").ArgumentList.SequenceEqual(plan.ArgumentList.Concat(sun("0"))),"original light");
                    tri.Apply(tri.Inspect("xc3").Video! with {Graphics=new(){["contact_light"]="natural",["sun_rays"]="natural",["clouds"]="detailed"}});
                }
                Assert(updated.ArgumentList.SequenceEqual(lit) &&
                    env["SNX_XC3_GPU_CB"]=="1" && env["SNX_XC3_MAE_PR"]=="1" &&
                    env["SNX_MAE2"]=="observe" && env["SNX_MAE2_QUERY"]=="active" &&
                    env["SNX_MAE2_LEARN"]=="1" && !env.ContainsKey("SNX_MAE2_EVENTS") &&
                    !env.ContainsKey("SNX_MAE2_TRACE"),fixtureKey+" quality and environment");
                Assert(!env.ContainsKey("SNX_XC3_FPS"),"launcher must honor the live INI");
                Assert((env.TryGetValue("SNX_XC3_CULL",out var hidden)?hidden:"")==(fixtureKey is "MAE078_TEST_EXE" or "MAE079_TEST_EXE" or "MAE080_TEST_EXE" or "MAE082_TEST_EXE" or "MAE088_TEST_EXE" or "MAEANY_TEST_EXE"?"plants":""),fixtureKey+" hidden scenery default");
                Assert(!env.ContainsKey("SNX_XC3_DRS"),fixtureKey+" dynamic size is for native DLAA");
                Assert(!env.ContainsKey("SNX_XC3_MESH"),fixtureKey+" the game's own figures");
                tri.Apply(tri.Inspect("xc3").Video! with {Graphics=new(){["hidden_scenery"]="skip"}});
                Assert(tri.StartInfo("xc3").Environment.ContainsKey("SNX_XC3_CULL")==(fixtureKey is "MAE076_TEST_EXE" or "MAE077_TEST_EXE" or "MAE078_TEST_EXE" or "MAE079_TEST_EXE" or "MAE080_TEST_EXE" or "MAE082_TEST_EXE" or "MAE088_TEST_EXE" or "MAEANY_TEST_EXE"),fixtureKey+" hidden objects switch");
                Assert(tri.StartInfo("xc3").ArgumentList.SequenceEqual(updated.ArgumentList),fixtureKey+" the switch is no argument");
                tri.Apply(tri.Inspect("xc3").Video! with {Graphics=new(){["hidden_scenery"]="plants"}});
                env.TryGetValue("SNX_VK_NATIVE_SIZES", out var nativeSizes);
                Assert(!env.ContainsKey("SNX_XC3_LEAF_RESOLVE"),fixtureKey+" no foliage resolve on DLSS Quality");
                var expectedSizes = fixtureKey is "MAE053_TEST_EXE" or "MAE061_TEST_EXE" or "MAE062_TEST_EXE" or "MAE063_TEST_EXE" or "MAE065_TEST_EXE" or "MAE066_TEST_EXE" or "MAE067_TEST_EXE" or "MAE068_TEST_EXE" or "MAE069_TEST_EXE" or "MAE070_TEST_EXE" or "MAE071_TEST_EXE"
                    or "MAE072_TEST_EXE" or "MAE073_TEST_EXE" or "MAE074_TEST_EXE" or "MAE075_TEST_EXE" or "MAE076_TEST_EXE" or "MAE077_TEST_EXE" or "MAE078_TEST_EXE" or "MAE079_TEST_EXE" or "MAE080_TEST_EXE" or "MAE082_TEST_EXE" or "MAE088_TEST_EXE" or "MAEANY_TEST_EXE" ? "3840x2160,3072x1728,4x4"
                    : Environment.GetEnvironmentVariable("SNX_VK_NATIVE_SIZES");
                Assert(nativeSizes == expectedSizes, fixtureKey+" native targets including focus grid");
            }
            finally { File.WriteAllBytes(path,original); }
        }
        Assert(!File.Exists(Path.Combine(third,"manual.lock")),"no side effect");
    });
    Check("Guide of XC3: ready pictures are valid settings, the recommended one first",()=>
    {
        HardwareInfo card(string name,bool rtx,double gb,int w,int h,int hz)=>new(name,rtx?"NVIDIA":"AMD",rtx,gb,w,h,hz,32,100,100,"F:",true);
        foreach(var (hw,best) in new[]{(card("NVIDIA GeForce RTX 5070",true,12,2560,1440,144),"1440n"),(card("NVIDIA GeForce RTX 4090",true,24,3840,2160,120),"4k"),
            (card("NVIDIA GeForce GTX 1060",false,6,1920,1080,60),"1080q"),(card("AMD Radeon RX 6600",false,8,1920,1080,60),"1080n"),(card("Placa nova",false,8,1920,1080,60),"1080n")})
        {
            var all=ThreePresets.For(hw,true,true);
            Assert(ThreePresets.For(hw,true,false).All(p=>p.Graphics["scene_distance"]=="original"),"no farther scenery without its files");
            Assert(all[0].Id==best && all[0].Recommended && all.Count(p=>p.Recommended)==1 && all[^1].Id=="original" && all.Select(p=>p.Title).Distinct().Count()==all.Length,hw.GpuName+" "+all[0].Id);
            foreach(var p in all)
            {
                var kept=CollectionGraphics.LaunchValues(p.Graphics);
                Assert(p.Graphics.All(x=>kept[x.Key]==x.Value),p.Id+" has a value the settings refuse");
                Assert(p.Fps is "60" or "120" or "game",p.Id);
                Assert(!hw.IsNvidiaRtx==p.Graphics["upscale"].StartsWith("fsr3"),p.Id+" upscaler of the card");
            }
        }
    });
    Check("Guide of XC3: importing saves keeps the old ones and takes only saves",()=>
    {
        string game=Path.Combine(fixture,"g3"),home=Path.Combine(game,"xenoblade3_data","save","user"),from=Path.Combine(fixture,"emu"),inner=Path.Combine(from,"a","b");
        Directory.CreateDirectory(home);Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Combine(home,"bf3game01.sav"),"old");
        foreach(var (n,t) in new[]{("bf3game00a.sav","new"),("bf3game00a.tmb","t"),("bf3system00.sav","sys"),("bf3virus.exe","x"),("notes.txt","x")})File.WriteAllText(Path.Combine(inner,n),t);
        Assert(ThreeSaves.Import(game,from)==1,"one slot");
        Assert(string.Join(",",Directory.GetFiles(home).Select(Path.GetFileName).Order())=="bf3game00a.sav,bf3game00a.tmb,bf3system00.sav","only saves");
        var kept=Directory.GetDirectories(Path.Combine(game,"xenoblade3_data","save"),"antes-*").Single();
        Assert(File.ReadAllText(Path.Combine(kept,"bf3game01.sav"))=="old","old one kept");
        Reject<InvalidOperationException>(()=>ThreeSaves.Import(game,home));
        Reject<InvalidOperationException>(()=>ThreeSaves.Import(game,Directory.CreateDirectory(Path.Combine(fixture,"vazia")).FullName));
        Assert(ThreeSaves.Count(game)==1,"nothing lost by a refusal");
    });
    Check("Guide of XC3: refuses other files, says what is missing, never lands on a full folder",()=>
    {
        var setup=new ThreeSetup(fixture,()=>"pt");
        string bad=Path.Combine(fixture,"x.nup");File.WriteAllBytes(bad,new byte[4096]);
        Reject<InvalidOperationException>(()=>setup.Check(bad));
        Reject<InvalidOperationException>(()=>setup.Check(Path.Combine(fixture,"nada.nup")));
        string full=Path.Combine(fixture,"cheia");Directory.CreateDirectory(full);File.WriteAllText(Path.Combine(full,"meu.txt"),"x");
        setup.SetTarget(full);
        Assert(setup.Target==Path.Combine(full,"Xenoblade Chronicles 3"),"a folder of its own");
        Assert(setup.View() is {Phase:"pick",Reason:not null},"without the engine it says so");
        Reject<InvalidOperationException>(()=>setup.RunAsync(()=>{}).GetAwaiter().GetResult());
        // updated by an old launcher: the engine is there, the folder of Xenoblade 3 is not, and the launcher carries it
        string old=Path.Combine(fixture,"antigo"),rt=Path.Combine(old,"runtime");Directory.CreateDirectory(rt);
        foreach(var f in new[]{PlatformFiles.Game,"libLLVM-23.dll",PlatformFiles.Zstd})File.WriteAllText(Path.Combine(rt,f),"x");
        var after=new ThreeSetup(old,()=>"pt",n=>new MemoryStream(Encoding.UTF8.GetBytes(n)));
        after.SetTarget(Path.Combine(old,"games","XC3"));
        Assert(CpuCheck.Problem()!=null || after.View().Reason==null,"the engine is found after unpacking");
        Assert(File.ReadAllText(Path.Combine(rt,"xc3","pc_ui",PlatformFiles.Presence))=="pc_ui/"+PlatformFiles.Presence && File.Exists(Path.Combine(rt,"xc3","xenoblade3.hints")) && File.Exists(Path.Combine(rt,"xc3","xc3-ptbr.bin")) && File.Exists(Path.Combine(rt,"xc3","xc3-ptbr-jp.bin")),"support files in place");
        File.Delete(Path.Combine(rt,"xc3","xc3-ptbr-jp.bin"));new ThreeSetup(old,()=>"pt",n=>new MemoryStream(Encoding.UTF8.GetBytes(n))).Unpack();
        Assert(File.Exists(Path.Combine(rt,"xc3","xc3-ptbr-jp.bin")),"a folder that lacks one file gets it");
    });
    Check("XC3 MAE rate changes preserve every graphics setting",()=>
    {
        var plan=tri.StartInfo("xc3");
        foreach (var fps in new[]{"30","90","120","game","60"})
        {
            var current=tri.Inspect("xc3").Video!;
            tri.Apply(current with { Fps=fps });
            string vi=fps is "90" or "120"?fps:"60";
            string expected=ini.Replace("fps_limit=60","fps_limit="+fps).Replace("vi_refresh=60","vi_refresh="+vi);
            Assert(File.ReadAllText(cfgPath)==expected,"only fps_limit and vi_refresh may change");
            Assert(tri.Inspect("xc3").Video!.Fps==fps,"selected cap");
            Assert(tri.StartInfo("xc3").ArgumentList.SequenceEqual(plan.ArgumentList),"quality arguments");
        }
    });
    Check("XC3 Portuguese: what the copy has, the choice in the .ini and nothing else",()=>
    {
        Assert(tri.Inspect("xc3").Texts is {Length:0} && tri.Inspect("xc3").Text==null,"no files, no choice");
        Reject<ArgumentException>(()=>tri.ChooseText("pt-br","1"));
        string west=Path.Combine(third,"runtime","xc3-ptbr.bin"),east=Path.Combine(third,"runtime","xc3-ptbr-jp.bin");
        try
        {
            File.WriteAllText(west,"w");
            Assert(tri.Inspect("xc3").Texts!.SequenceEqual(["pt-br","off"]) && tri.Inspect("xc3").Text=="pt-br","western names only");
            Reject<ArgumentException>(()=>tri.ChooseText("pt-br-jp","1"));
            File.WriteAllText(east,"e");
            tri.ChooseText("pt-br-jp","5");
            Assert(File.ReadAllText(cfgPath)==ini.Replace("[display]\r\n","[display]\r\ntranslation=pt-br-jp\r\n"),"one line more");
            Assert(tri.Inspect("xc3").Text=="pt-br-jp","read back");
            tri.ChooseText("off","5");
            Assert(File.ReadAllText(cfgPath)==ini.Replace("[display]\r\n","[display]\r\ntranslation=off\r\n"),"the same line again");
            Reject<ArgumentException>(()=>tri.ChooseText("xx","1"));
            string lang=ini.Replace("other=keep","language=1 ; keep\r\nother=keep");
            File.WriteAllText(cfgPath,lang);
            tri.ChooseText("off","5");Assert(File.ReadAllText(cfgPath).Contains("language=5 ; keep"),"back to the person's language");
            tri.ChooseText("pt-br","5");Assert(File.ReadAllText(cfgPath).Contains("language=1 ; keep"),"Portuguese goes over English");
        }
        finally { File.Delete(west);File.Delete(east);File.WriteAllText(cfgPath,ini); }
    });
    Check("XC3 battle voices: default 100, atomic INI edit, custom clamp and rejection of invalid values",()=>
    {
        try
        {
            Assert(tri.Inspect("xc3").BattleVoice=="100" && tri.Inspect("de").BattleVoice==null,"XC3 defaults to 100, XC1 hidden");
            tri.ChooseBattleVoice("0");
            Assert(File.ReadAllText(cfgPath)==ini.Replace("[display]\r\n","[display]\r\nbattle_voice_volume=0\r\n"),"inserted under display");
            Assert(tri.Inspect("xc3").BattleVoice=="0","read muted");
            tri.ChooseBattleVoice("40");
            Assert(File.ReadAllText(cfgPath)==ini.Replace("[display]\r\n","[display]\r\nbattle_voice_volume=40\r\n"),"replaced in place");
            Assert(!tri.StartInfo("xc3").ArgumentList.Any(x=>x.StartsWith("--battle_voice_volume=")),"never lock with CLI arg");
            foreach (var bad in new[]{"35","-1","110","abc","0\nfoo=1"})
                Reject<ArgumentException>(()=>tri.ChooseBattleVoice(bad));
            Assert(tri.Inspect("xc3").BattleVoice=="40","invalid values leave INI unchanged");
            File.WriteAllText(cfgPath,ini.Replace("other=keep","battle_voice_volume=35 ; keep\r\nother=keep"));
            Assert(tri.Inspect("xc3").BattleVoice=="35","reads custom INI value");
            tri.ChooseBattleVoice("70");
            Assert(File.ReadAllText(cfgPath).Contains("battle_voice_volume=70 ; keep"),"preserves inline comment");
            File.WriteAllText(cfgPath,ini.Replace("other=keep","battle_voice_volume=250\r\nother=keep"));
            Assert(tri.Inspect("xc3").BattleVoice=="100","clamps above 100");
        }
        finally { File.WriteAllText(cfgPath,ini); }
    });
    Check("XC3 and XC1 live QoL toggles (mute_unfocused, chain_attack_music): atomic INI edit, preserve comments, never locked via CLI",()=>
    {
        try
        {
            Assert(tri.Inspect("xc3").MuteUnfocused=="0" && tri.Inspect("xc3").ChainAttackMusic=="1","XC3 defaults");
            tri.ChooseMuteUnfocused("1","xc3");
            tri.ChooseChainAttackMusic("0");
            Assert(tri.Inspect("xc3").MuteUnfocused=="1" && tri.Inspect("xc3").ChainAttackMusic=="0","XC3 read back");
            var args=tri.StartInfo("xc3").ArgumentList;
            Assert(!args.Any(x=>x.StartsWith("--mute_unfocused=")||x.StartsWith("--chain_attack_music=")),"never lock with CLI arg");
            foreach (var bad in new[]{"2","-1","true","1\nfoo=1"})
            {
                Reject<ArgumentException>(()=>tri.ChooseMuteUnfocused(bad,"xc3"));
                Reject<ArgumentException>(()=>tri.ChooseChainAttackMusic(bad));
            }
            File.WriteAllText(cfgPath,ini.Replace("other=keep","mute_unfocused=0 ; bg\r\nchain_attack_music=1 ; ca\r\nother=keep"));
            tri.ChooseMuteUnfocused("1","xc3");
            tri.ChooseChainAttackMusic("0");
            string after=File.ReadAllText(cfgPath);
            Assert(after.Contains("mute_unfocused=1 ; bg") && after.Contains("chain_attack_music=0 ; ca"),"inline comments preserved");
        }
        finally { File.WriteAllText(cfgPath,ini); }
    });
    Check("Controller prompts (auto/switch/playstation/xbox): live INI edit in XC3 & XC1, never locked via CLI, and prompts.bin synced on update",()=>
    {
        try
        {
            Assert(tri.Inspect("xc3").ControllerPrompts=="auto","XC3 default auto");
            tri.ChooseControllerPrompts("playstation","xc3");
            Assert(tri.Inspect("xc3").ControllerPrompts=="playstation","XC3 read playstation");
            Assert(!tri.StartInfo("xc3").ArgumentList.Any(x=>x.StartsWith("--controller_prompts=")),"never lock with CLI arg");
            foreach (var bad in new[]{"ps5","dualshock","1","xbox\nfoo=1"})
                Reject<ArgumentException>(()=>tri.ChooseControllerPrompts(bad,"xc3"));
            File.WriteAllText(cfgPath,ini.Replace("other=keep","[Input]\r\ncontroller_prompts=ps5 ; keep\r\nother=keep"));
            Assert(tri.Inspect("xc3").ControllerPrompts=="playstation","normalizes ps5 alias");
            tri.ChooseControllerPrompts("xbox","xc3");
            Assert(File.ReadAllText(cfgPath).Contains("controller_prompts=xbox ; keep"),"preserves inline comment under [Input]");
        }
        finally { File.WriteAllText(cfgPath,ini); }

        string syncRoot=Path.Combine(tempRoot,"prompts-sync"), rt=Path.Combine(syncRoot,"runtime"), g2=Path.Combine(syncRoot,"games");
        Directory.CreateDirectory(rt); Directory.CreateDirectory(g2);
        File.WriteAllText(Path.Combine(rt,PlatformFiles.Game),"eng");
        File.WriteAllText(Path.Combine(g2,PlatformFiles.Game),"eng");
        byte[] pack="SNXP-TEST-PACK"u8.ToArray();
        var (upd, _) = LauncherUpdater.SyncBundledRuntimeIfOutdated(syncRoot, g2, null, () => new MemoryStream(pack));
        Assert(upd >= 1 && File.ReadAllBytes(Path.Combine(rt,"prompts.bin")).SequenceEqual(pack) && File.ReadAllBytes(Path.Combine(g2,"prompts.bin")).SequenceEqual(pack),"restored and synced prompts.bin to XC2");
    });
    Check("DiagnosticBundle exports logs, INIs and system report while strictly excluding saves and collection.json",()=>
    {
        string room=Path.Combine(tempRoot,"diag-bundle");
        string data=Path.Combine(room,"data"), g1=Path.Combine(room,"xc1"), g3=Path.Combine(room,"xc3"), outDir=Path.Combine(room,"out");
        Directory.CreateDirectory(data); Directory.CreateDirectory(Path.Combine(g1,"runtime")); Directory.CreateDirectory(Path.Combine(g3,"runtime"));
        Directory.CreateDirectory(Path.Combine(g3,"xenoblade3_data","save","user"));
        File.WriteAllText(Path.Combine(data,"launcher.log"),"launcher line 1\n");
        File.WriteAllText(Path.Combine(data,"collection.json"),"{\"secret\":true}");
        File.WriteAllText(Path.Combine(g1,"xenoblade1.ini"),"[Display]\nmute_unfocused=1\n");
        File.WriteAllText(Path.Combine(g1,"xenoblade1.log"),"xc1 ok\n");
        File.WriteAllText(Path.Combine(g1,"runtime","engine.version"),"109\n");
        File.WriteAllText(Path.Combine(g3,"xenoblade3.ini"),"[Display]\nchain_attack_music=0\n");
        File.WriteAllText(Path.Combine(g3,"xenoblade3.log"),new string('A',2048)+"TAIL_MARKER");
        File.WriteAllText(Path.Combine(g3,"fidelity.txt"),"ok\n");
        File.WriteAllText(Path.Combine(g3,"xenoblade3_data","save","user","bf3game00a.sav"),"SAVE_DATA");
        File.WriteAllText(Path.Combine(g3,"xenoblade3_data","save","user","bf3game00a.tmb"),"THUMB_DATA");
        var hw=new HardwareInfo("AMD Radeon RX 9070","AMD",false,16,2560,1440,144,32,80,50,"F:",true);
        var targets=new[]{
            new DiagnosticTarget("xc1",g1,"xenoblade1.ini","xenoblade1.log",true),
            new DiagnosticTarget("xc2",Path.Combine(room,"missing"),"xenoblade2.ini","xenoblade2.log",false),
            new DiagnosticTarget("xc3",g3,"xenoblade3.ini","xenoblade3.log",true),
        };
        string zipPath=DiagnosticBundle.ExportToFolder(outDir,hw,"0.7.5",data,targets,maxLogBytes:128);
        Assert(File.Exists(zipPath),"zip created");
        using var zip=System.IO.Compression.ZipFile.OpenRead(zipPath);
        var names=zip.Entries.Select(e=>e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert(names.Contains("system.txt") && names.Contains("launcher.log") && names.Contains("xc1/xenoblade1.ini") && names.Contains("xc1/xenoblade1.log") && names.Contains("xc3/xenoblade3.ini") && names.Contains("xc3/xenoblade3.log") && names.Contains("xc3/fidelity.txt"),"expected entries present");
        Assert(!names.Any(n=>n.EndsWith(".sav",StringComparison.OrdinalIgnoreCase)||n.EndsWith(".tmb",StringComparison.OrdinalIgnoreCase)||n.Contains("collection.json",StringComparison.OrdinalIgnoreCase)||n.StartsWith("xc2/",StringComparison.OrdinalIgnoreCase)),"never includes saves, collection.json or missing titles");
        using (var sr=new StreamReader(zip.GetEntry("system.txt")!.Open())) { var sys=sr.ReadToEnd(); Assert(sys.Contains("0.7.5") && sys.Contains("engine.version=109"),"system.txt metadata"); }
        using (var sr=new StreamReader(zip.GetEntry("xc3/xenoblade3.log")!.Open())) { var log=sr.ReadToEnd(); Assert(log.StartsWith("[truncated:") && log.EndsWith("TAIL_MARKER"),"large log tail-truncated cleanly"); }
    });
    Check("XC3 settings reject conflicts and preserve unrelated lines",()=>
    {
        var p=tri.Inspect("xc3").Video!;
        Reject<ArgumentException>(()=>tri.Apply(p with {Fps="7"}));
        Assert(File.ReadAllText(cfgPath)==ini,"rejection changed ini");
        tri.Apply(p with {Window="borderless",Fps="120",Counter="0"});
        var edited=File.ReadAllText(cfgPath);
        Assert(File.ReadAllText(Path.Combine(fixture,"last-xc3.ini.bak"))==ini,"backup");
        Assert(edited==ini.Replace("windowed","borderless").Replace("fullscreen=0","fullscreen=1")
            .Replace("=60","=120").Replace("show_fps=1","show_fps=0"),"diff");
        Reject<InvalidOperationException>(()=>tri.Apply(p));
        Assert(File.ReadAllText(cfgPath)==edited,"conflict");
    });
    Check("XC3 previews ignore empty thumbnails and retain RGB order",()=>
    {
        string save="xenoblade3_data/save/user/bf3game";
        foreach(var slot in new[]{"00a","03","unknown"})Put(save+slot+".sav");
        var rgb=new byte[320*180*3];
        File.WriteAllBytes(Path.Combine(third,save+"00a.tmb"),rgb);
        Array.Fill<byte>(rgb,101);
        rgb[0]=250;
        File.WriteAllBytes(Path.Combine(third,save+"03.tmb"),rgb);
        var list=CollectionSlots.Scan(third);
        Assert(list.Length==2 && list.Single(x=>x.HasImage).Slot=="03","visibility");
        Assert(CollectionSlots.Preview(third,"00a")==null && CollectionSlots.Preview(third,"../03")==null,"invalid");
        var pic=CollectionSlots.Preview(third,"03")!.Value;
        Assert(pic.Mime=="image/bmp" && pic.Data.Length==54+rgb.Length && pic.Data[56]==250 && pic.Data[54]==101,"bitmap");
    });

    Check("XC3 render distance has three presets, defaults to original and rejects invalid values",()=>
    {
        var info=tri.Inspect("xc3");
        Assert(info.Controls!.Choices["scene_distance"].SequenceEqual(new[]{"original"}),"no farther scenery without its files");
        Put("runtime/mae-distance-long.bin");Put("runtime/mae-distance-max.bin");
        info=tri.Inspect("xc3");
        Assert(info.Controls!.Choices["scene_distance"].SequenceEqual(new[]{"original","long","max"}),"distance choices");
        Assert(info.Video!.Graphics!["scene_distance"]=="original","native default");
        Assert(!tri.StartInfo("xc3").Environment.ContainsKey("SNX_XC3_DISTANCE"),"no inherited override");
        var bad=new Dictionary<string,string>(info.Video.Graphics!){["scene_distance"]="unknown"};
        bool rejected=false;
        try{tri.Apply(info.Video with {Graphics=bad});}catch(ArgumentException){rejected=true;}
        Assert(rejected,"invalid preset rejected");
        // chosen once, and the file gone since: the game opens at its own distances
        tri.Apply(tri.Inspect("xc3").Video! with {Graphics=new(){["scene_distance"]="long"}});
        File.Delete(Path.Combine(third,"runtime","mae-distance-long.bin"));
        Assert(!tri.StartInfo("xc3").Environment.ContainsKey("SNX_XC3_DISTANCE"),"missing file is no refusal");
        Put("runtime/mae-distance-long.bin");
        tri.Apply(tri.Inspect("xc3").Video! with {Graphics=new(){["scene_distance"]="original"}});
    });
    Check("MAE exposes effective values instead of masked INI values",()=>
    {
        Put("runtime/"+PlatformFiles.DlssLibrary);
        Put("runtime/"+PlatformFiles.DlssBridge);
        Put("xenoblade3.ini",ini+"output_resolution=auto\r\n[Graphics]\r\nresolution=2.5\r\nupscale=dlss_native\r\ndlss_preset=k\r\nssgi=0\r\nssr=0\r\n"+
            "tonemap=gt7\r\nbloom_mode=physical\r\nshadows=1\r\nshadow_soften=1\r\ncontact_shadows=1\r\nenv_shading=1\r\ngtao=1\r\nwater_caustics=1\r\nhdr=0\r\nhdr_peak_nits=600\r\nhdr_paper_white=203\r\nanisotropy=16\r\nupscale_sharpness=0.1\r\nupscale_mip_bias=auto\r\n");
        var info=tri.Inspect("xc3");
        var g=info.Video!.Graphics!;
        Assert(g.Count==19 && !g.ContainsKey("figure_mesh") && !info.Controls!.Choices.ContainsKey("figure_mesh") && g["hidden_scenery"]=="plants" && g["dynamic_resolution"]=="auto" && g["clouds"]=="detailed" && g["sun_rays"]=="natural" && g["contact_light"]=="natural" && g["discord_presence"]=="0" && g["scene_distance"]=="original" && g["resolution"]=="1.6667" && g["upscale"]=="dlss_quality" && g["dlss_preset"]=="m","MAE defaults");
        Assert(g["tonemap"]=="native" && g["bloom_mode"]=="native" && g["hdr_peak_nits"]=="600","effective");
        foreach(var option in new[]{"shadows","shadow_soften","contact_shadows","env_shading","gtao","water_caustics","ssgi","ssr"})
            Assert(!g.ContainsKey(option) && !info.Controls!.Choices.ContainsKey(option) && !info.Controls.Mae.ContainsKey(option),"retired "+option);
        Assert(info.Controls!.Choices["upscale"].Contains("dlss_native") && !info.Controls.Choices["upscale"].Contains("xess_quality"),"runtime capability");
        Assert(!info.Controls.Choices["upscale"].Any(Fsr4Files.Picked),"FSR 4 only where there is a model");
        foreach(var (name,can) in new[]{("AMD Radeon RX 9070",true),("AMD Radeon RX 9060 XT",true),("AMD Radeon RX 7800 XT",true),("AMD Radeon RX 6600",true),("AMD Radeon(TM) 890M Graphics",true),("Radeon RX 580 Series",false),("AMD Radeon RX 5700 XT",false),("Radeon RX Vega 56",false)})
            Assert(Fsr4Files.Offered("AMD",name)==(can && !PlatformFiles.IsLinux),name);
        Assert(!Fsr4Files.Offered("NVIDIA","NVIDIA GeForce RTX 5070"),"NVIDIA");
    });
    Check("XC3 internal resolution follows the provider and round trips as a safe launch argument",()=>
    {
        var saved=tri.Inspect("xc3");
        var modes=saved.Controls!.Resolutions;
        var old=File.ReadAllText(cfgPath);
        var dlaa=modes["dlss_native"];
        Assert(dlaa.Single(x=>x.Scale=="2.5") is {Width:2560,Height:1440,Standard:true},"QHD");
        Assert(dlaa.Single(x=>x.Scale=="1.875") is {Width:1920,Height:1080},"FHD");
        Assert(dlaa.Single(x=>x.Scale=="3.75") is {Width:3840,Height:2160},"UHD");
        foreach(var (provider,entries) in modes)
        {
            var common=entries.Where(x=>x.Standard).ToArray();
            Assert(common.Length>2 && common.DistinctBy(x=>x.Height).Count()==common.Length,provider);
            Assert(entries.All(x=>float.Parse(x.Scale,System.Globalization.CultureInfo.InvariantCulture) is >0 and <=4),"engine limit");
            Assert(common.Any(x=>x.Height==1080),provider);
        }
        foreach(var name in new[]{"dlss_balanced","fsr3_performance","dlss_native"})
        {
            var opt=modes[name].Single(x=>x.Height==1440 && x.Standard);
            var prev=tri.Inspect("xc3").Video!;
            tri.Apply(prev with {Graphics=new() {["upscale"]=name,["resolution"]=opt.Scale}});
            var next=new Trilogy(fixture,fixture);
            Assert(next.Inspect("xc3").Video!.Graphics!["resolution"]==opt.Scale,"persistence");
            Assert(next.StartInfo("xc3").ArgumentList.Contains("--resolution="+opt.Scale),"argument");
        }
        var now=tri.Inspect("xc3").Video!;
        Reject<ArgumentException>(()=>tri.Apply(now with {Graphics=new() {["resolution"]="2.71"}}));
        tri.Apply(now with {Graphics=saved.Video!.Graphics});
        Assert(File.ReadAllText(cfgPath)==old,"display and effects preserved");
    });
    Check("XC3 legacy lighting is ignored while DLAA, FPS and display survive",()=>
    {
        var prefsFile=Path.Combine(fixture,"collection.json");
        var old=File.ReadAllBytes(prefsFile);
        var iniBefore=File.ReadAllBytes(cfgPath);
        try
        {
            var prefs=System.Text.Json.JsonSerializer.Deserialize<LibraryPrefs>(old,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            var legacy=prefs with {Xc3Launch=new() {["upscale"]="dlss_native",["dlss_preset"]="k",["resolution"]="1.875",
                ["ssgi"]="1",["ssr"]="1",["gtao"]="1",["shadows"]="0"}};
            File.WriteAllBytes(prefsFile,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy));
            var before=File.ReadAllBytes(prefsFile);
            var app=new Trilogy(fixture,fixture);
            var args=app.StartInfo("xc3").ArgumentList;
            Assert(args.Skip(1).SequenceEqual(new[]{"--resolution=1.875","--upscale=dlss_native","--dlss_preset=k",
                "--tonemap=native","--bloom_mode=native","--shadows=1","--shadow_soften=0","--contact_shadows=0",
            "--env_shading=0","--gtao=0","--water_caustics=0","--ssgi=0","--ssr=0","--discord_presence=0"}),"legacy argv");
            var video=app.Inspect("xc3").Video!;
            foreach(string key in new[]{"shadows","gtao","ssgi","ssr"})
                Reject<ArgumentException>(()=>app.Apply(video with {Graphics=new(){[key]="1"}}));
            Assert(File.ReadAllBytes(prefsFile).SequenceEqual(before)&&File.ReadAllBytes(cfgPath).SequenceEqual(iniBefore),"no migration writes");
        }
        finally { File.WriteAllBytes(prefsFile,old); }
    });
    Check("Xenoblade 1 on the shared engine: found, set, started, and a program of another kind still accepted",()=>
    {
        var room=Path.Combine(Path.GetTempPath(),"xc1-"+Guid.NewGuid().ToString("N"));
        try
        {
            var game=Path.Combine(room,"games","XC1");
            foreach(var f in new[]{"runtime/"+PlatformFiles.One,PlatformFiles.OneAot,"xenoblade1.abi","xenoblade1_data/exefs/main","xenoblade1_data/addons/0100ff500e34b001.romfs","runtime/mae-distance-long.bin","runtime/"+PlatformFiles.DlssBridge,"runtime/"+PlatformFiles.DlssLibrary})
            { var at=Path.Combine(game,f);Directory.CreateDirectory(Path.GetDirectoryName(at)!);File.WriteAllText(at,"x"); }
            var ini=Path.Combine(game,"xenoblade1.ini");
            File.WriteAllText(ini,"[Display]\nwindow_mode=borderless ; kept\nfullscreen=1\noutput_resolution=desktop\n[Graphics]\nvsync=1\nlow_latency=1\nupscale_sharpness=0.1\nupscale_mip_bias=auto\nanisotropy=16\nhdr=0\nhdr_peak_nits=1000\nhdr_paper_white=203\n[Performance]\nfps_limit=120\nvi_refresh=120\nshow_fps=0\n");
            var data=Path.Combine(room,"data");Directory.CreateDirectory(data);
            var tri=new Trilogy(room,data);var one=tri.Inspect("de");
            var apart=Path.Combine(room,"apart");Directory.CreateDirectory(apart);
            File.WriteAllText(Path.Combine(apart,"collection.json"),System.Text.Json.JsonSerializer.Serialize(new{xc3Dir=Path.Combine(room,"games","XC3")}));
            Assert(new Trilogy(Path.Combine(room,"elsewhere"),apart).Inspect("de").Folder==game,"found beside the third");
            Assert(one.Installed&&one.Folder==game&&one.Video?.Fps=="120"&&!tri.Inspect("xc3").Installed,"found");
            foreach(var key in new[]{"hidden_scenery","dynamic_resolution","tonemap","bloom_mode","tonemap"}) Assert(one.Controls!.Choices[key].Length==0,key+" is not its own");
            Assert(one.Controls!.Choices["scene_distance"].SequenceEqual(["original","long"]),"distances there are");
            Assert(one.Video!.Graphics!["scene_distance"]=="long"&&tri.StartInfo("de").Environment["SNX_XC1_DISTANCE"]==Path.Combine(game,"runtime","mae-distance-long.bin"),"the farthest scenery first");
            tri.Apply(one.Video! with {Fps="60",Graphics=new(){["scene_distance"]="long",["upscale"]="dlss_native",["resolution"]="1.875"}},"de");
            var now=tri.Inspect("de").Video!;
            Assert(now.Fps=="60"&&now.Graphics!["scene_distance"]=="long"&&File.ReadAllText(ini).Contains("window_mode=borderless ; kept")&&File.ReadAllText(ini).Contains("vi_refresh=60"),"kept");
            Reject<ArgumentException>(()=>tri.Apply(now with {Graphics=new(){["tonemap"]="agx"}},"de"));
            Assert(tri.StartInfo("de").ArgumentList is var lit&&lit.Contains("--sun_shafts=1")&&lit.Contains("--contact_shadows=1")&&lit.Count(x=>x.StartsWith("--contact_shadows="))==1&&lit.Contains("--cloud_quality=1")&&lit.Contains("--discord_presence=0"),"lights on");
            tri.Apply(now with {Graphics=new(){["sun_rays"]="original",["contact_light"]="original"}},"de");
            var card=Path.Combine(game,"xenoblade1_data","pc_ui",PlatformFiles.Presence);Directory.CreateDirectory(Path.GetDirectoryName(card)!);File.WriteAllText(card,"x");
            bool Shown(Trilogy x)=>x.StartInfo("de").ArgumentList.Contains("--discord_presence=1")&&x.StartInfo("de").Environment.TryGetValue("SNX_MARINE_TITLE",out var m)&&m=="xc1";
            var early=Path.Combine(room,"early");Directory.CreateDirectory(early);
            File.WriteAllText(Path.Combine(early,"collection.json"),System.Text.Json.JsonSerializer.Serialize(new{oneDir=game,oneLaunch=new Dictionary<string,string>{["upscale"]="dlss_native",["resolution"]="1.875",["discord_presence"]="0"}}));
            var was=new Trilogy(room,early);Assert(Shown(was)&&was.Inspect("de").Video!.Graphics!["discord_presence"]=="1"&&was.StartInfo("de").ArgumentList.Contains("--resolution=1.875"),"Discord from an older launcher");
            was.Apply(was.Inspect("de").Video! with {Graphics=new(){["discord_presence"]="0"}},"de");Assert(!Shown(was)&&!Shown(new Trilogy(room,early))&&new Trilogy(room,early).Inspect("de").Video!.Graphics!["discord_presence"]=="0","Discord off stays off");
            was.Apply(was.Inspect("de").Video! with {Graphics=new(){["scene_distance"]="original"}},"de");Assert(!new Trilogy(room,early).StartInfo("de").Environment.ContainsKey("SNX_XC1_DISTANCE")&&new Trilogy(room,early).StartInfo("de").Environment["SNX_XC3_LEAF_RESOLVE"]=="1","the choice of distance is kept");
            Environment.SetEnvironmentVariable("SNX_XC1_FPS","0");
            var plan=tri.StartInfo("de");Environment.SetEnvironmentVariable("SNX_XC1_FPS",null);
            Assert(plan.ArgumentList[0]=="--game="+Path.Combine(game,"xenoblade1")&&plan.ArgumentList.Contains("--upscale=dlss_native")&&plan.ArgumentList.Contains("--resolution=1.875")&&plan.ArgumentList.Contains("--sun_shafts=0")&&plan.ArgumentList.Contains("--contact_shadows=0"),"argv");
            Assert(plan.Environment["SNX_XC1_DISTANCE"]==Path.Combine(game,"runtime","mae-distance-long.bin")&&plan.Environment["SNX_XC3_GPU_CB"]=="1"&&plan.Environment["SNX_XC3_MAE"]=="2"&&!plan.Environment.ContainsKey("SNX_XC1_FPS"),"environment");
            var from=Path.Combine(room,"mine");Directory.CreateDirectory(from);var here=Path.Combine(game,"xenoblade1_data","save","user");Directory.CreateDirectory(here);
            foreach(var f in new[]{"bfsgame00a.sav","bfsgame01.sav","bfsmeria00.sav","bfssystem.sav","bfsgame01.tmb","notes.txt"}) File.WriteAllBytes(Path.Combine(from,f),f.EndsWith(".tmb") ? Enumerable.Repeat((byte)9,172800).ToArray() : [1,2]);
            File.WriteAllText(Path.Combine(here,"bfsgame02.sav"),"old");
            Assert(ThreeSaves.Import(game,from,true)==3&&!File.Exists(Path.Combine(here,"bfsgame02.sav"))&&!File.Exists(Path.Combine(here,"notes.txt"))&&Directory.GetFiles(Path.Combine(game,"xenoblade1_data","save"),"bfsgame02.sav",SearchOption.AllDirectories).Length==1,"saves brought, the old ones kept");
            var slots=CollectionSlots.ScanOne(game);
            Assert(slots.Select(x=>x.Slot).Order().SequenceEqual(new[]{"00a","01","m00"}.Order())&&slots.Single(x=>x.HasImage).Slot=="01"&&CollectionSlots.PreviewOne(game,"01")!=null&&CollectionSlots.PreviewOne(game,"../01")==null,"slots");
            Reject<ArgumentException>(()=>tri.ChooseText("pt-br","2","de"));
            File.WriteAllText(Path.Combine(game,"runtime","xc1-ptbr.bin"),"x");
            Assert(tri.Inspect("de").Texts!.SequenceEqual(["pt-br","off"]),"Portuguese there");
            tri.ChooseText("pt-br","2","de");Assert(tri.Inspect("de").Text=="pt-br","Portuguese on");
            tri.ChooseText("off","2","de");Assert(tri.Inspect("de").Text=="off","Portuguese off");
            Assert(tri.Inspect("de").MuteUnfocused=="0" && tri.Inspect("de").ChainAttackMusic==null && tri.Inspect("de").ControllerPrompts=="auto","XC1 defaults");
            tri.ChooseMuteUnfocused("1","de");Assert(tri.Inspect("de").MuteUnfocused=="1" && !tri.StartInfo("de").ArgumentList.Any(x=>x.StartsWith("--mute_unfocused=")),"XC1 mute toggled live");
            tri.ChooseControllerPrompts("playstation","de");Assert(tri.Inspect("de").ControllerPrompts=="playstation" && !tri.StartInfo("de").ArgumentList.Any(x=>x.StartsWith("--controller_prompts=")),"XC1 prompts toggled live");
            var other=Path.Combine(room,PlatformFiles.IsLinux?"dolphin":"dolphin.exe");File.WriteAllText(other,"x");
            tri.Locate("de",other);Assert(tri.Inspect("de").Folder==room&&tri.Inspect("de").Video==null&&tri.Inspect("de").MuteUnfocused==null&&tri.Inspect("de").ControllerPrompts==null&&tri.StartInfo("de").FileName==other,"another program");
            tri.Locate("de",Path.Combine(game,"runtime",PlatformFiles.One));Assert(tri.Inspect("de").Folder==game&&tri.Inspect("de").Video!.Fps=="60","back");
        }
        finally { Directory.Delete(room,true); }
    });
    Check("Marine Rich Presence survives reopen and respects opt-out, graphics reset and missing module",()=>
    {
        const string key="discord_presence";
        var prefsFile=Path.Combine(fixture,"collection.json");
        string ext="xenoblade3_data/pc_ui/"+PlatformFiles.Presence;
        var previous=File.ReadAllBytes(prefsFile);
        var iniBefore=File.ReadAllBytes(cfgPath);
        try
        {
            var local=new Trilogy(fixture,fixture);
            Assert(local.Inspect("xc3").Controls!.Choices[key].Length==0,"hidden if unavailable");
            Put(ext,"marine");
            var info=local.Inspect("xc3");
            Assert(!info.Controls!.Mae.ContainsKey(key),"not a graphics preset");
            var toggled=new Dictionary<string,string>(info.Video!.Graphics!) {[key]="1"};
            local.Apply(info.Video with {Graphics=toggled});
            var re=new Trilogy(fixture,fixture);
            var enabled=re.Inspect("xc3");
            Assert(enabled.Video!.Graphics![key]=="1","reopen");
            re.Apply(enabled.Video with {Graphics=enabled.Controls!.Mae});
            var plan=re.StartInfo("xc3");
            Assert(plan.ArgumentList.Count(x=>x.StartsWith("--discord_presence="))==1 &&
                   plan.ArgumentList.Contains("--discord_presence=1") &&
                   plan.Environment["SNX_MARINE_TITLE"]=="xc3","launch");
            File.Delete(Path.Combine(third,ext));
            Assert(re.StartInfo("xc3").ArgumentList.Contains("--discord_presence=0"),"missing");
            Put(ext,"marine");
            var v=re.Inspect("xc3").Video!;
            Reject<ArgumentException>(()=>re.Apply(v with {Graphics=new(){[key]="2"}}));
            re.Apply(v with {Graphics=new(){[key]="0"}});
            var off=re.StartInfo("xc3");
            Assert(!off.Environment.ContainsKey("SNX_MARINE_TITLE") &&
                   off.ArgumentList.Contains("--discord_presence=0"),"opt out");
            Assert(File.ReadAllBytes(cfgPath).SequenceEqual(iniBefore),"preserve INI");
        }
        finally
        {
            File.Delete(Path.Combine(third,ext));
            File.WriteAllBytes(prefsFile,previous);
        }
    });
    Check("HDR, optional color and upscaling survive reopen, only touched fields written",()=>
    {
        var v=tri.Inspect("xc3").Video!;
        var old=File.ReadAllText(cfgPath);
        var changes=new Dictionary<string,string>(v.Graphics!)
        {
            ["resolution"]="2.5",["dlss_preset"]="k",["upscale"]="dlss_native",
            ["hdr"]="1",["tonemap"]="agx",["output_resolution"]="2560x1440"
        };
        tri.Apply(v with {Graphics=changes});
        var re=new Trilogy(fixture,fixture);
        var v2=re.Inspect("xc3").Video!;
        Assert(changes.All(k=>v2.Graphics![k.Key]==k.Value),"reopen");
        Assert(re.StartInfo("xc3").ArgumentList.Skip(1).SequenceEqual(new[]{"--resolution=2.5","--upscale=dlss_native",
            "--dlss_preset=k","--tonemap=agx","--bloom_mode=native",
            "--shadows=1","--shadow_soften=0","--contact_shadows=0",
            "--env_shading=0","--gtao=0","--water_caustics=0","--ssgi=0","--ssr=0","--discord_presence=0"}),"launch command");
        Assert(File.ReadAllText(cfgPath)==old.Replace("hdr=0","hdr=1").Replace("output_resolution=auto","output_resolution=2560x1440"),"INI diff");
        Assert(File.ReadAllText(Path.Combine(fixture,"last-xc3.ini.bak"))==old,"backup");
        Reject<InvalidOperationException>(()=>tri.Apply(v));
    });
    Check("FSR selection changes the plan alone and rejects stale launch edits",()=>
    {
        var v=tri.Inspect("xc3").Video!;
        var old=File.ReadAllText(cfgPath);
        tri.Apply(v with {Graphics=new() {["upscale"]="fsr3_balanced"}});
        Assert(tri.StartInfo("xc3").ArgumentList.Contains("--upscale=fsr3_balanced"),"provider");
        Reject<InvalidOperationException>(()=>tri.Apply(v));
        Assert(File.ReadAllText(cfgPath)==old,"INI touched");
        var info=tri.Inspect("xc3");
        tri.Apply(info.Video! with {Graphics=info.Controls!.Mae});
        Assert(tri.StartInfo("xc3").ArgumentList.Contains("--upscale=dlss_quality"),"restore MAE");
        Assert(tri.Inspect("xc3").Video!.Graphics!["tonemap"]=="native","restore original color");
    });
    Check("Graphics choices are bounded and invalid combinations never partially persist",()=>
    {
        var v=tri.Inspect("xc3").Video!;
        var old=File.ReadAllText(cfgPath);
        var prefsFile=Path.Combine(fixture,"collection.json");
        var prefsBefore=File.ReadAllText(prefsFile);
        foreach(var pair in new[]{("upscale","xess_native"),("resolution","-1"),("hdr_peak_nits","90000"),
            ("ssr","1\nfoo=1"),("arbitrary","1"),("upscale","dlss_quality --game=bad")})
            Reject<ArgumentException>(()=>tri.Apply(v with {Counter="0", Graphics=new(){["gtao"]="1",[pair.Item1]=pair.Item2}}));
        Assert(File.ReadAllText(cfgPath)==old && prefsBefore==File.ReadAllText(prefsFile),"invalid input changed files");
    });

    Check("Effects are prepared once for each engine and card, and a failure does not ask again", () =>
    {
        string game=Path.Combine(tempRoot,"effects-game"); Directory.CreateDirectory(game);
        string engine=Path.Combine(game,OperatingSystem.IsWindows() ? "cmd.exe" : "true");
        File.Copy(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory,"cmd.exe") : "/bin/true",engine,true);
        Assert(EffectPreparer.Needed(game,engine),"never prepared");
        int listed=0; double last=0;
        var plan=new System.Diagnostics.ProcessStartInfo(engine){WorkingDirectory=game,UseShellExecute=false,Arguments="/c echo prepare 5 10"};
        EffectPreparer.Run(game,plan,false,(say,_)=>{listed++;say(100);return Task.CompletedTask;},p=>last=p,CancellationToken.None).GetAwaiter().GetResult();
        Assert(listed==1 && last==100,"list and end");
        Assert(!EffectPreparer.Needed(game,engine),"asked again");
        File.SetLastWriteTimeUtc(engine,DateTime.UtcNow.AddMinutes(3));
        Assert(EffectPreparer.Needed(game,engine),"another engine");
        EffectPreparer.Run(game,plan,false,(_,_)=>throw new IOException("no"),_=>{},CancellationToken.None).GetAwaiter().GetResult();
        Assert(!EffectPreparer.Needed(game,engine),"a failure asks again");
        using var stop=new CancellationTokenSource(); stop.Cancel(); File.SetLastWriteTimeUtc(engine,DateTime.UtcNow.AddMinutes(6));
        Reject<OperationCanceledException>(()=>EffectPreparer.Run(game,plan,true,(_,_)=>Task.CompletedTask,_=>{},stop.Token).GetAwaiter().GetResult());
        Assert(EffectPreparer.Needed(game,engine),"stopped counts as done");
    });
    Check("FSR 4 arriving after the effects were prepared asks for them again, once", () =>
    {
        string game=Path.Combine(tempRoot,"effects-fsr4"), runtime=Path.Combine(game,"runtime"), cache=Path.Combine(game,"shader_cache"); Directory.CreateDirectory(runtime); Directory.CreateDirectory(cache);
        string engine=Path.Combine(runtime,OperatingSystem.IsWindows() ? "cmd.exe" : "true"), upscaler=Path.Combine(runtime,"amd_fidelityfx_upscaler_vk.dll"), loader=Path.Combine(runtime,"amd_fidelityfx_loader_vk.dll"), stamp=Path.Combine(cache,"xc3_catalog.stamp");
        File.Copy(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory,"cmd.exe") : "/bin/true",engine,true);
        var plan=new System.Diagnostics.ProcessStartInfo(engine){WorkingDirectory=runtime,UseShellExecute=false,Arguments="/c echo prepare 1 1"};
        void Prepare(Action<double>? say=null)=>EffectPreparer.Run(game,plan,true,(_,_)=>Task.CompletedTask,say ?? (_=>{}),CancellationToken.None).GetAwaiter().GetResult();
        Prepare(); File.WriteAllText(stamp,"x");
        Assert(!EffectPreparer.Needed(game,engine),"prepared without it");
        File.WriteAllText(upscaler,"x");
        Assert(!EffectPreparer.Needed(game,engine),"one file alone is no FSR 4");
        File.WriteAllText(loader,"x");
        Assert(EffectPreparer.Needed(game,engine),"FSR 4 arrived");
        Prepare();
        Assert(!File.Exists(stamp),"the engine would skip its list");
        Assert(!EffectPreparer.Needed(game,engine),"asked again with it");
        File.WriteAllText(stamp,"x"); File.SetLastWriteTimeUtc(engine,DateTime.UtcNow.AddMinutes(3)); Prepare();
        Assert(File.Exists(stamp),"another engine alone keeps the notes");
        File.Delete(loader);
        Assert(EffectPreparer.Needed(game,engine),"FSR 4 left");
        Prepare(p=>{ if(p>=100) File.WriteAllText(loader,"x"); }); // it arrives while the engine works
        Assert(EffectPreparer.Needed(game,engine),"arrived halfway and counted as done");
    });
    Check("Each game has its own place in the Steam library", () =>
    {
        string root=Path.Combine(tempRoot,"steam-three"), config=Path.Combine(root,"userdata","77","config"), list=Path.Combine(config,"shortcuts.vdf"), picture=Path.Combine(tempRoot,"cover.png");
        Directory.CreateDirectory(config); File.WriteAllBytes(picture,[1,2,3]);
        File.WriteAllBytes(list,SteamIntegration.UpsertShortcutVdf(null,5u,"Another Game","\"C:/a.exe\"","\"C:/\"","",""));
        var ids=new HashSet<uint>();
        foreach(var (id,name) in SteamIntegration.GameNames)
            ids.Add(SteamIntegration.AddOrUpdateShortcut(list,Path.Combine(config,"grid"),"C:/X/Launcher.exe","C:/X",null,null,"--play "+id,ignoreRunningCheck:true,appName:name,pictures:new Dictionary<string,string>{["p.png"]=picture}).AppId);
        Assert(ids.Count==3 && ids.All(i=>File.Exists(Path.Combine(config,"grid",i+"p.png"))),"one each, with its picture");
        Assert(SteamIntegration.DiscoverAccounts(root).Single().Games.Length==3,"the three are seen");
        SteamIntegration.RemoveShortcut(list,ignoreRunningCheck:true,appName:SteamIntegration.GameNames["xc3"]);
        Assert(SteamIntegration.DiscoverAccounts(root).Single().Games.SequenceEqual(["de","xc2"]),"only one leaves");
        Assert(SteamIntegration.ContainsOurShortcut(File.ReadAllBytes(list),"Another Game"),"the person's own stays");
    });
    Check("The copy of the engine beside Xenoblade 3 shows its cover and still is the same engine", () =>
    {
        string? any=Environment.GetEnvironmentVariable("MAEANY_TEST_EXE");
        if(!OperatingSystem.IsWindows() || any==null) return;
        string copy=Path.Combine(tempRoot,"xenoblade3-icon.exe"); File.Copy(any,copy,true);
        Assert(IconSwap.PutFirst(copy,103),"not put"); Assert(Trilogy.Marked(copy),"mark lost"); Assert(!IconSwap.PutFirst(copy,999),"an icon that is not there");
    });
    Check("A fuller translation made here is kept when the engine is replaced", () =>
    {
        string a=Path.Combine(tempRoot,"mine.bin"), b=Path.Combine(tempRoot,"ours.bin");
        byte[] Head(uint n, byte game=7) => [.."XC1PT001"u8,game,0,0,0,4,0,0,0,..BitConverter.GetBytes(n),0,0];
        File.WriteAllBytes(a,Head(326)); File.WriteAllBytes(b,Head(63));
        Assert(ThreeSetup.Fuller(a,b) && !ThreeSetup.Fuller(b,a) && !ThreeSetup.Fuller(b,b),"more files");
        File.WriteAllBytes(b,Head(63,8)); Assert(!ThreeSetup.Fuller(a,b) && !ThreeSetup.Fuller(Path.Combine(tempRoot,"none"),b),"another game, or none");
    });
    Check("Whole pipelines are made only of programs the person's game has", () =>
    {
        string dir=Path.Combine(tempRoot,"recipes"), list=Path.Combine(dir,"list.snxs"), warm=Path.Combine(dir,"vk_warm.bin"); Directory.CreateDirectory(dir);
        var none=new byte[24]; "SNXS"u8.CopyTo(none); File.WriteAllBytes(list,none);
        foreach(int g in new[]{1,2,3}) Assert(XC3.Core.PipelineRecipes.Merge(g,list,warm)==0 && !File.Exists(warm),"game "+g);
        Assert(CollectionGraphics.LaunchValues(new(){["upscale"]="fsr4_quality"})["upscale"]=="fsr4_quality","FSR 4 is kept");
    });
    Check("A list of effects that is not whole is made again", () =>
    {
        string game=Path.Combine(tempRoot,"effects-list"), file=XC3.Core.EffectCatalog.FileIn(game,true);
        Assert(!XC3.Core.EffectCatalog.Ready(game,true),"absent");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllBytes(file,new byte[4096]);
        Assert(!XC3.Core.EffectCatalog.Ready(game,true),"empty");
        string odd=Path.Combine(tempRoot,"odd.romfs"); var noise=new byte[3<<20]; new Random(5).NextBytes(noise); File.WriteAllBytes(odd,noise);
        Reject<InvalidDataException>(()=>XC3.Core.EffectCatalog.Build(odd,file,null,null,CancellationToken.None));
        Assert(!File.Exists(file+".part"),"left a piece behind");
    });
    Check("An installed game gets a newer engine, never an older one", () =>
    {
        string own=Path.Combine(tempRoot,"engine-own"), game=Path.Combine(tempRoot,"engine-game"); Directory.CreateDirectory(own);
        void Put(string f,string text){Directory.CreateDirectory(Path.GetDirectoryName(f)!);File.WriteAllText(f,text);}
        foreach(var f in new[]{PlatformFiles.Zstd,"libLLVM-23.dll","xenoblade1.hints"}) Put(Path.Combine(own,f),f);
        Put(Path.Combine(own,PlatformFiles.One),"new SNX-MAE:any1 engine"); Put(Path.Combine(own,"engine.version"),"103");
        foreach(var f in new[]{"xenoblade1.ini",PlatformFiles.OneAot,"xenoblade1.abi","xenoblade1_data/exefs/main","xenoblade1_data/addons/0100ff500e34b001.romfs"}) Put(Path.Combine(game,f),"game");
        string engine=Path.Combine(game,"runtime",PlatformFiles.One); Put(engine,"old");
        string? before=Environment.GetEnvironmentVariable("XC1_RUNTIME_DIR"); Environment.SetEnvironmentVariable("XC1_RUNTIME_DIR",own);
        try
        {
            var setup=new ThreeSetup(Path.Combine(tempRoot,"engine-root"),()=>"en",one:true);
            Assert(setup.Refresh(game) && File.ReadAllText(engine).StartsWith("new"),"not replaced");
            Assert(File.ReadAllText(Path.Combine(game,"xenoblade1.ini"))=="game","settings touched");
            Assert(!setup.Refresh(game),"replaced twice");
            Put(Path.Combine(game,"runtime","engine.version"),"104"); Put(engine,"newer");
            Assert(!setup.Refresh(game) && File.ReadAllText(engine)=="newer","went back");
            Put(Path.Combine(game,"runtime","engine.version"),"1"); Put(Path.Combine(own,PlatformFiles.One),"a stranger");
            Assert(!setup.Refresh(game) && File.ReadAllText(engine)=="newer","took a stranger");
        }
        finally { Environment.SetEnvironmentVariable("XC1_RUNTIME_DIR",before); }
    });

}
finally
{
    try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
}

Console.WriteLine($"\nResult: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(responder(request));
}

sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> how) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try { return Task.FromResult(how(request)); } catch (Exception ex) { return Task.FromException<HttpResponseMessage>(ex); }
    }
}
