#define AppName "HooligansBot"
#define AppVersion "1.9.23"
#define AppPublisher "Axion"

[Setup]
AppId={{7C46C440-F6FA-4D42-93EA-5CC4EF2A780D}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={code:GetDefaultGameDir}
DisableDirPage=no
UsePreviousAppDir=no
DirExistsWarning=no
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=HooligansBot-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=HooligansBot

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Dirs]
Name: "{app}\BepInEx"; Permissions: users-modify
Name: "{app}\BepInEx\config"; Permissions: users-modify
Name: "{app}\BepInEx\plugins"; Permissions: users-modify

[Files]
Source: "redist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: ShouldInstallBepInEx
Source: "obfuscated\HooligansBot.dll"; DestDir: "{app}\BepInEx\plugins"; Flags: ignoreversion
Source: "obfuscated\SkinPreview.dll"; DestDir: "{app}\BepInEx\plugins"; Flags: ignoreversion
Source: "HooligansBot-Activator.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\HooligansBot License Activator"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\HooligansBot-Activator.ps1"""; WorkingDir: "{app}"

[UninstallDelete]
Type: files; Name: "{app}\BepInEx\config\hooligansbot.key"
Type: files; Name: "{app}\BepInEx\config\hooligansbot.cache"
Type: files; Name: "{app}\BepInEx\config\hooligansbot.cache.tmp"
Type: files; Name: "{app}\BepInEx\plugins\SkinPreview.dll"

[Code]
var
  LicensePage: TInputQueryWizardPage;

function IsMatchingGameDirectory(Directory: String): Boolean;
var
  FindRec: TFindRec;
  GameName: String;
begin
  Result := False;
  if not DirExists(Directory) then
    exit;

  if FindFirst(AddBackslash(Directory) + '*.exe', FindRec) then
  try
    repeat
      if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
      begin
        GameName := ChangeFileExt(FindRec.Name, '');
        if DirExists(AddBackslash(Directory) + GameName + '_Data') then
        begin
          Result := True;
          exit;
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

const
  UninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';

function FindGameDirInUninstallList(RootKey: Integer): String;
var
  Names: TArrayOfString;
  I: Integer;
  DisplayName: String;
  InstallLocation: String;
begin
  Result := '';
  if not RegGetSubkeyNames(RootKey, UninstallKey, Names) then
    exit;

  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    if RegQueryStringValue(RootKey, UninstallKey + '\' + Names[I], 'DisplayName', DisplayName) and
       (CompareText(Trim(DisplayName), 'Hooligansgame') = 0) and
       RegQueryStringValue(RootKey, UninstallKey + '\' + Names[I], 'InstallLocation', InstallLocation) then
    begin
      InstallLocation := RemoveBackslash(Trim(InstallLocation));
      if IsMatchingGameDirectory(InstallLocation) then
      begin
        Result := InstallLocation;
        exit;
      end;
    end;
  end;
end;

function DetectGameDirectory: String;
begin
  Result := FindGameDirInUninstallList(HKLM32);
  if Result <> '' then exit;
  Result := FindGameDirInUninstallList(HKLM64);
  if Result <> '' then exit;
  Result := FindGameDirInUninstallList(HKCU);
  if Result <> '' then exit;

  Result := ExpandConstant('{autopf32}\Hooligansgame');
  if IsMatchingGameDirectory(Result) then exit;
  Result := ExpandConstant('{autopf}\Hooligansgame');
  if IsMatchingGameDirectory(Result) then exit;
  Result := '';
end;

function GetDefaultGameDir(Param: String): String;
begin
  Result := DetectGameDirectory;
  if Result = '' then
    Result := ExpandConstant('{autopf32}\Hooligansgame');
end;

function HasBepInExCore: Boolean;
begin
  Result :=
    FileExists(ExpandConstant('{app}\BepInEx\core\BepInEx.Preloader.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\BepInEx.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\BepInEx.Harmony.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\0Harmony.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\0Harmony20.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\HarmonyXInterop.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\Mono.Cecil.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\Mono.Cecil.Mdb.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\Mono.Cecil.Pdb.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\Mono.Cecil.Rocks.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\MonoMod.RuntimeDetour.dll')) and
    FileExists(ExpandConstant('{app}\BepInEx\core\MonoMod.Utils.dll')) and
    FileExists(ExpandConstant('{app}\winhttp.dll')) and
    FileExists(ExpandConstant('{app}\doorstop_config.ini')) and
    FileExists(ExpandConstant('{app}\.doorstop_version'));
end;

function ShouldInstallBepInEx: Boolean;
begin
  Result := not HasBepInExCore;
end;

function HasValidKeyFormat(Key: String): Boolean;
var
  I: Integer;
  Ch: Char;
begin
  Result := False;
  Key := Uppercase(Trim(Key));
  if Length(Key) <> 23 then
    exit;

  for I := 1 to Length(Key) do
  begin
    Ch := Key[I];
    if (I = 6) or (I = 12) or (I = 18) then
    begin
      if Ch <> '-' then
        exit;
    end
    else if not (((Ch >= 'A') and (Ch <= 'Z')) or
      ((Ch >= '0') and (Ch <= '9'))) then
      exit;
  end;
  Result := True;
end;

procedure InitializeWizard;
begin
  LicensePage := CreateInputQueryPage(
    wpSelectDir,
    'HooligansBot license',
    'Enter your license key',
    'The key is saved in the selected game folder and checked online when the game starts.');
  LicensePage.Add('License key (XXXXX-XXXXX-XXXXX-XXXXX):', False);
  LicensePage.Values[0] := ExpandConstant('{param:KEY|}');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
var
  GameDir: String;
begin
  Result := False;
  if PageID = wpSelectDir then
  begin
    GameDir := RemoveBackslash(WizardDirValue);
    Result := IsMatchingGameDirectory(GameDir) and
      (FileExists(AddBackslash(GameDir) + 'BepInEx\core\BepInEx.dll') or
       not DirExists(AddBackslash(GameDir) + 'BepInEx'));
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if not IsMatchingGameDirectory(WizardDirValue) then
    begin
      MsgBox(
        'Select the Hooligans game folder containing the game executable and its matching _Data folder.',
        mbError,
        MB_OK);
      Result := False;
      exit;
    end;

  end
  else if CurPageID = LicensePage.ID then
  begin
    LicensePage.Values[0] := Uppercase(Trim(LicensePage.Values[0]));
    if not HasValidKeyFormat(LicensePage.Values[0]) then
    begin
      MsgBox(
        'Enter a key in the format XXXXX-XXXXX-XXXXX-XXXXX using uppercase letters and digits.',
        mbError,
        MB_OK);
      Result := False;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ConfigDir: String;
  KeyFile: String;
begin
  if CurStep = ssPostInstall then
  begin
    ConfigDir := ExpandConstant('{app}\BepInEx\config');
    ForceDirectories(ConfigDir);
    KeyFile := AddBackslash(ConfigDir) + 'hooligansbot.key';
    if not SaveStringToFile(KeyFile, Uppercase(Trim(LicensePage.Values[0])) + #13#10, False) then
      RaiseException('The license key could not be saved to the game configuration folder.');
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
    WizardForm.FinishedLabel.Caption :=
      'HooligansBot is installed. Launch Hooligans normally; the plugin will verify your license when the game starts.';
end;
