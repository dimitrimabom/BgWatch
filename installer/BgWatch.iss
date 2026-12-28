; Installateur BgWatch (Inno Setup 6)
; Compiler :  ISCC.exe installer\BgWatch.iss              → 64 bits (publish-x64\BgWatch.exe)
;             ISCC.exe /DArch=x86 installer\BgWatch.iss    → 32 bits (publish-x86\BgWatch.exe)
; Même AppId pour les deux : passer de l'une à l'autre remplace l'installation existante.

#ifndef Arch
  #define Arch "x64"
#endif
; BgWatch 3 est écrit en Rust : un seul fichier, aucun runtime à installer.
#if Arch == "x86"
  #define PublishDir "..\publish-x86"
  ; Préfixe différent : les versions <= 2.0.0 de BgWatch ne cherchent que « BgWatch-Setup-* » et ignorent celui-ci.
  #define SetupBase "BgWatch-x86-Setup-"
#else
  #define PublishDir "..\publish-x64"
  #define SetupBase "BgWatch-Setup-"
#endif

#define AppName "BgWatch"
#define AppExe "BgWatch.exe"
#define VerMajor
#define VerMinor
#define VerPatch
#define VerBuild
#expr GetVersionComponents(PublishDir + "\BgWatch.exe", VerMajor, VerMinor, VerPatch, VerBuild)
#define AppVersion Str(VerMajor) + "." + Str(VerMinor) + "." + Str(VerPatch)

[Setup]
AppId={{6F2E4C1A-8B3D-4E7F-9A21-5C0D7B8E9F14}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=altplus
AppPublisherURL=https://www.altplus.dev/
AppSupportURL=https://github.com/dimitrimabom/BgWatch/issues
AppCopyright=© 2026 altplus
VersionInfoCompany=altplus
VersionInfoVersion={#AppVersion}
; Installation par utilisateur : pas de droits administrateur, mises à jour silencieuses possibles.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile=..\assets\BgWatch.ico
OutputDir=..\dist
OutputBaseFilename={#SetupBase}{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
; Mode sombre d'Inno Setup 6.6 ou plus : la fenêtre suit le thème de Windows.
WizardStyle=modern dynamic
WizardBackColor=#f4f6f9
WizardBackColorDynamicDark=#0c1015
WizardImageFile=images\wizard-light-100.bmp,images\wizard-light-125.bmp,images\wizard-light-150.bmp,images\wizard-light-200.bmp
WizardImageFileDynamicDark=images\wizard-100.bmp,images\wizard-125.bmp,images\wizard-150.bmp,images\wizard-200.bmp
WizardSmallImageFile=images\small-light-100.bmp,images\small-light-125.bmp,images\small-light-150.bmp,images\small-light-200.bmp
WizardSmallImageFileDynamicDark=images\small-100.bmp,images\small-125.bmp,images\small-150.bmp,images\small-200.bmp
WizardImageStretch=no
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0
; Langue : celle de Windows (français ou anglais), sans fenêtre de choix si elle est reconnue.
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=auto
CloseApplications=no

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
french.WhatItDoes=BgWatch affiche dans la barre des tâches ce qui tourne dans vos terminaux et dans Claude, avec l'avancement quand c'est possible.
english.WhatItDoes=BgWatch shows in the taskbar what is running in your terminals and in Claude, with progress when available.
french.RemoveSettings=Supprimer aussi vos réglages BgWatch ?
english.RemoveSettings=Also delete your BgWatch settings?

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "{cm:WhatItDoes}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Le démarrage automatique est choisi dans l'appli ; on retire seulement la valeur à la désinstallation.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey

[Run]
; Installation normale : case « Lancer BgWatch » à la fin.
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Mise à jour silencieuse : relancer l'appli automatiquement.
Filename: "{app}\{#AppExe}"; Parameters: "--autostart"; Flags: nowait runasoriginaluser; Check: WizardSilent

[Code]
procedure StopBgWatch();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  StopBgWatch();
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
begin
  StopBgWatch();
  // Retirer le hook BgWatch des réglages de Claude Code (sinon il resterait après la désinstallation).
  Exec(ExpandConstant('{app}\{#AppExe}'), '--remove-claude-hook', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent() then
    if MsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{%USERPROFILE}\.bgwatch'), True, True, True);
end;
