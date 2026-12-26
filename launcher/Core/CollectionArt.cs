using System.Security.Cryptography;

namespace XC2.Core;

/// <summary>
/// The three pictures and the three logos of the first screen. They are Nintendo's and do not come with the launcher: a computer
/// without them gets them once from Nintendo's own pages, and only those exact files are accepted. Nothing about the person or the
/// computer is sent, and with no internet the screen simply shows the names.
/// </summary>
public static class CollectionArt
{
    const string Site = "https://www.nintendo.com/jp/switch/";
    public static readonly (string Name, string Page, int Size, string Sha256)[] Files =
    [
        ("1.jpg", "aubqa/assets/images/top/bg01.jpg", 624368, "8c6612036a850c7559dd0425dc0a0c2586594b3158f507fa799050884598f800"),
        ("2.jpg", "adena/assets/img/top/hero_top_bg.jpg", 469769, "478946ac776958c04622a1b2261b84dfa9d8b3a159a39d0a75bb620b25995125"),
        ("3.jpg", "az3ha/assets/img/top/mv.jpg", 789631, "dd7bcb97f9c58bf7802c67951723c316bfba95f79bbe12553cd348da571f3763"),
        ("1l.png", "aubqa/assets/images/logo.png", 86160, "00da2d20a0078c9cded06b88a49a3800b1fee680054486c12bfdef42f6e65d77"),
        ("2l.png", "adena/assets/img/top/hero_logo.png", 107111, "404e65e88a1a4ff36c49c92e95b7994211517384d8b095293ce6c6ddfd31800c"),
        ("3l.png", "az3ha/assets/img/top/logo.png", 144408, "1ad94d049c2b419ed65756245163554fb2f90b7572702c273690557394a5fd49"),
    ];

    static readonly SemaphoreSlim one = new(1, 1);
    static DateTime tried;

    public static bool Complete(string folder) => Files.All(f => File.Exists(Path.Combine(folder, f.Name)));

    /// <summary>Brings what is missing. True when something arrived. Never throws, and asks at most once a minute.</summary>
    public static async Task<bool> EnsureAsync(string folder, HttpMessageHandler? through = null, CancellationToken ct = default)
    {
        if (Complete(folder) || !await one.WaitAsync(0, ct)) return false;
        try
        {
            if (through == null && DateTime.UtcNow - tried < TimeSpan.FromMinutes(1)) return false;
            tried = DateTime.UtcNow;
            using var http = new HttpClient(through ?? new HttpClientHandler { AllowAutoRedirect = false }, through == null) { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("launcher/1.0");
            var got = await Task.WhenAll(Files.Where(f => !File.Exists(Path.Combine(folder, f.Name))).Select(f => Bring(http, folder, f, ct)));
            return got.Any(x => x);
        }
        catch (Exception ex) { LauncherLog.Write("pictures: " + ex.Message); return false; }
        finally { one.Release(); }
    }

    static async Task<bool> Bring(HttpClient http, string folder, (string Name, string Page, int Size, string Sha256) f, CancellationToken ct)
    {
        try
        {
            using var answer = await http.GetAsync(Site + f.Page, HttpCompletionOption.ResponseHeadersRead, ct);
            answer.EnsureSuccessStatusCode();
            await using var from = await answer.Content.ReadAsStreamAsync(ct);
            var bytes = new byte[f.Size + 1]; // one more than it should have: a longer file is noticed, not read
            int n = await from.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
            if (n != f.Size || !Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, n))).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("not the expected file");
            Directory.CreateDirectory(folder);
            string to = Path.Combine(folder, f.Name), temp = $"{to}.{Environment.ProcessId}.part";
            await File.WriteAllBytesAsync(temp, bytes[..n], ct);
            File.Move(temp, to, true);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            LauncherLog.Write($"pictures: {f.Name}: {ex.Message}");
            return false;
        }
    }
}
