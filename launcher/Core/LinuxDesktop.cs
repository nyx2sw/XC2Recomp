using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace XC2.Core;

internal static partial class LinuxDesktop
{
    public static HardwareInfo Probe(string installDir)
    {
        var (name, vendor, vram) = Gpu();
        var (w, h, hz) = Display();
        var install = Path.GetFullPath(installDir);
        var mount = DriveInfo.GetDrives()
            .Where(d => Path.IsPathFullyQualified(d.Name) &&
                (install == d.Name.TrimEnd('/') || install.StartsWith(d.Name.EndsWith('/') ? d.Name : d.Name + "/", StringComparison.Ordinal)))
            .OrderByDescending(d => d.Name.Length).FirstOrDefault();
        double freeInstall = DiskFree(install);
        double freeHome = DiskFree(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        double memory = 0;
        try
        {
            var text = File.ReadLines("/proc/meminfo").First(line => line.StartsWith("MemTotal:", StringComparison.Ordinal));
            if (long.TryParse(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1], out long kb))
                memory = Math.Round(kb / 1048576.0, 1);
        }
        catch (IOException) { }
        return new HardwareInfo(name, vendor, name.Contains("RTX", StringComparison.OrdinalIgnoreCase), vram,
            w, h, hz, memory, freeHome, freeInstall, mount?.Name ?? "/", freeHome >= 20 && freeInstall >= 15);
    }

    static (string Name, string Vendor, double Vram) Gpu()
    {
        var tools = Run("nvidia-smi", "--query-gpu=name,memory.total", "--format=csv,noheader,nounits");
        if (tools?.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Split(',', 2) is { Length: 2 } nvidia &&
            double.TryParse(nvidia[1], CultureInfo.InvariantCulture, out double mb))
            return (nvidia[0].Trim(), "NVIDIA", Math.Round(mb / 1024, 1));
        var text = Run("vulkaninfo", "--summary") ?? "";
        var devices = DeviceName().Matches(text).Select(m => m.Groups[1].Value.Trim());
        var name = devices.FirstOrDefault(n => !n.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
                                             && !n.Contains("lavapipe", StringComparison.OrdinalIgnoreCase));
        if (name != null)
        {
            var vendor = name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD"
                : name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel"
                : name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ? "NVIDIA"
                : "Outro";
            return (name, vendor, DrmMemory(vendor));
        }
        if (Directory.Exists("/sys/class/drm"))
        {
            foreach (var p in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
            {
                try
                {
                    var id = File.ReadAllText(Path.Combine(p, "device/vendor")).Trim();
                    var vendor = id switch { "0x1002" => "AMD", "0x8086" => "Intel", "0x10de" => "NVIDIA", _ => "Outro" };
                    return (vendor + " Vulkan", vendor, DrmMemory(vendor));
                }
                catch (IOException) { }
            }
        }
        return (devices.FirstOrDefault() ?? "GPU Vulkan", "Desconhecido", 0);
    }

    static double DrmMemory(string vendor)
    {
        if (!Directory.Exists("/sys/class/drm")) return 0;
        var vendorId = vendor switch { "AMD" => "0x1002", "Intel" => "0x8086", "NVIDIA" => "0x10de", _ => "" };
        long total = 0;
        foreach (var card in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
        {
            try
            {
                var device = Path.Combine(card, "device");
                if (File.ReadAllText(Path.Combine(device, "vendor")).Trim() == vendorId &&
                    long.TryParse(File.ReadAllText(Path.Combine(device, "mem_info_vram_total")).Trim(), out long bytes))
                    total = Math.Max(total, bytes);
            }
            catch (IOException) { }
        }
        return Math.Round(total / (double)(1L << 30), 1);
    }

    static (int W, int H, int Hz) Display()
    {
        var match = CurrentMode().Match(Run("xrandr", "--current") ?? "");
        if (!match.Success) return (1920, 1080, 60);
        int width = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int height = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        int refresh = (int)Math.Round(double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        return (width, height, refresh > 0 ? refresh : 60);
    }

    public static bool ActivateGame()
    {
        string? windows = Run("wmctrl", "-lp");
        if (windows == null) return false;
        var pids = Process.GetProcessesByName("xenoblade2").Select(p =>
        {
            using (p) return p.Id.ToString(CultureInfo.InvariantCulture);
        }).ToHashSet();
        foreach (var line in windows.Split('\n'))
        {
            var fields = line.Split((char[]?)null, 5, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length >= 3 && pids.Contains(fields[2]) && WindowId().IsMatch(fields[0]))
                return Run("wmctrl", "-ia", fields[0]) != null;
        }
        return false;
    }

    static double DiskFree(string path)
    {
        try
        {
            while (!Directory.Exists(path))
                path = Path.GetDirectoryName(path) ?? "/";
            return Math.Round(new DriveInfo(path).AvailableFreeSpace / (double)(1L << 30), 2);
        }
        catch { return 0; }
    }

    static string? Run(string program, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var proc = Process.Start(start);
            if (proc == null) return null;
            var output = proc.StandardOutput.ReadToEndAsync();
            var errors = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(1800)) { proc.Kill(); return null; }
            if (proc.ExitCode != 0) return null;
            _ = errors.GetAwaiter().GetResult();
            return output.GetAwaiter().GetResult();
        }
        catch { return null; }
    }

    [GeneratedRegex(@"deviceName\s*=\s*([^\r\n]+)")]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"(?m)^\s*(\d+)x(\d+)\s+[^\r\n]*?([\d.]+)\*")]
    private static partial Regex CurrentMode();

    [GeneratedRegex("^0x[0-9a-fA-F]+$")]
    private static partial Regex WindowId();
}
