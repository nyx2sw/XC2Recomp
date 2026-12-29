namespace XC2.Core;

public static class PlatformFiles
{
    public static bool IsLinux => OperatingSystem.IsLinux();
    public static string Game => IsLinux ? "xenoblade2" : "xenoblade2.exe";
    public static string Compiler => IsLinux ? "scarletnx" : "scarletnx.exe";
    public static string Aot => IsLinux ? "xenoblade2_code.so" : "xenoblade2_code.dll";
    public static string Launcher => IsLinux ? "Xenoblade2Launcher" : "Xenoblade2Launcher.exe";
    public static string NativeUi => IsLinux ? "native_ui.so" : "native_ui.dll";
    public static string Presence => IsLinux ? "presence.so" : "presence.dll";
    public static string DlssBridge => IsLinux ? "snx_dlss.so" : "snx_dlss.dll";
    public static string DlssLibrary => IsLinux ? "libnvidia-ngx-dlss.so" : "nvngx_dlss.dll";
    public static string Zstd => IsLinux ? "libzstd.so.1" : "libzstd.dll";
    public static string Three => IsLinux ? "xenoblade3" : "xenoblade3.exe";
    public static string One => IsLinux ? "xenoblade1" : "xenoblade1.exe";
    public static string OneAot => IsLinux ? "xenoblade1_code.so" : "xenoblade1_code.dll";
    public static string ThreeAot => IsLinux ? "xenoblade3_code.so" : "xenoblade3_code.dll";
    /// <summary>What the engine needs beside itself, by path inside its folder. On Linux most of it is built in, and the rest is in lib/.</summary>
    public static string[] EngineLibraries(string folder) => IsLinux
        ? [.. new[] { Zstd }.Where(f => File.Exists(Path.Combine(folder, f))), .. Directory.Exists(Path.Combine(folder, "lib")) ? Directory.EnumerateFiles(Path.Combine(folder, "lib")).Select(f => "lib/" + Path.GetFileName(f)) : []]
        : [.. Directory.EnumerateFiles(folder, "*.dll").Select(f => Path.GetFileName(f)!).Where(f => f.StartsWith("lib", StringComparison.OrdinalIgnoreCase) || f.Equals("zlib1.dll", StringComparison.OrdinalIgnoreCase))];
    public static bool WholeEngine(string program) => File.Exists(program) && WholeLibraries(Path.GetDirectoryName(program)!);
    public static bool WholeLibraries(string folder)
    {
        return File.Exists(Path.Combine(folder, Zstd)) && (IsLinux || File.Exists(Path.Combine(folder, "libLLVM-23.dll")));
    }
    public static StringComparer PathComparer => IsLinux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    public static StringComparison PathComparison => IsLinux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>The drive of a path that may not exist yet. On Linux every path has the same root, so the nearest folder answers for its own mount.</summary>
    public static string Drive(string path)
    {
        string at = Path.GetFullPath(path);
        if (!IsLinux) return Path.GetPathRoot(at)!;
        while (!Directory.Exists(at)) at = Path.GetDirectoryName(at) ?? "/";
        return at;
    }

    public static void CopyFile(string source, string destination, bool overwrite = false)
    {
        File.Copy(source, destination, overwrite);
        if (OperatingSystem.IsLinux())
        {
            const UnixFileMode special = UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit;
            File.SetUnixFileMode(destination, File.GetUnixFileMode(source) & ~special);
        }
    }

    public static string LocalPath(string relative) =>
        relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
}
