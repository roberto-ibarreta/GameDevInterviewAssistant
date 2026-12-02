<#
.SYNOPSIS
  Builds a release of GameDev Interview Assistant: runs the tests, publishes a self-contained win-x64 build,
  audits the output for files that must never ship, smoke-tests the published executable, and produces the
  portable ZIP, SHA256SUMS.txt and release-manifest.json under artifacts\<version>\.

.DESCRIPTION
  Nothing is signed (no certificate is configured; see docs/INSTALLATION_GUIDE.md "Code signing").
  The installer is built separately by scripts\build-installer.ps1 (requires Inno Setup 6).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
  powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -SkipTests     # only for re-packaging a tested tree
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SkipTests,
    [int]$WarmStartRuns = 5
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

# WPF's markup compiler records the project path: always build with an upper-case drive letter (see CLAUDE.md).
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$root = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
Set-Location $root

function Step([string]$text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Fail([string]$text) { Write-Host "FAILED: $text" -ForegroundColor Red; exit 1 }
function Invoke-Checked([string]$what, [scriptblock]$block) {
    & $block
    if ($LASTEXITCODE -ne 0) { Fail "$what (exit code $LASTEXITCODE)" }
}

$appProject = 'src\InterviewAssistant.App\InterviewAssistant.App.csproj'
$version = (& dotnet msbuild $appProject -getProperty:Version -nologo).Trim()
if (-not $version) { Fail 'Could not read the version from Directory.Build.props' }
$isPrerelease = $version.Contains('-')
$out = Join-Path $root "artifacts\$version"
$buildBin = Join-Path $root 'artifacts\build\bin\'
$publishDir = Join-Path $out "publish\$Runtime"
$name = "GameDevInterviewAssistant-$version-$Runtime"
Write-Host "GameDev Interview Assistant $version ($Configuration, $Runtime, self-contained)$(if ($isPrerelease) { ' - prerelease' })"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

$testSummary = 'skipped (-SkipTests)'
if (-not $SkipTests) {
    Step 'Running unit and integration tests (opt-in hardware / network tests stay skipped)'
    # Separate output folder so a running copy of the app (locked bin\) does not break the build.
    Invoke-Checked 'build' { dotnet build GameDevInterviewAssistant.slnx -c $Configuration -nodeReuse:false "-p:BaseOutputPath=$buildBin" -v:q -nologo }
    $results = @()
    foreach ($t in 'UnitTests', 'IntegrationTests') {
        $exe = Join-Path $buildBin "$Configuration\net10.0-windows\$t.exe"
        $log = & $exe 2>&1
        $code = $LASTEXITCODE
        $summary = ($log | Select-String 'Total:' | Select-Object -Last 1).Line.Trim()
        Write-Host "  $summary"
        if ($code -ne 0) { $log | Select-String '\[FAIL\]' | ForEach-Object { Write-Host $_.Line -ForegroundColor Red }; Fail "$t failed" }
        $results += $summary
    }
    $testSummary = $results -join '; '
}

Step "Publishing self-contained $Runtime build"
Invoke-Checked 'publish' {
    dotnet publish $appProject -c $Configuration -r $Runtime --self-contained true -o $publishDir -nodeReuse:false -nologo -v:q `
        "-p:BaseOutputPath=$buildBin" -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=en `
        -p:PublishReadyToRun=true
}
& dotnet build-server shutdown | Out-Null

Step 'Auditing the published files'
# Never ship personal data, credentials, local configuration, logs or databases from the build machine.
$forbidden = '*.db', '*.db-wal', '*.db-shm', '*.sqlite', 'settings.json', '*.log', '*.pfx', '*.p12', '*.snk', '*.pem', '*.key',
             '.env', '*.env', 'appsettings.Development.json', 'secrets*', '*.gdiabackup', '*.bak', '*.pdb', 'TestResults', '*.partial'
$bad = foreach ($pattern in $forbidden) { Get-ChildItem $publishDir -Recurse -Force -Filter $pattern -ErrorAction SilentlyContinue }
if ($bad) { $bad | ForEach-Object { Write-Host "  forbidden: $($_.FullName)" -ForegroundColor Red }; Fail 'the publish folder contains files that must not ship' }
$keyLike = Get-ChildItem $publishDir -Recurse -File -Include *.json, *.txt, *.md, *.config, *.xml |
    Select-String -Pattern 'sk-ant-[A-Za-z0-9_-]{10,}', 'sk-[A-Za-z0-9]{32,}', 'AIza[0-9A-Za-z_-]{30,}' -List
if ($keyLike) { $keyLike | ForEach-Object { Write-Host "  key-like text: $($_.Path)" -ForegroundColor Red }; Fail 'possible credentials in published files' }
$exePath = Join-Path $publishDir 'GameDevInterviewAssistant.exe'
if (-not (Test-Path $exePath)) { Fail 'GameDevInterviewAssistant.exe was not published' }
$fileCount = (Get-ChildItem $publishDir -Recurse -File).Count
$publishBytes = (Get-ChildItem $publishDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("  {0} files, {1:N1} MB, no forbidden files" -f $fileCount, ($publishBytes / 1MB))

Step 'Smoke-testing the published executable (throw-away data folder; never touches your data)'
function Invoke-Smoke([string]$exe) {
    $result = Join-Path $env:TEMP ("gdia-smoke-result-" + [guid]::NewGuid().ToString('N') + '.txt')
    $p = Start-Process -FilePath $exe -ArgumentList '--smoke-test', "`"$result`"" -PassThru
    if (-not $p.WaitForExit(120000)) { $p.Kill(); Fail 'the smoke test did not finish within 120 s' }
    if (-not (Test-Path $result)) { Fail "the smoke test wrote no result (exit code $($p.ExitCode))" }
    $text = (Get-Content $result -Raw -Encoding UTF8).Trim()
    Remove-Item $result -Force
    if (-not $text.StartsWith('OK ')) { Fail "smoke test: $text" }
    return $text
}
$smoke = @()
$smoke += Invoke-Smoke $exePath   # first start after publishing (not a true cold boot: the files were just written)
for ($i = 0; $i -lt $WarmStartRuns; $i++) { $smoke += Invoke-Smoke $exePath }
Get-ChildItem $env:TEMP -Directory -Filter 'gdia-smoke-*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
$smoke | ForEach-Object { Write-Host "  $_" }
$warm = @($smoke | Select-Object -Skip 1 | ForEach-Object { if ($_ -match 'process (\d+) ms') { [int]$Matches[1] } } | Sort-Object)
$warmMedian = if ($warm.Count) { $warm[[int][Math]::Floor(($warm.Count - 1) / 2)] } else { $null }

Step 'Building the portable ZIP'
$portable = Join-Path $out "portable\GameDevInterviewAssistant"
New-Item -ItemType Directory -Force $portable | Out-Null
Copy-Item "$publishDir\*" $portable -Recurse
Set-Content -Path (Join-Path $portable 'portable.marker') -Encoding UTF8 -Value 'This file makes GameDev Interview Assistant keep its data in the Data folder next to the app. Delete it to use %LocalAppData%\GameDevInterviewAssistant instead.'
Copy-Item LICENSE, THIRD_PARTY_NOTICES.md, CHANGELOG.md $portable
@"
GameDev Interview Assistant $version (portable, $Runtime)
$(if ($isPrerelease) { "PRERELEASE build for beta testing.`r`n" })
Unzip anywhere you can write to (not C:\Program Files) and run GameDevInterviewAssistant.exe.
Data (settings, database, logs, encrypted API keys) is stored in the Data folder next to the app.
API keys are encrypted with Windows DPAPI for your Windows account: after copying the folder to another
PC or account, enter the keys again.

This build is NOT code-signed. Windows SmartScreen may warn on first start; verify the SHA-256 checksum
from SHA256SUMS.txt before choosing "Run anyway". See docs/INSTALLATION_GUIDE.md.
"@ | Set-Content -Path (Join-Path $portable 'README-PORTABLE.txt') -Encoding UTF8
# The portable copy must start too (marker present; the smoke test still uses a throw-away data folder).
$portableSmoke = Invoke-Smoke (Join-Path $portable 'GameDevInterviewAssistant.exe')
Get-ChildItem $env:TEMP -Directory -Filter 'gdia-smoke-*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path (Join-Path $portable 'Data')) { Remove-Item (Join-Path $portable 'Data') -Recurse -Force }
$zip = Join-Path $out "$name-portable.zip"
# ZipFile (not Compress-Archive, which writes backslash separators in Windows PowerShell 5.1) for spec-conformant entry names.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($portable, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

Step 'Checksums and release manifest'
$artifacts = @(Get-Item $zip) + @(Get-ChildItem $out -File -Filter '*-setup.exe' -ErrorAction SilentlyContinue)
$sums = $artifacts | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
Set-Content -Path (Join-Path $out 'SHA256SUMS.txt') -Value $sums -Encoding ASCII
$exeHash = (Get-FileHash $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{
    product              = 'GameDev Interview Assistant'
    version              = $version
    prerelease           = $isPrerelease
    runtime              = $Runtime
    selfContained        = $true
    configuration        = $Configuration
    builtUtc             = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    sdk                  = (& dotnet --version).Trim()
    signed               = $false
    signingNote          = 'Unsigned: no code-signing certificate is configured.'
    tests                = $testSummary
    smokeTest            = [ordered]@{ firstStart = $smoke[0]; warmStarts = @($smoke | Select-Object -Skip 1); warmProcessMedianMs = $warmMedian; portable = $portableSmoke }
    publishedFiles       = $fileCount
    publishedBytes       = $publishBytes
    executableSha256     = $exeHash
    artifacts            = @($artifacts | ForEach-Object { [ordered]@{ name = $_.Name; bytes = $_.Length; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() } })
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $out 'release-manifest.json') -Encoding UTF8
Remove-Item (Join-Path $out 'portable') -Recurse -Force

Write-Host "`nDone: $out" -ForegroundColor Green
Get-ChildItem $out -File | ForEach-Object { Write-Host ("  {0,-60} {1,10:N0} bytes" -f $_.Name, $_.Length) }
Write-Host "  publish\$Runtime\ (unpacked build; input for scripts\build-installer.ps1)"
