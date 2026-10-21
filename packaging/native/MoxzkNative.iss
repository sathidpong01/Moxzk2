#ifndef StageRoot
  #error StageRoot must point to a new validated native stage produced by build.ps1
#endif
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef BuildMode
  #define BuildMode "Candidate"
#endif

[Setup]
AppId={{B9D07E6C-9A28-40A1-B69F-F6B9F2C95B7E}
AppName=Moxzk Native
AppVersion={#AppVersion}
AppPublisher=Moxzk
DefaultDirName={localappdata}\Programs\Moxzk Native
DefaultGroupName=Moxzk Native
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
OutputDir={#StageRoot}\installer
OutputBaseFilename=Moxzk-Native-{#BuildMode}-Setup-{#AppVersion}
UninstallDisplayIcon={app}\moxzk-native-app.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.17763
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "thai"; MessagesFile: "compiler:Languages\Thai.isl"

[Files]
Source: "{#StageRoot}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageRoot}\stage-manifest.json"; DestDir: "{app}"; Flags: ignoreversion
#if DirExists(StageRoot + "\models")
Source: "{#StageRoot}\models\*"; DestDir: "{localappdata}\Moxzk\models"; Flags: onlyifdoesntexist uninsneveruninstall recursesubdirs createallsubdirs
#endif
#if FileExists(StageRoot + "\prerequisites\vc_redist.x64.exe")
Source: "{#StageRoot}\prerequisites\vc_redist.x64.exe"; Flags: dontcopy
#endif

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "association"; Description: "Offer Moxzk Native in Open with for .mxpr (keep current default)"; Flags: unchecked

[Registry]
Root: HKCU; Subkey: "Software\Classes\.mxpr\OpenWithProgids"; ValueType: string; ValueName: "Moxzk.Native.Project"; ValueData: ""; Flags: uninsdeletevalue; Tasks: association
Root: HKCU; Subkey: "Software\Classes\Moxzk.Native.Project"; ValueType: string; ValueData: "Moxzk Native Project"; Flags: uninsdeletekey; Tasks: association
Root: HKCU; Subkey: "Software\Classes\Moxzk.Native.Project\DefaultIcon"; ValueType: string; ValueData: "{app}\moxzk-native-app.exe,0"; Tasks: association
Root: HKCU; Subkey: "Software\Classes\Moxzk.Native.Project\shell\open\command"; ValueType: string; ValueData: """{app}\moxzk-native-app.exe"" ""%1"""; Tasks: association

[Icons]
Name: "{group}\Moxzk Native"; Filename: "{app}\moxzk-native-app.exe"
Name: "{autodesktop}\Moxzk Native"; Filename: "{app}\moxzk-native-app.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\moxzk-native-app.exe"; Description: "Launch Moxzk Native"; Flags: nowait postinstall skipifsilent

[Code]
function VcRuntimeInstalled: Boolean;
var
  Installed, Major, Minor: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed)
    and (Installed = 1)
    and RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Major', Major)
    and RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Minor', Minor)
    and ((Major > 14) or ((Major = 14) and (Minor >= 44)));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
#if FileExists(StageRoot + "\prerequisites\vc_redist.x64.exe")
var
  ResultCode: Integer;
#endif
begin
  Result := '';
  if VcRuntimeInstalled then exit;
#if FileExists(StageRoot + "\prerequisites\vc_redist.x64.exe")
  ExtractTemporaryFile('vc_redist.x64.exe');
  if not Exec(ExpandConstant('{tmp}\vc_redist.x64.exe'), '/install /passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then begin
    Result := 'Microsoft VC++ x64 runtime provisioning failed. Install the approved offline prerequisite and retry.';
    exit;
  end;
  if ResultCode = 3010 then NeedsRestart := True;
#endif
  if not VcRuntimeInstalled then
    Result := 'Microsoft VC++ x64 runtime 14.44 or newer is required. Provision the approved offline prerequisite and retry. No runtime is downloaded.';
end;
