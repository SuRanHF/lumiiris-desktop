# 02 · 物理排版引擎、双层权重与留空标号规范

本文档说明 `src/LumiIris.Core/Layout/` 中打印排版引擎、快速批排计划器与留空区域标号的核心数学模型与排布契约。

## 1. 物理尺寸与光学折射补偿

- 定义文件：`src/LumiIris.Core/Models/PaperAndUnits.cs`、`LayoutModels.cs`、`EyeAsset.cs`
- 核心换算：
  - 像素换算：`px = mm / 25.4 * dpi`
  - PDF 排版点换算：`pt = mm / 25.4 * 72`
  - 光学缩印补偿：`printedDiameterMm = targetDiameterMm / magnificationFactor`
- **同心眼底垫片（Eye Base）**：
  - 支持在眼柄下方生成自定义直径（mm）、底色、边缘柔和立体阴影与中心定位圈的同心垫片。
  - 当同心眼底开启且直径大于印刷眼柄直径时，排版引擎自动取 `max(printedEyeDiameterMm, eyeBaseDiameterMm)` 作为物理碰撞包络，确保相邻眼底不互相重叠。

## 2. 排布策略与分区模式

核心实现：`src/LumiIris.Core/Layout/PrintLayoutEngine.cs`

| 策略 / 选项 | 行为说明 |
| :--- | :--- |
| 常规网格 / 蜂窝错位 | 蜂窝错位在奇数行偏移半步距，在安全间距约束下最大化每页装填颗数 |
| 成对镜像（Paired） | 左眼与右眼作为不可拆分的配对单元排布，支持水平/垂直镜像与成对贴紧 |
| 贴边匀布 / 贴齐左上 / 紧凑居中 | 控制剩余留白在行列间均匀摊开，或整体靠齐页面基准点 |
| 上下分排 / 左右分排 | 多素材组同页拼排时（如 `9mm` + `8mm` 或 `4+5+6`），将纸张切分为独立物理分区，每组在各自区域内规整排布，互不混杂 |
| 同色小组绑定 | 由 `EyeColorFamilyMatcher.cs` 按色系/名称配对，在分开避让模式下将同一颜色的「爱心款 / 无爱心款」绑定为连续小组，避免拆散 |

## 3. 双层权重调控模型

### 3.1 单色相对权重（`EyeAsset.LayoutWeightDelta`）
- 基准权重为 `0`；正值提升该色在铺满时的份额，负值降低占比（保底至少出现 1 组/对，防止完全消失）。
- 采用 **最大余数法（Hamilton Apportionment）** 分配整页行/槽位，保证全零权重时与历史均分行为 100% 一致，且任意权重组合下页面总槽位始终满额不留空洞。

### 3.2 快速批排双层权重（`QuickBatchExportPlanner.cs`）
- **第一层（槽位组整体权重 `GroupLayoutWeightDelta`）**：在同页拼排多个尺寸（例如 `4(-2) + 5 + 6`）时，动态调整各尺寸分区所占的物理面积比例。
- **第二层（颜色权重覆盖）**：支持「整批通用颜色权重」与「单条批排任务独立颜色权重覆盖」，可在不影响 `13mm` 等其他尺寸的前提下，单独调少 `4+5+6` 中的某个颜色。

## 4. 自定义留空区域尺寸标号

- 数据模型：`ZoneLabelConfig`（挂于 `LayoutConfig.ZoneLabel`）与 `PageZoneLabelItem`（挂于 `LayoutPage.ZoneLabels`）。
- 留白防遮挡机制：
  1. `DefaultPrintLayoutEngine.GeneratePlan` 开启留空标号时，首先按所选方位（`右 / 左 / 顶 / 底 / 左上 / 右下`）和留白宽度（`6–40 mm`）收缩安全排布矩形；
  2. 所有眼珠均在收缩后的可排区域内排布，从几何上 100% 保证眼珠绝不压住文字标号；
  3. 排布结束后，`AttachZoneLabelsToPlan` 自动识别每页独立尺寸分区，计算各分区中心投影至留白带的位置并执行防重叠避让，最后叠加用户在预览画布上的拖拽偏移量（`ManualOffsetsByZoneKey`）。
- 快速批排集成：批量导出自动继承留白开关、方位、宽度、字号、前后缀与颜色，但清空主画布的单页临时拖拽偏移与单区手写文案，保证多尺寸批量输出整齐统一。
