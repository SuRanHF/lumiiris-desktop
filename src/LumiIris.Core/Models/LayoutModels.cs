using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LumiIris.Core.Models;

public enum WorkMode
{
    PRINT,
    SHOWCASE
}

public enum ArrangementMode
{
    GRID,
    HONEYCOMB
}

public enum MarginAlignmentMode
{
    DISTRIBUTE_TO_MARGINS,
    ANCHOR_TOP_LEFT,
    CENTER_COMPACT
}

public enum LayoutUnitMode
{
    SINGLE,
    PAIR
}

public enum FillStrategy
{
    AUTO_FILL_SINGLE,
    MIXED_BATCH
}

public enum MultiColorOrderMode
{
    GROUPED_BLOCKS,
    INTERLEAVED
}

public enum GroupSplitDirection
{
    TOP_BOTTOM,
    LEFT_RIGHT
}

public enum CutLineStyle
{
    SOLID,
    DASHED
}

public enum OutputColorMode
{
    RGB,
    CMYK
}

public enum ShowcaseTemplateStyle
{
    GRID_CARD,
    COLOR_CHART,
    DETAIL_LONG
}

public enum WatermarkPosition
{
    BOTTOM_RIGHT,
    BOTTOM_CENTER,
    TILED
}

public enum ZoneLabelPlacement
{
    RIGHT_STRIP,
    LEFT_STRIP,
    TOP_STRIP,
    BOTTOM_STRIP,
    CORNER_TOP_LEFT,
    CORNER_BOTTOM_RIGHT
}

public static class LayoutEnumLabels
{
    public static string DisplayName(this WorkMode v) => v == WorkMode.PRINT ? "打印生产" : "展示色卡";
    public static string DisplayName(this ArrangementMode v) => v == ArrangementMode.GRID ? "标准网格" : "错位蜂窝";
    public static string DisplayName(this MarginAlignmentMode v) => v switch
    {
        MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => "贴边匀布",
        MarginAlignmentMode.ANCHOR_TOP_LEFT => "贴齐左上",
        _ => "紧凑居中"
    };
    public static string DisplayName(this LayoutUnitMode v) => v == LayoutUnitMode.SINGLE ? "单颗独立" : "左右成对";
    public static string DisplayName(this FillStrategy v) => v == FillStrategy.AUTO_FILL_SINGLE ? "铺满整页（推荐）" : "指定数量混排";
    public static string DisplayName(this MultiColorOrderMode v) => v == MultiColorOrderMode.GROUPED_BLOCKS ? "同色分块" : "颜色交替";
    public static string DisplayName(this GroupSplitDirection v) => v == GroupSplitDirection.LEFT_RIGHT ? "左右分排" : "上下分排";
    public static string DisplayName(this CutLineStyle v) => v == CutLineStyle.SOLID ? "细实线" : "虚线";
    public static string DisplayName(this OutputColorMode v) => v == OutputColorMode.RGB ? "RGB 鲜亮" : "CMYK 印刷";
    public static string Subtitle(this OutputColorMode v) => v == OutputColorMode.RGB
        ? "保留 sRGB 全色域鲜亮色彩，适合屏幕预览与高饱和喷墨"
        : "屏幕软打样收敛荧光色，导出 PSD 自动生成真 CMYK/8 四色印刷通道";
    public static string DisplayName(this ShowcaseTemplateStyle v) => v switch
    {
        ShowcaseTemplateStyle.GRID_CARD => "九宫格色卡",
        ShowcaseTemplateStyle.COLOR_CHART => "色号图鉴表",
        ShowcaseTemplateStyle.DETAIL_LONG => "电商长详情图",
        _ => "九宫格色卡"
    };
    public static string DisplayName(this WatermarkPosition v) => v switch
    {
        WatermarkPosition.BOTTOM_RIGHT => "右下角",
        WatermarkPosition.BOTTOM_CENTER => "底部居中",
        WatermarkPosition.TILED => "全图斜向平铺",
        _ => "右下角"
    };
    public static string DisplayName(this ZoneLabelPlacement v) => v switch
    {
        ZoneLabelPlacement.RIGHT_STRIP => "右侧留空",
        ZoneLabelPlacement.LEFT_STRIP => "左侧留空",
        ZoneLabelPlacement.TOP_STRIP => "顶部留空",
        ZoneLabelPlacement.BOTTOM_STRIP => "底部留空",
        ZoneLabelPlacement.CORNER_TOP_LEFT => "左上角留空",
        ZoneLabelPlacement.CORNER_BOTTOM_RIGHT => "右下角留空",
        _ => "右侧留空"
    };
}

public sealed record MarginsMm(
    float Top = 8f,
    float Bottom = 8f,
    float Left = 8f,
    float Right = 8f
);

public sealed record PrintGuidesConfig(
    bool CutCircleEnabled = true,
    CutLineStyle CutCircleStyle = CutLineStyle.DASHED,
    int CutCircleColorArgb = unchecked((int)0xFF6B7280),
    float CutCircleStrokeMm = 0.18f,
    bool CrosshairEnabled = false,
    float BleedMm = 0f,
    bool IrisGuideEnabled = true,
    int IrisGuideColorArgb = unchecked((int)0x802563EB),
    bool LabelEnabled = true,
    float LabelFontSizePt = 6.5f,
    bool ColorCalibrationBarEnabled = true,
    bool ApplyShowcaseWatermark = false
);

public sealed record OpticalCompensationConfig(
    bool Enabled = false,
    float MagnificationFactor = 1.08f
)
{
    public float EffectiveScale() =>
        !Enabled || MagnificationFactor <= 0.1f ? 1f : 1f / MagnificationFactor;
}

public sealed record EyeBaseConfig(
    bool Enabled = false,
    float DefaultDiameterMm = 14.0f,
    int ColorArgb = unchecked((int)0xFFFFFFFF),
    bool SoftRimShadowEnabled = true,
    float SoftRimShadowStrength = 0.22f,
    int SoftRimShadowColorArgb = unchecked((int)0xFF8A94A6),
    bool StemGuideEnabled = false,
    CutLineStyle StemGuideStyle = CutLineStyle.DASHED,
    int StemGuideColorArgb = unchecked((int)0x9964748B)
);

public readonly record struct ZoneLabelOffsetMm(
    float DeltaXMm = 0f,
    float DeltaYMm = 0f
);

public sealed record ZoneLabelConfig(
    bool Enabled = false,
    ZoneLabelPlacement Placement = ZoneLabelPlacement.RIGHT_STRIP,
    float ReserveBandMm = 12f,
    float FontSizePt = 18f,
    int ColorArgb = unchecked((int)0xFF1E293B),
    bool Bold = true,
    string Prefix = "",
    string Suffix = "",
    bool ShowDividerLine = false,
    IReadOnlyDictionary<string, string>? CustomTextByZoneKey = null,
    IReadOnlyDictionary<string, ZoneLabelOffsetMm>? ManualOffsetsByZoneKey = null
);

public sealed record PageZoneLabelItem(
    string ZoneKey,
    string Text,
    float CenterXMm,
    float CenterYMm,
    float BoxLeftMm,
    float BoxTopMm,
    float BoxWidthMm,
    float BoxHeightMm,
    float ManualOffsetXMm = 0f,
    float ManualOffsetYMm = 0f
)
{
    [JsonIgnore] public float EffectiveCenterXMm => CenterXMm + ManualOffsetXMm;
    [JsonIgnore] public float EffectiveCenterYMm => CenterYMm + ManualOffsetYMm;
}

public sealed record ShowcaseConfig(
    ShowcaseTemplateStyle TemplateStyle = ShowcaseTemplateStyle.GRID_CARD,
    int Columns = 3,
    float CardPaddingMm = 6f,
    float ItemSpacingMm = 6f,
    float CornerRadiusMm = 5f,
    bool ShadowEnabled = true,
    bool ShowItemCode = true,
    bool ShowSizeBadge = true,
    string HeaderTitle = "BJD 眼珠色卡图鉴",
    string Subtitle = "高透树脂 / 玻璃眼通用参考",
    string WatermarkText = "@璃瞳 LumiIris",
    bool WatermarkEnabled = true,
    float WatermarkOpacity = 0.28f,
    WatermarkPosition WatermarkPosition = WatermarkPosition.BOTTOM_RIGHT,
    float WatermarkDensity = 1.0f,
    float WatermarkScale = 1.0f,
    float WatermarkAngleDeg = -28f,
    string? WatermarkCustomImagePath = null,
    int BackgroundColorArgb = unchecked((int)0xFFF3F4F6),
    int CardColorArgb = unchecked((int)0xFFFFFFFF),
    int ExportWidthPx = 3600
);

public sealed record LayoutConfig(
    WorkMode WorkMode = WorkMode.PRINT,
    string PaperPresetId = "a4",
    float PaperWidthMm = 210f,
    float PaperHeightMm = 297f,
    bool LandscapePaper = false,
    int Dpi = 900,
    OutputColorMode ColorMode = OutputColorMode.RGB,
    UnitType DisplayUnit = UnitType.MM,
    MarginsMm? Margins = null,
    int BackgroundColorArgb = 0,
    ArrangementMode ArrangementMode = ArrangementMode.HONEYCOMB,
    LayoutUnitMode UnitMode = LayoutUnitMode.PAIR,
    FillStrategy FillStrategy = FillStrategy.AUTO_FILL_SINGLE,
    MultiColorOrderMode MultiColorOrderMode = MultiColorOrderMode.GROUPED_BLOCKS,
    float HorizontalGapMm = 5f,
    float VerticalGapMm = 5f,
    float PairInnerGapMm = 5f,
    bool PairRightEyeMirror = false,
    bool AutoMultiPage = true,
    PrintGuidesConfig? Guides = null,
    OpticalCompensationConfig? OpticalCompensation = null,
    ShowcaseConfig? ShowcaseConfig = null,
    MarginAlignmentMode MarginAlignment = MarginAlignmentMode.DISTRIBUTE_TO_MARGINS,
    bool SafeSpacingGuardEnabled = true,
    EyeBaseConfig? EyeBase = null,
    GroupSplitDirection GroupSplitDirection = GroupSplitDirection.TOP_BOTTOM,
    ZoneLabelConfig? ZoneLabel = null
)
{
    public const float BaseSafeGapMm = 1.5f;
    public const float BaseSafeMarginMm = 2.0f;

    [JsonIgnore] public MarginsMm EffectiveMargins => Margins ?? new MarginsMm();
    [JsonIgnore] public PrintGuidesConfig EffectiveGuides => Guides ?? new PrintGuidesConfig();
    [JsonIgnore] public OpticalCompensationConfig EffectiveOpticalCompensation => OpticalCompensation ?? new OpticalCompensationConfig();
    [JsonIgnore] public ShowcaseConfig EffectiveShowcaseConfig => ShowcaseConfig ?? new ShowcaseConfig();
    [JsonIgnore] public EyeBaseConfig EffectiveEyeBase => EyeBase ?? new EyeBaseConfig();
    [JsonIgnore] public ZoneLabelConfig EffectiveZoneLabel => ZoneLabel ?? new ZoneLabelConfig();

    public float EffectiveGapMm(float rawGapMm)
    {
        var nonNeg = Math.Max(0f, rawGapMm);
        if (!SafeSpacingGuardEnabled) return nonNeg;
        var minSafe = BaseSafeGapMm + Math.Max(0f, EffectiveGuides.BleedMm) * 2f;
        return Math.Max(minSafe, nonNeg);
    }

    public float EffectiveMarginMm(float rawMarginMm)
    {
        var nonNeg = Math.Max(0f, rawMarginMm);
        return SafeSpacingGuardEnabled ? Math.Max(BaseSafeMarginMm, nonNeg) : nonNeg;
    }

    [JsonIgnore]
    public float EffectivePaperWidthMm => LandscapePaper ? PaperHeightMm : PaperWidthMm;

    [JsonIgnore]
    public float EffectivePaperHeightMm => LandscapePaper ? PaperWidthMm : PaperHeightMm;
}

public sealed record PlacedEyeItem(
    string InstanceId,
    string AssetId,
    string? PairGroupId = null,
    bool IsRightEyeInPair = false,
    int PageIndex = 0,
    float CenterXMm = 0f,
    float CenterYMm = 0f,
    float PrintedWidthMm = 14f,
    float PrintedHeightMm = 14f,
    float TargetWidthMm = 14f,
    float TargetHeightMm = 14f,
    float RotationDeg = 0f,
    bool MirrorHorizontal = false,
    float IrisRatio = 0.52f,
    string Label = "",
    float ManualOffsetXMm = 0f,
    float ManualOffsetYMm = 0f,
    bool Deleted = false,
    float StemPrintedWidthMm = 0f,
    float StemPrintedHeightMm = 0f,
    float PrintedBaseDiameterMm = 0f
)
{
    [JsonIgnore]
    public float EffectiveCenterXMm => CenterXMm + ManualOffsetXMm;

    [JsonIgnore]
    public float EffectiveCenterYMm => CenterYMm + ManualOffsetYMm;

    [JsonIgnore]
    public float EffectiveStemPrintedWidthMm => StemPrintedWidthMm > 0f ? StemPrintedWidthMm : PrintedWidthMm;

    [JsonIgnore]
    public float EffectiveStemPrintedHeightMm => StemPrintedHeightMm > 0f ? StemPrintedHeightMm : PrintedHeightMm;
}

public sealed record LayoutPage(
    int PageIndex,
    float WidthMm,
    float HeightMm,
    IReadOnlyList<PlacedEyeItem> Items,
    IReadOnlyList<PageZoneLabelItem>? ZoneLabels = null
)
{
    [JsonIgnore] public IReadOnlyList<PageZoneLabelItem> EffectiveZoneLabels => ZoneLabels ?? Array.Empty<PageZoneLabelItem>();
}

public sealed record LayoutStatistics(
    int TotalActiveItems = 0,
    int TotalPairs = 0,
    int PageCount = 1,
    float AreaUtilizationPercent = 0f,
    int OverflowCount = 0
);

public sealed record LayoutPlan(
    IReadOnlyList<LayoutPage>? Pages = null,
    LayoutStatistics? Statistics = null
)
{
    [JsonIgnore] public IReadOnlyList<LayoutPage> EffectivePages =>
        Pages is { Count: > 0 } ? Pages : new[] { new LayoutPage(0, 210f, 297f, Array.Empty<PlacedEyeItem>()) };

    [JsonIgnore] public LayoutStatistics EffectiveStatistics => Statistics ?? new LayoutStatistics();
}

public sealed record ShowcaseCardItem(
    string AssetId,
    string Name,
    string Code,
    string SizeLabel,
    int Col,
    int Row
);

public sealed record ShowcasePlan(
    int WidthPx,
    int HeightPx,
    int Columns,
    int Rows,
    IReadOnlyList<ShowcaseCardItem> Cards
);
