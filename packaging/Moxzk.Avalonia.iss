#ifndef AppSource
  #error AppSource must point to a fresh self-contained publish directory
#endif
#ifndef DisplayVersion
  #error DisplayVersion must come from packaging/build.ps1
#endif

[Setup]
AppId={{AC2149F5-D45C-4A62-95FA-58B403E69623}
AppName=Moxzk Avalonia
AppVersion={#DisplayVersion}
AppVerName=Moxzk Avalonia {#DisplayVersion}
AppPublisher=Moxzk
DefaultDirName={localappdata}\Programs\Moxzk Avalonia
DefaultGroupName=Moxzk Avalonia
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
SourceDir=..
OutputDir={#PackageOutput}
OutputBaseFilename={#PackageName}-Setup
SetupIconFile=src\Moxzk.Desktop\Assets\icon.ico
UninstallDisplayIcon={app}\Moxzk.Desktop.exe
LicenseFile=LICENSE
VersionInfoVersion={#FileVersion}
VersionInfoDescription=Moxzk Avalonia development preview
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=no
SetupLogging=yes

[Languages]
Name: "th"; MessagesFile: "compiler:Languages\Thai.isl"

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Moxzk Avalonia"; Filename: "{app}\Moxzk.Desktop.exe"; WorkingDir: "{app}"
