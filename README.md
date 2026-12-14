# 璃瞳 · LumiIris Studio（Windows 桌面端）

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Build](https://github.com/SuRanHF/lumiiris-desktop/actions/workflows/build-desktop.yml/badge.svg)](https://github.com/SuRanHF/lumiiris-desktop/actions/workflows/build-desktop.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0--windows-512BD4.svg)](https://dotnet.microsoft.com/)
[![React 19](https://img.shields.io/badge/WebUI-React%2019%20%2B%20TypeScript-61DAFB.svg)](https://react.dev/)
[![Release](https://img.shields.io/github/v/release/SuRanHF/lumiiris-desktop?label=Latest%20Release)](https://github.com/SuRanHF/lumiiris-desktop/releases)

专为 BJD 娃眼作者、工作室与实体打印生产打造的 **高精度物理排版与展示色卡桌面工作台**。  
基于 **.NET 10 + WebView2 + React 19 + TypeScript + Tailwind CSS + SkiaSharp** 构建，所有排版与裁切计算严格采用 **真实物理毫米（mm）** 作为内部规范单位，支持从 PSD / 多眼图鉴导入、光学折射缩印补偿、同心眼底生成、快速多尺寸批排到真 CMYK/8 分层 PSD 与 1:1 矢量 PDF 导出的全链路生产。

---

## 下载安装包（普通用户免编译）

如果你只是想直接使用软件，无需配置开发环境，提供 **标准安装包（推荐，支持原地覆盖升级与双击 `.lumi` 工程）** 与 **便携单文件版（免安装双击即用）**：

- **GitHub Releases（正式版 & `dev` 滚动测试版）**：[SuRanHF/lumiiris-desktop/releases](https://github.com/SuRanHF/lumiiris-desktop/releases)
- **Gitee 国内更新通道**：[wanoujj/lumiiris-desktop-releases](https://gitee.com/wanoujj/lumiiris-desktop-releases)
- **天翼云盘备用下载**：[点击打开网盘分享](https://cloud.189.cn/web/share?code=NRfquinUjm6r)（提取码：`9tv6`）

---

## 核心特性

### 1. 高精度物理打印排版引擎（100% 毫米基准）
- **物理尺寸与光学补偿**：采用公式 `printedSizeMm = targetSizeMm / magnificationFactor`，提前按玻璃半球折射倍率精准缩印，成品贴合目标眼柄规格。
- **多样化排布策略**：支持常规网格、高密度蜂窝错位、单颗 / 左右成对镜像、多组 **上下分排 / 左右分排**、贴边匀布 / 贴齐左上 / 紧凑居中与安全边距保护。
- **同色小组绑定与权重调控**：同色号不同款式（如爱心款 / 无爱心款）可自动绑定同组排列，并支持对任意颜色设置 **相对权重加减**，在尽量排满的同时灵活控制不同颜色的占比。
- **自定义留空区域尺寸标号**：支持 6 种留白方位自动预留干净留白带（眼珠严格避让、绝不遮挡），同页多尺寸（如 `9 + 8`）自动在各自留空区标出尺寸数字；支持在画布上 **左键直接拖拽微调**、自定义前后缀/字号/粗体/颜色/参考框，全格式导出与快速批排同步生效。

### 2. 快速批排（多尺寸一键批量出图）
- 内置 `13 / 12 / 10 / 7+8 / 4+5` 常用多尺寸组合，支持保存多套批排方案与单行快捷输入解析。
- 支持 **双层权重调控**：既可调节同页多尺寸之间的 **组间整体权重**（例如 `4+5+6` 中调少 `4`），也可独立覆盖整批或某一条任务的 **单个颜色权重**。
- 支持自定义导出根目录、智能文件命名模板（如 `名称-尺寸-后缀`）与无打扰静默直存。

### 3. 深度 PSD / 多眼图鉴智能解析与真 CMYK/8 导出
- **纯 C# 二进制流式 PSD/PSB 解析器**（`LumiIris.Core/Psd`）：支持多色号图层智能分组、合成图导入、图层树自定义合并/拆分、1:1 原图物理 DPI 无损导入，以及高密度多眼图鉴自动识别去白底拆分。
- **真 CMYK/8 原色保真引擎**：自动提取并透传源 PSD 内嵌 ICC Profile，基于 `B2A1/A2B1` 与 ISO 18619 黑点补偿（BPC）完成精准分色并将 ICC 原样写回 `0x040F` 资源块，避免紫色等高饱和色导出发灰。
- **同心眼底垫片与独立分层**：支持自定义眼底直径、底色、边缘柔和立体阴影与眼柄中心定位圈；导出分层 PSD 时自动拆分为 **眼底垫片层 + 眼柄图案层 + 裁切与标号辅助层**。
- **1:1 防缩放导出**：支持 300–1200 DPI PNG、严格按 `1 inch = 72 pt` 输出的 1:1 打印 PDF 以及 Windows 原生直连打印。

### 4. 持久化眼珠库与展示色卡工作室
- **本地眼珠库**：素材导入一次永久保存，支持按组管理、行内改名、分组开关、自然序号排序、批量选择删除与随时一键二次导入。
- **展示色卡模式**：内置九宫格 / 图鉴表 / 长详情图布局，支持自定义标题、色号标签、水印与高清导出。
- **可定制工作台界面**：内置 4 套主题风格（Antigravity / ReUI / Claude Code / Codex）与自定义配色盘，支持明暗切换及四向拖拽缩放面板。

---

## 目录结构

```text
├── src/
│   ├── LumiIris.Core/        # 核心领域模型、物理排版引擎、PSD 二进制解析/写入、CMYK ICC 分色与导出器
│   ├── LumiIris.Desktop/     # .NET 10 Windows 桌面宿主、WebView2 桥接、ViewModel 与原生打印服务
│   └── LumiIris.WebUi/       # React 19 + TypeScript + Tailwind CSS 前端工作台界面
├── tests/
│   └── LumiIris.Core.Tests/  # 110 项 xUnit 自动化单元测试（排版算法、PSD/CMYK 色准、快速批排、留空标号、并发持久化、双通道更新等）
├── installer/
│   └── LumiIrisStudio.iss    # Inno Setup 6 Windows 标准安装包脚本（原地覆盖升级 + .lumi 工程关联）
├── docs/                     # 架构设计、排版算法、PSD/CMYK 色准与单仓双分支发布文档
├── .github/workflows/        # CI 测试流水线 + dev/main 双通道全自动打包与 Gitee 同步发布流水线
├── CHANGELOG.md              # 完整版本更新日志
├── LumiIrisStudio.slnx       # .NET 解决方案文件
├── LICENSE                   # GNU General Public License v3.0
└── run_desktop.bat           # 本地快速启动脚本（首次运行自动构建前端）
```

---

## 技术文档

- [01 · 系统架构与模块边界](docs/01_ARCHITECTURE.md)
- [02 · 物理排版引擎、双层权重与留空标号规范](docs/02_LAYOUT_ENGINE_SPEC.md)
- [03 · PSD 解析、图层合成与真 CMYK/8 ICC 色彩保真规范](docs/03_PSD_AND_CMYK_COLOR_SPEC.md)
- [04 · 编译打包、发行通道与更新清单协议](docs/04_RELEASE_AND_UPDATE_SPEC.md)
- [CHANGELOG · 版本更新日志](CHANGELOG.md)

---

## 本地开发与编译

### 环境要求
- **Windows 10 / 11 (x64)**（内置或已安装 Microsoft Edge WebView2 Runtime）
- **.NET 10 SDK**
- **Node.js 20+**（推荐 22 LTS）

### 1. 构建前端 WebUI
```powershell
cd src/LumiIris.WebUi
npm ci
npm run build
```
编译产物会自动输出至 `src/LumiIris.Desktop/wwwroot/` 并在编译宿主时打包为内嵌资源。

### 2. 运行自动化单元测试
```powershell
dotnet test LumiIrisStudio.slnx -c Release
```

### 3. 本地运行或打包单文件 EXE
```powershell
# 直接运行桌面工作台
dotnet run --project src/LumiIris.Desktop/LumiIris.Desktop.csproj -c Release

# 打包为 Windows x64 免安装单文件可执行程序
dotnet publish src/LumiIris.Desktop/LumiIris.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o publish/win-x64
```

---

## 开源协议

本项目采用 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 协议开源。

- 你可以自由使用、学习、修改与分发本软件及其源代码；
- 如果你基于本项目进行修改并向外分发（包括二次开发或打包发布），**必须同样以 GPL-3.0 协议开放修改后的完整源代码**，并保留原作者版权与协议声明；
- 本软件按“原样”提供，不附带任何明示或暗示的担保。
