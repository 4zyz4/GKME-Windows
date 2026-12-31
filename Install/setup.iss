; GKME Installer
; Requires Inno Setup 7+  https://jrsoftware.org/isdl.php

#define MyAppName "GKME"
#define MyAppPublisher "4zyz4"
#define MyAppURL ""
#define MyAppExeName "GKME.exe"
; Single source for every icon this script bakes in: the installer exe, the
; uninstaller and the shortcuts all reuse the application icon.
#define MyAppIcon AddBackslash(SourcePath) + "..\icon.ico"

; Build-Installer.ps1 passes the publish folder with /DBuildDir=<absolute path>.
; Without it (e.g. when compiling from the IDE), fall back to the Release output.
#ifndef BuildDir
  #define BuildDir AddBackslash(SourcePath) + "..\bin\Release\net10.0-windows\win-x64\publish"
#endif

; Build-Installer.ps1 selects the target architecture. The installer binary
; stays x64 (which also runs on Arm64 Windows 11 through x64 emulation); the
; directives below decide where the ARM64 payload may be installed.
#ifndef SetupArch
  #define SetupArch "x64"
#endif
#ifndef OutputSuffix
  #define OutputSuffix "_x64"
#endif
#if SetupArch == "arm64"
  #define AllowedArch "arm64"
  #define Install64Arch "arm64"
#else
  ; The x64 build runs under emulation on Windows on Arm, but its bundled
  ; usbip-win2 installer is x64 and can never load there (kernel drivers must
  ; match the OS architecture), so send those machines to the ARM64 package.
  #define AllowedArch "x64compatible and not arm64"
  #define Install64Arch "x64compatible"
#endif

; Read the version straight from the published executable, which is stamped from
; <Version> in GKME.csproj, so no generated .iss include is needed anymore.
#define MyAppVersion GetVersionNumbersString(AddBackslash(BuildDir) + MyAppExeName)
#if MyAppVersion == ""
  #error Could not read the version from the published GKME.exe. Run dotnet publish first or pass /DBuildDir=<publish folder>.
#endif

[Setup]
SetupArchitecture=x64
ArchitecturesAllowed={#AllowedArch}
; 深色外观：强制使用深色主题，并把标题栏/边框也交给样式绘制，避免亮色边框。
WizardStyle=modern dark includetitlebar
AppName=GKME
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\GKME
DefaultGroupName=GKME
UninstallDisplayName=GKME
; Icon shown for GKME in Settings > Apps (falls back to the exe icon).
UninstallDisplayIcon={app}\{#MyAppExeName}
; Icon of Setup.exe and of the uninstaller (Setup icon is copied to the uninstaller).
SetupIconFile={#MyAppIcon}
OutputBaseFilename=GKME_Setup_{#MyAppVersion}{#OutputSuffix}
VersionInfoVersion={#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
ArchitecturesInstallIn64BitMode={#Install64Arch}
; USB/IP 驱动安装需要管理员权限，因此不再提供“仅为我安装”的
; 非提权模式；任何安装都会先经过 UAC 提权。
PrivilegesRequired=admin
; 驱动安装/卸载排障：始终在 %TEMP% 生成 Setup / Uninstall 日志。
SetupLogging=yes
UninstallLogging=yes
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableDirPage=no
DisableFinishedPage=no
CloseApplications=yes
; 安装前必须同意 GPLv3：Inno Setup 会因此插入“许可协议”页；
; 用户选择“我不同意”时安装程序直接退出。路径相对于本 .iss 文件。
LicenseFile=..\LICENSE

[Languages]
; English is listed first on purpose: Inno Setup picks the first entry when the
; user's Windows UI language matches none of the entries below, so English acts
; as the fallback for every unsupported language. Simplified Chinese systems
; ($0804) still get the Chinese translation automatically.
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinese"; MessagesFile: "ChineseSimplified.isl"

; Every message must exist for every language above, otherwise Inno falls back
; to the same key in the first language (english).
[CustomMessages]
english.UpgradingTitle=Upgrading
english.UpgradingDesc=An existing installation v%1 was found.%nIt will be upgraded to v%2.%nClick "Next" to start the upgrade.
english.InstalledTitle=The same or a newer version is installed
english.InstalledDesc=%1 v%2 is already installed.%nClick "Next" to repair the installation.
english.InstallTitle=Ready to install
english.InstallDesc=Setup will install %1 v%2 on your computer.%nClick "Next" to start the installation.
english.NoteOverwrite=Note: Setup will overwrite existing files.
english.NoteRestart=Note: restarting your computer after installation is recommended so the driver works correctly.
english.FinishedUpgrade=%1 v%2 has been upgraded successfully!
english.FinishedRepair=%1 v%2 has been repaired successfully!
english.FinishedInstall=%1 v%2 has been installed successfully!
english.AdminRequired=Installing the USB/IP driver requires administrator rights. Please run Setup again as administrator.
english.UsbipInstallStatus=Installing the USB/IP driver (usbip-win2)...
english.UsbipRebootRequired=The USB/IP driver is installed and takes effect after you restart your computer.
english.UsbipInstallFailed=The USB/IP driver was not installed successfully. Start GKME and follow the prompt to install or repair the driver.

chinese.UpgradingTitle=正在升级
chinese.UpgradingDesc=检测到已安装版本 v%1%n将升级到 v%2%n点击"下一步"开始升级。
chinese.InstalledTitle=已安装相同或更新的版本
chinese.InstalledDesc=%1 v%2 已安装。%n点击"下一步"进行修复。
chinese.InstallTitle=准备安装
chinese.InstallDesc=将在您的计算机上安装 %1 v%2%n点击"下一步"开始安装。
chinese.NoteOverwrite=提示：安装程序将覆盖现有文件。
chinese.NoteRestart=提示：安装完成后，建议重启计算机以确保驱动正常工作。
chinese.FinishedUpgrade=%1 v%2 升级完成！
chinese.FinishedRepair=%1 v%2 修复完成！
chinese.FinishedInstall=%1 v%2 安装完成！
chinese.AdminRequired=安装 USB/IP 驱动需要管理员权限。请以管理员身份重新运行安装程序。
chinese.UsbipInstallStatus=正在安装 USB/IP 驱动（usbip-win2）...
chinese.UsbipRebootRequired=USB/IP 驱动已安装，需要重启电脑后才会生效。
chinese.UsbipInstallFailed=USB/IP 驱动未安装成功。请启动 GKME，按提示安装或修复驱动。

[Files]
Source: "{#BuildDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\icon.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\*.dll"; DestDir: "{app}"; Excludes: "libusb-1.0.dll,libwdi.dll"; Flags: ignoreversion skipifsourcedoesntexist
; AOA runtime: libusb talks to the phone's accessory endpoints; libwdi is
; only needed on x64 to bind the phone to WinUSB on first use.
Source: "{#BuildDir}\libusb-1.0.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\libwdi.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#BuildDir}\*.json"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#BuildDir}\platform-tools\windows\*"; DestDir: "{app}\platform-tools\windows"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "{#BuildDir}\platform-tools\NOTICE.txt"; DestDir: "{app}\platform-tools"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#BuildDir}\web\*"; DestDir: "{app}\web"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "{#BuildDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\GKME"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\icon.ico"
Name: "{autodesktop}\GKME"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\icon.ico"
Name: "{group}\{cm:UninstallProgram,GKME}"; Filename: "{uninstallexe}"; IconFilename: "{app}\icon.ico"

[Run]
; GKME embeds the signed usbip-win2 UDE host controller package (through the
; GKMD sources it compiles in). Install it here, while Setup is already
; elevated, so a fresh install never has to stop at the in-app "USB/IP
; required" prompt. The command is idempotent and only repairs/refreshes an
; existing transport. [Run] cannot inspect the exit code, so the finished
; page probes the transport again with --usbip-status and reports a pending
; reboot or a failed install.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--install-usbip"; StatusMsg: "{cm:UsbipInstallStatus}"; Flags: runhidden waituntilterminated logoutput

[UninstallRun]
; Remove the UDE driver GKME installed (and only that one: GKMD's uninstall
; path checks its own install record and leaves another program's usbip-win2
; package alone). [UninstallRun] runs before the uninstaller deletes {app}.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--uninstall-usbip"; RunOnceId: "RemoveUsbipDriver"; Flags: runhidden waituntilterminated logoutput skipifdoesntexist

[Code]
const
  MyAppName = 'GKME';
  MyAppVersion = '{#MyAppVersion}';

var
  InfoPage: TWizardPage;
  InfoLabel: TNewStaticText;
  InstalledVersion: String;
  IsUpgradeMode: Boolean;
  PageCreated: Boolean;

function GetUninstallKey: String;
var
  Key, Uninstaller: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + MyAppName + '_is1';
  if RegQueryStringValue(HKLM, Key, 'UninstallString', Uninstaller) or
     RegQueryStringValue(HKCU, Key, 'UninstallString', Uninstaller) then
    Result := Key
  else
    Result := '';
end;

function IsAppInstalled: Boolean;
begin
  Result := GetUninstallKey <> '';
end;

function GetInstalledVersion: String;
var
  Key: String;
begin
  Key := GetUninstallKey;
  if Key <> '' then
  begin
    if not RegQueryStringValue(HKLM, Key, 'DisplayVersion', Result) then
      RegQueryStringValue(HKCU, Key, 'DisplayVersion', Result);
  end;
end;

function CompareVersion(const V1, V2: String): Integer;
var
  N1, N2: Integer;
  S1, S2: String;
  C1, C2: Integer;
begin
  S1 := V1;
  S2 := V2;
  
  while (S1 <> '') or (S2 <> '') do
  begin
    C1 := Pos('.', S1);
    C2 := Pos('.', S2);
    
    if C1 = 0 then
    begin
      N1 := StrToIntDef(S1, 0);
      S1 := '';
    end else
    begin
      N1 := StrToIntDef(Copy(S1, 1, C1 - 1), 0);
      Delete(S1, 1, C1);
    end;
    
    if C2 = 0 then
    begin
      N2 := StrToIntDef(S2, 0);
      S2 := '';
    end else
    begin
      N2 := StrToIntDef(Copy(S2, 1, C2 - 1), 0);
      Delete(S2, 1, C2);
    end;
    
    if N1 < N2 then
    begin
      Result := -1;
      Exit;
    end;
    if N1 > N2 then
    begin
      Result := 1;
      Exit;
    end;
  end;
  
  Result := 0;
end;

procedure CreateInfoPage;
var
  Title, Desc: String;
begin
  if PageCreated then exit;
  
  InstalledVersion := GetInstalledVersion;
  
  IsUpgradeMode := (InstalledVersion <> '') and 
                   (CompareVersion(InstalledVersion, MyAppVersion) < 0);
  
  if IsAppInstalled then
  begin
    if IsUpgradeMode then
    begin
      Title := ExpandConstant('{cm:UpgradingTitle}');
      Desc := FmtMessage(CustomMessage('UpgradingDesc'), [InstalledVersion, MyAppVersion]);
    end else
    begin
      Title := ExpandConstant('{cm:InstalledTitle}');
      Desc := FmtMessage(CustomMessage('InstalledDesc'), [MyAppName, InstalledVersion]);
    end;
  end else
  begin
    Title := ExpandConstant('{cm:InstallTitle}');
    Desc := FmtMessage(CustomMessage('InstallDesc'), [MyAppName, MyAppVersion]);
  end;

  InfoPage := CreateCustomPage(wpWelcome, Title, Desc);
  
  InfoLabel := TNewStaticText.Create(InfoPage);
  InfoLabel.Parent := InfoPage.Surface;
  InfoLabel.Top := 80;
  InfoLabel.Width := InfoPage.SurfaceWidth;
  InfoLabel.Height := 60;
  InfoLabel.AutoSize := False;
  InfoLabel.WordWrap := True;
  
  if IsAppInstalled then
    InfoLabel.Caption := ExpandConstant('{cm:NoteOverwrite}')
  else
    InfoLabel.Caption := ExpandConstant('{cm:NoteRestart}');
  
  PageCreated := True;
end;

function EscapePowerShellSingleQuotes(const S: String): String;
var
  I: Integer;
  Ch: String;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    Ch := Copy(S, I, 1);
    if Ch = #39 then
      Result := Result + #39#39
    else
      Result := Result + Ch;
  end;
end;

// Older GKME builds left their bundled adb server running after exit. When
// GKME ran elevated that adb.exe is elevated too, so Inno's Restart Manager
// (CloseApplications) cannot close it and setup stalls on the locked
// platform-tools files. Stop only adb processes whose executable lives under
// the install directory, leaving a user's own Android SDK adb alone.
procedure KillBundledAdb;
var
  Script, AdbRoot: String;
  ResultCode: Integer;
begin
  if DirExists(ExpandConstant('{app}\platform-tools')) or
     DirExists(ExpandConstant('{app}\adb')) then
  begin
    AdbRoot := EscapePowerShellSingleQuotes(ExpandConstant('{app}'));
    Script := '$d = ' + #39 + AdbRoot + #39 + '; ' +
              'Get-Process -Name adb -ErrorAction SilentlyContinue | ' +
              'Where-Object { try { $_.Path.StartsWith($d, [System.StringComparison]::OrdinalIgnoreCase) } catch { $false } } | ' +
              'Stop-Process -Force -ErrorAction SilentlyContinue; ' +
              'Start-Sleep -Milliseconds 300';

    Exec('powershell.exe',
         '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' + Script + '"',
         '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

procedure InitializeWizard;
begin
  // Do not call KillBundledAdb here: {app} is not initialized yet during
  // InitializeWizard, and expanding it raises a runtime error. It runs in
  // PrepareToInstall instead, once the user has chosen the install directory.
  CreateInfoPage;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  KillBundledAdb;
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  KillBundledAdb;
  Result := True;
end;

function InitializeSetup: Boolean;
begin
  Result := IsAdmin;
  if not Result then
    MsgBox(ExpandConstant('{cm:AdminRequired}'), mbError, MB_OK);
end;

function CheckUsbipDriver: Integer;
var
  ResultCode: Integer;
begin
  Result := -1;
  if Exec(ExpandConstant('{app}\{#MyAppExeName}'), '--usbip-status', '',
          SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = InfoPage.ID then
    Result := not IsAppInstalled;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  UsbipStatus: Integer;
begin
  if CurPageID = wpFinished then
  begin
    if IsUpgradeMode then
      WizardForm.FinishedLabel.Caption := FmtMessage(CustomMessage('FinishedUpgrade'), [MyAppName, MyAppVersion])
    else if IsAppInstalled then
      WizardForm.FinishedLabel.Caption := FmtMessage(CustomMessage('FinishedRepair'), [MyAppName, MyAppVersion])
    else
      WizardForm.FinishedLabel.Caption := FmtMessage(CustomMessage('FinishedInstall'), [MyAppName, MyAppVersion]);

    // 驱动安装结果由 GKME 自己查询，避免 [Run] 的退出码被 Inno 忽略。
    UsbipStatus := CheckUsbipDriver;
    if UsbipStatus = 3010 then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10 +
        ExpandConstant('{cm:UsbipRebootRequired}')
    else if (UsbipStatus = 2) or (UsbipStatus = 1) or (UsbipStatus < 0) then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10 +
        ExpandConstant('{cm:UsbipInstallFailed}');
  end;
end;