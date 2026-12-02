using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using InterviewAssistant.Core.Export;

namespace InterviewAssistant.Export;

/// <summary>
/// Word document (Open XML SDK, MIT). Text is stored as Unicode; East Asian runs use Microsoft YaHei with
/// SimSun as Word's fallback, Latin runs Calibri. Fonts are not embedded (Word substitutes installed
/// fonts); every supported Windows installation has a Simplified Chinese font.
/// AI blocks are shaded and labelled; spoken lines carry the speaker label.
/// </summary>
public sealed class DocxExportProvider : IExportProvider
{
    public ExportFormat Format => ExportFormat.Docx;
    public string Extension => ".docx";
    public string DisplayName => "Word document";

    public const string EastAsianFont = "Microsoft YaHei";
    public const string LatinFont = "Calibri";

    public Task WriteAsync(ExportDocument d, Stream output, CancellationToken ct) => Task.Run(() =>
    {
        using var ms = new MemoryStream();
        using (var word = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = word.AddMainDocumentPart();
            AddStyles(main);
            var settings = main.AddNewPart<DocumentSettingsPart>();
            // Ask Word to refresh the table of contents when the file is opened.
            settings.Settings = new Settings(new UpdateFieldsOnOpen { Val = d.Options.IncludeTableOfContents });
            var body = new Body();
            Build(d, body, ct);
            body.Append(new SectionProperties(new PageSize { Width = 11906, Height = 16838 }, new PageMargin { Top = 1134, Bottom = 1134, Left = 1134, Right = 1134 }));
            main.Document = new Document(body);
            word.PackageProperties.Title = d.Title;
            word.PackageProperties.Creator = "GameDev Interview Assistant";
        }
        ms.Position = 0;
        ms.CopyTo(output);
    }, ct);

    private static RunProperties Fonts(bool bold = false, bool italic = false, string? color = null, int? halfPoints = null)
    {
        var rp = new RunProperties(new RunFonts { Ascii = LatinFont, HighAnsi = LatinFont, EastAsia = EastAsianFont, ComplexScript = LatinFont });
        if (bold) rp.Append(new Bold());
        if (italic) rp.Append(new Italic());
        if (color is not null) rp.Append(new Color { Val = color });
        if (halfPoints is { } hp) rp.Append(new FontSize { Val = hp.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        return rp;
    }

    private static Run R(string text, bool bold = false, bool italic = false, string? color = null, int? halfPoints = null) =>
        new(Fonts(bold, italic, color, halfPoints), new Text(text) { Space = SpaceProcessingModeValues.Preserve });

    private static Paragraph P(string? style, params OpenXmlElement[] content)
    {
        var p = new Paragraph();
        if (style is not null) p.Append(new ParagraphProperties(new ParagraphStyleId { Val = style }));
        foreach (var c in content) p.Append(c);
        return p;
    }

    private static Paragraph Shaded(params OpenXmlElement[] content)
    {
        var p = new Paragraph(new ParagraphProperties(
            new ParagraphStyleId { Val = "AiBlock" },
            new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 18, Color = "7864DC", Space = 6 }),
            new Shading { Val = ShadingPatternValues.Clear, Fill = "F2F0FB", Color = "auto" },
            new Indentation { Left = "240" }));
        foreach (var c in content) p.Append(c);
        return p;
    }

    private static void Build(ExportDocument d, Body body, CancellationToken ct)
    {
        var o = d.Options;
        body.Append(P("Title", R(d.Title)));
        if (d.Metadata.Count > 0)
        {
            var table = new Table(new TableProperties(new TableBorders(new InsideHorizontalBorder { Val = BorderValues.Single, Size = 2, Color = "DDDDDD" }), new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }));
            foreach (var (k, v) in d.Metadata)
                table.Append(new TableRow(new TableCell(P(null, R(k, bold: true))), new TableCell(P(null, R(v)))));
            body.Append(table);
        }
        body.Append(P(null, R(ExportDocument.AiDisclaimer, italic: true, color: "6E737D", halfPoints: 18)));
        if (o.IncludeTableOfContents)
        {
            body.Append(P("Heading1", R("Contents")));
            body.Append(new Paragraph(
                new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }),
                new Run(new FieldCode(" TOC \\o \"1-2\" \\h \\z \\u ") { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }),
                R("Right-click and choose Update Field to build the table of contents.", italic: true),
                new Run(new FieldChar { FieldCharType = FieldCharValues.End })));
        }
        foreach (var s in d.Sections)
        {
            ct.ThrowIfCancellationRequested();
            body.Append(P("Heading1", R(s.Heading)));
            foreach (var b in s.Blocks)
            {
                switch (b)
                {
                    case DialogueBlock l:
                    {
                        var runs = new List<OpenXmlElement>();
                        if (o.IncludeTimestamps && l.End > TimeSpan.Zero) runs.Add(R($"[{ExportBuilder.Timestamp(l.Start)}] ", color: "6E737D"));
                        if (o.IncludeSpeakers) runs.Add(R($"{l.Speaker}: ", bold: true, color: l.Speaker == "Interviewer" ? "1E5AA0" : "1E825A"));
                        runs.Add(R(l.Text));
                        if (l.Corrected) runs.Add(R("  (corrected)", italic: true, color: "6E737D", halfPoints: 18));
                        body.Append(P(null, [.. runs]));
                        if (l.Pinyin is { Length: > 0 } py) body.Append(P("Pinyin", R(py)));
                        if (l.Note.Length > 0) body.Append(P(null, R("Note: " + l.Note, italic: true, color: "6E737D", halfPoints: 18)));
                        break;
                    }
                    case BilingualBlock bb:
                        body.Append(Shaded(R($"{Render.OriginTag(bb.Origin)} — {bb.Label}", bold: true, color: "5A46B4", halfPoints: 18)));
                        foreach (var line in bb.Lines)
                            foreach (var (text, isPinyin, _) in Render.Ordered(line, bb.MandarinFirst))
                                body.Append(Shaded(isPinyin ? R(text!, color: "2864AA", halfPoints: 17) : R(text!)));
                        break;
                    case ParagraphBlock p:
                        body.Append(P(null, R(Render.OriginTag(p.Origin) is { Length: > 0 } t && !p.Emphasis ? $"[{t}] {p.Text}" : p.Text,
                            bold: p.Emphasis, italic: p.Origin == BlockOrigin.Notice, color: p.Origin == BlockOrigin.Notice ? "6E737D" : null)));
                        break;
                    case ListBlock lb:
                        body.Append(P("Heading2", R(lb.Title + (Render.OriginTag(lb.Origin) is { Length: > 0 } t2 ? $" ({t2})" : ""))));
                        foreach (var i in lb.Items) body.Append(P("ListItem", R("• " + i)));
                        break;
                    case TableBlock tb:
                    {
                        var table = new Table(new TableProperties(
                            new TableBorders(new TopBorder { Val = BorderValues.Single, Size = 4 }, new BottomBorder { Val = BorderValues.Single, Size = 4 },
                                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 2, Color = "CCCCCC" }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 2, Color = "CCCCCC" }),
                            new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }));
                        table.Append(new TableRow(tb.Headers.Select(h => new TableCell(P(null, R(h, bold: true))))));
                        foreach (var r in tb.Rows) table.Append(new TableRow(r.Select(c => new TableCell(P(null, R(c))))));
                        body.Append(table);
                        body.Append(new Paragraph());
                        break;
                    }
                }
            }
        }
    }

    private static void AddStyles(MainDocumentPart main)
    {
        var part = main.AddNewPart<StyleDefinitionsPart>();
        Style S(string id, string name, int halfPoints, bool bold = false, string? color = null, int spaceAfter = 80, int? outline = null)
        {
            var rp = new StyleRunProperties(new RunFonts { Ascii = LatinFont, HighAnsi = LatinFont, EastAsia = EastAsianFont, ComplexScript = LatinFont },
                new FontSize { Val = halfPoints.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (bold) rp.Append(new Bold());
            if (color is not null) rp.Append(new Color { Val = color });
            var pp = new StyleParagraphProperties(new SpacingBetweenLines { After = spaceAfter.ToString(System.Globalization.CultureInfo.InvariantCulture), Line = "300", LineRule = LineSpacingRuleValues.Auto });
            if (outline is { } ol) pp.Append(new OutlineLevel { Val = ol });
            return new Style(new StyleName { Val = name }, new BasedOn { Val = "Normal" }, pp, rp) { Type = StyleValues.Paragraph, StyleId = id, CustomStyle = false };
        }
        var normal = new Style(new StyleName { Val = "Normal" },
            new StyleParagraphProperties(new SpacingBetweenLines { After = "60", Line = "300", LineRule = LineSpacingRuleValues.Auto }),
            new StyleRunProperties(new RunFonts { Ascii = LatinFont, HighAnsi = LatinFont, EastAsia = EastAsianFont, ComplexScript = LatinFont }, new FontSize { Val = "21" }))
        { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true };
        part.Styles = new Styles(normal,
            S("Title", "Title", 36, bold: true, spaceAfter: 160),
            S("Heading1", "heading 1", 28, bold: true, color: "2B2B33", spaceAfter: 100, outline: 0),
            S("Heading2", "heading 2", 23, bold: true, spaceAfter: 60, outline: 1),
            S("Pinyin", "Pinyin", 17, color: "2864AA", spaceAfter: 80),
            S("ListItem", "List item", 21, spaceAfter: 20),
            S("AiBlock", "AI block", 21, spaceAfter: 0));
    }
}
