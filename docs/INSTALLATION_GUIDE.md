# Installation guide

GameDev Interview Assistant 0.9.0-beta.2 is a **prerelease** for beta testing. It is **not code-signed**.

## Requirements

| | |
|---|---|
| OS | Windows 10 (1809 or later; 22H2 recommended) or Windows 11, x64 |
| Runtime | None: the builds are self-contained and include .NET 10 |
| Disk | About 250 MB unpacked, plus your data |
| Per-application audio capture | Windows build 20348 or later (Windows 11); checked at runtime |
| Cloud features | Internet access and your own API keys (see [AI provider compatibility](AI_PROVIDER_COMPATIBILITY.md)) |

## Option 1: Portable ZIP (available)

`GameDevInterviewAssistant-0.9.0-beta.2-win-x64-portable.zip`

1. Check the download (see [Verify the download](#verify-the-download)).
2. Extract it to a folder you can write to, for example `C:\Tools\GameDevInterviewAssistant`. Do not use
   `C:\Program Files`, because portable mode writes its data next to the app.
3. Run `GameDevInterviewAssistant.exe`. The setup guide opens on first start. You can skip it and reopen it
   later from the Dashboard.

The ZIP contains `portable.marker`. While that file exists, all data (settings, database, logs and encrypted
keys) is stored in `Data\` next to the exe instead of `%LOCALAPPDATA%\GameDevInterviewAssistant\`. Delete
the marker to use the per-user folder instead. API keys are encrypted for your Windows account (DPAPI):
after copying the folder to another PC or user, enter the keys again.

## Option 2: Installer

`GameDevInterviewAssistant-0.9.0-beta.2-win-x64-setup.exe`, built from `installer/GameDevInterviewAssistant.iss`
(Inno Setup 6) by `scripts/build-installer.ps1`. It is built in GitHub Actions (Inno Setup is not installed on the
development PC). There, it was installed silently for the current user, the installed app passed the start-up
smoke test, and it was uninstalled silently (GitHub Actions run 46859424619 (2026-12-02, windows-latest)). The interactive wizard, upgrade over an older
version and the uninstall data prompt have **not** been tried by hand yet. The installer is designed to:

* install per user by default without administrator rights (`%LOCALAPPDATA%\Programs\GameDevInterviewAssistant`),
  or for all users if you choose that in the privileges dialog;
* create a Start-menu entry and, optionally, a desktop shortcut;
* refuse to upgrade or uninstall while the app is running;
* keep your data folder on upgrade;
* on uninstall, ask whether to delete your data (default: **keep**). Silent uninstalls always keep it.

Building it: install [Inno Setup 6](https://jrsoftware.org/isinfo.php), run `scripts/publish.ps1`, then
`scripts/build-installer.ps1 -TestInstall`. The `-TestInstall` switch installs silently into a temporary
folder, smoke-tests the installed app and uninstalls it again.

## Verify the download

Each release folder contains `SHA256SUMS.txt` and `release-manifest.json`. The manifest lists the version,
build time, SDK, test summary, smoke-test results and every artifact's SHA-256. Check a file in PowerShell:

```powershell
Get-FileHash .\GameDevInterviewAssistant-0.9.0-beta.2-win-x64-portable.zip -Algorithm SHA256
```

The hash must match the line in `SHA256SUMS.txt`, and you should get that file from the same trusted place
as the download.

## Windows SmartScreen and antivirus

Because the build is unsigned and new, **Windows SmartScreen will probably show "Windows protected your PC"**
on the first start. If the checksum matches, choose **More info → Run anyway**. Antivirus software may scan
the new files on first start, which makes that start slower (measured 3–4.6 s instead of about 1.2 s on the
build PC). Do not disable SmartScreen or antivirus for this app.

## Code signing

No code-signing certificate is available, so this release is **unsigned**. The release manifest says so
(`"signed": false`). Signing is planned before 1.0:

* Sign `GameDevInterviewAssistant.exe` and the installer with an OV/EV code-signing certificate (or a
  cloud signing service), SHA-256 file digest, RFC 3161 timestamp:
  `signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 /a <file>`.
* Inno Setup: configure a `SignTool` (see the commented lines in the `.iss`) and set `SignedUninstaller=yes`.
* Keep certificates, PFX files and passwords out of the repository. `publish.ps1` fails if `*.pfx`, `*.p12`,
  `*.snk`, `*.pem` or `*.key` files appear in the output.
* SmartScreen reputation builds up over time, even for signed files. Signing does not bypass it, and the app
  never tries to.

## Updates

There is **no automatic update mechanism** in this release, and the app never downloads or runs anything by
itself. To update, download the new version:

* **Portable:** extract the new version over the old folder. Keep `Data\` and `portable.marker`.
* **Installer:** run the new installer. It upgrades in place and keeps your data.

The database is upgraded automatically at the first start of a newer version, with a copy made first (see
[Backup and recovery](BACKUP_AND_RECOVERY.md)). Downgrading is not supported: an older version refuses a
newer database. Restore a backup made with the older version instead.

An in-app update check is deferred. If one is added, it would only *check* a signed release manifest over
HTTPS, show the release notes and open the download page. Installing would always be your decision, and the
check could be switched off.

## Uninstall

* **Portable:** close the app and delete the folder. The `Data\` folder inside it holds your data, so back it
  up first if you want to keep it.
* **Installer:** *Settings → Apps → GameDev Interview Assistant → Uninstall*, then choose whether to delete
  your data.
* To remove the data by hand: `%LOCALAPPDATA%\GameDevInterviewAssistant\` (installed or run from source).

## Building a release from source

```powershell
Set-Location D:\path\to\GameDevInterviewAssistant      # upper-case drive letter (WPF build quirk)
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

`publish.ps1` runs these steps; any failure stops the release:
1. Builds the solution and runs all unit and integration tests. Opt-in hardware and cloud tests stay skipped.
2. Publishes a self-contained, ReadyToRun `win-x64` build.
3. Fails if the output contains databases, settings, logs, certificates, `.env` files, backups or key-like
   strings.
4. Starts the published exe with `--smoke-test`: a throw-away data folder; it opens the database, builds every
   service and the main window, then exits. This runs once cold and five times warm, and again for the
   portable copy.
5. Writes the portable ZIP, `SHA256SUMS.txt` and `release-manifest.json` to `artifacts\<version>\`.

The version is set once, in `Directory.Build.props` (`VersionPrefix` and `VersionSuffix`).

### Releasing with GitHub Actions

`.github/workflows/release.yml` runs the same scripts on a GitHub-hosted Windows runner:

1. Set the version in `Directory.Build.props` and add its section to `CHANGELOG.md`.
2. Push a matching tag, for example `git tag v0.9.0-beta.2 && git push origin v0.9.0-beta.2`.
3. The workflow then:
   - runs the tests;
   - publishes the app and builds the portable ZIP;
   - installs Inno Setup if the runner lacks it, then builds and test-installs the installer;
   - creates a **draft** GitHub Release with the ZIP, installer, `SHA256SUMS.txt` and `release-manifest.json`,
     using the CHANGELOG section as its notes.
4. Review the draft on GitHub, then publish it. Prerelease versions are marked as prereleases.

Changes to `scripts/`, `installer/` or the workflow trigger a dry run on `main`: the same build and checks run,
the files are uploaded as a workflow artifact, and no release is created. You can also start a run from
**Actions → Release → Run workflow**. Signing is not configured yet; see the commented "Sign" step in the
workflow.
