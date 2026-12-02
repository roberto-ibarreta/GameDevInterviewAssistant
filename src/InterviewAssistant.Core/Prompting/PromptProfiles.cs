using System.Text.Json;

namespace InterviewAssistant.Core.Prompting;

public sealed record PromptProfile(string Id, string Name, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, int CurrentVersion, string Template);

public sealed record PromptVersion(string ProfileId, int Version, string Template, DateTimeOffset SavedUtc, string Note);

/// <summary>Named prompt templates with full version history. The application policy is never stored here.</summary>
public interface IPromptProfileRepository
{
    Task<IReadOnlyList<PromptProfile>> ListAsync(CancellationToken ct = default);
    Task<PromptProfile?> GetAsync(string id, CancellationToken ct = default);
    Task<PromptProfile> CreateAsync(string name, string template, string note, CancellationToken ct = default);
    /// <summary>Creates a profile with a fixed id (built-in profiles). Returns null and changes nothing if the id already exists.</summary>
    Task<PromptProfile?> CreateWithIdAsync(string id, string name, string template, string note, CancellationToken ct = default);
    /// <summary>Stores a new version when the template changed; returns the profile unchanged otherwise.</summary>
    Task<PromptProfile> SaveVersionAsync(string id, string template, string note, CancellationToken ct = default);
    Task RenameAsync(string id, string newName, CancellationToken ct = default);
    Task<PromptProfile> DuplicateAsync(string id, string newName, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
    /// <summary>All versions, newest first.</summary>
    Task<IReadOnlyList<PromptVersion>> GetVersionsAsync(string id, CancellationToken ct = default);
    /// <summary>Copies an old version forward as the newest version (history is never rewritten).</summary>
    Task<PromptProfile> RestoreVersionAsync(string id, int version, CancellationToken ct = default);
}

/// <summary>Validation limits and the JSON exchange format for prompt profile import / export.</summary>
public static class PromptProfileExchange
{
    public const string Format = "gamedev-interview-assistant/prompt-profile";
    public const int FormatVersion = 1;
    public const int MaxFileBytes = 64 * 1024;
    public const int MaxTemplateChars = 32_000;
    public const int MaxNameChars = 80;

    public static string ValidateName(string? name)
    {
        var n = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (n.Length == 0) throw new ArgumentException("Profile name is required.");
        if (n.Length > MaxNameChars) throw new ArgumentException($"Profile name must be at most {MaxNameChars} characters.");
        if (n.Any(char.IsControl)) throw new ArgumentException("Profile name contains control characters.");
        return n;
    }

    public static string ValidateTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) throw new ArgumentException("The prompt template is empty.");
        if (template.Length > MaxTemplateChars) throw new ArgumentException($"The prompt template exceeds {MaxTemplateChars} characters.");
        if (template.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new ArgumentException("The prompt template contains control characters.");
        return template.Replace("\r\n", "\n");
    }

    public static string Export(PromptProfile profile) => JsonSerializer.Serialize(new
    {
        format = Format,
        formatVersion = FormatVersion,
        name = profile.Name,
        version = profile.CurrentVersion,
        exportedUtc = DateTimeOffset.UtcNow,
        template = profile.Template,
    }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Parses and validates an exported profile. Imported text is still treated as an editable template, never as policy.</summary>
    public static (string Name, string Template) Import(string json)
    {
        if (json.Length > MaxFileBytes) throw new ArgumentException("The file is larger than 64 KB.");
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var f) || f.GetString() != Format)
                throw new ArgumentException("Not a GameDev Interview Assistant prompt profile file.");
            if (root.TryGetProperty("formatVersion", out var v) && v.TryGetInt32(out var fv) && fv > FormatVersion)
                throw new ArgumentException($"The file uses a newer format (v{fv}).");
            var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var template = root.TryGetProperty("template", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            return (ValidateName(name), ValidateTemplate(template));
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The file is not valid JSON: {ex.Message}");
        }
    }
}
