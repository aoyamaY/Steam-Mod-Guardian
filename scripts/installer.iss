[Setup]
AppId={{778EBA40-F2B8-4E14-91B3-786244485AB8}
AppName=Steam Mod Guardian
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Steam Mod Guardian
DefaultGroupName=Steam Mod Guardian
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=SteamModGuardian-{#AppVersion}-win-x64-setup
SetupIconFile=..\Guardian.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\Steam Mod Guardian.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "START-HERE.txt"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Icons]
Name: "{group}\Steam Mod Guardian"; Filename: "{app}\Steam Mod Guardian.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Steam Mod Guardian"; Filename: "{app}\Steam Mod Guardian.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Steam Mod Guardian.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,Steam Mod Guardian}"; Flags: nowait postinstall skipifsilent
