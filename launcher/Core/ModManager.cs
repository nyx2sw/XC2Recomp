using System.IO.Compression;
using System.Text.Json;

namespace XC2.Core;

public sealed record ResourcePackInfo(
    string Id,
    string Name,
    string FolderPath,
    int FileCount,
    long SizeBytes,
    bool IsActive,
    string Kind, // "localization" | "ptbr_archive" | "user_mod"
    string? Version = null,
    int? LanguageId = null,
    bool JpNames = false,
    string? SourceUrl = null,
    bool PreservesPcMenu = false
);

public sealed record ModsOverview(
    string ActiveResourcePack,
    string LocalizationDir,
    ResourcePackInfo[] InstalledPacks,
    ResourcePackInfo[] AvailableTranslations,
    ResourcePackInfo[] UserMods,
    DlcAddonInfo[] Addons
);

public sealed class ModManager
{
    readonly InstallStatus install;

    public ModManager(InstallStatus install) => this.install = install;

    sealed record PackManifestMeta(
        string? DisplayName,
        string? Version,
        int? LanguageId,
        bool JpNames,
        string? SourceUrl,
        bool PreservesPcMenu
    );

    public ModsOverview Inspect()
    {
        var ini = IniSettings.Load(install.IniPath);
        var active = ini.Get("Display", "resource_pack", "");

        var installed = new List<ResourcePackInfo>();
        if (Directory.Exists(install.LocalizationDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(install.LocalizationDir).OrderBy(d => d))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(id) || id.StartsWith('.')) continue;

                var meta = ReadPackManifest(dir);
                var (cnt, bytes) = MeasureDir(dir);
                bool jpNames = meta.JpNames ||
                               id.Equals("pt-br-jp", StringComparison.OrdinalIgnoreCase) ||
                               id.Equals("en-unburger", StringComparison.OrdinalIgnoreCase);

                installed.Add(new ResourcePackInfo(
                    Id: id,
                    Name: FormatPackName(id, meta.DisplayName),
                    FolderPath: dir,
                    FileCount: cnt,
                    SizeBytes: bytes,
                    IsActive: id.Equals(active, StringComparison.OrdinalIgnoreCase),
                    Kind: "localization",
                    Version: meta.Version,
                    LanguageId: meta.LanguageId,
                    JpNames: jpNames,
                    SourceUrl: meta.SourceUrl,
                    PreservesPcMenu: meta.PreservesPcMenu
                ));
            }
        }

        var translations = new List<ResourcePackInfo>();
        var userMods = new List<ResourcePackInfo>();
        var modsRoot = Directory.Exists(Path.Combine(install.ProjectRoot, "mods"))
            ? Path.Combine(install.ProjectRoot, "mods")
            : Path.Combine(install.ProjectRoot, "work", "user_mods");
        if (Directory.Exists(modsRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(modsRoot).OrderByDescending(d => d))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(id) || id.StartsWith('.')) continue;
                var (cnt, bytes) = MeasureDir(dir);
                userMods.Add(new ResourcePackInfo(id, id, dir, cnt, bytes, false, "user_mod"));
            }
        }

        return new ModsOverview(
            ActiveResourcePack: active,
            LocalizationDir: install.LocalizationDir,
            InstalledPacks: installed.ToArray(),
            AvailableTranslations: translations.ToArray(),
            UserMods: userMods.ToArray(),
            Addons: install.Addons
        );
    }

    public bool IsJpNamesPack(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId)) return false;
        if (packId.Equals("pt-br-jp", StringComparison.OrdinalIgnoreCase) ||
            packId.Equals("en-unburger", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var packDir = Path.Combine(install.LocalizationDir, packId);
        return ReadPackManifest(packDir).JpNames;
    }

    public void SetActiveResourcePack(string packId)
    {
        if (GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo antes de alterar o pacote de recursos.");

        PackManifestMeta? meta = null;
        if (!string.IsNullOrEmpty(packId))
        {
            var target = Path.Combine(install.LocalizationDir, packId);
            if (!Directory.Exists(target))
                throw new DirectoryNotFoundException($"Pacote '{packId}' não encontrado em localization/.");
            meta = ReadPackManifest(target);
        }

        var ini = IniSettings.Load(install.IniPath);
        ini.Set("Display", "resource_pack", packId);
        if (string.IsNullOrEmpty(packId))
            ini.Set("Display", "language", "1");
        else if (meta?.LanguageId is int langId)
            ini.Set("Display", "language", langId.ToString());
        else if (packId.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
            ini.Set("Display", "language", "17");
        else if (packId.Equals("en-unburger", StringComparison.OrdinalIgnoreCase))
            ini.Set("Display", "language", "0");

        ini.SaveAtomic();
        LauncherLog.Write($"mods: resource_pack set to '{packId}' (language={ini.Get("Display", "language", "1")})");
    }

    /// <summary>
    /// Safely installs a dropped folder or .zip into xenoblade2_data/localization/&lt;name&gt;/romfs without touching hardlinked ARD files.
    /// Automatically converts Switch 2 LayeredFS BDAT mods (such as Xenoblade-2-Unburger) into zero-copy bf2.arh + bf2.ard.append overlays.
    /// </summary>
    public ResourcePackInfo InstallDroppedPack(string sourcePath)
    {
        if (GameRunner.IsGameRunning())
            throw new InvalidOperationException("Feche o jogo antes de instalar mods ou traduções.");

        Directory.CreateDirectory(install.LocalizationDir);

        if (File.Exists(sourcePath) && sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using (var zip = ZipFile.OpenRead(sourcePath))
            {
                var spec = ArhOverlayBuilder.DetectFromZip(zip, Path.GetFileName(sourcePath));
                if (spec != null)
                {
                    var built = ArhOverlayBuilder.BuildFromZip(install, zip, spec);
                    var (ocnt, obytes) = MeasureDir(built.PackDir);
                    LauncherLog.Write($"mods: converted zip '{built.PackId}' ({built.ReplacedFiles} ARH entries, {obytes:N0} B)");
                    return new ResourcePackInfo(
                        Id: built.PackId,
                        Name: built.DisplayName,
                        FolderPath: built.PackDir,
                        FileCount: ocnt,
                        SizeBytes: obytes,
                        IsActive: false,
                        Kind: "localization",
                        Version: spec.Version,
                        LanguageId: built.LanguageId,
                        JpNames: built.JpNames,
                        SourceUrl: spec.SourceUrl,
                        PreservesPcMenu: built.PreservesPcMenu
                    );
                }
            }

            string packId = ArhOverlayBuilder.SanitizePackId(Path.GetFileNameWithoutExtension(sourcePath));
            string destRoot = Path.Combine(install.LocalizationDir, packId);
            string destRomfs = Path.Combine(destRoot, "romfs");
            var tempDir = Path.Combine(install.LocalizationDir, $".tmp_{packId}_{Environment.ProcessId}");
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            try
            {
                ExtractZipSafe(sourcePath, tempDir);
                var contentSrc = FindRomfsRoot(tempDir);
                if (Directory.Exists(destRoot)) Directory.Delete(destRoot, true);
                Directory.CreateDirectory(destRomfs);
                CopyDirectorySafe(contentSrc, destRomfs);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }

            var meta = ReadPackManifest(destRoot);
            var (cnt, bytes) = MeasureDir(destRoot);
            LauncherLog.Write($"mods: installed pack '{packId}' ({cnt} files, {bytes:N0} B)");
            return new ResourcePackInfo(packId, FormatPackName(packId, meta.DisplayName), destRoot, cnt, bytes, false, "localization",
                meta.Version, meta.LanguageId, meta.JpNames, meta.SourceUrl, meta.PreservesPcMenu);
        }

        if (Directory.Exists(sourcePath))
        {
            var spec = ArhOverlayBuilder.DetectFromDirectory(sourcePath);
            if (spec != null)
            {
                var built = ArhOverlayBuilder.BuildFromDirectory(install, spec);
                var (ocnt, obytes) = MeasureDir(built.PackDir);
                LauncherLog.Write($"mods: converted folder '{built.PackId}' ({built.ReplacedFiles} ARH entries, {obytes:N0} B)");
                return new ResourcePackInfo(
                    Id: built.PackId,
                    Name: built.DisplayName,
                    FolderPath: built.PackDir,
                    FileCount: ocnt,
                    SizeBytes: obytes,
                    IsActive: false,
                    Kind: "localization",
                    Version: spec.Version,
                    LanguageId: built.LanguageId,
                    JpNames: built.JpNames,
                    SourceUrl: spec.SourceUrl,
                    PreservesPcMenu: built.PreservesPcMenu
                );
            }

            string packId = ArhOverlayBuilder.SanitizePackId(new DirectoryInfo(sourcePath).Name);
            string destRoot = Path.Combine(install.LocalizationDir, packId);
            string destRomfs = Path.Combine(destRoot, "romfs");
            var contentSrc = FindRomfsRoot(sourcePath);
            if (Directory.Exists(destRoot)) Directory.Delete(destRoot, true);
            Directory.CreateDirectory(destRomfs);
            CopyDirectorySafe(contentSrc, destRomfs);

            var meta = ReadPackManifest(destRoot);
            var (cnt, bytes) = MeasureDir(destRoot);
            LauncherLog.Write($"mods: installed pack '{packId}' ({cnt} files, {bytes:N0} B)");
            return new ResourcePackInfo(packId, FormatPackName(packId, meta.DisplayName), destRoot, cnt, bytes, false, "localization",
                meta.Version, meta.LanguageId, meta.JpNames, meta.SourceUrl, meta.PreservesPcMenu);
        }

        throw new InvalidOperationException("Arraste uma pasta de mod/tradução ou um arquivo .zip.");
    }

    static void ExtractZipSafe(string zipPath, string destDir)
    {
        string fullDest = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(destDir);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            string norm = ArhOverlayBuilder.ValidateAndNormalizeArchivePath(entry.FullName);
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\') || string.IsNullOrEmpty(norm))
                continue;

            string outPath = Path.GetFullPath(Path.Combine(destDir, norm.Replace('/', Path.DirectorySeparatorChar)));
            if (!outPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Caminho inseguro fora do diretório destino: {entry.FullName}");

            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            entry.ExtractToFile(outPath, overwrite: true);
        }
    }

    static PackManifestMeta ReadPackManifest(string packDir)
    {
        try
        {
            string path = Path.Combine(packDir, "manifest.json");
            if (!File.Exists(path)) return new PackManifestMeta(null, null, null, false, null, false);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;

            string? displayName = root.TryGetProperty("display_name", out var dn) && dn.ValueKind == JsonValueKind.String
                ? dn.GetString() : null;
            string? version = root.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.String
                ? ver.GetString() : null;
            int? languageId = root.TryGetProperty("language", out var lang) && lang.TryGetInt32(out int lid)
                ? lid : null;
            bool jpNames = root.TryGetProperty("jp_names", out var jp) && jp.ValueKind == JsonValueKind.True;
            string? sourceUrl = root.TryGetProperty("source_url", out var su) && su.ValueKind == JsonValueKind.String
                ? su.GetString() : null;
            bool preservesPcMenu = root.TryGetProperty("preserves_pc_menu", out var pm) && pm.ValueKind == JsonValueKind.True;

            return new PackManifestMeta(displayName, version, languageId, jpNames, sourceUrl, preservesPcMenu);
        }
        catch
        {
            return new PackManifestMeta(null, null, null, false, null, false);
        }
    }

    static string FindRomfsRoot(string dir)
    {
        var direct = Path.Combine(dir, "romfs");
        if (Directory.Exists(direct)) return direct;
        var subs = Directory.GetDirectories(dir);
        if (subs.Length == 1 && Directory.GetFiles(dir).Length == 0)
        {
            var nested = Path.Combine(subs[0], "romfs");
            return Directory.Exists(nested) ? nested : subs[0];
        }
        return dir;
    }

    static void CopyDirectorySafe(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.EnumerateFiles(src))
        {
            var target = Path.Combine(dst, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }
        foreach (var sub in Directory.EnumerateDirectories(src))
        {
            CopyDirectorySafe(sub, Path.Combine(dst, Path.GetFileName(sub)));
        }
    }

    static (int Count, long Bytes) MeasureDir(string dir)
    {
        int cnt = 0; long bytes = 0;
        try
        {
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                cnt++;
                bytes += fi.Length;
            }
        }
        catch { }
        return (cnt, bytes);
    }

    public static string FormatPackName(string id, string? manifestDisplayName = null)
    {
        if (!string.IsNullOrWhiteSpace(manifestDisplayName))
            return manifestDisplayName;

        return id.ToLowerInvariant() switch
        {
            "ptbr" or "pt-br" or "pt_br" => "Tradução Português do Brasil (PT-BR)",
            "pt-br-jp" or "pt_br_jp" or "ptbr-jp" => "Tradução PT-BR (Nomes Originais JP)",
            "en-unburger" or "en_unburger" => "English — Unburger (Retradução JP)",
            _ => id.Replace('_', ' ').Replace('-', ' ')
        };
    }
}
