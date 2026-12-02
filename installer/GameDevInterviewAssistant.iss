; Inno Setup 6 script for GameDev Interview Assistant.
; Build with scripts\build-installer.ps1 (it runs scripts\publish.ps1 output through ISCC and passes the defines below).
; STATUS: written against the Inno Setup 6 documentation; NOT yet compiled — Inno Setup was not installed on the
; development PC (see docs/INSTALLATION_GUIDE.md and docs/RELEASE_READINESS_AUDIT.md).
;
; Design:
;  * Per-user install by default (no administrator rights): {localappdata}\Programs\GameDevInterviewAssistant.
;    The user may choose an all-users install (Program Files) in the privileges dialog.
;  * User data (%LocalAppData%\GameDevInterviewAssistant: settings, database, logs, encrypted keys) is separate from
;    the program folder. Upgrades never touch it. Uninstall asks whether to delete it (default: keep).
;  * The app must be closed for upgrade / uninstall (AppMutex = the app's single-instance mutex, plus Restart Manager).
;  * Unsigned unless a signing tool is configured (SignTool, see the commented section). Never commit certificates.

#ifndef AppVersion
  #error AppVersion must be defined (ISCC /DAppVersion=0.9.0-beta.1 ...). Use scripts\build-installer.ps1.
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir must point at the self-contained publish folder (artifacts\<version>\publish\win-x64).
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "GameDev Interview Assistant"
#define AppExe "GameDevInterviewAssistant.exe"
#define AppDataFolder "GameDevInterviewAssistant"

[Setup]
; Never change AppId: it identifies the installation for upgrades and uninstall.
AppId={{6F1C2B9E-4D7A-4C3E-9B8F-2A5D6E7F8C91}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=GameDev Interview Assistant contributors
VersionInfoVersion={#AppNumericVersion}
VersionInfoProductVersion={#AppNumericVersion}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\GameDevInterviewAssistant
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809 or later (WPF on .NET 10; process-loopback capture additionally needs build 20348+, checked at runtime).
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=GameDevInterviewAssistant-{#AppVersion}-win-x64-setup
LicenseFile=..\LICENSE
SetupIconFile=..\src\InterviewAssistant.App\Resources\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\GameDevInterviewAssistant.SingleInstance
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
; Code signing (optional). Configure a sign tool in the Inno Setup IDE or pass /S"gdia=signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 /a $f"
; to ISCC, then uncomment. Keep certificates and passwords out of the repository.
; SignTool=gdia
; SignedUninstaller=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; The publish folder is self-contained (includes the .NET runtime). The portable marker must never be installed:
; it would move user data into the program folder.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "portable.marker,Data\*,*.pdb,*.log,*.db,settings.json"
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// Uninstall keeps user data unless the user explicitly asks to delete it. Silent uninstalls always keep it.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\{#AppDataFolder}');
    if DirExists(DataDir) and not UninstallSilent then
    begin
      if MsgBox('Also delete your GameDev Interview Assistant data?' + #13#10#13#10 +
                'This removes settings, session history, transcripts, profiles, knowledge base, logs and stored API keys in:' + #13#10 +
                DataDir + #13#10#13#10 +
                'Choose No to keep them (for example to reinstall later). Make a backup first if unsure.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        if not DelTree(DataDir, True, True, True) then
          MsgBox('Some files could not be deleted. You can remove the folder manually:' + #13#10 + DataDir, mbInformation, MB_OK);
      end;
    end;
  end;
end;
