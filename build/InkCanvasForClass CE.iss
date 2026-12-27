; 脚本由 Inno Setup 脚本向导生成。
; 有关创建 Inno Setup 脚本文件的详细信息，请参阅帮助文档！

#define MyAppName "InkCanvasForClass CE"
#define MyAppVersion "1.7.18.1"
#define MyAppRuntimeArch "x64"
#define MyAppPublisher "CJK_mkp"
#define MyAppURL "https://inkcanvasforclass.github.io"
#define MyAppExeName "InkCanvasForClass.exe"
#define MyAppAssocName MyAppName + ""
#define MyAppAssocExt ".exe"
#define MyAppAssocKey StringChange(MyAppAssocName, " ", "") + MyAppAssocExt

[Setup]
; 注意：AppId 的值唯一标识此应用程序。不要在其他应用程序的安装程序中使用相同的 AppId 值。
; (若要生成新的 GUID，请在 IDE 中单击 "工具|生成 GUID"。)
AppId={{CA801226-FD02-4C78-BCF8-753B38E70CB3}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
;AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
#if LowerCase(MyAppRuntimeArch) == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#elif LowerCase(MyAppRuntimeArch) == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#endif
DefaultDirName={localappdata}\{#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
ChangesAssociations=yes
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=LICENSE
; 取消注释以下行以在非管理员安装模式下运行 (仅为当前用户安装)。
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=.
OutputBaseFilename=InkCanvasForClass CE Setup
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Languages\EnglishBritish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "dotnet10"; Description: "下载并安装 .NET 10 Desktop Runtime (运行本程序所需)"; GroupDescription: "运行时组件:"; Flags: unchecked

[Files]
Source: "release\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; 注意：不要在任何共享系统文件上使用 "Flags: ignoreversion" 

[Registry]
Root: HKA; Subkey: "Software\Classes\{#MyAppAssocExt}\OpenWithProgids"; ValueType: string; ValueName: "{#MyAppAssocKey}"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\{#MyAppAssocKey}"; ValueType: string; ValueName: ""; ValueData: "{#MyAppAssocName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#MyAppAssocKey}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\{#MyAppAssocKey}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:ProgramOnTheWeb,{#MyAppName}}"; Filename: "{#MyAppURL}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DownloadPage: TDownloadWizardPage;

function GetDotNet10DownloadUrl: String;
begin
  if CompareText('{#MyAppRuntimeArch}', 'x64') = 0 then
    Result := 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe'
  else if CompareText('{#MyAppRuntimeArch}', 'arm64') = 0 then
    Result := 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-arm64.exe'
  else
    Result := 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x86.exe';
end;

function GetDotNet10InstallerName: String;
begin
  if CompareText('{#MyAppRuntimeArch}', 'x64') = 0 then
    Result := 'windowsdesktop-runtime-10.0-win-x64.exe'
  else if CompareText('{#MyAppRuntimeArch}', 'arm64') = 0 then
    Result := 'windowsdesktop-runtime-10.0-win-arm64.exe'
  else
    Result := 'windowsdesktop-runtime-10.0-win-x86.exe';
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  if CurPageID = wpReady then
  begin
    if IsTaskSelected('dotnet10') then
    begin
      WizardForm.StatusLabel.Caption := '正在下载 .NET 10 Desktop Runtime...';
      WizardForm.StatusLabel.Visible := True;
      DownloadPage.Clear;
      DownloadPage.Add(
        GetDotNet10DownloadUrl,
        GetDotNet10InstallerName, '');
      DownloadPage.Show;
      try
        try
          DownloadPage.Download;
        except
          if DownloadPage.AbortedByUser then
            Log('Aborted by user.')
          else
          begin
            Error := Format('%s: %s', [DownloadPage.LastBaseNameOrUrl, GetExceptionMessage]);
            SuppressibleMsgBox(AddPeriod(Error), mbCriticalError, MB_OK, IDOK);
          end;
          Result := False;
          Exit;
        end;
      finally
        DownloadPage.Hide;
        WizardForm.StatusLabel.Visible := False;
      end;
    end;
  end;
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  DotNetInstallerPath: String;
  LaunchSucceeded: Boolean;
  InstallFailed: Boolean;
begin
  if CurStep = ssPostInstall then
  begin
    if IsTaskSelected('dotnet10') then
    begin
      DotNetInstallerPath := ExpandConstant(Format('{tmp}\%s', [GetDotNet10InstallerName]));
      if FileExists(DotNetInstallerPath) then
      begin
        WizardForm.StatusLabel.Caption := '正在安装 .NET 10 Desktop Runtime...';
        WizardForm.StatusLabel.Visible := True;
        Log('Installing .NET 10 Desktop Runtime...');
        ResultCode := 0;
        if IsAdminInstallMode then
        begin
          LaunchSucceeded := Exec(DotNetInstallerPath, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
          Log(Format('Installation completed via Exec (launched=%d, code=%d)', [Ord(LaunchSucceeded), ResultCode]));
          InstallFailed := (not LaunchSucceeded) or ((ResultCode <> 0) and (ResultCode <> 3010) and (ResultCode <> 1641));
        end
        else
        begin
          { ShellExec only sets ResultCode to a Win32 error when it returns False; it does not return the child process exit code. }
          LaunchSucceeded := ShellExec('runas', DotNetInstallerPath, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
          Log(Format('Installation completed via ShellExec (launched=%d, error=%d)', [Ord(LaunchSucceeded), ResultCode]));
          InstallFailed := not LaunchSucceeded;
        end;
        WizardForm.StatusLabel.Visible := False;
        DeleteFile(DotNetInstallerPath);
        if InstallFailed then
        begin
          SuppressibleMsgBox(
            Format('未能完成 .NET 10 Desktop Runtime 安装（错误码: %d）。首次启动程序时仍会自动尝试安装运行时。', [ResultCode]),
            mbError, MB_OK, IDOK);
        end;
      end;
    end;
  end
end;
