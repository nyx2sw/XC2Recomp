using System.Diagnostics;
using System.Security.Cryptography;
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
public sealed class ThreeSetup(string projectRoot, Func<string> graphicsLanguage, Func<string, Stream?>? inside = null, bool one = false)
{
    // one: the same guide for Xenoblade 1. Its own names, its own package; the engine and the steps are these
    readonly string stem = one ? "xenoblade1" : "xenoblade3", folder = one ? "xc1" : "xc3", title = one ? "Xenoblade Chronicles" : "Xenoblade Chronicles 3";
    string Program => one ? PlatformFiles.One : PlatformFiles.Three;
    string Aot => one ? PlatformFiles.OneAot : PlatformFiles.ThreeAot;
    bool Installed(string at) => one ? Trilogy.InstalledOne(at) : Trilogy.InstalledXc3(at);
    long Output => one ? 22L << 30 : 33L << 30;
    const long Reserve = 8L << 30; // the game extracted, and what is left free on the drive
    // Better with them, and the game opens without: DLSS, the farther scenery, the model of details
    static readonly string[] Extras =
        [PlatformFiles.DlssBridge, PlatformFiles.DlssLibrary, "libxess.dll", "prompts.bin", "mae-distance-long.bin", "mae-distance-max.bin", "mae-lod-xc3-300.txt"];

    /// <summary>Own: what only Xenoblade 3 uses. Program: the engine, the same one for both games, with its libraries beside it.</summary>
    sealed record Engines(string Own, string Program, string Shared)
    {
        public string[] Libraries => PlatformFiles.EngineLibraries(Shared);
        public string? Extra(string name) => new[] { Path.Combine(Own, name), Path.Combine(Shared, name) }.FirstOrDefault(File.Exists);
    }

    readonly object gate = new();
    CancellationTokenSource? work;
    string? nup, version, reason, detail, target;
    bool future, running;
    long need = (one ? 22L << 30 : 33L << 30) + Reserve;
    int stage;
    double percent;

    /// <summary>Whether the part of the engine this game needs came with the launcher.</summary>
    public bool HasEngine => Engine() != null;
    public bool Running { get { lock (gate) return running; } }
    public string? FullFile { get { lock (gate) return nup; } }
    public string Target { get { lock (gate) return target ??= Suggest(); } }

    /// <summary>The engine of Xenoblade 3 that comes with the launcher.</summary>
    string[] Carried => one ?
        [PlatformFiles.One, PlatformFiles.DlssBridge, "prompts.bin", "xc1-pc.bin", "xc1-ptbr.bin", "pc_ui/" + PlatformFiles.Presence, VersionFile, "xenoblade1.hints"] :
        ["prompts.bin", "mae-lod-xc3-300.txt", "pc_ui/" + PlatformFiles.Presence, "xc3-ptbr.bin", "xc3-ptbr-jp.bin", VersionFile, "xenoblade3.hints"]; // the hints last: they say the folder is whole

    /// <summary>Who came from an older launcher by its own update has the engine but not this folder: it is taken out of the launcher.</summary>
    public void Unpack()
    {
        string runtime = Path.Combine(projectRoot, "runtime"), own = Path.Combine(runtime, folder);
        if (inside == null || !File.Exists(Path.Combine(runtime, PlatformFiles.Game))) return;
        int taken = 0;
        // looked at in full once for each launcher: its own number says whether it is another one
        string told = Path.Combine(own, "carried.txt"), stamp = typeof(ThreeSetup).Assembly.ManifestModule.ModuleVersionId.ToString();
        try
        {
            if (File.Exists(told) && File.ReadAllText(told) == stamp && Carried.All(f => File.Exists(Path.Combine(own, f)))) return;
            foreach (var name in Carried)
            {
                using var from = inside(name);
                if (from == null) { if (name.EndsWith(".hints")) return; continue; } // a launcher built without it
                string to = Path.Combine(own, name);
                if (Same(to, from)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using (var file = File.Create(to + ".part")) from.CopyTo(file);
                File.Move(to + ".part", to, true);
                taken++;
            }
            if (stamp.Length > 0) File.WriteAllText(told, stamp);
            if (taken > 0) LauncherLog.Write($"setup3: {taken} support files taken out of the launcher");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LauncherLog.Write("setup3 support: " + ex.Message); }
    }

    Engines? Engine()
    {
        Unpack();
        foreach (var own in new[] { Environment.GetEnvironmentVariable(one ? "XC1_RUNTIME_DIR" : "XC3_RUNTIME_DIR"), Path.Combine(projectRoot, "runtime", folder), Path.Combine(AppContext.BaseDirectory, "runtime", folder) })
        {
            if (string.IsNullOrWhiteSpace(own) || !File.Exists(Path.Combine(own, stem + ".hints"))) continue;
            string above = Path.GetFullPath(Path.Combine(own, ".."));
            // Xenoblade 1 has an engine of its own, and the libraries are those of the one for the other two
            if (one)
            {
                string mine = Path.Combine(own, Program);
                if (File.Exists(mine) && new[] { own, above }.FirstOrDefault(PlatformFiles.WholeLibraries) is { } shared) return new(own, Path.GetFullPath(mine), shared);
                continue;
            }
            foreach (var program in new[] { Path.Combine(own, Program), Path.Combine(above, PlatformFiles.Game) })
                if (PlatformFiles.WholeEngine(program))
                    return new(own, Path.GetFullPath(program), Path.GetDirectoryName(Path.GetFullPath(program))!);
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
        string here = Path.Combine(projectRoot, "games", one ? "XC1" : "XC3");
        if (Free(here) >= Output + Reserve) return here;
        // Linux lists every mount as a drive, many of them not for games: the person's own folder is the other place
        if (PlatformFiles.IsLinux)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Free(home) > Free(here) ? Path.Combine(home, title) : here;
        }
        try
        {
            var best = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).MaxBy(d => d.AvailableFreeSpace);
            if (best != null && best.AvailableFreeSpace > Free(here)) return Path.Combine(best.RootDirectory.FullName, title);
        }
        catch (Exception ex) { LauncherLog.Write("setup3 drives: " + ex.Message); }
        return here;
    }

    string Data(string at) => Path.Combine(at, stem + "_data");
    bool Started(string folder) => File.Exists(Path.Combine(Data(folder), InstallPipeline.StateFileName));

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
        if (!Started(full) && Directory.Exists(full) && Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Any() && !Installed(full))
            full = Path.Combine(full, title);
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
                (Engine() == null ? one ? "Falta o motor do Xenoblade 1 junto do launcher (pasta runtime/xc1). Baixe o pacote completo." : "Falta o motor do Xenoblade 3 junto do launcher (pasta runtime/xc3). Baixe o pacote completo." :
                Installed(to) ? "O jogo já está nessa pasta. Volte e use Já tenho instalado." :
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
            if (one)
            {
                var (found1, bytes) = OnePackage.Inspect(path, engine == null ? null : [engine.Shared]);
                string image = Path.Combine(Data(to), OnePackage.Image);
                lock (gate)
                {
                    nup = path; version = found1; percent = 0; stage = 0; detail = null; future = true;
                    need = Reserve + (512L << 20) + Math.Max(0, bytes - (File.Exists(image) ? new FileInfo(image).Length : 0)); // 512 MB: the engine and the game's code
                }
                Blockers();
                return;
            }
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
            if (one)
                await Task.Run(() => OnePackage.Install(file, Data(to), [engine.Shared], (part, at, all) =>
                    Say(part == 0 ? 0 : 1, part == 0 ? 1 : 1 + 28.0 * at / Math.Max(1, all), part == 0 ? null : $"{Size((ulong)at)} de {Size((ulong)all)}"), ct), ct);
            else await Task.Run(() => InstallPipeline.Install(new InstallRequest(file, Data(to), ReserveBytes: Reserve, ExtraZstdSearchDirs: [engine.Shared]), p =>
            {
                string? how = p.Total > 0 ? $"{(p.Addon == Xc3GameSpec.BaseContentAddonIndex ? "" : p.Addon == 4 ? "Futuro Redimido · " : "")}{Size(p.Done)} de {Size(p.Total)}" : p.Stage == "VerifyAddon" ? "Conferindo o que já estava pronto" : null;
                int at = p.Stage == "Preflight" ? 0 : p.Addon is { } a && a != Xc3GameSpec.BaseContentAddonIndex ? 2 : p.Stage == "Concluído" ? 2 : Math.Max(1, stage);
                Say(at, p.Percent * .3, how);
            }, ct), ct);
            ct.ThrowIfCancellationRequested();
            Say(3, 31, null);
            Bring(engine, to);
            await Generate(engine.Libraries, to, (pct, what) => Say(3, 32 + pct * .67, what), ct);
            if (!Installed(to)) throw new InvalidOperationException("A instalação terminou, mas faltam arquivos do jogo.");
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

    const string VersionFile = "engine.version";
    static int VersionIn(string folder)
    {
        try { return int.TryParse(File.ReadAllText(Path.Combine(folder, VersionFile)).Trim(), out int v) ? v : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    static bool Same(string file, Stream other)
    {
        if (new FileInfo(file) is not { Exists: true } there || there.Length != other.Length) return false;
        using var mine = File.OpenRead(file);
        bool same = SHA256.HashData(mine).AsSpan().SequenceEqual(SHA256.HashData(other));
        other.Position = 0;
        return same;
    }

    /// <summary>
    /// A game installed by an older launcher gets the engine that came with this one: until 0.6.0 it kept for good the one
    /// it was installed with. Only forward, and only when the engine says of itself that it is one of these. The game's
    /// files, saves, settings and code stay as they are.
    /// </summary>
    public bool Refresh(string at)
    {
        try
        {
            string runtime = Path.Combine(at, "runtime");
            if (Running || !Installed(at) || Engine() is not { } engine || VersionIn(engine.Own) <= VersionIn(runtime) || !Trilogy.Marked(engine.Program)) return false;
            if (Path.GetFullPath(engine.Own).Equals(Path.GetFullPath(runtime), PlatformFiles.PathComparison)) return false;
            foreach (var f in engine.Libraries) Copy(Path.Combine(engine.Shared, f), Path.Combine(runtime, f));
            Copy(engine.Program, Path.Combine(runtime, Program));
            if (!one) IconSwap.PutFirst(Path.Combine(runtime, Program), 103); // the cover of 3 in front of the one of 2
            if (engine.Extra(PlatformFiles.DlssBridge) is { } bridge) Copy(bridge, Path.Combine(runtime, PlatformFiles.DlssBridge));
            if (engine.Extra("prompts.bin") is { } prompts) Copy(prompts, Path.Combine(runtime, "prompts.bin"));
            foreach (var f in Texts) if (File.Exists(Path.Combine(engine.Own, f)) && !Fuller(Path.Combine(runtime, f), Path.Combine(engine.Own, f))) Copy(Path.Combine(engine.Own, f), Path.Combine(runtime, f));
            if (Directory.Exists(Path.Combine(engine.Own, "pc_ui")))
                foreach (var f in Directory.EnumerateFiles(Path.Combine(engine.Own, "pc_ui"))) Copy(f, Path.Combine(Data(at), "pc_ui", Path.GetFileName(f)));
            Copy(Path.Combine(engine.Own, VersionFile), Path.Combine(runtime, VersionFile)); // last: until here it is done again
            LauncherLog.Write($"setup3: {at} now with engine {VersionIn(runtime)}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LauncherLog.Write("setup3 refresh: " + e.Message); return false; }
    }
    /// <summary>A translation of Xenoblade 1 for the same game with more files than the launcher's (the tutorial pictures, made on this computer) is the person's: it stays.</summary>
    public static bool Fuller(string mine, string ours)
    {
        static (string Game, uint Files) Read(string file)
        {
            var b = new byte[20];
            try { using var s = File.OpenRead(file); s.ReadExactly(b); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ("", 0); }
            return b.AsSpan(0, 5).SequenceEqual("XC1PT"u8) ? (Convert.ToHexString(b, 0, 16), BitConverter.ToUInt32(b, 16)) : ("", 0);
        }
        var (a, c) = (Read(mine), Read(ours));
        return a.Files > c.Files && a.Game == c.Game && a.Game.Length > 0;
    }
    string[] Texts => one ? ["xc1-ptbr.bin", "xc1-pc.bin"] : ["xc3-ptbr.bin", "xc3-ptbr-jp.bin"];

    void Bring(Engines engine, string to)
    {
        string runtime = Path.Combine(to, "runtime");
        Copy(engine.Program, Path.Combine(runtime, Program));
            if (!one) IconSwap.PutFirst(Path.Combine(runtime, Program), 103); // the cover of 3 in front of the one of 2
        foreach (var f in engine.Libraries) Copy(Path.Combine(engine.Shared, f), Path.Combine(runtime, f));
        foreach (var f in Extras) if (engine.Extra(f) is { } from) Copy(from, Path.Combine(runtime, f));
        // DLSS already fetched for Xenoblade 2 serves here too
        string dlss = Path.Combine(projectRoot, "games", PlatformFiles.DlssLibrary);
        if (!File.Exists(Path.Combine(runtime, PlatformFiles.DlssLibrary)) && File.Exists(dlss)) Copy(dlss, Path.Combine(runtime, PlatformFiles.DlssLibrary));
        // The game has no Portuguese: a translation over its English, with western or Japanese names. Both come along; the .ini says which
        foreach (var f in Texts.Append(VersionFile)) if (File.Exists(Path.Combine(engine.Own, f))) Copy(Path.Combine(engine.Own, f), Path.Combine(runtime, f));
        if (Directory.Exists(Path.Combine(engine.Own, "pc_ui")))
            foreach (var f in Directory.EnumerateFiles(Path.Combine(engine.Own, "pc_ui"))) Copy(f, Path.Combine(Data(to), "pc_ui", Path.GetFileName(f)));
        // The places of the code known so far. What a player of this copy found since is kept.
        if (!File.Exists(Path.Combine(to, stem + ".hints"))) Copy(Path.Combine(engine.Own, stem + ".hints"), Path.Combine(to, stem + ".hints"));
        Directory.CreateDirectory(Path.Combine(Data(to), "save", "user"));
        string ini = Path.Combine(to, stem + ".ini");
        if (!File.Exists(ini)) File.WriteAllText(ini, Ini(one ? "Xenoblade Chronicles: Definitive Edition - Switch 2 Edition 2.0.0" : "Xenoblade Chronicles 3 - Switch 2 Edition 3.0.0", Lang.GameLanguage(graphicsLanguage()) ?? "1", graphicsLanguage() == "pt" ? "pt-br" : "off"), new UTF8Encoding(false));
    }

    static string Ini(string name, string language, string translation) => $"""
        ; {name} (PC Edition)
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
    async Task Generate(string[] libraries, string to, Action<double, string?> say, CancellationToken ct)
    {
        string code = Path.Combine(to, Aot);
        if (File.Exists(code) && File.Exists(Path.Combine(to, stem + ".abi"))) return;
        if (new[] { code, Path.Combine(to, stem + ".abi") }.FirstOrDefault(File.Exists) is { } half) File.Delete(half); // a run that did not end
        var info = new ProcessStartInfo(Path.Combine(to, "runtime", Program),
            $"-r \"{Path.Combine(Data(to), "exefs")}\" {stem} --outdir \"{to}\" --fp-fast --relax-stack-volatile")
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
        if (ct.IsCancellationRequested) { foreach (var f in new[] { code, Path.Combine(to, stem + ".abi") }) try { File.Delete(f); } catch { } }
        ct.ThrowIfCancellationRequested();
        // it leaves a second copy of the engine beside the game; the one in runtime is the one used
        foreach (var f in libraries.Concat(Extras).Append(Program)) try { File.Delete(Path.Combine(to, f)); } catch { }
        LauncherLog.Write($"setup3: code in {clock.Elapsed.TotalSeconds:0} s, exit {process.ExitCode}");
        if (process.ExitCode != 0 || !File.Exists(code) || !File.Exists(Path.Combine(to, stem + ".abi")))
        {
            LauncherLog.Write("setup3: " + string.Join(" | ", last));
            throw new InvalidOperationException("Não foi possível preparar o código do jogo. O registro está em Configurações › Sistema.");
        }
    }
}
