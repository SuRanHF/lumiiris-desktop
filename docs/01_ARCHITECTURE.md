# 01 · 系统架构与模块边界（Windows 桌面端）

本文档说明 **璃瞳 · LumiIris Studio（Windows 桌面端）** 的整体分层设计、关键架构不变量与本地存储结构。

## 1. 三层工程架构

解决方案 `LumiIrisStudio.slnx` 包含 3 个核心项目（加前端 SPA）：

| 模块 | 技术栈 | 职责 |
| :--- | :--- | :--- |
| `src/LumiIris.Core` | `.NET 10`（跨平台纯逻辑库 + `SkiaSharp`） | 物理单位与领域模型、打印排版引擎、快速批排计划器、展示色卡引擎、纯 C# PSD/PSB 解析与写入器、ICC CMYK 分色引擎、PNG/PDF/PSD 导出器、本地持久化仓库、远端更新客户端 |
| `src/LumiIris.Desktop` | `.NET 10-windows`（WinForms + `WebView2` + `CommunityToolkit.Mvvm`） | 无边框自定义标题栏宿主窗口（`MainForm`）、嵌入式静态资源托管、WebView2 双向通信桥接（`WebBridgeController`）、三大工作区 ViewModel 与 Windows 原生打印服务 |
| `src/LumiIris.WebUi` | `React 19` + `TypeScript` + `Tailwind CSS v4` + `Motion` + `Vite` | 实时交互式画布预览（支持缩放、平移、留空标号拖拽微调）、参数检视器、眼珠库抽屉、快速批排弹窗、展示色卡工作室与 4 套主题引擎 |
| `tests/LumiIris.Core.Tests` | `xUnit` | 覆盖排版几何、权重分配、同色绑定、留空标号、PSD 编解码、CMYK ICC 色准、快速批排及并发存储的 109 项自动化测试 |

## 2. 宿主与前端通信机制

```text
React WebUI (WebView2)
   │  window.chrome.webview.postMessage({ type, payload })
   ▼
WebBridgeController (C#)
   ├─ 命令分发 -> WorkspaceViewModel / ShowcaseViewModel / SettingsViewModel
   ├─ 媒体代理 -> MediaTokenRegistry (/api/file?token=...) 安全读取本地图片缩略图
   └─ 状态推送 -> 序列化 AppStateSnapshotDto 广播至前端渲染
```

- **静态资源零外部服务器依赖**：构建前端后，产物落盘至 `src/LumiIris.Desktop/wwwroot/`，由 `LumiIris.Desktop.csproj` 打包为 `.NET` 内嵌资源，运行时通过 WebView2 虚拟主机拦截直接提供，实现单文件免安装运行。
- **状态单一真源**：所有排版计算、物理尺寸转换、PSD 解析与文件落盘均在 C# 侧完成；前端只负责展示状态快照与回传交互命令。

## 3. 核心架构不变量（开发与 PR 必读）

1. **物理毫米（mm）不变量**：所有持久化配置（`LayoutConfig`）与排版输出（`PlacedEyeItem`、`PageZoneLabelItem`）一律以 **毫米（mm）** 为内部规范单位，禁止将屏幕像素或 CSS 坐标直接写入排版核心。
2. **光学补偿不变量**：印刷直径遵循 `printedSizeMm = targetSizeMm / magnificationFactor`，在导出与排版前即按玻璃半球折射倍率完成缩印计算。
3. **PDF 1:1 防缩放不变量**：打印用 PDF 必须通过 `UnitConverter.MmToPt()`（`1 inch = 72 pt`）映射页面与图元尺寸，确保打印店与直连打印机按 100% 实尺寸输出。
4. **并发原子写盘不变量**：工程文件（`project.json`）、眼珠库清单（`eye_library.json`）与偏好配置（`preferences.json`）持久化时必须加锁并采用「临时文件 `.tmp` + 原子 `File.Move(..., overwrite: true)`」，防止后台防抖自动保存与主动操作竞态锁死或写残文件。

## 4. 本地数据目录布局

默认持久化路径位于 `%APPDATA%\LumiIrisStudio`：

```text
%APPDATA%\LumiIrisStudio\
├── preferences.json        # 外观主题、自定义导出目录、默认静默直出、更新源配置
├── projects\<projectId>\   # 自动保存的工程 JSON 与隔离后的本地素材副本
├── presets\                # 命名排版/导出预设模板（含文件命名模板与快速批排方案）
├── library\                # 持久化眼珠库清单、素材副本及独立 ICC 配置文件目录
└── cache\                  # 缩略图缓存与启动诊断日志
```
