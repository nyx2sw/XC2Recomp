using System.Text.Json;
using System.Text.Json.Nodes;
using XC2.Core;

namespace XC2.Launcher;

/// <summary>The games from outside the launcher: a place for each in the Steam library and on the desktop, which open the game at once.</summary>
public sealed partial class Backend
{
    /// <summary>--play and a game: it opens as soon as the page is there, and the launcher leaves when it closes.</summary>
    public string? PlayAtStart { get; init; }
    int playedAtStart;

    string Launcher => Environment.ProcessPath ?? Path.Combine(projectRoot, PlatformFiles.Launcher);
    static string RequestFile => Path.Combine(LauncherPaths.DataDir, "play.request");

    int lookedForUpdate;

    /// <summary>
    /// As soon as the first screen is there. Until 0.7.0 it was only done inside Xenoblade 2, and whoever played the
    /// other two never heard of a new version. Without an answer it asks again a little later, three times at most.
    /// </summary>
    void LookForUpdate()
    {
        if (!config.AutoCheckUpdates || Interlocked.Exchange(ref lookedForUpdate, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            foreach (int wait in new[] { 1, 45, 300 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait));
                await RunUpdateCheckAsync(manual: false);
                if (lastUpdateCheck is { } answer && string.IsNullOrEmpty(answer.Error)) return;
            }
        });
    }

    /// <summary>The first screen's own word of it, which does not need the rest of the page to be running.</summary>
    void SendUpdate(double percent = 0, string? stage = null, string? detail = null)
    {
        if (lastUpdateCheck is { HasUpdate: true } found)
            host.Post(JsonSerializer.Serialize(new
            {
                t = "update",
                tag = found.LatestTag,
                current = found.CurrentVersion,
                name = found.ReleaseName,
                notes = found.ReleaseNotes,
                applying = updateApplying,
                percent = Math.Floor(percent),
                stage = stage ?? "",
                detail = detail ?? ""
            }, JsonOpts));
    }

    void PlayFromOutside()
    {
        if (Interlocked.Exchange(ref playedAtStart, 1) != 0) return;
        if (PlayAtStart == null && (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XC2_LAUNCHER_SHOT")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XC2_UPDATE_API_URL")))) LookForUpdate();
        // another launcher, opened by Steam while this one is open, leaves the name of the game here
        var watch = new System.Threading.Timer(_ => { if (TakeRequest() is { } id) Task.Run(() => OpenFromOutside(id)); }, null, 1500, 1500);
        host.Closing += watch.Dispose;
        if (PlayAtStart is { } first) Task.Run(async () => { await Task.Delay(700); OpenFromOutside(first); });
    }

    static string? TakeRequest()
    {
        try
        {
            if (!File.Exists(RequestFile)) return null;
            string id = File.ReadAllText(RequestFile).Trim();
            bool fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(RequestFile) < TimeSpan.FromSeconds(30);
            File.Delete(RequestFile);
            return fresh && SteamIntegration.GameNames.ContainsKey(id) ? id : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public static void LeaveRequest(string id) { Directory.CreateDirectory(LauncherPaths.DataDir); File.WriteAllText(RequestFile, id); }

    void OpenFromOutside(string id)
    {
        LauncherLog.Write("play from outside: " + id);
        host.Post(JsonSerializer.Serialize(new { t = "open", id }, JsonOpts));
        if (id == "xc2")
            try { LaunchGame(); }
            catch (Exception e) { LauncherLog.Write("play from outside: " + e.Message); Toast(e.Message, isError: true); }
        else CollectionCommand(new JsonObject { ["t"] = "collection", ["action"] = "play", ["id"] = id });
    }

    bool LeaveAfterGame()
    {
        if (PlayAtStart == null) return false;
        host.Close();
        return true;
    }

    // Its icon is the cover of the game
    string? GameProgram(string id) => PlatformFiles.IsLinux ? null : id == "xc2" ? install.ExePath :
        Path.Combine(trilogy!.Inspect(id).Folder, "runtime", id == Trilogy.First ? PlatformFiles.One : PlatformFiles.Three);

    /// <summary>pictures: made by the page out of the art of the first screen, in the sizes Steam asks for.</summary>
    string AddToSteam(string id, JsonNode request)
    {
        if (id is not (Trilogy.First or Trilogy.Third) || !trilogy!.Inspect(id).Installed) throw new InvalidOperationException("Instale o jogo primeiro.");
        var accounts = SteamIntegration.DiscoverAccounts();
        var to = accounts.FirstOrDefault(a => a.UserId == (string?)request["user"]) ?? accounts.FirstOrDefault() ?? throw new InvalidOperationException("Nenhuma conta Steam local encontrada neste PC.");
        string folder = Path.Combine(LauncherPaths.MediaCacheDir, "steam-" + id);
        Directory.CreateDirectory(folder);
        var pictures = new Dictionary<string, string>();
        foreach (var suffix in new[] { "p", "", "_hero", "_logo", "_icon" })
        {
            if ((string?)request["pictures"]?[suffix == "" ? "wide" : suffix.TrimStart('_')] is not { } data || data.IndexOf(',') is var comma && comma < 0) continue;
            var bytes = Convert.FromBase64String(data[(comma + 1)..]);
            if (bytes.Length < 8 || bytes[1] != 'P' || bytes[2] != 'N' || bytes[3] != 'G') continue;
            string file = Path.Combine(folder, "art" + suffix + ".png");
            File.WriteAllBytes(file, bytes);
            pictures[suffix + ".png"] = file;
        }
        string program = Launcher;
        SteamIntegration.AddOrUpdateShortcut(to.ShortcutsPath, to.GridDir, program, Path.GetDirectoryName(program)!, GameProgram(id) ?? pictures.GetValueOrDefault("_icon.png"), null,
            "--play " + id, appName: SteamIntegration.GameNames[id], pictures: pictures);
        return "Adicionado à Steam.";
    }

    static string RemoveFromSteam(string id, string? user)
    {
        var accounts = SteamIntegration.DiscoverAccounts();
        var from = accounts.FirstOrDefault(a => a.UserId == user) ?? accounts.FirstOrDefault() ?? throw new InvalidOperationException("Conta Steam não encontrada.");
        SteamIntegration.RemoveShortcut(from.ShortcutsPath, appName: SteamIntegration.GameNames[id]);
        return "Removido da Steam.";
    }
}
