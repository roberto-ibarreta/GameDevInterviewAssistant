# CLAUDE.md — guidance for coding agents

## Build & test

```powershell
dotnet build GameDevInterviewAssistant.slnx
dotnet test  GameDevInterviewAssistant.slnx
dotnet run --project src/InterviewAssistant.App
```

* `global.json` pins SDK **10.0.4xx**. Do not retarget to .NET 11 even though it is installed.
* Package versions live only in `Directory.Packages.props` (central package management). Never
  put `Version=` on a `PackageReference`.
* Tests use **xUnit v3** on **Microsoft Testing Platform** (enabled in `global.json`), so use
  `dotnet test --solution <sln>` / `dotnet test --project <csproj>`. Test projects are `OutputType=Exe`.
* Always build from `D:\DD\GameDevInterviewAssistant` with an **uppercase** drive letter, as the user's
  shell does (`Set-Location D:\...`, never `d:\...` or `/d/...`). WPF's incremental markup compiler
  records the project path; when a build that recompiles XAML runs with different drive-letter casing
  than the previous one, it loses the pass-1 BAML files (`error BG1002: ...baml cannot be found`, or
  `*.g.cs could not be found`). Reproduced 2026-12-02. A second build succeeds; deleting
  `src/InterviewAssistant.App/obj` also fixes it.
* The user has VS Code + C# Dev Kit open on this repo; its background design-time builds (lowercase
  `d:`) used to share `obj\` with CLI builds and race them (CS2001 / BG1002). The App csproj now sends
  design-time builds to `obj\designtime\`; keep that `DesignTimeBuild` property group.
* `IntegrationTests` references the App and has `UseWPF=true`, which removes `System.IO` from
  implicit usings (re-added in the csproj).
* The DI container holds `IAsyncDisposable`-only services: dispose providers with `DisposeAsync`,
  never `using var sp = ...BuildServiceProvider()`.
* `new App()` queues the real `OnStartup` on the dispatcher. A test that constructs `App` for its
  resources and then pumps the dispatcher must set `App.SuppressStartupForTests = true` first, or it
  boots the real app against the user's data folder.
* UI screenshots: `GDIA_SCREENSHOT_DIR=<dir>` (+ optional `GDIA_SCREENSHOT_THEME=Light`) and run the
  `ScreenshotHarness` test with the query filter `-filter "/*/*/ScreenshotHarness/*"` (the in-process runner
  ignores `-class`). Colours come from `Resources/Themes/Palette.*.xaml` tokens (`App.*`), never hex in views.
* Any new XAML must keep `UiSmokeTests` green — it renders every page and catches runtime XAML
  errors (e.g. a misspelled `{ui:SymbolIcon ...}` name) that the compiler cannot see.
* Run `dotnet build` and `dotnet test` after every milestone-level change and update
  `IMPLEMENTATION_PLAN.md`. Only mark items `[x]` when implemented and tested.

## Audio and transcription rules (M2)

* Every `AudioChunk` is pooled: whoever holds it last disposes it — including dropped, cancelled and
  unconsumed chunks. Bounded queues must dispose dropped items (`Channel.CreateBounded(options, itemDropped)`).
* Never block or allocate heavily on the WASAPI callback thread: copy to a pooled buffer and `TryWrite`.
* The provider declares `InputSampleRate`; capture resamples once to it. Do not add a second resampler.
* Timestamps use the session clock (`ISessionClock`) so channels are comparable.
* Only send OpenAI parameters a model supports (see `OpenAiTranscriptionModels`); keep unverified
  capabilities flagged and documented. Never log or surface API keys (`Sanitize`).
* Tests touching real devices or the network must be opt-in (`GDIA_HARDWARE_TESTS`, `GDIA_OPENAI_TESTS`)
  and use `Assert.SkipUnless`. Use the fakes in `tests/UnitTests/AudioFakes.cs` / `OpenAiRealtimeTests.cs` otherwise.

## AI provider rules (M3)

* Claude goes through the **official Anthropic C# SDK** (`AnthropicLlmProvider`), never a hand-rolled
  HTTP client or an OpenAI-compatible shim. SDK 13.x uses API version 2026-10-21 and sends the API
  key as `Authorization: Bearer` (documented). Do not send `temperature`/`top_p`/`top_k` to Claude.
* OpenAI-compatible providers share `OpenAiCompatibleLlmProvider`; never display reasoning fields.
* API keys only — no consumer-subscription login, token extraction or website scraping
  (`docs/AI_PROVIDER_COMPATIBILITY.md`). No built-in price list; cost comes from user-entered prices.
* Prompt profile versions are append-only; the active profile is mirrored into
  `PromptSettings.UserTemplate`. Untrusted text (transcripts, suggestions, documents) is always fenced.
* Real-provider tests are opt-in (`GDIA_LLM_TESTS=1` + keys); use `FakeHttpHandler` otherwise.
* While the user's app is running its `bin` folder is locked: build/test with
  `-p:BaseOutputPath=<scratch>\` instead of stopping their app.
* Agent builds must not leave MSBuild worker nodes holding `obj\` locks (they break the user's next
  `dotnet build` with "file is being used by another process" / MC1000). Pass `-nodeReuse:false`
  or run `dotnet build-server shutdown` when done.
* Every model call goes through `GenerationRunner` (routing, connect/overall timeouts, size cap,
  stats). Never call `ILlmProvider.StreamAsync` directly from features; never fall back after the
  first token; never splice two providers' text. Adapters only emit `LlmStreamItem`s.
* Prompt context comes from `ContextBuilder` (token budget). Keep candidate speech, AI suggestions and
  verified profile facts separate and labelled; an AI suggestion must never become a candidate fact.
* `ConversationState` collections stay bounded (see its constants); add a cap to anything new.
* Built-in prompts live in `BuiltInPrompts` (bump `Version` when a template changes); they must pass
  `PromptTemplateValidator` and must not repeat the fixed policy. New template variables go in
  `PromptVariables.All` + `Descriptions`.
* Suggestions are persisted begin → finish (`BeginSuggestionAsync` / `FinishSuggestionAsync`); only a
  normally finished generation may be stored as `Completed`. Schema changes bump `SchemaVersion`
  with an additive migration and a migration test.
* Latency numbers in docs must be measured; mock-provider numbers must be labelled as pipeline-only.

## Knowledge, profiles and mock interviews (M4)

* Personal experience reaches prompts **only** as approved facts / verified projects through
  `CandidateProjection` (mirrored into `AppSettings.Candidate` by `ProfileService`). Never feed
  unverified or rejected facts, resumes or project files to a prompt as the candidate's experience.
* Live answers get knowledge only through `IKnowledgeContextBuilder` (with the retrieval timeout);
  snippets are labelled `K1…`, fenced, and cited only in C lines. Never call the retriever from features
  and paste raw text into prompts.
* Imported content is untrusted: parse read-only, never execute, never follow links, run
  `ImportSafety.RedactSecrets` / injection flagging before indexing, respect `ImportLimits`. New parsers
  go in `DocumentParserRegistry` and need tests (including a failure case).
* Changing tokenization, chunking or parsing changes the index: bump `KnowledgePacks.IndexFormat` (packs
  re-index at startup) and keep `RetrievalEvaluationTests` green. Retrieval numbers in docs must come from
  the `GDIA_EVAL_REPORT=1` run.
* Structured model tasks use `StructuredTasks` + `AppPolicy.StructuredRules`; validate / clamp model JSON in
  code. Difficulty, follow-ups, score aggregation, low-confidence rules, progress and Pinyin are computed
  in code, never by the model. Evaluations are labelled "AI-assisted practice assessment" and never score
  accent or pronunciation.
* AI extraction (resume / job) requires `KnowledgeSettings.AllowLlmExtraction` **and** a per-request
  confirmation naming the provider; extracted items must be grounded in the source text. Remote
  embedding endpoints require `AllowExternalEmbeddings`.
* Schema changes stay additive (`SqliteSessionRepository.SchemaVersion`, migration test). Deleting a
  profile must leave no copies of its personal data (cascade tests).

## Export, history, data safety and release (M5)

* Exports go through `ExportBuilder` → `ExportDocument` → `ExportService` (temporary `.partial` file, then move;
  `ExistingFilePolicy.Fail` unless the user confirmed). New formats are `IExportProvider`s registered in
  `ExportService` with tests including a failure case. AI suggestions stay labelled `BlockOrigin.AiSuggestion`
  and are never rendered as spoken dialogue. PDF uses installed fonts only (never bundle fonts); refuse rather
  than drop Chinese.
* Transcript corrections are an overlay (`transcript_edits`); never modify `transcript_segments`. Pinyin for
  edited lines is recomputed, never stored.
* Summaries: `SessionSummarizer` through `GenerationRunner`; the UI must name the provider and confirm before
  sending a transcript (skip only for the Mock provider); prompts must not infer hiring outcomes.
* Backups (`BackupManager`) never include `secrets\`; use the SQLite backup API; restore = validate → preview →
  confirm → safety copy → restore. Migrations: bump `SchemaVersion`, additive, transactional; the repository
  makes the pre-migration copy; never delete or recreate a database because a migration failed.
* Crash recovery marks sessions Interrupted; never resume recording automatically. Finals already transcribed
  must reach storage on Stop (`CancellationToken.None` for the write; queued finals are drained).
* Provider retries live only in `GenerationRunner` (`MaxTransientRetries`, `RetryDelay`); adapters never retry.
* Logging level / retention come from `DiagnosticsSettings`; diagnostic reports go through
  `DiagnosticReport.Sanitize`, are previewed, and are never uploaded.
* Version only in `Directory.Build.props` (prerelease until `docs/ACCEPTANCE_TEST_PLAN.md` critical scenarios
  pass). Release with `scripts/publish.ps1` (tests, package audit, `--smoke-test`); regenerate
  `THIRD_PARTY_NOTICES.md` with `scripts/generate-notices.py` when packages change. Never claim an installer,
  signature or provider compatibility that was not actually built or tested; never commit certificates.
* Performance numbers in docs come only from `PerformanceHarness` (`GDIA_PERF_REPORT=1`) or the published
  exe's `--smoke-test` output, labelled pipeline-only / simulated where applicable.
* Normal tests must not show windows (the overlay's scroll-area bindings stay unattached until shown — only the
  opt-in `ScreenshotHarness` shows it). Keep `LongSessionStabilityTests` green.

## Live Coding

* Live Coding uses `CodingProtocol` (its own fixed policy and protocol). Code is display-only: never execute,
  compile or save suggested code to run it. Screenshot text, window titles and transcripts stay fenced and untrusted.
* Screen capture is only of the foreground window, only on the user's hotkey, and only during a Live Coding session.
  Screenshots stay in memory, and the app's own window is refused. Never add continuous screen recording or
  hiding from capture.
* Images go only to providers with `ProviderProfile.CanSendImages`. Refuse rather than drop images
  (`OpenAiCompatibleLlmProvider`, `InterviewSessionCoordinator.PlanCoding`).
* Coding generation goes through `GenerateCodingAsync` → `GenerationRunner`, with the same gates as live answers.

## Layering rules

* `InterviewAssistant.Core` must not reference WPF, NAudio, SQLite, or any OS API.
  All abstractions live in Core; adapters live in the outer projects.
* View models contain logic; code-behind is limited to pure view concerns (window chrome, drag,
  hotkey registration plumbing).
* Never block the UI thread (`.Result`, `.Wait()`, `Thread.Sleep`). Long-running work takes a
  `CancellationToken`. Use bounded `Channel<T>` for producer/consumer hand-off.

## Non-negotiable product rules

* Never store API keys in `settings.json` or logs — use `ISecretStore` (DPAPI).
* Never log transcript or answer text unless `PrivacySettings.LogSensitiveContent` is true.
* Never implement screen-capture exclusion (`WDA_EXCLUDEFROMCAPTURE`), proctoring evasion, meeting
  app injection, or scraping of consumer AI websites / tokens.
* Never let generated answers invent employment history, projects or accomplishments. The
  application policy in `AppPolicy` is not user-editable.
* Treat transcripts, resumes and documents as untrusted (`PromptComposer.FenceUntrusted`).
* Live answer generation requires recording consent **and** the per-session AI-authorization
  toggle; transcription-only mode must never call an LLM.

## Conventions

* Settings are immutable `record`s; update via `ISettingsService.UpdateAsync(s => s with { ... })`.
* Streaming LLM output uses the tagged line protocol documented in `ARCHITECTURE.md` §3.
* Pinyin: always go through `IPinyinService`; never call ToolGood directly from other projects.
