using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XC3.Core;

public sealed record InstallPreflightResult(
    NupInspectionReport Inspection,
    string TargetDataDir,
    long FreeDiskBytes,
    long RequiredBytesWithReserve,
    bool HasEnoughDiskSpace,
    bool ReadyToInstall,
    string[] BlockingReasons
);

public sealed record InstallRequest(
    string NupPath,
    string TargetDataDir,
    bool GenerateSubsdk1Stub = true,
    long ReserveBytes = 20L * 1024 * 1024 * 1024,
    IEnumerable<string>? ExtraZstdSearchDirs = null
);

public sealed record InstalledFileState(
    string RelativePath,
    long SizeBytes,
    string Sha256
);

public sealed record InstalledAddonState(
    uint LogicalIndex,
    string TitleIdHex,
    string RelativePath,
    long SizeBytes,
    string ImageSha256,
    int FileCount,
    int DirCount
);

public sealed record InstallStateRecord(
    string SchemaVersion,
    string SourceFileName,
    long SourceBytes,
    string TocSha256,
    string ProgramTitleIdHex,
    string DisplayVersion,
    string ProgramRoot,
    bool Completed,
    DateTimeOffset UpdatedAtUtc,
    List<InstalledFileState> Files,
    List<InstalledAddonState> Addons,
    Subsdk1StubResult? Subsdk1Stub
);

public sealed record InstallResult(
    bool Success,
    string TargetDataDir,
    int FilesExtracted,
    int FilesReusedVerified,
    int AddonsBuilt,
    int AddonsReusedVerified,
    Subsdk1StubResult? Subsdk1Stub,
    double ElapsedSeconds,
    string StatePath,
    string ManifestPath
);

public sealed record InstallProgress(
    string Stage,
    string Detail,
    double Percent,
    uint? Addon = null,
    ulong Done = 0,
    ulong Total = 0
);

/// <summary>
/// Instalador recuperável do XC3 PC Edition:
/// valida espaço/dependências/NUP, lê em fluxo, gera uma única instalação preservando os módulos originais,
/// e retoma interrupções com verificação real por SHA-256.
/// </summary>
public static class InstallPipeline
{
    public const string StateFileName = "install-state.json";
    public const string ManifestFileName = "mount-manifest.json";

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static InstallPreflightResult Preflight(InstallRequest request)
    {
        using var archive = NupArchive.Open(request.NupPath, request.ExtraZstdSearchDirs);
        var report = archive.InspectXc3(verifyInMemory: true, strictVersionMatch: true);

        string fullTarget = Path.GetFullPath(request.TargetDataDir);
        long freeBytes = GetFreeDiskBytes(fullTarget);

        // Calcula espaço já ocupado por arquivos válidos em caso de retomada
        long existingBytes = EstimateReclaimableOrPresentBytes(fullTarget, report.TocSha256);
        long estTotalOutput = checked((long)report.EstimatedOutputBytes);
        long remainingNeed = Math.Max(0, estTotalOutput - existingBytes);
        long reqWithReserve = remainingNeed + request.ReserveBytes;
        bool diskOk = freeBytes >= reqWithReserve;

        var blockers = new List<string>();
        foreach (var d in report.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            blockers.Add($"[{d.Code}] {d.Message}");

        if (!report.ZstdAvailable && archive.GetPackages().Any(p => archive.EnumerateFilesRecursive(p.RootDirIndex).Any(f => f.File.Compression == 1)))
            blockers.Add("[XC3_ZSTD_UNAVAILABLE] libzstd.dll não encontrada para descompressão em fluxo.");

        if (!diskOk)
        {
            blockers.Add(
                $"[XC3_DISK_SPACE] Espaço livre insuficiente em '{Path.GetPathRoot(fullTarget)}' " +
                $"(livre: {freeBytes / 1073741824.0:F2} GiB; necessário com reserva: {reqWithReserve / 1073741824.0:F2} GiB).");
        }

        if (File.Exists(Path.Combine(Path.GetDirectoryName(fullTarget) ?? "", "xenoblade2.exe")))
            blockers.Add("Essa é a pasta do Xenoblade Chronicles 2. Escolha outra.");

        return new InstallPreflightResult(
            Inspection: report,
            TargetDataDir: fullTarget,
            FreeDiskBytes: freeBytes,
            RequiredBytesWithReserve: reqWithReserve,
            HasEnoughDiskSpace: diskOk,
            ReadyToInstall: blockers.Count == 0,
            BlockingReasons: blockers.ToArray()
        );
    }

    public static InstallResult Install(
        InstallRequest request,
        Action<InstallProgress>? onProgress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        onProgress?.Invoke(new InstallProgress("Preflight", "Validando pacote NUP, espaço em disco e dependências...", 1));

        var pre = Preflight(request);
        if (!pre.ReadyToInstall || pre.Inspection.Manifest == null)
            throw new InvalidOperationException("Pré-verificação bloqueou a instalação:\n- " + string.Join("\n- ", pre.BlockingReasons));

        string dataDir = pre.TargetDataDir;
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "exefs"));
        Directory.CreateDirectory(Path.Combine(dataDir, "exefs_host_bypass"));
        Directory.CreateDirectory(Path.Combine(dataDir, "romfs"));
        Directory.CreateDirectory(Path.Combine(dataDir, "addons"));

        string statePath = Path.Combine(dataDir, StateFileName);
        string manifestPath = Path.Combine(dataDir, ManifestFileName);

        var prevState = TryLoadState(statePath);
        bool sameSource = prevState != null &&
                          string.Equals(prevState.TocSha256, pre.Inspection.TocSha256, StringComparison.OrdinalIgnoreCase);

        var fileStateMap = new Dictionary<string, InstalledFileState>(StringComparer.OrdinalIgnoreCase);
        var addonStateMap = new Dictionary<uint, InstalledAddonState>();
        if (sameSource && prevState != null)
        {
            foreach (var f in prevState.Files) fileStateMap[f.RelativePath] = f;
            foreach (var a in prevState.Addons) addonStateMap[a.LogicalIndex] = a;
        }

        using var archive = NupArchive.Open(request.NupPath, request.ExtraZstdSearchDirs);
        var manifest = pre.Inspection.Manifest;
        var progPkg = archive.GetPackage(manifest.ProgramNupSlot);

        if (!archive.TryResolveProgramRoot(progPkg.RootDirIndex, out uint progRootDir, out _, out string? rootErr))
            throw new InvalidDataException(rootErr ?? "Raiz do programa não encontrada.");

        int filesExtracted = 0;
        int filesReused = 0;
        int addonsBuilt = 0;
        int addonsReused = 0;

        void SaveCheckpoint(bool completed, Subsdk1StubResult? stubRes)
        {
            var rec = new InstallStateRecord(
                SchemaVersion: "xc3-install-state/1",
                SourceFileName: manifest.SourceFileName,
                SourceBytes: manifest.SourceBytes,
                TocSha256: manifest.TocSha256,
                ProgramTitleIdHex: manifest.ProgramTitleIdHex,
                DisplayVersion: manifest.DisplayVersion,
                ProgramRoot: manifest.ProgramRoot,
                Completed: completed,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                Files: fileStateMap.Values.OrderBy(f => f.RelativePath, StringComparer.Ordinal).ToList(),
                Addons: addonStateMap.Values.OrderBy(a => a.LogicalIndex).ToList(),
                Subsdk1Stub: stubRes
            );
            WriteJsonAtomic(statePath, rec);
        }

        void ExtractOneProgramFile(NupArchive.FileRec rec, string dstRelativePath)
        {
            ct.ThrowIfCancellationRequested();
            string dstFull = NupArchive.SafeCombineUnderRoot(dataDir, dstRelativePath);
            string partFull = dstFull + ".part";
            if (File.Exists(partFull))
                File.Delete(partFull);

            // Retomada com verificação real por SHA-256 (nunca confia apenas em tamanho!)
            if (File.Exists(dstFull))
            {
                var fi = new FileInfo(dstFull);
                if ((ulong)fi.Length == rec.RawSize)
                {
                    string actualSha = ComputeFileSha256Hex(dstFull, ct);
                    if (actualSha.Equals(rec.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                    {
                        filesReused++;
                        fileStateMap[dstRelativePath] = new InstalledFileState(dstRelativePath, fi.Length, actualSha);
                        return;
                    }
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dstFull)!);
            try
            {
                string writtenSha;
                long writtenBytes;
                using (var outFs = new FileStream(partFull, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                {
                    (writtenBytes, writtenSha) = archive.ExtractFileToStream(rec.Index, outFs, null, ct);
                }
                File.Move(partFull, dstFull, overwrite: true);
                filesExtracted++;
                fileStateMap[dstRelativePath] = new InstalledFileState(dstRelativePath, writtenBytes, writtenSha);
            }
            catch
            {
                try { if (File.Exists(partFull)) File.Delete(partFull); } catch { }
                throw;
            }
        }

        // Etapa 1: Extrair módulos de exefs preservando todos os originais
        onProgress?.Invoke(new InstallProgress("Exefs", "Extraindo e verificando módulos NSO e main.npdm...", 5));
        if (!archive.TryFindChildDir(progRootDir, "exefs", out uint exefsDir))
            throw new InvalidDataException("Diretório exefs ausente na raiz do programa.");

        foreach (var (name, idx, isDir) in archive.EnumerateChildren(exefsDir))
        {
            if (isDir) continue;
            var rec = archive.GetFileRecord(idx);
            bool isBypass = Xc3GameSpec.HostBypassModules.Contains(name);
            string rel = isBypass ? $"exefs_host_bypass/{name}" : $"exefs/{name}";
            ExtractOneProgramFile(rec, rel);
        }

        // Etapa 2: Extrair control/control.nacp (estritamente o controle principal, não Acd_1)
        onProgress?.Invoke(new InstallProgress("Control", "Extraindo control.nacp principal...", 8));
        if (archive.TryFindChildDir(progRootDir, "control", out uint ctrlDir) &&
            archive.TryFindChildFile(ctrlDir, "control.nacp", out var nacpRec))
        {
            ExtractOneProgramFile(nacpRec, "control.nacp");
        }
        else
        {
            throw new InvalidDataException("control/control.nacp principal ausente na raiz do programa.");
        }

        // Etapa 3: Extrair romfs do programa (dummy.bin)
        onProgress?.Invoke(new InstallProgress("ProgramRomfs", "Extraindo romfs do programa...", 10));
        if (archive.TryFindChildDir(progRootDir, "romfs", out uint progRomfsDir))
        {
            foreach (var entry in archive.EnumerateFilesRecursive(progRomfsDir, "romfs"))
                ExtractOneProgramFile(entry.File, entry.RelativePath);
        }

        // Etapa 4: Gerar stub clean-room para exefs/subsdk1 a partir do original preservado do XC3
        Subsdk1StubResult? stubResult = null;
        string bypassSubsdk1 = Path.Combine(dataDir, "exefs_host_bypass", "subsdk1");
        string stubSubsdk1 = Path.Combine(dataDir, "exefs", "subsdk1");
        if (request.GenerateSubsdk1Stub && File.Exists(bypassSubsdk1))
        {
            onProgress?.Invoke(new InstallProgress("Subsdk1Stub", "Gerando stub clean-room exefs/subsdk1 a partir do módulo original do XC3...", 12));
            stubResult = Subsdk1StubBuilder.BuildFromBypass(bypassSubsdk1, stubSubsdk1);
        }

        SaveCheckpoint(completed: false, stubResult);

        // Etapa 5: Construir imagens .romfs de cada Add-On ordenadas por índice lógico, com retomada por SHA-256
        // the game itself (index 9) before its expansions
        var addonMounts = manifest.Mounts.Where(m => m.Kind == "addon_romfs" && m.LogicalIndex.HasValue)
            .OrderBy(m => m.LogicalIndex == Xc3GameSpec.BaseContentAddonIndex ? 0 : 1).ThenBy(m => m.LogicalIndex).ToArray();
        ulong totalAddonBytes = 0;
        foreach (var m in addonMounts) totalAddonBytes += m.LogicalBytes;
        ulong processedAddonBytes = 0;
        long lastReportMs = Environment.TickCount64;

        for (int i = 0; i < addonMounts.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var mount = addonMounts[i];
            uint logicalIdx = mount.LogicalIndex!.Value;
            string outRomfs = NupArchive.SafeCombineUnderRoot(dataDir, mount.TargetRelativePath);
            string partRomfs = outRomfs + ".part";
            if (File.Exists(partRomfs))
                File.Delete(partRomfs);

            bool reused = false;
            if (File.Exists(outRomfs) && addonStateMap.TryGetValue(logicalIdx, out var prevAddon))
            {
                var fi = new FileInfo(outRomfs);
                if (fi.Length == prevAddon.SizeBytes &&
                    string.Equals(prevAddon.TitleIdHex, mount.TitleIdHex, StringComparison.OrdinalIgnoreCase))
                {
                    onProgress?.Invoke(new InstallProgress(
                        "VerifyAddon",
                        $"Verificando SHA-256 de {mount.TargetRelativePath} (índice {logicalIdx}) para retomada...",
                        15 + (totalAddonBytes > 0 ? (double)processedAddonBytes / totalAddonBytes * 80.0 : 0)));

                    string actualSha = ComputeFileSha256Hex(outRomfs, ct);
                    if (actualSha.Equals(prevAddon.ImageSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        reused = true;
                        addonsReused++;
                        processedAddonBytes += mount.LogicalBytes;
                    }
                }
            }

            if (!reused)
            {
                onProgress?.Invoke(new InstallProgress(
                    "BuildAddon",
                    $"Construindo {mount.TargetRelativePath} (índice {logicalIdx}, slot {mount.NupSlot}, {mount.LogicalBytes / 1048576.0:F1} MiB)...",
                    15 + (totalAddonBytes > 0 ? (double)processedAddonBytes / totalAddonBytes * 80.0 : 0)));

                ulong ofThis = 0;
                var built = archive.BuildAddonRomfs(
                    mount.NupSlot,
                    logicalIdx,
                    outRomfs,
                    delta =>
                    {
                        processedAddonBytes += checked((ulong)delta);
                        ofThis += checked((ulong)delta);
                        long now = Environment.TickCount64;
                        if (now - lastReportMs >= 500)
                        {
                            lastReportMs = now;
                            double pct = 15 + (totalAddonBytes > 0 ? Math.Min(1.0, (double)processedAddonBytes / totalAddonBytes) * 80.0 : 80.0);
                            onProgress?.Invoke(new InstallProgress(
                                "BuildAddon",
                                $"Gravando {mount.TargetRelativePath} ({pct:F1}%)...",
                                pct, logicalIdx, ofThis, mount.LogicalBytes));
                        }
                    },
                    ct);

                addonsBuilt++;
                addonStateMap[logicalIdx] = new InstalledAddonState(
                    LogicalIndex: logicalIdx,
                    TitleIdHex: mount.TitleIdHex,
                    RelativePath: mount.TargetRelativePath,
                    SizeBytes: built.SizeBytes,
                    ImageSha256: built.Sha256Hex,
                    FileCount: built.FileCount,
                    DirCount: built.DirCount
                );
                SaveCheckpoint(completed: false, stubResult);
            }
        }

        // Gravar manifesto de montagens e fechar checkpoint como concluído
        WriteJsonAtomic(manifestPath, manifest);
        SaveCheckpoint(completed: true, stubResult);
        sw.Stop();

        onProgress?.Invoke(new InstallProgress("Concluído", $"Instalação concluída em {sw.Elapsed.TotalSeconds:F1}s.", 100));

        return new InstallResult(
            Success: true,
            TargetDataDir: dataDir,
            FilesExtracted: filesExtracted,
            FilesReusedVerified: filesReused,
            AddonsBuilt: addonsBuilt,
            AddonsReusedVerified: addonsReused,
            Subsdk1Stub: stubResult,
            ElapsedSeconds: sw.Elapsed.TotalSeconds,
            StatePath: statePath,
            ManifestPath: manifestPath
        );
    }

    public static (bool Ok, List<string> Errors) VerifyInstalledData(string targetDataDir, bool checkAddonsHash = true, CancellationToken ct = default)
    {
        var errors = new List<string>();
        string fullDir = Path.GetFullPath(targetDataDir);
        string statePath = Path.Combine(fullDir, StateFileName);
        var state = TryLoadState(statePath);
        if (state == null)
        {
            errors.Add($"Arquivo de estado '{StateFileName}' ausente ou inválido em '{fullDir}'.");
            return (false, errors);
        }
        if (!state.Completed)
            errors.Add("Instalação marcada como incompleta em install-state.json (requer retomada).");

        foreach (var f in state.Files)
        {
            ct.ThrowIfCancellationRequested();
            string path = NupArchive.SafeCombineUnderRoot(fullDir, f.RelativePath);
            if (!File.Exists(path))
            {
                errors.Add($"Arquivo ausente: {f.RelativePath}");
                continue;
            }
            var fi = new FileInfo(path);
            if (fi.Length != f.SizeBytes)
            {
                errors.Add($"Tamanho divergente em {f.RelativePath}: {fi.Length} != {f.SizeBytes}");
                continue;
            }
            string sha = ComputeFileSha256Hex(path, ct);
            if (!sha.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                errors.Add($"SHA-256 divergente em {f.RelativePath}");
        }

        foreach (var a in state.Addons)
        {
            ct.ThrowIfCancellationRequested();
            string path = NupArchive.SafeCombineUnderRoot(fullDir, a.RelativePath);
            if (!File.Exists(path))
            {
                errors.Add($"Imagem Add-On ausente: {a.RelativePath} (índice {a.LogicalIndex})");
                continue;
            }
            var fi = new FileInfo(path);
            if (fi.Length != a.SizeBytes)
            {
                errors.Add($"Tamanho divergente em {a.RelativePath}: {fi.Length} != {a.SizeBytes}");
                continue;
            }
            try
            {
                using var r = RomfsReader.Open(path);
                if (a.LogicalIndex == Xc3GameSpec.BaseContentAddonIndex)
                {
                    if (!r.TryLookupFile("bf3.arh", out _))
                        errors.Add($"Índice 9 ({a.RelativePath}) não contém /bf3.arh legível no RomFS.");
                    if (!r.TryLookupFile("bf3.ard", out _))
                        errors.Add($"Índice 9 ({a.RelativePath}) não contém /bf3.ard legível no RomFS.");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Cabeçalho/tabelas RomFS inválidas em {a.RelativePath}: {ex.Message}");
                continue;
            }

            if (checkAddonsHash)
            {
                string sha = ComputeFileSha256Hex(path, ct);
                if (!sha.Equals(a.ImageSha256, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"SHA-256 divergente na imagem RomFS {a.RelativePath}");
            }
        }

        return (errors.Count == 0, errors);
    }

    public static string ComputeFileSha256Hex(string path, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4 * 1024 * 1024);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buf = new byte[4 * 1024 * 1024];
        int read;
        while ((read = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hasher.AppendData(buf, 0, read);
        }
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    static long EstimateReclaimableOrPresentBytes(string dataDir, string tocSha)
    {
        var state = TryLoadState(Path.Combine(dataDir, StateFileName));
        if (state == null || !string.Equals(state.TocSha256, tocSha, StringComparison.OrdinalIgnoreCase))
            return 0;

        long total = 0;
        foreach (var f in state.Files)
        {
            string p = Path.Combine(dataDir, f.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(p)) total += new FileInfo(p).Length;
        }
        foreach (var a in state.Addons)
        {
            string p = Path.Combine(dataDir, a.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(p)) total += new FileInfo(p).Length;
        }
        return total;
    }

    static InstallStateRecord? TryLoadState(string statePath)
    {
        if (!File.Exists(statePath)) return null;
        try
        {
            string json = File.ReadAllText(statePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<InstallStateRecord>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    static void WriteJsonAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + $".tmp.{Environment.ProcessId}";
        string json = JsonSerializer.Serialize(value, JsonOpts);
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    static long GetFreeDiskBytes(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(root))
                return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { }
        return 0;
    }
}
