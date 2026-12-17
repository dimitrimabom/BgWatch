; Installateur BgWatch (Inno Setup 6)
; Compiler :  ISCC.exe installer\BgWatch.iss              → 64 bits (publish-x64\BgWatch.exe)
;             ISCC.exe /DArch=x86 installer\BgWatch.iss    → 32 bits (publish-x86\BgWatch.exe)
; Même AppId pour les deux : passer de l'une à l'autre remplace l'installation existante.

#ifndef Arch
  #define Arch "x64"
#endif
; .NET n'est pas embarqué : l'installateur installe le Desktop Runtime de cette version s'il manque.
#define DotNetMajor "10"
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
WizardStyle=modern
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
french.DotNetNotice=BgWatch a besoin de .NET {#DotNetMajor}, qui n'est pas sur ce PC. Il va être téléchargé chez Microsoft (environ 60 Mo) puis installé. Windows vous demandera une autorisation.
english.DotNetNotice=BgWatch needs .NET {#DotNetMajor}, which is not on this PC. It will be downloaded from Microsoft (about 60 MB) and installed. Windows will ask for your permission.
french.DotNetDownloading=Téléchargement de .NET {#DotNetMajor}
english.DotNetDownloading=Downloading .NET {#DotNetMajor}
french.DotNetWait=Cela peut prendre quelques minutes.
english.DotNetWait=This can take a few minutes.
french.DotNetDownloadFailed=.NET {#DotNetMajor} n'a pas pu être téléchargé. Vérifiez votre connexion Internet puis relancez l'installation.
english.DotNetDownloadFailed=.NET {#DotNetMajor} could not be downloaded. Check your Internet connection and run the installer again.
french.DotNetBadSignature=Le fichier .NET téléchargé n'est pas signé par Microsoft. Il n'a pas été exécuté.
english.DotNetBadSignature=The downloaded .NET file is not signed by Microsoft. It was not run.
french.DotNetInstallFailed=.NET {#DotNetMajor} n'a pas été installé (autorisation refusée ou installation interrompue). Relancez l'installation de BgWatch, ou installez « .NET Desktop Runtime {#DotNetMajor} » depuis https://dotnet.microsoft.com/download
english.DotNetInstallFailed=.NET {#DotNetMajor} was not installed (permission denied or setup interrupted). Run the BgWatch installer again, or install ".NET Desktop Runtime {#DotNetMajor}" from https://dotnet.microsoft.com/download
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

function DotNetRoot(): String;
begin
#if Arch == "x86"
  Result := ExpandConstant('{commonpf32}\dotnet');
#else
  // Sur Windows ARM64, le .NET x64 vit dans un sous-dossier.
  if IsArm64 then
    Result := ExpandConstant('{commonpf64}\dotnet\x64')
  else
    Result := ExpandConstant('{commonpf64}\dotnet');
#endif
end;

function HasDotNet(): Boolean;
var
  Dir: String;
  F: TFindRec;
begin
  Result := False;
  Dir := DotNetRoot() + '\shared\Microsoft.WindowsDesktop.App\';
  if FindFirst(Dir + '{#DotNetMajor}.*', F) then
  try
    repeat
      // Les préversions (10.0.0-rc.1) ne suffisent pas à lancer l'appli ; un dossier vide non plus.
      if (Pos('-', F.Name) = 0) and FileExists(Dir + F.Name + '\System.Windows.Forms.dll') then
        Result := True;
    until Result or not FindNext(F);
  finally
    FindClose(F);
  end;
end;

function SignedByMicrosoft(Path: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "$env:PSModulePath = $PSHOME + ''\Modules''; $s = Get-AuthenticodeSignature -LiteralPath ''' + Path +
    '''; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ''O=Microsoft Corporation'') { exit 0 }; exit 1"',
    '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function InstallDotNet(var NeedsRestart: Boolean): String;
var
  Page: TDownloadWizardPage;
  Path: String;
  Code: Integer;
begin
  Result := '';
  SuppressibleMsgBox(CustomMessage('DotNetNotice'), mbInformation, MB_OK, IDOK);
  Page := CreateDownloadPage(CustomMessage('DotNetDownloading'), CustomMessage('DotNetWait'), nil);
  Page.Clear;
  Page.Add('https://aka.ms/dotnet/{#DotNetMajor}.0/windowsdesktop-runtime-win-{#Arch}.exe', 'dotnet-runtime.exe', '');
  Page.Show;
  try
    try
      Page.Download;
    except
      Log(GetExceptionMessage);
      Result := CustomMessage('DotNetDownloadFailed');
    end;
  finally
    Page.Hide;
  end;
  if Result <> '' then exit;

  Path := ExpandConstant('{tmp}\dotnet-runtime.exe');
  if not SignedByMicrosoft(Path) then
  begin
    Result := CustomMessage('DotNetBadSignature');
    exit;
  end;

  // Seul ce programme de Microsoft demande les droits administrateur ; BgWatch reste installé par utilisateur.
  if not ShellExec('runas', Path, '/install /passive /norestart', '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
    Log('runas failed: ' + SysErrorMessage(Code))
  else if (Code = 3010) or (Code = 1641) then
    NeedsRestart := True;
  if not HasDotNet() then
    Result := CustomMessage('DotNetInstallFailed');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // Avant de fermer BgWatch : si .NET ne s'installe pas, la version en place continue de tourner.
  if not HasDotNet() then
    Result := InstallDotNet(NeedsRestart);
  if Result = '' then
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
