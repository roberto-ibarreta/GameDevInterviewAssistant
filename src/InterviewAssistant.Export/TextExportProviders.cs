using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using InterviewAssistant.Core.Export;

namespace InterviewAssistant.Export;

/// <summary>Shared helpers: every text renderer labels AI content and never presents it as speech.</summary>
internal static class Render
{
    public static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);
    public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static string OriginTag(BlockOrigin o) => o switch
    {
        BlockOrigin.AiSuggestion => "AI suggestion",
        BlockOrigin.AiSummary => "AI summary",
        BlockOrigin.Evaluation => "AI-assisted evaluation",
        BlockOrigin.UserNote => "Your note",
        BlockOrigin.Source => "Source",
        _ => "",
    };

    public static IEnumerable<(string? Text, bool IsPinyin, bool IsMandarin)> Ordered(BilingualLine l, bool mandarinFirst)
    {
        var zh = new (string?, bool, bool)[] { (l.Mandarin, false, true), (l.Pinyin, true, false) };
        var en = new (string?, bool, bool)[] { (l.English, false, false) };
        foreach (var x in (mandarinFirst ? zh.Concat(en) : en.Concat(zh)).Where(x => !string.IsNullOrWhiteSpace(x.Item1))) yield return x;
    }

    public static async Task WriteTextAsync(Stream output, string text, Encoding encoding, CancellationToken ct)
    {
        await using var w = new StreamWriter(output, encoding, 64 * 1024, leaveOpen: true);
        await w.WriteAsync(text.AsMemory(), ct).ConfigureAwait(false);
        await w.FlushAsync(ct).ConfigureAwait(false);
    }
}

public sealed class TxtExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Txt;
    public string Extension => ".txt";
    public string DisplayName => "Plain text";

    public Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) => Render.WriteTextAsync(output, Build(d), Render.Utf8Bom, ct);

    public static string Build(ExportDocument d)
    {
        var o = d.Options;
        var sb = new StringBuilder();
        sb.AppendLine(d.Title).AppendLine(new string('=', Math.Min(80, Math.Max(3, d.Title.Length))));
        foreach (var (k, v) in d.Metadata) sb.AppendLine($"{k}: {v}");
        sb.AppendLine($"Exported: {d.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}").AppendLine(ExportDocument.AiDisclaimer).AppendLine();
        if (o.IncludeTableOfContents)
        {
            sb.AppendLine("Contents");
            for (var i = 0; i < d.Sections.Count; i++) sb.AppendLine($"  {i + 1}. {d.Sections[i].Heading}");
            sb.AppendLine();
        }
        foreach (var s in d.Sections)
        {
            sb.AppendLine($"== {s.Heading} ==").AppendLine();
            foreach (var b in s.Blocks) AppendBlock(sb, b, o);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static void AppendBlock(StringBuilder sb, ExportBlock b, ExportOptions o)
    {
        switch (b)
        {
            case DialogueBlock l:
                var prefix = (o.IncludeTimestamps && l.End > TimeSpan.Zero ? $"[{ExportBuilder.Timestamp(l.Start)}] " : "") + (o.IncludeSpeakers ? $"{l.Speaker}: " : "");
                sb.Append(prefix).AppendLine(l.Text);
                var indent = new string(' ', prefix.Length);
                if (l.Pinyin is { Length: > 0 } py) sb.Append(indent).AppendLine(py);
                if (l.Corrected) sb.Append(indent).AppendLine("(corrected by user)");
                if (l.Note.Length > 0) sb.Append(indent).AppendLine($"Note: {l.Note}");
                break;
            case BilingualBlock bb:
                sb.AppendLine($"[{Render.OriginTag(bb.Origin)}] {bb.Label}");
                foreach (var line in bb.Lines)
                    foreach (var (text, _, _) in Render.Ordered(line, bb.MandarinFirst)) sb.Append("    ").AppendLine(text);
                sb.AppendLine();
                break;
            case ParagraphBlock p:
                var tag = Render.OriginTag(p.Origin);
                sb.AppendLine(tag.Length > 0 && !p.Emphasis ? $"[{tag}] {p.Text}" : p.Text).AppendLine();
                break;
            case ListBlock lb:
                sb.AppendLine(Render.OriginTag(lb.Origin) is { Length: > 0 } t ? $"{lb.Title} [{t}]" : lb.Title);
                foreach (var i in lb.Items) sb.Append("  - ").AppendLine(i);
                sb.AppendLine();
                break;
            case TableBlock tb:
                sb.AppendLine(string.Join(" | ", tb.Headers));
                foreach (var r in tb.Rows) sb.AppendLine(string.Join(" | ", r));
                sb.AppendLine();
                break;
        }
    }
}

public sealed class MarkdownExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Markdown;
    public string Extension => ".md";
    public string DisplayName => "Markdown";

    public Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) => Render.WriteTextAsync(output, Build(d), Render.Utf8, ct);

    private static string Esc(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", "<br>");

    public static string Build(ExportDocument d)
    {
        var o = d.Options;
        var sb = new StringBuilder();
        sb.AppendLine($"# {d.Title}").AppendLine();
        if (d.Metadata.Count > 0)
        {
            sb.AppendLine("| | |").AppendLine("|---|---|");
            foreach (var (k, v) in d.Metadata) sb.AppendLine($"| {Esc(k)} | {Esc(v)} |");
            sb.AppendLine();
        }
        sb.AppendLine($"> {ExportDocument.AiDisclaimer}").AppendLine();
        if (o.IncludeTableOfContents)
        {
            sb.AppendLine("## Contents").AppendLine();
            foreach (var s in d.Sections) sb.AppendLine($"- [{s.Heading}](#{Anchor(s.Heading)})");
            sb.AppendLine();
        }
        foreach (var s in d.Sections)
        {
            sb.AppendLine($"## {s.Heading}").AppendLine();
            foreach (var b in s.Blocks)
            {
                switch (b)
                {
                    case DialogueBlock l:
                        var who = o.IncludeSpeakers ? $"**{l.Speaker}**" : "";
                        var when = o.IncludeTimestamps && l.End > TimeSpan.Zero ? $"`{ExportBuilder.Timestamp(l.Start)}` " : "";
                        sb.AppendLine($"{when}{who}{(who.Length > 0 ? ": " : "")}{l.Text}" + (l.Corrected ? " *(corrected)*" : "") + "  ");
                        if (l.Pinyin is { Length: > 0 } py) sb.AppendLine($"<sub>{py}</sub>  ");
                        if (l.Note.Length > 0) sb.AppendLine($"*Note: {l.Note}*  ");
                        sb.AppendLine();
                        break;
                    case BilingualBlock bb:
                        sb.AppendLine($"> **{Render.OriginTag(bb.Origin)}** — {bb.Label}  ");
                        foreach (var line in bb.Lines)
                            foreach (var (text, isPinyin, _) in Render.Ordered(line, bb.MandarinFirst))
                                sb.AppendLine(isPinyin ? $"> <sub>{text}</sub>  " : $"> {text}  ");
                        sb.AppendLine();
                        break;
                    case ParagraphBlock p:
                        sb.AppendLine(p.Emphasis ? $"**{p.Text}**" : p.Origin is BlockOrigin.Notice or BlockOrigin.AiSummary or BlockOrigin.Evaluation ? $"*{p.Text}*" : p.Text).AppendLine();
                        break;
                    case ListBlock lb:
                        sb.AppendLine($"**{lb.Title}**" + (Render.OriginTag(lb.Origin) is { Length: > 0 } t ? $" *({t})*" : "")).AppendLine();
                        foreach (var i in lb.Items) sb.AppendLine($"- {i}");
                        sb.AppendLine();
                        break;
                    case TableBlock tb:
                        sb.AppendLine("| " + string.Join(" | ", tb.Headers.Select(Esc)) + " |");
                        sb.AppendLine("|" + string.Concat(tb.Headers.Select(_ => "---|")));
                        foreach (var r in tb.Rows) sb.AppendLine("| " + string.Join(" | ", r.Select(Esc)) + " |");
                        sb.AppendLine();
                        break;
                }
            }
        }
        return sb.ToString();
    }

    private static string Anchor(string h) => new string(h.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-').ToArray()).Replace(' ', '-');
}

public sealed class JsonExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Json;
    public string Extension => ".json";
    public string DisplayName => "JSON";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // Keep Chinese and tone-marked Pinyin readable (not \uXXXX escaped).
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) =>
        await JsonSerializer.SerializeAsync(output, ToJson(d), Options, ct).ConfigureAwait(false);

    public static object ToJson(ExportDocument d) => new
    {
        format = "gdia-export",
        version = 1,
        title = d.Title,
        exportedUtc = d.GeneratedUtc,
        notice = ExportDocument.AiDisclaimer,
        metadata = d.Metadata.ToDictionary(m => m.Key, m => m.Value),
        sections = d.Sections.Select(s => new
        {
            key = s.Key,
            heading = s.Heading,
            blocks = s.Blocks.Select<ExportBlock, object>(b => b switch
            {
                DialogueBlock l => new { type = "spoken", speaker = l.Speaker, startMs = (long)l.Start.TotalMilliseconds, endMs = (long)l.End.TotalMilliseconds, language = l.Language.ToString(), text = l.Text, pinyin = l.Pinyin, corrected = l.Corrected, note = l.Note.Length > 0 ? l.Note : null },
                BilingualBlock bb => new { type = Kind(bb.Origin), label = bb.Label, lines = bb.Lines.Select(x => new { english = x.English, mandarin = x.Mandarin, pinyin = x.Pinyin }) },
                ParagraphBlock p => new { type = Kind(p.Origin), text = p.Text },
                ListBlock lb => new { type = Kind(lb.Origin), title = lb.Title, items = lb.Items },
                TableBlock tb => new { type = Kind(tb.Origin), headers = tb.Headers, rows = tb.Rows },
                _ => new { type = "unknown" },
            }),
        }),
    };

    private static string Kind(BlockOrigin o) => o switch
    {
        BlockOrigin.AiSuggestion => "ai-suggestion",
        BlockOrigin.AiSummary => "ai-summary",
        BlockOrigin.Evaluation => "ai-evaluation",
        BlockOrigin.UserNote => "user-note",
        BlockOrigin.Source => "knowledge-sources",
        BlockOrigin.Metadata => "metadata",
        BlockOrigin.Spoken => "spoken",
        _ => "notice",
    };
}

/// <summary>RFC 4180 CSV, one row per spoken line or AI sentence; UTF-8 with BOM so Excel shows Chinese correctly.</summary>
public sealed class CsvExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Csv;
    public string Extension => ".csv";
    public string DisplayName => "CSV (spreadsheet)";

    public Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) => Render.WriteTextAsync(output, Build(d), Render.Utf8Bom, ct);

    public static string Field(string? v)
    {
        v ??= "";
        // Neutralize spreadsheet formulas from transcribed or generated text (CSV injection).
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r') v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    public static string Build(ExportDocument d)
    {
        var sb = new StringBuilder();
        void Row(params string?[] f) => sb.Append(string.Join(",", f.Select(Field))).Append("\r\n");
        Row("section", "kind", "speaker", "start", "end", "language", "text", "mandarin", "pinyin", "english", "corrected", "note");
        foreach (var s in d.Sections)
            foreach (var b in s.Blocks)
            {
                switch (b)
                {
                    case DialogueBlock l:
                        Row(s.Heading, "spoken", l.Speaker, ExportBuilder.Timestamp(l.Start), ExportBuilder.Timestamp(l.End), l.Language.ToString(), l.Text, "", l.Pinyin, "", l.Corrected ? "yes" : "", l.Note);
                        break;
                    case BilingualBlock bb:
                        foreach (var line in bb.Lines) Row(s.Heading, Render.OriginTag(bb.Origin), "", "", "", "", bb.Label, line.Mandarin, line.Pinyin, line.English, "", "");
                        break;
                    case ParagraphBlock p:
                        Row(s.Heading, Render.OriginTag(p.Origin) is { Length: > 0 } t ? t : "text", "", "", "", "", p.Text, "", "", "", "", "");
                        break;
                    case ListBlock lb:
                        foreach (var i in lb.Items) Row(s.Heading, Render.OriginTag(lb.Origin) is { Length: > 0 } tag ? tag : "item", "", "", "", "", $"{lb.Title}: {i}", "", "", "", "", "");
                        break;
                    case TableBlock tb:
                        foreach (var r in tb.Rows) Row(s.Heading, "table", "", "", "", "", string.Join(" | ", r), "", "", "", "", "");
                        break;
                }
            }
        return sb.ToString();
    }
}

/// <summary>SubRip subtitles of the spoken dialogue only (AI suggestions are never subtitled as speech).</summary>
public sealed class SrtExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Srt;
    public string Extension => ".srt";
    public string DisplayName => "SubRip subtitles";

    public Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) => Render.WriteTextAsync(output, Build(d), Render.Utf8Bom, ct);

    public static string Time(TimeSpan t) =>
        string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00},{3:000}", (int)t.TotalHours, t.Minutes, t.Seconds, t.Milliseconds);

    public static string Build(ExportDocument d)
    {
        var sb = new StringBuilder();
        var n = 0;
        var lines = d.Sections.SelectMany(s => s.Blocks).OfType<DialogueBlock>().Where(l => l.Text.Length > 0).OrderBy(l => l.Start).ToList();
        foreach (var l in lines)
        {
            var end = l.End > l.Start ? l.End : l.Start + TimeSpan.FromSeconds(2);
            sb.Append(++n).Append("\r\n");
            sb.Append(Time(l.Start)).Append(" --> ").Append(Time(end)).Append("\r\n");
            sb.Append(d.Options.IncludeSpeakers ? $"{l.Speaker}: {l.Text}" : l.Text).Append("\r\n");
            if (l.Pinyin is { Length: > 0 } py) sb.Append(py).Append("\r\n");
            sb.Append("\r\n");
        }
        return sb.ToString();
    }
}
