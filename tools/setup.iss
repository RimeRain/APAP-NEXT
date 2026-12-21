[Setup]
AppId=APAP-NEXT
AppName=APAP NEXT
AppVerName=APAP NEXT
AppVersion={#AppVersion}
AppPublisher=APAP NEXT
AppPublisherURL=https://github.com/xeKapw/APAP-NEXT
VersionInfoVersion={#AppVersion}.0
DefaultDirName={localappdata}\Programs\APAP-NEXT
DisableDirPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\APAP-NEXT.exe
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes
RestartApplications=no

[Languages]
Name: "zhCN"; MessagesFile: "{#LanguageFile}"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\APAP NEXT"; Filename: "{app}\APAP-NEXT.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\APAP NEXT"; Filename: "{app}\APAP-NEXT.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\APAP-NEXT.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,APAP NEXT}"; Flags: nowait postinstall skipifsilent
