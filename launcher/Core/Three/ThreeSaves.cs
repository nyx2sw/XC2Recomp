namespace XC2.Core;

/// <summary>Brings saves of Xenoblade 3 from a folder. What was there before is moved to a copy, never lost.</summary>
public static class ThreeSaves
{
    public sealed record Found(string Folder, string Name, string Date, int Count);
    static readonly string[] Third = ["bf3game", "bf3dlc", "bf3system"], First = ["bfsgame", "bfsmeria", "bfssystem"];

    static bool Ours(FileInfo f, bool one) => (one ? First : Third).Any(p => f.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) &&
        f.Extension.ToLowerInvariant() is ".sav" or ".tmb" && f.Length is > 0 and < 16 << 20 && f.LinkTarget == null;
    static FileInfo[] In(string folder, bool one = false) => new DirectoryInfo(folder).EnumerateFiles(one ? "bfs*" : "bf3*").Where(f => Ours(f, one)).ToArray();
    static bool Slot(FileInfo f) => f.Extension.Equals(".sav", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith("bf3system", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith("bfssystem", StringComparison.OrdinalIgnoreCase);
    static string Home(string game, bool one = false) => Path.Combine(game, one ? "xenoblade1_data" : "xenoblade3_data", "save", "user");

    public static int Count(string game) => Directory.Exists(Home(game)) ? In(Home(game)).Count(Slot) : 0;

    /// <summary>Saves the usual emulators keep on this computer.</summary>
    public static Found[] Detect()
    {
        var list = new List<Found>();
        foreach (var root in SaveManager.EmulatorRoots().Where(Directory.Exists))
            try
            {
                foreach (var folder in Directory.EnumerateFiles(root, "bf3*.sav", SearchOption.AllDirectories).Select(f => Path.GetDirectoryName(f)!).Distinct())
                    if (In(folder).Where(Slot).ToArray() is { Length: > 0 } s)
                        list.Add(new(folder, SaveManager.InferEmulatorName(folder), s.Max(f => f.LastWriteTime).ToString(Lang.DateTime, Lang.Culture), s.Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LauncherLog.Write("saves of 3: " + ex.Message); }
        return [.. list.OrderByDescending(x => x.Count)];
    }

    public static int Import(string game, string from, bool one = false)
    {
        string source = File.Exists(from) ? Path.GetDirectoryName(from)! : from, home = Home(game, one);
        if (!Directory.Exists(source)) throw new InvalidOperationException("Pasta indisponível.");
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), PlatformFiles.PathComparison)) throw new InvalidOperationException("Esses saves já são os do jogo.");
        var files = In(source, one);
        if (!files.Any(Slot))
        {
            // a folder one or two levels above is what people usually pick
            source = Directory.EnumerateFiles(source, one ? "bfs*.sav" : "bf3*.sav", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
                .Select(f => Path.GetDirectoryName(f)!).Distinct().FirstOrDefault(d => In(d, one).Any(Slot)) ?? throw new InvalidOperationException("Não há save do Xenoblade Chronicles 3 nessa pasta.");
            files = In(source, one);
        }
        Directory.CreateDirectory(home);
        var old = In(home, one);
        if (old.Length > 0)
        {
            string keep = Path.Combine(game, one ? "xenoblade1_data" : "xenoblade3_data", "save", "antes-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(keep);
            foreach (var f in old) f.CopyTo(Path.Combine(keep, f.Name));
            foreach (var f in old) f.Delete();
        }
        foreach (var f in files)
        {
            string to = Path.Combine(home, f.Name.ToLowerInvariant());
            f.CopyTo(to + ".part", true); File.Move(to + ".part", to, true);
        }
        LauncherLog.Write($"saves of 3: {files.Length} files from {source}");
        return files.Count(Slot);
    }
}
