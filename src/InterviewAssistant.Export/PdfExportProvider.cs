using System.Text;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Export;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace InterviewAssistant.Export;

/// <summary>Serves the extracted CJK font (regular / bold) to PDFsharp, which embeds a subset of the used glyphs.</summary>
internal sealed class ExportFontResolver : IFontResolver
{
    public const string Family = "GDIA Export";
    private static readonly Lazy<(byte[] Regular, byte[]? Bold, string Name)?> Font = new(() => TrueTypeFonts.FindCjkFont());
    private static readonly object Gate = new();
    private static bool _installed;

    public static (byte[] Regular, byte[]? Bold, string Name)? Available => Font.Value;

    public static void EnsureInstalled()
    {
        lock (Gate)
        {
            if (_installed) return;
            if (GlobalFontSettings.FontResolver is null) GlobalFontSettings.FontResolver = new ExportFontResolver();
            _installed = true;
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        if (Font.Value is not { } f) return null;
        return bold && f.Bold is not null ? new FontResolverInfo("gdia-bold") : new FontResolverInfo("gdia-regular", bold, italic);
    }

    public byte[]? GetFont(string faceName) => faceName == "gdia-bold" ? Font.Value?.Bold : Font.Value?.Regular;
}

/// <summary>
/// PDF export (PDFsharp, MIT). Uses one installed font that covers Latin, Simplified Chinese and
/// tone-marked Pinyin (Microsoft YaHei on standard Windows), embedded as a subset and only when its
/// license permits. Text is wrapped per character for Chinese and per word for Latin scripts.
/// </summary>
public sealed class PdfExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Pdf;
    public string Extension => ".pdf";
    public string DisplayName => "PDF";

    private const double Margin = 50;
    private static readonly XColor Ink = XColor.FromArgb(30, 30, 35);
    private static readonly XColor Muted = XColor.FromArgb(110, 115, 125);
    private static readonly XColor PinyinColor = XColor.FromArgb(40, 100, 170);
    private static readonly XColor AiBar = XColor.FromArgb(120, 100, 220);

    public Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) => Task.Run(() => Write(d, output, ct), ct);

    private sealed class Layout(PdfDocument doc)
    {
        public PdfPage Page = null!;
        public XGraphics G = null!;
        public double Y;
        public double Width => Page.Width.Point - 2 * Margin;

        public void NewPage()
        {
            G?.Dispose();
            Page = doc.AddPage();
            Page.Size = PdfSharp.PageSize.A4;
            G = XGraphics.FromPdfPage(Page);
            Y = Margin;
        }

        public void Ensure(double height)
        {
            if (Y + height > Page.Height.Point - Margin) NewPage();
        }
    }

    private static void Write(ExportDocument d, Stream output, CancellationToken ct)
    {
        var all = string.Join("\n", Texts(d));
        if (ExportFontResolver.Available is null)
            throw new ExportException(all.Any(ScriptDetector.IsHan)
                ? "No installed font that can embed Simplified Chinese was found (looked for Microsoft YaHei, DengXian, SimHei, SimSun, Noto Sans SC). Export as DOCX, Markdown or TXT instead."
                : "No usable font was found for PDF export.");
        ExportFontResolver.EnsureInstalled();

        using var doc = new PdfDocument();
        doc.Info.Title = d.Title;
        doc.Info.Creator = "GameDev Interview Assistant";
        var title = new XFont(ExportFontResolver.Family, 18, XFontStyleEx.Bold);
        var h1 = new XFont(ExportFontResolver.Family, 13, XFontStyleEx.Bold);
        var body = new XFont(ExportFontResolver.Family, 10, XFontStyleEx.Regular);
        var bold = new XFont(ExportFontResolver.Family, 10, XFontStyleEx.Bold);
        var small = new XFont(ExportFontResolver.Family, 8.5, XFontStyleEx.Regular);
        var o = d.Options;
        var l = new Layout(doc);
        l.NewPage();

        Paragraph(l, d.Title, title, Ink, 0, 6);
        foreach (var (k, v) in d.Metadata) Paragraph(l, $"{k}: {v}", small, Muted, 0, 1);
        l.Y += 4;
        Paragraph(l, ExportDocument.AiDisclaimer, small, Muted, 0, 8);
        if (o.IncludeTableOfContents)
        {
            Paragraph(l, "Contents", h1, Ink, 0, 4);
            for (var i = 0; i < d.Sections.Count; i++) Paragraph(l, $"{i + 1}. {d.Sections[i].Heading}", body, Ink, 8, 1);
            l.Y += 8;
        }
        foreach (var s in d.Sections)
        {
            ct.ThrowIfCancellationRequested();
            l.Ensure(40);
            l.Y += 6;
            Paragraph(l, s.Heading, h1, Ink, 0, 6);
            foreach (var b in s.Blocks)
            {
                switch (b)
                {
                    case DialogueBlock dl:
                        var head = (o.IncludeTimestamps && dl.End > TimeSpan.Zero ? $"[{ExportBuilder.Timestamp(dl.Start)}] " : "") + (o.IncludeSpeakers ? $"{dl.Speaker}:" : "");
                        if (head.Length > 0) Paragraph(l, head + (dl.Corrected ? "  (corrected)" : ""), bold, dl.Speaker == "Interviewer" ? XColor.FromArgb(30, 90, 160) : XColor.FromArgb(30, 130, 90), 0, 0);
                        Paragraph(l, dl.Text, body, Ink, 12, 0);
                        if (dl.Pinyin is { Length: > 0 } py) Paragraph(l, py, small, PinyinColor, 12, 0);
                        if (dl.Note.Length > 0) Paragraph(l, "Note: " + dl.Note, small, Muted, 12, 0);
                        l.Y += 4;
                        break;
                    case BilingualBlock bb:
                    {
                        var start = l.Y;
                        Paragraph(l, $"{Render.OriginTag(bb.Origin)} — {bb.Label}", small, AiBar, 10, 2);
                        foreach (var line in bb.Lines)
                            foreach (var (text, isPinyin, _) in Render.Ordered(line, bb.MandarinFirst))
                                Paragraph(l, text!, isPinyin ? small : body, isPinyin ? PinyinColor : Ink, 10, isPinyin ? 2 : 0);
                        if (l.Y > start) l.G.DrawLine(new XPen(AiBar, 2), Margin + 2, start, Margin + 2, l.Y);
                        l.Y += 6;
                        break;
                    }
                    case ParagraphBlock p:
                        var tag = Render.OriginTag(p.Origin);
                        Paragraph(l, tag.Length > 0 && !p.Emphasis ? $"[{tag}] {p.Text}" : p.Text, p.Emphasis ? bold : body, p.Origin == BlockOrigin.Notice ? Muted : Ink, 0, 5);
                        break;
                    case ListBlock lb:
                        Paragraph(l, lb.Title + (Render.OriginTag(lb.Origin) is { Length: > 0 } t ? $" ({t})" : ""), bold, Ink, 0, 2);
                        foreach (var i in lb.Items) Paragraph(l, "•  " + i, body, Ink, 10, 1);
                        l.Y += 4;
                        break;
                    case TableBlock tb:
                        Paragraph(l, string.Join("   |   ", tb.Headers), bold, Ink, 0, 2);
                        foreach (var r in tb.Rows) Paragraph(l, string.Join("   |   ", r), body, Ink, 0, 1);
                        l.Y += 4;
                        break;
                }
            }
        }
        l.G.Dispose();
        doc.Save(output, closeStream: false);
    }

    private static IEnumerable<string> Texts(ExportDocument d) =>
        new[] { d.Title }.Concat(d.Metadata.Select(m => m.Value)).Concat(d.Sections.SelectMany(s => s.Blocks).SelectMany(b => b switch
        {
            DialogueBlock dl => new[] { dl.Text, dl.Pinyin ?? "" },
            BilingualBlock bb => bb.Lines.SelectMany(x => new[] { x.English ?? "", x.Mandarin ?? "", x.Pinyin ?? "" }),
            ParagraphBlock p => [p.Text],
            ListBlock lb => lb.Items,
            TableBlock tb => tb.Rows.SelectMany(r => r),
            _ => [],
        }));

    /// <summary>Wraps and draws text; Chinese can break between any two characters, Latin text between words.</summary>
    private static void Paragraph(Layout l, string text, XFont font, XColor color, double indent, double after)
    {
        var brush = new XSolidBrush(color);
        var lineHeight = font.Size * 1.45;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            foreach (var line in Wrap(l.G, raw, font, l.Width - indent))
            {
                l.Ensure(lineHeight);
                l.G.DrawString(line, font, brush, new XRect(Margin + indent, l.Y, l.Width - indent, lineHeight), XStringFormats.TopLeft);
                l.Y += lineHeight;
            }
        }
        l.Y += after;
    }

    internal static List<string> Wrap(XGraphics g, string text, XFont font, double width)
    {
        var lines = new List<string>();
        if (text.Length == 0) { lines.Add(""); return lines; }
        // Units: single Han characters / CJK punctuation, or Latin words with their trailing spaces.
        var units = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (ScriptDetector.IsHan(c) || c is '，' or '。' or '、' or '；' or '：' or '？' or '！' or '（' or '）' or '“' or '”')
            {
                if (sb.Length > 0) { units.Add(sb.ToString()); sb.Clear(); }
                units.Add(c.ToString());
            }
            else
            {
                sb.Append(c);
                if (c == ' ') { units.Add(sb.ToString()); sb.Clear(); }
            }
        }
        if (sb.Length > 0) units.Add(sb.ToString());

        var current = new StringBuilder();
        foreach (var u in units)
        {
            var candidate = current + u;
            if (g.MeasureString(candidate.TrimEnd(), font).Width <= width || current.Length == 0)
            {
                // A single unit wider than the line (a long URL or identifier) is hard-split.
                if (current.Length == 0 && g.MeasureString(u.TrimEnd(), font).Width > width)
                {
                    var pieces = HardSplit(g, u, font, width).ToList();
                    lines.AddRange(pieces.Take(pieces.Count - 1));
                    current.Append(pieces[^1]);
                    continue;
                }
                current.Append(u);
            }
            else
            {
                lines.Add(current.ToString().TrimEnd());
                current.Clear().Append(u.TrimStart());
            }
        }
        if (current.Length > 0) lines.Add(current.ToString().TrimEnd());
        return lines;
    }

    private static IEnumerable<string> HardSplit(XGraphics g, string unit, XFont font, double width)
    {
        var sb = new StringBuilder();
        foreach (var c in unit)
        {
            if (sb.Length > 0 && g.MeasureString(sb.ToString() + c, font).Width > width) { yield return sb.ToString(); sb.Clear(); }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}
