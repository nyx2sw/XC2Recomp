namespace XC2.Launcher.Host;

public interface ILauncherHost
{
    /// <summary>Pictures of the screens for checking: nothing is opened, installed or changed.</summary>
    static bool PreviewMode => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XC2_LAUNCHER_SHOT"));
    /// <summary>Runs before anything of the page (the language).</summary>
    Func<string>? PageScript { get; set; }
    event Action? Closing;
    /// <summary>A game is open: the launcher keeps to itself.</summary>
    void Quiet(bool on);
    event Action<string, string[]>? Message;
    void Run();
    void Post(string json);
    void Minimize();
    void ToggleMaximize();
    void Close();
    void Activate();
    string? PickFolder(string title);
    string? PickFile(string title, string filterName, string filterSpec);
}