# 03 · PSD 解析、图层合成与真 CMYK/8 ICC 色彩保真规范

本文档说明 `src/LumiIris.Core/Psd/` 与 `src/LumiIris.Core/Imaging/` 中的 PSD/PSB 解析、真 CMYK/8 分层导出以及色彩管理实现。

## 1. 纯 C# PSD/PSB 二进制解析流水线

核心文件：
- `PsdBinaryParser.cs`：流式读取 PSD（8BPS v1）与大文件 PSB（v2）头信息、色彩模式数据、Image Resources（包含 `0x03ED` DPI 分辨率与 `0x040F` 内嵌 ICC Profile）、图层与蒙版信息（支持 Raw / RLE / ZIP / ZIP+Prediction 压缩通道）。
- `PsdBlendCompositor.cs` & `PsdAdjustments.cs`：还原 Photoshop 混合模式、不透明度、剪贴蒙版及常见调整图层（色相/饱和度、曲线、色阶、色彩平衡等）。
- `PsdAnalyzers.cs` & `PsdSkiaService.cs`：
  - **模式 A**：直接导入合成预览图（支持 1:1 物理 DPI 导入）；
  - **模式 B**：智能分组识别多色号图层，并自动过滤 PSD 画布中处于隐藏状态的重叠草稿图层；
  - **模式 C**：图层树自定义勾选合并/拆分；
  - **多眼图鉴拆分**：支持高密度错行多眼图鉴自动识别、去白底并按左右眼成对提取。

## 2. 真 CMYK/8 分层 PSD 导出与色彩保真

核心文件：`PsdColorEngine.cs`、`PsdDocumentWriter.cs`、`SheetExporter.cs`

### 2.1 分层结构
导出分层 PSD 时，根据当前功能状态自动生成独立可编辑图层：
1. **眼底垫片层**（开启同心眼底时独立成层，含柔和立体阴影）；
2. **眼柄图案层**（主眼珠高精采样输出）；
3. **裁切与标号辅助层**（包含裁切辅助线、外框、安全线与留空区域尺寸标号，方便印刷前在 Photoshop 中一键开关或二次微调）。

### 2.2 ICC Profile 驱动的 CMYK 分色与黑点补偿（BPC）
为彻底解决高饱和紫色/蓝色在常规近似矩阵转换下发灰的问题，`v1.3.3` 起实现了基于真实 ICC 配置文件的分色与透传管线：

1. **源 ICC 自动提取与隔离持久化**：导入 CMYK PSD 时，解析器自动提取 `0x040F`（ICC Profile）并随工程与眼珠库隔离保存（`library/icc_profiles/`），老工程也能从原 PSD 路径自动补提取。
2. **多格式 LUT 解析**：支持 ICC v2 `mft1`（8-bit CLUT）、`mft2`（16-bit CLUT）及 ICC v4 `mBA ` 多维查找表（优先使用相对比色 `B2A1` / `A2B1`，回退 `B2A0`）。
3. **ISO 18619 黑点补偿（BPC）**：同步作用于正向 `A2B`（CMYK → PCS/sRGB 预览）与逆向 `B2A`（sRGB → CMYK 导出），保证暗部瞳孔与高饱和紫色精准还原（实测源 CMYK 紫色样本回读平均 `ΔE ≈ 1.0`）。
4. **ICC 原样写回**：导出 CMYK/8 PSD 时，将对应的 ICC Profile 原字节写入 `0x040F` Image Resource Block，确保在 Photoshop 中打开时色彩配置文件完全匹配，不再触发色彩空间误判。

## 3. 高清导出与防缩放打印

- **PNG**：按目标 DPI（300–2400 DPI）高精重采样输出（`PhotoshopResampler.cs`），可选透明底或纯白底。
- **PDF**：通过 SkiaSharp `SKDocument.CreatePdf` 以 `72 pt/inch` 严格按物理毫米绘制矢量页面与标号。
- **Windows 原生打印**：通过 `PlatformPrintService.cs` 直接调用系统打印管线，与 1:1 物理尺寸保持一致。
