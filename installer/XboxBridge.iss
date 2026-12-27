; Build: ISCC /DAppVersion=1.2.3 /DSourceDir=C:\path\to\publish XboxBridge.iss
#ifndef AppVersion
  #error Pass /DAppVersion=MAJOR.MINOR.PATCH
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<the publish folder>
#endif

#define AppName "XboxBridge"
#define AppExe "XboxBridge.App.exe"
#define ProjectUrl "https://github.com/AbdulRafay517/XboxBridge"

[Setup]
; Never change AppId: it is how an upgrade finds the installed copy.
AppId={{8F3B6C1E-2D74-4A9B-9E51-C7A04D2F6B38}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#ProjectUrl}
AppSupportURL={#ProjectUrl}/issues
AppUpdatesURL={#ProjectUrl}/releases
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
MinVersion=10.0.22000
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
; Program.cs holds this mutex while XboxBridge runs. Setup and uninstall ask the user to close it first,
; rather than stopping it in the middle of a change to the library.
AppMutex=XboxBridge.Running
SetupIconFile=..\src\XboxBridge.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
OutputBaseFilename={#AppName}-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Messages]
UninstalledAll=%1 was removed.%n%nThe games you added stay in the Xbox app. Your settings and backups are still in %%LOCALAPPDATA%%\XboxBridge.
UninstalledMost=%1 was removed, but some files could not be deleted. You can delete them yourself.%n%nThe games you added stay in the Xbox app. Your settings and backups are still in %%LOCALAPPDATA%%\XboxBridge.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

; An upgrade must not keep files that the new version no longer ships.
[InstallDelete]
Type: files; Name: "{app}\*.dll"; Check: IsOwnFolder
Type: files; Name: "{app}\*.winmd"; Check: IsOwnFolder
Type: files; Name: "{app}\*.pri"; Check: IsOwnFolder
Type: files; Name: "{app}\*.json"; Check: IsOwnFolder
Type: files; Name: "{app}\*.xbf"; Check: IsOwnFolder
; Language folders such as en-us. The uninstaller's own unins* files have no hyphen.
Type: filesandordirs; Name: "{app}\*-*"; Check: IsOwnFolder
Type: filesandordirs; Name: "{app}\Assets"; Check: IsOwnFolder
Type: filesandordirs; Name: "{app}\Features"; Check: IsOwnFolder
Type: filesandordirs; Name: "{app}\Microsoft.UI.Xaml"; Check: IsOwnFolder
Type: filesandordirs; Name: "{app}\Shared"; Check: IsOwnFolder
Type: filesandordirs; Name: "{app}\Shell"; Check: IsOwnFolder

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// The folder can still be changed with /DIR, and then the files in it may not be ours.
function IsOwnFolder: Boolean;
begin
  Result := CompareText(ExpandConstant('{app}'), ExpandConstant('{localappdata}\Programs\{#AppName}')) = 0;
end;

// [InstallDelete] cannot leave files out, and *.exe there would take the uninstaller with it.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Found: TFindRec;
begin
  if (CurStep <> ssInstall) or not IsOwnFolder then
    exit;
  if FindFirst(ExpandConstant('{app}\*.exe'), Found) then
  try
    repeat
      if Pos('unins', Lowercase(Found.Name)) <> 1 then
        DeleteFile(ExpandConstant('{app}\') + Found.Name);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;
