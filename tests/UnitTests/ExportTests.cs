using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Export;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Export;
using InterviewAssistant.Language;
using UglyToad.PdfPig;

namespace UnitTests;

/// <summary>Bilingual regression fixture: Chinese, tone-marked Pinyin, C# code, abbreviations, mixed dialogue.</summary>
internal static class ExportFixture
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    public static SessionExportData Data(bool withEdits = true)
    {
        var lines = new List<TranscriptLine>
        {
            new() { SourceSegmentId = 1, Channel = AudioChannel.Interviewer, OriginalChannel = AudioChannel.Interviewer, OriginalText = "How would you use RPCs in NGO, e.g. a ServerRpc?",
                Text = "How would you use RPCs in NGO, e.g. a ServerRpc?", Start = TimeSpan.FromSeconds(3), End = TimeSpan.FromSeconds(7), Language = DetectedLanguage.English },
            new() { SourceSegmentId = 2, Channel = AudioChannel.Candidate, OriginalChannel = AudioChannel.Candidate, OriginalText = "我会用 客户端预测, then reconcile.",
                Text = withEdits ? "我会用客户端预测，然后做服务器校正。" : "我会用 客户端预测, then reconcile.", Start = TimeSpan.FromSeconds(9), End = TimeSpan.FromSeconds(14),
                Language = DetectedLanguage.Mixed, EditId = withEdits ? 10 : null, Revision = withEdits ? 1 : 0, Note = withEdits ? "fixed terminology" : "" },
            new() { SourceSegmentId = 3, Channel = AudioChannel.Interviewer, OriginalChannel = AudioChannel.Interviewer, OriginalText = "Show me: if (x == null) { return; }, quote \"ok\"",
                Text = "Show me: if (x == null) { return; }, quote \"ok\"", Start = TimeSpan.FromSeconds(3661.5), End = TimeSpan.FromSeconds(3665), Language = DetectedLanguage.English },
            new() { SourceSegmentId = 4, Channel = AudioChannel.Candidate, OriginalChannel = AudioChannel.Candidate, OriginalText = "irrelevant noise", Text = "irrelevant noise",
                Start = TimeSpan.FromSeconds(3670), End = TimeSpan.FromSeconds(3671), Removed = withEdits, EditId = withEdits ? 11 : null },
        };
        var suggestion = new StoredSuggestion(5, "s1", "q1", "How would you use RPCs in NGO?", QuestionCategory.MultiplayerNetworking,
            "Use a ServerRpc for requests. The server validates them.", "用 ServerRpc 发送请求。服务器负责验证。", "", "Claude", "claude-opus-5-5", T0.AddSeconds(8),
            new LatencyMetrics(null, null, null, null));
        return new SessionExportData
        {
            Session = new SessionRecord("s1", "Unity Multiplayer Interview", SessionKind.Live, T0, T0.AddMinutes(62), "Claude", "claude-opus-5-5", "{}", ""),
            Metadata = new SessionMetadata { SessionId = "s1", Company = "Example Games", Role = "Network Engineer", Tags = ["unity", "netcode"] },
            Transcript = lines,
            Suggestions = [suggestion],
            Sources = [new StoredSuggestionSource(5, "K1", 1, "d", "Netcode for GameObjects › RPCs in NGO", "Unity Netcode", "lines 20–24", 0.9, TrustLevel.AuthoritativeDocumentation)],
            CandidateName = "Demo",
            JobTitle = "Senior Multiplayer Engineer — Example Games",
        };
    }

    public static ExportDocument Doc(ExportOptions o, bool withEdits = true) => new ExportBuilder(new PinyinService()).Build(Data(withEdits), o, T0);
}

public class ExportBuilderTests
{
    [Fact]
    public void Corrected_transcript_is_used_and_marked_while_removed_lines_are_left_out()
    {
        var d = ExportFixture.Doc(new ExportOptions { Content = ExportContent.OriginalConversation });
        var lines = d.Sections.Single(s => s.Key == "transcript").Blocks.OfType<DialogueBlock>().ToList();
        Assert.Equal(3, lines.Count);
        var corrected = lines[1];
        Assert.Equal("我会用客户端预测，然后做服务器校正。", corrected.Text);
        Assert.True(corrected.Corrected);
        Assert.Equal("fixed terminology", corrected.Note);
        Assert.Contains("kè hù duān yù cè", corrected.Pinyin); // Pinyin recomputed from the corrected text
    }

    [Fact]
    public void Original_transcript_export_ignores_corrections()
    {
        var d = ExportFixture.Doc(new ExportOptions { Content = ExportContent.OriginalConversation, UseCorrectedTranscript = false });
        var lines = d.Sections.Single(s => s.Key == "transcript").Blocks.OfType<DialogueBlock>().ToList();
        Assert.Equal(4, lines.Count);
        Assert.Equal("我会用 客户端预测, then reconcile.", lines[1].Text);
        Assert.All(lines, l => Assert.False(l.Corrected));
    }

    [Fact]
    public void Ai_suggestions_are_separate_labelled_bilingual_blocks_aligned_by_sentence()
    {
        var d = ExportFixture.Doc(new ExportOptions { Content = ExportContent.CoachingSuggestions, MandarinFirst = true });
        var block = d.Sections.Single(s => s.Key == "suggestions").Blocks.OfType<BilingualBlock>().Single();
        Assert.Equal(BlockOrigin.AiSuggestion, block.Origin);
        Assert.Equal(2, block.Lines.Count);
        Assert.Equal("Use a ServerRpc for requests.", block.Lines[0].English);
        Assert.Equal("用 ServerRpc 发送请求。", block.Lines[0].Mandarin);
        Assert.Contains("fā sòng qǐng qiú", block.Lines[0].Pinyin);
        Assert.DoesNotContain(d.Sections.SelectMany(s => s.Blocks), b => b is DialogueBlock); // never presented as speech
    }

    [Theory]
    [InlineData(ExportLanguage.English, true, false)]
    [InlineData(ExportLanguage.Mandarin, false, true)]
    [InlineData(ExportLanguage.Both, true, true)]
    public void Language_selection_controls_ai_content(ExportLanguage language, bool english, bool mandarin)
    {
        var d = ExportFixture.Doc(new ExportOptions { Content = ExportContent.CoachingSuggestions, Language = language });
        var lines = d.Sections.SelectMany(s => s.Blocks).OfType<BilingualBlock>().SelectMany(b => b.Lines).ToList();
        Assert.Equal(english, lines.Any(l => l.English is not null));
        Assert.Equal(mandarin, lines.Any(l => l.Mandarin is not null));
    }

    [Fact]
    public void Pinyin_format_options_apply_and_none_disables_it()
    {
        var numbers = ExportFixture.Doc(new ExportOptions { Content = ExportContent.OriginalConversation, Pinyin = PinyinFormat.ToneNumbers });
        Assert.Contains("ke4 hu4 duan1", numbers.Sections[0].Blocks.OfType<DialogueBlock>().ElementAt(1).Pinyin);
        var none = ExportFixture.Doc(new ExportOptions { Content = ExportContent.OriginalConversation, Pinyin = null });
        Assert.All(none.Sections[0].Blocks.OfType<DialogueBlock>(), l => Assert.Null(l.Pinyin));
    }

    [Fact]
    public void Questions_only_and_answers_only_filter_by_speaker()
    {
        var q = ExportFixture.Doc(new ExportOptions { Content = ExportContent.InterviewerQuestionsOnly });
        Assert.All(q.Sections[0].Blocks.OfType<DialogueBlock>(), l => Assert.Equal("Interviewer", l.Speaker));
        var a = ExportFixture.Doc(new ExportOptions { Content = ExportContent.CandidateAnswersOnly });
        Assert.All(a.Sections[0].Blocks.OfType<DialogueBlock>(), l => Assert.Equal("Candidate", l.Speaker));
    }

    [Fact]
    public void Default_file_name_is_dated_and_windows_safe()
    {
        Assert.Equal("2026-12-02_Unity_Multiplayer_Interview.docx", ExportBuilder.DefaultFileName(ExportFixture.T0, "Unity Multiplayer Interview", ".docx"));
        var odd = ExportBuilder.DefaultFileName(ExportFixture.T0, "a<b>:c/d\\e|f?g*h \"x\"", ".txt");
        Assert.DoesNotContain(odd, c => Path.GetInvalidFileNameChars().Contains(c));
    }
}

public class ExportFormatTests
{
    private static async Task<byte[]> Render(IExportProvider p, ExportDocument d)
    {
        using var ms = new MemoryStream();
        await p.WriteAsync(d, ms, default);
        return ms.ToArray();
    }

    private static ExportOptions Full(ExportFormat f) => new() { Format = f, Content = ExportContent.CompleteConversation, MandarinFirst = true };

    [Fact]
    public async Task Txt_keeps_chinese_pinyin_and_code_intact_and_labels_ai()
    {
        var bytes = await Render(new TxtExportProvider(), ExportFixture.Doc(Full(ExportFormat.Txt)));
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]); // UTF-8 BOM for Notepad / older editors
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("我会用客户端预测，然后做服务器校正。", text);
        Assert.Contains("kè hù duān", text);
        Assert.Contains("if (x == null) { return; }", text);
        Assert.Contains("[AI suggestion] AI suggestion for:", text);
        Assert.Contains("[1:01:01] Interviewer:", text);
        Assert.Contains("(corrected by user)", text);
    }

    [Fact]
    public async Task Markdown_escapes_tables_and_puts_pinyin_under_the_mandarin_line()
    {
        var text = Encoding.UTF8.GetString(await Render(new MarkdownExportProvider(), ExportFixture.Doc(Full(ExportFormat.Markdown) with { IncludeTableOfContents = true })));
        Assert.Contains("# Unity Multiplayer Interview", text);
        Assert.Contains("## Contents", text);
        var zh = text.IndexOf("> 用 ServerRpc 发送请求。", StringComparison.Ordinal);
        var py = text.IndexOf("> <sub>yòng ServerRpc", StringComparison.Ordinal);
        var en = text.IndexOf("> Use a ServerRpc for requests.", StringComparison.Ordinal);
        Assert.True(zh >= 0 && py > zh && en > py, "Mandarin-first order with Pinyin directly beneath");
    }

    [Fact]
    public async Task Json_is_valid_unescaped_unicode_with_origin_types()
    {
        var bytes = await Render(new JsonExportProvider(), ExportFixture.Doc(Full(ExportFormat.Json)));
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("客户端预测", text);   // not \u-escaped
        Assert.Contains("kè hù", text);
        using var doc = JsonDocument.Parse(bytes);
        var types = doc.RootElement.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("blocks").EnumerateArray()).Select(b => b.GetProperty("type").GetString()).ToHashSet();
        Assert.Contains("spoken", types);
        Assert.Contains("ai-suggestion", types);
        Assert.Contains("knowledge-sources", types);
    }

    [Fact]
    public async Task Csv_escapes_quotes_commas_newlines_and_formulas()
    {
        Assert.Equal("\"a,b\"", CsvExportProvider.Field("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", CsvExportProvider.Field("say \"hi\""));
        Assert.Equal("\"x\ny\"", CsvExportProvider.Field("x\ny"));
        Assert.Equal("'=HYPERLINK(1)", CsvExportProvider.Field("=HYPERLINK(1)"));
        var text = Encoding.UTF8.GetString(await Render(new CsvExportProvider(), ExportFixture.Doc(Full(ExportFormat.Csv))));
        var rows = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("\uFEFFsection,kind,speaker", rows[0]);
        Assert.Contains(rows, r => r.Contains("spoken") && r.Contains("\"Show me: if (x == null) { return; }, quote \"\"ok\"\"\""));
    }

    [Fact]
    public async Task Srt_contains_only_spoken_lines_with_valid_timecodes()
    {
        var text = Encoding.UTF8.GetString(await Render(new SrtExportProvider(), ExportFixture.Doc(Full(ExportFormat.Srt))));
        Assert.Contains("1\r\n00:00:03,000 --> 00:00:07,000\r\nInterviewer: How would you use RPCs", text);
        Assert.Contains("01:01:01,500 --> 01:01:05,000", text);
        Assert.DoesNotContain("ServerRpc for requests", text); // AI suggestion is not subtitled as speech
        Assert.Equal("00:00:00,000", SrtExportProvider.Time(TimeSpan.Zero));
    }

    [Fact]
    public async Task Docx_opens_and_contains_chinese_with_east_asian_font()
    {
        var bytes = await Render(new DocxExportProvider(), ExportFixture.Doc(Full(ExportFormat.Docx) with { IncludeTableOfContents = true }));
        using var ms = new MemoryStream(bytes);
        using var word = WordprocessingDocument.Open(ms, false);
        var body = word.MainDocumentPart!.Document!.Body!;
        var text = body.InnerText;
        Assert.Contains("我会用客户端预测，然后做服务器校正。", text);
        Assert.Contains("kè hù duān", text);
        Assert.Contains("AI suggestion — AI suggestion for:", text);
        Assert.Contains(body.Descendants<DocumentFormat.OpenXml.Wordprocessing.RunFonts>(), f => f.EastAsia?.Value == DocxExportProvider.EastAsianFont);
    }

    [Fact]
    public async Task Pdf_embeds_a_font_so_chinese_and_tone_marks_survive_round_trip()
    {
        Assert.SkipWhen(TrueTypeFonts.FindCjkFont() is null, "No embeddable Simplified Chinese font installed on this machine.");
        var bytes = await Render(new PdfExportProvider(), ExportFixture.Doc(Full(ExportFormat.Pdf) with { IncludeTableOfContents = true }));
        using var pdf = PdfDocument.Open(bytes);
        var text = string.Concat(pdf.GetPages().Select(p => p.Text));
        Assert.Contains("客户端预测", text);
        Assert.Contains("服务器校正", text);
        Assert.Contains("kèhùduān", text.Replace(" ", ""));
        Assert.Contains("ServerRpc", text);
        Assert.Contains("x==null", text.Replace(" ", ""));
        Assert.True(bytes.Length < 2_000_000, $"PDF is {bytes.Length} bytes: the font should be embedded as a subset");
    }

    [Fact]
    public void Pdf_wrapping_breaks_chinese_between_characters_and_english_between_words()
    {
        Assert.SkipWhen(TrueTypeFonts.FindCjkFont() is null, "No embeddable Simplified Chinese font installed on this machine.");
        using var doc = new PdfSharp.Pdf.PdfDocument();
        var page = doc.AddPage();
        using var g = PdfSharp.Drawing.XGraphics.FromPdfPage(page);
        ExportFontResolver.EnsureInstalled();
        var font = new PdfSharp.Drawing.XFont(ExportFontResolver.Family, 10);
        var zh = PdfExportProvider.Wrap(g, string.Concat(Enumerable.Repeat("客户端预测与服务器校正", 10)), font, 150);
        Assert.True(zh.Count > 3);
        Assert.Equal(string.Concat(Enumerable.Repeat("客户端预测与服务器校正", 10)), string.Concat(zh));
        var en = PdfExportProvider.Wrap(g, "The client predicts its own movement and replays unacknowledged inputs", font, 150);
        Assert.All(en, line => Assert.False(line.EndsWith('-')));
        Assert.Equal("The client predicts its own movement and replays unacknowledged inputs", string.Join(" ", en));
    }

    [Fact]
    public void Ttc_face_extraction_produces_a_valid_standalone_font()
    {
        var ttc = Path.Combine(TrueTypeFonts.FontsFolder, "msyh.ttc");
        Assert.SkipUnless(File.Exists(ttc), "Microsoft YaHei not installed.");
        var face = TrueTypeFonts.ExtractFace(File.ReadAllBytes(ttc));
        Assert.Equal(0x00010000u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(face));
        Assert.True(TrueTypeFonts.EmbeddingAllowed(face));
    }
}

public class ExportServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-export-" + Guid.NewGuid().ToString("N"));
    public ExportServiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static ExportDocument Doc(ExportFormat f) => ExportFixture.Doc(new ExportOptions { Format = f });

    [Fact]
    public async Task Every_format_exports_to_disk()
    {
        var service = new ExportService();
        foreach (var f in Enum.GetValues<ExportFormat>())
        {
            if (f == ExportFormat.Pdf && TrueTypeFonts.FindCjkFont() is null) continue;
            var r = await service.ExportAsync(Doc(f), Path.Combine(_dir, "out"), ExistingFilePolicy.Fail, default);
            Assert.True(r.Bytes > 100, f.ToString());
            Assert.EndsWith(service.For(f).Extension, r.Path);
        }
        Assert.Empty(Directory.GetFiles(_dir, "*.partial"));
    }

    [Fact]
    public async Task Existing_files_are_never_overwritten_silently()
    {
        var service = new ExportService();
        var path = Path.Combine(_dir, "a.md");
        await File.WriteAllTextAsync(path, "keep me");
        await Assert.ThrowsAsync<ExportException>(() => service.ExportAsync(Doc(ExportFormat.Markdown), path, ExistingFilePolicy.Fail, default));
        Assert.Equal("keep me", await File.ReadAllTextAsync(path));
        var both = await service.ExportAsync(Doc(ExportFormat.Markdown), path, ExistingFilePolicy.KeepBoth, default);
        Assert.EndsWith("a (2).md", both.Path);
        Assert.Equal("keep me", await File.ReadAllTextAsync(path));
        await service.ExportAsync(Doc(ExportFormat.Markdown), path, ExistingFilePolicy.Overwrite, default);
        Assert.Contains("Unity Multiplayer Interview", await File.ReadAllTextAsync(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("CON.txt")]
    public void Invalid_destinations_are_rejected(string name) =>
        Assert.Throws<ExportException>(() => ExportService.Validate(name.Length == 0 || name.StartsWith('\\') ? name : Path.Combine(Path.GetTempPath(), name), ".txt"));

    [Fact]
    public void Missing_folder_is_rejected() =>
        Assert.Throws<ExportException>(() => ExportService.Validate(Path.Combine(_dir, "no", "such", "x.txt"), ".txt"));

    [Fact]
    public async Task Cancelled_export_leaves_no_file()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExportService().ExportAsync(Doc(ExportFormat.Docx), Path.Combine(_dir, "c.docx"), ExistingFilePolicy.Fail, cts.Token));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Preview_shows_the_document_text() =>
        Assert.Contains("我会用客户端预测", ExportService.Preview(Doc(ExportFormat.Docx)));
}
