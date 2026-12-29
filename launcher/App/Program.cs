using System.Runtime.InteropServices;
using XC2.Core;
using XC2.Launcher.Host;

namespace XC2.Launcher;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        LauncherLog.Init();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LauncherLog.Write("unhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { LauncherLog.Write("task: " + e.Exception.GetBaseException().Message); e.SetObserved(); };
        bool devTools = args.Any(a => a.Equals("--dev", StringComparison.OrdinalIgnoreCase));
        bool shotMode = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XC2_LAUNCHER_SHOT"));

        // If relaunched right after self-update, wait for the previous launcher instance to release the mutex
        int prevPid = ParseIntArg(args, "--updated-from");
        string? updatedVersion = ParseStringArg(args, "--updated-version");
        if (prevPid > 0)
            LauncherUpdater.WaitForPreviousProcess(prevPid);

        // Single-instance guard (bypassed only during automated screenshot QA if needed)
        string mutexName = PlatformFiles.IsLinux
            ? "XC2PCEditionLauncherSingleInstance"
            : @"Local\XC2PCEditionLauncherSingleInstance";
        using var mutex = new Mutex(true, mutexName, out bool isFirst);
        string? play = ParseStringArg(args, "--play");
        if (play != null && !SteamIntegration.GameNames.ContainsKey(play)) play = null;
        if (!isFirst && !shotMode)
        {
            if (play != null) Backend.LeaveRequest(play);
#if XC2_LINUX
            LinuxHost.RequestActivation();
#else
            FocusExistingLauncher();
#endif
            if (play != null) StayWhile(play); // Steam counts the hours of what it opened
            return 0;
        }

        var asm = typeof(Program).Assembly; // a folder of the page keeps the build's own separator in the name
        Lang.Open = name => asm.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\', '/') == name) is { } found ? asm.GetManifestResourceStream(found) : null;
        Lang.Use(LauncherConfig.Load().Language);
        var projectRoot = GameInstall.FindProjectRoot();
        try
        {
            LauncherUpdater.RecoverInterruptedUpdate(projectRoot);
            LauncherUpdater.CleanupPreviousBinary(Environment.ProcessPath);
        }
        catch (Exception ex)
        {
            LauncherLog.Write($"update recovery: {ex.Message}");
#if XC2_LINUX
            Console.Error.WriteLine(Lang.T(ex.Message));
#else
            MessageBoxW(IntPtr.Zero, Lang.T(ex.Message), Lang.T("Recuperação da atualização"), 0x10);
#endif
            return 4;
        }
#if !XC2_LINUX
        if (WinHost.RuntimeVersion() == null)
        {
            MessageBoxW(IntPtr.Zero,
                Lang.T("O launcher precisa do Microsoft Edge WebView2 Runtime, que não está neste PC. Instale pelo site da Microsoft e abra de novo."),
                "Xenoblade Chronicles 2 · PC Edition", 0x10);
            return 3;
        }

#endif
        var config = LauncherConfig.Load();
        var content = new Content();
#if XC2_LINUX
        ILauncherHost host = new LinuxHost(content, LauncherPaths.WebViewDataDir, devTools);
#else
        ILauncherHost host = new WinHost(content, LauncherPaths.WebViewDataDir, devTools);
#endif
        host.PageScript = () => Lang.PageScript(config.Language);
        var backend = new Backend(host, content, projectRoot, config, updatedVersion) { PlayAtStart = play };

        host.Message += backend.OnMessage;
        LauncherLog.Write($"startup: v{LauncherUpdater.CurrentVersion}, root={projectRoot}, host={(PlatformFiles.IsLinux ? "Chromium" : "WebView2")}");

        host.Run();
        return 0;
    }

    static void StayWhile(string game)
    {
        string name = Path.GetFileNameWithoutExtension(game == "de" ? PlatformFiles.One : game == "xc3" ? PlatformFiles.Three : PlatformFiles.Game);
        bool Open() { var all = System.Diagnostics.Process.GetProcessesByName(name); foreach (var p in all) p.Dispose(); return all.Length > 0; }
        for (int i = 0; i < 300 && !Open(); i++) Thread.Sleep(2000); // the effects may be on their way first
        while (Open()) Thread.Sleep(2000);
    }

    static int ParseIntArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out var v))
                return v;
        return 0;
    }

    static string? ParseStringArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
                return args[i + 1];
        return null;
    }

#if !XC2_LINUX
    static void FocusExistingLauncher()
    {
        var h = FindWindowW("XC2PCLauncherWindow", null);
        if (h != IntPtr.Zero)
        {
            if (IsIconic(h)) ShowWindow(h, 9);
            SetForegroundWindow(h);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);
#endif
}
