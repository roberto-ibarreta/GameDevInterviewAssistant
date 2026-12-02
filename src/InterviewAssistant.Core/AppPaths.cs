namespace InterviewAssistant.Core;

/// <summary>Local-first storage locations. All data lives under one root so it can be deleted completely.</summary>
public sealed class AppPaths
{
    public const string AppFolderName = "GameDevInterviewAssistant";

    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName);
    }

    /// <summary>A file with this name next to the executable switches to portable mode (data in "Data" beside the app).</summary>
    public const string PortableMarkerFileName = "portable.marker";
    public const string PortableDataFolderName = "Data";

    /// <summary>
    /// Data location for an app installed in <paramref name="appDirectory"/>: the per-user folder under
    /// %LocalAppData% (installer), or "&lt;app&gt;\Data" when the portable marker file is present (portable ZIP).
    /// </summary>
    public static AppPaths Resolve(string appDirectory) =>
        File.Exists(Path.Combine(appDirectory, PortableMarkerFileName))
            ? new AppPaths(Path.Combine(appDirectory, PortableDataFolderName)) { IsPortable = true }
            : new AppPaths();

    public string Root { get; }
    public bool IsPortable { get; private init; }
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string SecretsDirectory => Path.Combine(Root, "secrets");
    public string DatabaseFile => Path.Combine(Root, "sessions.db");
    public string LogsDirectory => Path.Combine(Root, "logs");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(SecretsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
