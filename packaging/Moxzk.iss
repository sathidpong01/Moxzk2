#ifndef AppVersion
  #define AppVersion "2.0.1"
#endif

[Setup]
AppId={{74FE278D-74B3-4E79-A439-94BC0141324F}
AppName=Moxzk
AppVersion={#AppVersion}
AppPublisher=Moxzk
DefaultDirName={localappdata}\Programs\Moxzk
DefaultGroupName=Moxzk
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\release
OutputBaseFilename=Moxzk-Setup-{#AppVersion}
SetupIconFile=..\resources\icons\icon.ico
UninstallDisplayIcon={app}\Moxzk.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "thai"; MessagesFile: "compiler:Languages\Thai.isl"

[Files]
Source: "..\dist\Moxzk\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Icons]
Name: "{group}\Moxzk"; Filename: "{app}\Moxzk.exe"
Name: "{autodesktop}\Moxzk"; Filename: "{app}\Moxzk.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Moxzk.exe"; Description: "Launch Moxzk"; Flags: nowait postinstall skipifsilent
