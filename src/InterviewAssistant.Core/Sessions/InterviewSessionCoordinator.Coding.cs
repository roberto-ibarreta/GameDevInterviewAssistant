using System.Diagnostics;
using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Coding;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.Core.Sessions;

/// <summary>Live Coding generation (talk track + code from screenshots and the conversation).</summary>
public sealed partial class InterviewSessionCoordinator
{
    /// <summary>
    /// Providers that may receive this request: the router's plan for <see cref="LlmTask.LiveCoding"/>, limited to
    /// profiles that accept images when screenshots are attached. Images are never silently dropped.
    /// </summary>
    public static IReadOnlyList<ProviderProfile> PlanCoding(ProviderRouter router, AppSettings settings, bool hasImages, out string? reason)
    {
        var plan = router.Plan(settings, LlmTask.LiveCoding, out reason);
        if (!hasImages || plan.Count == 0) return plan;
        var capable = plan.Where(p => p.CanSendImages).ToList();
        if (capable.Count == 0)
            reason = $"'{plan[0].Name}' is not set to accept images, so it cannot read the captured screen. Turn on \"Model accepts images\" for it on the AI Providers page if {plan[0].Model} supports vision, or route Live Coding to Claude.";
        return capable;
    }

    private async Task GenerateCodingAsync(RunState run, DetectedQuestion? latest, CodingTrigger trigger, string? instruction, CancellationToken ct)
    {
        var settings = _settings.Current;
        var pages = run.CodingPages;
        var answerId = $"code-{Guid.NewGuid():N}"[..20];
        // The suggestion is about the screen and the conversation as a whole, so it gets its own id (it is not an
        // answer to one question and never becomes an "earlier suggestion" for spoken answers).
        var shown = trigger == CodingTrigger.Question && latest is not null ? latest.Text
            : latest is not null && pages.Count == 0 ? latest.Text
            : pages.Count > 0 ? "Solve the task on screen" : "Live coding";
        var question = new DetectedQuestion(answerId, shown, QuestionCategory.Technical, latest?.Language ?? DetectedLanguage.English, false, run.Clock.Elapsed);
        var variant = trigger switch
        {
            CodingTrigger.Pages => $"Live coding · {pages.Count} page{(pages.Count == 1 ? "" : "s")}",
            CodingTrigger.Question => "Live coding · updated for the interviewer",
            _ => "Live coding",
        };

        var plan = PlanCoding(_runner.Router, settings, pages.Count > 0, out var reason);
        if (plan.Count == 0)
        {
            await EmitAsync(run, new StatusEvent("AI provider", false, reason ?? "No AI provider can handle Live Coding.")).ConfigureAwait(false);
            return;
        }

        var t0 = Stopwatch.GetTimestamp();
        var (system, user) = CodingProtocol.Build(new CodingPromptInput
        {
            Pages = pages,
            History = CodingProtocol.BoundHistory(run.Conversation.RecentHistory(CodingProtocol.MaxHistoryChars)),
            LatestQuestion = latest?.Text,
            Language = settings.LiveCoding.Language,
            AnswerLanguage = settings.Language.AnswerLanguage,
            DisplayOrder = settings.Language.DisplayOrder,
            Role = settings.Prompt.Role,
            Seniority = settings.Prompt.Seniority,
            PreviousCode = run.LastCode,
            Trigger = trigger,
            Instruction = instruction,
        });
        var composeMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        var request = new GenerationRequest(LlmTask.LiveCoding, system, [user], CodingProtocol.MaxOutputTokens) { Attempts = plan };

        var aligned = new AlignedAnswer();
        var parser = new CodingStreamParser();
        var code = new StringBuilder();
        var codeLanguage = CodingStreamParser.Tag(settings.LiveCoding.Language);
        double? firstUsefulMs = null;
        double pinyinMs = 0;

        async Task HandleAsync(IReadOnlyList<CodingParseEvent> events, double elapsedMs)
        {
            foreach (var e in events)
            {
                switch (e)
                {
                    case CodingProseEvent { Line: var line }:
                        PinyinResult? pinyin = null;
                        if (line is AnswerLineCompleted done)
                        {
                            aligned.Apply(done);
                            if (done.Lang == AnswerLang.Mandarin)
                            {
                                var p0 = Stopwatch.GetTimestamp();
                                pinyin = _pinyin.Convert(done.Text);
                                pinyinMs += Stopwatch.GetElapsedTime(p0).TotalMilliseconds;
                            }
                            if (done.Kind == AnswerPartKind.Answer) firstUsefulMs ??= elapsedMs;
                        }
                        await EmitAsync(run, new AnswerLineEvent(answerId, line.Kind, line.Lang, line.Index, line.Text, line is AnswerLineCompleted, pinyin)
                        {
                            LanguageCorrected = line is AnswerLineCompleted { LanguageCorrected: true },
                        }).ConfigureAwait(false);
                        break;
                    case CodeBlockStarted started:
                        if (started.Language.Length > 0) codeLanguage = started.Language;
                        if (code.Length > 0) code.Append('\n'); // a second block: keep a blank line between them
                        await EmitAsync(run, new CodeUpdatedEvent(answerId, codeLanguage, code.ToString(), false)).ConfigureAwait(false);
                        break;
                    case CodeLineCompleted codeLine:
                        code.Append(codeLine.Text).Append('\n');
                        firstUsefulMs ??= elapsedMs;
                        await EmitAsync(run, new CodeUpdatedEvent(answerId, codeLanguage, code.ToString(), false)).ConfigureAwait(false);
                        break;
                    case CodeBlockEnded:
                        await EmitAsync(run, new CodeUpdatedEvent(answerId, codeLanguage, code.ToString(), true)).ConfigureAwait(false);
                        break;
                }
            }
        }

        async ValueTask OnProgress(GenerationProgress p)
        {
            switch (p)
            {
                case GenerationAttemptStarted s:
                    aligned = new AlignedAnswer();
                    parser = new CodingStreamParser();
                    code.Clear();
                    await EmitAsync(run, new AnswerStartedEvent(answerId, question, s.Profile.Name, s.Profile.Model, settings.Language.AnswerLanguage, variant) { IsCoding = true }).ConfigureAwait(false);
                    break;
                case GenerationTextDelta d:
                    await HandleAsync(parser.Push(d.Text), d.ElapsedMs).ConfigureAwait(false);
                    break;
                case GenerationRetryScheduled r:
                    await EmitAsync(run, new StatusEvent("AI provider", false, $"{r.Message} — retrying in {r.Delay.TotalSeconds:0.#} s")).ConfigureAwait(false);
                    break;
                case GenerationAttemptFailed f:
                    await EmitAsync(run, new StatusEvent("AI provider", false, f.Message)).ConfigureAwait(false);
                    break;
            }
        }

        var stored = await BeginSuggestionAsync(run, question, settings, variant).ConfigureAwait(false);
        var result = await _runner.RunAsync(settings, request, OnProgress, ct).ConfigureAwait(false);
        if (result.Outcome == GenerationOutcome.Completed) await HandleAsync(parser.Complete(), result.TotalMs).ConfigureAwait(false);

        var codeText = code.ToString().TrimEnd('\n');
        var timings = new AnswerTimings
        {
            PromptCompositionMs = composeMs,
            ProviderConnectMs = result.ConnectMs,
            FirstTokenMs = result.FirstTokenMs,
            FirstSentenceMs = firstUsefulMs,
            TotalMs = result.Outcome == GenerationOutcome.Completed ? result.TotalMs : null,
            PinyinMs = pinyinMs,
            InputTokens = result.Usage?.InputTokens,
            OutputTokens = result.Usage?.OutputTokens,
            Provider = result.Profile?.Name ?? "",
            Model = result.Profile?.Model ?? "",
        };
        var outcome = result.Outcome switch
        {
            GenerationOutcome.Completed => AnswerOutcome.Completed,
            GenerationOutcome.Cancelled => AnswerOutcome.Cancelled,
            _ => AnswerOutcome.Failed,
        };
        var status = outcome switch
        {
            AnswerOutcome.Completed => SuggestionStatus.Completed,
            AnswerOutcome.Cancelled => SuggestionStatus.Cancelled,
            _ => SuggestionStatus.Failed,
        };
        var metrics = new LatencyMetrics(result.FirstTokenMs, firstUsefulMs, outcome == AnswerOutcome.Completed ? result.TotalMs : null, pinyinMs);
        await FinishCodingSuggestionAsync(stored, aligned, codeText, codeLanguage, result, metrics, settings, status).ConfigureAwait(false);
        Diagnostics.ReportAnswer(outcome, timings);

        if (outcome == AnswerOutcome.Completed)
        {
            if (codeText.Length > 0) run.LastCode = codeText;
            await EmitAsync(run, new AnswerFinishedEvent(answerId, outcome, metrics, null, result.Usage)).ConfigureAwait(false);
            _log.LogInformation("Live coding suggestion {AnswerId} completed: {Pages} page(s), first token {FirstToken:F0} ms, total {Total:F0} ms, {CodeLines} code lines",
                answerId, pages.Count, result.FirstTokenMs, result.TotalMs, codeText.Count(c => c == '\n') + (codeText.Length > 0 ? 1 : 0));
            return;
        }
        var error = outcome == AnswerOutcome.Cancelled ? "Superseded or cancelled"
            : result.ErrorKind is { } kind ? $"{result.Error} {LlmProviderException.Advice(kind)}" : result.Error;
        await EmitAsync(run, new AnswerFinishedEvent(answerId, outcome, metrics, error)).ConfigureAwait(false);
    }

    private async Task FinishCodingSuggestionAsync((long Id, StoredSuggestion Row)? started, AlignedAnswer aligned, string code, string codeLanguage,
        GenerationResult result, LatencyMetrics metrics, AppSettings settings, SuggestionStatus status)
    {
        if (started is not { } s) return;
        try
        {
            var pinyin = string.Join(" ", aligned.Of(AnswerPartKind.Answer)
                .Where(p => !string.IsNullOrEmpty(p.Mandarin))
                .Select(p => _pinyin.Render(_pinyin.Convert(p.Mandarin!), settings.Language.PinyinFormat)));
            await _repository.FinishSuggestionAsync(s.Id, s.Row with
            {
                EnglishText = aligned.JoinEnglish(),
                MandarinText = aligned.JoinMandarin(),
                PinyinText = pinyin,
                ProviderName = result.Profile?.Name ?? s.Row.ProviderName,
                Model = result.Profile?.Model ?? s.Row.Model,
                Metrics = metrics,
                Status = status,
                CompletedUtc = _time.GetUtcNow(),
                InputTokens = result.Usage?.InputTokens,
                OutputTokens = result.Usage?.OutputTokens,
                EstimatedCostUsd = result.Usage?.EstimatedCostUsd,
                Error = status == SuggestionStatus.Completed ? null : result.Error,
                Code = code.Length > 0 ? code : null,
                CodeLanguage = code.Length > 0 && codeLanguage.Length > 0 ? codeLanguage : null,
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to persist live coding suggestion");
        }
    }
}
