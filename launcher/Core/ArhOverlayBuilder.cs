using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XC2.Core;

public sealed record Arh1Entry(uint Fid, ulong Offset, uint Size, uint Expanded, uint Flags);

public sealed record OverlayBuildEntry(string VirtualPath, string SourceKey, long UncompressedSize);

public sealed class OverlayBuildSpec
{
    public required string PackId { get; init; }
    public required string DisplayName { get; init; }
    public required string Kind { get; init; }
    public int? LanguageId { get; init; }
    public bool JpNames { get; init; }
    public string? Version { get; init; }
    public string? SourceRepo { get; init; }
    public string? SourceUrl { get; init; }
    public required IReadOnlyList<OverlayBuildEntry> Entries { get; init; }
}

public sealed record OverlayBuildResult(
    string PackId,
    string DisplayName,
    string PackDir,
    int ReplacedFiles,
    long AppendSizeBytes,
    long ArhSizeBytes,
    bool PreservesPcMenu,
    int? LanguageId,
    bool JpNames,
    string Bf2ArhSha256,
    string Bf2ArdAppendSha256
);

/// <summary>
/// Read/patch helper for Xenoblade Chronicles 2 ARH1 archive indexes.
/// </summary>
public sealed class Arh1Index
{
    readonly byte[] rawArh;
    readonly byte[] strings;
    readonly byte[] nodes;
    readonly uint nodeCount;
    readonly int fileTableOff;
    readonly uint fileCount;

    public int RawLength => rawArh.Length;
    public uint FileCount => fileCount;

    public Arh1Index(string arhPath) : this(File.ReadAllBytes(arhPath)) { }

    public Arh1Index(byte[] rawBytes)
    {
        if (rawBytes.Length < 40 || Encoding.ASCII.GetString(rawBytes, 0, 4) != "arh1")
            throw new InvalidDataException("Arquivo bf2.arh inválido (assinatura arh1 ausente).");

        rawArh = (byte[])rawBytes.Clone();
        nodeCount = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(8, 4));
        uint strOff = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(12, 4));
        uint strLen = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(16, 4));
        uint nodeOff = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(20, 4));
        uint nodeLen = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(24, 4));
        uint fTableOff = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(28, 4));
        fileCount = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(32, 4));
        uint keyVal = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(36, 4)) ^ 0xF3F35353u;

        if ((long)strOff + strLen > rawArh.Length ||
            (long)nodeOff + nodeLen > rawArh.Length ||
            (long)nodeCount * 8 > nodeLen ||
            (long)fTableOff + (long)fileCount * 24 > rawArh.Length)
        {
            throw new InvalidDataException("Tabela interna do arquivo bf2.arh corrompida.");
        }

        fileTableOff = (int)fTableOff;
        Span<byte> key = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(key, keyVal);
        strings = DecodeXor(rawArh, (int)strOff, (int)strLen, key);
        nodes = DecodeXor(rawArh, (int)nodeOff, (int)nodeLen, key);
    }

    public byte[] CloneRawBytes() => (byte[])rawArh.Clone();

    public Arh1Entry? Lookup(string virtualPath)
    {
        if (string.IsNullOrWhiteSpace(virtualPath) || nodeCount == 0) return null;
        string normalized = virtualPath.StartsWith('/') ? virtualPath : "/" + virtualPath;
        byte[] tail = Encoding.ASCII.GetBytes(normalized);

        int index = 0;
        int pos = 0;
        int nxt;

        while (true)
        {
            nxt = BinaryPrimitives.ReadInt32LittleEndian(nodes.AsSpan(index * 8, 4));
            if (nxt < 0) break;
            if (pos >= tail.Length) return null;
            int child = nxt ^ tail[pos];
            if (child < 0 || (uint)child >= nodeCount) return null;
            int parent = BinaryPrimitives.ReadInt32LittleEndian(nodes.AsSpan(child * 8 + 4, 4));
            if (parent != index) return null;
            index = child;
            pos++;
        }

        int strStart = -nxt;
        if (strStart < 0 || strStart >= strings.Length) return null;
        int nul = Array.IndexOf(strings, (byte)0, strStart);
        if (nul < 0 || nul + 5 > strings.Length) return null;

        int rem = tail.Length - pos;
        if (nul - strStart != rem) return null;
        for (int i = 0; i < rem; i++)
        {
            if (strings[strStart + i] != tail[pos + i]) return null;
        }

        uint fid = BinaryPrimitives.ReadUInt32LittleEndian(strings.AsSpan(nul + 1, 4));
        if (fid >= fileCount) return null;

        int metaOff = fileTableOff + (int)fid * 24;
        ulong ardOff = BinaryPrimitives.ReadUInt64LittleEndian(rawArh.AsSpan(metaOff, 8));
        uint compSize = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(metaOff + 8, 4));
        uint expSize = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(metaOff + 12, 4));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(metaOff + 16, 4));
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(rawArh.AsSpan(metaOff + 20, 4));
        if (stored != fid)
            throw new InvalidDataException($"Entrada arh1 inconsistente para {normalized} (fid {fid} != {stored}).");

        return new Arh1Entry(fid, ardOff, compSize, expSize, flags);
    }

    public void UpdateRawEntry(byte[] targetRaw, uint fid, ulong offset, uint size, uint expanded, uint flags)
    {
        if (fid >= fileCount)
            throw new ArgumentOutOfRangeException(nameof(fid));
        int metaOff = fileTableOff + (int)fid * 24;
        if (metaOff + 24 > targetRaw.Length)
            throw new ArgumentException("Buffer bf2.arh menor que o esperado.", nameof(targetRaw));
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(targetRaw.AsSpan(metaOff + 20, 4));
        if (stored != fid)
            throw new InvalidDataException($"FID armazenado divergente ({stored} != {fid}).");

        BinaryPrimitives.WriteUInt64LittleEndian(targetRaw.AsSpan(metaOff, 8), offset);
        BinaryPrimitives.WriteUInt32LittleEndian(targetRaw.AsSpan(metaOff + 8, 4), size);
        BinaryPrimitives.WriteUInt32LittleEndian(targetRaw.AsSpan(metaOff + 12, 4), expanded);
        BinaryPrimitives.WriteUInt32LittleEndian(targetRaw.AsSpan(metaOff + 16, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(targetRaw.AsSpan(metaOff + 20, 4), fid);
    }

    static byte[] DecodeXor(byte[] src, int off, int len, ReadOnlySpan<byte> key)
    {
        var buf = new byte[len];
        Buffer.BlockCopy(src, off, buf, 0, len);
        int aligned = (len / 4) * 4;
        for (int i = 0; i < aligned; i++)
            buf[i] ^= key[i & 3];
        return buf;
    }
}

/// <summary>
/// Converts LayeredFS BDAT mods (such as Xenoblade-2-Unburger Switch 2 Edition) into
/// non-destructive zero-copy bf2.arh + bf2.ard.append overlays under localization/&lt;pack&gt;/romfs.
/// Base bf2.ard and bf2.arh are opened strictly read-only and never modified.
/// </summary>
public static class ArhOverlayBuilder
{
    const long MaxSingleEntryBytes = 256L * 1024 * 1024;
    const string UnburgerDefaultPackId = "en-unburger";
    const string UnburgerDefaultDisplayName = "English — Unburger (Retradução JP)";

    static readonly Dictionary<string, int> BdatLanguageMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jp"] = 0,
        ["gb"] = 1,
        ["fr"] = 2,
        ["ge"] = 3,
        ["it"] = 4,
        ["sp"] = 5,
        ["cn"] = 6,
        ["kr"] = 7,
        ["tw"] = 10,
    };

    static readonly HashSet<string> RomfsTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ub", "bdat", "menu", "stream", "sound", "effect", "model", "chr", "map", "script", "system", "movie", "exefs"
    };

    static readonly JsonSerializerOptions JsonWriteOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    sealed record SourceItem(string NormPath, string SourceKey, long Size);

    /// <summary>Validates a relative archive entry path against Zip-Slip traversal or rooted paths.</summary>
    public static string ValidateAndNormalizeArchivePath(string rawEntryPath)
    {
        if (string.IsNullOrEmpty(rawEntryPath) || rawEntryPath.IndexOf('\0') >= 0)
            throw new InvalidDataException("Entrada vazia ou inválida no arquivo compactado.");

        string slash = rawEntryPath.Replace('\\', '/');
        if (slash.StartsWith('/') || slash.Contains(':'))
            throw new InvalidDataException($"Caminho absoluto proibido no pacote: {rawEntryPath}");

        var parts = slash.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in parts)
        {
            if (seg is "." or "..")
                throw new InvalidDataException($"Caminho inseguro (Zip-Slip) detectado: {rawEntryPath}");
        }

        return string.Join('/', parts);
    }

    public static OverlayBuildSpec? DetectFromZip(ZipArchive zip, string zipFileName)
    {
        var items = new List<SourceItem>();
        foreach (var entry in zip.Entries)
        {
            string norm = ValidateAndNormalizeArchivePath(entry.FullName);
            bool isDir = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\') || string.IsNullOrEmpty(norm);
            if (isDir) continue;
            items.Add(new SourceItem(norm, entry.FullName, entry.Length));
        }

        string sourceName = Path.GetFileNameWithoutExtension(zipFileName);
        return DetectFromItems(items, sourceName, sourceKey =>
        {
            var e = zip.GetEntry(sourceKey) ?? throw new FileNotFoundException("Entrada ausente no ZIP.", sourceKey);
            using var s = e.Open();
            var buf = new byte[Math.Min(16, Math.Max(0, (int)e.Length))];
            int got = 0;
            while (got < buf.Length)
            {
                int n = s.Read(buf, got, buf.Length - got);
                if (n <= 0) break;
                got += n;
            }
            return got == buf.Length ? buf : buf[..got];
        });
    }

    public static OverlayBuildSpec? DetectFromDirectory(string rootDir)
    {
        var fullRoot = Path.GetFullPath(rootDir);
        var items = new List<SourceItem>();
        foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(fullRoot, file);
            string norm = ValidateAndNormalizeArchivePath(rel);
            items.Add(new SourceItem(norm, file, new FileInfo(file).Length));
        }

        string sourceName = new DirectoryInfo(fullRoot).Name;
        return DetectFromItems(items, sourceName, sourceKey =>
        {
            using var fs = new FileStream(sourceKey, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[16];
            int n = fs.Read(buf, 0, buf.Length);
            return n == buf.Length ? buf : buf[..n];
        });
    }

    static OverlayBuildSpec? DetectFromItems(
        List<SourceItem> items,
        string sourceName,
        Func<string, byte[]> readHead)
    {
        if (items.Count == 0) return null;

        bool hasPrebuiltArh = items.Any(i => i.NormPath.Equals("bf2.arh", StringComparison.OrdinalIgnoreCase) ||
                                             i.NormPath.EndsWith("/bf2.arh", StringComparison.OrdinalIgnoreCase));
        bool hasPrebuiltAppend = items.Any(i => i.NormPath.Equals("bf2.ard.append", StringComparison.OrdinalIgnoreCase) ||
                                                i.NormPath.EndsWith("/bf2.ard.append", StringComparison.OrdinalIgnoreCase));
        if (hasPrebuiltArh && hasPrebuiltAppend)
            return null;

        var romfsItems = ExtractRomfsItems(items);
        if (romfsItems.Count == 0) return null;

        // 1. Xenoblade-2-Unburger Switch 2 Edition: romfs/ub/*.bdat -> /bdat/jp/*.bdat
        var ubItems = romfsItems
            .Where(i => i.RelPath.StartsWith("ub/", StringComparison.OrdinalIgnoreCase) &&
                        i.RelPath.EndsWith(".bdat", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (ubItems.Count > 0)
        {
            var mapped = ubItems
                .Select(i => new OverlayBuildEntry("/bdat/jp/" + i.RelPath["ub/".Length..], i.Item.SourceKey, i.Item.Size))
                .ToList();

            return new OverlayBuildSpec
            {
                PackId = UnburgerDefaultPackId,
                DisplayName = UnburgerDefaultDisplayName,
                Kind = "unburger-sw2",
                LanguageId = 0,
                JpNames = true,
                SourceRepo = UnburgerDownloader.OfficialRepoSlug,
                SourceUrl = UnburgerDownloader.OfficialRepoUrl,
                Entries = mapped
            };
        }

        // 2. Reject Switch 1 Unburger / Switch 1 BDAT packages explicitly with actionable guidance
        bool looksLikeUnburger = sourceName.Contains("unburger", StringComparison.OrdinalIgnoreCase);
        bool mentionsSwitch1 = sourceName.Contains("switch1", StringComparison.OrdinalIgnoreCase) ||
                               sourceName.Contains("sw1", StringComparison.OrdinalIgnoreCase);
        if (looksLikeUnburger && (mentionsSwitch1 || romfsItems.Any(i => i.RelPath.StartsWith("bdat/jp/", StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidDataException(
                "Este pacote é a versão de Switch 1 do Xenoblade 2 Unburger e não é compatível com a Switch 2 Edition 3.0.1. " +
                "Use o botão 'Baixar & Instalar' do launcher ou baixe o arquivo 'Xenoblade-2-Unburger-Switch2-*.zip'.");
        }

        var commonMs = romfsItems.FirstOrDefault(i =>
            i.RelPath.Equals("bdat/jp/common_ms.bdat", StringComparison.OrdinalIgnoreCase) ||
            i.RelPath.Equals("bdat/gb/common_ms.bdat", StringComparison.OrdinalIgnoreCase));
        if (commonMs.Item != null && commonMs.Item.Size >= 65536)
        {
            byte[] head = readHead(commonMs.Item.SourceKey);
            if (head.Length >= 8)
            {
                uint tableCount = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(0, 4));
                uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4, 4));
                if (declaredSize == commonMs.Item.Size && tableCount is >= 10 and < 127)
                {
                    throw new InvalidDataException(
                        $"O arquivo {commonMs.RelPath} ({tableCount} tabelas) pertence a uma versão anterior (Switch 1) " +
                        "e não é compatível com a Switch 2 Edition 3.0.1 (127 tabelas).");
                }
            }
        }

        // 3. Generic LayeredFS BDAT / menu asset mod -> map /<relPath> into bf2.arh
        var candidates = new List<(string RelPath, SourceItem Item)>();
        bool hasBdatOrMenuPayload = false;
        foreach (var (rel, item) in romfsItems)
        {
            if (ShouldIgnoreCandidate(rel)) continue;
            if (rel.StartsWith("bdat/", StringComparison.OrdinalIgnoreCase) &&
                rel.EndsWith(".bdat", StringComparison.OrdinalIgnoreCase))
            {
                hasBdatOrMenuPayload = true;
            }
            else if (rel.StartsWith("menu/", StringComparison.OrdinalIgnoreCase) &&
                     (rel.EndsWith(".wilay", StringComparison.OrdinalIgnoreCase) ||
                      rel.EndsWith(".uio", StringComparison.OrdinalIgnoreCase) ||
                      rel.EndsWith(".wisty", StringComparison.OrdinalIgnoreCase) ||
                      rel.EndsWith(".crt", StringComparison.OrdinalIgnoreCase)))
            {
                hasBdatOrMenuPayload = true;
            }
            candidates.Add((rel, item));
        }

        if (!hasBdatOrMenuPayload || candidates.Count == 0)
            return null;

        int? inferredLang = InferLanguageFromBdatPaths(candidates.Select(c => c.RelPath));
        string packId = SanitizePackId(sourceName);
        return new OverlayBuildSpec
        {
            PackId = packId,
            DisplayName = ModManager.FormatPackName(packId),
            Kind = "layeredfs-bdat",
            LanguageId = inferredLang,
            JpNames = inferredLang == 0,
            Entries = candidates
                .Select(c => new OverlayBuildEntry("/" + c.RelPath, c.Item.SourceKey, c.Item.Size))
                .ToList()
        };
    }

    static List<(string RelPath, SourceItem Item)> ExtractRomfsItems(List<SourceItem> items)
    {
        string? romfsPrefix = null;
        foreach (var item in items)
        {
            string p = item.NormPath;
            if (p.StartsWith("romfs/", StringComparison.OrdinalIgnoreCase))
            {
                romfsPrefix = "romfs/";
                break;
            }
            int idx = p.IndexOf("/romfs/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string cand = p[..(idx + "/romfs/".Length)];
                if (romfsPrefix == null || cand.Length < romfsPrefix.Length)
                    romfsPrefix = cand;
            }
        }

        var result = new List<(string RelPath, SourceItem Item)>();
        if (romfsPrefix != null)
        {
            foreach (var item in items)
            {
                if (item.NormPath.StartsWith(romfsPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = item.NormPath[romfsPrefix.Length..];
                    if (!string.IsNullOrEmpty(rel))
                        result.Add((rel, item));
                }
            }
            return result;
        }

        // Fallback when dropped folder/zip does not contain a "romfs/" parent
        string? singleTop = null;
        bool multipleTops = false;
        foreach (var item in items)
        {
            int slash = item.NormPath.IndexOf('/');
            if (slash <= 0) { multipleTops = true; break; }
            string top = item.NormPath[..slash];
            if (singleTop == null) singleTop = top;
            else if (!singleTop.Equals(top, StringComparison.OrdinalIgnoreCase)) { multipleTops = true; break; }
        }

        string stripPrefix = "";
        if (!multipleTops && singleTop != null && !RomfsTopDirs.Contains(singleTop))
            stripPrefix = singleTop + "/";

        foreach (var item in items)
        {
            string rel = stripPrefix.Length > 0 && item.NormPath.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase)
                ? item.NormPath[stripPrefix.Length..]
                : item.NormPath;
            if (string.IsNullOrEmpty(rel) || rel.StartsWith("exefs/", StringComparison.OrdinalIgnoreCase))
                continue;
            result.Add((rel, item));
        }
        return result;
    }

    static bool ShouldIgnoreCandidate(string relPath)
    {
        if (relPath.StartsWith("exefs/", StringComparison.OrdinalIgnoreCase)) return true;
        string lower = relPath.ToLowerInvariant();
        if (lower.EndsWith(".ips") || lower.EndsWith(".pchtxt")) return true;
        if (!relPath.Contains('/') && (lower.EndsWith(".txt") || lower.EndsWith(".md") ||
            lower.StartsWith("readme") || lower.StartsWith("license")))
            return true;
        return false;
    }

    static int? InferLanguageFromBdatPaths(IEnumerable<string> relPaths)
    {
        int? lang = null;
        foreach (var rel in relPaths)
        {
            if (!rel.EndsWith(".bdat", StringComparison.OrdinalIgnoreCase)) continue;
            var segs = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length < 3 || !segs[0].Equals("bdat", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!BdatLanguageMap.TryGetValue(segs[1], out int code))
                return null;
            if (lang == null) lang = code;
            else if (lang != code) return null;
        }
        return lang;
    }

    public static OverlayBuildResult BuildFromZip(
        InstallStatus install,
        ZipArchive zip,
        OverlayBuildSpec spec,
        string? overridePackId = null,
        string? overrideDisplayName = null,
        string? overrideVersion = null,
        string? overrideSourceUrl = null,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        return BuildOverlay(install, spec, entry =>
        {
            var ze = zip.GetEntry(entry.SourceKey)
                ?? throw new FileNotFoundException($"Entrada '{entry.SourceKey}' ausente no arquivo .zip.");
            if (ze.Length > MaxSingleEntryBytes)
                throw new InvalidDataException($"Arquivo '{entry.SourceKey}' excede o limite de segurança ({ze.Length:N0} B).");
            using var s = ze.Open();
            return ReadStreamExactBounded(s, ze.Length, entry.SourceKey);
        }, overridePackId, overrideDisplayName, overrideVersion, overrideSourceUrl, onProgress, ct);
    }

    public static OverlayBuildResult BuildFromDirectory(
        InstallStatus install,
        OverlayBuildSpec spec,
        string? overridePackId = null,
        string? overrideDisplayName = null,
        string? overrideVersion = null,
        string? overrideSourceUrl = null,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        return BuildOverlay(install, spec, entry =>
        {
            var fi = new FileInfo(entry.SourceKey);
            if (!fi.Exists)
                throw new FileNotFoundException("Arquivo ausente na pasta do mod.", entry.SourceKey);
            if (fi.Length > MaxSingleEntryBytes)
                throw new InvalidDataException($"Arquivo '{entry.SourceKey}' excede o limite de segurança ({fi.Length:N0} B).");
            return File.ReadAllBytes(entry.SourceKey);
        }, overridePackId, overrideDisplayName, overrideVersion, overrideSourceUrl, onProgress, ct);
    }

    static byte[] ReadStreamExactBounded(Stream s, long expectedLength, string name)
    {
        int cap = expectedLength is > 0 and <= int.MaxValue ? (int)expectedLength : 4096;
        using var ms = new MemoryStream(cap);
        var buf = new byte[65536];
        long total = 0;
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > MaxSingleEntryBytes)
                throw new InvalidDataException($"Entrada '{name}' excede o limite de segurança ao descompactar.");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    public static OverlayBuildResult BuildOverlay(
        InstallStatus install,
        OverlayBuildSpec spec,
        Func<OverlayBuildEntry, byte[]> readEntryBytes,
        string? overridePackId = null,
        string? overrideDisplayName = null,
        string? overrideVersion = null,
        string? overrideSourceUrl = null,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        string baseArhPath = Path.Combine(install.RomfsDir, "bf2.arh");
        string baseArdPath = Path.Combine(install.RomfsDir, "bf2.ard");
        if (!File.Exists(baseArhPath) || !File.Exists(baseArdPath))
            throw new InvalidOperationException("Instale o arquivo .nup da Switch 2 Edition 3.0.1 antes de instalar mods BDAT.");

        onProgress?.Invoke(0.02, "Lendo índice base romfs/bf2.arh (somente leitura)...");
        byte[] baseArhBytes = File.ReadAllBytes(baseArhPath);
        ulong baseArdSize = (ulong)new FileInfo(baseArdPath).Length;
        var baseIndex = new Arh1Index(baseArhBytes);

        // Deduplicate & sort matched entries deterministically by virtual path
        var byVpath = new Dictionary<string, (OverlayBuildEntry Entry, Arh1Entry Arh)>(StringComparer.Ordinal);
        foreach (var entry in spec.Entries.OrderBy(e => e.VirtualPath, StringComparer.Ordinal))
        {
            var found = baseIndex.Lookup(entry.VirtualPath);
            if (found != null)
                byVpath[entry.VirtualPath] = (entry, found);
        }

        if (byVpath.Count == 0)
            throw new InvalidDataException("Nenhum arquivo deste pacote corresponde a entradas válidas do romfs/bf2.arh (3.0.1).");

        if (spec.Kind == "unburger-sw2" && byVpath.Count < spec.Entries.Count / 2)
        {
            throw new InvalidDataException(
                $"Apenas {byVpath.Count} de {spec.Entries.Count} arquivos .bdat do Unburger bateram com bf2.arh. " +
                "Verifique se o jogo instalado é a Switch 2 Edition 3.0.1.");
        }

        var matched = byVpath.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList();

        string dataDir = Path.GetDirectoryName(install.RomfsDir)
            ?? throw new InvalidOperationException("Caminho de romfs inválido.");
        var origMenu = TryGetCompatibleOriginalMenu(dataDir, baseArdSize, baseArhBytes);
        bool preservesPcMenu = origMenu != null;
        byte[] rawArh = origMenu != null
            ? File.ReadAllBytes(origMenu.Value.ArhPath)
            : baseIndex.CloneRawBytes();

        string packId = string.IsNullOrWhiteSpace(overridePackId) ? spec.PackId : SanitizePackId(overridePackId);
        string displayName = string.IsNullOrWhiteSpace(overrideDisplayName) ? spec.DisplayName : overrideDisplayName;
        string? version = overrideVersion ?? spec.Version;
        string? sourceUrl = overrideSourceUrl ?? spec.SourceUrl;

        Directory.CreateDirectory(install.LocalizationDir);
        string destRoot = Path.Combine(install.LocalizationDir, packId);
        string tempRoot = Path.Combine(install.LocalizationDir, $".tmp_{packId}_{Environment.ProcessId}_{Guid.NewGuid():N}");
        string tempRomfs = Path.Combine(tempRoot, "romfs");
        Directory.CreateDirectory(tempRomfs);

        string tempArhPath = Path.Combine(tempRomfs, "bf2.arh");
        string tempAppendPath = Path.Combine(tempRomfs, "bf2.ard.append");

        try
        {
            var expected = new List<(string VirtualPath, uint Fid, ulong Offset, uint Size)>(matched.Count);
            ulong curVoff = baseArdSize;
            byte[] zeroScratch = new byte[8192];

            using (var appendFs = new FileStream(tempAppendPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072))
            {
                if (origMenu != null)
                {
                    onProgress?.Invoke(0.08, "Preservando menu de Opções de PC (original_menu)...");
                    using var origFs = new FileStream(origMenu.Value.AppendPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    origFs.CopyTo(appendFs);
                    curVoff += (ulong)origFs.Length;
                }

                for (int i = 0; i < matched.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (entry, arhEntry) = matched[i];
                    byte[] data = readEntryBytes(entry);

                    int pad = (int)((16 - (curVoff % 16)) % 16);
                    if (pad > 0)
                    {
                        appendFs.Write(zeroScratch, 0, pad);
                        curVoff += (ulong)pad;
                    }

                    ulong entryOff = curVoff;
                    appendFs.Write(data, 0, data.Length);
                    curVoff += (ulong)data.Length;

                    uint uLen = checked((uint)data.Length);
                    baseIndex.UpdateRawEntry(rawArh, arhEntry.Fid, entryOff, uLen, 0u, 0u);
                    expected.Add((entry.VirtualPath, arhEntry.Fid, entryOff, uLen));

                    if (i % 250 == 0 || i == matched.Count - 1)
                    {
                        double frac = 0.12 + 0.78 * ((double)(i + 1) / matched.Count);
                        onProgress?.Invoke(frac, $"Empacotando overlay sem alterar bf2.ard… {i + 1:N0}/{matched.Count:N0}");
                    }
                }

                int tailPad = (int)((4096 - (curVoff % 4096)) % 4096) + 4096;
                appendFs.Write(zeroScratch, 0, tailPad);
                curVoff += (ulong)tailPad;
            }

            onProgress?.Invoke(0.92, "Verificando integridade do índice bf2.arh gerado...");
            File.WriteAllBytes(tempArhPath, rawArh);

            long appendSize = new FileInfo(tempAppendPath).Length;
            long arhSize = new FileInfo(tempArhPath).Length;

            var verifyIndex = new Arh1Index(tempArhPath);
            foreach (var (vpath, fid, off, sz) in expected)
            {
                var actual = verifyIndex.Lookup(vpath)
                    ?? throw new InvalidDataException($"Falha de verificação no índice gerado: {vpath}");
                if (actual.Fid != fid || actual.Offset != off || actual.Size != sz || actual.Expanded != 0 || actual.Flags != 0)
                    throw new InvalidDataException($"Metadados divergentes para {vpath} após gravação.");
                if (off < baseArdSize || off + sz > baseArdSize + (ulong)appendSize)
                    throw new InvalidDataException($"Offset fora dos limites do append para {vpath}.");
            }

            string arhSha = GameInstall.QuickSha256(tempArhPath);
            string appendSha = GameInstall.QuickSha256(tempAppendPath);

            var manifest = new Dictionary<string, object?>
            {
                ["id"] = packId,
                ["display_name"] = displayName,
                ["kind"] = spec.Kind,
                ["version"] = version,
                ["game_version"] = "Switch 2 Edition 3.0.1",
                ["language"] = spec.LanguageId,
                ["jp_names"] = spec.JpNames,
                ["preserves_pc_menu"] = preservesPcMenu,
                ["source_repo"] = spec.SourceRepo,
                ["source_url"] = sourceUrl,
                ["replaced_files"] = matched.Count,
                ["base_ard_size"] = baseArdSize,
                ["append_size"] = appendSize,
                ["arh_size"] = arhSize,
                ["bf2_arh_sha256"] = arhSha,
                ["bf2_ard_append_sha256"] = appendSha,
            };
            File.WriteAllText(
                Path.Combine(tempRoot, "manifest.json"),
                JsonSerializer.Serialize(manifest, JsonWriteOpts),
                Encoding.UTF8);

            onProgress?.Invoke(0.97, "Instalando pacote de forma atômica...");
            PromoteDirectoryAtomic(tempRoot, destRoot, install.LocalizationDir, packId);
            onProgress?.Invoke(1.0, "Overlay concluído.");

            return new OverlayBuildResult(
                PackId: packId,
                DisplayName: displayName,
                PackDir: destRoot,
                ReplacedFiles: matched.Count,
                AppendSizeBytes: appendSize,
                ArhSizeBytes: arhSize,
                PreservesPcMenu: preservesPcMenu,
                LanguageId: spec.LanguageId,
                JpNames: spec.JpNames,
                Bf2ArhSha256: arhSha,
                Bf2ArdAppendSha256: appendSha
            );
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    static (string ArhPath, string AppendPath)? TryGetCompatibleOriginalMenu(
        string dataDir,
        ulong baseArdSize,
        byte[] baseArhBytes)
    {
        try
        {
            string omDir = Path.Combine(dataDir, "pc_ui", "original_menu");
            string markerPath = Path.Combine(omDir, "base_archive.txt");
            string omArhPath = Path.Combine(omDir, "romfs", "bf2.arh");
            string omAppendPath = Path.Combine(omDir, "romfs", "bf2.ard.append");

            if (!File.Exists(markerPath) || !File.Exists(omArhPath) || !File.Exists(omAppendPath))
                return null;
            var markerFi = new FileInfo(markerPath);
            if (markerFi.Length is <= 0 or > 128)
                return null;
            if (new FileInfo(omArhPath).Length != baseArhBytes.Length || new FileInfo(omAppendPath).Length <= 0)
                return null;

            string[] parts = File.ReadAllText(markerPath, Encoding.ASCII)
                .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !ulong.TryParse(parts[0], out ulong expectedSize) || expectedSize != baseArdSize)
                return null;

            string expectedSha = parts[1].Trim().ToLowerInvariant();
            if (expectedSha.Length != 64) return null;
            string actualSha = Convert.ToHexString(SHA256.HashData(baseArhBytes)).ToLowerInvariant();
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                return null;

            // Sanity-check that original_menu/romfs/bf2.arh parses cleanly
            _ = new Arh1Index(File.ReadAllBytes(omArhPath));
            return (omArhPath, omAppendPath);
        }
        catch
        {
            return null;
        }
    }

    static void PromoteDirectoryAtomic(string tempRoot, string destRoot, string parentDir, string packId)
    {
        string? backupDir = null;
        if (Directory.Exists(destRoot))
        {
            backupDir = Path.Combine(parentDir, $".bak_{packId}_{Environment.ProcessId}_{Guid.NewGuid():N}");
            Directory.Move(destRoot, backupDir);
        }

        try
        {
            Directory.Move(tempRoot, destRoot);
        }
        catch
        {
            if (backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(destRoot))
            {
                try { Directory.Move(backupDir, destRoot); } catch { }
            }
            throw;
        }

        if (backupDir != null)
            TryDeleteDir(backupDir);
    }

    public static string SanitizePackId(string raw)
    {
        var sb = new StringBuilder();
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '-') sb.Append(c);
            else if (c == ' ') sb.Append('_');
        }
        var s = sb.ToString().Trim('_', '-');
        return string.IsNullOrEmpty(s) ? "pack" : s[..Math.Min(48, s.Length)];
    }

    static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
