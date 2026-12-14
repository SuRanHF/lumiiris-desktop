; 璃瞳 · LumiIris Studio Windows 标准安装包脚本 (Inno Setup 6)
; 由 GitHub Actions 或本地 ISCC.exe 自动编译，传入以下预处理器参数：
;   /DAppVersion=1.3.6
;   /DSourceDir=..\publish\win-x64-app
;   /DOutputDir=..\publish\installer
;   /DOutputBaseFilename=LumiIrisStudio-v1.3.6-win-x64-Setup

#ifndef AppVersion
  #define AppVersion "1.3.6"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\win-x64-app"
#endif
#ifndef OutputDir
  #define OutputDir "..\publish\installer"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "LumiIrisStudio-v" + AppVersion + "-win-x64-Setup"
#endif

#define AppName "璃瞳 · LumiIris Studio"
#define AppExeName "LumiIrisStudio.exe"
#define AppPublisher "LumiIris Studio"
#define AppURL "https://github.com/SuRanHF/lumiiris-desktop"

[Setup]
; 固定 AppId：确保后续新版本安装包自动原地覆盖升级，不产生重复图标或卸载项
AppId={{7D5D2F1A-6B9E-4C48-9B3C-6E9F2E4D1A88}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} v{#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
; 默认免管理员权限安装到当前用户目录 (%LOCALAPPDATA%\Programs\LumiIrisStudio)，支持按需切管理员安装
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\LumiIrisStudio
DefaultGroupName={#AppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
SetupIconFile=..\src\LumiIris.Desktop\Assets\app_icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
; 原地覆盖升级时自动优雅关闭正在运行的旧版进程，装完后可自动恢复启动
CloseApplications=force
CloseApplicationsFilter={#AppExeName}
RestartApplications=yes
ChangesAssociations=yes

[Languages]
; 若编译机已安装 Inno Setup 简体中文语言包则启用中文，否则自动使用内建英文（避免 CI 缺语言文件报错）
#if FileExists(CompilerPath + "Languages\ChineseSimplified.isl")
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
#else
Name: "english"; MessagesFile: "compiler:Default.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式 / Create a desktop shortcut"; GroupDescription: "快捷方式与文件关联 / Shortcuts & File Associations:"
Name: "assoc_lumi"; Description: "关联 .lumi / .lumiiris 工程包（双击直接打开）"; GroupDescription: "快捷方式与文件关联 / Shortcuts & File Associations:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "BJD 眼珠高精度毫米排版与展示色卡桌面工作台"
Name: "{autodesktop}\璃瞳 · LumiIris"; Filename: "{app}\{#AppExeName}"; Comment: "BJD 眼珠高精度毫米排版与展示色卡桌面工作台"; Tasks: desktopicon

[Registry]
; 使用 HKA：单用户安装自动写入 HKCU（免管理员），全体用户安装自动写入 HKLM
Root: HKA; Subkey: "Software\Classes\.lumi"; ValueType: string; ValueName: ""; ValueData: "LumiIris.ProjectBundle"; Flags: uninsdeletevalue; Tasks: assoc_lumi
Root: HKA; Subkey: "Software\Classes\.lumiiris"; ValueType: string; ValueName: ""; ValueData: "LumiIris.ProjectBundle"; Flags: uninsdeletevalue; Tasks: assoc_lumi
Root: HKA; Subkey: "Software\Classes\LumiIris.ProjectBundle"; ValueType: string; ValueName: ""; ValueData: "璃瞳工程包 (LumiIris Project)"; Flags: uninsdeletekey; Tasks: assoc_lumi
Root: HKA; Subkey: "Software\Classes\LumiIris.ProjectBundle\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"; Tasks: assoc_lumi
Root: HKA; Subkey: "Software\Classes\LumiIris.ProjectBundle\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: assoc_lumi

[Run]
Filename: "{app}\{#AppExeName}"; Description: "立即启动 {#AppName} / Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  UserDataDir: string;
begin
  // 卸载时默认安全保留用户眼珠库与历史工程，避免误删珍贵素材；仅在用户主动确认时清理
  if CurUninstallStep = usPostUninstall then
  begin
    UserDataDir := ExpandConstant('{userappdata}\LumiIrisStudio');
    if DirExists(UserDataDir) then
    begin
      if MsgBox(
        '卸载已完成。是否同时删除本地眼珠库、预设模板与历史工程数据？' + #13#10 +
        '（目录：' + UserDataDir + '）' + #13#10#13#10 +
        '建议选择「否」保留数据，方便日后重装直接恢复。',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(UserDataDir, True, True, True);
      end;
    end;
  end;
end;
