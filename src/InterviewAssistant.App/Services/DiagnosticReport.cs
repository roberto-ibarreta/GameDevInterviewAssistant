using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.App.Services;

/// <summary>
/// Builds a sanitized diagnostic report for troubleshooting. It is shown for review and saved only when
/// the user chooses; it is never uploaded. Excluded: API keys, transcripts, prompts, answers, profile and
/// job text. Redacted: secrets, the Windows user name and e-mail addresses in log lines.
/// </summary>
public static partial class DiagnosticReport
{
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    public static string Sanitize(string text)
    {
        var (clean, _) = Knowledge.Ingestion.ImportSafety.RedactSecrets(text);
        clean = Email().Replace(clean, "[email]");
        var user = Environment.UserName;
        if (user.Length > 1) clean = clean.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        return clean;
    }

    public static async Task<string> BuildAsync(AppPaths paths, AppSettings s, ISecretStore secrets, SessionDiagnostics diagnostics,
        IReadOnlyList<(string Table, long Rows)> tables, string integrity, IReadOnlyList<string> audioDevices)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# GameDev Interview Assistant — diagnostic report");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}. Review before sharing; nothing was uploaded.");
        sb.AppendLine().AppendLine("## Versions");
        sb.AppendLine($"App {AppInfo.Version} (assembly {AppInfo.AssemblyVersion}) · database schema {AppInfo.DatabaseSchemaVersion} · settings schema {AppInfo.SettingsSchemaVersion}");
        sb.AppendLine($"Built-in prompts {AppInfo.PromptResourcesVersion} · knowledge packs {AppInfo.KnowledgePacksVersion} · backup format {AppInfo.BackupFormatVersion}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version} ({System.Runtime.InteropServices.RuntimeInformation.OSDescription}) · {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"{Environment.ProcessorCount} logical CPUs · {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024 / 1024.0:0.0} GB available to .NET");
        sb.AppendLine().AppendLine("## Dependencies");
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName())
                     .Where(n => n.Name is { } x && (x.StartsWith("NAudio", StringComparison.Ordinal) || x is "Anthropic" or "Wpf.Ui" or "Microsoft.Data.Sqlite" or "ToolGood.Words.Pinyin"
                         or "UglyToad.PdfPig" or "DocumentFormat.OpenXml" or "PdfSharp" or "Serilog" or "CommunityToolkit.Mvvm" or "ICSharpCode.AvalonEdit" or "System.Speech"))
                     .OrderBy(n => n.Name))
            sb.AppendLine($"- {a.Name} {a.Version}");
        sb.AppendLine().AppendLine("## Configuration summary (no keys, no personal text)");
        sb.AppendLine($"Capture: {s.Audio.CaptureMode} · transcription: {s.Transcription.Provider} · transcribe candidate: {s.Transcription.TranscribeCandidate}");
        foreach (var p in s.Providers)
        {
            var hasKey = p.Kind != Core.Models.LlmProviderKind.Mock && await secrets.ExistsAsync(ProviderProfile.ApiKeySecretName(p.Id));
            sb.AppendLine($"- Provider {(p.Id == s.ActiveProviderId ? "(active) " : "")}{p.Kind} · model {p.Model} · {(p.Enabled ? "enabled" : "disabled")} · key stored: {(hasKey ? "yes" : "no")} · endpoint host: {HostOf(p.Endpoint)}");
        }
        sb.AppendLine($"Answer language {s.Language.AnswerLanguage} · Pinyin {(s.Language.ShowPinyin ? s.Language.PinyinFormat.ToString() : "off")} · order {s.Language.DisplayOrder}");
        sb.AppendLine($"Knowledge: {(s.Knowledge.Enabled ? "on" : "off")}, mode {s.Knowledge.Mode}, embeddings {s.Knowledge.EmbeddingProvider}, timeout {s.Knowledge.RetrievalTimeoutMs} ms · AI extraction {(s.Knowledge.AllowLlmExtraction ? "allowed" : "off")}");
        sb.AppendLine($"Privacy: store transcripts {s.Privacy.StoreTranscripts}, store suggestions {s.Privacy.StoreSuggestions}, retention {s.Privacy.RetentionDays} days, log sensitive content {s.Privacy.LogSensitiveContent}");
        sb.AppendLine($"Logging: {s.Diagnostics.LogLevel}, keep {s.Diagnostics.LogRetentionDays} days");
        sb.AppendLine().AppendLine("## Audio devices");
        foreach (var d in audioDevices) sb.AppendLine("- " + Sanitize(d));
        if (audioDevices.Count == 0) sb.AppendLine("- (not enumerated)");
        sb.AppendLine().AppendLine("## Performance (measured in this app session)");
        sb.AppendLine($"Startup: {StartupMetrics.StartupMs:F0} ms after OnStartup · {StartupMetrics.SinceProcessStartMs:F0} ms since process start");
        if (StartupMetrics.Phases.Count > 0) sb.AppendLine($"Startup phases: {StartupMetrics.PhaseSummary}");
        string Fmt(LatencySummary? x) => x?.ToString() ?? "n/a";
        sb.AppendLine($"Answers: {diagnostics.AnswersCompleted} completed, {diagnostics.AnswersCancelled} cancelled, {diagnostics.AnswersFailed} failed");
        sb.AppendLine($"First token {Fmt(diagnostics.Summarize(x => x.FirstTokenMs))} · first sentence {Fmt(diagnostics.Summarize(x => x.FirstSentenceMs))} · complete {Fmt(diagnostics.Summarize(x => x.TotalMs))}");
        sb.AppendLine($"Retrieval {Fmt(diagnostics.RetrievalLatency())} · timeouts {diagnostics.RetrievalTimeouts} · failures {diagnostics.RetrievalFailures}");
        sb.AppendLine($"Process: {Environment.WorkingSet / 1024 / 1024} MB working set · {GC.GetTotalMemory(false) / 1024 / 1024} MB managed · GC gen0/1/2: {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
        sb.AppendLine().AppendLine("## Database");
        sb.AppendLine($"Integrity: {integrity} · file {(File.Exists(paths.DatabaseFile) ? new FileInfo(paths.DatabaseFile).Length / 1024.0 / 1024.0 : 0):0.0} MB");
        foreach (var (t, n) in tables) sb.AppendLine($"- {t}: {n} rows");
        sb.AppendLine().AppendLine("## Recent warnings and errors (sanitized)");
        foreach (var line in RecentProblems(paths.LogsDirectory, 60)) sb.AppendLine("    " + Sanitize(line));
        return sb.ToString();
    }

    private static string HostOf(string? endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.Host : "(default)";

    /// <summary>Last warning / error lines from the newest log file (the log never contains transcripts unless the user enabled it).</summary>
    public static IReadOnlyList<string> RecentProblems(string logsDirectory, int max)
    {
        if (!Directory.Exists(logsDirectory)) return [];
        var newest = new DirectoryInfo(logsDirectory).GetFiles("app-*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (newest is null) return [];
        try
        {
            using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (reader.ReadLine() is { } l)
                if (l.Contains("[WRN]", StringComparison.Ordinal) || l.Contains("[ERR]", StringComparison.Ordinal) || l.Contains("[FTL]", StringComparison.Ordinal))
                    lines.Add(l.Length > 400 ? l[..400] + "…" : l);
            return lines.TakeLast(max).ToList();
        }
        catch (IOException) { return []; }
    }
}
