# Dependency and license audit

Audit date: **2026-12-02**, for release 0.9.0-beta.1. Rerun the commands below before every release, and
update this file and `THIRD_PARTY_NOTICES.md`.

## Method

```powershell
dotnet list GameDevInterviewAssistant.slnx package --vulnerable --include-transitive
dotnet list GameDevInterviewAssistant.slnx package --deprecated
dotnet list GameDevInterviewAssistant.slnx package --outdated
dotnet list src/InterviewAssistant.App/InterviewAssistant.App.csproj package --include-transitive --format json > pkgs.json
python scripts/generate-notices.py pkgs.json        # regenerates THIRD_PARTY_NOTICES.md; stops on a license needing review
```

License data comes from each package's `.nuspec` in the NuGet cache: the SPDX expression, or the bundled
license file for ToolGood.Words.Pinyin (MIT, checked by hand). Advisory data comes from the NuGet advisory
database used by the .NET SDK (10.0.404).

## Results

| Check | Result |
|---|---|
| Known vulnerabilities (direct and transitive, all 12 projects) | **None** |
| Deprecated packages | **None** |
| Packages shipped with the app | 55 (8 direct, 47 transitive), plus the self-contained .NET 10.0.15 runtime |
| Licenses of shipped packages | MIT (45, incl. ToolGood.Words.Pinyin via its bundled license file), Apache-2.0 (10). No copyleft, no unknown or missing licenses. |
| Apache-2.0 NOTICE files | None shipped by any of these packages |
| Bundled fonts / models / third-party docs | None. PDF export embeds subsets of fonts installed on the user's PC, only when the font permits embedding. |

### Fixed during this audit
* `System.Security.Cryptography.Pkcs` 8.0.1 (transitive, via PDFsharp) had advisories **GHSA-846f-f764-76mx
  (high)** and **GHSA-2fmv-rv2c-59x7**. It is pinned to 10.0.15 in `Directory.Packages.props` (with a
  comment); the solution builds with 0 warnings.

### Updates available, deliberately not taken for this beta

| Package | Current | Available | Decision |
|---|---|---|---|
| Microsoft.Extensions.Hosting, .Logging.Abstractions, Microsoft.Data.Sqlite, System.Speech, System.Security.Cryptography.ProtectedData / .Pkcs | 10.0.15 | 11.0.0 | Stay on 10.0.x servicing to match the .NET 10 LTS target (`global.json`). Take 10.0.x patches. |
| Serilog.Extensions.Hosting | 10.0.0 | 11.0.0 | Same reason |
| PDFsharp | 6.2.4 | 6.5.0 | Minor update. Defer until after beta; re-run the PDF/CJK export tests when updating. |

## Shipped packages by license

| License | Packages |
|---|---|
| MIT | AvalonEdit, CommunityToolkit.Mvvm, DocumentFormat.OpenXml (+ .Framework), Microsoft.Data.Sqlite (+ .Core), Microsoft.Extensions.* (28 packages incl. AI.Abstractions), NAudio (+ .Core, .Midi, .Wasapi, .WinMM), PDFsharp, System.Numerics.Tensors, System.Speech, ToolGood.Words.Pinyin, WPF-UI (+ .Abstractions) |
| Apache-2.0 | Anthropic (official C# SDK; versions before 13.0.0 were MIT), PdfPig, Serilog, Serilog.Extensions.Hosting, Serilog.Extensions.Logging, Serilog.Sinks.File, SQLitePCLRaw.* (4) |
| Public domain | SQLite (native library inside SQLitePCLRaw.lib.e_sqlite3) |

The per-package table with versions, authors and project URLs, and the full license texts, are in
[THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md). It ships in the portable ZIP and the installer.

## Test-only dependencies (not shipped)

xunit.v3 (Apache-2.0), Microsoft Testing Platform (MIT), PdfPig (also used in tests to read exported PDFs).
`scripts/publish.ps1` publishes only the App project.

## Policy

* Versions live only in `Directory.Packages.props` (central package management).
* A new dependency needs an MIT, Apache-2.0, BSD or similarly permissive license. `generate-notices.py`
  refuses anything else until it is reviewed.
* Do not bundle proprietary models, fonts or documentation without permission.
* Re-run the vulnerability check before every release. A high or critical advisory in a shipped package is
  a release blocker.
