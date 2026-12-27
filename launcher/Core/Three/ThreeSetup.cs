using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using XC3.Core;

namespace XC2.Core;

/// <summary>What the first page of the guide of Xenoblade 3 shows. Phase: pick | ready | run.</summary>
public sealed record ThreeSetupView(string Phase, string? File, string? Version, string Target, long? Free, long Need, bool Future,
    bool Resume, string? Reason, int Stage, double Percent, string? Detail);

/// <summary>
/// Installs Xenoblade 3 from the player's own .nup: checks it, extracts it (an interrupted one goes on from where it was), brings the
/// engine that comes with the launcher and has it make the game's code for this processor. Never writes over a complete installation.
/// </summary>
public sealed class ThreeSetup(string projectRoot, Func<string> graphicsLanguage, Func<string, Stream?>? inside = null)
{
    const long Output = 33L << 30, Reserve = 8L << 30; // the game extracted, and what is left free on the drive
    // Better with them, and the game opens without: DLSS, the farther scenery, the model of details
    static readonly string[] Extras =
        [PlatformFiles.DlssBridge, PlatformFiles.DlssLibrary, "libxess.dll", "mae-distance-long.bin", "mae-distance-max.bin", "mae-lod-xc3-300.txt"];

    /// <summary>Own: what only Xenoblade 3 uses. Program: the engine, the same one for both games, with its libraries beside it.</summary>
    sealed record Engines(string Own, string Program)
    {
        public string Shared => Path.GetDirectoryName(Program)!;
        public string[] Libraries => PlatformFiles.EngineLibraries(Shared);
        public string? Extra(string name) => new[] { Path.Combine(Own, name), Path.Combine(Shared, name) }.FirstOrDefault(File.Exists);
    }

    readonly object gate = new();
    CancellationTokenSource? work;
    string? nup, version, reason, detail, target;
    bool future, running;
    long need = Output + Reserve;
    int stage;
    double percent;

    public bool Running { get { lock (gate) return running; } }
    public string? FullFile { get { lock (gate) return nup; } }
    public string Target { get { lock (gate) return target ??= Suggest(); } }

    /// <summary>The engine of Xenoblade 3 that comes with the launcher.</summary>
    static readonly string[] Carried = ["mae-lod-xc3-300.txt", "pc_ui/" + PlatformFiles.Presence, "xc3-ptbr.bin", "xc3-ptbr-jp.bin", "xenoblade3.hints"]; // the hints last: they say the folder is whole

    /// <summary>Who came from an older launcher by its own update has the engine but not this folder: it is taken out of the launcher.</summary>
    public void Unpack()
    {
        string runtime = Path.Combine(projectRoot, "runtime"), own = Path.Combine(runtime, "xc3");
        if (inside == null || !File.Exists(Path.Combine(runtime, PlatformFiles.Game))) return;
        int taken = 0;
        try
        {
            foreach (var name in Carried)
            {
                using var from = inside(name);
                if (from == null) { if (name.EndsWith(".hints")) return; continue; } // a launcher built without it
                string to = Path.Combine(own, name);
                if (new FileInfo(to) is { Exists: true } there && there.Length == from.Length) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using (var file = File.Create(to + ".part")) from.CopyTo(file);
                File.Move(to + ".part", to, true);
                taken++;
            }
            if (taken > 0) LauncherLog.Write($"setup3: {taken} support files taken out of the launcher");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LauncherLog.Write("setup3 support: " + ex.Message); }
    }

    Engines? Engine()
    {
        Unpack();
        foreach (var own in new[] { Environment.GetEnvironmentVariable("XC3_RUNTIME_DIR"), Path.Combine(projectRoot, "runtime", "xc3"), Path.Combine(AppContext.BaseDirectory, "runtime", "xc3") })
        {
            if (string.IsNullOrWhiteSpace(own) || !File.Exists(Path.Combine(own, "xenoblade3.hints"))) continue;
            foreach (var program in new[] { Path.Combine(own, PlatformFiles.Three), Path.Combine(own, "..", PlatformFiles.Game) })
                if (PlatformFiles.WholeEngine(program))
                    return new(own, Path.GetFullPath(program));
        }
        return null;
    }

    static long Free(string path)
    {
        try { return new DriveInfo(PlatformFiles.Drive(path)).AvailableFreeSpace; }
        catch { return 0; }
    }

    // Beside the launcher when it fits, otherwise on the drive with most room
    string Suggest()
    {
        string here = Path.Combine(projectRoot, "games", "XC3");
        if (Free(here) >= Output + Reserve) return here;
        // Linux lists every mount as a drive, many of them not for games: the person's own folder is the other place
        if (PlatformFiles.IsLinux)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Free(home) > Free(here) ? Path.Combine(home, "Xenoblade Chronicles 3") : here;
        }
        try
        {
            var best = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).MaxBy(d => d.AvailableFreeSpace);
            if (best != null && best.AvailableFreeSpace > Free(here)) return Path.Combine(best.RootDirectory.FullName, "Xenoblade Chronicles 3");
        }
        catch (Exception ex) { LauncherLog.Write("setup3 drives: " + ex.Message); }
        return here;
    }

    static string Data(string folder) => Path.Combine(folder, "xenoblade3_data");
    static bool Started(string folder) => File.Exists(Path.Combine(Data(folder), InstallPipeline.StateFileName));

    public ThreeSetupView View()
    {
        lock (gate)
        {
            string to = target ??= Suggest();
            return new(running ? "run" : nup != null ? "ready" : "pick", nup == null ? null : Path.GetFileName(nup), version, to, Free(to), need, future,
                Started(to), running ? null : reason, stage, Math.Round(percent, 1), detail);
        }
    }

    public void SetTarget(string folder)
    {
        string full = Path.GetFullPath(folder);
        // a folder with other things in it gets one of its own inside
        if (!Started(full) && Directory.Exists(full) && Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Any() && !Trilogy.InstalledXc3(full))
            full = Path.Combine(full, "Xenoblade Chronicles 3");
        lock (gate)
        {
            if (running) throw new InvalidOperationException("Espere a operação atual terminar.");
            target = full;
        }
        if (nup != null) Check(nup); else Blockers();
    }

    void Blockers()
    {
        lock (gate)
        {
            string to = target ??= Suggest();
            reason = CpuCheck.Problem() ??
                (Engine() == null ? "Falta o motor do Xenoblade 3 junto do launcher (pasta runtime/xc3). Baixe o pacote completo." :
                Trilogy.InstalledXc3(to) ? "O jogo já está nessa pasta. Volte e use Já tenho instalado." :
                File.Exists(Path.Combine(to, PlatformFiles.Game)) ? "Essa é a pasta do Xenoblade Chronicles 2. Escolha outra." :
                nup != null && Free(to) < need ? $"Falta espaço nesta unidade. Libere {Math.Ceiling((need - Free(to)) / 1073741824.0):0} GB ou escolha outra pasta." : null);
        }
    }

    /// <summary>Looks inside the file. Takes a few seconds: it reads the index and the modules, not the 32 GB.</summary>
    public void Check(string path)
    {
        if (Running) throw new InvalidOperationException("Espere a operação atual terminar.");
        if (!File.Exists(path) || !path.EndsWith(".nup", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Escolha um arquivo .nup.");
        var engine = Engine();
        NupInspectionReport report;
        long remaining;
        string to = Target;
        try
        {
            var pre = InstallPipeline.Preflight(new InstallRequest(path, Data(to), ReserveBytes: Reserve, ExtraZstdSearchDirs: engine == null ? null : [engine.Shared]));
            report = pre.Inspection; remaining = pre.RequiredBytesWithReserve;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or OverflowException or ArgumentException or IndexOutOfRangeException)
        {
            LauncherLog.Write("setup3 check: " + ex);
            throw new InvalidOperationException("O arquivo está incompleto ou não é um .nup.");
        }
        foreach (var d in report.Diagnostics) LauncherLog.Write($"setup3 {d.Severity} {d.Code}: {d.Message}");
        if (engine != null && !report.IsValidForXc3)
        {
            string found = report.Control?.DisplayVersion ?? "";
            throw new InvalidOperationException(
                report.ProgramTitleId != Xc3GameSpec.ProgramTitleId ? "Esse arquivo não é o Xenoblade Chronicles 3 do Switch 2." :
                found.Length > 0 && found != Xc3GameSpec.ExpectedDisplayVersion ? $"Esse arquivo é da versão {found}. É preciso a {Xc3GameSpec.ExpectedDisplayVersion}." :
                "O arquivo do jogo está incompleto.");
        }
        lock (gate)
        {
            nup = path; need = remaining; version = report.Control?.DisplayVersion; percent = 0; stage = 0; detail = null;
            future = report.Packages.Any(p => p.LogicalAddonIndex == 4);
        }
        Blockers();
    }

    public void Cancel() { lock (gate) work?.Cancel(); }

    /// <summary>Runs to the end. onChange is called at most twice a second, besides at each new stage.</summary>
    public async Task<string> RunAsync(Action onChange)
    {
        Blockers();
        string file, to; CancellationToken ct;
        lock (gate)
        {
            if (running) throw new InvalidOperationException("Espere a operação atual terminar.");
            if (nup == null) throw new InvalidOperationException("Escolha um arquivo .nup.");
            if (reason != null) throw new InvalidOperationException(reason);
            running = true; file = nup; to = Target; stage = 0; percent = 0; detail = null;
            work?.Dispose(); work = new(); ct = work.Token;
        }
        var clock = Stopwatch.StartNew();
        long told = 0;
        void Say(int at, double pct, string? what)
        {
            lock (gate)
            {
                bool news = at != stage;
                stage = at; percent = Math.Max(percent, pct); detail = what;
                if (!news && clock.ElapsedMilliseconds - told < 500) return;
                told = clock.ElapsedMilliseconds;
            }
            onChange();
        }
        try
        {
            onChange();
            var engine = Engine()!;
            // Extracting takes a minute or two, making the code several: the bar follows the time, not the bytes
            await Task.Run(() => InstallPipeline.Install(new InstallRequest(file, Data(to), ReserveBytes: Reserve, ExtraZstdSearchDirs: [engine.Shared]), p =>
            {
                string? how = p.Total > 0 ? $"{(p.Addon == Xc3GameSpec.BaseContentAddonIndex ? "" : p.Addon == 4 ? "Futuro Redimido · " : "")}{Size(p.Done)} de {Size(p.Total)}" : p.Stage == "VerifyAddon" ? "Conferindo o que já estava pronto" : null;
                int at = p.Stage == "Preflight" ? 0 : p.Addon is { } a && a != Xc3GameSpec.BaseContentAddonIndex ? 2 : p.Stage == "Concluído" ? 2 : Math.Max(1, stage);
                Say(at, p.Percent * .3, how);
            }, ct), ct);
            ct.ThrowIfCancellationRequested();
            Say(3, 31, null);
            Bring(engine, to);
            await Generate(engine.Libraries, to, (pct, what) => Say(3, 32 + pct * .67, what), ct);
            if (!Trilogy.InstalledXc3(to)) throw new InvalidOperationException("A instalação terminou, mas faltam arquivos do jogo.");
            LauncherLog.Write($"setup3: done in {clock.Elapsed.TotalSeconds:0} s, {to}");
            lock (gate) { percent = 100; nup = null; }
            return to;
        }
        finally { lock (gate) { running = false; detail = null; } }
    }

    static string Size(ulong bytes) => (bytes / 1073741824.0).ToString("0.0", Lang.Culture) + " GB";

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        string temp = to + ".part";
        PlatformFiles.CopyFile(from, temp, true);
        File.Move(temp, to, true);
    }

    void Bring(Engines engine, string to)
    {
        string runtime = Path.Combine(to, "runtime");
        Copy(engine.Program, Path.Combine(runtime, PlatformFiles.Three));
        foreach (var f in engine.Libraries) Copy(Path.Combine(engine.Shared, f), Path.Combine(runtime, f));
        foreach (var f in Extras) if (engine.Extra(f) is { } from) Copy(from, Path.Combine(runtime, f));
        // DLSS already fetched for Xenoblade 2 serves here too
        string dlss = Path.Combine(projectRoot, "games", PlatformFiles.DlssLibrary);
        if (!File.Exists(Path.Combine(runtime, PlatformFiles.DlssLibrary)) && File.Exists(dlss)) Copy(dlss, Path.Combine(runtime, PlatformFiles.DlssLibrary));
        // The game has no Portuguese: a translation over its English, with western or Japanese names. Both come along; the .ini says which
        foreach (var f in new[] { "xc3-ptbr.bin", "xc3-ptbr-jp.bin" }) if (File.Exists(Path.Combine(engine.Own, f))) Copy(Path.Combine(engine.Own, f), Path.Combine(runtime, f));
        if (Directory.Exists(Path.Combine(engine.Own, "pc_ui")))
            foreach (var f in Directory.EnumerateFiles(Path.Combine(engine.Own, "pc_ui"))) Copy(f, Path.Combine(Data(to), "pc_ui", Path.GetFileName(f)));
        // The places of the code known so far. What a player of this copy found since is kept.
        if (!File.Exists(Path.Combine(to, "xenoblade3.hints"))) Copy(Path.Combine(engine.Own, "xenoblade3.hints"), Path.Combine(to, "xenoblade3.hints"));
        Directory.CreateDirectory(Path.Combine(Data(to), "save", "user"));
        string ini = Path.Combine(to, "xenoblade3.ini");
        if (!File.Exists(ini)) File.WriteAllText(ini, Ini(Lang.GameLanguage(graphicsLanguage()) ?? "1", graphicsLanguage() == "pt" ? "pt-br" : "off"), new UTF8Encoding(false));
    }

    static string Ini(string language, string translation) => $"""
        ; Xenoblade Chronicles 3 - Switch 2 Edition 3.0.0 (PC Edition)
        [Display]
        resource_pack=
        docked=1
        fullscreen=1
        window_mode=borderless
        output_resolution=auto
        language={language}
        translation={translation}

        [Graphics]
        quality_preset=custom
        resolution=1.6667
        upscale=auto
        dlss_preset=k
        upscale_mip_bias=auto
        upscale_sharpness=0.1
        shadows=1
        shadow_soften=0
        vsync=1
        low_latency=1
        hdr=0
        hdr_peak_nits=1000
        hdr_paper_white=200
        anisotropy=16
        cloud_quality=0
        tonemap=native
        bloom_mode=native
        contact_shadows=0
        env_shading=0
        gtao=0
        water_caustics=0
        ssgi=0
        ssr=0
        sun_shafts=0

        [Performance]
        fps_limit=60
        show_fps=0

        [Debug]
        vi_refresh=60

        """.ReplaceLineEndings("\r\n");

    /// <summary>The engine makes the game's code for this processor. It writes beside the final file and only takes its place when whole.</summary>
    static async Task Generate(string[] libraries, string to, Action<double, string?> say, CancellationToken ct)
    {
        string code = Path.Combine(to, PlatformFiles.ThreeAot);
        if (File.Exists(code) && File.Exists(Path.Combine(to, "xenoblade3.abi"))) return;
        if (new[] { code, Path.Combine(to, "xenoblade3.abi") }.FirstOrDefault(File.Exists) is { } half) File.Delete(half); // a run that did not end
        var info = new ProcessStartInfo(Path.Combine(to, "runtime", PlatformFiles.Three),
            $"-r \"{Path.Combine(Data(to), "exefs")}\" xenoblade3 --outdir \"{to}\" --fp-fast --relax-stack-volatile")
        { WorkingDirectory = to, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Não foi possível preparar o código do jogo.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        using var stop = ct.Register(() => { try { process.Kill(true); } catch { } });
        var last = new Queue<string>();
        int done = 0, of = 0;
        async Task Listen(StreamReader r)
        {
            while (await r.ReadLineAsync(CancellationToken.None) is { } line)
                if (line.Trim() is { Length: > 0 } t)
                {
                    lock (last) { last.Enqueue(t); if (last.Count > 12) last.Dequeue(); }
                    if (Regex.Match(t, @"^compiled block (\d+)/(\d+)") is { Success: true } m) (done, of) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
                }
        }
        var listen = Task.WhenAll(Listen(process.StandardOutput), Listen(process.StandardError));
        var clock = Stopwatch.StartNew();
        // Reading the game comes first, in silence; then it tells each block it finishes; joining them comes last
        while (!process.HasExited)
        {
            double quiet = 8 * (1 - Math.Exp(-clock.Elapsed.TotalSeconds / 40));
            say(of > 0 ? Math.Max(quiet, 8 + 84.0 * done / of) : quiet, of > 0 ? $"Parte {done} de {of}" : null);
            await Task.WhenAny(process.WaitForExitAsync(CancellationToken.None), Task.Delay(1000, CancellationToken.None));
        }
        await listen;
        if (ct.IsCancellationRequested) { foreach (var f in new[] { code, Path.Combine(to, "xenoblade3.abi") }) try { File.Delete(f); } catch { } }
        ct.ThrowIfCancellationRequested();
        // it leaves a second copy of the engine beside the game; the one in runtime is the one used
        foreach (var f in libraries.Concat(Extras).Append(PlatformFiles.Three)) try { File.Delete(Path.Combine(to, f)); } catch { }
        LauncherLog.Write($"setup3: code in {clock.Elapsed.TotalSeconds:0} s, exit {process.ExitCode}");
        if (process.ExitCode != 0 || !File.Exists(code) || !File.Exists(Path.Combine(to, "xenoblade3.abi")))
        {
            LauncherLog.Write("setup3: " + string.Join(" | ", last));
            throw new InvalidOperationException("Não foi possível preparar o código do jogo. O registro está em Configurações › Sistema.");
        }
    }
}
