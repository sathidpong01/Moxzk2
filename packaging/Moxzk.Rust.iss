#ifndef Payload
  #error Payload must be the verified Rust package directory
#endif

[Setup]
AppId={{4304D29F-DA9D-4179-84F9-4851B37F03EA}
AppName=Moxzk Rust
AppVersion={#DisplayVersion}
VersionInfoVersion={#FileVersion}
AppPublisher=Moxzk
DefaultDirName={localappdata}\Programs\Moxzk Rust
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename={#PackageName}-Setup
SetupIconFile={#Payload}\Moxzk.ico
UninstallDisplayIcon={app}\versions\{#DisplayVersion}\Moxzk.ico
Compression=lzma2/normal
SolidCompression=yes
DisableProgramGroupPage=yes
ChangesAssociations=yes

[Languages]
Name: "th"; MessagesFile: "compiler:Languages\\Thai.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "association"; Description: "Register Moxzk Rust as an app that can open .mzk projects"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}\versions\{#DisplayVersion}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Moxzk Rust"; Filename: "{app}\versions\{#DisplayVersion}\moxzk.exe"; IconFilename: "{app}\versions\{#DisplayVersion}\Moxzk.ico"; WorkingDir: "{app}\versions\{#DisplayVersion}"

[Registry]
Root: HKCU; Subkey: "Software\Classes\.mzk\OpenWithProgids"; ValueType: none; ValueName: "Moxzk.Rust.Project"; Flags: uninsdeletevalue; Tasks: association
Root: HKCU; Subkey: "Software\Classes\Moxzk.Rust.Project"; ValueType: string; ValueData: "Moxzk project"; Flags: uninsdeletekey; Tasks: association
Root: HKCU; Subkey: "Software\Classes\Moxzk.Rust.Project\DefaultIcon"; ValueType: string; ValueData: "{app}\versions\{#DisplayVersion}\Moxzk.ico"; Tasks: association
Root: HKCU; Subkey: "Software\Classes\Moxzk.Rust.Project\shell\open\command"; ValueType: string; ValueData: """{app}\versions\{#DisplayVersion}\moxzk.exe"" ""%1"""; Tasks: association
