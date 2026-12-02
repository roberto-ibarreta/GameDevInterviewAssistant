<#
.SYNOPSIS
  Compiles installer\GameDevInterviewAssistant.iss with Inno Setup 6 from the output of scripts\publish.ps1,
  then updates SHA256SUMS.txt and release-manifest.json. Optionally test-installs the result per user.

.DESCRIPTION
  Requires Inno Setup 6 (ISCC.exe): https://jrsoftware.org/isinfo.php. When it is missing the script stops with
  exit code 2 and creates nothing. Run scripts\publish.ps1 first.

  -TestInstall installs silently into a temporary folder for the current user, runs the installed app's
  --smoke-test, then uninstalls silently (user data is kept by silent uninstalls; the smoke test uses its own
  throw-away data folder anyway).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -TestInstall
#>
[CmdletBinding()]
param(
    [string]$Runtime = 'win-x64',
    [string]$IsccPath,
    [switch]$TestInstall
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$root = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
Set-Location $root

# In GitHub Actions, failures are also written as ::error annotations (readable without log access).
function Annotate([string]$text) {
    if (-not $env:GITHUB_ACTIONS) { return }
    $t = $text.Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A')
    if ($t.Length -gt 4000) { $t = $t.Substring(0, 4000) }
    Write-Host "::error::$t"
}
function Fail([string]$text, [int]$code = 1) { Write-Host "FAILED: $text" -ForegroundColor Red; Annotate "build-installer.ps1: $text"; exit $code }

# Locate ISCC.exe: parameter, PATH, the default install folders, then the uninstall registry entry.
$iscc = $null
if ($IsccPath) { $iscc = $IsccPath }
if (-not $iscc) { $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue; if ($cmd) { $iscc = $cmd.Source } }
if (-not $iscc) {
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $iscc) {
    $key = Get-ChildItem 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSChildName -like 'Inno Setup 6*' } | Select-Object -First 1
    if ($key) { $loc = (Get-ItemProperty $key.PSPath).InstallLocation; if ($loc -and (Test-Path (Join-Path $loc 'ISCC.exe'))) { $iscc = Join-Path $loc 'ISCC.exe' } }
}
if (-not $iscc -or -not (Test-Path $iscc)) {
    Fail "Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isinfo.php or pass -IsccPath. No installer was built." 2
}

$appProject = 'src\InterviewAssistant.App\InterviewAssistant.App.csproj'
$version = (& dotnet msbuild $appProject -getProperty:Version -nologo).Trim()
$numeric = (& dotnet msbuild $appProject -getProperty:FileVersion -nologo).Trim()
$out = Join-Path $root "artifacts\$version"
$publishDir = Join-Path $out "publish\$Runtime"
if (-not (Test-Path (Join-Path $publishDir 'GameDevInterviewAssistant.exe'))) { Fail "No published build in $publishDir. Run scripts\publish.ps1 first." }
if (Test-Path (Join-Path $publishDir 'portable.marker')) { Fail 'The publish folder contains portable.marker; republish.' }

Write-Host "Compiling installer for $version with $iscc"
& $iscc "/DAppVersion=$version" "/DAppNumericVersion=$numeric" "/DSourceDir=$publishDir" "/DOutputDir=$out" /Qp (Join-Path $root 'installer\GameDevInterviewAssistant.iss')
if ($LASTEXITCODE -ne 0) { Fail "ISCC failed (exit code $LASTEXITCODE)" }
$setup = Join-Path $out "GameDevInterviewAssistant-$version-$Runtime-setup.exe"
if (-not (Test-Path $setup)) { Fail "ISCC reported success but $setup is missing" }

$smoke = $null
if ($TestInstall) {
    $dir = Join-Path $env:TEMP ("gdia-install-test-" + [guid]::NewGuid().ToString('N'))
    Write-Host "Test install into $dir"
    $p = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/NOICONS', "/DIR=`"$dir`"", "/LOG=`"$dir.install.log`"" -PassThru -Wait
    if ($p.ExitCode -ne 0) { Fail "silent install failed (exit code $($p.ExitCode)); see $dir.install.log" }
    $result = Join-Path $env:TEMP ("gdia-smoke-result-" + [guid]::NewGuid().ToString('N') + '.txt')
    $app = Start-Process (Join-Path $dir 'GameDevInterviewAssistant.exe') -ArgumentList '--smoke-test', "`"$result`"" -PassThru
    if (-not $app.WaitForExit(120000)) { $app.Kill(); Fail 'installed app smoke test timed out' }
    $smoke = if (Test-Path $result) { (Get-Content $result -Raw -Encoding UTF8).Trim() } else { "no result (exit code $($app.ExitCode))" }
    Remove-Item $result -ErrorAction SilentlyContinue
    Write-Host "  installed app: $smoke"
    $uninstaller = Get-ChildItem $dir -Filter 'unins*.exe' | Select-Object -First 1
    if ($uninstaller) { Start-Process $uninstaller.FullName -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
    Get-ChildItem $env:TEMP -Directory -Filter 'gdia-smoke-*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $smoke.StartsWith('OK ')) { Fail "installed app smoke test: $smoke" }
}

# Refresh checksums and the manifest's artifact list.
$artifacts = @(Get-ChildItem $out -File | Where-Object { $_.Name -like '*-portable.zip' -or $_.Name -like '*-setup.exe' })
$artifacts | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name } |
    Set-Content -Path (Join-Path $out 'SHA256SUMS.txt') -Encoding ASCII
$manifestPath = Join-Path $out 'release-manifest.json'
if (Test-Path $manifestPath) {
    $m = Get-Content $manifestPath -Raw | ConvertFrom-Json
    $m.artifacts = @($artifacts | ForEach-Object { [ordered]@{ name = $_.Name; bytes = $_.Length; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() } })
    $m | Add-Member -NotePropertyName installer -NotePropertyValue ([ordered]@{ iscc = $iscc; testInstall = $(if ($TestInstall) { $smoke } else { 'not run' }) }) -Force
    $m | ConvertTo-Json -Depth 5 | Set-Content -Path $manifestPath -Encoding UTF8
}
Write-Host "Done: $setup (unsigned)" -ForegroundColor Green
