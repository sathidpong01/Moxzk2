#ifndef AppSource
  #error AppSource must point to a fresh self-contained publish directory
#endif
#ifndef DisplayVersion
  #error DisplayVersion must come from packaging/build.ps1
#endif
#ifndef AppProduct
  #error AppProduct must come from packaging/build.ps1
#endif

[Setup]
AppId={{AC2149F5-D45C-4A62-95FA-58B403E69623}
AppName={#AppProduct}
AppVersion={#DisplayVersion}
AppVerName={#AppProduct} {#DisplayVersion}
AppPublisher=Moxzk
DefaultDirName={localappdata}\Programs\Moxzk Avalonia
DefaultGroupName={#AppProduct}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
SourceDir=..
OutputDir={#PackageOutput}
OutputBaseFilename={#PackageName}-Setup
SetupIconFile=src\Moxzk.Desktop\Assets\icon.ico
UninstallDisplayIcon={app}\Moxzk.Desktop.exe
UninstallDisplayName={#AppProduct}
LicenseFile=LICENSE
VersionInfoVersion={#FileVersion}
VersionInfoDescription={#AppProduct} Setup
VersionInfoProductName={#AppProduct}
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
Name: "{userprograms}\{#AppProduct}"; Filename: "{app}\Moxzk.Desktop.exe"; WorkingDir: "{app}"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssDone) and FileExists(ExpandConstant('{userprograms}\{#AppProduct}.lnk')) then
    DeleteFile(ExpandConstant('{userprograms}\Moxzk Avalonia.lnk'));
end;
