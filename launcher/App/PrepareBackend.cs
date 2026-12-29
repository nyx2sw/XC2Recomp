using System.Diagnostics;
using System.Text.Json;
using XC2.Core;
using XC3.Core;

namespace XC2.Launcher;

public sealed partial class Backend
{
    /// <summary>The preparation of the effects going on now, one at a time, and what comes after it.</summary>
    sealed class Preparing { public required string Id; public required CancellationTokenSource Stop; public double Percent; public bool Play; public bool Skip; }
    readonly object preparingLock = new();
    Preparing? preparing;

    string? PreparingTitle { get { lock (preparingLock) return preparing?.Id; } }

    void SendPreparing(Preparing? p, string id)
    {
        host.Post(JsonSerializer.Serialize(new { t = "prepare", id, run = p != null, percent = Math.Floor(p?.Percent ?? 0), play = p?.Play ?? false }, JsonOpts));
    }

    static bool Prepares => Environment.GetEnvironmentVariable("XC_LAUNCHER_PREPARE") != "0";

    /// <summary>Starts it when this card and driver have not seen this game yet. play: the game opens at the end. False: nothing to do.</summary>
    bool Prepare(string id, bool play)
    {
        if (!Prepares) return false;
        lock (preparingLock)
        {
            if (preparing is { } now)
            {
                if (now.Id != id) throw new InvalidOperationException("Espere a operação atual terminar.");
                now.Play |= play;
                SendPreparing(now, id);
                return true;
            }
        }
        string game; ProcessStartInfo plan; bool listed; Func<Action<double>, CancellationToken, Task> list;
        if (id == "xc2")
        {
            game = install.InstallDir;
            var two = GameRunner.BuildPlan(install, config, hardware);
            plan = new ProcessStartInfo(two.ExePath) { WorkingDirectory = two.WorkingDir, UseShellExecute = false, Arguments = two.Arguments };
            foreach (var (k, v) in two.EnvVars) plan.Environment[k] = v;
            string output = Path.Combine(install.ShaderCacheDir, "xc2_shaders.snxs");
            listed = ShaderCatalogBuilder.IsCurrent(output);
            list = (say, ct) => ShaderCatalogBuilder.BuildAsync(Path.Combine(game, "xenoblade2_data"), output, p => say(p.Percent), ct);
        }
        else
        {
            bool one = id == Trilogy.First;
            game = trilogy!.Inspect(id).Folder;
            if (one && !Trilogy.InstalledOne(game)) return false; // another program's copy
            plan = trilogy.StartInfo(id);
            string archive = Path.Combine(game, one ? "xenoblade1_data" : "xenoblade3_data", one ? OnePackage.Image : "addons/010074f013263009.romfs"), runtime = Path.GetDirectoryName(plan.FileName)!;
            listed = EffectCatalog.Ready(game, one);
            list = (say, ct) => Task.Run(() => EffectCatalog.Build(archive, EffectCatalog.FileIn(game, one), ZstdNative.TryLoad([runtime]), say, ct), ct);
        }
        if (!EffectPreparer.Needed(game, plan.FileName)) return false;
        // AMD's driver on Windows has no quick linking the engine can trust: there each pipeline is made whole
        Action? whole = (PlatformFiles.IsLinux || hardware.GpuVendor != "AMD") && Environment.GetEnvironmentVariable("XC_LAUNCHER_RECIPES") != "1" ? null : () =>
            PipelineRecipes.Merge(id == "xc2" ? 2 : id == Trilogy.First ? 1 : 3, id == "xc2" ? Path.Combine(install.ShaderCacheDir, "xc2_shaders.snxs") : EffectCatalog.FileIn(game, id == Trilogy.First), Path.Combine(EffectPreparer.Folder(game), "vk_warm.bin"));
        var mine = new Preparing { Id = id, Stop = new(), Play = play };
        lock (preparingLock) preparing = mine;
        SendPreparing(mine, id);
        LauncherLog.Write($"effects: {id} begins, list {(listed ? "there" : "to make")}");
        _ = Task.Run(async () =>
        {
            var told = Stopwatch.StartNew();
            try
            {
                await EffectPreparer.Run(game, plan, listed, list, p =>
                {
                    lock (preparingLock)
                    {
                        bool news = Math.Floor(p) != Math.Floor(mine.Percent);
                        mine.Percent = Math.Max(mine.Percent, p);
                        if (!news || told.ElapsedMilliseconds < 250) return;
                        told.Restart();
                    }
                    SendPreparing(mine, id);
                }, mine.Stop.Token, whole);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { LauncherLog.Write("effects: " + e); }
            bool open;
            lock (preparingLock) { preparing = null; open = mine.Play && (mine.Skip || !mine.Stop.IsCancellationRequested); }
            SendPreparing(null, id);
            mine.Stop.Dispose();
            if (open) OpenPrepared(id);
        });
        return true;
    }

    /// <summary>Xenoblade 2 just installed: ready by the time someone presses Play, as the other two.</summary>
    void PrepareTwoAhead()
    {
        if (!install.IsReadyToPlay || playing || setupRunning || dlssRunning || shaderRunning || updateApplying || GameRunner.IsGameRunning()) return;
        try
        {
            GameRunner.SyncPresetToIni(install, config, hardware);
            Prepare("xc2", play: false);
        }
        catch (Exception e) { LauncherLog.Write("effects after setup: " + e.Message); }
    }

    /// <summary>Nothing that changes the files of Xenoblade 2 goes on while it runs, or while its effects are compiled: there the engine is open too.</summary>
    void NeedTwoClosed()
    {
        if (PreparingTitle == "xc2") throw new InvalidOperationException("Espere a operação atual terminar.");
        if (playing || GameRunner.IsGameRunning()) throw new InvalidOperationException("Feche o jogo primeiro.");
    }

    void OpenPrepared(string id)
    {
        if (id != "xc2") { CollectionCommand(new System.Text.Json.Nodes.JsonObject { ["t"] = "collection", ["action"] = "play", ["id"] = id, ["now"] = true }); return; }
        try { LaunchGame(prepared: true); }
        catch (Exception e) { LauncherLog.Write("play after the effects: " + e.Message); Toast(e.Message, isError: true); }
    }

    /// <summary>skip: the game opens now, and the effects still missing are compiled as they appear.</summary>
    void StopPreparing(bool skip)
    {
        lock (preparingLock)
            if (preparing is { } now)
            {
                if (skip) now.Play = now.Skip = true; else now.Play = false;
                now.Stop.Cancel();
            }
    }
}
