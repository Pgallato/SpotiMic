; Installateur de SpotiMic (Inno Setup 6). À compiler avec build.ps1, qui fournit AppVersion et SourceDir.
; /DTestBuild produit un installateur « SpotiMic Test », indépendant de la version installée.

#ifndef AppVersion
  #error AppVersion manquant : utiliser installer\build.ps1
#endif
#ifndef SourceDir
  #error SourceDir manquant : utiliser installer\build.ps1
#endif

#ifdef TestBuild
  #define AppName "SpotiMic Test"
  #define AppGuid "7B0D6C0E-52A5-4F0B-9C55-3E1B7A6F9D02"
  #define AppMutexName "SpotiMic_Test_SingleInstance"
#else
  #define AppName "SpotiMic"
  #define AppGuid "C4A1E3B2-8D57-4E36-A9F1-6B2D90E47C15"
  #define AppMutexName "SpotiMic_SingleInstance"
#endif

#define AppExe "SpotiMic.exe"
#define AppUrl "https://github.com/Pgallato/SpotiMic"
#define CableUrl "https://vb-audio.com/Cable/"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Pgallato
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
VersionInfoVersion={#AppVersion}

; Installation pour l'utilisateur courant, sans droits administrateur.
; Le dossier n'est pas proposé : settings.json est écrit à côté de l'exécutable, il doit rester modifiable.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes

; Capture audio par processus : Windows 10 2004 minimum
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; Mise à jour : ferme SpotiMic s'il est ouvert
CloseApplications=yes
RestartApplications=no

SetupIconFile=..\SpotiMic\app.ico
UninstallDisplayIcon={app}\{#AppExe}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename={#StringChange(AppName, " ", "-")}-Setup-{#AppVersion}

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,settings.json"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{#CableUrl}"; Description: "Télécharger VB-Audio Virtual Cable (requis, non détecté)"; Flags: shellexec postinstall nowait skipifsilent; Check: CableMissing
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: postinstall nowait skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function CableMissing: Boolean;
begin
  Result := not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\VBAudioVACMME');
end;

{ La désinstallation ne peut pas supprimer des fichiers en cours d'utilisation : demande de quitter SpotiMic. }
function InitializeUninstall: Boolean;
begin
  Result := True;
  while Result and CheckForMutexes('{#AppMutexName}') do
    Result := SuppressibleMsgBox(
      '{#AppName} est en cours d''exécution.' + #13#10 +
      'Clic droit sur son icône près de l''horloge, puis « Quitter », avant de réessayer.',
      mbError, MB_RETRYCANCEL, IDCANCEL) = IDRETRY;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, SettingsFile: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  { « Lancer avec Windows » est inscrit par l'application : retiré seulement s'il vise cette installation. }
  if RegQueryStringValue(HKCU, RunKey, '{#AppName}', Command) and
     (Pos(Lowercase(ExpandConstant('{app}\{#AppExe}')), Lowercase(Command)) > 0) then
    RegDeleteValue(HKCU, RunKey, '{#AppName}');

  SettingsFile := ExpandConstant('{app}\settings.json');
  if FileExists(SettingsFile) and
     (SuppressibleMsgBox('Supprimer aussi les réglages de {#AppName} ?',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
  begin
    DeleteFile(SettingsFile);
    RemoveDir(ExpandConstant('{app}'));
  end;
end;
