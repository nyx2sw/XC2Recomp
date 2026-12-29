using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using XC2.Core;
using XC2.Launcher.Host;

namespace XC2.Launcher;

public sealed partial class Backend
{
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    readonly ILauncherHost host;
    readonly Content content;
    readonly string projectRoot;
    readonly LauncherConfig config;
    readonly GameRunner runner = new();
    readonly ISetupPipeline setupPipeline = new NativeSetupPipeline();
    CancellationTokenSource? setupCts;
    bool setupRunning;
    SetupPreflightResult? lastSetupPreflight;
    CancellationTokenSource? dlssCts;
    bool dlssRunning;
    CancellationTokenSource? unburgerCts;
    bool unburgerRunning;
    CancellationTokenSource? shaderCts;
    bool shaderRunning;
    CancellationTokenSource? updateCts;
    bool updateChecking;
    volatile bool updateApplying;
    UpdateCheckResult? lastUpdateCheck;
    readonly string? justUpdatedVersion;

    InstallStatus install;
    HardwareInfo hardware;
    GameAudio audio;
    GameArtwork artwork;
    bool playing;
    string activeLaunchProfile = "";
    DateTime playingSince;

    public Backend(ILauncherHost host, Content content, string projectRoot, LauncherConfig config, string? justUpdatedVersion = null)
    {
        this.host = host;
        this.content = content;
        this.projectRoot = projectRoot;
        this.config = config;
        this.justUpdatedVersion = justUpdatedVersion;

        var installDir = GameInstall.ResolveInstallDir(config, projectRoot);
        install = GameInstall.Inspect(installDir, projectRoot, computeHashes: false);
        hardware = SystemProbe.Probe(install.InstallDir);
        CollectionGraphics.LightGpu = GpuTier.IsLight(hardware);
        audio = new GameAudio(install.RomfsDir, LauncherPaths.MediaCacheDir);
        artwork = new GameArtwork(install.RomfsDir, LauncherPaths.MediaCacheDir);

        BindContentProviders();
        host.Closing += () => { setupMaker?.Cancel(); StopPreparing(skip:false); };
        runner.Exited += OnGameExited;
    }

    void BindContentProviders()
    {
        content.VisualKitDir = install.VisualKitDir;
        content.ArtProvider = k => { Housekeeping.Soon(); return artwork.GetArtPng(k); };
        content.IconProvider = n => { Housekeeping.Soon(); return artwork.GetIconPng(n); };
        content.BgmProvider = id => { Housekeeping.Soon(); return audio.GetBgmOgg(id); };
        content.BgmOneProvider = id => { Housekeeping.Soon(); return audioOne.GetOgg(content.PreviewFolderOne ?? "", id); };
        content.BgmThreeProvider = id => { Housekeeping.Soon(); return audioThree.GetOgg(content.PreviewFolder ?? "", id); };
        content.SfxProvider = id => { Housekeeping.Soon(); return audio.GetSfxWav(id); };
        Housekeeping.Release = () => artwork.Release();
        content.PackThumbProvider = ResolvePackThumbnail;
    }

    (byte[] Data, string Mime)? ResolvePackThumbnail(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId) || packId.Contains("..") || packId.Contains('/') || packId.Contains('\\'))
            return null;
        var dir = Path.Combine(install.LocalizationDir, packId);
        if (!Directory.Exists(dir)) return null;
        foreach (var name in new[] { "preview.png", "preview.jpg", "thumb.png", "thumb.jpg", "cover.png", "cover.jpg", "banner.png", "banner.jpg" })
        {
            var fp = Path.Combine(dir, name);
            if (File.Exists(fp))
            {
                var mime = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                return (File.ReadAllBytes(fp), mime);
            }
        }
        return null;
    }

    public void OnMessage(string rawJson, string[] droppedFiles)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(rawJson); }
        catch { return; }
        if (msg == null) return;

        var type = (string?)msg["t"] ?? "";
        switch (type)
        {
            case "drawn":
                using (var me = System.Diagnostics.Process.GetCurrentProcess()) LauncherLog.Write($"first picture after {(DateTime.Now - me.StartTime).TotalMilliseconds:0} ms, {(string?)msg["on"]}");
                Housekeeping.Soon();
                return;
            case "collection":
                Task.Run(() => CollectionCommand(msg));
                return;
            case "ready":
                if (Interlocked.Exchange(ref started,1)==0) Task.Run(() => Guard("ready", HandleReady));
                else Task.Run(() => Guard("ready", () => PushFullState(includeHashes: false))); // the page came back and has everything to learn again
                return;
            case "win":
                switch ((string?)msg["a"])
                {
                    case "min": host.Minimize(); break;
                    case "max": host.ToggleMaximize(); break;
                    case "close": host.Close(); break;
                }
                return;
            case "drop":
                if (droppedFiles.Length > 0)
                    Task.Run(() => Guard("drop", () => HandleDrop(droppedFiles[0], (string?)msg["context"] ?? "")));
                return;
            case "cmd":
                var cmd = (string?)msg["c"] ?? "";
                Task.Run(() => Guard(cmd, () => DispatchCommand(cmd, msg)));
                return;
        }
    }

    void Guard(string name, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            LauncherLog.Write($"cmd '{name}' failed: {ex.Message}");
            Toast(ex.Message, "error", isError: true);
        }
    }

    (int FilesUpdated, int AddedHints) SyncBundledRuntime(string installDir) =>
        LauncherUpdater.SyncBundledRuntimeIfOutdated(projectRoot, installDir,
            file => typeof(Backend).Assembly.GetManifestResourceStream($"pc_ui/{file}"));

    void HandleReady()
    {
        audio.WarmupAsync(config.MusicTrack);
        artwork.WarmupAsync();
        playing = GameRunner.IsGameRunning();

        // Automatically keep active games/ runtime in sync with bundled runtime/ (fixes manual ZIP extracts over v0.1.0)
        int autoSyncedFiles = 0;
        if (!playing)
        {
            try
            {
                var (n, _) = SyncBundledRuntime(install.InstallDir);
                autoSyncedFiles = n;
                if (n > 0)
                    install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: false);
            }
            catch (Exception ex) { LauncherLog.Write($"runtime-sync startup warning: {ex.Message}"); }
        }

        // A new installation has settings no preset wrote yet: nothing of the game's menu to keep
        if (config.OnboardingCompleted) AdoptGameChanges();
        else if (GameRunner.StartFromRecommended(install, config, hardware)) config.Save();
        PushFullState(includeHashes: false);
        // Compute binary SHA-256 hashes asynchronously so initial render is instant
        Task.Run(() =>
        {
            install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: true);
            PushState("install", install);
            Housekeeping.Soon();
        });

        if (!string.IsNullOrWhiteSpace(justUpdatedVersion))
        {
            string hintMsg = install.HintsNewerThanAot
                ? $"Atualizado para {justUpdatedVersion}. Há código novo para compilar em Configurações › Sistema."
                : $"Atualizado para {justUpdatedVersion}.";
            Toast(hintMsg, "decide");
        }
        else if (autoSyncedFiles > 0)
        {
            string msg = install.HintsNewerThanAot
                ? "O motor do jogo foi atualizado. Há código novo para compilar em Configurações › Sistema."
                : "O motor do jogo foi atualizado.";
            Toast(msg, "decide");
        }

        // Silent background update check on startup (skipped in automated visual QA screenshot mode)
        bool shotMode = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XC2_LAUNCHER_SHOT"));
        if (!shotMode) LookForUpdate(); // already done when the first screen opened, unless it was turned on since
    }

    bool AdoptGameChanges()
    {
        try
        {
            if (!GameRunner.AdoptGameChanges(install, config, hardware)) return false;
            config.Save();
            return true;
        }
        catch (Exception ex) { LauncherLog.Write("game changes: " + ex.Message); return false; }
    }

    void DispatchCommand(string cmd, JsonNode m)
    {
        if (updateApplying && cmd is "mods.activate" or "mods.install.pickZip" or "setup.start" or "aot.recompile")
            throw new InvalidOperationException("Espere a operação atual terminar.");

        switch (cmd)
        {
            case "refresh":
                install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: true);
                hardware = SystemProbe.Probe(install.InstallDir);
                PushFullState(includeHashes: true);
                break;

            case "preset.set":
                var prevPresetId = config.Preset;
                var presetId = (string?)m["id"] ?? "120_1440_dlaa";
                var pickedPreset = LaunchPresets.Find(presetId);
                config.Preset = pickedPreset.Id;
                config.PresetChosen = true;
                if (pickedPreset.TargetFps > 0) config.CustomXc2Fps = pickedPreset.TargetFps;
                config.Save();
                if (install.IsReadyToPlay || File.Exists(install.IniPath))
                    GameRunner.SyncPresetToIni(install, config, hardware, prevPresetId);
                PushState("config", config);
                PushIni();
                PushState("launchPlan", GameRunner.BuildPlan(install, config, hardware));
                break;

            case "ini.refresh":
                PushIni();
                break;

            case "play":
                LaunchGame();
                break;

            case "prepare.skip":
                StopPreparing(skip: true);
                break;

            case "game.focus":
                if (!runner.BringGameToFront())
                    Toast("A janela do jogo não foi encontrada.", "error", isError: true);
                break;

            case "theme.set":
                var accent = (string?)m["accent"] ?? "aegis";
                config.AccentTheme = accent is "aegis" or "pyra" or "mythra" or "torna" ? accent : "aegis";
                config.Save();
                PushState("config", config);
                break;

            case "sound.set":
                config.SoundLevel = (string?)m["level"] ?? "low";
                config.Save();
                PushState("config", config);
                break;

            case "music.toggle":
                if (config.SoundLevel == "off")
                {
                    config.SoundLevel = "low";
                    config.MusicEnabled = true;
                }
                else
                {
                    config.MusicEnabled = !config.MusicEnabled;
                }
                config.Save();
                PushState("config", config);
                break;

            case "music.track":
                var trackId = (string?)m["id"] ?? "m01";
                config.MusicTrack = trackId;
                config.Save();
                audio.WarmupAsync(trackId);
                PushState("config", config);
                break;

            case "saves.list":
                PushSaves();
                break;

            case "saves.backup":
                var label = (string?)m["label"];
                var smBkp = new SaveManager(install.SaveUserDir, projectRoot);
                var created = smBkp.CreateBackup(label);
                PushSaves();
                Toast("Cópia salva.");
                break;

            case "saves.restore":
                if (playing || GameRunner.IsGameRunning())
                    throw new InvalidOperationException("Feche o jogo primeiro.");
                var path = (string?)m["path"] ?? "";
                var smRes = new SaveManager(install.SaveUserDir, projectRoot);
                var restored = smRes.RestoreFromFile(path);
                PushSaves();
                Toast("Save trocado. O anterior ficou nas cópias salvas.");
                break;

            case "saves.import.pickFile":
                if (playing || GameRunner.IsGameRunning())
                    throw new InvalidOperationException("Feche o jogo primeiro.");
                var pickedSav = host.PickFile("Escolher save", "Save (*.sav)", "*.sav");
                if (pickedSav != null)
                {
                    var smImp = new SaveManager(install.SaveUserDir, projectRoot);
                    var imported = smImp.RestoreFromFile(pickedSav);
                    PushSaves();
                    Toast("Save importado. O anterior ficou nas cópias salvas.");
                }
                break;

            case "saves.export":
                var outDir = host.PickFolder("Escolher onde guardar o save");
                if (outDir != null)
                {
                    var smExp = new SaveManager(install.SaveUserDir, projectRoot);
                    smExp.ExportActiveToFolder(outDir);
                    Toast("Save exportado.");
                }
                break;

            case "mods.list":
                PushMods();
                break;

            case "mods.activate":
                if (unburgerRunning)
                    throw new InvalidOperationException("Espere a operação atual terminar.");
                if (playing || GameRunner.IsGameRunning())
                    throw new InvalidOperationException("Feche o jogo primeiro.");
                var packId = (string?)m["id"] ?? "";
                new ModManager(install).SetActiveResourcePack(packId);
                PushMods();
                PushIni();
                PushSaves();
                Toast(string.IsNullOrEmpty(packId) ? "Pacote trocado." : "Pacote trocado.");
                break;

            case "mods.install.pickZip":
                if (unburgerRunning)
                    throw new InvalidOperationException("Espere a operação atual terminar.");
                if (playing || GameRunner.IsGameRunning())
                    throw new InvalidOperationException("Feche o jogo primeiro.");
                var zip = host.PickFile("Escolher mod", "ZIP (*.zip)", "*.zip");
                if (zip != null)
                {
                    var installed = new ModManager(install).InstallDroppedPack(zip);
                    PushMods();
                    PushIni();
                    PushSaves();
                    Toast("Mod instalado.");
                }
                break;

            case "mods.unburger.download":
                HandleUnburgerDownload();
                break;

            case "mods.unburger.cancel":
                HandleUnburgerCancel();
                break;

            case "mods.unburger.openRepo":
                Process.Start(new ProcessStartInfo(UnburgerDownloader.OfficialRepoUrl) { UseShellExecute = true });
                break;

            case "settings.save":
                SaveSettings(m);
                break;

            case "settings.resetRecommended":
                ResetRecommendedSettings();
                break;

            case "shaders.rebuild":
                RebuildShaderCache();
                break;

            case "shaders.buildCatalog":
                HandleShaderCatalogBuild();
                break;

            case "shaders.cancelBuild":
                HandleShaderCatalogCancel();
                break;

            case "dlss.download":
                HandleDlssDownload();
                break;

            case "dlss.cancel":
                HandleDlssCancel();
                break;

            case "dlss.pickLocal":
                HandleDlssPickLocal();
                break;

            case "steam.list":
                PushSteam();
                break;

            case "steam.add":
                HandleSteamAdd((string?)m["userId"] ?? "", (bool?)m["launchViaLauncher"] ?? true);
                break;

            case "steam.remove":
                HandleSteamRemove((string?)m["userId"] ?? "");
                break;

            case "shortcut.desktop":
                var exe = Environment.ProcessPath ?? Path.Combine(projectRoot, PlatformFiles.Launcher);
                var ico = install.VisualKitDir != null
                    ? Path.Combine(install.VisualKitDir, "01_atalhos", "xc2_pc_cristal.ico")
                    : artwork.EnsureCrystalIcon();
                var lnk = SteamIntegration.CreateDesktopShortcut(exe, ico);
                Toast("Atalho criado.");
                break;

            case "system.logs":
                PushLogs();
                break;

            case "system.switchInstall":
                var targetDir = (string?)m["path"] ?? "";
                SwitchInstallDir(targetDir);
                break;

            case "system.pickInstall":
                var customDir = host.PickFolder("Escolher a pasta do jogo");
                if (customDir != null) SwitchInstallDir(customDir);
                break;

            case "open.folder":
                OpenFolder((string?)m["what"] ?? "install");
                break;

            case "setup.pickNup":
                HandleSetupPickNup();
                break;

            case "setup.inspect":
                HandleSetupInspect((string?)m["nupPath"] ?? "", (string?)m["targetDir"]);
                break;

            case "setup.start":
                HandleSetupStart(
                    (string?)m["nupPath"] ?? "",
                    (string?)m["targetDir"],
                    (bool?)m["forceRecompileAot"] ?? false
                );
                break;

            case "setup.cancel":
                HandleSetupCancel();
                break;

            case "aot.recompile":
                HandleAotRecompile();
                break;

            case "update.check":
                _ = Task.Run(() => RunUpdateCheckAsync(manual: true));
                break;

            case "update.apply":
                HandleUpdateApply();
                break;

            case "update.cancel":
                HandleUpdateCancel();
                break;

            case "update.openReleases":
                Process.Start(new ProcessStartInfo(lastUpdateCheck?.ReleaseUrl ?? LauncherUpdater.ReleasesPageUrl())
                {
                    UseShellExecute = true
                });
                break;

            case "language.set":
                config.Language = Lang.Normalize((string?)m["id"]);
                config.Save();
                Lang.Use(config.Language);
                host.Post(JsonSerializer.Serialize(Lang.Message(), JsonOpts));
                PushState("config", config);
                PushSaves();
                break;

            case "onboarding.complete":
                // The first time, the game's texts start in the person's language too; Portuguese comes as a pack
                if (!config.OnboardingCompleted && !File.Exists(Path.Combine(install.SaveUserDir, "bf2savefile.sav")) &&
                    Lang.GameLanguage(Lang.Current) is { } gameLanguage)
                {
                    var first = IniSettings.Load(install.IniPath);
                    first.Set("Display", "language", gameLanguage);
                    first.SaveAtomic();
                    PushIni();
                }
                config.OnboardingCompleted = true;
                if (install.IsReadyToPlay) GameRunner.SyncPresetToIni(install, config, hardware);
                config.OnboardingVersion = 1;
                config.Save();
                PushState("config", config);
                break;
        }
    }

    void LaunchGame(bool prepared = false)
    {
        if (!prepared && PreparingTitle is { } doing)
        {
            if (doing != "xc2") throw new InvalidOperationException("Espere a operação atual terminar.");
            Prepare("xc2", play: true);
            return;
        }
        if(Host.ILauncherHost.PreviewMode && !string.Equals(Environment.GetEnvironmentVariable("XC3_LAUNCHER_QA"), install.InstallDir.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) // a test, and only of the copy it names
            throw new InvalidOperationException("Indisponível na prévia.");
        lock (libraryLock)
        {
            if (external is { HasExited:false } || trilogy?.Inspect(Trilogy.Third).Running == true || trilogy?.Inspect(Trilogy.First).Running == true)
                throw new InvalidOperationException("Feche o outro jogo primeiro.");
        }
        if (updateApplying)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (!install.IsReadyToPlay)
            throw new InvalidOperationException("Falta uma parte do jogo. Veja Configurações › Sistema.");

        try
        {
            var (synced, _) = SyncBundledRuntime(install.InstallDir);
            if (synced > 0)
                install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: false);
        }
        catch (Exception ex) { LauncherLog.Write($"runtime-sync pre-launch warning: {ex.Message}"); }

        GameRunner.SyncPresetToIni(install, config, hardware);
        if (!prepared && Prepare("xc2", play: true)) return;
        var plan = GameRunner.BuildPlan(install, config, hardware);
        activeLaunchProfile = plan.ProfileSummary;
        playingSince = DateTime.Now;
        runner.Launch(plan);
        playing = true;
        host.Quiet(true);

        PushIni();
        PushState("playing", new
        {
            running = true,
            profile = activeLaunchProfile,
            startedAt = playingSince.ToString("HH:mm:ss"),
            args = plan.Arguments
        });
        Send(new JsonObject { ["t"] = "go", ["s"] = "playing" });

        if (config.CloseAfterLaunch)
            host.Close();
        else if (config.MinimizeOnLaunch)
            host.Minimize();
    }

    void OnGameExited(int exitCode, TimeSpan elapsed)
    {
        playing = false;
        host.Quiet(false);
        if (AdoptGameChanges())
        {
            PushState("config", config);
            PushState("launchPlan", GameRunner.BuildPlan(install, config, hardware));
        }
        PushState("playing", new { running = false, profile = activeLaunchProfile, lastExitCode = exitCode });
        PushIni();
        PushSaves();
        PushLogs();
        Send(new JsonObject { ["t"] = "go", ["s"] = "home" });
        if (LeaveAfterGame()) return;
        host.Activate();
        if (exitCode == 0)
            Toast($"Você jogou por {(int)elapsed.TotalHours}h{elapsed.Minutes:00}.");
        else
            Toast($"O jogo fechou com um erro ({exitCode}). O registro está em Configurações › Sistema.", isError: true);
    }

    void SaveSettings(JsonNode m)
    {
        var oldPreset = config.Preset;
        var oldCustomFps = config.CustomXc2Fps;

        if (m["launcher"] is JsonObject lObj)
        {
            if (lObj["preset"] != null) config.Preset = LaunchPresets.Find(lObj["preset"]!.ToString()).Id;
            if (lObj["customXc2Fps"] != null && int.TryParse(lObj["customXc2Fps"]!.ToString(), out var fps))
                config.CustomXc2Fps = fps == 0 ? 0 : Math.Clamp(fps, 30, 240);
            if (lObj["xc2Distance"] != null && LauncherConfig.Xc2Distances.Contains(lObj["xc2Distance"]!.ToString()))
                config.Xc2Distance = lObj["xc2Distance"]!.ToString();
            if (lObj["minimizeOnLaunch"] != null)
                config.MinimizeOnLaunch = (bool?)lObj["minimizeOnLaunch"] ?? false;
            if (lObj["closeAfterLaunch"] != null)
                config.CloseAfterLaunch = (bool?)lObj["closeAfterLaunch"] ?? false;
            if (lObj["autoCheckUpdates"] != null)
                config.AutoCheckUpdates = (bool?)lObj["autoCheckUpdates"] ?? true;
            if (lObj["accentTheme"] != null)
                config.AccentTheme = lObj["accentTheme"]!.ToString();
            if (lObj["soundLevel"] != null)
                config.SoundLevel = lObj["soundLevel"]!.ToString();
            if (lObj["musicEnabled"] != null)
                config.MusicEnabled = (bool?)lObj["musicEnabled"] ?? true;
            if (lObj["musicTrack"] != null)
                config.MusicTrack = lObj["musicTrack"]!.ToString();
            config.Save();
        }

        // One of the things a preset decides, changed by hand: from here on it is the person's own set. It would be undone
        // the next time the game opens otherwise.
        if (config.Preset != "custom" && config.Preset == oldPreset &&
            (config.CustomXc2Fps != oldCustomFps || m["ini"] is JsonObject own && (own.ContainsKey("Graphics.upscale") || own.ContainsKey("Graphics.resolution"))))
        {
            var from = LaunchPresets.Find(config.Preset);
            if (config.CustomXc2Fps == oldCustomFps && from.TargetFps > 0) config.CustomXc2Fps = from.TargetFps;
            config.Preset = "custom";
            config.Save();
        }

        var ini = IniSettings.Load(install.IniPath);
        if (m["ini"] is JsonObject iniObj)
        {
            foreach (var kv in iniObj)
            {
                var dot = kv.Key.IndexOf('.');
                if (dot <= 0) continue;
                var sec = kv.Key[..dot];
                var key = kv.Key[(dot + 1)..];
                var val = kv.Value?.ToString() ?? "";
                ini.Set(sec, key, val);
            }
        }

        // Sync preset or FPS changes directly into xenoblade2.ini so they apply live without restarting.
        if (config.Preset != oldPreset && config.Preset != "custom")
        {
            var preset = LaunchPresets.Find(config.Preset);
            int fps = preset.TargetFps > 0 ? preset.TargetFps : 60;
            config.CustomXc2Fps = fps;
            config.Save();
            GameRunner.ApplyPresetToIni(ini, install, config, hardware, oldPreset);
        }
        else if (config.Preset == "custom" || config.CustomXc2Fps != oldCustomFps)
        {
            int fps = config.CustomXc2Fps;
            ini.Set("Performance", "fps_limit", fps == 0 ? "0" : fps.ToString());
            ini.Set("Debug", "vi_refresh", (fps == 0 ? 240 : fps > 60 ? fps : 60).ToString());
        }
        ini.SaveAtomic();

        PushState("config", config);
        PushIni();
        PushState("launchPlan", GameRunner.BuildPlan(install, config, hardware));
    }

    void ResetRecommendedSettings()
    {
        var ini = IniSettings.Load(install.IniPath);
        ini.Set("Display", "docked", "1");
        ini.Set("Display", "window_mode", "borderless");
        ini.Set("Display", "output_resolution", "desktop");
        ini.Set("Graphics", "vsync", "1");
        ini.Set("Graphics", "anisotropy", "16");
        ini.Set("Graphics", "cloud_quality", "0");
        ini.Set("Graphics", "shadows", "1");
        ini.Set("Graphics", "upscale_sharpness", "0.1");
        ini.Set("Graphics", "upscale_mip_bias", "auto");
        ini.Set("Graphics", "dlss_preset", "auto");
        ini.Set("Graphics", "tonemap", "native");
        ini.Set("Graphics", "bloom_mode", "native");
        ini.Set("Graphics", "contact_shadows", "1");
        ini.Set("Graphics", "env_shading", "0");
        ini.Set("Graphics", "shadow_soften", "0");
        ini.Set("Graphics", "gtao", "0");
        ini.Set("Graphics", "sun_shafts", "1");
        ini.Set("Graphics", "water_caustics", "0");
        ini.Set("Graphics", "ssgi", "0");
        ini.Set("Graphics", "ssr", "0");
        ini.Set("Performance", "show_fps", "0");
        ini.Set("Input", "amiibo", "0");
        ini.Set("Network", "discord_presence", "1");
        ini.SaveAtomic();

        config.Preset = GameRunner.RecommendPreset(hardware, install).RecommendedPresetId;
        config.CustomXc2Fps = LaunchPresets.Find(config.Preset).TargetFps is > 0 and var target ? target : 60;
        config.Save();
        GameRunner.SyncPresetToIni(install, config, hardware);

        PushState("config", config);
        PushIni();
        PushState("launchPlan", GameRunner.BuildPlan(install, config, hardware));
        Toast("Ajuste recomendado aplicado.");
    }

    void RebuildShaderCache()
    {
        if (GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        var stamp = Path.Combine(install.ShaderCacheDir, "vk_precompile.stamp");
        if (File.Exists(stamp)) File.Delete(stamp);
        install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: false);
        PushState("install", install);
        Toast("Os shaders serão preparados na próxima vez que o jogo abrir.");
    }

    void HandleDlssDownload()
    {
        if (dlssRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");

        dlssRunning = true;
        dlssCts?.Dispose();
        dlssCts = new CancellationTokenSource();
        var ct = dlssCts.Token;
        PushState("dlss", new { running = true });

        _ = Task.Run(async () =>
        {
            try
            {
                var res = await DlssDownloader.DownloadOfficialAsync(install.InstallDir, prog =>
                {
                    Send(new JsonObject
                    {
                        ["t"] = "dlssProgress",
                        ["stage"] = prog.Stage,
                        ["percent"] = Math.Round(prog.Percent, 1),
                        ["detail"] = prog.Detail,
                        ["isDone"] = prog.IsDone,
                        ["isError"] = prog.IsError
                    });
                }, ct);

                dlssRunning = false;
                install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: false);
                if (install.HasDlss && hardware.IsNvidiaRtx && (install.IsReadyToPlay || File.Exists(install.IniPath)))
                    GameRunner.SyncPresetToIni(install, config, hardware);
                PushFullState(includeHashes: false);
                Toast("DLSS instalado.", "decide");
            }
            catch (OperationCanceledException)
            {
                dlssRunning = false;
                Send(new JsonObject
                {
                    ["t"] = "dlssProgress",
                    ["stage"] = "Cancelado",
                    ["percent"] = 0,
                    ["detail"] = "Cancelado.",
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("dlss", new { running = false });
                Toast("Cancelado.", isError: true);
            }
            catch (Exception ex)
            {
                dlssRunning = false;
                LauncherLog.Write($"dlss download failed: {ex.Message}");
                Send(new JsonObject
                {
                    ["t"] = "dlssProgress",
                    ["stage"] = "Erro",
                    ["percent"] = 0,
                    ["detail"] = ex.Message,
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("dlss", new { running = false });
                Toast($"Erro ao baixar DLSS: {ex.Message}", isError: true);
            }
        });
    }

    void HandleDlssCancel()
    {
        if (dlssRunning && dlssCts != null && !dlssCts.IsCancellationRequested)
        {
            dlssCts.Cancel();
            Toast("Cancelando…");
        }
    }

    void HandleUnburgerDownload()
    {
        if (unburgerRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (!install.HasRomfs)
            throw new InvalidOperationException("Instale o jogo primeiro.");

        unburgerRunning = true;
        unburgerCts?.Dispose();
        unburgerCts = new CancellationTokenSource();
        var ct = unburgerCts.Token;
        PushState("unburger", new { running = true });

        _ = Task.Run(async () =>
        {
            try
            {
                var res = await UnburgerDownloader.DownloadAndInstallLatestAsync(install, prog =>
                {
                    Send(new JsonObject
                    {
                        ["t"] = "unburgerProgress",
                        ["stage"] = prog.Stage,
                        ["percent"] = Math.Round(prog.Percent, 1),
                        ["detail"] = prog.Detail,
                        ["isDone"] = prog.IsDone,
                        ["isError"] = prog.IsError
                    });
                }, ct);

                unburgerRunning = false;
                bool wasActive = IniSettings.Load(install.IniPath)
                    .Get("Display", "resource_pack", "")
                    .Equals(res.PackId, StringComparison.OrdinalIgnoreCase);

                PushState("unburger", new { running = false });
                PushMods();
                PushIni();
                PushSaves();
                Toast(wasActive
                    ? "Unburger atualizado."
                    : "Unburger instalado. Ative na lista ao lado.", "decide");
            }
            catch (OperationCanceledException)
            {
                unburgerRunning = false;
                Send(new JsonObject
                {
                    ["t"] = "unburgerProgress",
                    ["stage"] = "Cancelado",
                    ["percent"] = 0,
                    ["detail"] = "Cancelado.",
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("unburger", new { running = false });
                Toast("Cancelado.", isError: true);
            }
            catch (Exception ex)
            {
                unburgerRunning = false;
                LauncherLog.Write($"unburger download failed: {ex.Message}");
                Send(new JsonObject
                {
                    ["t"] = "unburgerProgress",
                    ["stage"] = "Erro",
                    ["percent"] = 0,
                    ["detail"] = ex.Message,
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("unburger", new { running = false });
                Toast($"Erro ao instalar Unburger: {ex.Message}", isError: true);
            }
        });
    }

    void HandleUnburgerCancel()
    {
        if (unburgerRunning && unburgerCts != null && !unburgerCts.IsCancellationRequested)
        {
            unburgerCts.Cancel();
            Toast("Cancelando…");
        }
    }

    void HandleDlssPickLocal()
    {
        if (dlssRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");

        var picked = host.PickFile($"Escolher {PlatformFiles.DlssLibrary}", "NVIDIA DLSS", PlatformFiles.IsLinux ? "*" : "nvngx_dlss*.dll");
        if (picked == null) return;

        var res = DlssDownloader.InstallFromLocalFile(picked, install.InstallDir);
        install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: false);
        if (install.HasDlss && hardware.IsNvidiaRtx && (install.IsReadyToPlay || File.Exists(install.IniPath)))
            GameRunner.SyncPresetToIni(install, config, hardware);
        PushFullState(includeHashes: false);
        Toast("DLSS instalado.", "decide");
    }

    void HandleShaderCatalogBuild()
    {
        if (shaderRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (!install.HasRomfs)
            throw new InvalidOperationException("Instale o jogo primeiro.");

        shaderRunning = true;
        shaderCts?.Dispose();
        shaderCts = new CancellationTokenSource();
        var ct = shaderCts.Token;
        PushState("shaderBuild", new { running = true });

        string dataDir = Path.Combine(install.InstallDir, "xenoblade2_data");
        string outPath = Path.Combine(install.ShaderCacheDir, "xc2_shaders.snxs");

        _ = Task.Run(async () =>
        {
            try
            {
                var res = await ShaderCatalogBuilder.BuildAsync(dataDir, outPath, prog =>
                {
                    Send(new JsonObject
                    {
                        ["t"] = "shaderProgress",
                        ["stage"] = prog.Stage,
                        ["stageIndex"] = prog.StageIndex,
                        ["stageCount"] = prog.StageCount,
                        ["percent"] = Math.Round(prog.Percent, 1),
                        ["shadersFound"] = prog.ShadersFound,
                        ["detail"] = prog.Detail,
                        ["isDone"] = prog.IsDone,
                        ["isError"] = prog.IsError
                    });
                }, ct);

                shaderRunning = false;
                install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: false);
                PushFullState(includeHashes: false);
                Toast("Shaders prontos para a próxima vez que o jogo abrir.", "decide");
            }
            catch (OperationCanceledException)
            {
                shaderRunning = false;
                Send(new JsonObject
                {
                    ["t"] = "shaderProgress",
                    ["stage"] = "Cancelado",
                    ["stageIndex"] = 0,
                    ["stageCount"] = 4,
                    ["percent"] = 0,
                    ["shadersFound"] = 0,
                    ["detail"] = "Cancelado.",
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("shaderBuild", new { running = false });
                Toast("Cancelado.", isError: true);
            }
            catch (Exception ex)
            {
                shaderRunning = false;
                LauncherLog.Write($"shader catalog build failed: {ex.Message}");
                Send(new JsonObject
                {
                    ["t"] = "shaderProgress",
                    ["stage"] = "Erro",
                    ["stageIndex"] = 0,
                    ["stageCount"] = 4,
                    ["percent"] = 0,
                    ["shadersFound"] = 0,
                    ["detail"] = ex.Message,
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("shaderBuild", new { running = false });
                Toast(ex.Message, isError: true);
            }
        });
    }

    void HandleShaderCatalogCancel()
    {
        if (shaderRunning && shaderCts != null && !shaderCts.IsCancellationRequested)
        {
            shaderCts.Cancel();
            Toast("Cancelando…");
        }
    }

    void HandleSteamAdd(string userId, bool launchViaLauncher)
    {
        var accounts = SteamIntegration.DiscoverAccounts();
        var acc = accounts.FirstOrDefault(a => a.UserId == userId) ?? accounts.FirstOrDefault();
        if (acc == null)
            throw new InvalidOperationException("Nenhuma conta Steam local encontrada neste PC.");

        string targetExe = launchViaLauncher
            ? (Environment.ProcessPath ?? Path.Combine(projectRoot, PlatformFiles.Launcher))
            : install.ExePath;
        string startDir = Path.GetDirectoryName(targetExe) ?? install.InstallDir;
        string? ico = install.VisualKitDir != null
            ? Path.Combine(install.VisualKitDir, "01_atalhos", "xc2_pc_cristal.ico")
            : artwork.EnsureCrystalIcon();
        string? artDir = install.VisualKitDir ?? artwork.EnsureSteamArtDir();
        string launchOpts = launchViaLauncher ? "--play xc2" : GameRunner.BuildPlan(install, config, hardware).Arguments;

        var (_, artCount) = SteamIntegration.AddOrUpdateShortcut(
            acc.ShortcutsPath, acc.GridDir, targetExe, startDir, PlatformFiles.IsLinux ? ico : install.ExePath, artDir, launchOpts);

        PushSteam();
        Toast("Adicionado à Steam.");
    }

    void HandleSteamRemove(string userId)
    {
        var accounts = SteamIntegration.DiscoverAccounts();
        var acc = accounts.FirstOrDefault(a => a.UserId == userId) ?? accounts.FirstOrDefault();
        if (acc == null) throw new InvalidOperationException("Conta Steam não encontrada.");

        bool removed = SteamIntegration.RemoveShortcut(acc.ShortcutsPath);
        PushSteam();
        Toast(removed ? "Removido da Steam." : "Removido da Steam.");
    }

    void SwitchInstallDir(string dir)
    {
        if (updateApplying)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (!File.Exists(Path.Combine(dir, PlatformFiles.Game)))
            throw new FileNotFoundException("Essa pasta não tem o jogo.", dir);

        config.InstallPath = dir;
        config.Save();
        try { SyncBundledRuntime(dir); }
        catch (Exception ex) { LauncherLog.Write($"runtime-sync switch warning: {ex.Message}"); }
        install = GameInstall.Inspect(dir, projectRoot, computeHashes: true);
        hardware = SystemProbe.Probe(install.InstallDir);
        CollectionGraphics.LightGpu = GpuTier.IsLight(hardware);
        audio = new GameAudio(install.RomfsDir, LauncherPaths.MediaCacheDir);
        artwork = new GameArtwork(install.RomfsDir, LauncherPaths.MediaCacheDir);
        BindContentProviders();
        audio.WarmupAsync(config.MusicTrack);
        artwork.WarmupAsync();

        PushFullState(includeHashes: true);
        Toast("Pasta trocada.");
    }

    void HandleDrop(string filePath, string context)
    {
        if (context == "one")
        {
            CollectionCommand(new JsonObject { ["action"] = "setupFile", ["id"] = Trilogy.First, ["path"] = filePath });
            return;
        }
        if (context == "three")
        {
            CollectionCommand(new JsonObject { ["action"] = filePath.EndsWith(".nup", StringComparison.OrdinalIgnoreCase) ? "setupFile" : "importSave", ["id"] = Trilogy.Third, ["path"] = filePath });
            return;
        }
        if (updateApplying)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (filePath.EndsWith(".nup", StringComparison.OrdinalIgnoreCase))
        {
            HandleSetupInspect(filePath, null);
            if (!string.Equals(context, "onboarding", StringComparison.OrdinalIgnoreCase))
                Send(new JsonObject { ["t"] = "go", ["s"] = "system" });
            return;
        }
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        bool looksLikeSave =
            filePath.EndsWith(".sav", StringComparison.OrdinalIgnoreCase) ||
            (Directory.Exists(filePath) && File.Exists(Path.Combine(filePath, "bf2savefile.sav")));

        if (looksLikeSave || context == "saves")
        {
            var imported = new SaveManager(install.SaveUserDir, projectRoot).RestoreFromFile(filePath);
            PushSaves();
            Toast("Save importado. O anterior ficou nas cópias salvas.");
            return;
        }

        if (unburgerRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        var pack = new ModManager(install).InstallDroppedPack(filePath);
        PushMods();
        PushIni();
        PushSaves();
        Toast("Mod instalado.");
    }

    void HandleSetupPickNup()
    {
        if (setupRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        var picked = host.PickFile("Selecionar pacote Xenoblade Chronicles 2 Switch 2 Edition (.nup)", "Pacote NUP (*.nup)", "*.nup");
        if (picked != null)
            HandleSetupInspect(picked, null);
    }

    void HandleSetupInspect(string nupPath, string? targetDir)
    {
        if (string.IsNullOrWhiteSpace(nupPath))
            throw new ArgumentException("Escolha um arquivo .nup.");
        string resolvedTarget = string.IsNullOrWhiteSpace(targetDir)
            ? Path.Combine(projectRoot, "games")
            : targetDir;
        var pre = setupPipeline.Inspect(nupPath, resolvedTarget, projectRoot);
        lastSetupPreflight = pre;
        PushState("setup", new
        {
            running = setupRunning,
            preflight = pre,
            statusName = setupPipeline.StatusName,
            isAvailable = setupPipeline.IsAvailable
        });
        Toast(pre.ReadyToRun
            ? $"Pacote validado: {pre.Nup.GameTitle} v{pre.Nup.DisplayVersion} ({pre.Nup.PackageCount} pacotes)."
            : (pre.BlockingReason ?? "O arquivo não pode ser instalado."),
            isError: !pre.ReadyToRun);
    }

    void HandleSetupStart(string nupPath, string? targetDir, bool forceRecompileAot)
    {
        if (setupRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (string.IsNullOrWhiteSpace(nupPath))
            throw new ArgumentException("Escolha um arquivo .nup.");

        string resolvedTarget = string.IsNullOrWhiteSpace(targetDir)
            ? Path.Combine(projectRoot, "games")
            : targetDir;

        setupRunning = true;
        setupCts?.Dispose();
        setupCts = new CancellationTokenSource();
        var ct = setupCts.Token;

        PushState("setup", new
        {
            running = true,
            preflight = lastSetupPreflight,
            statusName = setupPipeline.StatusName,
            isAvailable = setupPipeline.IsAvailable
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var req = new SetupRequest(nupPath, resolvedTarget, projectRoot, forceRecompileAot);
                var result = await setupPipeline.RunAsync(req, prog =>
                {
                    Send(new JsonObject
                    {
                        ["t"] = "setupProgress",
                        ["stage"] = prog.Stage,
                        ["stageIndex"] = prog.StageIndex,
                        ["stageCount"] = prog.StageCount,
                        ["percent"] = Math.Round(prog.Percent, 1),
                        ["detail"] = prog.Detail,
                        ["logLine"] = prog.LogLine,
                        ["isDone"] = prog.IsDone,
                        ["isError"] = prog.IsError
                    });
                }, ct);

                setupRunning = false;
                if (File.Exists(Path.Combine(resolvedTarget, PlatformFiles.Game)))
                {
                    config.InstallPath = resolvedTarget;
                    config.Save();
                    install = GameInstall.Inspect(resolvedTarget, projectRoot, computeHashes: true);
                    hardware = SystemProbe.Probe(install.InstallDir);
                    audio = new GameAudio(install.RomfsDir, LauncherPaths.MediaCacheDir);
                    artwork = new GameArtwork(install.RomfsDir, LauncherPaths.MediaCacheDir);
                    BindContentProviders();
                    audio.WarmupAsync(config.MusicTrack);
                    artwork.WarmupAsync();
                }
                else
                {
                    install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: true);
                }
                PushFullState(includeHashes: true);
                Toast(result.Summary);
            }
            catch (OperationCanceledException)
            {
                setupRunning = false;
                Send(new JsonObject
                {
                    ["t"] = "setupProgress",
                    ["stage"] = "Cancelado",
                    ["stageIndex"] = 0,
                    ["stageCount"] = 6,
                    ["percent"] = 0,
                    ["detail"] = "Cancelado.",
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("setup", new { running = false, preflight = lastSetupPreflight, statusName = setupPipeline.StatusName, isAvailable = setupPipeline.IsAvailable });
                Toast("Cancelado.", isError: true);
            }
            catch (Exception ex)
            {
                setupRunning = false;
                LauncherLog.Write($"setup failed: {ex.Message}");
                Send(new JsonObject
                {
                    ["t"] = "setupProgress",
                    ["stage"] = "Erro",
                    ["stageIndex"] = 0,
                    ["stageCount"] = 6,
                    ["percent"] = 0,
                    ["detail"] = ex.Message,
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("setup", new { running = false, preflight = lastSetupPreflight, statusName = setupPipeline.StatusName, isAvailable = setupPipeline.IsAvailable });
                Toast(ex.Message, isError: true);
            }
        });
    }

    void HandleSetupCancel()
    {
        if (setupRunning && setupCts != null && !setupCts.IsCancellationRequested)
        {
            setupCts.Cancel();
            Toast("Cancelando…");
        }
    }

    void HandleAotRecompile()
    {
        if (setupRunning)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (!install.HasExefsForAot)
            throw new InvalidOperationException("Falta uma parte do jogo. Instale de novo pelo arquivo .nup.");

        setupRunning = true;
        setupCts?.Dispose();
        setupCts = new CancellationTokenSource();
        var ct = setupCts.Token;

        PushState("setup", new
        {
            running = true,
            preflight = lastSetupPreflight,
            statusName = setupPipeline.StatusName,
            isAvailable = setupPipeline.IsAvailable
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await setupPipeline.RecompileAotOnlyAsync(install.InstallDir, projectRoot, prog =>
                {
                    Send(new JsonObject
                    {
                        ["t"] = "setupProgress",
                        ["stage"] = prog.Stage,
                        ["stageIndex"] = prog.StageIndex,
                        ["stageCount"] = prog.StageCount,
                        ["percent"] = Math.Round(prog.Percent, 1),
                        ["detail"] = prog.Detail,
                        ["logLine"] = prog.LogLine,
                        ["isDone"] = prog.IsDone,
                        ["isError"] = prog.IsError
                    });
                }, ct);

                setupRunning = false;
                install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: true);
                PushFullState(includeHashes: true);
                Toast(result.Summary, "decide");
            }
            catch (OperationCanceledException)
            {
                setupRunning = false;
                Send(new JsonObject
                {
                    ["t"] = "setupProgress",
                    ["stage"] = "Cancelado",
                    ["stageIndex"] = 0,
                    ["stageCount"] = 1,
                    ["percent"] = 0,
                    ["detail"] = "Cancelado.",
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("setup", new { running = false, preflight = lastSetupPreflight, statusName = setupPipeline.StatusName, isAvailable = setupPipeline.IsAvailable });
                Toast("Cancelado.", isError: true);
            }
            catch (Exception ex)
            {
                setupRunning = false;
                LauncherLog.Write($"aot recompile failed: {ex.Message}");
                Send(new JsonObject
                {
                    ["t"] = "setupProgress",
                    ["stage"] = "Erro",
                    ["stageIndex"] = 0,
                    ["stageCount"] = 1,
                    ["percent"] = 0,
                    ["detail"] = ex.Message,
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushState("setup", new { running = false, preflight = lastSetupPreflight, statusName = setupPipeline.StatusName, isAvailable = setupPipeline.IsAvailable });
                Toast($"Erro ao recompilar AOT: {ex.Message}", isError: true);
            }
        });
    }

    async Task RunUpdateCheckAsync(bool manual)
    {
        if (updateChecking || updateApplying) return;
        updateChecking = true;
        PushUpdaterState();

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var res = await LauncherUpdater.CheckForUpdatesAsync(cts.Token);
            lastUpdateCheck = res;
            updateChecking = false;
            PushUpdaterState();
            SendUpdate();

            if (res.HasUpdate)
            {
                LauncherLog.Write($"updater: new version available {res.LatestTag} (current v{res.CurrentVersion})");
                if (manual)
                    Toast($"Versão {res.LatestTag} disponível.", "decide");
            }
            else if (manual)
            {
                if (!string.IsNullOrWhiteSpace(res.Error))
                    Toast(res.Error, "error", isError: true);
                else
                    Toast("Você está na versão mais recente.", "cursor");
            }
        }
        catch (Exception ex)
        {
            updateChecking = false;
            LauncherLog.Write($"updater: check error: {ex.Message}");
            PushUpdaterState();
            if (manual)
                Toast(ex.Message, "error", isError: true);
        }
    }

    void HandleUpdateApply()
    {
        if (updateApplying)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (setupRunning || dlssRunning || shaderRunning || AnySetup || PreparingTitle != null || dlssThree != null)
            throw new InvalidOperationException("Espere a operação atual terminar.");
        if (external is { HasExited: false } || trilogy?.Inspect(Trilogy.Third).Running == true || trilogy?.Inspect(Trilogy.First).Running == true)
            throw new InvalidOperationException("Feche o jogo primeiro.");
        if (lastUpdateCheck == null || !lastUpdateCheck.HasUpdate)
            throw new InvalidOperationException("Nenhuma atualização.");

        var release = lastUpdateCheck;
        updateApplying = true;
        updateCts?.Dispose();
        updateCts = new CancellationTokenSource();
        var ct = updateCts.Token;
        PushUpdaterState();

        _ = Task.Run(async () =>
        {
            try
            {
                var res = await LauncherUpdater.DownloadAndApplyAsync(
                    release,
                    projectRoot,
                    install.InstallDir,
                    Environment.ProcessPath,
                    prog =>
                    {
                        SendUpdate(prog.Percent);
                        Send(new JsonObject
                        {
                            ["t"] = "updateProgress",
                            ["stage"] = prog.Stage,
                            ["percent"] = Math.Round(prog.Percent, 1),
                            ["detail"] = prog.Detail,
                            ["isDone"] = prog.IsDone,
                            ["isError"] = prog.IsError
                        });
                    },
                    ct);

                if (res.LauncherReplaced && !string.IsNullOrEmpty(res.NewLauncherPath))
                {
                    Toast("Atualizado. O launcher vai reiniciar.", "decide");
                    await Task.Delay(900);
                    var psi = new ProcessStartInfo
                    {
                        FileName = res.NewLauncherPath,
                        WorkingDirectory = Path.GetDirectoryName(res.NewLauncherPath) ?? projectRoot,
                        Arguments = $"--updated-from {Environment.ProcessId} --updated-version \"{res.TargetTag}\"",
                        UseShellExecute = false
                    };
                    Process.Start(psi);
                    host.Close();
                    return;
                }

                updateApplying = false;
                install = GameInstall.Inspect(install.InstallDir, projectRoot, computeHashes: true);
                lastUpdateCheck = lastUpdateCheck with { HasUpdate = false, CurrentVersion = release.LatestVersion };
                PushFullState(includeHashes: true);
                Toast(res.Summary, "decide");
            }
            catch (OperationCanceledException)
            {
                updateApplying = false;
                SendUpdate();
                Send(new JsonObject
                {
                    ["t"] = "updateProgress",
                    ["stage"] = "Cancelado",
                    ["percent"] = 0,
                    ["detail"] = "Cancelado.",
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushUpdaterState();
                Toast("Cancelado.", isError: true);
            }
            catch (Exception ex)
            {
                updateApplying = false;
                SendUpdate();
                LauncherLog.Write($"updater: apply failed: {ex.Message}");
                Send(new JsonObject
                {
                    ["t"] = "updateProgress",
                    ["stage"] = "Erro",
                    ["percent"] = 0,
                    ["detail"] = ex.Message,
                    ["isDone"] = true,
                    ["isError"] = true
                });
                PushUpdaterState();
                Toast($"Erro ao atualizar: {ex.Message}", "error", isError: true);
            }
        });
    }

    void HandleUpdateCancel()
    {
        if (updateApplying && updateCts != null && !updateCts.IsCancellationRequested)
        {
            updateCts.Cancel();
            Toast("Cancelando…");
        }
    }

    object BuildUpdaterPayload() => new
    {
        currentVersion = LauncherUpdater.CurrentVersion,
        checking = updateChecking,
        applying = updateApplying,
        repoUrl = LauncherUpdater.ReleasesPageUrl(),
        result = lastUpdateCheck
    };

    void PushUpdaterState() => PushState("updater", BuildUpdaterPayload());

    void OpenFolder(string what)
    {
        string target = what switch
        {
            "install" => install.InstallDir,
            "saves" => install.SaveUserDir,
            "backups" => LauncherPaths.SaveBackupsDir,
            "localization" => install.LocalizationDir,
            "user_mods" => Directory.Exists(Path.Combine(projectRoot, "work", "user_mods"))
                ? Path.Combine(projectRoot, "work", "user_mods")
                : Path.Combine(projectRoot, "mods"),
            "root" => projectRoot,
            "shaders" => install.ShaderCacheDir,
            "data" => LauncherPaths.DataDir,
            _ => install.InstallDir
        };
        Directory.CreateDirectory(target);
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    void OpenFileInShell(string path)
    {
        if (!File.Exists(path))
        {
            Toast("Esse arquivo ainda não existe.", "error", isError: true);
            return;
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    // ==================== State Push Helpers ====================

    bool IsJpNamesActive() =>
        new ModManager(install).IsJpNamesPack(
            IniSettings.Load(install.IniPath).Get("Display", "resource_pack", ""));

    void PushFullState(bool includeHashes)
    {
        var bgms = audio.ListBgmTracks();
        var saves = new SaveManager(install.SaveUserDir, projectRoot).Inspect(IsJpNamesActive());
        var mods = new ModManager(install).Inspect();
        var ini = IniSettings.Load(install.IniPath).ToFlatMap();
        var steam = SteamIntegration.DiscoverAccounts();
        var plan = GameRunner.BuildPlan(install, config, hardware);
        var recommendation = GameRunner.RecommendPreset(hardware, install);

        var payload = new
        {
            t = "state",
            config,
            install,
            hardware,
            recommendation,
            presets = LaunchPresets.All,
            launchPlan = plan,
            bgmTracks = bgms,
            saves,
            mods,
            ini,
            steam,
            setupPipeline = new { setupPipeline.StatusName, setupPipeline.IsAvailable },
            setup = new { running = setupRunning, preflight = lastSetupPreflight, statusName = setupPipeline.StatusName, isAvailable = setupPipeline.IsAvailable },
            dlss = new { running = dlssRunning },
            unburger = new { running = unburgerRunning },
            shaderBuild = new { running = shaderRunning },
            updater = BuildUpdaterPayload(),
            playing = new { running = playing, profile = activeLaunchProfile, startedAt = playingSince.ToString("HH:mm:ss") },
            logs = new
            {
                gameLog = GameRunner.ReadLogTail(install.LogPath, 90),
                fidelity = GameRunner.ReadLogTail(install.FidelityPath, 60),
                launcherLog = GameRunner.ReadLogTail(LauncherLog.LogPath, 60)
            }
        };
        host.Post(JsonSerializer.Serialize(payload, JsonOpts));
    }

    void PushSaves() => PushState("saves", new SaveManager(install.SaveUserDir, projectRoot).Inspect(IsJpNamesActive()));
    void PushMods() => PushState("mods", new ModManager(install).Inspect());
    void PushIni() => PushState("ini", IniSettings.Load(install.IniPath).ToFlatMap());
    void PushSteam() => PushState("steam", SteamIntegration.DiscoverAccounts());
    void PushLogs() => PushState("logs", new
    {
        gameLog = GameRunner.ReadLogTail(install.LogPath, 90),
        fidelity = GameRunner.ReadLogTail(install.FidelityPath, 60),
        launcherLog = GameRunner.ReadLogTail(LauncherLog.LogPath, 60)
    });

    void PushState(string key, object value)
    {
        var dict = new Dictionary<string, object> { ["t"] = "state", [key] = value };
        host.Post(JsonSerializer.Serialize(dict, JsonOpts));
    }

    void Send(JsonNode n) => host.Post(n.ToJsonString());

    void Toast(string text, string? sfx = null, bool isError = false)
    {
        var o = new JsonObject { ["t"] = "toast", ["text"] = text, ["error"] = isError };
        if (!string.IsNullOrEmpty(sfx)) o["sfx"] = sfx;
        Send(o);
    }
}
