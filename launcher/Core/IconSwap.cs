using System.ComponentModel;
using System.Runtime.InteropServices;

namespace XC2.Core;

/// <summary>
/// The engine of Xenoblade 2 and 3 is one program with two covers inside, and Windows shows the first. The copy beside
/// Xenoblade 3 gets its own in front. Nothing depends on it: when it can not be done, the other cover stays.
/// </summary>
public static class IconSwap
{
    const nint GroupIcon = 14;

    public static bool PutFirst(string program, ushort icon)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            byte[] group;
            nint module = LoadLibraryExW(program, 0, 0x22); // as data
            if (module == 0) return false;
            ushort language = 0;
            try
            {
                nint found = FindResourceW(module, icon, GroupIcon), loaded = found == 0 ? 0 : LoadResource(module, found);
                if (loaded == 0) return false;
                group = new byte[SizeofResource(module, found)];
                Marshal.Copy(LockResource(loaded), group, 0, group.Length);
                EnumResourceLanguagesW(module, GroupIcon, 1, (_, _, _, l, _) => { language = l; return false; }, 0);
            }
            finally { FreeLibrary(module); }
            nint update = BeginUpdateResourceW(program, false);
            if (update == 0) return false;
            bool put = UpdateResourceW(update, GroupIcon, 1, language, group, (uint)group.Length);
            return EndUpdateResourceW(update, !put) && put;
        }
        catch (Exception e) when (e is Win32Exception or IOException or DllNotFoundException) { LauncherLog.Write("icon: " + e.Message); return false; }
    }

    delegate bool EachLanguage(nint module, nint type, nint name, ushort language, nint more);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint LoadLibraryExW(string file, nint zero, uint flags);
    [DllImport("kernel32")] static extern bool FreeLibrary(nint module);
    [DllImport("kernel32")] static extern nint FindResourceW(nint module, nint name, nint type);
    [DllImport("kernel32")] static extern nint LoadResource(nint module, nint found);
    [DllImport("kernel32")] static extern uint SizeofResource(nint module, nint found);
    [DllImport("kernel32")] static extern nint LockResource(nint loaded);
    [DllImport("kernel32")] static extern bool EnumResourceLanguagesW(nint module, nint type, nint name, EachLanguage each, nint more);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint BeginUpdateResourceW(string file, bool clear);
    [DllImport("kernel32", SetLastError = true)] static extern bool UpdateResourceW(nint update, nint type, nint name, ushort language, byte[] data, uint size);
    [DllImport("kernel32", SetLastError = true)] static extern bool EndUpdateResourceW(nint update, bool discard);
}
