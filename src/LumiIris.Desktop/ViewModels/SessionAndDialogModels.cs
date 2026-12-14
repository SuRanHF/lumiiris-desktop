using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiIris.Core.Imaging;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;

namespace LumiIris.Desktop.ViewModels;

public sealed record NamedOption<T>(T Value, string Label, string? Subtitle = null)
{
    public override string ToString() => Label;
}

public static class StudioChoiceCatalog
{
    public static readonly IReadOnlyList<NamedOption<string>> PaperPresets =
        Core.Models.PaperPresets.All.Select(p => new NamedOption<string>(p.Id, p.Name, p.Category)).ToList();

    public static readonly IReadOnlyList<NamedOption<UnitType>> DisplayUnits =
    [
        new(UnitType.MM, "毫米 (mm)"),
        new(UnitType.CM, "厘米 (cm)"),
        new(UnitType.INCH, "英寸 (in)")
    ];

    public static readonly IReadOnlyList<NamedOption<bool>> Orientations =
    [
        new(false, "纵向竖版 (Portrait)"),
        new(true, "横向横版 (Landscape)")
    ];

    public static readonly IReadOnlyList<NamedOption<OutputColorMode>> ColorModes =
    [
        new(OutputColorMode.RGB, "RGB 鲜亮 (sRGB / 喷墨)", LayoutEnumLabels.Subtitle(OutputColorMode.RGB)),
        new(OutputColorMode.CMYK, "CMYK 四色印刷", LayoutEnumLabels.Subtitle(OutputColorMode.CMYK))
    ];

    public static readonly IReadOnlyList<NamedOption<ArrangementMode>> ArrangementModes =
    [
        new(ArrangementMode.GRID, "标准矩阵网格 (Grid)"),
        new(ArrangementMode.HONEYCOMB, "高密度错位蜂窝 (Honeycomb)")
    ];

    public static readonly IReadOnlyList<NamedOption<LayoutUnitMode>> UnitModes =
    [
        new(LayoutUnitMode.SINGLE, "单颗独立排布"),
        new(LayoutUnitMode.PAIR, "左右对眼成对排布")
    ];

    public static readonly IReadOnlyList<NamedOption<FillStrategy>> FillStrategies =
    [
        new(FillStrategy.AUTO_FILL_SINGLE, "自动智能铺满整页（推荐）"),
        new(FillStrategy.MIXED_BATCH, "按素材列表指定数量混排")
    ];

    public static readonly IReadOnlyList<NamedOption<MultiColorOrderMode>> MultiColorOrderModes =
    [
        new(MultiColorOrderMode.GROUPED_BLOCKS, "同色分块排布（推荐裁切）"),
        new(MultiColorOrderMode.INTERLEAVED, "逐颗/逐对轮流交替")
    ];

    public static readonly IReadOnlyList<NamedOption<CutLineStyle>> CutLineStyles =
    [
        new(CutLineStyle.SOLID, "细实线外圈"),
        new(CutLineStyle.DASHED, "虚线圆周参考")
    ];

    public static readonly IReadOnlyList<NamedOption<int>> DpiOptions =
    [
        new(300, "300 DPI（快速高清）"),
        new(600, "600 DPI（精细微距）"),
        new(900, "900 DPI（超精打印推荐）"),
        new(1200, "1200 DPI（旗舰出版级）")
    ];

    public static readonly IReadOnlyList<NamedOption<ShowcaseTemplateStyle>> ShowcaseTemplates =
    [
        new(ShowcaseTemplateStyle.GRID_CARD, "九宫格色卡"),
        new(ShowcaseTemplateStyle.COLOR_CHART, "色号图鉴表"),
        new(ShowcaseTemplateStyle.DETAIL_LONG, "电商长详情图")
    ];

    public static readonly IReadOnlyList<NamedOption<WatermarkPosition>> WatermarkPositions =
    [
        new(WatermarkPosition.BOTTOM_RIGHT, "右下角印记"),
        new(WatermarkPosition.BOTTOM_CENTER, "底部居中"),
        new(WatermarkPosition.TILED, "全图斜向防盗平铺")
    ];

    public static readonly IReadOnlyList<NamedOption<ThemeColorMode>> ThemeModes =
    [
        new(ThemeColorMode.SYSTEM, "跟随 Windows 系统深浅色"),
        new(ThemeColorMode.LIGHT, "浅色云石工作室 (Light)"),
        new(ThemeColorMode.PRO_DARK, "深色暗房专注模式 (Dark)")
    ];

    public static readonly IReadOnlyList<NamedOption<DesktopUiThemeStyle>> UiStyles =
    [
        new(DesktopUiThemeStyle.REUI, "REUI 极简风", "1px 细边框高对比架构感与弹簧微交互"),
        new(DesktopUiThemeStyle.CLAUDE_CODE, "Claude Code 风", "暖羊皮纸与赤陶暖橙的终端社论质感"),
        new(DesktopUiThemeStyle.ANTIGRAVITY, "反重力风", "清爽无外圈，三栏独立浮岛与底部悬浮导航"),
        new(DesktopUiThemeStyle.CODEX, "Codex 风", "高留白无框平铺与纯黑白素雅极简")
    ];

    public static readonly IReadOnlyList<NamedOption<DesktopLayoutDensity>> Densities =
    [
        new(DesktopLayoutDensity.COZY, "舒适留白工作台"),
        new(DesktopLayoutDensity.COMPACT, "紧凑高密度工作台")
    ];

    public static IReadOnlyList<BjdEyeStandardPreset> EyeSizePresets => BjdEyePresets.All;

    public static IReadOnlyList<NamedOption<string>> GetHighlightOverlayOptions()
    {
        var list = new List<NamedOption<string>>
        {
            new("", "无高光叠加")
        };
        foreach (var item in HighlightOverlayProvider.ListAll())
            list.Add(new NamedOption<string>(item.Id, item.Name));
        return list;
    }
}

public sealed partial class AssetItemViewModel : ViewModelBase
{
    public EyeAsset Asset { get; private set; }
    private float _opticalScale = 1f;
    private EyeBaseConfig _eyeBase = new();

    public string Id => Asset.Id;
    public string Name => Asset.Name;
    public string Code => Asset.Code;
    public float NominalDiameterMm => Asset.NominalDiameterMm;
    public float PrintedSizeMm => Asset.NominalDiameterMm * _opticalScale;
    public int DesiredCount => Asset.DesiredCount;
    public bool HasPairedRight => Asset.IsPairedAsset;
    public bool Enabled => Asset.Enabled;

    public string SizeSummary =>
        $"标称 {Asset.NominalDiameterMm:F1}mm · 印刷 {PrintedSizeMm:F2}mm" +
        (Asset.IsEyeBaseActive(_eyeBase) ? $" · 底 {Asset.EffectiveEyeBaseDiameterMm(_eyeBase):F1}mm" : string.Empty) +
        (HasPairedRight ? " · 成对" : string.Empty);

    public string SourceBadge => Asset.SourceType switch
    {
        EyeSourceType.PSD_LAYER_COMPOSE => "PSD配色/图层",
        EyeSourceType.PSD_COMPOSITE => "PSD合成",
        EyeSourceType.PSD_EXTRACTED_ITEM => "PSD拆解",
        EyeSourceType.DERIVED_COLOR_VARIANT => "衍生色号",
        _ => "位图素材"
    };

    [ObservableProperty]
    private string? _thumbnailPath;

    [ObservableProperty]
    private bool _isSelected;

    public AssetItemViewModel(EyeAsset asset, float opticalScale = 1f, EyeBaseConfig? eyeBase = null)
    {
        Asset = asset;
        _opticalScale = opticalScale;
        _eyeBase = eyeBase ?? new EyeBaseConfig();
    }

    public void UpdateModel(EyeAsset updated, float opticalScale, EyeBaseConfig? eyeBase = null)
    {
        Asset = updated;
        _opticalScale = opticalScale;
        if (eyeBase != null) _eyeBase = eyeBase;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Code));
        OnPropertyChanged(nameof(NominalDiameterMm));
        OnPropertyChanged(nameof(PrintedSizeMm));
        OnPropertyChanged(nameof(DesiredCount));
        OnPropertyChanged(nameof(HasPairedRight));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(SizeSummary));
        OnPropertyChanged(nameof(SourceBadge));
    }
}

public sealed partial class PsdColorVariantCandidateVm : ViewModelBase
{
    public DetectedColorVariantLayer Variant { get; }
    public string LayerId => Variant.LayerId;
    public string Name => Variant.Name;
    public UiArgbColor SwatchColor { get; }
    public string SwatchHex => SwatchColor.ToHexRgb();

    [ObservableProperty]
    private bool _isSelected = true;

    [ObservableProperty]
    private string? _thumbnailPath;

    public PsdColorVariantCandidateVm(DetectedColorVariantLayer variant)
    {
        Variant = variant;
        SwatchColor = UiArgbColor.FromArgb(variant.SwatchArgb);
    }
}

public sealed partial class PsdLayerNodeVm : ViewModelBase
{
    public PsdLayerNode Node { get; }
    public string Id => Node.Id;
    public string Name => Node.Name;
    public bool IsGroup => Node.IsGroup;
    public int Depth => Node.Depth;
    public int IndentPx => Node.Depth * 16;
    public string KindBadge => Node.IsGroup ? "图层组" : "图层";

    [ObservableProperty]
    private bool _visible;

    [ObservableProperty]
    private bool _isSelectedForSplit;

    [ObservableProperty]
    private double _opacity;

    public PsdLayerNodeVm(PsdLayerNode node)
    {
        Node = node;
        _visible = node.Visible;
        _opacity = Math.Clamp(node.Opacity, 0f, 1f);
        _isSelectedForSplit = (node.IsGroup && node.Depth == 0 && node.Visible)
            || (!node.IsGroup && node.ParentGroupId == null && node.Visible);
    }

    public PsdLayerNode ToEditedNode() => Node with
    {
        Visible = Visible,
        Opacity = Math.Clamp((float)Opacity, 0f, 1f)
    };
}

public enum PsdImportActionKind
{
    ColorVariants,
    Composite,
    CustomLayers,
    SplitBatch
}

public sealed record PsdImportChoice(
    PsdImportActionKind Kind,
    IReadOnlyList<DetectedColorVariantLayer>? Variants = null,
    MultiColorOrderMode OrderMode = MultiColorOrderMode.GROUPED_BLOCKS,
    IReadOnlyList<PsdLayerNode>? CustomNodes = null,
    HashSet<string>? SplitIds = null,
    bool IncludeBackground = false,
    bool UseOriginalSize = false
);

public enum MultiEyeSplitActionKind
{
    Pairs,
    Singles,
    Unsplit
}

public sealed record MultiEyeSplitChoice(
    MultiEyeSplitActionKind Kind,
    IReadOnlyList<(int Left, int Right)> SelectedPairs,
    IReadOnlyList<int> SelectedSingleIndices,
    bool AutoStripWhiteBackground = false,
    bool UseOriginalSize = false
);

public sealed partial class PsdImportSession : ViewModelBase, IDisposable
{
    private bool _disposed;
    public string SourceFileName { get; }
    public string TempPsdPath { get; }
    public ParsedPsdDocument Document { get; }
    public PsdColorVariantsAnalysis ColorVariants { get; }
    public CancellationTokenSource ThumbnailCts { get; } = new();
    public System.Threading.Tasks.Task? PreloadTask { get; set; }

    public ObservableCollection<PsdColorVariantCandidateVm> VariantCandidates { get; } = [];
    public ObservableCollection<PsdLayerNodeVm> LayerNodes { get; } = [];
    public ObservableCollection<PsdLayerNodeVm> TopLevelSplitItems { get; } = [];

    [ObservableProperty]
    private int _selectedModeIndex;

    [ObservableProperty]
    private bool _includeBackground;

    [ObservableProperty]
    private bool _useOriginalSize;

    [ObservableProperty]
    private MultiColorOrderMode _orderMode = MultiColorOrderMode.GROUPED_BLOCKS;

    [ObservableProperty]
    private string? _compositePreviewPath;

    [ObservableProperty]
    private bool _isGridVariantView = true;

    [ObservableProperty]
    private int _selectedVariantCount;

    [ObservableProperty]
    private int _selectedSplitCount;

    public bool IsListVariantView
    {
        get => !IsGridVariantView;
        set { if (IsGridVariantView == value) IsGridVariantView = !value; }
    }

    partial void OnIsGridVariantViewChanged(bool value) => OnPropertyChanged(nameof(IsListVariantView));

    public bool HasColorVariants => VariantCandidates.Count > 0;
    public bool HasTopLevelSplitItems => TopLevelSplitItems.Count > 0;
    public string ColorModeTabTitle => HasColorVariants
        ? $"D · 多色识别 ({VariantCandidates.Count} 色)"
        : "D · 多色识别";
    public string SplitModeTabTitle => HasTopLevelSplitItems
        ? $"C · 按组拆出 ({TopLevelSplitItems.Count} 组)"
        : "C · 按组拆出";
    public string VariantSelectionStatus => $"已选 {SelectedVariantCount}/{VariantCandidates.Count} 款颜色";
    public string DpiSummary =>
        $"{Document.Header.EffectiveHorizontalPpi:F0} DPI · 画布 {Document.Header.Width * 25.4 / Document.Header.EffectiveHorizontalPpi:F1}×{Document.Header.Height * 25.4 / Document.Header.EffectiveVerticalPpi:F1}mm";
    public string HeaderSummary =>
        $"{SourceFileName}  ·  {Document.Header.Width}×{Document.Header.Height}px ({DpiSummary})  ·  {Document.LayersTopToBottom.Count} 个图层";

    public PsdImportSession(
        string sourceFileName,
        string tempPsdPath,
        ParsedPsdDocument document,
        PsdColorVariantsAnalysis colorVariants,
        MultiColorOrderMode defaultOrderMode,
        bool initialUseOriginalSize = false)
    {
        SourceFileName = sourceFileName;
        TempPsdPath = tempPsdPath;
        Document = document;
        ColorVariants = colorVariants;
        _orderMode = defaultOrderMode;
        _useOriginalSize = initialUseOriginalSize;
        _selectedModeIndex = colorVariants.Variants.Count > 0 ? 0 : 1;

        foreach (var v in colorVariants.Variants)
        {
            var cvm = new PsdColorVariantCandidateVm(v);
            cvm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PsdColorVariantCandidateVm.IsSelected))
                {
                    SelectedVariantCount = VariantCandidates.Count(c => c.IsSelected);
                    OnPropertyChanged(nameof(VariantSelectionStatus));
                }
            };
            VariantCandidates.Add(cvm);
        }
        _selectedVariantCount = VariantCandidates.Count(c => c.IsSelected);

        foreach (var layer in document.LayersTopToBottom)
        {
            var vm = new PsdLayerNodeVm(layer.Node);
            LayerNodes.Add(vm);
            if ((layer.Node.IsGroup && layer.Node.Depth == 0) ||
                (!layer.Node.IsGroup && layer.Node.ParentGroupId == null))
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PsdLayerNodeVm.IsSelectedForSplit))
                        SelectedSplitCount = TopLevelSplitItems.Count(t => t.IsSelectedForSplit);
                };
                TopLevelSplitItems.Add(vm);
            }
        }
        _selectedSplitCount = TopLevelSplitItems.Count(t => t.IsSelectedForSplit);
    }

    public void CancelThumbnails()
    {
        if (_disposed) return;
        try { ThumbnailCts.Cancel(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { ThumbnailCts.Cancel(); } catch { }
        try { ThumbnailCts.Dispose(); } catch { }
    }
}

public sealed partial class SplitCandidateVm : ViewModelBase
{
    public int Index { get; }
    public string CropFilePath { get; }
    public int WidthPx { get; }
    public int HeightPx { get; }
    public float VerticalContentRatio { get; }
    public bool IsRecommended { get; }
    public bool IsPairRepresentative { get; }
    public DetectedEyeRegion Region { get; }
    public double SourcePpiX { get; }
    public double SourcePpiY { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private string? _thumbnailPath;

    public string Title => $"区域 #{Index + 1}";
    public string Subtitle
    {
        get
        {
            if (SourcePpiY > 1.0)
            {
                var origH = HeightPx * 25.4 / SourcePpiY * Math.Clamp(VerticalContentRatio, 0.25f, 1.0f);
                return $"{WidthPx}×{HeightPx}px · 原尺寸 {origH:F1}mm";
            }
            return $"{WidthPx}×{HeightPx}px · 有效占比 {VerticalContentRatio:P0}";
        }
    }

    public SplitCandidateVm(
        int index,
        string cropFilePath,
        int widthPx,
        int heightPx,
        float verticalContentRatio,
        bool isRecommended,
        bool isPairRepresentative,
        DetectedEyeRegion region,
        double sourcePpiX = 0,
        double sourcePpiY = 0)
    {
        Index = index;
        CropFilePath = cropFilePath;
        WidthPx = widthPx;
        HeightPx = heightPx;
        VerticalContentRatio = verticalContentRatio;
        IsRecommended = isRecommended;
        IsPairRepresentative = isPairRepresentative;
        Region = region;
        SourcePpiX = sourcePpiX;
        SourcePpiY = sourcePpiY;
        _isSelected = isRecommended;
    }
}

public sealed partial class SplitPairCandidateVm : ViewModelBase
{
    public int PairIndex { get; }
    public int LeftIndex { get; }
    public int RightIndex { get; }
    public string? LeftThumbPath { get; }
    public string? RightThumbPath { get; }
    public bool IsRecommended { get; }
    public int ColorFamilyIndex { get; }
    public string? SwatchHex { get; }
    public string? ColorFamilyLabel => ColorFamilyIndex > 0 ? $"色组 {ColorFamilyIndex}" : null;
    public string Title => $"第 {PairIndex + 1} 对（#{LeftIndex + 1} 左 + #{RightIndex + 1} 右）";
    public string Subtitle => ColorFamilyIndex > 0
        ? $"色组 {ColorFamilyIndex} · 同色异款（排布自动绑一起）"
        : (IsRecommended ? "推荐 · 独立对眼" : "重复款式（可选保留）");

    [ObservableProperty]
    private bool _isSelected;

    public SplitPairCandidateVm(
        int pairIndex,
        int leftIndex,
        int rightIndex,
        string? leftThumbPath,
        string? rightThumbPath,
        bool isRecommended,
        int colorFamilyIndex = 0,
        string? swatchHex = null)
    {
        PairIndex = pairIndex;
        LeftIndex = leftIndex;
        RightIndex = rightIndex;
        LeftThumbPath = leftThumbPath;
        RightThumbPath = rightThumbPath;
        IsRecommended = isRecommended;
        ColorFamilyIndex = colorFamilyIndex;
        SwatchHex = swatchHex;
        _isSelected = isRecommended;
    }
}

public sealed record PendingColorVariantBatch(
    PsdImportSession Session,
    IReadOnlyList<DetectedColorVariantLayer> Variants,
    bool IncludeBackground,
    string FirstColorBitmapFile,
    MultiColorOrderMode OrderMode = MultiColorOrderMode.GROUPED_BLOCKS
);

public sealed partial class PendingMultiEyeSplit : ViewModelBase
{
    public string SourceFileName { get; }
    public EyeSourceType SourceType { get; }
    public string? UnsplitFullFile { get; }
    public int UnsplitWidthPx { get; }
    public int UnsplitHeightPx { get; }
    public string? PsdSourcePath { get; }
    public IReadOnlyList<PsdLayerNode> PsdLayers { get; }
    public string? PsdGroupId { get; }
    public EyeAutoSplitPlan Plan { get; }
    public PendingColorVariantBatch? ColorVariantBatch { get; }
    public ObservableCollection<SplitCandidateVm> Candidates { get; } = [];
    public ObservableCollection<SplitPairCandidateVm> PairCandidates { get; } = [];

    [ObservableProperty]
    private string? _previewImagePath;

    [ObservableProperty]
    private bool _isSingleModeExpanded;

    [ObservableProperty]
    private bool _autoStripWhiteBackground = false;

    [ObservableProperty]
    private bool _useOriginalSize = false;

    public float UnsplitVerticalContentRatio { get; init; } = 1f;
    public double SourcePpiX { get; init; } = 300.0;
    public double SourcePpiY { get; init; } = 300.0;
    public bool HasExplicitDpi { get; init; } = true;
    public string? ImportGroupId { get; init; }
    public string? ImportGroupName { get; init; }

    public string DpiSummary => HasExplicitDpi
        ? $"内嵌 {SourcePpiY:F0} DPI（1:1 原尺寸可用）"
        : $"无内嵌 DPI（默认按 {SourcePpiY:F0} DPI 换算）";

    public bool CanImportUnsplit => !string.IsNullOrWhiteSpace(UnsplitFullFile) && File.Exists(UnsplitFullFile);
    public bool HasPairGroups => PairCandidates.Count > 0;
    public bool IsColorVariantBatch => ColorVariantBatch != null;
    public int ColorVariantCount => ColorVariantBatch?.Variants.Count ?? 0;
    public int SelectedCount => Candidates.Count(c => c.IsSelected);
    public int SelectedPairCount => PairCandidates.Count(p => p.IsSelected);
    public bool CanConfirmPairs => SelectedPairCount > 0;
    public bool CanConfirmSingles => SelectedCount > 0;
    public bool CanManualPairFromSingles => SelectedCount >= 2 && SelectedCount % 2 == 0;
    public int ManualPairCount => SelectedCount / 2;

    public string StepSubtitle => ColorVariantBatch != null
        ? $"已选 {ColorVariantBatch.Variants.Count} 款颜色 · 请勾选要成对导入的对眼，或切换下方“单选导入”"
        : Plan.SummaryDetail;

    public string PrimaryPairConfirmText => ColorVariantBatch != null
        ? $"成对导入已选 {SelectedPairCount} 对（套用 {ColorVariantCount} 款颜色）"
        : $"成对导入已选 {SelectedPairCount} 对 · 铺满整页";

    public string PrimarySingleConfirmText => ColorVariantBatch != null
        ? $"单选导入已选 {SelectedCount} 颗（套用 {ColorVariantCount} 款颜色）"
        : $"单选导入已选 {SelectedCount} 颗";

    public string ManualPairConfirmText => ColorVariantBatch != null
        ? $"按勾选顺序两两配对 {ManualPairCount} 对（套用 {ColorVariantCount} 款颜色）"
        : $"按勾选顺序两两配对 {ManualPairCount} 对";

    public PendingMultiEyeSplit(
        string sourceFileName,
        EyeSourceType sourceType,
        string? unsplitFullFile,
        int unsplitWidthPx,
        int unsplitHeightPx,
        string? psdSourcePath,
        IReadOnlyList<PsdLayerNode> psdLayers,
        string? psdGroupId,
        EyeAutoSplitPlan plan,
        IEnumerable<SplitCandidateVm> candidates,
        PendingColorVariantBatch? colorVariantBatch = null)
    {
        SourceFileName = sourceFileName;
        SourceType = sourceType;
        UnsplitFullFile = unsplitFullFile;
        UnsplitWidthPx = unsplitWidthPx;
        UnsplitHeightPx = unsplitHeightPx;
        PsdSourcePath = psdSourcePath;
        PsdLayers = psdLayers;
        PsdGroupId = psdGroupId;
        Plan = plan;
        ColorVariantBatch = colorVariantBatch;

        var candList = candidates.ToList();
        var candMap = candList.ToDictionary(c => c.Index);
        foreach (var c in candList)
        {
            c.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SplitCandidateVm.IsSelected))
                {
                    OnPropertyChanged(nameof(SelectedCount));
                    OnPropertyChanged(nameof(CanConfirmSingles));
                    OnPropertyChanged(nameof(CanManualPairFromSingles));
                    OnPropertyChanged(nameof(ManualPairCount));
                    OnPropertyChanged(nameof(PrimarySingleConfirmText));
                    OnPropertyChanged(nameof(ManualPairConfirmText));
                }
            };
            Candidates.Add(c);
        }

        var dedupSet = plan.DedupedPairGroups.ToHashSet();
        var allPairs = plan.PairGroups.Count > 0
            ? plan.PairGroups
            : (candList.Count == 2 ? [(candList[0].Index, candList[1].Index)] : Array.Empty<(int, int)>());

        for (var i = 0; i < allPairs.Count; i++)
        {
            var (l, r) = allPairs[i];
            candMap.TryGetValue(l, out var lc);
            candMap.TryGetValue(r, out var rc);
            var rec = dedupSet.Count == 0 || dedupSet.Contains((l, r));
            var famIdx = plan.PairColorFamilyIndices != null && i < plan.PairColorFamilyIndices.Count
                ? plan.PairColorFamilyIndices[i]
                : 0;
            string? swatchHex = null;
            if (plan.PairSwatchArgbs != null && i < plan.PairSwatchArgbs.Count)
            {
                var argb = plan.PairSwatchArgbs[i];
                swatchHex = $"#{(argb >> 16) & 0xFF:X2}{(argb >> 8) & 0xFF:X2}{argb & 0xFF:X2}";
            }
            var pvm = new SplitPairCandidateVm(i, l, r, lc?.ThumbnailPath, rc?.ThumbnailPath, rec, famIdx, swatchHex);
            pvm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SplitPairCandidateVm.IsSelected))
                {
                    OnPropertyChanged(nameof(SelectedPairCount));
                    OnPropertyChanged(nameof(CanConfirmPairs));
                    OnPropertyChanged(nameof(PrimaryPairConfirmText));
                }
            };
            PairCandidates.Add(pvm);
        }

        _isSingleModeExpanded = PairCandidates.Count == 0;
    }
}

public sealed partial class QuickImportDraft : ViewModelBase
{
    public IReadOnlyList<string> AssetIds { get; }
    public EyeAsset PrimaryAsset { get; }

    [ObservableProperty]
    private double _diameterMm;

    [ObservableProperty]
    private double _irisRatio;

    [ObservableProperty]
    private FillStrategy _fillStrategy;

    [ObservableProperty]
    private int _desiredCount;

    [ObservableProperty]
    private double _horizontalGapMm;

    [ObservableProperty]
    private double _verticalGapMm;

    [ObservableProperty]
    private LayoutUnitMode _unitMode;

    [ObservableProperty]
    private string? _previewImagePath;

    [ObservableProperty]
    private bool _useOriginalSize;

    public bool CanSelectDesiredCount => FillStrategy == FillStrategy.MIXED_BATCH;
    public string NativeSizeSummary =>
        $"{PrimaryAsset.OriginalPhysicalHeightMm:F1}mm ({(PrimaryAsset.SourceDpi > 1f ? PrimaryAsset.SourceDpi : 300f):F0} DPI)";

    partial void OnFillStrategyChanged(FillStrategy value) => OnPropertyChanged(nameof(CanSelectDesiredCount));

    public string HeaderText => AssetIds.Count > 1
        ? $"已导入 {AssetIds.Count} 组眼珠素材（以「{PrimaryAsset.Name}」为例）"
        : $"已导入眼珠「{PrimaryAsset.Name}」";

    public QuickImportDraft(
        EyeAsset primaryAsset,
        IReadOnlyList<string> assetIds,
        double initialDiameterMm,
        LayoutUnitMode unitMode,
        string? previewImagePath,
        FillStrategy fillStrategy = FillStrategy.AUTO_FILL_SINGLE,
        int desiredCount = 2,
        double horizontalGapMm = 5.0,
        double verticalGapMm = 5.0)
    {
        PrimaryAsset = primaryAsset;
        AssetIds = assetIds;
        _diameterMm = initialDiameterMm;
        _irisRatio = Math.Clamp(primaryAsset.IrisRatio, 0.35, 0.85);
        _unitMode = unitMode;
        _previewImagePath = previewImagePath;
        _fillStrategy = fillStrategy;
        _desiredCount = Math.Max(1, desiredCount);
        _horizontalGapMm = Math.Clamp(horizontalGapMm, 0.0, 25.0);
        _verticalGapMm = Math.Clamp(verticalGapMm, 0.0, 25.0);
    }
}

public sealed record ExportResultFeedback(
    string Title,
    string FilePath,
    string MimeType
);

public sealed record PresetItemViewModel(LayoutPresetTemplate Template)
{
    public string Id => Template.Id;
    public string Name => Template.Name;
    public string Description => Template.Description;
}

public sealed record ProjectSummaryViewModel(IrisProject Project)
{
    public string Id => Project.Id;
    public string Name => Project.Name;
    public int AssetCount => Project.EffectiveAssets.Count;
    public DateTimeOffset UpdatedAt => DateTimeOffset.FromUnixTimeMilliseconds(Project.UpdatedAtEpochMs).ToLocalTime();
    public string Subtitle => $"{AssetCount} 组眼珠 · {UpdatedAt:yyyy-MM-dd HH:mm}";
}
