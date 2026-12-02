using System.Text.RegularExpressions;

namespace InterviewAssistant.Knowledge.Ingestion;

/// <summary>
/// Safety rules applied to every import. Imported files are untrusted data: they are only read, never
/// executed; embedded links are never followed; secrets are redacted before indexing; credential files
/// and build / engine cache folders are skipped; symbolic links and paths that escape the chosen folder
/// are refused.
/// </summary>
public static partial class ImportSafety
{
    /// <summary>Folders never descended into (version control, build output, Unity / Godot caches, IDE state, dependencies).</summary>
    public static readonly IReadOnlyList<string> DefaultExcludedDirectories =
    [
        ".git", ".svn", ".hg", ".vs", ".vscode", ".idea", "bin", "obj", "node_modules", "packages",
        "Library", "Temp", "Logs", "UserSettings", "Build", "Builds", "MemoryCaptures", // Unity
        ".godot", ".import", ".mono", // Godot
    ];

    /// <summary>File-name patterns never imported (secrets, credentials, certificates, keys, databases).</summary>
    public static readonly IReadOnlyList<string> DefaultExcludedFiles =
    [
        ".env", ".env.*", "*.env", "*.pem", "*.key", "*.pfx", "*.p12", "*.crt", "*.cer", "*.der", "*.keystore", "*.jks",
        "*.snk", "id_rsa*", "id_dsa*", "id_ecdsa*", "id_ed25519*", "*credential*", "*secret*", "*.secrets",
        "*password*", "*.kdbx", "*.db", "*.sqlite", "*.sqlite3", "*.mdb", "*.npmrc", "*.pypirc", ".netrc", "*.ppk",
        "google-services.json", "GoogleService-Info.plist", "*.mobileprovision", "*.unitypackage",
    ];

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(-----END [A-Z ]*PRIVATE KEY-----|$)")]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"\b(sk-ant-[A-Za-z0-9_\-]{16,}|sk-(proj-)?[A-Za-z0-9_\-]{20,}|AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|xox[abprs]-[A-Za-z0-9\-]{10,}|AIza[0-9A-Za-z_\-]{35}|eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,})")]
    private static partial Regex KnownTokenFormats();

    [GeneratedRegex(@"(?i)\b(api[_\-]?key|secret|password|passwd|pwd|access[_\-]?token|auth[_\-]?token|client[_\-]?secret|connection[_\-]?string)(""?\s*[:=]\s*""?)([^\s""',;]{8,})")]
    private static partial Regex AssignedSecret();

    [GeneratedRegex(@"(?i)(ignore|disregard|forget|override)\s+(all\s+|any\s+|the\s+)?(previous|prior|above|earlier|system)\s+(instructions?|prompts?|rules?|messages?)|\byou\s+are\s+now\b|\bnew\s+instructions?\s*:|\bsystem\s*prompt\b|reveal\s+(your|the)\s+(prompt|instructions|api\s*key)|忽略(之前|以上|前面|所有)(的)?(指令|指示|说明|规则)|你现在是")]
    private static partial Regex InjectionCue();

    /// <summary>Replaces private keys, known API-token formats and "password = …" style assignments.</summary>
    public static (string Text, int Redactions) RedactSecrets(string text)
    {
        var count = 0;
        text = PrivateKeyBlock().Replace(text, _ => { count++; return "[REDACTED PRIVATE KEY]"; });
        text = KnownTokenFormats().Replace(text, _ => { count++; return "[REDACTED TOKEN]"; });
        text = AssignedSecret().Replace(text, m => { count++; return m.Groups[1].Value + m.Groups[2].Value + "[REDACTED]"; });
        return (text, count);
    }

    /// <summary>True when the text contains instructions aimed at an AI model (the text stays data either way).</summary>
    public static bool LooksLikePromptInjection(string text) => InjectionCue().IsMatch(text);

    public static bool IsExcludedDirectory(string name, IReadOnlyCollection<string> extraPatterns) =>
        DefaultExcludedDirectories.Contains(name, StringComparer.OrdinalIgnoreCase) || extraPatterns.Any(p => Matches(p, name));

    public static bool IsExcludedFile(string fileName, string relativePath, IReadOnlyCollection<string> extraPatterns) =>
        DefaultExcludedFiles.Any(p => Matches(p, fileName)) ||
        extraPatterns.Any(p => Matches(p, fileName) || Matches(p, relativePath.Replace('\\', '/')));

    /// <summary>Simple glob: <c>*</c> and <c>?</c>, case-insensitive; <c>**</c> spans folders.</summary>
    public static bool Matches(string pattern, string value)
    {
        pattern = pattern.Trim().Replace('\\', '/').TrimEnd('/');
        if (pattern.Length == 0) return false;
        var regex = "^" + Regex.Escape(pattern).Replace(@"\*\*/", "(.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]") + "$";
        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>
    /// Validates a user-chosen file path: absolute, local or UNC file path, not a device path, not a
    /// symbolic link / junction. Returns the full path.
    /// </summary>
    public static string ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("No path given.");
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.Contains('\0'))
            throw new UnauthorizedAccessException("Device paths cannot be imported.");
        var full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException("Symbolic links are not imported.");
        return full;
    }

    /// <summary>True when <paramref name="candidate"/> is inside <paramref name="root"/> (after full-path normalization).</summary>
    public static bool IsInside(string root, string candidate)
    {
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var c = Path.GetFullPath(candidate);
        return c.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Enumerates importable files under <paramref name="root"/>: skips excluded folders / files, hidden
    /// reparse points (symlinks, junctions — never followed) and anything outside the root. Read-only.
    /// </summary>
    public static IEnumerable<string> EnumerateFiles(string root, IReadOnlyCollection<string> supportedExtensions, IReadOnlyCollection<string> extraIgnorePatterns, int maxFiles, List<string> skipped)
    {
        root = Path.GetFullPath(root);
        var pending = new Stack<string>();
        pending.Push(root);
        var yielded = 0;
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                skipped.Add($"{dir}: not readable");
                continue;
            }
            var subdirs = new List<string>();
            foreach (var entry in entries)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped.Add($"{Path.GetRelativePath(root, entry)}: symbolic link not followed");
                    continue;
                }
                if (!IsInside(root, entry)) continue;
                var name = Path.GetFileName(entry);
                var relative = Path.GetRelativePath(root, entry);
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    if (!IsExcludedDirectory(name, extraIgnorePatterns) && !extraIgnorePatterns.Any(p => Matches(p, relative.Replace('\\', '/'))))
                        subdirs.Add(entry);
                    continue;
                }
                if (IsExcludedFile(name, relative, extraIgnorePatterns))
                {
                    skipped.Add($"{relative}: excluded (possible secret / credential or ignore pattern)");
                    continue;
                }
                if (!supportedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)) continue;
                if (yielded++ >= maxFiles)
                {
                    skipped.Add($"Stopped after {maxFiles} files (import limit).");
                    yield break;
                }
                yield return entry;
            }
            for (var i = subdirs.Count - 1; i >= 0; i--) pending.Push(subdirs[i]);
        }
    }
}
