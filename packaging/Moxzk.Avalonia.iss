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
LicenseFile=packaging\installer-license-th.txt
VersionInfoVersion={#FileVersion}
VersionInfoDescription={#AppProduct} Setup
VersionInfoProductName={#AppProduct}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
ChangesAssociations=yes
SetupLogging=yes

[Languages]
Name: "th"; MessagesFile: "compiler:Languages\Thai.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Only upgrade our registered application folder. Preserve the uninstaller and user projects.
Type: files; Name: "{app}\Moxzk*.exe"; Check: IsMoxzkUpgrade
Type: files; Name: "{app}\createdump.exe"; Check: IsMoxzkUpgrade
Type: files; Name: "{app}\*.dll"; Check: IsMoxzkUpgrade

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppProduct}"; Filename: "{app}\Moxzk.Desktop.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppProduct}"; Filename: "{app}\Moxzk.Desktop.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\Moxzk.Avalonia.Project"; ValueType: string; ValueData: "Moxzk Project"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Moxzk.Avalonia.Project\DefaultIcon"; ValueType: string; ValueData: """{app}\Moxzk.Desktop.exe"",0"
Root: HKCU; Subkey: "Software\Classes\Moxzk.Avalonia.Project\shell\open\command"; ValueType: string; ValueData: """{app}\Moxzk.Desktop.exe"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\.mzk"; ValueType: string; ValueData: "Moxzk.Avalonia.Project"; Flags: uninsdeletekeyifempty; Check: MayAssociate('.mzk')
Root: HKCU; Subkey: "Software\Classes\.moxzk"; ValueType: string; ValueData: "Moxzk.Avalonia.Project"; Flags: uninsdeletekeyifempty; Check: MayAssociate('.moxzk')
Root: HKCU; Subkey: "Software\Classes\.mzk\OpenWithProgids"; ValueType: string; ValueName: "Moxzk.Avalonia.Project"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\Classes\.moxzk\OpenWithProgids"; ValueType: string; ValueName: "Moxzk.Avalonia.Project"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty

[Run]
Filename: "{app}\Moxzk.Desktop.exe"; Description: "{cm:LaunchProgram,{#AppProduct}}"; Flags: nowait postinstall skipifsilent

[Code]
function IsMoxzkUpgrade: Boolean;
var
  Previous: String;
begin
  Result := RegQueryStringValue(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{AC2149F5-D45C-4A62-95FA-58B403E69623}_is1',
    'InstallLocation', Previous) and
    (CompareText(RemoveBackslashUnlessRoot(Previous), ExpandConstant('{app}')) = 0);
end;

function MayAssociate(Ext: String): Boolean;
var
  Existing: String;
begin
  Result := not RegQueryStringValue(HKCU, 'Software\Classes\' + Ext, '', Existing) or
    (Existing = '') or (Existing = 'Moxzk.Avalonia.Project');
end;

procedure RemoveAssociation(Ext: String);
var
  Key, Existing: String;
begin
  Key := 'Software\Classes\' + Ext;
  if RegQueryStringValue(HKCU, Key, '', Existing) and (Existing = 'Moxzk.Avalonia.Project') then
    RegDeleteValue(HKCU, Key, '');
  RegDeleteKeyIfEmpty(HKCU, Key);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then begin
    RemoveAssociation('.mzk');
    RemoveAssociation('.moxzk');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssDone) and FileExists(ExpandConstant('{userprograms}\{#AppProduct}.lnk')) then
    DeleteFile(ExpandConstant('{userprograms}\Moxzk Avalonia.lnk'));
end;
