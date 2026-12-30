using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using XC3.Core;

namespace XC2.Core;

/// <summary>
/// The effects of a game compiled before it is played. A graphics card compiles each one the first time it is drawn, and the
/// game stands still meanwhile: hundreds of small stops in the first hours. Here the list of them comes out of the person's
/// own game, and the engine, with no window, compiles it whole. Once for each card and driver; it is remembered in
/// shader_cache/prepared.txt. A failure never keeps anyone from playing.
/// </summary>
public static class EffectPreparer
{
    const string Mark = "prepared.txt", Version = "1";
    const string Four = "|fsr4";
    const long Room = 4L << 30; // the list, and what the driver keeps for itself

    public static string Folder(string game) => Path.Combine(game, "shader_cache");

    /// <summary>
    /// What the work was done for: this engine, on this card, with this driver, and with or without FSR 4: its libraries
    /// change how the engine opens the card, and AMD's driver may not take what was compiled the other way.
    /// </summary>
    static string Key(string engine)
    {
        var f = new FileInfo(engine);
        return string.Create(CultureInfo.InvariantCulture, $"{Version}|{f.Length}|{f.LastWriteTimeUtc.Ticks}|{Card()}{(Fsr4Files.Beside(f.DirectoryName!) ? Four : "")}");
    }

    static string Card()
    {
        if (!OperatingSystem.IsWindows())
        {
            try { return File.ReadLines("/proc/driver/nvidia/version").FirstOrDefault() ?? ""; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }
        var all = new List<string>();
        try
        {
            using var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", false);
            foreach (var name in cards?.GetSubKeyNames() ?? [])
            {
                if (name.Length != 4 || !int.TryParse(name, out _)) continue;
                using var k = cards!.OpenSubKey(name, false);
                if (k?.GetValue("DriverDesc") is string card && k.GetValue("DriverVersion") is string driver) all.Add(card + " " + driver);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        all.Sort(StringComparer.Ordinal);
        return string.Join(";", all);
    }

    public static bool Needed(string game, string engine)
    {
        try
        {
            if (!File.Exists(engine)) return false;
            string mark = Path.Combine(Folder(game), Mark);
            if (File.Exists(mark) && File.ReadAllLines(mark) is [var key, ..] && key == Key(engine)) return false;
            return new DriveInfo(PlatformFiles.Drive(game)).AvailableFreeSpace > Room;
        }
        catch (Exception e) { LauncherLog.Write("effects needed: " + e.Message); return false; }
    }

    /// <summary>FSR 4 came or went since the last time: the engine's own notes of what it already compiled do not count.</summary>
    static void Again(string game, string key)
    {
        string mark = Path.Combine(Folder(game), Mark);
        if (!File.Exists(mark) || File.ReadLines(mark).FirstOrDefault() is not { } old || old.EndsWith(Four, StringComparison.Ordinal) == key.EndsWith(Four, StringComparison.Ordinal)) return;
        foreach (string stamp in new[] { "vk_precompile.stamp", "xc1_catalog.stamp", "xc3_catalog.stamp" }) File.Delete(Path.Combine(Folder(game), stamp));
    }

    /// <summary>
    /// list: writes the list when it is not there, saying from 0 to 100. plan: how the game itself opens, so that the
    /// effects are compiled as it will ask for them. say: from 0 to 100 for both parts together.
    /// </summary>
    public static async Task Run(string game, ProcessStartInfo plan, bool listed, Func<Action<double>, CancellationToken, Task> list, Action<double> say, CancellationToken ct, Action? ready = null)
    {
        var clock = Stopwatch.StartNew();
        string engine = plan.FileName, note = "ok", key = Key(engine);
        double from = 0;
        Directory.CreateDirectory(Folder(game));
        try
        {
            if (!listed)
            {
                from = 25;
                await list(p => say(p * .25), ct);
            }
            ct.ThrowIfCancellationRequested();
            try { ready?.Invoke(); } catch (Exception e) { LauncherLog.Write("effects, whole pipelines: " + e); } // without them it only compiles as it plays
            var info = new ProcessStartInfo(engine) { WorkingDirectory = plan.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, Arguments = plan.Arguments };
            foreach (var a in plan.ArgumentList) info.ArgumentList.Add(a);
            info.Environment.Clear();
            foreach (var (k, v) in plan.Environment) info.Environment[k] = v;
            info.Environment["SNX_PREPARE"] = "1";
            key = Key(engine); // as the engine finds it now: FSR 4 may arrive while it works, and that is another preparation
            Again(game, key);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("the engine did not start");
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            using var stop = ct.Register(() => { try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } });
            async Task Listen(StreamReader r)
            {
                while (await r.ReadLineAsync(CancellationToken.None) is { } line)
                    if (line.Split(' ') is ["prepare", var a, var b] && double.TryParse(a, CultureInfo.InvariantCulture, out var done) && double.TryParse(b, CultureInfo.InvariantCulture, out var of) && of > 0)
                        say(from + (100 - from) * Math.Min(1, done / of));
            }
            await Task.WhenAll(Listen(process.StandardOutput), Listen(process.StandardError), process.WaitForExitAsync(CancellationToken.None));
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException("the engine left with " + process.ExitCode);
            say(100);
        }
        catch (OperationCanceledException) { LauncherLog.Write($"effects: stopped after {clock.Elapsed.TotalSeconds:0} s, {game}"); throw; }
        catch (Exception e)
        {
            // Not asked again for this card and driver: whoever plays should not wait each time for what does not work
            LauncherLog.Write("effects: " + e);
            note = "failed: " + e.Message.ReplaceLineEndings(" ");
        }
        File.WriteAllText(Path.Combine(Folder(game), Mark), key + "\n" + note + "\n", new UTF8Encoding(false));
        LauncherLog.Write($"effects: {note} in {clock.Elapsed.TotalSeconds:0} s, {game}");
    }
}
