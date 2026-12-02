# AI provider compatibility

Investigation for Milestone 3, re-checked **2026-12-02** against the providers' official documentation.
"Verified" means the statement was read in the cited official source on that date; "unverified" means
it comes from a secondary source, could not be read, or is our inference.

## Decision

GameDev Interview Assistant supports **API-key providers and local keyless servers only**:
Anthropic (Claude API), OpenAI, DeepSeek, Ollama and custom OpenAI-compatible endpoints.

It does **not** sign in with, read, store or relay consumer-subscription credentials (Claude, ChatGPT,
Codex, Cursor); it does not drive installed agent CLIs; it does not scrape consumer chat websites or
extract tokens from installed applications. Each subscription route below is either explicitly not
permitted for third-party products, not documented as permitted, or would require running a
tool-capable coding agent (file and shell access) just to generate conversational text, which the
product requirements forbid. The AI Providers page shows this status in-app.

## Summary

| Integration | Auth | Subscription usable here? | Separate API billing | Non-interactive inference | Status |
|---|---|---|---|---|---|
| Anthropic Claude API | API key (Claude Console), `Authorization: Bearer` via official C# SDK | — | Yes (Console billing) | Yes | **Implemented** (`AnthropicLlmProvider`) |
| Claude Code / Claude Agent SDK with claude.ai login | OAuth (Free/Pro/Max/Team/Enterprise) | **No — explicitly not permitted** for third-party products | n/a | Only for the subscriber's own use of Claude Code | **Unavailable** |
| OpenAI API | API key | — | Yes | Yes | **Implemented** (`OpenAiCompatibleLlmProvider`) |
| OpenAI Codex CLI with ChatGPT sign-in | ChatGPT login / access token | **Not documented as permitted** for third-party apps; API keys recommended for programmatic use | Plan credits (owner's own use) | `codex exec` (agent) | **Unavailable** |
| Cursor CLI (`cursor-agent -p`) | Cursor login or `CURSOR_API_KEY` (Cursor account) | Possibly, as a Cursor-SDK backend (unverified) | Cursor plan | Yes, but it is a coding agent | **Deferred (unverified)** |
| DeepSeek API | API key, prepaid top-up | No subscription product found | Yes (prepaid balance) | Yes | **Implemented** (OpenAI-compatible) |
| Ollama | none (localhost) | — | none | Yes | **Implemented** (`/v1` OpenAI-compatible) |
| Custom OpenAI-compatible | API key or none | — | provider-specific | Yes | **Implemented** |

## Details

### Anthropic — Claude API (implemented)
* Docs: <https://platform.claude.com/docs> (Messages API, streaming, models list); SDK <https://github.com/anthropics/anthropic-sdk-csharp>.
* Authentication: API key from the Claude Console. The official C# SDK 13.x (API version `2026-10-21`) sends it as `Authorization: Bearer` (documented).
* Streaming: yes (server-sent events through the SDK); non-streaming also implemented. Model listing via `client.Models.List()` (Refresh models).
* Limitations: current Claude models reject `temperature`/`top_p`/`top_k` and always think; latency is controlled with `output_config.effort` and `max_tokens` is kept ≥ 8 000 so thinking cannot truncate the visible answer.
* Tool execution: none requested. Security: key stored with DPAPI, redacted from messages; HTTPS only.
* Windows: works anywhere .NET 10 runs. Verified by deterministic tests only — **real-API run pending** (no key on the dev PC).

### Claude Code / Claude Agent SDK with a Claude subscription (unavailable)
* Docs: <https://code.claude.com/docs/en/legal-and-compliance> (Authentication and credential use), <https://code.claude.com/docs/en/agent-sdk/overview>, <https://code.claude.com/docs/en/authentication>.
* Verified statements: OAuth is "intended exclusively for purchasers of Claude … subscription plans and is designed to support ordinary use of Claude Code and other native Anthropic applications". "Developers building products or services that interact with Claude's capabilities, including those using the Agent SDK, should use API key authentication… Anthropic does not permit third-party developers to offer Claude.ai login into their own applications, or to route requests through Free, Pro, Max, or Ultra plan credentials on behalf of their users."
* Consequence: not implemented. Use an Anthropic API key.

### OpenAI API (implemented)
* Docs: <https://platform.openai.com/docs/api-reference/chat>.
* Chat Completions with streaming (`stream_options.include_usage`) and non-streaming; `max_completion_tokens`; `GET /v1/models` for Refresh models. `temperature` can be switched off per profile because several reasoning models reject it.
* Rate limits: `Retry-After` and `x-ratelimit-reset-*` headers are honoured (provider cooldown). `insufficient_quota` is reported as insufficient balance.

### OpenAI Codex CLI with ChatGPT sign-in (unavailable)
* Docs: <https://developers.openai.com/codex/auth>, <https://developers.openai.com/codex/noninteractive> (both redirect to learn.chatgpt.com), <https://help.openai.com/en/articles/11369540-using-your-chatgpt-plan-in-other-apps-and-sites>.
* Verified: `codex exec` "reuses saved CLI authentication by default"; OpenAI recommends API keys for programmatic workflows ("API keys are the right default for automation"); ChatGPT-managed auth in automation is described for the account owner's own trusted runners. The help article covers OpenAI's own Codex clients only.
* Unverified: OpenAI lists a separate "Sign in with ChatGPT" programme for apps (requires a client ID); its terms were not reviewed and this app has no client ID.
* Tool execution: `codex exec` is a coding agent; its default sandbox is read-only, but no documented option disables tools entirely, so it would still read the working directory and can run read-only commands.
* Consequence: not implemented (no documented permission for third-party use of a plan, and running an agent to produce conversational text is out of scope). Use an OpenAI API key.

### Cursor CLI (deferred, unverified)
* Docs: <https://cursor.com/docs/cli/headless>, <https://cursor.com/docs/cli/reference/authentication> — on 2026-12-02 these URLs redirected to an unrelated product's documentation, so Cursor's own text could not be verified.
* Secondary (forum reply, poster not shown as staff): <https://forum.cursor.com/t/inquiry-regarding-official-api-or-commercial-license-for-using-cursors-engine-as-a-backend-component/165063/5> says headless `cursor-agent -p … --output-format text|json` with `CURSOR_API_KEY` is "a supported and intended use of the Cursor SDK", requires a paid plan, and forbids giving third parties access to Cursor under your account.
* Tool execution: Cursor's agent can read files and, with `--force`, modify files and run commands. The application must not enable these merely to generate text.
* Consequence: not implemented now. If Cursor's official docs confirm a text-only mode, an adapter would pass arguments without a shell (`ProcessStartInfo.ArgumentList`), never pass `--force`, run in an empty temporary working directory, enforce timeout, process-tree kill on cancel, output size limits and key redaction.

### DeepSeek (implemented)
* Docs: <https://api-docs.deepseek.com/>, pricing <https://api-docs.deepseek.com/quick_start/pricing>, FAQ <https://api-docs.deepseek.com/faq>.
* OpenAI-compatible Chat Completions with streaming; API key; prepaid top-up balance (no subscription found). HTTP 402 is reported as insufficient balance. Reasoning fields (`reasoning_content`) are never displayed. No built-in prices: cost is shown only from prices the user enters.

### Ollama (implemented)
* Docs: <https://github.com/ollama/ollama/blob/main/docs/openai.md>. OpenAI-compatible `/v1` endpoint on `http://localhost:11434`, no key; plain http accepted only for localhost.

### Custom OpenAI-compatible endpoints (implemented)
* Any server implementing `POST /chat/completions` (and optionally `GET /models`). https required except for localhost; endpoints validated by `EndpointValidator`. Streams that contain no parseable events are reported as a malformed response (switch streaming off if the server does not stream).

## Security considerations common to all adapters
* Keys only in the DPAPI secret store; never in settings, exports, logs, diagnostics or exception text (`SecretRedactor`).
* Provider output is display text only: nothing it returns is executed, written to disk as code, or applied to settings.
* Connection and overall timeouts, a 24 000-character response cap, cancellation, bounded retries: a transient failure before the first token (network, timeout, 5xx, malformed stream, or a Retry-After of at most 5 s) is retried once on the same provider with backoff (500 ms × 2ⁿ + jitter, capped at 4 s), then the optional fallback provider is tried; nothing is retried after text arrived, and authentication, model, balance and bad-request errors are never retried, circuit-breaker cooldown after rate limits or repeated failures.
* The AI Providers page and the Session page state which provider receives session data; switching provider during a session asks for confirmation.

## Real-provider verification status
No API key or local Ollama server was available on the development PC, so **no real provider request has been made**. Parsers, error handling, routing and the UI are covered by deterministic tests with fake HTTP transports. Opt-in real tests exist: set `GDIA_LLM_TESTS=1` plus the provider's key environment variable (see `tests/IntegrationTests/RealLlmProviderTests.cs`).
