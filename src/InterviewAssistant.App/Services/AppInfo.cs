using System.Diagnostics;
using System.IO;
using System.Reflection;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.App.Services;

/// <summary>Every version number the app carries (About / Diagnostics / diagnostic report).</summary>
public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public static string AssemblyVersion => typeof(AppInfo).Assembly.GetName().Version?.ToString() ?? "";
    public static int DatabaseSchemaVersion => Storage.SqliteSessionRepository.SchemaVersion;
    public static string PromptResourcesVersion => Core.Prompting.BuiltInPrompts.Version;
    public static string KnowledgePacksVersion => $"{Knowledge.Packs.KnowledgePacks.Version} (index format {Knowledge.Packs.KnowledgePacks.IndexFormat})";
    public static int BackupFormatVersion => Storage.BackupManager.FormatVersion;
    public static int SettingsSchemaVersion => AppSettings.CurrentSchemaVersion;
    public static bool IsPrerelease => Version.Contains('-');
}

/// <summary>Measured start-up times (shown in Diagnostics; never estimated).</summary>
public static class StartupMetrics
{
    public static double? StartupMs { get; private set; }
    public static double? SinceProcessStartMs { get; private set; }

    private static readonly List<(string Name, double Ms)> _phases = [];
    private static double _lastPhaseEnd;

    /// <summary>Startup phases as "name duration" pairs (this launch), e.g. for the log and the diagnostic report.</summary>
    public static IReadOnlyList<(string Name, double Ms)> Phases => _phases;
    /// <summary>Working set / private bytes / managed heap of this process right now, in MB.</summary>
    public static string MemorySummary()
    {
        using var p = Process.GetCurrentProcess();
        return $"ws {p.WorkingSet64 / 1048576.0:F0} MB private {p.PrivateMemorySize64 / 1048576.0:F0} MB managed {GC.GetTotalMemory(false) / 1048576.0:F0} MB";
    }

    public static string PhaseSummary => string.Join(" · ", _phases.Select(p => $"{p.Name} {p.Ms:F0} ms"));

    /// <summary>Records the time since the previous phase ended (<paramref name="sinceOnStartup"/> is cumulative).</summary>
    public static void Phase(string name, TimeSpan sinceOnStartup)
    {
        var now = sinceOnStartup.TotalMilliseconds;
        _phases.Add((name, now - _lastPhaseEnd));
        _lastPhaseEnd = now;
    }

    public static void Record(TimeSpan sinceOnStartup)
    {
        StartupMs = sinceOnStartup.TotalMilliseconds;
        try
        {
            using var p = Process.GetCurrentProcess();
            SinceProcessStartMs = (DateTime.Now - p.StartTime).TotalMilliseconds;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            SinceProcessStartMs = null;
        }
    }
}

/// <summary>Applies the configured log level and deletes daily log files older than the retention period.</summary>
public static class LogMaintenance
{
    public static void Apply(DiagnosticsSettings settings, string? logsDirectory)
    {
        App.LogLevel.MinimumLevel = settings.LogLevel switch
        {
            AppLogLevel.Debug => Serilog.Events.LogEventLevel.Debug,
            AppLogLevel.Warning => Serilog.Events.LogEventLevel.Warning,
            AppLogLevel.Error => Serilog.Events.LogEventLevel.Error,
            _ => Serilog.Events.LogEventLevel.Information,
        };
        if (logsDirectory is not null) DeleteOldLogs(logsDirectory, settings.LogRetentionDays);
    }

    public static int DeleteOldLogs(string logsDirectory, int days)
    {
        if (!Directory.Exists(logsDirectory)) return 0;
        var cutoff = DateTime.UtcNow.AddDays(-days);
        var deleted = 0;
        foreach (var f in Directory.EnumerateFiles(logsDirectory, "app-*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(f) < cutoff) { File.Delete(f); deleted++; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return deleted;
    }

    /// <summary>Deletes all log files except the one currently being written.</summary>
    public static int ClearLogs(string logsDirectory)
    {
        var deleted = 0;
        foreach (var f in Directory.EnumerateFiles(logsDirectory, "*.log"))
        {
            try { File.Delete(f); deleted++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the active file is locked
        }
        return deleted;
    }
}
