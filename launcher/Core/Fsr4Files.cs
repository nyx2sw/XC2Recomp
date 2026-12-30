using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace XC2.Core;

/// <summary>
/// AMD FSR 4: the two signed libraries of the FidelityFX SDK for Vulkan, taken from AMD's own GitHub when the person picks
/// FSR 4, never carried by the launcher. The address names one release and each file is compared with that release's
/// SHA-256, so another file never gets next to the game. Without them the engine uses its own FSR 3.1.
/// </summary>
public static class Fsr4Files
{
    const string From = "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/v2.4.0/Kits/FidelityFX/signedbin/";
    static readonly (string Name, long Size, string Sha)[] Files =
    [
        ("amd_fidelityfx_upscaler_vk.dll", 36135696, "4a7e895af6e0b615d40a84d59eb8c2b1054ad91cdd0c739567940270d51bdab7"),
        ("amd_fidelityfx_loader_vk.dll", 39184, "38a56a01fb3565c0757d9f5c1e4e69de4b65e5f2e5769b323b200dc1f142bab9")
    ];

    /// <summary>The main card is one AMD has a model for: RX 6000, 7000, 9000 and the graphics of recent Ryzens.</summary>
    public static bool Card { get; private set; }
    public static void Look(string vendor, string name) => Card = Offered(vendor, name) || Environment.GetEnvironmentVariable("XC_LAUNCHER_FSR4") == "1";
    public static bool Offered(string vendor, string name) => !PlatformFiles.IsLinux && vendor == "AMD" &&
        !Regex.IsMatch(name, @"\bRX\s*[45]\d{2}\b|\bRX\s*5\d{3}|\bVEGA\b|\bR[579]\s|\bHD\s*\d|\bPRO\s*(WX|DUO|SSG)|\bFURY\b", RegexOptions.IgnoreCase);

    public static bool Picked(string? upscale) => upscale?.StartsWith("fsr4", StringComparison.Ordinal) == true;
    public static bool Ready(string folder) => Files.All(f => new FileInfo(Path.Combine(folder, f.Name)) is { Exists: true } i && i.Length == f.Size);

    /// <summary>The engine's own question, by name alone: with both beside it, it opens an AMD card with what FSR 4 needs.</summary>
    public static bool Beside(string folder) => Files.All(f => File.Exists(Path.Combine(folder, f.Name)));

    static bool Same(string file, string sha)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(s)) == sha;
    }

    /// <summary>Puts them in the folder: from another of the games when they are there, or from AMD.</summary>
    public static async Task Fetch(string folder, IEnumerable<string> others, Action<int> percent, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("XenobladeLauncher/1.0");
        long all = Files.Sum(f => f.Size), had = 0;
        foreach (var (name, size, sha) in Files)
        {
            string to = Path.Combine(folder, name), part = to + ".part";
            if (File.Exists(to) && new FileInfo(to).Length == size && Same(to, sha)) { had += size; continue; }
            try
            {
                if (others.Select(o => Path.Combine(o, name)).FirstOrDefault(o => File.Exists(o) && new FileInfo(o).Length == size) is { } near) File.Copy(near, part, true);
                else
                {
                    using var answer = await http.GetAsync(From + name, HttpCompletionOption.ResponseHeadersRead, ct);
                    answer.EnsureSuccessStatusCode();
                    await using var net = await answer.Content.ReadAsStreamAsync(ct);
                    await using var file = File.Create(part);
                    var block = new byte[131072];
                    long got = 0;
                    for (int n; (n = await net.ReadAsync(block, ct)) > 0;)
                    {
                        if ((got += n) > size) throw new InvalidDataException(name + ": larger than AMD's");
                        await file.WriteAsync(block.AsMemory(0, n), ct);
                        percent((int)((had + got) * 100 / all));
                    }
                }
                if (new FileInfo(part).Length != size || !Same(part, sha)) throw new InvalidDataException(name + ": not the file AMD published");
                File.Move(part, to, true);
                had += size;
            }
            finally { try { File.Delete(part); } catch { } }
        }
        LauncherLog.Write("fsr4: AMD's libraries in " + folder);
    }
}
