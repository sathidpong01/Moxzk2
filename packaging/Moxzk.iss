#ifndef AppVersion
  #error AppVersion must be supplied by build.ps1
#endif
#ifndef AppNumericVersion
  #error AppNumericVersion must be supplied by build.ps1
#endif

[Setup]
AppId={{74FE278D-74B3-4E79-A439-94BC0141324F}
AppName=Moxzk
AppVersion={#AppVersion}
VersionInfoVersion={#AppNumericVersion}
AppPublisher=Moxzk
DefaultDirName={localappdata}\Programs\Moxzk
DefaultGroupName=Moxzk
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ChangesAssociations=yes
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

[Registry]
Root: HKCU; Subkey: "Software\Classes\.mxpr"; ValueType: string; ValueData: "Moxzk.Project"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\Moxzk.Project"; ValueType: string; ValueData: "Moxzk Project"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Moxzk.Project\DefaultIcon"; ValueType: string; ValueData: "{app}\_internal\resources\icons\file_icon.ico"
Root: HKCU; Subkey: "Software\Classes\Moxzk.Project\shell\open\command"; ValueType: string; ValueData: """{app}\Moxzk.exe"" ""%1"""

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Icons]
Name: "{group}\Moxzk"; Filename: "{app}\Moxzk.exe"
Name: "{autodesktop}\Moxzk"; Filename: "{app}\Moxzk.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Moxzk.exe"; Description: "Launch Moxzk"; Flags: nowait postinstall skipifsilent
