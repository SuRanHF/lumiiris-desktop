# 04 · 编译打包、发行通道与更新清单协议

本文档说明桌面端单文件构建方式、源码仓与发行仓的隔离策略，以及客户端内置更新检查与顶部横栏公告的 JSON 协议格式。

## 1. 源码仓与发行仓隔离设计

| 仓库 | 用途 |
| :--- | :--- |
| `SuRanHF/lumiiris-desktop`（本仓库） | PC 桌面端完整开源源码、单元测试、文档与 GitHub Actions CI |
| `SuRanHF/lumiiris-desktop-releases` | 桌面端独立发行仓库，承载 `desktop-version.json`、`notices.json` 与 GitHub Releases 二进制 `.exe` 附件 |
| `wanoujj/lumiiris-desktop-releases`（Gitee） | 面向国内用户的 Gitee 主更新检查与公告拉取镜像 |

桌面端与移动端发行仓库严格隔离，`DesktopUpdateClient.cs` 会拒绝移动端仓库清单，并强制校验远端清单中包含桌面端安装包字段（`.exe` / `.msi` / `.dmg`）。

## 2. 本地单文件发布命令

在仓库根目录依次执行前端构建、单元测试与单文件发布：

```powershell
# 1. 构建前端 WebUI（产物输出到 src/LumiIris.Desktop/wwwroot）
Push-Location src\LumiIris.WebUi
npm ci
npm run build
Pop-Location

# 2. 运行全量单元测试
dotnet test LumiIrisStudio.slnx -c Release

# 3. 发布 Windows x64 独立压缩单文件版
dotnet publish src\LumiIris.Desktop\LumiIris.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o publish\win-x64
```

## 3. 版本清单协议（`desktop-version.json`）

```json
{
  "versionCode": 136,
  "versionName": "1.3.6",
  "minSupportedVersionCode": 1,
  "forceUpdate": false,
  "changelog": "版本更新说明...",
  "apkUrl": "",
  "windowsInstallerUrl": "https://github.com/SuRanHF/lumiiris-desktop-releases/releases/download/v1.3.6/LumiIrisStudio-v1.3.6-win-x64.exe",
  "externalPageUrl": "https://cloud.189.cn/web/share?code=NRfquinUjm6r",
  "accessCode": "9tv6",
  "macDmgUrl": "",
  "sha256": "<64位小写SHA-256>",
  "fileSizeBytes": 57569587,
  "publishedAt": "2026-12-14T12:20:00+08:00"
}
```

- `versionCode` 推算规则：`Major * 100 + Minor * 10 + Patch`（例如 `1.3.6` 对应 `136`）。
- 客户端下载安装包完成后会自动执行流式 **SHA-256 校验**，校验失败自动删除损坏文件并中止安装。

## 4. 软件内顶部横栏公告协议（`notices.json`）

```json
{
  "notices": [
    {
      "id": "desktop_release_136_banner",
      "title": "v1.3.6 正式版更新",
      "body": "精简的单行更新摘要（建议总长控制在 65 个汉字以内，避免桌面横栏被截断）",
      "priority": "NORMAL",
      "showAsModalOnStartup": false,
      "publishedAt": "2026-12-14T12:20:00+08:00"
    }
  ]
}
```

- 每次发布新公告时更新 `id`，旧版客户端拉取后会自动在顶部单行横栏展示最新未读公告，用户点击关闭按钮后将记录至本地 `DismissedNoticeIds`。
