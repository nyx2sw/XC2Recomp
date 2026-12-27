using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using XC2.Core;

namespace XC2.Launcher;

/// <summary>
/// Gives memory back. The launcher reads big things for a moment (the index of the game, pictures, sounds) and then only waits,
/// and a program that only waits never gets round to cleaning up by itself.
/// </summary>
public static class Housekeeping
{
    static readonly object gate = new();
    static Timer? timer;
    public static Action? Release;

    /// <summary>Clean up once nothing big was read for a few seconds.</summary>
    public static void Soon()
    {
        lock (gate)
        {
            timer ??= new Timer(_ => { if (GC.GetGCMemoryInfo().TotalCommittedBytes > 24L << 20) Now(false); });
            timer.Change(4000, Timeout.Infinite);
        }
    }

    /// <param name="rest">The window is out of sight: let Windows take the pages nobody is using too.</param>
    public static void Now(bool rest)
    {
        try
        {
            Release?.Invoke();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
#if !XC2_LINUX
            if (rest) using (var me = Process.GetCurrentProcess()) K32EmptyWorkingSet(me.Handle);
#endif
        }
        catch (Exception ex) { LauncherLog.Write("housekeeping: " + ex.Message); }
    }

#if !XC2_LINUX
    [DllImport("kernel32.dll")] static extern bool K32EmptyWorkingSet(IntPtr process);
#endif
}
