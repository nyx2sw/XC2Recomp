using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XC2.Core;

public sealed record LaunchPlan(
    string ExePath,
    string WorkingDir,
    string Arguments,
    Dictionary<string, string> EnvVars,
    string ProfileSummary
);

public sealed record HardwareRecommendation(
    string RecommendedPresetId,
    string RecommendedPresetName,
    string UpscalerLabel,
    string TierLabel,
    string Reason,
    string? DiskWarning
);

public sealed class GameRunner
{
    Process? activeProc;
    readonly object gate = new();

    public event Action<int, TimeSpan>? Exited;

    public static HardwareRecommendation RecommendPreset(HardwareInfo hw, InstallStatus install)
    {
        bool rtxDlss = hw.IsNvidiaRtx && install.HasDlss;
        string upscalerLabel = rtxDlss
            ? "NVIDIA DLSS"
            : hw.GpuVendor.Equals("Intel", StringComparison.OrdinalIgnoreCase)
                ? "FSR 3.1 / XeSS"
                : "FSR 3.1";

        bool highRefresh = hw.MonitorRefreshHz >= 100;
        bool is4k = hw.ScreenWidth >= 3440 || hw.ScreenHeight >= 2160;
        bool is1440p = !is4k && (hw.ScreenWidth >= 2560 || hw.ScreenHeight >= 1440);
        string gpuShort = string.IsNullOrWhiteSpace(hw.GpuName)
            ? "sua placa de vídeo"
            : hw.GpuName.Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase).Trim();

        string presetId;
        string tierLabel;
        string reason;

        bool strong = GpuTier.IsStrong(hw);
        var linuxRadeonPreset = FindLinuxRadeonPreset(hw);
        if (linuxRadeonPreset is { } radeon && !GpuTier.IsLight(hw))
        {
            presetId = radeon.Id;
            tierLabel = "Equilibrado / 60 FPS";
            reason = $"Para a {gpuShort} no Linux, o jogo fica em 60 FPS.";
        }
        else if (GpuTier.IsLight(hw))
        {
            presetId = "60_1080_qual";
            tierLabel = "Placa simples";
            reason = $"A {gpuShort} é uma placa simples: o jogo desenha em 720p e aumenta para 1080p.";
        }
        else if (hw.GpuVramGb > 0 && hw.GpuVramGb <= 6.5)
        {
            presetId = "60_1080_dlaa";
            tierLabel = "Placa de entrada";
            reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
        }
        else if (strong && hw.GpuVramGb >= 11.0)
        {
            tierLabel = "Placa forte";
            if (is4k)
            {
                presetId = highRefresh ? "120_4k_dlss_qual" : "60_4k_dlaa";
                reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
            }
            else if (is1440p)
            {
                presetId = highRefresh ? "120_1440_dlaa" : "60_1440_dlaa";
                reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
            }
            else
            {
                presetId = highRefresh ? "120_1080_dlaa" : "60_1080_dlaa";
                reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
            }
        }
        else
        {
            tierLabel = "Placa intermediária";
            if (is4k || is1440p)
            {
                presetId = "60_1440_dlaa";
                reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
            }
            else if (highRefresh)
            {
                presetId = "120_1080_dlaa";
                reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
            }
            else
            {
                presetId = "60_1080_dlaa";
                reason = $"Escolhido para a sua {gpuShort} e o seu monitor de {hw.ScreenWidth}×{hw.ScreenHeight} a {hw.MonitorRefreshHz} Hz.";
            }
        }

        string? diskWarn = null;
        if (!hw.DiskBudgetOk)
        {
            diskWarn = $"Pouco espaço livre em {hw.InstallDriveLetter} ({hw.FreeInstallDriveGb:0} GB). Deixe pelo menos 15 GB.";
        }

        var preset = LaunchPresets.Find(presetId);
        string presetName = linuxRadeonPreset is null ? preset.Name : preset.Name
            .Replace("DLSS 4.5", "FSR 3.1", StringComparison.Ordinal)
            .Replace("DLAA", "FSR 3.1 AA", StringComparison.Ordinal);
        return new HardwareRecommendation(
            RecommendedPresetId: preset.Id,
            RecommendedPresetName: presetName,
            UpscalerLabel: upscalerLabel,
            TierLabel: tierLabel,
            Reason: reason,
            DiskWarning: diskWarn
        );
    }

    internal static LaunchPreset? FindLinuxRadeonPreset(HardwareInfo hw)
    {
        if (!PlatformFiles.IsLinux || !hw.GpuVendor.Equals("AMD", StringComparison.OrdinalIgnoreCase))
            return null;
        bool use1440p = (hw.ScreenWidth >= 2560 || hw.ScreenHeight >= 1440)
            && (hw.GpuVramGb <= 0 || hw.GpuVramGb > 6.5);
        return LaunchPresets.Find(use1440p ? "60_1440_dlss_qual" : "60_1080_dlaa");
    }

    public static bool IsGameRunning()
    {
        try { return Process.GetProcessesByName("xenoblade2").Length > 0; }
        catch { return false; }
    }

    public static string ResolveUpscale(string upscale, InstallStatus install, HardwareInfo hw)
    {
        if (upscale.StartsWith("dlss", StringComparison.OrdinalIgnoreCase) && (!install.HasDlss || !hw.IsNvidiaRtx))
            return upscale.Replace("dlss", "fsr3", StringComparison.OrdinalIgnoreCase);
        if (Fsr4Files.Picked(upscale) && !Fsr4Files.Card) return upscale.Replace("fsr4", "fsr3", StringComparison.Ordinal);
        return upscale;
    }

    public static void ApplyPresetToIni(
        IniSettings ini,
        InstallStatus install,
        LauncherConfig config,
        HardwareInfo hw,
        string? previousPresetId = null)
    {
        var preset = LaunchPresets.Find(config.Preset);
        if (preset.Id == "custom")
        {
            int fps = config.CustomXc2Fps;
            if (fps == 0)
            {
                ini.Set("Performance", "fps_limit", "0");
                ini.Set("Debug", "vi_refresh", "240");
            }
            else
            {
                int clamped = Math.Clamp(fps, 30, 240);
                ini.Set("Performance", "fps_limit", clamped.ToString());
                ini.Set("Debug", "vi_refresh", (clamped > 60 ? clamped : 60).ToString());
            }
        }
        else if (preset.Id == "original")
        {
            // Authentic Nintendo Switch 2 Edition 3.0.1 console settings:
            // docked 1x native scale, game's own unpinned NVN2 DLSS/DRS, 60 FPS gameplay / 30 FPS cutscenes,
            // and default console filtering/cloud/pass settings without PC overrides.
            ini.Set("Display", "docked", "1");
            ini.Set("Graphics", "resolution", "1");
            ini.Set("Graphics", "upscale", "auto");
            ini.Set("Graphics", "dlss_preset", "auto");
            ini.Set("Graphics", "upscale_mip_bias", "0");
            ini.Set("Graphics", "anisotropy", "0");
            ini.Set("Graphics", "cloud_quality", "0");
            ini.Set("Graphics", "image_follow", "0");
            ini.Set("Graphics", "shadows", "1");
            ini.Set("Graphics", "vsync", "1");
            ini.Set("Graphics", "tonemap", "native");
            ini.Set("Graphics", "bloom_mode", "native");
            ini.Set("Graphics", "contact_shadows", "0");
            ini.Set("Graphics", "env_shading", "0");
            ini.Set("Graphics", "gtao", "0");
            ini.Set("Graphics", "sun_shafts", "0");
            ini.Set("Graphics", "water_caustics", "0");
            ini.Set("Graphics", "ssgi", "0");
            ini.Set("Graphics", "ssr", "0");
            ini.Set("Performance", "fps_limit", "game");
            ini.Set("Debug", "vi_refresh", "60");
        }
        else
        {
            string upscale = ResolveUpscale(preset.Upscale, install, hw);
            ini.Set("Graphics", "resolution", preset.ResolutionScale);
            ini.Set("Graphics", "upscale", upscale);
            if (string.Equals(previousPresetId, "original", StringComparison.OrdinalIgnoreCase) &&
                ini.Get("Graphics", "upscale_mip_bias", "auto") == "0")
            {
                ini.Set("Graphics", "upscale_mip_bias", "auto");
            }
            int fps = preset.TargetFps > 0 ? preset.TargetFps : 60;
            ini.Set("Performance", "fps_limit", fps.ToString());
            ini.Set("Debug", "vi_refresh", (fps > 60 ? fps : 60).ToString());
        }
    }

    /// <summary>Before the first guide is finished and until the person picks one, the preset is the one for this computer.</summary>
    public static bool StartFromRecommended(InstallStatus install, LauncherConfig config, HardwareInfo hw)
    {
        if (config.OnboardingCompleted || config.PresetChosen) return false;
        var preset = LaunchPresets.Find(RecommendPreset(hw, install).RecommendedPresetId);
        if (preset.Id == config.Preset) return false;
        config.Preset = preset.Id;
        if (preset.TargetFps > 0) config.CustomXc2Fps = preset.TargetFps;
        return true;
    }

    /// <summary>
    /// What was changed in the game's own menu wins over the preset: the launcher would write the preset back the next
    /// time it opens the game. True when the person's set took its place. DLSS and FSR of the same kind count as equal,
    /// as the preset itself picks between them by the card.
    /// </summary>
    public static bool AdoptGameChanges(InstallStatus install, LauncherConfig config, HardwareInfo hw)
    {
        var preset = LaunchPresets.Find(config.Preset);
        if (preset.Id == "original" || !File.Exists(install.IniPath)) return false;
        var ini = IniSettings.Load(install.IniPath);
        string size = ini.Get("Graphics", "resolution", ""), up = ini.Get("Graphics", "upscale", ""), limit = ini.Get("Performance", "fps_limit", "");
        if (size == "" || up == "" || limit == "") return false; // never written by a preset
        int own = int.TryParse(limit, out int fps) ? fps == 0 ? 0 : Math.Clamp(fps, 30, 240) : 60;
        if (preset.Id == "custom")
        {
            if (own == config.CustomXc2Fps) return false;
            config.CustomXc2Fps = own;
            return true;
        }
        static string Kind(string s) => s.Replace("dlss", "fsr3", StringComparison.OrdinalIgnoreCase);
        bool same = size == preset.ResolutionScale && Kind(up) == Kind(preset.Upscale) && limit == preset.TargetFps.ToString();
        if (same) return false;
        config.Preset = "custom";
        config.CustomXc2Fps = own;
        return true;
    }

    public static void SyncPresetToIni(
        InstallStatus install,
        LauncherConfig config,
        HardwareInfo hw,
        string? previousPresetId = null)
    {
        var ini = IniSettings.Load(install.IniPath);
        ApplyPresetToIni(ini, install, config, hw, previousPresetId);
        ini.SaveAtomic();
    }

    // One private history per install. A relative path avoids encoding the
    // full Windows profile path again in the native filesystem hooks.
    public static bool PrepareSaveHistory(ProcessStartInfo psi)
    {
        const string key = "SNX_XC2_HISTORY";
        const string folder = "save-history";
        psi.Environment.Remove(key);
        if (!Path.IsPathFullyQualified(psi.WorkingDirectory)) return false;
        try
        {
            var path = Path.Combine(psi.WorkingDirectory, folder);
            var dir = new DirectoryInfo(path);
            if (dir.LinkTarget != null) return false;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
            else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            dir.Refresh();
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            psi.Environment[key] = folder;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The file of a reach, or null for the game's own (also when the file isn't there).</summary>
    public static string? DistancePack(string installDir, string? level)
    {
        if (level is not ("long" or "max")) return null;
        string file = Path.Combine(installDir, $"mae-distance-xc2-{level}.bin");
        return File.Exists(file) ? file : null;
    }

    public static LaunchPlan BuildPlan(InstallStatus install, LauncherConfig config, HardwareInfo hw)
    {
        var preset = LaunchPresets.Find(config.Preset);
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string summary;

        if (preset.Id == "custom")
        {
            int fps = config.CustomXc2Fps;
            var ini = IniSettings.Load(install.IniPath);
            var up = ini.Get("Graphics", "upscale", "dlss_native");
            var res = ini.Get("Graphics", "resolution", "1");
            // As the presets of the same size: the game's 4K screens stay at 4K instead of growing with the scene
            if (double.TryParse(res, System.Globalization.CultureInfo.InvariantCulture, out var scale) && scale >= 2.5)
                env["SNX_VK_NATIVE_SIZES"] = "3840x2160,3072x1728";
            string fpsTag = fps == 0 ? " · Sem limite" : fps > 0 ? $" · {fps} FPS" : "";
            string size = res switch { "1" => "576p", "1.25" => "720p", "1.3333" => "768p", "1.6667" => "960p", "1.875" => "1080p", "2" => "1152p",
                "2.5" => "1440p", "3.75" => "4K", _ => res + "×" };
            string how = up switch { "dlss_native" => " DLAA", "off" => "", "auto" => "", _ when up.StartsWith("dlss") => " DLSS", _ when Fsr4Files.Picked(up) => " FSR 4", _ when up.StartsWith("fsr") => " FSR 3.1", _ => "" };
            summary = $"Personalizado · {size}{how}{fpsTag}";
        }
        else if (preset.Id == "original")
        {
            summary = preset.ShortTag;
        }
        else
        {
            if (preset.Selective4kScale)
            {
                env["SNX_VK_EFFECT_SCALE_SIZES"] = "1024x576:2,512x288:2";
                env["SNX_VK_NATIVE_SIZES"] = "3840x2160,3072x1728";
            }
            else if (preset.ResolutionScale is "2.5" or "3.75")
            {
                // Keep 3840x2160 and 3072x1728 UI/present targets at crisp native size instead of 5K/8K
                env["SNX_VK_NATIVE_SIZES"] = "3840x2160,3072x1728";
            }
            summary = preset.Name;
        }

        // The game reads its maps through this pack. Not part of the .ini: it is read once, when the game opens.
        if (preset.Id != "original" && DistancePack(install.InstallDir, config.Xc2Distance == "auto" ? GpuTier.IsStrong(hw) ? "long" : "original" : config.Xc2Distance) is { } pack)
            env["SNX_XC2_DISTANCE"] = pack;

        // Visual & FPS settings are persisted to xenoblade2.ini (SyncPresetToIni) instead of CLI/env
        // overrides so every graphic/display/FPS setting can be hot-reloaded live in-game without restarting.
        return new LaunchPlan(
            ExePath: install.ExePath,
            WorkingDir: install.InstallDir,
            Arguments: "",
            EnvVars: env,
            ProfileSummary: summary
        );
    }

    public int Launch(LaunchPlan plan)
    {
        CpuCheck.Require();
        if (IsGameRunning())
            throw new InvalidOperationException("Xenoblade Chronicles 2 já está em execução.");
        if (!File.Exists(plan.ExePath))
            throw new FileNotFoundException("Executável xenoblade2.exe não encontrado.", plan.ExePath);

        var psi = new ProcessStartInfo
        {
            FileName = plan.ExePath,
            WorkingDirectory = plan.WorkingDir,
            Arguments = plan.Arguments,
            UseShellExecute = false
        };
        psi.EnvironmentVariables.Remove("SNX_XC2_DISTANCE"); // only the choice made here
        foreach (var kv in plan.EnvVars)
            psi.EnvironmentVariables[kv.Key] = kv.Value;

        if (!PrepareSaveHistory(psi))
            LauncherLog.Write("history: directory unavailable, normal game saves remain enabled");
        var startedAt = DateTime.UtcNow;
        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Não foi possível iniciar xenoblade2.exe.");
        proc.EnableRaisingEvents = true;
        lock (gate) activeProc = proc;

        LauncherLog.Write($"run: started pid={proc.Id} args=\"{plan.Arguments}\" env=[{string.Join(", ", plan.EnvVars.Select(k => $"{k.Key}={k.Value}"))}]");

        proc.Exited += (_, _) =>
        {
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            var elapsed = DateTime.UtcNow - startedAt;
            LauncherLog.Write($"run: exited pid={proc.Id} code={code} elapsed={elapsed:hh\\:mm\\:ss}");
            lock (gate) { if (activeProc == proc) activeProc = null; }
            Exited?.Invoke(code, elapsed);
        };
        return proc.Id;
    }

    public bool BringGameToFront()
    {
        if (PlatformFiles.IsLinux) return LinuxDesktop.ActivateGame();
        try
        {
            var procs = Process.GetProcessesByName("xenoblade2");
            foreach (var p in procs)
            {
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);
                    SetForegroundWindow(p.MainWindowHandle);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public static string ReadLogTail(string path, int maxLines = 120)
    {
        if (!File.Exists(path)) return "(Arquivo ainda não gerado)";
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            var lines = new Queue<string>(maxLines + 1);
            while (sr.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > maxLines) lines.Dequeue();
            }
            return string.Join("\n", lines);
        }
        catch (Exception ex) { return $"(Erro ao ler log: {ex.Message})"; }
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
}
