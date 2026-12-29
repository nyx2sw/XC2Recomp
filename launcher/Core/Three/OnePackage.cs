using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XC3.Core;
using Pack = XC3.Core.NupArchive;

namespace XC2.Core;

/// <summary>
/// Xenoblade Chronicles: Definitive Edition, Switch 2 Edition, out of its .nup. The file carries three packages: the Switch 2 program, the
/// game's data as add-on 1, and the whole Switch 1 game, whose program files have the same names. That last one is never touched.
/// </summary>
public static class OnePackage
{
    public const ulong Program = 0x0400FF500E34A001UL, Content = 0x0100FF500E34B001UL;
    public const string Version = "2.0.0", Image = "addons/0100ff500e34b001.romfs", StateFile = "install-state.json";
    static readonly string[] Modules = ["main", "main.npdm", "rtld", "sdk", "subsdk0", "subsdk1", "subsdk2", "subsdk3"];
    sealed record State(string Toc, Dictionary<string, string> Files);

    static Pack.PackageRec Find(Pack nup, ulong id) => nup.GetPackages().Where(p => p.TitleId == id).Cast<Pack.PackageRec?>().FirstOrDefault()
        ?? throw new InvalidOperationException(id == Program ? "Esse arquivo não é o Xenoblade Chronicles do Switch 2." : "O arquivo do jogo está incompleto.");

    // Where each file of the program goes. The console's own DLSS and CUDA modules stay aside: the engine does their work.
    static IEnumerable<(Pack.FileRec File, string To)> Plan(Pack nup, Pack.PackageRec program)
    {
        foreach (var e in nup.EnumerateFilesRecursive(program.RootDirIndex))
        {
            string p = e.RelativePath;
            if (p.StartsWith("exefs/")) yield return (e.File, (p is "exefs/subsdk1" or "exefs/subsdk2" ? "exefs_host_bypass/" : "exefs/") + p["exefs/".Length..]);
            else if (p.StartsWith("romfs/")) yield return (e.File, p);
            else if (p == "control/control.nacp") yield return (e.File, "control.nacp");
        }
    }

    /// <summary>Reads the index only. Says the version and how many bytes the game takes on the disk.</summary>
    public static (string Version, long Bytes) Inspect(string path, IEnumerable<string>? zstd)
    {
        using var nup = Pack.Open(path, zstd);
        var program = Find(nup, Program);
        var here = nup.EnumerateFilesRecursive(program.RootDirIndex).ToDictionary(e => e.RelativePath, e => e.File);
        if (Modules.Any(m => !here.ContainsKey("exefs/" + m)) || !here.TryGetValue("control/control.nacp", out var nacp)) throw new InvalidOperationException("O arquivo do jogo está incompleto.");
        var control = nup.ExtractFileToBytes(nacp.Index, out _);
        string version = Encoding.ASCII.GetString(control, 0x3060, 16).TrimEnd('\0');
        if (version != Version) throw new InvalidOperationException($"Esse arquivo é da versão {version}. É preciso a {Version}.");
        var content = Find(nup, Content);
        long bytes = nup.EnumerateFilesRecursive(content.RootDirIndex).Sum(e => (long)e.File.RawSize);
        if (bytes < 19L << 30) throw new InvalidOperationException("O arquivo do jogo está incompleto.");
        return (version, bytes + Plan(nup, program).Sum(e => (long)e.File.RawSize));
    }

    /// <summary>progress: what is being done (0 program, 1 data), bytes done and in all. What an interrupted run finished is checked and kept.</summary>
    public static void Install(string path, string data, IEnumerable<string>? zstd, Action<int, long, long> progress, CancellationToken ct)
    {
        using var nup = Pack.Open(path, zstd);
        var program = Find(nup, Program); var content = Find(nup, Content);
        Directory.CreateDirectory(data);
        string stateFile = Path.Combine(data, StateFile);
        State state = new(nup.TocSha256Hex, []);
        try { if (File.Exists(stateFile) && JsonSerializer.Deserialize<State>(File.ReadAllText(stateFile)) is { } kept && kept.Toc == state.Toc) state = kept; } catch (JsonException) { }
        void Save() { File.WriteAllText(stateFile + ".part", JsonSerializer.Serialize(state)); File.Move(stateFile + ".part", stateFile, true); }
        Save();
        var plan = Plan(nup, program).ToArray();
        long all = plan.Sum(p => (long)p.File.RawSize), done = 0;
        foreach (var (file, to) in plan)
        {
            ct.ThrowIfCancellationRequested();
            string at = Pack.SafeCombineUnderRoot(data, to);
            if (!(File.Exists(at) && Hash(at).Equals(file.Sha256Hex, StringComparison.OrdinalIgnoreCase)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                using (var o = File.Create(at + ".part")) nup.ExtractFileToStream(file.Index, o, null, ct);
                File.Move(at + ".part", at, true);
            }
            progress(0, done += (long)file.RawSize, all);
        }
        Subsdk1StubBuilder.BuildFromBypass(Path.Combine(data, "exefs_host_bypass", "subsdk1"), Path.Combine(data, "exefs", "subsdk1"));
        string image = Path.Combine(data, Image);
        long size = nup.EnumerateFilesRecursive(content.RootDirIndex).Sum(e => (long)e.File.RawSize);
        if (File.Exists(image) && state.Files.GetValueOrDefault(Image) == new FileInfo(image).Length.ToString()) { progress(1, size, size); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        File.Delete(image + ".part");
        done = 0;
        var built = nup.BuildAddonRomfs(content.Slot, 1, image + ".part", more => progress(1, done += more, size), ct);
        File.Move(image + ".part", image, true);
        state.Files[Image] = built.SizeBytes.ToString();
        Save();
    }

    static string Hash(string file) { using var f = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(f)); }
}
