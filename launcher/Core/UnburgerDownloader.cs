using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace XC2.Core;

public sealed record UnburgerProgress(
    string Stage,
    double Percent,
    string Detail,
    bool IsDone = false,
    bool IsError = false
);

public sealed record UnburgerInstallResult(
    bool Success,
    string PackId,
    string DisplayName,
    string Version,
    int ReplacedFiles,
    long AppendSizeBytes,
    bool PreservesPcMenu,
    string ReleaseUrl
);

/// <summary>
/// On-demand downloader for the official Xenoblade-2-Unburger (Switch 2 Edition) release.
/// Fetches directly from rsc-pl/Xenoblade-2-Unburger on GitHub when explicitly requested by the user
/// (never redistributes third-party translation assets with XC2Recomp) and builds a local non-destructive
/// bf2.arh + bf2.ard.append overlay using the player's own romfs.
/// </summary>
public static class UnburgerDownloader
{
    public const string OfficialRepoSlug = "rsc-pl/Xenoblade-2-Unburger";
    public const string OfficialRepoUrl = "https://github.com/rsc-pl/Xenoblade-2-Unburger";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/rsc-pl/Xenoblade-2-Unburger/releases/latest";
    const long MaxDownloadBytes = 100L * 1024 * 1024;

    static readonly HttpClient Http = CreateHttpClient();

    static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XC2Recomp-Launcher/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<UnburgerInstallResult> DownloadAndInstallLatestAsync(
        InstallStatus install,
        Action<UnburgerProgress>? onProgress,
        CancellationToken ct,
        string? apiUrlOverride = null,
        HttpMessageHandler? httpHandlerOverride = null)
    {
        if (GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo antes de baixar ou instalar o Xenoblade 2 Unburger.");

        string baseArh = Path.Combine(install.RomfsDir, "bf2.arh");
        string baseArd = Path.Combine(install.RomfsDir, "bf2.ard");
        if (!install.HasRomfs || !File.Exists(baseArh) || !File.Exists(baseArd))
            throw new InvalidOperationException("Instale o arquivo .nup da Switch 2 Edition 3.0.1 primeiro.");

        bool allowLoopback = !string.IsNullOrWhiteSpace(apiUrlOverride);
        string apiUrl = string.IsNullOrWhiteSpace(apiUrlOverride) ? LatestReleaseApiUrl : apiUrlOverride;

        using var customClient = httpHandlerOverride != null ? new HttpClient(httpHandlerOverride, disposeHandler: false) : null;
        if (customClient != null)
        {
            customClient.Timeout = TimeSpan.FromMinutes(5);
            customClient.DefaultRequestHeaders.UserAgent.ParseAdd("XC2Recomp-Launcher/1.0");
            customClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }
        var client = customClient ?? Http;

        onProgress?.Invoke(new UnburgerProgress(
            "Consultando GitHub",
            2,
            $"Consultando a release mais recente em {OfficialRepoSlug}..."));

        using var apiReq = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        using var apiResp = await client.SendAsync(apiReq, ct);
        if (apiResp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new InvalidOperationException(
                "Limite de requisições da API do GitHub atingido no momento. " +
                "Baixe o arquivo Switch2 .zip manualmente em github.com/rsc-pl/Xenoblade-2-Unburger/releases e arraste para a janela.");
        }
        apiResp.EnsureSuccessStatusCode();

        string releaseJson = await apiResp.Content.ReadAsStringAsync(ct);
        var (tagName, releaseUrl, assetName, downloadUrl, declaredSize) = ParseLatestSwitch2Asset(releaseJson, allowLoopback);

        string tempZip = Path.Combine(
            Path.GetTempPath(),
            $"xc2_unburger_{Environment.ProcessId}_{Guid.NewGuid():N}.zip.tmp");

        try
        {
            onProgress?.Invoke(new UnburgerProgress(
                "Baixando Unburger (Switch 2)",
                6,
                $"Baixando {assetName} ({tagName})..."));

            using var dlReq = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            using var dlResp = await client.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, ct);
            if (dlResp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                throw new InvalidOperationException(
                    "Limite de download do GitHub atingido. Baixe o Switch2 .zip pelo navegador e arraste para a aba Mods.");
            }
            dlResp.EnsureSuccessStatusCode();

            long total = dlResp.Content.Headers.ContentLength ?? declaredSize;
            if (total > MaxDownloadBytes)
                throw new InvalidDataException($"Tamanho inesperado do arquivo Unburger ({total:N0} B).");

            await using (var net = await dlResp.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true))
            {
                var buffer = new byte[65536];
                long received = 0;
                long lastTick = Environment.TickCount64;
                int read;
                while ((read = await net.ReadAsync(buffer, ct)) > 0)
                {
                    received += read;
                    if (received > MaxDownloadBytes)
                        throw new InvalidDataException("Download excedeu o limite máximo permitido para o pacote Unburger.");
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);

                    long now = Environment.TickCount64;
                    if (now - lastTick >= 100)
                    {
                        lastTick = now;
                        double pct = total > 0 ? 6.0 + (double)received / total * 54.0 : 32.0;
                        string detail = total > 0
                            ? $"Baixando {assetName}… {received / 1048576.0:F2} / {total / 1048576.0:F2} MiB"
                            : $"Baixando {assetName}… {received / 1048576.0:F2} MiB";
                        onProgress?.Invoke(new UnburgerProgress("Baixando Unburger (Switch 2)", pct, detail));
                    }
                }
            }

            onProgress?.Invoke(new UnburgerProgress(
                "Construindo overlay local",
                62,
                $"Convertendo arquivos BDAT ({tagName}) preservando bf2.ard original..."));

            OverlayBuildResult built = await Task.Run(() =>
            {
                using var zip = ZipFile.OpenRead(tempZip);
                var spec = ArhOverlayBuilder.DetectFromZip(zip, assetName)
                    ?? throw new InvalidDataException($"O arquivo {assetName} não contém o layout Switch 2 esperado (romfs/ub/*.bdat).");

                return ArhOverlayBuilder.BuildFromZip(
                    install,
                    zip,
                    spec,
                    overrideVersion: tagName,
                    overrideSourceUrl: releaseUrl,
                    onProgress: (frac, msg) =>
                    {
                        double pct = 62.0 + Math.Clamp(frac, 0.0, 1.0) * 36.0;
                        onProgress?.Invoke(new UnburgerProgress("Construindo overlay local", pct, msg));
                    },
                    ct: ct);
            }, ct);

            LauncherLog.Write(
                $"unburger: installed {built.PackId} {tagName} ({built.ReplacedFiles} files, " +
                $"{built.AppendSizeBytes:N0} B append, pc_menu={built.PreservesPcMenu})");

            string menuMsg = built.PreservesPcMenu ? " · Menu PC preservado" : "";
            string doneDetail = $"{built.DisplayName} ({tagName}) pronto ({built.ReplacedFiles:N0} BDATs{menuMsg}).";
            onProgress?.Invoke(new UnburgerProgress("Concluído", 100, doneDetail, IsDone: true));

            return new UnburgerInstallResult(
                Success: true,
                PackId: built.PackId,
                DisplayName: built.DisplayName,
                Version: tagName,
                ReplacedFiles: built.ReplacedFiles,
                AppendSizeBytes: built.AppendSizeBytes,
                PreservesPcMenu: built.PreservesPcMenu,
                ReleaseUrl: releaseUrl);
        }
        finally
        {
            TryDeleteFile(tempZip);
        }
    }

    static (string TagName, string ReleaseUrl, string AssetName, string DownloadUrl, long Size) ParseLatestSwitch2Asset(
        string json,
        bool allowLoopback)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "latest" : "latest";
        string htmlUrl = root.TryGetProperty("html_url", out var htmlEl) && Uri.TryCreate(htmlEl.GetString(), UriKind.Absolute, out var hUri)
            ? hUri.ToString()
            : OfficialRepoUrl + "/releases";

        if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("A release do GitHub não retornou lista de arquivos.");

        foreach (var asset in assetsEl.EnumerateArray())
        {
            string name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
            if (!name.Contains("Switch2", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                continue;

            string dl = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() ?? "" : "";
            if (!Uri.TryCreate(dl, UriKind.Absolute, out var dlUri))
                continue;
            bool isHttps = dlUri.Scheme == Uri.UriSchemeHttps;
            bool isLocalHttp = allowLoopback && dlUri.Scheme == Uri.UriSchemeHttp && dlUri.IsLoopback;
            if (!isHttps && !isLocalHttp)
                continue;

            long size = asset.TryGetProperty("size", out var szEl) && szEl.TryGetInt64(out long s) ? s : 0;
            return (tag, htmlUrl, name, dlUri.ToString(), size);
        }

        throw new InvalidDataException(
            $"Nenhum pacote Switch 2 (.zip) encontrado na release {tag} de {OfficialRepoSlug}.");
    }

    static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
