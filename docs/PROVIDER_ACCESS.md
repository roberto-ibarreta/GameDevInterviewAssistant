# AI provider access

Superseded by [AI_PROVIDER_COMPATIBILITY.md](AI_PROVIDER_COMPATIBILITY.md) (re-checked 2026-12-02), which
covers authentication, subscription eligibility, billing, streaming, tool execution, security and
implementation status for every provider and subscription integration.

Short version: the app uses API keys (or a local keyless Ollama server) only. Consumer subscriptions
(Claude, ChatGPT/Codex, Cursor) are not used: never signed in with, read, stored or relayed.
