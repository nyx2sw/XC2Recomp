using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace XC2.Core;

public sealed record DiagnosticTarget(string Id, string Folder, string IniName, string LogName, bool Installed);

/// <summary>
/// Exports a privacy-safe diagnostic .zip bundle containing hardware/system metadata,
/// launcher logs, and per-title INI/log files. Strictly allowlisted so saves (.sav/.tmb),
/// collection.json, and game assets can never be included.
/// </summary>
public static class DiagnosticBundle
{
    public const long DefaultMaxLogBytes = 4 * 1024 * 1024;
    const long MaxConfigBytes = 512 * 1024;

    public static string ExportToFolder(
        string targetFolder,
        HardwareInfo hw,
        string launcherVersion,
        string dataDir,
        IEnumerable<DiagnosticTarget> targets,
        long maxLogBytes = DefaultMaxLogBytes)
    {
        if (string.IsNullOrWhiteSpace(targetFolder))
            throw new ArgumentException("Pasta de destino inválida.", nameof(targetFolder));
        Directory.CreateDirectory(targetFolder);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string dest = Path.Combine(targetFolder, $"xenoblade-diagnostico-{stamp}.zip");
        for (int i = 1; File.Exists(dest) && i < 1000; i++)
            dest = Path.Combine(targetFolder, $"xenoblade-diagnostico-{stamp}-{i}.zip");
        return Export(dest, hw, launcherVersion, dataDir, targets, maxLogBytes);
    }

    public static string Export(
        string destinationZip,
        HardwareInfo hw,
        string launcherVersion,
        string dataDir,
        IEnumerable<DiagnosticTarget> targets,
        long maxLogBytes = DefaultMaxLogBytes)
    {
        if (string.IsNullOrWhiteSpace(destinationZip))
            throw new ArgumentException("Arquivo de destino inválido.", nameof(destinationZip));

        var targetList = targets.ToArray();
        string fullDest = Path.GetFullPath(destinationZip);
        string? parent = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        string temp = fullDest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                AddTextEntry(zip, "system.txt", BuildSystemReport(hw, launcherVersion, targetList));

                if (!string.IsNullOrWhiteSpace(dataDir) && Directory.Exists(dataDir))
                {
                    AddFileTail(zip, "launcher.log", Path.Combine(dataDir, "launcher.log"), maxLogBytes);
                    AddFileTail(zip, "launcher.log.old", Path.Combine(dataDir, "launcher.log.old"), maxLogBytes);
                }

                foreach (var t in targetList)
                {
                    if (!t.Installed || string.IsNullOrWhiteSpace(t.Folder) || !Directory.Exists(t.Folder))
                        continue;
                    string prefix = SanitizeId(t.Id);
                    if (!string.IsNullOrWhiteSpace(t.IniName))
                        AddFileTail(zip, $"{prefix}/{Path.GetFileName(t.IniName)}", Path.Combine(t.Folder, Path.GetFileName(t.IniName)), MaxConfigBytes);
                    if (!string.IsNullOrWhiteSpace(t.LogName))
                        AddFileTail(zip, $"{prefix}/{Path.GetFileName(t.LogName)}", Path.Combine(t.Folder, Path.GetFileName(t.LogName)), maxLogBytes);
                    AddFileTail(zip, $"{prefix}/fidelity.txt", Path.Combine(t.Folder, "fidelity.txt"), MaxConfigBytes);
                }
            }

            File.Move(temp, fullDest, overwrite: true);
            return fullDest;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    static string SanitizeId(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (char c in id)
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
                sb.Append(char.ToLowerInvariant(c));
        return sb.Length > 0 ? sb.ToString() : "title";
    }

    static string BuildSystemReport(HardwareInfo hw, string launcherVersion, DiagnosticTarget[] targets)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Xenoblade Trilogy PC Edition — Diagnóstico ===");
        sb.AppendLine($"TimestampUtc: {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}");
        sb.AppendLine($"LauncherVersion: {launcherVersion}");
        sb.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"GPU: {hw.GpuName} | Vendor: {hw.GpuVendor} | VRAM: {hw.GpuVramGb:F1} GB | RTX: {hw.IsNvidiaRtx} | FSR4: {hw.Fsr4}");
        sb.AppendLine($"Display: {hw.ScreenWidth}x{hw.ScreenHeight} @ {hw.MonitorRefreshHz}Hz");
        sb.AppendLine($"RAM: {hw.TotalRamGb:F1} GB");
        sb.AppendLine($"Disk: C: {hw.FreeCDriveGb:F2} GiB free | {hw.InstallDriveLetter} {hw.FreeInstallDriveGb:F2} GiB free | BudgetOk: {hw.DiskBudgetOk}");
        sb.AppendLine();
        sb.AppendLine("=== Titles ===");
        foreach (var t in targets)
        {
            sb.Append($"[{t.Id}] installed={t.Installed}");
            if (t.Installed && !string.IsNullOrWhiteSpace(t.Folder) && Directory.Exists(t.Folder))
            {
                string? ver = ReadEngineVersion(t.Folder);
                if (!string.IsNullOrEmpty(ver))
                    sb.Append($" engine.version={ver}");
                string iniPath = Path.Combine(t.Folder, Path.GetFileName(t.IniName));
                string logPath = Path.Combine(t.Folder, Path.GetFileName(t.LogName));
                if (File.Exists(iniPath))
                    sb.Append($" ini={new FileInfo(iniPath).Length}B");
                if (File.Exists(logPath))
                    sb.Append($" log={new FileInfo(logPath).Length}B");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    static string? ReadEngineVersion(string folder)
    {
        foreach (var rel in new[] { Path.Combine("runtime", "engine.version"), "engine.version" })
        {
            string p = Path.Combine(folder, rel);
            if (!File.Exists(p)) continue;
            try
            {
                string s = File.ReadAllText(p, Encoding.UTF8).Trim();
                if (s.Length > 0) return s;
            }
            catch { }
        }
        return null;
    }

    static void AddTextEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var s = entry.Open();
        byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        s.Write(bytes, 0, bytes.Length);
    }

    static void AddFileTail(ZipArchive zip, string entryName, string sourcePath, long maxBytes)
    {
        if (!File.Exists(sourcePath)) return;
        try
        {
            using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long len = src.Length;
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using var dst = entry.Open();
            if (maxBytes > 0 && len > maxBytes)
            {
                byte[] banner = Encoding.UTF8.GetBytes($"[truncated: keeping last {maxBytes} of {len} bytes]\n");
                dst.Write(banner, 0, banner.Length);
                src.Seek(len - maxBytes, SeekOrigin.Begin);
            }
            src.CopyTo(dst);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddTextEntry(zip, entryName + ".error.txt", $"Could not read file: {ex.Message}\n");
        }
    }
}
