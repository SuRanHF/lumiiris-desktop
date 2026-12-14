# 04 · 单仓双分支全自动发布、安装包构建与更新协议

本文档说明桌面端的 **单仓库双分支全自动 CI/CD 发布体系**、Inno Setup 标准安装包与绿色便携单文件双产物构建方法、Gitee 自动镜像同步机制，以及更新清单与公告协议。

## 1. 单仓库双分支发布架构

日常开发与发布只需维护 **`SuRanHF/lumiiris-desktop`** 这一个主仓库，由 GitHub Actions（`.github/workflows/release-desktop.yml`）全自动完成构建、校验、发版与 Gitee 镜像同步：

| 分支 / 触发方式 | 通道 | 发布目标 | Gitee 自动同步 |
| :--- | :--- | :--- | :--- |
| 推送到 **`dev`** 分支 / `v*-beta.*` 标签 / 手动选 `beta` | 测试通道 (`beta`) | 覆盖更新本仓库唯一滚动预发布 **`beta-latest`（Pre-release）**，不刷屏正式版本列表 | 自动同步 `desktop-version.json` / `notices.json` 至 Gitee `wanoujj/lumiiris-desktop-releases` 的 **`dev`** 分支 |
| 推送正式标签 **`vX.Y.Z`** / 手动选 `official` | 正式通道 (`official`) | 发布本仓库正式 **GitHub Release (`vX.Y.Z`, Latest)**，同步写回 `main` 分支清单 | 自动同步 `desktop-version.json` / `notices.json` / `README.md` 与 `vX.Y.Z` 标签至 Gitee **`main`** 分支 |

> **如何配置 Gitee 自动同步**：推荐在本仓库 **Settings → Secrets and variables → Actions** 中配置 `GITEE_TOKEN`（Gitee 私人令牌，走 443 端口 HTTPS，避免海外 Runner 连 Gitee 22 端口被跨境拦截）；同时也兼容 `GITEE_SSH_KEY`（SSH 3 次重试），两者均未配置或遇到跨境网络波动时不影响 GitHub Release 正常发布。

## 2. 双发行形态（Setup 标准安装包 + Portable 便携单文件）

每次自动发布同时产出两个 Windows x64 安装产物：

1. **标准安装包 `LumiIrisStudio-v<ver>-win-x64-Setup.exe`（主力推荐）**
   - 由 `installer/LumiIrisStudio.iss`（Inno Setup 6）封装平铺自包含目录并通过 `LZMA2` 极限压缩而成；
   - 默认以当前用户权限装入 `%LOCALAPPDATA%\Programs\LumiIrisStudio`（免 UAC 管理员弹窗），固定 `AppId` 支持后续新版原地覆盖升级；
   - 自动注册桌面快捷方式、开始菜单与 `.lumi` / `.lumiiris` 工程包双击关联；卸载时默认保留 `%APPDATA%\LumiIrisStudio` 中的眼珠库与工程数据；
   - 运行时无单文件临时目录自解压开销，启动更快且大幅降低安全软件误报。
2. **便携单文件版 `LumiIrisStudio-v<ver>-win-x64-Portable.exe`**
   - 免安装压缩单文件版，适合拷贝在 U 盘或打印店电脑上临时双击运行。

## 3. 本地手动编译命令

```powershell
# 1. 构建前端 WebUI（输出至 src/LumiIris.Desktop/wwwroot）
Push-Location src\LumiIris.WebUi
npm ci
npm run build
Pop-Location

# 2. 运行全量单元测试
dotnet test LumiIrisStudio.slnx -c Release

# 3. 发布平铺目录并用 Inno Setup 编译标准安装包
dotnet publish src\LumiIris.Desktop\LumiIris.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false `
  -o publish\win-x64-app

& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" `
  /DAppVersion=1.3.6 `
  /DSourceDir="$PWD\publish\win-x64-app" `
  /DOutputDir="$PWD\publish\dist" `
  installer\LumiIrisStudio.iss

# 4. 发布绿色便携单文件版
dotnet publish src\LumiIris.Desktop\LumiIris.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o publish\win-x64-portable
```

## 4. 版本清单与横栏公告协议

- **`desktop-version.json`**：
  - `versionCode` 推算规则：`Major * 100 + Minor * 10 + Patch`（如 `1.3.6` 对应 `136`）；
  - `windowsInstallerUrl` 指向本仓库 Release 的 `Setup.exe`，`fallbackWindowsUrl` 自动填入 `ghfast.top` 国内加速直链（主链路较慢时客户端自动切换重试，同样强制 SHA-256 校验）；
  - `externalPageUrl` 与 `accessCode` 保留天翼云盘备用下载通道。
- **`notices.json`**：
  - 顶部单行横栏公告展示最新未读条目，建议标题 + 正文总字数控制在 65 个汉字以内避免截断。
- **测试通道体验方式**：
  - 在软件 **设置 → 开发者自定义更新源** 中将地址改为 `https://gitee.com/wanoujj/lumiiris-desktop-releases/tree/dev` 或 `https://github.com/SuRanHF/lumiiris-desktop/tree/dev`，即可直接检测并一键升级至 `dev` 滚动测试版。
