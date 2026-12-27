using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using XC2.Core;

namespace XC2.Launcher.Host;

public sealed class LinuxHost(Content content, string profileDir, bool devTools) : ILauncherHost
{
    readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> dialogs = new();
    readonly object gate = new();
    StreamWriter? toChromium;
    int nextDialog;
    public event Action<string, string[]>? Message;
    public event Action? Closing;
    public Func<string>? PageScript { get; set; }

    // The page speaks to window.chrome.webview, as on Windows. The preload can only offer its own name, so this ties them, before any script of the page.
    const string Bridge = "window.chrome=window.chrome||{};if(!window.chrome.webview)window.chrome.webview=window.xc2WebView;";

    public static void RequestActivation()
    {
        try { File.WriteAllText(Path.Combine(LauncherPaths.DataDir, "activate"), DateTime.UtcNow.Ticks.ToString()); }
        catch (IOException ex) { LauncherLog.Write("activate request: " + ex.Message); }
    }

    public void Run()
    {
        var hostDir = Path.Combine(AppContext.BaseDirectory, "linux-host");
        var executable = Path.Combine(hostDir, "electron", "electron");
        var script = Path.Combine(hostDir, "main.cjs");
        if (!File.Exists(executable) || !File.Exists(script))
            throw new FileNotFoundException("O host Chromium do launcher não foi encontrado.", executable);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            WorkingDirectory = hostDir,
        };
        start.ArgumentList.Add(script);
        start.Environment["XC2_CHROMIUM_PROFILE"] = profileDir;
        start.Environment["XC2_CHROMIUM_DEV"] = devTools ? "1" : "0";
        using var child = Process.Start(start) ?? throw new IOException("Não foi possível iniciar o launcher.");
        child.ErrorDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
                LauncherLog.Write("chromium: " + eventArgs.Data);
        };
        child.BeginErrorReadLine();
        lock (gate)
        {
            toChromium = child.StandardInput;
            toChromium.AutoFlush = true;
        }
        using var activations = new FileSystemWatcher(LauncherPaths.DataDir, "activate");
        activations.Created += (_, _) => Activate();
        activations.Changed += (_, _) => Activate();
        activations.EnableRaisingEvents = true;
        try
        {
            while (child.StandardOutput.ReadLine() is { } line)
                Receive(line);
        }
        finally
        {
            lock (gate)
            {
                toChromium?.Close();
                toChromium = null;
            }
            Closing?.Invoke();
            foreach (var completion in dialogs.Values)
                completion.TrySetResult(null);
        }
        child.WaitForExit();
        if (child.ExitCode != 0)
            throw new IOException($"O host Chromium encerrou com código {child.ExitCode}.");
    }

    void Receive(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var json = doc.RootElement;
            switch (json.GetProperty("type").GetString())
            {
                case "message":
                    var paths = json.TryGetProperty("paths", out var values)
                        ? values.EnumerateArray().Select(p => p.GetString() ?? "").Where(p => p.Length > 0).ToArray()
                        : [];
                    Message?.Invoke(json.GetProperty("message").GetString() ?? "", paths);
                    break;
                case "content":
                    int id = json.GetProperty("id").GetInt32();
                    string path = json.GetProperty("path").GetString() ?? "";
                    _ = Task.Run(() => Serve(id, path));
                    break;
                case "log":
                    LauncherLog.Write(json.GetProperty("text").GetString() ?? "");
                    break;
                case "dialog":
                    if (dialogs.TryRemove(json.GetProperty("id").GetInt32(), out var completion))
                        completion.TrySetResult(json.GetProperty("selected").GetString());
                    break;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Write("chromium bridge: " + ex.Message);
        }
    }

    void Serve(int id, string path)
    {
        var item = path == "/ui/host.js" ? (System.Text.Encoding.UTF8.GetBytes(Bridge + (ILauncherHost.PreviewMode ? "window.launcherPreview=true;Object.defineProperty(document,'hidden',{get:()=>false});" : "") + PageScript?.Invoke()), "text/javascript; charset=utf-8") : content.Get(path);
        if (path == "/ui/index.html" && item is { } page)
            item = (System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(page.Data).Replace("<head>", "<head>\n  <script src=\"host.js\"></script>", StringComparison.Ordinal)), page.Mime);
        Send(new { type = "content", id, mime = item?.Mime, data = item is { } value ? Convert.ToBase64String(value.Data) : null });
    }

    bool Send(object value)
    {
        lock (gate)
        {
            if (toChromium == null) return false;
            try
            {
                toChromium.WriteLine(JsonSerializer.Serialize(value));
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    public void Post(string json) => Send(new { type = "post", message = json });
    public void Quiet(bool on) { if (on) _ = Task.Run(() => Housekeeping.Now(true)); }
    public void Minimize() => Window("minimize");
    public void ToggleMaximize() => Window("toggleMaximize");
    public void Close() => Window("close");
    public void Activate() => Window("activate");
    void Window(string action) => Send(new { type = "window", action });

    public string? PickFolder(string title) => Pick(Lang.T(title), true, "", "");
    public string? PickFile(string title, string filterName, string filterSpec) => Pick(Lang.T(title), false, Lang.T(filterName), filterSpec);

    string? Pick(string title, bool folder, string filterName, string filterSpec)
    {
        int id = Interlocked.Increment(ref nextDialog);
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialogs[id] = completion;
        try
        {
            return Send(new { type = "dialog", id, title, folder, filterName, filterSpec })
                ? completion.Task.GetAwaiter().GetResult()
                : null;
        }
        finally { dialogs.TryRemove(id, out _); }
    }
}