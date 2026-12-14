using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using LumiIris.Core.Storage;
using LumiIris.Desktop.Services;
using SkiaSharp;

namespace LumiIris.Desktop.ViewModels;

public sealed partial class WorkspaceViewModel : ViewModelBase
{
    private const int MaxUndoSteps = 30;
    private static readonly HashSet<string> SupportedImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
    private static readonly HashSet<string> SupportedPsdExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".psd", ".psb" };
    private static readonly HashSet<string> SupportedProjectExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".lumi", ".json" };

    private sealed record UndoSnapshot(
        LayoutConfig Config,
        IReadOnlyList<EyeAsset> Assets,
        string? SelectedAssetId,
        LayoutPlan Plan
    );

    private readonly IPrintLayoutEngine _printEngine;
    private readonly IShowcaseLayoutEngine _showcaseEngine;
    private readonly ProjectRepository _projectRepo;
    private readonly EyeLibraryRepository _eyeLibraryRepo;
    private readonly DesktopShellService _shellService;
    private readonly DesktopThumbnailService _thumbs;
    private readonly IPrintService _printService;
    private readonly SheetExporter _exporter;
    private readonly PsdSkiaService _psdService;
    private readonly PreferencesStore? _prefs;
    private List<EyeLibraryEntry> _libraryEntries = [];

    private readonly List<UndoSnapshot> _undoStack = [];
    private readonly List<UndoSnapshot> _redoStack = [];
    private long _lastUndoTimestampMs;
    private bool _hasManualFillStrategyOverride;
    private bool _suppressConfigSync;
    private int _lastCustomPaperColorArgb = unchecked((int)0xFFFDF2F8);
    private bool _importOriginalSize;
    private ExportNamingConfig _exportNaming = new();
    private readonly Dictionary<string, string?> _psdPathToIccPath = new(StringComparer.OrdinalIgnoreCase);
    private QuickBatchExportFormat _quickBatchFormat = QuickBatchExportFormat.PSD;
    private List<QuickBatchJobItem> _quickBatchJobs = QuickBatchExportPlanner.CreateDefaultJobs().ToList();
    private List<QuickBatchExportPreset> _quickBatchPresets = [];
    private bool _isQuickBatchExporting;
    private int _quickBatchProgressCurrent;
    private int _quickBatchProgressTotal;
    private string _quickBatchProgressLabel = string.Empty;
    private List<string> _lastQuickBatchExportedPaths = [];

    public event Action? ExportSettingsChanged;

    public string ExportDirectoryPath => DesktopStoragePaths.ResolveExportDirectory(_prefs?.Current.CustomExportDirectory);
    public bool IsCustomExportDirectory => !string.IsNullOrWhiteSpace(_prefs?.Current.CustomExportDirectory);
    public bool DirectSaveExportWithoutPrompt
    {
        get => _prefs?.Current.DirectSaveExportWithoutPrompt ?? true;
        set
        {
            if (DirectSaveExportWithoutPrompt == value) return;
            _prefs?.Update(p => p with { DirectSaveExportWithoutPrompt = value });
            OnPropertyChanged(nameof(DirectSaveExportWithoutPrompt));
            ExportSettingsChanged?.Invoke();
            StateChanged?.Invoke();
        }
    }
    public bool AutoOpenFolderAfterExport
    {
        get => _prefs?.Current.AutoOpenFolderAfterExport ?? false;
        set
        {
            if (AutoOpenFolderAfterExport == value) return;
            _prefs?.Update(p => p with { AutoOpenFolderAfterExport = value });
            OnPropertyChanged(nameof(AutoOpenFolderAfterExport));
            ExportSettingsChanged?.Invoke();
            StateChanged?.Invoke();
        }
    }
    private int _exportToastSeq;
    private string _exportToastMessage = string.Empty;
    private string? _exportToastFilePath;
    public int ExportToastSeq => _exportToastSeq;
    public string ExportToastMessage => _exportToastMessage;
    public string? ExportToastFilePath => _exportToastFilePath;

    public void OpenExportedFile(string? path = null)
    {
        var target = !string.IsNullOrWhiteSpace(path) ? path : _exportToastFilePath;
        if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
            _shellService.OpenWithSystemDefault(target);
    }
    public ExportNamingConfig ExportNaming => _exportNaming;
    public string ExportNameTemplate => string.IsNullOrWhiteSpace(_exportNaming.Template)
        ? ExportFileNameBuilder.DefaultTemplate
        : _exportNaming.Template;
    public string ExportBaseNameOverride => _exportNaming.CustomBaseName ?? string.Empty;
    public string ExportTag => _exportNaming.ExportTag ?? string.Empty;
    public string ExportFileNamePreview => BuildCurrentExportBaseName(
        pageIndexZeroBased: CurrentPage?.PageIndex,
        totalPages: PageCount,
        isShowcase: false);
    private CancellationTokenSource? _autoSaveCts;

    public bool ImportOriginalSize
    {
        get => _importOriginalSize;
        set
        {
            if (_importOriginalSize == value) return;
            _importOriginalSize = value;
            _prefs?.Update(p => p with { ImportOriginalSizeByDefault = value });
            OnPropertyChanged(nameof(ImportOriginalSize));
        }
    }

    private string _projectId = $"proj_{Guid.NewGuid().ToString("N")[..8]}";
    private long _createdAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private List<EyeAsset> _assetsModel = [];

    public event Action? StateChanged;
    public event Func<PsdImportSession, Task<PsdImportChoice?>>? PsdDialogRequested;
    public event Func<PendingMultiEyeSplit, Task<MultiEyeSplitChoice?>>? MultiEyeSplitDialogRequested;
    public event Func<QuickImportDraft, Task>? QuickImportDialogRequested;
    public event Func<EyeAsset, Task>? AssetEditDialogRequested;
    public event Func<ExportResultFeedback, Task>? ExportDialogRequested;
    public event Func<Task>? BatchResizeDialogRequested;

    [ObservableProperty] private string _projectName = "未命名璃瞳工程";
    [ObservableProperty] private LayoutConfig _config = new();
    [ObservableProperty] private LayoutPlan _plan = new();
    [ObservableProperty] private ShowcasePlan _showcasePlan = new(3600, 2400, 3, 1, []);
    [ObservableProperty] private int _currentPageIndex;
    [ObservableProperty] private string? _selectedAssetId;
    [ObservableProperty] private string? _selectedPlacedInstanceId;
    [ObservableProperty] private bool _showSnapGrid = true;
    [ObservableProperty] private int _zoomPercent = 100;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "拖入眼珠图片、PSD 分层图或 .lumi 工程即可自动排版";
    [ObservableProperty] private string? _lastPresetName;
    [ObservableProperty] private int _inspectorTabIndex;

    [ObservableProperty] private PsdImportSession? _activePsdSession;
    [ObservableProperty] private PendingMultiEyeSplit? _activeMultiEyeSplit;
    [ObservableProperty] private ExportResultFeedback? _lastExport;
    [ObservableProperty] private int _batchAllAssetsCount = 4;

    public ObservableCollection<AssetItemViewModel> Assets { get; } = [];
    public ObservableCollection<PresetItemViewModel> SavedPresets { get; } = [];

    public IReadOnlyDictionary<string, EyeAsset> AssetsById =>
        _assetsModel.ToDictionary(a => a.Id, StringComparer.Ordinal);

    public IReadOnlyList<EyeAsset> AssetsList => _assetsModel;
    public IReadOnlyList<EyeLibraryEntry> LibraryEntries => _libraryEntries;
    public bool HasCustomWeights => _assetsModel.Any(a => a.ClampedLayoutWeightDelta != 0);
    public bool HasColorFamilies => _assetsModel
        .Where(a => !string.IsNullOrWhiteSpace(a.ColorFamilyId))
        .GroupBy(a => a.ColorFamilyId!, StringComparer.Ordinal)
        .Any(g => g.Count() >= 2);
    public DesktopThumbnailService Thumbnails => _thumbs;
    public string ProjectId => _projectId;

    public LayoutPage? CurrentPage
    {
        get
        {
            var pages = Plan.EffectivePages;
            if (pages.Count == 0) return null;
            var idx = Math.Clamp(CurrentPageIndex, 0, pages.Count - 1);
            return pages[idx];
        }
    }

    public AssetItemViewModel? SelectedAsset =>
        Assets.FirstOrDefault(a => a.Id == SelectedAssetId);

    public int PageCount => Plan.EffectivePages.Count;
    public bool HasAssets => _assetsModel.Count > 0;
    public bool HasMultiplePages => PageCount > 1;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool IsMixedBatchMode => Config.FillStrategy == FillStrategy.MIXED_BATCH;
    public bool IsCustomPaper => string.Equals(Config.PaperPresetId, "custom", StringComparison.OrdinalIgnoreCase);

    public string CurrentPageLabel => $"第 {Math.Clamp(CurrentPageIndex, 0, Math.Max(0, PageCount - 1)) + 1} / {Math.Max(1, PageCount)} 页";

    public string CurrentPlanSummary
    {
        get
        {
            var stats = Plan.EffectiveStatistics;
            var paper = PaperPresets.ById(Config.PaperPresetId);
            var optical = Config.EffectiveOpticalCompensation.Enabled
                ? $"光学补偿 ×{Config.EffectiveOpticalCompensation.MagnificationFactor:F2}"
                : "1:1 无补偿";
            var bgTag = IsPaperTransparent ? "透明底" : IsPaperWhite ? "白底(非透明)" : "彩底(非透明)";
            return $"{paper.Name} · {stats.TotalActiveItems} 颗（{stats.TotalPairs} 对） · 面积利用 {stats.AreaUtilizationPercent:F0}% · {optical} · {bgTag}" +
                   (stats.OverflowCount > 0 ? $" · 未排 {stats.OverflowCount} 项" : string.Empty);
        }
    }

    #region Two-way Inspector Config Bindings

    public string PaperPresetId
    {
        get => Config.PaperPresetId;
        set
        {
            if (_suppressConfigSync || Config.PaperPresetId == value) return;
            var preset = PaperPresets.ById(value);
            UpdateConfig(c => c with
            {
                PaperPresetId = preset.Id,
                PaperWidthMm = preset.Id == "custom" ? c.PaperWidthMm : preset.WidthMm,
                PaperHeightMm = preset.Id == "custom" ? c.PaperHeightMm : preset.HeightMm
            });
        }
    }

    public double CustomPaperWidthMm
    {
        get => Config.PaperWidthMm;
        set
        {
            if (_suppressConfigSync) return;
            var clamped = Math.Clamp((float)value, 40f, 1200f);
            if (Math.Abs(Config.PaperWidthMm - clamped) < 0.05f) return;
            UpdateConfig(c => c with { PaperPresetId = "custom", PaperWidthMm = clamped });
        }
    }

    public double CustomPaperHeightMm
    {
        get => Config.PaperHeightMm;
        set
        {
            if (_suppressConfigSync) return;
            var clamped = Math.Clamp((float)value, 40f, 1200f);
            if (Math.Abs(Config.PaperHeightMm - clamped) < 0.05f) return;
            UpdateConfig(c => c with { PaperPresetId = "custom", PaperHeightMm = clamped });
        }
    }

    public bool LandscapePaper
    {
        get => Config.LandscapePaper;
        set
        {
            if (_suppressConfigSync || Config.LandscapePaper == value) return;
            UpdateConfig(c => c with { LandscapePaper = value });
        }
    }

    public UnitType DisplayUnit
    {
        get => Config.DisplayUnit;
        set
        {
            if (_suppressConfigSync || Config.DisplayUnit == value) return;
            UpdateConfig(c => c with { DisplayUnit = value });
        }
    }

    public int Dpi
    {
        get => Config.Dpi;
        set
        {
            if (_suppressConfigSync || Config.Dpi == value) return;
            UpdateConfig(c => c with { Dpi = Math.Clamp(value, 150, 2400) });
        }
    }

    public OutputColorMode ColorMode
    {
        get => Config.ColorMode;
        set
        {
            if (_suppressConfigSync || Config.ColorMode == value) return;
            UpdateConfig(c => c with { ColorMode = value });
        }
    }

    public ArrangementMode ArrangementMode
    {
        get => Config.ArrangementMode;
        set
        {
            if (_suppressConfigSync || Config.ArrangementMode == value) return;
            UpdateConfig(c => c with { ArrangementMode = value });
        }
    }

    public LayoutUnitMode UnitMode
    {
        get => Config.UnitMode;
        set
        {
            if (_suppressConfigSync || Config.UnitMode == value) return;
            UpdateConfig(c => c with { UnitMode = value });
        }
    }

    public FillStrategy FillStrategy
    {
        get => Config.FillStrategy;
        set
        {
            if (_suppressConfigSync || Config.FillStrategy == value) return;
            UpdateConfig(c => c with { FillStrategy = value }, manualStrategyChanged: true);
        }
    }

    public MultiColorOrderMode MultiColorOrderMode
    {
        get => Config.MultiColorOrderMode;
        set
        {
            if (_suppressConfigSync || Config.MultiColorOrderMode == value) return;
            UpdateConfig(c => c with { MultiColorOrderMode = value });
        }
    }

    public GroupSplitDirection GroupSplitDirection
    {
        get => Config.GroupSplitDirection;
        set
        {
            if (_suppressConfigSync || Config.GroupSplitDirection == value) return;
            UpdateConfig(c => c with { GroupSplitDirection = value });
        }
    }

    public double HorizontalGapMm
    {
        get => Config.HorizontalGapMm;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 40f);
            if (Math.Abs(Config.HorizontalGapMm - v) < 0.01f) return;
            UpdateConfig(c => c with { HorizontalGapMm = v });
        }
    }

    public double VerticalGapMm
    {
        get => Config.VerticalGapMm;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 40f);
            if (Math.Abs(Config.VerticalGapMm - v) < 0.01f) return;
            UpdateConfig(c => c with { VerticalGapMm = v });
        }
    }

    public double PairInnerGapMm
    {
        get => Config.PairInnerGapMm;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 30f);
            if (Math.Abs(Config.PairInnerGapMm - v) < 0.01f) return;
            UpdateConfig(c => c with { PairInnerGapMm = v });
        }
    }

    public double MarginMm
    {
        get => Config.EffectiveMargins.Top;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 40f);
            var m = Config.EffectiveMargins;
            if (Math.Abs(m.Top - v) < 0.01f && Math.Abs(m.Right - v) < 0.01f &&
                Math.Abs(m.Bottom - v) < 0.01f && Math.Abs(m.Left - v) < 0.01f) return;
            UpdateConfig(c => c with { Margins = new MarginsMm(v, v, v, v) });
        }
    }

    public double MarginTopBottomMm
    {
        get => Config.EffectiveMargins.Top;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 40f);
            var m = Config.EffectiveMargins;
            if (Math.Abs(m.Top - v) < 0.01f && Math.Abs(m.Bottom - v) < 0.01f) return;
            UpdateConfig(c => c with { Margins = m with { Top = v, Bottom = v } });
        }
    }

    public double MarginLeftRightMm
    {
        get => Config.EffectiveMargins.Left;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 40f);
            var m = Config.EffectiveMargins;
            if (Math.Abs(m.Left - v) < 0.01f && Math.Abs(m.Right - v) < 0.01f) return;
            UpdateConfig(c => c with { Margins = m with { Left = v, Right = v } });
        }
    }

    public MarginAlignmentMode MarginAlignment
    {
        get => Config.MarginAlignment;
        set
        {
            if (_suppressConfigSync || Config.MarginAlignment == value) return;
            UpdateConfig(c => c with { MarginAlignment = value });
        }
    }

    public bool SafeSpacingGuardEnabled
    {
        get => Config.SafeSpacingGuardEnabled;
        set
        {
            if (_suppressConfigSync || Config.SafeSpacingGuardEnabled == value) return;
            UpdateConfig(c => c with { SafeSpacingGuardEnabled = value });
        }
    }

    public void ApplySpacingStandardPreset(string presetKey)
    {
        var (margin, hGap, vGap, pairGap, label) = presetKey switch
        {
            "compact" => (5f, 1.5f, 1.5f, 2.0f, "紧凑省纸规范"),
            "spacious" => (10f, 5.0f, 5.0f, 5.0f, "宽裕易裁规范"),
            _ => (8f, 3.0f, 3.0f, 3.5f, "标准印刷规范")
        };
        UpdateConfig(c => c with
        {
            Margins = new MarginsMm(margin, margin, margin, margin),
            HorizontalGapMm = hGap,
            VerticalGapMm = vGap,
            PairInnerGapMm = pairGap
        }, undoCoalesceMs: 0);
        StatusMessage = $"已套用「{label}」（边距 {margin:F0}mm · 间距 {hGap:F1}×{vGap:F1}mm）";
    }

    public bool PairRightEyeMirror
    {
        get => Config.PairRightEyeMirror;
        set
        {
            if (_suppressConfigSync || Config.PairRightEyeMirror == value) return;
            UpdateConfig(c => c with { PairRightEyeMirror = value });
        }
    }

    public bool AutoMultiPage
    {
        get => Config.AutoMultiPage;
        set
        {
            if (_suppressConfigSync || Config.AutoMultiPage == value) return;
            UpdateConfig(c => c with { AutoMultiPage = value });
        }
    }

    public bool OpticalEnabled
    {
        get => Config.EffectiveOpticalCompensation.Enabled;
        set
        {
            if (_suppressConfigSync || OpticalEnabled == value) return;
            UpdateConfig(c => c with { OpticalCompensation = c.EffectiveOpticalCompensation with { Enabled = value } });
        }
    }

    public double MagnificationFactor
    {
        get => Config.EffectiveOpticalCompensation.MagnificationFactor;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 1.0f, 1.35f);
            if (Math.Abs(Config.EffectiveOpticalCompensation.MagnificationFactor - v) < 0.002f) return;
            UpdateConfig(c => c with { OpticalCompensation = c.EffectiveOpticalCompensation with { MagnificationFactor = v } });
        }
    }

    public bool CutCircleEnabled
    {
        get => Config.EffectiveGuides.CutCircleEnabled;
        set
        {
            if (_suppressConfigSync || CutCircleEnabled == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { CutCircleEnabled = value } });
        }
    }

    public CutLineStyle CutCircleStyle
    {
        get => Config.EffectiveGuides.CutCircleStyle;
        set
        {
            if (_suppressConfigSync || CutCircleStyle == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { CutCircleStyle = value } });
        }
    }

    public double BleedMm
    {
        get => Config.EffectiveGuides.BleedMm;
        set
        {
            if (_suppressConfigSync) return;
            var v = Math.Clamp((float)value, 0f, 5f);
            if (Math.Abs(Config.EffectiveGuides.BleedMm - v) < 0.02f) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { BleedMm = v } });
        }
    }

    public bool CrosshairEnabled
    {
        get => Config.EffectiveGuides.CrosshairEnabled;
        set
        {
            if (_suppressConfigSync || CrosshairEnabled == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { CrosshairEnabled = value } });
        }
    }

    public bool IrisGuideEnabled
    {
        get => Config.EffectiveGuides.IrisGuideEnabled;
        set
        {
            if (_suppressConfigSync || IrisGuideEnabled == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { IrisGuideEnabled = value } });
        }
    }

    public bool LabelEnabled
    {
        get => Config.EffectiveGuides.LabelEnabled;
        set
        {
            if (_suppressConfigSync || LabelEnabled == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { LabelEnabled = value } });
        }
    }

    public bool ColorCalibrationBarEnabled
    {
        get => Config.EffectiveGuides.ColorCalibrationBarEnabled;
        set
        {
            if (_suppressConfigSync || ColorCalibrationBarEnabled == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { ColorCalibrationBarEnabled = value } });
        }
    }

    public bool ApplyShowcaseWatermark
    {
        get => Config.EffectiveGuides.ApplyShowcaseWatermark;
        set
        {
            if (_suppressConfigSync || ApplyShowcaseWatermark == value) return;
            UpdateConfig(c => c with { Guides = c.EffectiveGuides with { ApplyShowcaseWatermark = value } });
        }
    }

    public bool IsPortraitPaper { get => !LandscapePaper; set { if (!_suppressConfigSync && value) LandscapePaper = false; } }
    public bool IsLandscapePaper { get => LandscapePaper; set { if (!_suppressConfigSync && value) LandscapePaper = true; } }
    public bool IsRgbMode { get => ColorMode == OutputColorMode.RGB; set { if (!_suppressConfigSync && value) ColorMode = OutputColorMode.RGB; } }
    public bool IsCmykMode { get => ColorMode == OutputColorMode.CMYK; set { if (!_suppressConfigSync && value) ColorMode = OutputColorMode.CMYK; } }
    public bool IsGridArrangement { get => ArrangementMode == ArrangementMode.GRID; set { if (!_suppressConfigSync && value) ArrangementMode = ArrangementMode.GRID; } }
    public bool IsHoneycombArrangement { get => ArrangementMode == ArrangementMode.HONEYCOMB; set { if (!_suppressConfigSync && value) ArrangementMode = ArrangementMode.HONEYCOMB; } }
    public bool IsSingleUnit { get => UnitMode == LayoutUnitMode.SINGLE; set { if (!_suppressConfigSync && value) UnitMode = LayoutUnitMode.SINGLE; } }
    public bool IsPairUnit { get => UnitMode == LayoutUnitMode.PAIR; set { if (!_suppressConfigSync && value) UnitMode = LayoutUnitMode.PAIR; } }
    public bool IsAutoFillStrategy { get => FillStrategy == FillStrategy.AUTO_FILL_SINGLE; set { if (!_suppressConfigSync && value) FillStrategy = FillStrategy.AUTO_FILL_SINGLE; } }
    public bool IsMixedBatchStrategy { get => FillStrategy == FillStrategy.MIXED_BATCH; set { if (!_suppressConfigSync && value) FillStrategy = FillStrategy.MIXED_BATCH; } }
    public bool IsGroupedOrder { get => MultiColorOrderMode == MultiColorOrderMode.GROUPED_BLOCKS; set { if (!_suppressConfigSync && value) MultiColorOrderMode = MultiColorOrderMode.GROUPED_BLOCKS; } }
    public bool IsInterleavedOrder { get => MultiColorOrderMode == MultiColorOrderMode.INTERLEAVED; set { if (!_suppressConfigSync && value) MultiColorOrderMode = MultiColorOrderMode.INTERLEAVED; } }
    public bool IsSolidCut { get => CutCircleStyle == CutLineStyle.SOLID; set { if (!_suppressConfigSync && value) CutCircleStyle = CutLineStyle.SOLID; } }
    public bool IsDashedCut { get => CutCircleStyle == CutLineStyle.DASHED; set { if (!_suppressConfigSync && value) CutCircleStyle = CutLineStyle.DASHED; } }

    public bool IsLayoutTab { get => InspectorTabIndex == 0; set { if (value) InspectorTabIndex = 0; } }
    public bool IsOpticsTab { get => InspectorTabIndex == 1; set { if (value) InspectorTabIndex = 1; } }
    public bool IsPresetsTab { get => InspectorTabIndex == 2; set { if (value) InspectorTabIndex = 2; } }

    partial void OnInspectorTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsLayoutTab));
        OnPropertyChanged(nameof(IsOpticsTab));
        OnPropertyChanged(nameof(IsPresetsTab));
    }

    public string OpticalPreviewText
    {
        get
        {
            var target = SelectedAsset?.NominalDiameterMm ?? 14f;
            var factor = Config.EffectiveOpticalCompensation.MagnificationFactor;
            var printed = Config.EffectiveOpticalCompensation.Enabled
                ? target * Config.EffectiveOpticalCompensation.EffectiveScale()
                : target;
            return Config.EffectiveOpticalCompensation.Enabled
                ? $"{target:F1}mm ÷ {factor:F2}× → 实印 {printed:F2}mm"
                : $"{target:F1}mm → 1:1 实印 {printed:F1}mm";
        }
    }

    public int AssetCount => Assets.Count;

    [RelayCommand]
    public void SetSelectedDiameter(object? value)
    {
        if (value is float f) { SelectedAssetDiameterMm = f; return; }
        if (value is double d) { SelectedAssetDiameterMm = d; return; }
        if (value is int i) { SelectedAssetDiameterMm = i; return; }
        if (value is decimal dec) { SelectedAssetDiameterMm = (double)dec; return; }
        if (value is string mmText &&
            double.TryParse(mmText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val))
            SelectedAssetDiameterMm = val;
    }

    public double SelectedAssetDiameterMm
    {
        get => SelectedAsset?.NominalDiameterMm ?? 14.0;
        set
        {
            if (_suppressConfigSync) return;
            var sel = SelectedAsset;
            if (sel == null) return;
            var v = Math.Clamp((float)value, 1f, 200f);
            if (Math.Abs(sel.NominalDiameterMm - v) < 0.05f) return;
            UpdateAssetModel(sel.Id, a => EyeMetrics.ApplyCalibratedVerticalDiameter(a, v));
        }
    }

    public double SelectedAssetQuickSliderMm
    {
        get => Math.Clamp(SelectedAssetDiameterMm, 3.0, 18.0);
        set
        {
            if (_suppressConfigSync) return;
            if (Math.Abs(SelectedAssetQuickSliderMm - value) < 0.05) return;
            SelectedAssetDiameterMm = value;
        }
    }

    public string AllAssetsCountSummary
    {
        get
        {
            if (_assetsModel.Count == 0) return string.Empty;
            var min = _assetsModel.Min(a => a.DesiredCount);
            var max = _assetsModel.Max(a => a.DesiredCount);
            var sum = _assetsModel.Sum(a => a.DesiredCount);
            return min == max
                ? $"当前全为 {min} 组（共 {sum} 组）"
                : $"当前 {min}~{max} 组（共 {sum} 组）";
        }
    }

    public double SelectedAssetIrisRatio
    {
        get => SelectedAsset?.Asset.IrisRatio ?? 0.52;
        set
        {
            if (_suppressConfigSync) return;
            var sel = SelectedAsset;
            if (sel == null) return;
            var v = Math.Clamp((float)value, 0.25f, 0.90f);
            if (Math.Abs(sel.Asset.IrisRatio - v) < 0.005f) return;
            UpdateAssetModel(sel.Id, a => a with { IrisRatio = v });
        }
    }

    public double SelectedAssetRotationDeg
    {
        get => SelectedAsset?.Asset.RotationDeg ?? 0.0;
        set
        {
            if (_suppressConfigSync) return;
            var sel = SelectedAsset;
            if (sel == null) return;
            var v = Math.Clamp((float)value, -180f, 180f);
            if (Math.Abs(sel.Asset.RotationDeg - v) < 0.2f) return;
            UpdateAssetModel(sel.Id, a => a with { RotationDeg = v });
        }
    }

    public bool SelectedAssetMirror
    {
        get => SelectedAsset?.Asset.MirrorHorizontal ?? false;
        set
        {
            if (_suppressConfigSync) return;
            var sel = SelectedAsset;
            if (sel == null || sel.Asset.MirrorHorizontal == value) return;
            UpdateAssetModel(sel.Id, a => a with { MirrorHorizontal = value });
        }
    }

    public bool IsPaperTransparent
    {
        get => ((Config.BackgroundColorArgb >> 24) & 0xFF) == 0;
        set
        {
            if (!_suppressConfigSync && value)
                SetPaperBackgroundArgb(0);
        }
    }

    public bool IsPaperWhite
    {
        get => Config.BackgroundColorArgb == unchecked((int)0xFFFFFFFF);
        set
        {
            if (!_suppressConfigSync && value)
                SetPaperBackgroundArgb(unchecked((int)0xFFFFFFFF));
        }
    }

    public bool IsPaperCustomColor
    {
        get => !IsPaperTransparent && !IsPaperWhite;
        set
        {
            if (!_suppressConfigSync && value)
                SetPaperBackgroundArgb(_lastCustomPaperColorArgb);
        }
    }

    public UiArgbColor PaperBackgroundColor
    {
        get
        {
            var argb = IsPaperTransparent ? _lastCustomPaperColorArgb : Config.BackgroundColorArgb;
            var u = UiArgbColor.FromArgb(argb);
            return new UiArgbColor(255, u.R, u.G, u.B);
        }
        set
        {
            if (_suppressConfigSync) return;
            var argb = unchecked((int)(0xFF000000u | ((uint)value.R << 16) | ((uint)value.G << 8) | value.B));
            SetPaperBackgroundArgb(argb, coalesce: true);
        }
    }

    public string PaperBackgroundHex
    {
        get => PaperBackgroundColor.ToHexRgb();
        set { if (!_suppressConfigSync && UiArgbColor.TryParseHex(value, out var c)) PaperBackgroundColor = c; }
    }

    public string PaperBackgroundStatusText =>
        IsPaperTransparent ? "透明底 PNG" :
        IsPaperWhite ? "纯白底（非透明）" :
        $"自定义 #{Config.BackgroundColorArgb & 0xFFFFFF:X6}（非透明）";

    public string PaperBackgroundBadgeHint =>
        IsPaperTransparent ? "当前画布与导出 PNG 均为透明底（棋盘格仅作预览，不会印出）" :
        IsPaperWhite ? "当前画布与导出 PNG 均为纯白底（非透明）" :
        $"当前画布与导出 PNG 均为 #{Config.BackgroundColorArgb & 0xFFFFFF:X6} 实色底（非透明）";

    public string ExportPrintPngButtonText =>
        IsPaperTransparent ? "导出透明 PNG" :
        IsPaperWhite ? "导出白底 PNG" :
        "导出实底 PNG";

    public string ExportPrintPngTooltip =>
        $"按当前画布底色导出高清 PNG（{PaperBackgroundStatusText} · {Config.Dpi} DPI）";

    public string ExportPrintPsdButtonText =>
        IsPaperTransparent ? "导出透明 PSD" :
        IsPaperWhite ? "导出白底 PSD" :
        "导出实底 PSD";

    private bool HasAnyEnabledEyeBase =>
        _assetsModel.Any(a => a.Enabled && a.IsEyeBaseActive(Config.EffectiveEyeBase));

    public string ExportPrintPsdTooltip
    {
        get
        {
            var layerHint = HasAnyEnabledEyeBase ? "分层 PSD（眼底+眼柄）" : "单层合并印刷 PSD";
            var colorHint = Config.ColorMode == OutputColorMode.CMYK ? "CMYK/8 四色印刷" : "RGB/8";
            return $"按当前画布底色导出{layerHint}（{PaperBackgroundStatusText} · {Config.Dpi} DPI · {colorHint} · Photoshop 1:1 原比例）";
        }
    }

    private void SetPaperBackgroundArgb(int argb, bool coalesce = false)
    {
        if (Config.BackgroundColorArgb == argb) return;
        if (((argb >> 24) & 0xFF) != 0 && argb != unchecked((int)0xFFFFFFFF))
            _lastCustomPaperColorArgb = argb;
        UpdateConfig(c => c with { BackgroundColorArgb = argb }, undoCoalesceMs: coalesce ? 350 : 0);
    }

    #endregion

    public WorkspaceViewModel(
        IPrintLayoutEngine printEngine,
        IShowcaseLayoutEngine showcaseEngine,
        ProjectRepository projectRepo,
        DesktopShellService shellService,
        DesktopThumbnailService thumbs,
        IPrintService printService,
        SheetExporter exporter,
        PsdSkiaService psdService,
        PreferencesStore? prefs = null,
        EyeLibraryRepository? eyeLibraryRepo = null)
    {
        _printEngine = printEngine;
        _showcaseEngine = showcaseEngine;
        _projectRepo = projectRepo;
        _eyeLibraryRepo = eyeLibraryRepo ?? new EyeLibraryRepository(Path.Combine(projectRepo.RootDir, "library"));
        _shellService = shellService;
        _thumbs = thumbs;
        _printService = printService;
        _exporter = exporter;
        _psdService = psdService;
        _prefs = prefs;
        _importOriginalSize = prefs?.Current.ImportOriginalSizeByDefault ?? false;
        _exportNaming = prefs?.Current.EffectiveExportNaming ?? new ExportNamingConfig();
        _quickBatchFormat = prefs?.Current.LastQuickBatchFormat ?? QuickBatchExportFormat.PSD;
        var savedQbJobs = QuickBatchExportPlanner.NormalizeJobs(prefs?.Current.LastQuickBatchJobs);
        _quickBatchJobs = savedQbJobs.Count > 0 ? savedQbJobs.ToList() : QuickBatchExportPlanner.CreateDefaultJobs().ToList();
        _quickBatchPresets = (prefs?.Current.EffectiveSavedQuickBatchPresets ?? Array.Empty<QuickBatchExportPreset>()).ToList();
    }

    public async Task InitializeAsync()
    {
        RefreshEyeLibrary();

        var presets = await _projectRepo.ListPresetsAsync();
        SavedPresets.Clear();
        foreach (var p in presets)
            SavedPresets.Add(new PresetItemViewModel(p));

        var projects = await _projectRepo.ListProjectsAsync();
        if (projects.Count > 0)
        {
            ApplyLoadedProject(projects[0], pushUndo: false);
            RestoreSavedShowcasePreferences();
            if (_prefs != null && !_prefs.Current.MigratedDefaultTransparentPaper)
            {
                if (Config.BackgroundColorArgb == unchecked((int)0xFFFFFFFF))
                {
                    Config = Config with { BackgroundColorArgb = 0 };
                    NotifyAllWorkspaceProperties();
                    await FlushProjectSaveNowAsync();
                }
                _prefs.Update(p => p with { MigratedDefaultTransparentPaper = true });
            }
            StatusMessage = $"已恢复上次工程「{projects[0].Name}」";
            return;
        }

        await CreateInitialSampleProjectAsync();
        RestoreSavedShowcasePreferences();
        if (_prefs != null && !_prefs.Current.MigratedDefaultTransparentPaper)
            _prefs.Update(p => p with { MigratedDefaultTransparentPaper = true });
    }

    private void RestoreSavedShowcasePreferences()
    {
        var savedSc = _prefs?.Current.SavedShowcaseConfig;
        if (savedSc == null) return;
        Config = Config with { ShowcaseConfig = savedSc };
        ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
        OnPropertyChanged(nameof(Config));
        NotifyAllWorkspaceProperties();
    }

    private async Task CreateInitialSampleProjectAsync()
    {
        var dir = _projectRepo.GetProjectAssetDir(_projectId);
        var path1 = Path.Combine(dir, "sample_starlight.png");
        var path2 = Path.Combine(dir, "sample_rose.png");
        await Task.Run(() =>
        {
            RenderSampleIrisPng(path1, new SKColor(34, 108, 198), new SKColor(126, 214, 245));
            RenderSampleIrisPng(path2, new SKColor(148, 56, 122), new SKColor(238, 146, 198));
        });

        var a1 = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("sample_1", "星海青蓝", "#01", EyeSourceType.IMAGE, path1, DesiredCount: 6,
                ImportGroupId: "igrp_sample", ImportGroupName: "示例眼珠组"), 14f);
        var a2 = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("sample_2", "蔷薇粉紫", "#02", EyeSourceType.IMAGE, path2, DesiredCount: 6,
                ImportGroupId: "igrp_sample", ImportGroupName: "示例眼珠组"), 14f);

        _assetsModel = [a1, a2];
        SelectedAssetId = a1.Id;
        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        StatusMessage = "示例眼珠已就绪，拖入您的眼珠素材 / PSD 即可自动重排";
        await FlushProjectSaveNowAsync();
    }

    [RelayCommand]
    public async Task OpenImportPickerAsync()
    {
        var files = await _shellService.PickImportFilesAsync();
        if (files.Count > 0)
            await ImportFilesAsync(files);
    }

    [RelayCommand]
    public async Task OpenOriginalSizeImportPickerAsync()
    {
        var files = await _shellService.PickImportFilesAsync();
        if (files.Count > 0)
            await ImportFilesAsync(files, useOriginalSizeOverride: true);
    }

    public async Task ImportFilesAsync(IReadOnlyList<string> paths, bool? useOriginalSizeOverride = null)
    {
        var validPaths = paths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        if (validPaths.Count == 0) return;

        var effectiveOriginalSize = useOriginalSizeOverride ?? ImportOriginalSize;

        var projectFile = validPaths.FirstOrDefault(p => SupportedProjectExtensions.Contains(Path.GetExtension(p)));
        if (projectFile != null)
        {
            await ImportProjectFileAsync(projectFile);
            return;
        }

        var psdFile = validPaths.FirstOrDefault(p => SupportedPsdExtensions.Contains(Path.GetExtension(p)));
        if (psdFile != null)
        {
            await OpenPsdImportAsync(psdFile, effectiveOriginalSize);
            if (validPaths.Count == 1) return;
        }

        var imageFiles = validPaths
            .Where(p => SupportedImageExtensions.Contains(Path.GetExtension(p)))
            .ToList();

        if (imageFiles.Count == 0)
        {
            if (psdFile == null)
                StatusMessage = "仅支持 PNG / JPG / WebP / BMP、PSD/PSB 或 .lumi 工程文件";
            return;
        }

        IsBusy = true;
        StatusMessage = effectiveOriginalSize
            ? $"正在按原图 1:1 真实尺寸导入 {imageFiles.Count} 个图片素材..."
            : $"正在导入 {imageFiles.Count} 个图片素材并分析规格...";
        try
        {
            await ImportImagesWithSplitCheckAsync(imageFiles, effectiveOriginalSize);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ImportProjectFileAsync(string sourcePath)
    {
        IsBusy = true;
        StatusMessage = "正在加载工程文件...";
        try
        {
            await FlushProjectSaveNowAsync();
            var proj = await _projectRepo.ImportProjectFromFileAsync(sourcePath);
            PushUndoSnapshot();
            ApplyLoadedProject(proj, pushUndo: false);
            await FlushProjectSaveNowAsync();
            StatusMessage = $"已读取工程「{proj.Name}」";
        }
        catch (Exception ex)
        {
            StatusMessage = $"工程读取失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> OpenProjectPickerAndLoadAsync()
    {
        var path = await _shellService.PickOpenProjectFileAsync();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        await ImportProjectFileAsync(path);
        return true;
    }

    private async Task<PendingMultiEyeSplit?> BuildImageSplitPendingAsync(
        string filePath, SKBitmap bmp, BitmapMultiEyeAnalysis analysis,
        PngMetadataHelper.PhysicalImageResolution res, bool useOriginalSize,
        string? importGroupId = null, string? importGroupName = null)
    {
        if (analysis.Plan.Regions.Count < 2 || analysis.Crops.Count < 2)
        {
            foreach (var c in analysis.Crops) c.Dispose();
            return null;
        }

        var dpiInt = (int)Math.Round(res.PpiY);
        var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
        var rawUnsplitPath = Path.Combine(assetDir, $"raw_{Guid.NewGuid().ToString("N")[..8]}.png");
        var fullMeas = await SaveMeasuredBitmapAsync(bmp, rawUnsplitPath, trimTransparent: false, dpi: dpiInt);

        var recSet = analysis.Plan.RecommendedIndices.ToHashSet();
        var pairSet = analysis.Plan.PairRepresentativeIndices.ToHashSet();
        var batchTag = Guid.NewGuid().ToString("N")[..8];
        var count = analysis.Crops.Count;
        var cropFiles = new string[count];
        var measurements = new ExistingArtworkMeasurement[count];

        await Task.Run(() =>
        {
            System.Threading.Tasks.Parallel.For(0, count, idx =>
            {
                var crop = analysis.Crops[idx];
                var cropFile = Path.Combine(assetDir, $"split_{batchTag}_{idx}.png");
                var measured = ImageImportHelper.MeasureAndTrimArtwork(crop, trimTransparent: true);
                SkiaBitmapCodec.SaveBitmapAsPng(measured.Bitmap, cropFile, dpi: dpiInt);
                cropFiles[idx] = cropFile;
                measurements[idx] = new ExistingArtworkMeasurement(measured.WidthPx, measured.HeightPx, measured.VerticalContentRatio);

                if (measured.ShouldDispose && !ReferenceEquals(measured.Bitmap, crop))
                    measured.Bitmap.Dispose();
                crop.Dispose();
            });
        });

        var candidates = new List<SplitCandidateVm>(count);
        for (var idx = 0; idx < count; idx++)
        {
            var meas = measurements[idx];
            var cand = new SplitCandidateVm(
                idx, cropFiles[idx], meas.WidthPx, meas.HeightPx, meas.VerticalContentRatio,
                recSet.Contains(idx), pairSet.Contains(idx), analysis.Plan.Regions[idx],
                res.PpiX, res.PpiY)
            {
                ThumbnailPath = await _thumbs.LoadThumbnailAsync(cropFiles[idx], 320)
            };
            candidates.Add(cand);
        }

        var pending = new PendingMultiEyeSplit(
            Path.GetFileName(filePath),
            EyeSourceType.IMAGE,
            rawUnsplitPath,
            fullMeas.WidthPx,
            fullMeas.HeightPx,
            null,
            [],
            null,
            analysis.Plan,
            candidates)
        {
            SourcePpiX = res.PpiX,
            SourcePpiY = res.PpiY,
            HasExplicitDpi = res.HasExplicitMetadata,
            UseOriginalSize = useOriginalSize,
            ImportGroupId = importGroupId,
            ImportGroupName = importGroupName
        };
        pending.PreviewImagePath = await RenderAnnotatedSplitPreviewPathAsync(bmp, analysis.Plan);
        return pending;
    }

    private async Task ImportSingleImageWithSplitCheckAsync(string filePath, bool useOriginalSize = false)
    {
        var res = PngMetadataHelper.ReadImagePhysicalResolution(filePath);
        var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
        using var bmp = await ImageImportHelper.DecodeFileAsync(filePath, 0);
        if (bmp == null)
        {
            StatusMessage = "无法解码所选图片，请确认格式有效";
            return;
        }

        var analysis = await _psdService.ExtractMultiEyeCropsAsync(bmp, stripSolidBackground: false);
        var pending = await BuildImageSplitPendingAsync(filePath, bmp, analysis, res, useOriginalSize);
        if (pending != null)
        {
            ActiveMultiEyeSplit = pending;
            StatusMessage = analysis.Plan.SummaryTitle;
            await PromptAndApplySplitAsync(pending);
            return;
        }

        PushUndoSnapshot();
        var id = $"img_{Guid.NewGuid().ToString("N")[..8]}";
        var destPath = Path.Combine(assetDir, $"{id}.png");
        var (focusBmp, disposeFocus) = ImageImportHelper.CropSingleRegionIfSparseCanvas(bmp, analysis.Plan);
        ExistingArtworkMeasurement measured;
        try
        {
            measured = await SaveMeasuredBitmapAsync(focusBmp, destPath, trimTransparent: true, dpi: (int)Math.Round(res.PpiY));
        }
        finally
        {
            if (disposeFocus) focusBmp.Dispose();
        }
        if (useOriginalSize)
            UpgradePrintDpiForOriginalSizeIfNeeded(res.PpiY, res.HasExplicitMetadata);

        var asset = CreateImportedAsset(
            id, Path.GetFileNameWithoutExtension(filePath), EyeSourceType.IMAGE, destPath, null, null, null, null,
            measured, DefaultImportVerticalMm(), 0, res.PpiX, res.PpiY, useOriginalSize);

        AddAssetsToWorkspace([asset], selectLast: true, importGroupLabel: Path.GetFileNameWithoutExtension(filePath));
        await FlushProjectSaveNowAsync();
        if (useOriginalSize)
        {
            var dpiNote = res.HasExplicitMetadata ? $"{res.PpiY:F0} DPI" : "默认 300 DPI";
            StatusMessage = $"已按原图 1:1 真实尺寸导入「{asset.Name}」（{asset.NominalDiameterMm:F1}mm · {dpiNote} · 原分辨率无损）";
            return;
        }
        await OpenQuickImportDialogAsync(asset, [asset.Id], Config.UnitMode);
    }

    private async Task ImportImagesWithSplitCheckAsync(IReadOnlyList<string> filePaths, bool useOriginalSize = false)
    {
        if (filePaths.Count == 1)
        {
            await ImportSingleImageWithSplitCheckAsync(filePaths[0], useOriginalSize);
            return;
        }

        var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
        var singleAdded = new List<EyeAsset>();
        var splitQueue = new List<PendingMultiEyeSplit>();
        var targetMm = DefaultImportVerticalMm();
        double maxExplicitPpi = 0;
        var batchLabel = filePaths.Count == 1
            ? Path.GetFileNameWithoutExtension(filePaths[0])
            : $"{Path.GetFileNameWithoutExtension(filePaths[0])} 等{filePaths.Count}项";
        var (batchGroupId, batchGroupName) = AllocateImportGroup(batchLabel);

        foreach (var path in filePaths)
        {
            var res = PngMetadataHelper.ReadImagePhysicalResolution(path);
            using var bmp = await ImageImportHelper.DecodeFileAsync(path, 0);
            if (bmp == null) continue;

            var analysis = await _psdService.ExtractMultiEyeCropsAsync(bmp, stripSolidBackground: false);
            var pending = await BuildImageSplitPendingAsync(path, bmp, analysis, res, useOriginalSize, batchGroupId, batchGroupName);
            if (pending != null)
            {
                splitQueue.Add(pending);
                continue;
            }

            if (useOriginalSize && res.HasExplicitMetadata)
                maxExplicitPpi = Math.Max(maxExplicitPpi, res.PpiY);

            var id = $"img_{Guid.NewGuid().ToString("N")[..8]}";
            var destPath = Path.Combine(assetDir, $"{id}.png");
            var (focusBmp, disposeFocus) = ImageImportHelper.CropSingleRegionIfSparseCanvas(bmp, analysis.Plan);
            ExistingArtworkMeasurement meas;
            try
            {
                meas = await SaveMeasuredBitmapAsync(focusBmp, destPath, trimTransparent: true, dpi: (int)Math.Round(res.PpiY));
            }
            finally
            {
                if (disposeFocus) focusBmp.Dispose();
            }
            singleAdded.Add(CreateImportedAsset(
                id, Path.GetFileNameWithoutExtension(path), EyeSourceType.IMAGE, destPath, null, null, null, null,
                meas, targetMm, singleAdded.Count, res.PpiX, res.PpiY, useOriginalSize));
        }

        if (singleAdded.Count > 0)
        {
            PushUndoSnapshot();
            if (useOriginalSize && maxExplicitPpi > 0)
                UpgradePrintDpiForOriginalSizeIfNeeded(maxExplicitPpi, hasExplicitMetadata: true);
            AddAssetsToWorkspace(singleAdded, selectLast: true, explicitGroupId: batchGroupId, importGroupLabel: batchGroupName);
            await FlushProjectSaveNowAsync();
            StatusMessage = useOriginalSize
                ? $"已按原图 1:1 真实尺寸批量导入 {singleAdded.Count} 个眼珠素材（保留各自原始大小与清晰度）"
                : $"已批量导入 {singleAdded.Count} 个单眼素材";
            if (splitQueue.Count == 0 && !useOriginalSize)
            {
                await OpenQuickImportDialogAsync(singleAdded[^1], singleAdded.Select(a => a.Id).ToList(), Config.UnitMode);
                return;
            }
            if (splitQueue.Count == 0)
                return;
        }

        foreach (var pending in splitQueue)
        {
            ActiveMultiEyeSplit = pending;
            StatusMessage = pending.Plan.SummaryTitle;
            await PromptAndApplySplitAsync(pending);
        }

        if (singleAdded.Count == 0 && splitQueue.Count == 0)
            StatusMessage = "未成功解码任何图片";
    }

    private async Task OpenPsdImportAsync(string sourcePath, bool initialUseOriginalSize = false)
    {
        IsBusy = true;
        StatusMessage = "正在解析 PSD/PSB 图层结构与配色组...";
        PsdImportSession? session = null;
        try
        {
            var destTemp = Path.Combine(DesktopStoragePaths.PsdTempDir, $"import_{Guid.NewGuid().ToString("N")[..8]}{Path.GetExtension(sourcePath)}");
            await Task.Run(() => File.Copy(sourcePath, destTemp, overwrite: true));

            var doc = await _psdService.ParseMetadataAsync(destTemp);
            if (doc.Header.ColorMode == PsdColorMode.Cmyk && doc.EffectiveIccProfileBytes.Length >= 132)
            {
                var persistedIcc = await Task.Run(() =>
                    PsdCmykSeparator.PersistCmykIccProfile(doc.EffectiveIccProfileBytes, DesktopStoragePaths.IccProfilesDir));
                if (!string.IsNullOrWhiteSpace(persistedIcc))
                    _psdPathToIccPath[destTemp] = persistedIcc;
            }
            var variants = await _psdService.AnalyzeColorVariantsAsync(destTemp, doc);

            ActivePsdSession?.Dispose();
            session = new PsdImportSession(
                Path.GetFileName(sourcePath),
                destTemp,
                doc,
                variants,
                Config.MultiColorOrderMode,
                initialUseOriginalSize);

            ActivePsdSession = session;
            session.PreloadTask = PreloadPsdSessionThumbnailsAsync(session);
            StatusMessage = $"PSD 解析完成：共 {doc.LayersTopToBottom.Count} 图层，识别 {variants.Variants.Count} 个配色（{session.DpiSummary}）";

            if (PsdDialogRequested == null)
                return;

            var choice = await PsdDialogRequested.Invoke(session);
            session.CancelThumbnails();
            ActivePsdSession = null;
            if (session.PreloadTask != null)
            {
                try { await Task.WhenAny(session.PreloadTask, Task.Delay(400)); } catch { }
            }

            if (choice == null)
            {
                StatusMessage = "已取消 PSD 导入";
                return;
            }

            switch (choice.Kind)
            {
                case PsdImportActionKind.ColorVariants:
                    await ExecutePsdColorVariantsAsync(session, choice.Variants ?? [], choice.IncludeBackground, choice.OrderMode, choice.UseOriginalSize);
                    break;
                case PsdImportActionKind.Composite:
                    await ExecutePsdCompositeAsync(session, choice.IncludeBackground, choice.UseOriginalSize);
                    break;
                case PsdImportActionKind.CustomLayers:
                    await ExecutePsdCustomLayersAsync(session, choice.CustomNodes ?? [], choice.IncludeBackground, choice.UseOriginalSize);
                    break;
                case PsdImportActionKind.SplitBatch:
                    await ExecutePsdSplitBatchAsync(session, choice.SplitIds ?? [], choice.IncludeBackground, choice.UseOriginalSize);
                    break;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"PSD 读取失败: {ex.Message}";
        }
        finally
        {
            ActivePsdSession = null;
            session?.Dispose();
            IsBusy = false;
        }
    }

    private async Task PreloadPsdSessionThumbnailsAsync(PsdImportSession session)
    {
        var token = session.ThumbnailCts.Token;
        try
        {
            using var merged = await _psdService.GetMergedPreviewBitmapAsync(
                session.TempPsdPath, session.Document, includeBackground: true, maxOutputDimension: 1200);
            if (merged != null && !token.IsCancellationRequested)
            {
                var compPath = await _thumbs.SaveTempPreviewAsync(merged, "psd_comp", 1200);
                if (!token.IsCancellationRequested)
                    UiDispatch.Post(() => session.CompositePreviewPath = compPath);
            }

            if (session.VariantCandidates.Count == 0 || token.IsCancellationRequested) return;
            var allIds = session.ColorVariants.Variants.Select(v => v.LayerId).ToHashSet();
            DetectedEyeRegion? firstFocusRegion = null;
            float refW = 1f, refH = 1f;

            foreach (var cand in session.VariantCandidates)
            {
                if (token.IsCancellationRequested) break;
                using var composed = await _psdService.RenderColorVariantPreviewAsync(
                    session.TempPsdPath, session.Document, cand.LayerId, allIds,
                    includeBackground: false, maxOutputDimension: 960);
                if (token.IsCancellationRequested) break;

                // Match Phone APP: zoom-crop directly onto the 1st eyeball so every color card is sharp and clear!
                if (firstFocusRegion == null)
                {
                    var eyePlan = _psdService.AnalyzeMultiEyeBitmap(composed);
                    firstFocusRegion = eyePlan.Regions.FirstOrDefault();
                    refW = Math.Max(1f, composed.Width);
                    refH = Math.Max(1f, composed.Height);
                }

                SKBitmap? croppedFocus = null;
                var saveTarget = composed;
                if (firstFocusRegion is { } reg)
                {
                    int cw = Math.Max(1, composed.Width), ch = Math.Max(1, composed.Height);
                    int cl = Math.Clamp((int)(reg.CropLeft / refW * cw), 0, cw - 1);
                    int ct = Math.Clamp((int)(reg.CropTop / refH * ch), 0, ch - 1);
                    int rw = Math.Clamp((int)(reg.EffectiveCropWidth / refW * cw), 1, cw - cl);
                    int rh = Math.Clamp((int)(reg.EffectiveCropHeight / refH * ch), 1, ch - ct);
                    croppedFocus = SkiaBitmapCodec.CropBitmap(composed, cl, ct, rw, rh);
                    saveTarget = croppedFocus;
                }

                var thumbFile = Path.Combine(DesktopStoragePaths.PsdThumbsDir, $"{Guid.NewGuid().ToString("N")[..8]}_{cand.LayerId}.png");
                await Task.Run(() => SkiaBitmapCodec.SaveBitmapAsPng(saveTarget, thumbFile), token);
                croppedFocus?.Dispose();

                var thumb = await _thumbs.LoadThumbnailAsync(thumbFile, 320);
                if (!token.IsCancellationRequested)
                    UiDispatch.Post(() => cand.ThumbnailPath = thumb);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch
        {
            // Non-fatal thumbnail preload failure
        }
    }

    public async Task ImportPsdColorVariantsAsync(PsdImportSession session, IReadOnlyList<DetectedColorVariantLayer> variants, bool includeBackground, MultiColorOrderMode orderMode, bool useOriginalSize = false)
    {
        IsBusy = true;
        ActivePsdSession = null;
        session.CancelThumbnails();
        try
        {
            await ExecutePsdColorVariantsAsync(session, variants, includeBackground, orderMode, useOriginalSize);
        }
        finally
        {
            session.Dispose();
            IsBusy = false;
        }
    }

    private async Task ExecutePsdColorVariantsAsync(PsdImportSession session, IReadOnlyList<DetectedColorVariantLayer> variants, bool includeBackground, MultiColorOrderMode orderMode, bool useOriginalSize = false)
    {
        if (variants.Count == 0)
        {
            StatusMessage = "请至少勾选 1 个配色图层";
            return;
        }

        StatusMessage = "正在识别首款配色中的对眼结构并生成素材...";
        try
        {
            var ppiX = session.Document.Header.EffectiveHorizontalPpi;
            var ppiY = session.Document.Header.EffectiveVerticalPpi;
            var dpiInt = (int)Math.Round(ppiY);
            var allVariantIds = session.ColorVariants.Variants.Select(v => v.LayerId).ToHashSet();
            var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
            var layersSnapshot = session.Document.LayersTopToBottom.Select(l => l.Node).ToList();
            var firstVariant = variants[0];

            using var firstBmp = await _psdService.RenderColorVariantPreviewAsync(
                session.TempPsdPath, session.Document, firstVariant.LayerId, allVariantIds,
                includeBackground, 0);
            var firstAnalysis = await _psdService.ExtractMultiEyeCropsAsync(firstBmp, stripSolidBackground: false);

            // Step 2: Whenever >= 2 eye regions are detected (whether 1 pair or multiple pairs),
            // let the user confirm pair checkboxes ("勾选成对") or switch to single selection ("单选导入").
            if (firstAnalysis.Crops.Count >= 2 && firstAnalysis.Plan.Regions.Count >= 2 && MultiEyeSplitDialogRequested != null)
            {
                var firstRawFile = Path.Combine(assetDir, $"colorbatch_raw_{Guid.NewGuid().ToString("N")[..8]}.png");
                await Task.Run(() => SkiaBitmapCodec.SaveBitmapAsPng(firstBmp, firstRawFile, dpi: dpiInt));

                var recSet = firstAnalysis.Plan.RecommendedIndices.ToHashSet();
                var pairSet = firstAnalysis.Plan.PairRepresentativeIndices.ToHashSet();
                var candidates = new List<SplitCandidateVm>();

                for (var idx = 0; idx < firstAnalysis.Crops.Count; idx++)
                {
                    var crop = firstAnalysis.Crops[idx];
                    var cropFile = Path.Combine(assetDir, $"split_{Guid.NewGuid().ToString("N")[..8]}_{idx}.png");
                    var meas = await SaveMeasuredBitmapAsync(crop, cropFile, trimTransparent: !includeBackground, dpi: dpiInt);
                    crop.Dispose();

                    var cand = new SplitCandidateVm(
                        idx, cropFile, meas.WidthPx, meas.HeightPx, meas.VerticalContentRatio,
                        recSet.Contains(idx), pairSet.Contains(idx), firstAnalysis.Plan.Regions[idx],
                        ppiX, ppiY)
                    {
                        ThumbnailPath = await _thumbs.LoadThumbnailAsync(cropFile, 320)
                    };
                    candidates.Add(cand);
                }

                var pending = new PendingMultiEyeSplit(
                    session.SourceFileName,
                    EyeSourceType.PSD_LAYER_COMPOSE,
                    null, 0, 0,
                    session.TempPsdPath,
                    layersSnapshot,
                    null,
                    firstAnalysis.Plan,
                    candidates,
                    new PendingColorVariantBatch(session, variants, includeBackground, firstRawFile, orderMode))
                {
                    SourcePpiX = ppiX,
                    SourcePpiY = ppiY,
                    HasExplicitDpi = true,
                    UseOriginalSize = useOriginalSize
                };
                pending.PreviewImagePath = await RenderAnnotatedSplitPreviewPathAsync(firstBmp, firstAnalysis.Plan);

                ActiveMultiEyeSplit = pending;
                StatusMessage = $"已选 {variants.Count} 款颜色 · 请在弹窗确认勾选成对或单选导入";
                await PromptAndApplySplitAsync(pending);
                return;
            }

            PushUndoSnapshot();
            if (useOriginalSize)
                UpgradePrintDpiForOriginalSizeIfNeeded(ppiY, hasExplicitMetadata: true);
            var designGroupId = $"psdc_{Guid.NewGuid().ToString("N")[..8]}";
            var added = new List<EyeAsset>();
            var targetInitMm = DefaultImportVerticalMm();

            async Task IngestVariantAsync(SKBitmap bmp, DetectedColorVariantLayer variant, BitmapMultiEyeAnalysis analysis)
            {
                var pairs = analysis.Plan.DedupedPairGroups;
                if (pairs.Count > 0 && analysis.Plan.Regions.Count >= 2)
                {
                    var p = pairs[0];
                    var regL = analysis.Plan.Regions[p.Left];
                    var regR = analysis.Plan.Regions[p.Right];
                    using var bmpL = SkiaBitmapCodec.CropBitmap(bmp, regL.CropLeft, regL.CropTop, regL.EffectiveCropWidth, regL.EffectiveCropHeight);
                    using var bmpR = SkiaBitmapCodec.CropBitmap(bmp, regR.CropLeft, regR.CropTop, regR.EffectiveCropWidth, regR.EffectiveCropHeight);
                    var id = $"psdc_{Guid.NewGuid().ToString("N")[..8]}";
                    var fileL = Path.Combine(assetDir, $"{id}_l.png");
                    var fileR = Path.Combine(assetDir, $"{id}_r.png");
                    var measL = await SaveMeasuredBitmapAsync(bmpL, fileL, trimTransparent: !includeBackground, dpi: dpiInt);
                    await SaveMeasuredBitmapAsync(bmpR, fileR, trimTransparent: !includeBackground, dpi: dpiInt);
                    added.Add(CreateImportedAsset(
                        id, variant.Name, EyeSourceType.PSD_LAYER_COMPOSE, fileL, fileR,
                        session.TempPsdPath, designGroupId, layersSnapshot, measL, targetInitMm, added.Count, ppiX, ppiY, useOriginalSize));
                }
                else
                {
                    using var cropped = analysis.Plan.Regions.Count > 0
                        ? SkiaBitmapCodec.CropBitmap(bmp,
                            analysis.Plan.Regions[0].CropLeft, analysis.Plan.Regions[0].CropTop,
                            analysis.Plan.Regions[0].EffectiveCropWidth, analysis.Plan.Regions[0].EffectiveCropHeight)
                        : _psdService.TrimTransparentToSquare(bmp);
                    var id = $"psdc_{Guid.NewGuid().ToString("N")[..8]}";
                    var outFile = Path.Combine(assetDir, $"{id}.png");
                    var meas = await SaveMeasuredBitmapAsync(cropped, outFile, trimTransparent: !includeBackground, dpi: dpiInt);
                    added.Add(CreateImportedAsset(
                        id, variant.Name, EyeSourceType.PSD_LAYER_COMPOSE, outFile, null,
                        session.TempPsdPath, designGroupId, layersSnapshot, meas, targetInitMm, added.Count, ppiX, ppiY, useOriginalSize));
                }
                foreach (var c in analysis.Crops) c.Dispose();
            }

            await IngestVariantAsync(firstBmp, firstVariant, firstAnalysis);

            foreach (var variant in variants.Skip(1))
            {
                using var bmp = await _psdService.RenderColorVariantPreviewAsync(
                    session.TempPsdPath, session.Document, variant.LayerId, allVariantIds, includeBackground, 0);
                var analysis = await _psdService.ExtractMultiEyeCropsAsync(bmp);
                await IngestVariantAsync(bmp, variant, analysis);
            }

            AddAssetsToWorkspace(
                added,
                selectLast: true,
                preferredUnitMode: added.Any(a => a.IsPairedAsset) ? LayoutUnitMode.PAIR : null,
                preferredOrderMode: orderMode,
                importGroupLabel: Path.GetFileNameWithoutExtension(session.SourceFileName));
            await FlushProjectSaveNowAsync();
            StatusMessage = useOriginalSize
                ? $"已按 PSD 原尺寸（{ppiY:F0} DPI）导入 {added.Count} 款配色"
                : $"已识别并导入 {added.Count} 款 PSD 配色";
            if (added.Count > 0 && !useOriginalSize)
                await OpenQuickImportDialogAsync(added[^1], added.Select(a => a.Id).ToList(), Config.UnitMode);
        }
        catch (Exception ex)
        {
            StatusMessage = $"PSD 多配色拆解失败: {ex.Message}";
        }
    }

    public async Task ImportPsdCompositeAsync(PsdImportSession session, bool includeBackground, bool useOriginalSize = false)
    {
        IsBusy = true;
        ActivePsdSession = null;
        session.CancelThumbnails();
        try
        {
            await ExecutePsdCompositeAsync(session, includeBackground, useOriginalSize);
        }
        finally
        {
            session.Dispose();
            IsBusy = false;
        }
    }

    private async Task ExecutePsdCompositeAsync(PsdImportSession session, bool includeBackground, bool useOriginalSize = false)
    {
        StatusMessage = "正在合成 PSD 合并视图...";
        try
        {
            using var bmp = await _psdService.GetMergedPreviewBitmapAsync(
                session.TempPsdPath, session.Document, includeBackground, 0);
            if (bmp == null || !PsdSkiaService.HasVisibleOpaquePixels(bmp))
            {
                StatusMessage = "PSD 合并视图未检测到可用像素（可尝试勾选“保留 PSD 背景”或切换图层树模式）";
                return;
            }
            var scaleX = session.Document.Header.Width > 0 ? (double)bmp.Width / session.Document.Header.Width : 1.0;
            var scaleY = session.Document.Header.Height > 0 ? (double)bmp.Height / session.Document.Header.Height : 1.0;
            await IngestComposedBitmapOrOfferSplitAsync(
                bmp,
                session.SourceFileName,
                Path.GetFileNameWithoutExtension(session.SourceFileName),
                EyeSourceType.PSD_COMPOSITE,
                session.TempPsdPath,
                session.Document.LayersTopToBottom.Select(l => l.Node).ToList(),
                includeBackground,
                session.Document.Header.EffectiveHorizontalPpi * scaleX,
                session.Document.Header.EffectiveVerticalPpi * scaleY,
                useOriginalSize);
        }
        catch (Exception ex)
        {
            StatusMessage = $"PSD 合并导入失败: {ex.Message}";
        }
    }

    public async Task ImportPsdCustomLayersAsync(PsdImportSession session, IReadOnlyList<PsdLayerNode> editedNodes, bool includeBackground, bool useOriginalSize = false)
    {
        IsBusy = true;
        ActivePsdSession = null;
        session.CancelThumbnails();
        try
        {
            await ExecutePsdCustomLayersAsync(session, editedNodes, includeBackground, useOriginalSize);
        }
        finally
        {
            session.Dispose();
            IsBusy = false;
        }
    }

    private async Task ExecutePsdCustomLayersAsync(PsdImportSession session, IReadOnlyList<PsdLayerNode> editedNodes, bool includeBackground, bool useOriginalSize = false)
    {
        StatusMessage = "正在按勾选图层流式合成...";
        try
        {
            var bgIds = includeBackground ? [] : _psdService.FindBackgroundLayerIds(session.TempPsdPath, session.Document);
            var effectiveNodes = bgIds.Count > 0
                ? editedNodes.Select(n => bgIds.Contains(n.Id) ? n with { Visible = false } : n).ToList()
                : editedNodes.ToList();

            using var raw = await _psdService.ComposeLayersAsync(session.TempPsdPath, session.Document, effectiveNodes, 0);
            var bmp = (!includeBackground && bgIds.Count == 0 && session.Document.LayersTopToBottom.Count <= 1)
                ? _psdService.StripBorderSolidBackground(raw)
                : raw;

            try
            {
                if (!PsdSkiaService.HasVisibleOpaquePixels(bmp))
                {
                    StatusMessage = "当前勾选的图层组合没有可见像素，请至少保留 1 个有效图像图层";
                    return;
                }
                await IngestComposedBitmapOrOfferSplitAsync(
                    bmp,
                    session.SourceFileName,
                    $"{Path.GetFileNameWithoutExtension(session.SourceFileName)}·图层",
                    EyeSourceType.PSD_LAYER_COMPOSE,
                    session.TempPsdPath,
                    editedNodes,
                    includeBackground,
                    session.Document.Header.EffectiveHorizontalPpi,
                    session.Document.Header.EffectiveVerticalPpi,
                    useOriginalSize);
            }
            finally
            {
                if (!ReferenceEquals(bmp, raw)) bmp.Dispose();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"自定义图层合成失败: {ex.Message}";
        }
    }

    public async Task ImportPsdSplitBatchAsync(PsdImportSession session, HashSet<string> selectedIds, bool includeBackground, bool useOriginalSize = false)
    {
        IsBusy = true;
        ActivePsdSession = null;
        session.CancelThumbnails();
        try
        {
            await ExecutePsdSplitBatchAsync(session, selectedIds, includeBackground, useOriginalSize);
        }
        finally
        {
            session.Dispose();
            IsBusy = false;
        }
    }

    private async Task ExecutePsdSplitBatchAsync(PsdImportSession session, HashSet<string> selectedIds, bool includeBackground, bool useOriginalSize = false)
    {
        StatusMessage = "正在逐组拆解 PSD 独立图层...";
        try
        {
            var ppiX = session.Document.Header.EffectiveHorizontalPpi;
            var ppiY = session.Document.Header.EffectiveVerticalPpi;
            var dpiInt = (int)Math.Round(ppiY);
            var rawItems = await _psdService.SplitIntoIndependentEyesAsync(
                session.TempPsdPath, session.Document, selectedIds.Count > 0 ? selectedIds : null, includeBackground, 0);
            if (rawItems.Count == 0)
            {
                StatusMessage = "所选图层组内未发现可提取像素";
                return;
            }
            var items = SortSplitItemsReadingOrder(rawItems);

            var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
            var layersSnapshot = session.Document.LayersTopToBottom.Select(l => l.Node).ToList();

            var resolved = new List<(string GroupId, string Name, SKBitmap Bitmap)>();
            foreach (var item in items)
            {
                var inner = await _psdService.ExtractMultiEyeCropsAsync(item.Bitmap);
                if (inner.Crops.Count >= 2)
                {
                    for (var i = 0; i < inner.Crops.Count; i++)
                        resolved.Add((item.GroupOrLayerId, $"{item.Name}_{i + 1}", inner.Crops[i]));
                    item.Bitmap.Dispose();
                }
                else
                {
                    foreach (var c in inner.Crops) c.Dispose();
                    resolved.Add((item.GroupOrLayerId, item.Name, item.Bitmap));
                }
            }

            if (resolved.Count >= 2 && MultiEyeSplitDialogRequested != null)
            {
                var splitPlan = await _psdService.AnalyzePreSegmentedBitmapsAsync(resolved.Select(r => r.Bitmap).ToList());
                var recSet = splitPlan.RecommendedIndices.ToHashSet();
                var pairSet = splitPlan.PairRepresentativeIndices.ToHashSet();
                var candidates = new List<SplitCandidateVm>();

                for (var idx = 0; idx < resolved.Count; idx++)
                {
                    var (_, _, rbmp) = resolved[idx];
                    var cropFile = Path.Combine(assetDir, $"split_{Guid.NewGuid().ToString("N")[..8]}_{idx}.png");
                    var meas = await SaveMeasuredBitmapAsync(rbmp, cropFile, trimTransparent: !includeBackground, dpi: dpiInt);
                    var region = splitPlan.Regions.ElementAtOrDefault(idx) ?? new DetectedEyeRegion(idx, 0, 0, meas.WidthPx, meas.HeightPx, 0, 0, Math.Max(meas.WidthPx, meas.HeightPx), meas.WidthPx * 0.5f, meas.HeightPx * 0.5f, meas.WidthPx * meas.HeightPx, idx / 2, idx % 2, meas.WidthPx, meas.HeightPx);
                    var cand = new SplitCandidateVm(
                        idx, cropFile, meas.WidthPx, meas.HeightPx, meas.VerticalContentRatio,
                        recSet.Contains(idx), pairSet.Contains(idx), region,
                        ppiX, ppiY)
                    {
                        ThumbnailPath = await _thumbs.LoadThumbnailAsync(cropFile, 320)
                    };
                    candidates.Add(cand);
                }

                // Render crisp numbered montage preview showing all extracted groups/eyes clearly
                var montagePath = await RenderSplitMontagePreviewPathAsync(resolved.Select(r => r.Bitmap).ToList(), splitPlan);
                foreach (var (_, _, rbmp) in resolved) rbmp.Dispose();

                var pending = new PendingMultiEyeSplit(
                    session.SourceFileName,
                    EyeSourceType.PSD_EXTRACTED_ITEM,
                    null, 0, 0,
                    session.TempPsdPath,
                    layersSnapshot,
                    null,
                    splitPlan,
                    candidates)
                {
                    PreviewImagePath = montagePath,
                    SourcePpiX = ppiX,
                    SourcePpiY = ppiY,
                    HasExplicitDpi = true,
                    UseOriginalSize = useOriginalSize
                };
                ActiveMultiEyeSplit = pending;
                StatusMessage = splitPlan.SummaryTitle;
                await PromptAndApplySplitAsync(pending);
                return;
            }

            PushUndoSnapshot();
            if (useOriginalSize)
                UpgradePrintDpiForOriginalSizeIfNeeded(ppiY, hasExplicitMetadata: true);
            var targetMm = DefaultImportVerticalMm();
            var added = new List<EyeAsset>();
            var sharedBatchDesignGroupId = resolved.Count >= 2 ? $"psdb_{Guid.NewGuid().ToString("N")[..8]}" : null;

            foreach (var (gid, name, rbmp) in resolved)
            {
                using var bmp = rbmp;
                var id = $"psde_{Guid.NewGuid().ToString("N")[..8]}";
                var outFile = Path.Combine(assetDir, $"{id}.png");
                var meas = await SaveMeasuredBitmapAsync(bmp, outFile, trimTransparent: !includeBackground, dpi: dpiInt);
                added.Add(CreateImportedAsset(
                    id, name, EyeSourceType.PSD_EXTRACTED_ITEM, outFile, null,
                    session.TempPsdPath, sharedBatchDesignGroupId ?? gid, layersSnapshot, meas, targetMm, added.Count, ppiX, ppiY, useOriginalSize));
            }

            AddAssetsToWorkspace(added, selectLast: true, importGroupLabel: Path.GetFileNameWithoutExtension(session.SourceFileName));
            await FlushProjectSaveNowAsync();
            StatusMessage = useOriginalSize
                ? $"已按 PSD 原尺寸（{ppiY:F0} DPI）拆解导入 {added.Count} 组眼珠"
                : $"已从 PSD 独立拆解 {added.Count} 组眼珠";
            if (added.Count > 0 && !useOriginalSize)
                await OpenQuickImportDialogAsync(added[^1], added.Select(a => a.Id).ToList(), Config.UnitMode);
        }
        catch (Exception ex)
        {
            StatusMessage = $"PSD 图层拆解失败: {ex.Message}";
        }
    }

    private async Task IngestComposedBitmapOrOfferSplitAsync(
        SKBitmap bmp,
        string sourceFileName,
        string baseName,
        EyeSourceType sourceType,
        string psdSourcePath,
        IReadOnlyList<PsdLayerNode> layers,
        bool includeBackground,
        double ppiX,
        double ppiY,
        bool useOriginalSize)
    {
        var dpiInt = (int)Math.Round(ppiY);
        var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
        var analysis = await _psdService.ExtractMultiEyeCropsAsync(bmp, stripSolidBackground: false);

        if (analysis.Plan.Regions.Count >= 2 && analysis.Crops.Count >= 2)
        {
            var unsplitPath = Path.Combine(assetDir, $"psd_raw_{Guid.NewGuid().ToString("N")[..8]}.png");
            var fullMeas = await SaveMeasuredBitmapAsync(bmp, unsplitPath, trimTransparent: !includeBackground, dpi: dpiInt);
            var recSet = analysis.Plan.RecommendedIndices.ToHashSet();
            var pairSet = analysis.Plan.PairRepresentativeIndices.ToHashSet();
            var candidates = new List<SplitCandidateVm>();

            for (var idx = 0; idx < analysis.Crops.Count; idx++)
            {
                var crop = analysis.Crops[idx];
                var cropFile = Path.Combine(assetDir, $"split_{Guid.NewGuid().ToString("N")[..8]}_{idx}.png");
                var cropMeas = await SaveMeasuredBitmapAsync(crop, cropFile, trimTransparent: !includeBackground, dpi: dpiInt);
                crop.Dispose();

                var cand = new SplitCandidateVm(
                    idx, cropFile, cropMeas.WidthPx, cropMeas.HeightPx, cropMeas.VerticalContentRatio,
                    recSet.Contains(idx), pairSet.Contains(idx), analysis.Plan.Regions[idx],
                    ppiX, ppiY)
                {
                    ThumbnailPath = await _thumbs.LoadThumbnailAsync(cropFile, 320)
                };
                candidates.Add(cand);
            }

            var pending = new PendingMultiEyeSplit(
                sourceFileName, sourceType, unsplitPath, fullMeas.WidthPx, fullMeas.HeightPx,
                psdSourcePath, layers, null, analysis.Plan, candidates)
            {
                AutoStripWhiteBackground = false,
                UseOriginalSize = useOriginalSize,
                SourcePpiX = ppiX,
                SourcePpiY = ppiY,
                HasExplicitDpi = true,
                UnsplitVerticalContentRatio = fullMeas.VerticalContentRatio,
                PreviewImagePath = await RenderAnnotatedSplitPreviewPathAsync(bmp, analysis.Plan)
            };
            ActiveMultiEyeSplit = pending;
            StatusMessage = analysis.Plan.SummaryTitle;
            await PromptAndApplySplitAsync(pending);
            return;
        }

        foreach (var c in analysis.Crops) c.Dispose();

        PushUndoSnapshot();
        var id = $"psd_{Guid.NewGuid().ToString("N")[..8]}";
        var outFile = Path.Combine(assetDir, $"{id}.png");
        var (focusBmp, disposeFocus) = !includeBackground
            ? ImageImportHelper.CropSingleRegionIfSparseCanvas(bmp, analysis.Plan)
            : (bmp, false);
        ExistingArtworkMeasurement meas;
        try
        {
            meas = await SaveMeasuredBitmapAsync(focusBmp, outFile, trimTransparent: !includeBackground, dpi: dpiInt);
        }
        finally
        {
            if (disposeFocus) focusBmp.Dispose();
        }
        if (useOriginalSize)
            UpgradePrintDpiForOriginalSizeIfNeeded(ppiY, hasExplicitMetadata: true);
        var asset = CreateImportedAsset(
            id, baseName, sourceType, outFile, null, psdSourcePath, null, layers,
            meas, DefaultImportVerticalMm(), 0, ppiX, ppiY, useOriginalSize);
        AddAssetsToWorkspace([asset], selectLast: true, importGroupLabel: Path.GetFileNameWithoutExtension(sourceFileName));
        await FlushProjectSaveNowAsync();
        StatusMessage = useOriginalSize
            ? $"已按 PSD 原尺寸（{asset.NominalDiameterMm:F1}mm · {ppiY:F0} DPI）导入「{baseName}」"
            : $"已导入 PSD「{baseName}」";
        if (!useOriginalSize)
            await OpenQuickImportDialogAsync(asset, [asset.Id], Config.UnitMode);
    }

    private async Task PromptAndApplySplitAsync(PendingMultiEyeSplit pending)
    {
        if (MultiEyeSplitDialogRequested == null) return;
        var decision = await MultiEyeSplitDialogRequested.Invoke(pending);
        if (decision == null)
        {
            DismissMultiEyeSplit(pending);
            StatusMessage = "已取消多眼区拆分导入";
            return;
        }

        pending.UseOriginalSize = decision.UseOriginalSize;
        switch (decision.Kind)
        {
            case MultiEyeSplitActionKind.Pairs:
                await ConfirmMultiEyeSplitAsPairsAsync(pending, decision.SelectedPairs, decision.AutoStripWhiteBackground, decision.UseOriginalSize);
                break;
            case MultiEyeSplitActionKind.Singles:
                await ConfirmMultiEyeSplitSelectedAsync(pending, decision.SelectedSingleIndices, decision.AutoStripWhiteBackground, decision.UseOriginalSize);
                break;
            case MultiEyeSplitActionKind.Unsplit:
                await ImportMultiEyeUnsplitAsync(pending, decision.UseOriginalSize);
                break;
        }
    }

    private async Task<Dictionary<int, ExistingArtworkMeasurement>> ApplyStripBackgroundIfRequestedAsync(
        PendingMultiEyeSplit pending,
        IEnumerable<int> usedIndices,
        bool autoStripWhiteBackground)
    {
        var overrides = new Dictionary<int, ExistingArtworkMeasurement>();
        if (!autoStripWhiteBackground)
            return overrides;

        var candByIdx = pending.Candidates.ToDictionary(c => c.Index);
        foreach (var idx in usedIndices.Distinct())
        {
            if (!candByIdx.TryGetValue(idx, out var cand) || !File.Exists(cand.CropFilePath)) continue;
            using var rawCrop = await ImageImportHelper.DecodeFileAsync(cand.CropFilePath, 0);
            using var stripped = ImageImportHelper.StripOuterSolidBackgroundAndTrim(rawCrop, stripSolidBackground: true);
            var meas = await SaveMeasuredBitmapAsync(stripped, cand.CropFilePath, trimTransparent: false);
            overrides[idx] = meas;
        }
        return overrides;
    }

    public async Task ConfirmMultiEyeSplitAsPairsAsync(
        PendingMultiEyeSplit pending,
        IReadOnlyList<(int Left, int Right)>? explicitPairs = null,
        bool autoStripWhiteBackground = false,
        bool? useOriginalSizeOverride = null)
    {
        ActiveMultiEyeSplit = null;
        var useOrig = useOriginalSizeOverride ?? pending.UseOriginalSize;
        var pairs = explicitPairs != null
            ? explicitPairs.Where(p => pending.Candidates.Any(c => c.Index == p.Left) && pending.Candidates.Any(c => c.Index == p.Right)).ToList()
            : (pending.PairCandidates.Count > 0
                ? pending.PairCandidates.Where(p => p.IsSelected).Select(p => (p.LeftIndex, p.RightIndex)).ToList()
                : pending.Plan.DedupedPairGroups.ToList());

        if (pairs.Count == 0)
            pairs = pending.Plan.DedupedPairGroups.ToList();

        if (pairs.Count == 0)
        {
            await ConfirmMultiEyeSplitSelectedAsync(pending, autoStripWhiteBackground: autoStripWhiteBackground, useOriginalSizeOverride: useOrig);
            return;
        }

        IsBusy = true;
        try
        {
            if (pending.ColorVariantBatch is { } batch)
            {
                await ExecuteColorVariantBatchPairsAsync(pending, batch, pairs, useOrig);
                return;
            }

            PushUndoSnapshot();
            if (useOrig)
                UpgradePrintDpiForOriginalSizeIfNeeded(pending.SourcePpiY, pending.HasExplicitDpi);
            var candByIdx = pending.Candidates.ToDictionary(c => c.Index);
            var usedIndices = pairs.SelectMany(p => new[] { p.Item1, p.Item2 }).ToHashSet();
            var rawOverrides = await ApplyStripBackgroundIfRequestedAsync(pending, usedIndices, autoStripWhiteBackground);
            DeleteUnusedSplitFiles(pending, usedIndices);

            var baseName = Path.GetFileNameWithoutExtension(pending.SourceFileName);
            var added = new List<EyeAsset>();
            var targetMm = DefaultImportVerticalMm();
            var prefix = $"split_{Guid.NewGuid().ToString("N")[..8]}";
            var sharedGroupId = pending.PsdGroupId ?? prefix;
            var isLargeBatch = pairs.Count > 12;
            var isMegaSheet = pairs.Count > 60;

            // Map detected same-color variant families (e.g. No-Heart + Heart) onto selected pairs
            var pairMetaLookup = new Dictionary<(int Left, int Right), (int FamIdx, string? SwatchHex)>();
            for (var pi = 0; pi < pending.Plan.PairGroups.Count; pi++)
            {
                var p = pending.Plan.PairGroups[pi];
                var fi = pending.Plan.PairColorFamilyIndices != null && pi < pending.Plan.PairColorFamilyIndices.Count
                    ? pending.Plan.PairColorFamilyIndices[pi]
                    : 0;
                string? hex = null;
                if (pending.Plan.PairSwatchArgbs != null && pi < pending.Plan.PairSwatchArgbs.Count)
                {
                    var argb = pending.Plan.PairSwatchArgbs[pi];
                    hex = $"#{(argb >> 16) & 0xFF:X2}{(argb >> 8) & 0xFF:X2}{argb & 0xFF:X2}";
                }
                pairMetaLookup.TryAdd(p, (fi, hex));
            }

            var selectedFamCounts = new Dictionary<int, int>();
            foreach (var p in pairs)
            {
                if (pairMetaLookup.TryGetValue(p, out var pm) && pm.FamIdx > 0)
                {
                    selectedFamCounts.TryGetValue(pm.FamIdx, out var c);
                    selectedFamCounts[pm.FamIdx] = c + 1;
                }
            }
            var activeFamOrder = new Dictionary<int, (string Id, string Name, string Hex)>();
            var nextFamNum = NextAvailableColorFamilyNumber();
            foreach (var p in pairs)
            {
                if (pairMetaLookup.TryGetValue(p, out var pm) &&
                    pm.FamIdx > 0 &&
                    selectedFamCounts.TryGetValue(pm.FamIdx, out var cnt) &&
                    cnt >= 2 &&
                    !activeFamOrder.ContainsKey(pm.FamIdx))
                {
                    activeFamOrder[pm.FamIdx] = (
                        $"cf_{prefix}_{pm.FamIdx}",
                        $"色组 {nextFamNum++}",
                        pm.SwatchHex ?? "#2563EB");
                }
            }

            for (var i = 0; i < pairs.Count; i++)
            {
                var (lIdx, rIdx) = pairs[i];
                if (!candByIdx.TryGetValue(lIdx, out var lc) || !candByIdx.TryGetValue(rIdx, out var rc))
                    continue;
                var label = pairs.Count > 1 ? $"{baseName}·第{i + 1}对" : $"{baseName}·对眼";
                var measL = rawOverrides.TryGetValue(lIdx, out var m)
                    ? m
                    : new ExistingArtworkMeasurement(lc.WidthPx, lc.HeightPx, lc.VerticalContentRatio);
                var asset = CreateImportedAsset(
                    $"pair_{Guid.NewGuid().ToString("N")[..8]}",
                    label,
                    pending.SourceType,
                    lc.CropFilePath,
                    rc.CropFilePath,
                    pending.PsdSourcePath,
                    sharedGroupId,
                    pending.PsdLayers,
                    measL,
                    targetMm,
                    added.Count,
                    pending.SourcePpiX,
                    pending.SourcePpiY,
                    useOrig);
                if (isLargeBatch)
                    asset = asset with { DesiredCount = 1 };
                if (pairMetaLookup.TryGetValue((lIdx, rIdx), out var pm) &&
                    activeFamOrder.TryGetValue(pm.FamIdx, out var famInfo))
                {
                    asset = asset with
                    {
                        ColorFamilyId = famInfo.Id,
                        ColorFamilyName = famInfo.Name,
                        ColorFamilyHex = famInfo.Hex
                    };
                }
                added.Add(asset);
            }

            FillStrategy? preferredStrategy = isMegaSheet ? FillStrategy.MIXED_BATCH : null;
            AddAssetsToWorkspace(
                added,
                selectLast: true,
                preferredUnitMode: LayoutUnitMode.PAIR,
                preferredFillStrategy: preferredStrategy,
                explicitGroupId: pending.ImportGroupId,
                importGroupLabel: pending.ImportGroupName ?? Path.GetFileNameWithoutExtension(pending.SourceFileName));
            await FlushProjectSaveNowAsync();
            var famSummary = activeFamOrder.Count > 0 ? $"（已自动绑定 {activeFamOrder.Count} 组同色小组）" : "";
            StatusMessage = useOrig
                ? $"已按原图 1:1 真实尺寸提取 {added.Count} 对眼珠{famSummary}"
                : $"已提取 {added.Count} 对眼珠并设为成对排布{famSummary}";
            if (added.Count > 0 && !useOrig)
                await OpenQuickImportDialogAsync(added[^1], added.Select(a => a.Id).ToList(), LayoutUnitMode.PAIR, preferredStrategy);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteColorVariantBatchPairsAsync(PendingMultiEyeSplit pending, PendingColorVariantBatch batch, List<(int Left, int Right)> pairs, bool useOrig)
    {
        StatusMessage = $"正在按所选 {pairs.Count} 对眼批量合成 {batch.Variants.Count} 款颜色...";
        PushUndoSnapshot();
        if (useOrig)
            UpgradePrintDpiForOriginalSizeIfNeeded(pending.SourcePpiY, pending.HasExplicitDpi);

        var dpiInt = (int)Math.Round(pending.SourcePpiY);
        var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
        var candByIdx = pending.Candidates.ToDictionary(c => c.Index);
        var usedIndices = pairs.SelectMany(p => new[] { p.Left, p.Right }).ToHashSet();
        DeleteUnusedSplitFiles(pending, usedIndices);
        TryDeleteFile(batch.FirstColorBitmapFile);

        var targetMm = DefaultImportVerticalMm();
        var batchPrefix = $"psdc_{Guid.NewGuid().ToString("N")[..8]}";
        var allVariantIds = batch.Session.ColorVariants.Variants.Select(v => v.LayerId).ToHashSet();
        var buckets = pairs.Select(_ => new List<EyeAsset>()).ToArray();
        var firstVariant = batch.Variants[0];
        var codeOffset = 0;

        for (var seq = 0; seq < pairs.Count; seq++)
        {
            var (lIdx, rIdx) = pairs[seq];
            if (!candByIdx.TryGetValue(lIdx, out var lc) || !candByIdx.TryGetValue(rIdx, out var rc)) continue;
            var suffix = pairs.Count > 1 ? $"_第{seq + 1}对" : "";
            buckets[seq].Add(CreateImportedAsset(
                $"psdc_{Guid.NewGuid().ToString("N")[..8]}",
                $"{firstVariant.Name}{suffix}",
                EyeSourceType.PSD_LAYER_COMPOSE,
                lc.CropFilePath,
                rc.CropFilePath,
                pending.PsdSourcePath,
                batchPrefix,
                pending.PsdLayers,
                new ExistingArtworkMeasurement(lc.WidthPx, lc.HeightPx, lc.VerticalContentRatio),
                targetMm,
                codeOffset++,
                pending.SourcePpiX,
                pending.SourcePpiY,
                useOrig));
        }

        float refW = Math.Max(1, pending.Plan.SourceWidth);
        float refH = Math.Max(1, pending.Plan.SourceHeight);
        int docW = Math.Max(1, batch.Session.Document.Header.Width);
        int docH = Math.Max(1, batch.Session.Document.Header.Height);

        (int Left, int Top, int Width, int Height) MapRegionToDoc(DetectedEyeRegion r)
        {
            int cl = Math.Clamp((int)(r.CropLeft / refW * docW), 0, docW - 1);
            int ct = Math.Clamp((int)(r.CropTop / refH * docH), 0, docH - 1);
            int cw = Math.Clamp((int)(r.EffectiveCropWidth / refW * docW), 1, docW - cl);
            int ch = Math.Clamp((int)(r.EffectiveCropHeight / refH * docH), 1, docH - ct);
            return (cl, ct, cw, ch);
        }

        var pairJobs = new List<(int BucketIdx, (int Left, int Top, int Width, int Height) LeftRect, (int Left, int Top, int Width, int Height) RightRect)>();
        var flatRects = new List<(int Left, int Top, int Width, int Height)>(pairs.Count * 2);
        for (var seq = 0; seq < pairs.Count; seq++)
        {
            var (lIdx, rIdx) = pairs[seq];
            var regL = pending.Plan.Regions.ElementAtOrDefault(lIdx);
            var regR = pending.Plan.Regions.ElementAtOrDefault(rIdx);
            if (regL == null || regR == null) continue;
            var rectL = MapRegionToDoc(regL);
            var rectR = MapRegionToDoc(regR);
            pairJobs.Add((seq, rectL, rectR));
            flatRects.Add(rectL);
            flatRects.Add(rectR);
        }

        foreach (var variant in batch.Variants.Skip(1))
        {
            var crops = await _psdService.RenderColorVariantCropsAsync(
                batch.Session.TempPsdPath, batch.Session.Document, variant.LayerId, allVariantIds, flatRects, batch.IncludeBackground);
            try
            {
                for (var jobIdx = 0; jobIdx < pairJobs.Count; jobIdx++)
                {
                    var seq = pairJobs[jobIdx].BucketIdx;
                    var cropL = crops[jobIdx * 2];
                    var cropR = crops[jobIdx * 2 + 1];
                    var id = $"psdc_{Guid.NewGuid().ToString("N")[..8]}";
                    var fileL = Path.Combine(assetDir, $"{id}_l.png");
                    var fileR = Path.Combine(assetDir, $"{id}_r.png");
                    var measL = await SaveMeasuredBitmapAsync(cropL, fileL, trimTransparent: !batch.IncludeBackground, dpi: dpiInt);
                    await SaveMeasuredBitmapAsync(cropR, fileR, trimTransparent: !batch.IncludeBackground, dpi: dpiInt);

                    var suffix = pairs.Count > 1 ? $"_第{seq + 1}对" : "";
                    buckets[seq].Add(CreateImportedAsset(
                        id,
                        $"{variant.Name}{suffix}",
                        EyeSourceType.PSD_LAYER_COMPOSE,
                        fileL,
                        fileR,
                        pending.PsdSourcePath,
                        batchPrefix,
                        pending.PsdLayers,
                        measL,
                        targetMm,
                        codeOffset++,
                        pending.SourcePpiX,
                        pending.SourcePpiY,
                        useOrig));
                }
            }
            finally
            {
                foreach (var c in crops) c.Dispose();
            }
        }

        batch.Session.Dispose();
        var added = buckets.SelectMany(b => b).ToList();
        AddAssetsToWorkspace(
            added,
            selectLast: true,
            preferredUnitMode: LayoutUnitMode.PAIR,
            preferredOrderMode: batch.OrderMode,
            explicitGroupId: pending.ImportGroupId,
            importGroupLabel: pending.ImportGroupName ?? Path.GetFileNameWithoutExtension(pending.SourceFileName));
        await FlushProjectSaveNowAsync();
        StatusMessage = useOrig
            ? $"已按 PSD 原尺寸（{pending.SourcePpiY:F0} DPI）批量提取 {added.Count} 组对眼"
            : $"已从 {batch.Variants.Count} 款配色批量提取 {added.Count} 组对眼";
        if (added.Count > 0 && !useOrig)
            await OpenQuickImportDialogAsync(added[^1], added.Select(a => a.Id).ToList(), LayoutUnitMode.PAIR);
    }

    private async Task ExecuteColorVariantBatchSinglesAsync(PendingMultiEyeSplit pending, PendingColorVariantBatch batch, IReadOnlyList<int> selectedIndices, bool useOrig)
    {
        StatusMessage = $"正在按单选 {selectedIndices.Count} 颗眼位批量提取 {batch.Variants.Count} 款颜色...";
        PushUndoSnapshot();
        if (useOrig)
            UpgradePrintDpiForOriginalSizeIfNeeded(pending.SourcePpiY, pending.HasExplicitDpi);

        var dpiInt = (int)Math.Round(pending.SourcePpiY);
        var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
        var candByIdx = pending.Candidates.ToDictionary(c => c.Index);
        var usedSet = selectedIndices.ToHashSet();
        DeleteUnusedSplitFiles(pending, usedSet);
        TryDeleteFile(batch.FirstColorBitmapFile);

        var targetMm = DefaultImportVerticalMm();
        var batchPrefix = $"psds_{Guid.NewGuid().ToString("N")[..8]}";
        var allVariantIds = batch.Session.ColorVariants.Variants.Select(v => v.LayerId).ToHashSet();
        var buckets = selectedIndices.Select(_ => new List<EyeAsset>()).ToArray();
        var firstVariant = batch.Variants[0];
        var codeOffset = 0;

        for (var seq = 0; seq < selectedIndices.Count; seq++)
        {
            var idx = selectedIndices[seq];
            if (!candByIdx.TryGetValue(idx, out var cand)) continue;
            var suffix = selectedIndices.Count > 1 ? $"_#{idx + 1}" : "";
            buckets[seq].Add(CreateImportedAsset(
                $"psdc_{Guid.NewGuid().ToString("N")[..8]}",
                $"{firstVariant.Name}{suffix}",
                EyeSourceType.PSD_LAYER_COMPOSE,
                cand.CropFilePath,
                null,
                pending.PsdSourcePath,
                batchPrefix,
                pending.PsdLayers,
                new ExistingArtworkMeasurement(cand.WidthPx, cand.HeightPx, cand.VerticalContentRatio),
                targetMm,
                codeOffset++,
                pending.SourcePpiX,
                pending.SourcePpiY,
                useOrig));
        }

        float refW = Math.Max(1, pending.Plan.SourceWidth);
        float refH = Math.Max(1, pending.Plan.SourceHeight);
        int docW = Math.Max(1, batch.Session.Document.Header.Width);
        int docH = Math.Max(1, batch.Session.Document.Header.Height);

        var singleJobs = new List<(int BucketIdx, int Index, (int Left, int Top, int Width, int Height) Rect)>();
        var cropRects = new List<(int Left, int Top, int Width, int Height)>(selectedIndices.Count);
        for (var seq = 0; seq < selectedIndices.Count; seq++)
        {
            var idx = selectedIndices[seq];
            var reg = pending.Plan.Regions.ElementAtOrDefault(idx);
            if (reg == null) continue;
            int cl = Math.Clamp((int)(reg.CropLeft / refW * docW), 0, docW - 1);
            int ct = Math.Clamp((int)(reg.CropTop / refH * docH), 0, docH - 1);
            int cw = Math.Clamp((int)(reg.EffectiveCropWidth / refW * docW), 1, docW - cl);
            int ch = Math.Clamp((int)(reg.EffectiveCropHeight / refH * docH), 1, docH - ct);
            var rect = (cl, ct, cw, ch);
            singleJobs.Add((seq, idx, rect));
            cropRects.Add(rect);
        }

        foreach (var variant in batch.Variants.Skip(1))
        {
            var crops = await _psdService.RenderColorVariantCropsAsync(
                batch.Session.TempPsdPath, batch.Session.Document, variant.LayerId, allVariantIds, cropRects, batch.IncludeBackground);
            try
            {
                for (var jobIdx = 0; jobIdx < singleJobs.Count; jobIdx++)
                {
                    var (seq, idx, _) = singleJobs[jobIdx];
                    var crop = crops[jobIdx];
                    var id = $"psdc_{Guid.NewGuid().ToString("N")[..8]}";
                    var outFile = Path.Combine(assetDir, $"{id}.png");
                    var meas = await SaveMeasuredBitmapAsync(crop, outFile, trimTransparent: !batch.IncludeBackground, dpi: dpiInt);

                    var suffix = selectedIndices.Count > 1 ? $"_#{idx + 1}" : "";
                    buckets[seq].Add(CreateImportedAsset(
                        id,
                        $"{variant.Name}{suffix}",
                        EyeSourceType.PSD_LAYER_COMPOSE,
                        outFile,
                        null,
                        pending.PsdSourcePath,
                        batchPrefix,
                        pending.PsdLayers,
                        meas,
                        targetMm,
                        codeOffset++,
                        pending.SourcePpiX,
                        pending.SourcePpiY,
                        useOrig));
                }
            }
            finally
            {
                foreach (var c in crops) c.Dispose();
            }
        }

        batch.Session.Dispose();
        var added = buckets.SelectMany(b => b).ToList();
        AddAssetsToWorkspace(
            added,
            selectLast: true,
            preferredUnitMode: LayoutUnitMode.SINGLE,
            preferredOrderMode: batch.OrderMode,
            explicitGroupId: pending.ImportGroupId,
            importGroupLabel: pending.ImportGroupName ?? Path.GetFileNameWithoutExtension(pending.SourceFileName));
        await FlushProjectSaveNowAsync();
        StatusMessage = useOrig
            ? $"已按 PSD 原尺寸（{pending.SourcePpiY:F0} DPI）单选提取 {added.Count} 颗单瞳"
            : $"已从 {batch.Variants.Count} 款配色单选提取 {added.Count} 颗单瞳素材";
        if (added.Count > 0 && !useOrig)
            await OpenQuickImportDialogAsync(added[^1], added.Select(a => a.Id).ToList(), LayoutUnitMode.SINGLE);
    }

    public async Task ConfirmMultiEyeSplitSelectedAsync(
        PendingMultiEyeSplit pending,
        IReadOnlyList<int>? explicitIndices = null,
        bool autoStripWhiteBackground = false,
        bool? useOriginalSizeOverride = null)
    {
        ActiveMultiEyeSplit = null;
        var useOrig = useOriginalSizeOverride ?? pending.UseOriginalSize;
        var selected = explicitIndices != null
            ? explicitIndices.Select(i => pending.Candidates.FirstOrDefault(c => c.Index == i)).OfType<SplitCandidateVm>().ToList()
            : pending.Candidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0) selected = pending.Candidates.Take(1).ToList();
        if (selected.Count == 0) return;

        IsBusy = true;
        try
        {
            if (pending.ColorVariantBatch is { } batch)
            {
                await ExecuteColorVariantBatchSinglesAsync(pending, batch, selected.Select(c => c.Index).ToList(), useOrig);
                return;
            }

            PushUndoSnapshot();
            if (useOrig)
                UpgradePrintDpiForOriginalSizeIfNeeded(pending.SourcePpiY, pending.HasExplicitDpi);
            var usedIndices = selected.Select(c => c.Index).ToHashSet();
            var rawOverrides = await ApplyStripBackgroundIfRequestedAsync(pending, usedIndices, autoStripWhiteBackground);
            DeleteUnusedSplitFiles(pending, usedIndices);

            var baseName = Path.GetFileNameWithoutExtension(pending.SourceFileName);
            var targetMm = DefaultImportVerticalMm();
            var isLargeBatch = selected.Count > 12;
            var isMegaSheet = selected.Count > 60;
            var added = selected.Select((cand, idx) =>
            {
                var meas = rawOverrides.TryGetValue(cand.Index, out var m)
                    ? m
                    : new ExistingArtworkMeasurement(cand.WidthPx, cand.HeightPx, cand.VerticalContentRatio);
                var asset = CreateImportedAsset(
                    $"eye_{Guid.NewGuid().ToString("N")[..8]}",
                    selected.Count > 1 ? $"{baseName}_{cand.Index + 1}" : baseName,
                    pending.SourceType,
                    cand.CropFilePath,
                    null,
                    pending.PsdSourcePath,
                    pending.PsdGroupId,
                    pending.PsdLayers,
                    meas,
                    targetMm,
                    idx,
                    pending.SourcePpiX,
                    pending.SourcePpiY,
                    useOrig);
                return isLargeBatch ? asset with { DesiredCount = 1 } : asset;
            }).ToList();

            FillStrategy? preferredStrategy = isMegaSheet ? FillStrategy.MIXED_BATCH : null;
            AddAssetsToWorkspace(
                added,
                selectLast: true,
                preferredUnitMode: LayoutUnitMode.SINGLE,
                preferredFillStrategy: preferredStrategy,
                explicitGroupId: pending.ImportGroupId,
                importGroupLabel: pending.ImportGroupName ?? Path.GetFileNameWithoutExtension(pending.SourceFileName));
            await FlushProjectSaveNowAsync();
            StatusMessage = useOrig
                ? $"已按原图 1:1 真实尺寸导入 {added.Count} 颗眼珠（保留各自原始大小与清晰度）"
                : $"已单选导入 {added.Count} 颗眼珠并完成重排";
            if (added.Count > 0 && !useOrig)
                await OpenQuickImportDialogAsync(added[^1], added.Select(a => a.Id).ToList(), LayoutUnitMode.SINGLE, preferredStrategy);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ImportMultiEyeUnsplitAsync(PendingMultiEyeSplit pending, bool? useOriginalSizeOverride = null)
    {
        ActiveMultiEyeSplit = null;
        var useOrig = useOriginalSizeOverride ?? pending.UseOriginalSize;
        if (pending.ColorVariantBatch is { } batch)
        {
            if (File.Exists(batch.FirstColorBitmapFile))
            {
                PushUndoSnapshot();
                if (useOrig)
                    UpgradePrintDpiForOriginalSizeIfNeeded(pending.SourcePpiY, pending.HasExplicitDpi);
                DeleteUnusedSplitFiles(pending, usedIndices: [], deleteUnsplit: false);
                var meas = await ImageImportHelper.MeasureExistingFileAsync(batch.FirstColorBitmapFile)
                    ?? new ExistingArtworkMeasurement(256, 256, 1f);
                var asset = CreateImportedAsset(
                    $"psd_{Guid.NewGuid().ToString("N")[..8]}",
                    Path.GetFileNameWithoutExtension(pending.SourceFileName),
                    pending.SourceType,
                    batch.FirstColorBitmapFile,
                    null,
                    pending.PsdSourcePath,
                    null,
                    pending.PsdLayers,
                    meas,
                    DefaultImportVerticalMm(),
                    0,
                    pending.SourcePpiX,
                    pending.SourcePpiY,
                    useOrig);
                batch.Session.Dispose();
                AddAssetsToWorkspace(
                    [asset],
                    selectLast: true,
                    explicitGroupId: pending.ImportGroupId,
                    importGroupLabel: pending.ImportGroupName ?? Path.GetFileNameWithoutExtension(pending.SourceFileName));
                await FlushProjectSaveNowAsync();
                StatusMessage = useOrig
                    ? $"已按原图 1:1 真实尺寸导入首款整图（{asset.NominalDiameterMm:F1}mm）"
                    : "已按首款整图直接导入（未拆分）";
            }
            else
            {
                DismissMultiEyeSplit(pending);
            }
            return;
        }

        if (!pending.CanImportUnsplit) return;

        PushUndoSnapshot();
        if (useOrig)
            UpgradePrintDpiForOriginalSizeIfNeeded(pending.SourcePpiY, pending.HasExplicitDpi);
        DeleteUnusedSplitFiles(pending, usedIndices: [], deleteUnsplit: false);
        var single = CreateImportedAsset(
            $"eye_{Guid.NewGuid().ToString("N")[..8]}",
            Path.GetFileNameWithoutExtension(pending.SourceFileName),
            pending.SourceType,
            pending.UnsplitFullFile!,
            null,
            pending.PsdSourcePath,
            pending.PsdGroupId,
            pending.PsdLayers,
            new ExistingArtworkMeasurement(pending.UnsplitWidthPx, pending.UnsplitHeightPx, pending.UnsplitVerticalContentRatio),
            DefaultImportVerticalMm(),
            0,
            pending.SourcePpiX,
            pending.SourcePpiY,
            useOrig);

        AddAssetsToWorkspace(
            [single],
            selectLast: true,
            explicitGroupId: pending.ImportGroupId,
            importGroupLabel: pending.ImportGroupName ?? Path.GetFileNameWithoutExtension(pending.SourceFileName));
        await FlushProjectSaveNowAsync();
        StatusMessage = useOrig
            ? $"已按原图 1:1 真实尺寸导入整图（{single.NominalDiameterMm:F1}mm · 原分辨率无损）"
            : "已按整张原图导入（未拆分）";
    }

    public void DismissMultiEyeSplit(PendingMultiEyeSplit pending)
    {
        ActiveMultiEyeSplit = null;
        DeleteUnusedSplitFiles(pending, usedIndices: []);
        pending.ColorVariantBatch?.Session.Dispose();
        TryDeleteFile(pending.ColorVariantBatch?.FirstColorBitmapFile);
    }

    public async Task ConfirmQuickImportAsync(QuickImportDraft draft)
    {
        var diameter = Math.Clamp((float)draft.DiameterMm, 1f, 200f);
        var irisRatio = Math.Clamp((float)draft.IrisRatio, 0.30f, 0.88f);
        var desiredCount = Math.Clamp(draft.DesiredCount, 1, 500);
        var hGap = Math.Clamp((float)draft.HorizontalGapMm, 0f, 25f);
        var vGap = Math.Clamp((float)draft.VerticalGapMm, 0f, 25f);
        var targetSet = draft.AssetIds.ToHashSet();

        _assetsModel = _assetsModel
            .Select(a => targetSet.Contains(a.Id)
                ? (draft.UseOriginalSize
                    ? EyeMetrics.ApplyOriginalPhysicalSize(a with { IrisRatio = irisRatio, DesiredCount = desiredCount })
                    : EyeMetrics.ApplyCalibratedVerticalDiameter(a with { IrisRatio = irisRatio, DesiredCount = desiredCount }, diameter))
                : a)
            .ToList();

        UpdateConfig(c => c with
        {
            FillStrategy = draft.FillStrategy,
            UnitMode = draft.UnitMode,
            HorizontalGapMm = hGap,
            VerticalGapMm = vGap
        }, manualStrategyChanged: draft.FillStrategy == FillStrategy.MIXED_BATCH);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        StatusMessage = draft.UseOriginalSize
            ? $"已按原图 1:1 真实尺寸排好 {targetSet.Count} 组 · {draft.UnitMode.DisplayName()}"
            : $"已按真实高度 {diameter:F1}mm 排好 {targetSet.Count} 组 · {draft.UnitMode.DisplayName()}";
        await FlushProjectSaveNowAsync();
    }

    public void RestoreSelectedAssetOriginalSize()
    {
        var sel = SelectedAsset;
        if (sel == null) return;
        var a = sel.Asset;
        var res = a.SourceDpi > 1f
            ? new PngMetadataHelper.PhysicalImageResolution(a.SourceDpi, a.SourceDpi, true)
            : PngMetadataHelper.ReadImagePhysicalResolution(a.LocalBitmapPath);
        if (res.HasExplicitMetadata)
            UpgradePrintDpiForOriginalSizeIfNeeded(res.PpiY, true);
        UpdateAssetModel(sel.Id, m => EyeMetrics.ApplyOriginalPhysicalSize(m, res.PpiX, res.PpiY));
        var updated = _assetsModel.FirstOrDefault(x => x.Id == sel.Id);
        if (updated != null)
            StatusMessage = $"已恢复「{updated.Name}」原图 1:1 真实尺寸（{updated.NominalDiameterMm:F1}mm · {(updated.SourceDpi > 1f ? updated.SourceDpi : 300f):F0} DPI）";
    }

    public async Task RestoreAllAssetsOriginalSizeAsync()
    {
        if (_assetsModel.Count == 0) return;
        PushUndoSnapshot();
        double maxExplicitPpi = 0;
        _assetsModel = _assetsModel.Select(a =>
        {
            var res = a.SourceDpi > 1f
                ? new PngMetadataHelper.PhysicalImageResolution(a.SourceDpi, a.SourceDpi, true)
                : PngMetadataHelper.ReadImagePhysicalResolution(a.LocalBitmapPath);
            if (res.HasExplicitMetadata)
                maxExplicitPpi = Math.Max(maxExplicitPpi, res.PpiY);
            return EyeMetrics.ApplyOriginalPhysicalSize(a, res.PpiX, res.PpiY);
        }).ToList();
        if (maxExplicitPpi > 0)
            UpgradePrintDpiForOriginalSizeIfNeeded(maxExplicitPpi, true);
        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已将全部 {_assetsModel.Count} 组眼珠恢复为各自原图 1:1 真实尺寸";
        await FlushProjectSaveNowAsync();
    }

    [RelayCommand]
    public async Task OpenBatchResizeAsync()
    {
        if (!HasAssets) return;
        if (BatchResizeDialogRequested != null)
            await BatchResizeDialogRequested.Invoke();
    }

    public async Task ApplyBatchResizeAsync(double diameterMm)
    {
        if (_assetsModel.Count == 0) return;
        PushUndoSnapshot();
        var clamped = Math.Clamp((float)diameterMm, 3f, 100f);
        IsBusy = true;
        StatusMessage = $"正在按 {clamped:F1}mm 重测并统一全部眼珠...";
        try
        {
            var updated = new List<EyeAsset>(_assetsModel.Count);
            foreach (var asset in _assetsModel)
            {
                var measured = await ImageImportHelper.MeasureExistingFileAsync(asset.LocalBitmapPath);
                var baseAsset = measured != null
                    ? asset with
                    {
                        OriginalWidthPx = measured.WidthPx,
                        OriginalHeightPx = measured.HeightPx,
                        VerticalContentRatio = measured.VerticalContentRatio
                    }
                    : asset;
                updated.Add(EyeMetrics.ApplyCalibratedVerticalDiameter(baseAsset, clamped));
            }
            _assetsModel = updated;
            RegenerateLayouts(resetPage: true);
            SyncAssetViewModels();
            NotifyAllWorkspaceProperties();
            StatusMessage = $"已将全部 {updated.Count} 组眼珠统一覆盖为 {clamped:F1}mm";
            await FlushProjectSaveNowAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void SelectAsset(string assetId)
    {
        if (SelectedAssetId == assetId) return;
        SelectedAssetId = assetId;
        foreach (var vm in Assets)
            vm.IsSelected = vm.Id == assetId;
        RegenerateLayouts(resetPage: false);
        NotifyAllWorkspaceProperties();
    }

    [RelayCommand]
    public async Task OpenAssetEditAsync(string? assetId)
    {
        var id = assetId ?? SelectedAssetId;
        var target = _assetsModel.FirstOrDefault(a => a.Id == id);
        if (target != null && AssetEditDialogRequested != null)
            await AssetEditDialogRequested.Invoke(target);
    }

    public async Task ApplyAssetEditAsync(EyeAsset editedAsset)
    {
        PushUndoSnapshot();
        _assetsModel = _assetsModel.Select(a => a.Id == editedAsset.Id ? editedAsset : a).ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已更新「{editedAsset.Name}」色彩与高光效果";
        await FlushProjectSaveNowAsync();
    }

    public Task<byte[]?> RenderAssetEditPreviewBytesAsync(EyeAsset previewAsset) =>
        Task.Run<byte[]?>(() =>
        {
            using var raw = SkiaBitmapCodec.DecodeFile(previewAsset.LocalBitmapPath, 1200);
            if (raw == null) return null;
            using var processed = EyeBitmapProcessor.ProcessAssetBitmap(raw, previewAsset, OutputColorMode.RGB);
            return SkiaBitmapCodec.EncodePngBytes(processed);
        });

    public async Task GenerateColorVariantsAsync(EyeAsset baseAsset, bool useCuratedPalette, int customCount)
    {
        PushUndoSnapshot();
        IsBusy = true;
        StatusMessage = "正在生成多色号裂变方案...";
        try
        {
            var assetDir = _projectRepo.GetProjectAssetDir(_projectId);
            var variants = await EyeBitmapProcessor.GenerateColorVariantsAsync(baseAsset, assetDir, useCuratedPalette, customCount);
            if (variants.Count == 0)
            {
                StatusMessage = "未生成任何衍生色号";
                return;
            }
            AddAssetsToWorkspace(variants, selectLast: true, importGroupLabel: $"{baseAsset.Name}·裂变");
            await FlushProjectSaveNowAsync();
            StatusMessage = $"已裂变衍生 {variants.Count} 款新色号并自动排布";
        }
        catch (Exception ex)
        {
            StatusMessage = $"多色衍生失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void IncrementAssetCount(string assetId) => StepAssetCount(assetId, +1);

    [RelayCommand]
    public void DecrementAssetCount(string assetId) => StepAssetCount(assetId, -1);

    [RelayCommand]
    public void IncrementAllAssetsCount() =>
        ApplyAllAssetsDesiredCount(a => a.DesiredCount + 1, "已将列表全部眼珠数量 +1");

    [RelayCommand]
    public void DecrementAllAssetsCount() =>
        ApplyAllAssetsDesiredCount(a => a.DesiredCount - 1, "已将列表全部眼珠数量 -1");

    [RelayCommand]
    public void ApplyBatchAllAssetsCount() => SetAllAssetsCount(BatchAllAssetsCount);

    [RelayCommand]
    public void SetAllAssetsCountPreset(object? value)
    {
        if (value is int i) { SetAllAssetsCount(i); return; }
        if (value is decimal dec) { SetAllAssetsCount((int)dec); return; }
        if (value is string s && int.TryParse(s, out var parsed)) SetAllAssetsCount(parsed);
    }

    public void SetAllAssetsCount(int count)
    {
        var clamped = Math.Clamp(count, 1, 500);
        ApplyAllAssetsDesiredCount(_ => clamped, $"已统一全部眼珠数量为 {clamped} 组");
    }

    private void ApplyAllAssetsDesiredCount(Func<EyeAsset, int> nextCountFor, string actionPrefix)
    {
        if (_assetsModel.Count == 0) return;
        PushUndoSnapshot();
        _assetsModel = _assetsModel
            .Select(a => a with { DesiredCount = Math.Clamp(nextCountFor(a), 1, 500) })
            .ToList();
        if (Config.FillStrategy != FillStrategy.MIXED_BATCH)
        {
            Config = Config with { FillStrategy = FillStrategy.MIXED_BATCH };
            _hasManualFillStrategyOverride = true;
        }
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        var stats = Plan.EffectiveStatistics;
        StatusMessage = $"{actionPrefix}（按列表数量混排：共 {stats.TotalActiveItems} 颗 / {PageCount} 页）";
        ScheduleAutoSave();
    }

    private void SyncBatchCountFromAssets()
    {
        if (_assetsModel.Count == 0) return;
        BatchAllAssetsCount = Math.Clamp((int)Math.Round(_assetsModel.Average(a => a.DesiredCount)), 1, 500);
    }

    private void StepAssetCount(string assetId, int delta)
    {
        UpdateAssetModel(assetId, a => a with { DesiredCount = Math.Clamp(a.DesiredCount + delta, 1, 500) });
        if (!_hasManualFillStrategyOverride && Config.FillStrategy != FillStrategy.MIXED_BATCH)
            UpdateConfig(c => c with { FillStrategy = FillStrategy.MIXED_BATCH });
        SyncBatchCountFromAssets();
    }

    [RelayCommand]
    public void RemoveAsset(string assetId)
    {
        PushUndoSnapshot();
        _assetsModel = _assetsModel.Where(a => a.Id != assetId).ToList();
        if (SelectedAssetId == assetId)
            SelectedAssetId = _assetsModel.FirstOrDefault()?.Id;
        SelectedPlacedInstanceId = null;

        if (!_hasManualFillStrategyOverride)
            Config = Config with { FillStrategy = FillStrategy.AUTO_FILL_SINGLE };

        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        StatusMessage = _assetsModel.Count == 0 ? "已清空所有眼珠素材" : "已移除素材并重新铺满排版";
        _ = FlushProjectSaveNowAsync();
    }

    [RelayCommand]
    public void ClearAllAssets()
    {
        if (_assetsModel.Count == 0) return;
        PushUndoSnapshot();
        _assetsModel = [];
        SelectedAssetId = null;
        SelectedPlacedInstanceId = null;
        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        StatusMessage = "已清空画布（纸张与打印配置已保留）";
        _ = FlushProjectSaveNowAsync();
    }

    [RelayCommand]
    public void Relayout()
    {
        PushUndoSnapshot();
        RegenerateLayouts(resetPage: false);
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已一键重排：{CurrentPlanSummary}";
    }

    [RelayCommand]
    public void PrevPage()
    {
        if (CurrentPageIndex > 0) SelectPage(CurrentPageIndex - 1);
    }

    [RelayCommand]
    public void NextPage()
    {
        if (CurrentPageIndex < PageCount - 1) SelectPage(CurrentPageIndex + 1);
    }

    public void SelectPage(int pageIndex)
    {
        CurrentPageIndex = Math.Clamp(pageIndex, 0, Math.Max(0, PageCount - 1));
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(CurrentPageLabel));
        StateChanged?.Invoke();
    }

    public void NudgePlacedItem(string instanceId, float dxMm, float dyMm)
    {
        PushUndoSnapshot(coalesceWindowMs: 350);
        Plan = _printEngine.NudgeItem(Plan, instanceId, dxMm, dyMm);
        NotifyPlanUpdated();
        ScheduleAutoSave();
    }

    public void ResetPlacedItemOffset(string instanceId)
    {
        var item = Plan.EffectivePages.SelectMany(p => p.Items).FirstOrDefault(i => i.InstanceId == instanceId);
        if (item == null) return;
        PushUndoSnapshot();
        Plan = _printEngine.NudgeItem(Plan, instanceId, -item.ManualOffsetXMm, -item.ManualOffsetYMm);
        NotifyPlanUpdated();
        ScheduleAutoSave();
    }

    public void DeletePlacedItem(string instanceId)
    {
        PushUndoSnapshot();
        Plan = _printEngine.DeleteItem(Plan, instanceId);
        if (SelectedPlacedInstanceId == instanceId) SelectedPlacedInstanceId = null;
        NotifyPlanUpdated();
        ScheduleAutoSave();
    }

    public void ReplacePlacedItemWithSelected(string instanceId)
    {
        var target = _assetsModel.FirstOrDefault(a => a.Id == SelectedAssetId);
        if (target == null) return;
        PushUndoSnapshot();
        Plan = _printEngine.ReplaceItemAsset(Plan, instanceId, target, Config);
        NotifyPlanUpdated();
        StatusMessage = $"已将该位置替换为「{target.Name}」";
        ScheduleAutoSave();
    }

    [RelayCommand]
    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        var current = CaptureSnapshot();
        _redoStack.Add(current);
        var prev = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        RestoreSnapshot(prev);
        StatusMessage = "已撤销上一步操作";
    }

    [RelayCommand]
    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        var current = CaptureSnapshot();
        _undoStack.Add(current);
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        RestoreSnapshot(next);
        StatusMessage = "已重做操作";
    }

    private string BuildCurrentExportBaseName(int? pageIndexZeroBased = null, int totalPages = 1, bool isShowcase = false) =>
        ExportFileNameBuilder.BuildBaseName(
            _exportNaming,
            _assetsModel,
            Config,
            ProjectName,
            LastPresetName,
            pageIndexZeroBased,
            totalPages,
            isShowcase);

    private static string BuildCachedExportPath(string baseName, string extension)
    {
        var safeBase = ExportFileNameBuilder.SanitizeFileName(baseName, "LumiIris");
        var ext = extension.TrimStart('.');
        var runDir = Path.Combine(DesktopStoragePaths.ExportsCacheDir, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(runDir);
        return Path.Combine(runDir, $"{safeBase}.{ext}");
    }

    public void SetExportDirectory(string? folderPath)
    {
        var trimmed = string.IsNullOrWhiteSpace(folderPath) ? null : folderPath.Trim();
        if (trimmed != null)
        {
            try
            {
                Directory.CreateDirectory(trimmed);
            }
            catch (Exception ex)
            {
                StatusMessage = $"无法使用该导出目录：{ex.Message}";
                return;
            }
        }
        _prefs?.Update(p => p with { CustomExportDirectory = trimmed });
        OnPropertyChanged(nameof(ExportDirectoryPath));
        OnPropertyChanged(nameof(IsCustomExportDirectory));
        ExportSettingsChanged?.Invoke();
        StateChanged?.Invoke();
        StatusMessage = trimmed != null
            ? $"已更改默认导出位置：{trimmed}"
            : $"已恢复默认导出位置：{DesktopStoragePaths.DefaultDesktopExportDir}";
    }

    public async Task<string?> PickExportDirectoryAsync()
    {
        var picked = await _shellService.PickFolderAsync("选择默认导出文件夹", ExportDirectoryPath);
        if (string.IsNullOrWhiteSpace(picked)) return null;
        SetExportDirectory(picked);
        return picked;
    }

    public void ResetExportDirectory() => SetExportDirectory(null);

    public void OpenExportDirectory() => _shellService.OpenWithSystemDefault(ExportDirectoryPath);

    public void UpdateExportNaming(string? template = null, string? customBaseName = null, string? exportTag = null)
    {
        var nextTemplate = template != null
            ? (string.IsNullOrWhiteSpace(template) ? ExportFileNameBuilder.DefaultTemplate : template.Trim())
            : _exportNaming.Template;
        var nextBase = customBaseName != null ? customBaseName.Trim() : _exportNaming.CustomBaseName;
        var nextTag = exportTag != null ? exportTag.Trim() : _exportNaming.ExportTag;

        var next = new ExportNamingConfig(nextTemplate, nextBase, nextTag);
        if (next == _exportNaming) return;

        _exportNaming = next;
        _prefs?.Update(p => p with { ExportNaming = next });
        OnPropertyChanged(nameof(ExportNaming));
        OnPropertyChanged(nameof(ExportNameTemplate));
        OnPropertyChanged(nameof(ExportBaseNameOverride));
        OnPropertyChanged(nameof(ExportTag));
        OnPropertyChanged(nameof(ExportFileNamePreview));
        ExportSettingsChanged?.Invoke();
        StateChanged?.Invoke();
    }

    private async Task<string> CopyFileToExportDirectoryCoreAsync(string sourceFilePath, string? customBaseName = null)
    {
        var ext = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        var rawBase = !string.IsNullOrWhiteSpace(customBaseName)
            ? customBaseName
            : Path.GetFileNameWithoutExtension(sourceFilePath);
        var safeBase = ExportFileNameBuilder.SanitizeFileName(rawBase, "LumiIris");
        var targetDir = ExportDirectoryPath;
        Directory.CreateDirectory(targetDir);
        var dest = Path.Combine(targetDir, $"{safeBase}{ext}");

        try
        {
            await Task.Run(() => File.Copy(sourceFilePath, dest, overwrite: true));
        }
        catch (IOException)
        {
            // Target file may be open in Photoshop/viewer; auto-suffix cleanly instead of failing
            var suffix = 2;
            while (suffix < 100)
            {
                var alt = Path.Combine(targetDir, $"{safeBase} ({suffix}){ext}");
                try
                {
                    await Task.Run(() => File.Copy(sourceFilePath, alt, overwrite: true));
                    dest = alt;
                    break;
                }
                catch (IOException)
                {
                    suffix++;
                }
            }
        }
        return dest;
    }

    private void FireExportSuccessToast(string savedFilePath, string? customMessage = null)
    {
        _exportToastSeq++;
        _exportToastFilePath = savedFilePath;
        _exportToastMessage = string.IsNullOrWhiteSpace(customMessage)
            ? $"已导出成功：{Path.GetFileName(savedFilePath)}"
            : customMessage;
        OnPropertyChanged(nameof(ExportToastSeq));
        OnPropertyChanged(nameof(ExportToastMessage));
        OnPropertyChanged(nameof(ExportToastFilePath));
        StateChanged?.Invoke();
    }

    public void PatchZoneLabelConfig(
        bool? enabled = null,
        ZoneLabelPlacement? placement = null,
        double? reserveBandMm = null,
        double? fontSizePt = null,
        int? colorArgb = null,
        bool? bold = null,
        string? prefix = null,
        string? suffix = null,
        bool? showDividerLine = null)
    {
        if (_suppressConfigSync) return;
        UpdateConfig(c =>
        {
            var zl = c.EffectiveZoneLabel;
            var placementChanged = placement.HasValue && placement.Value != zl.Placement;
            var next = zl with
            {
                Enabled = enabled ?? zl.Enabled,
                Placement = placement ?? zl.Placement,
                ReserveBandMm = reserveBandMm.HasValue ? Math.Clamp((float)reserveBandMm.Value, 6f, 40f) : zl.ReserveBandMm,
                FontSizePt = fontSizePt.HasValue ? Math.Clamp((float)fontSizePt.Value, 8f, 72f) : zl.FontSizePt,
                ColorArgb = colorArgb ?? zl.ColorArgb,
                Bold = bold ?? zl.Bold,
                Prefix = prefix ?? zl.Prefix,
                Suffix = suffix ?? zl.Suffix,
                ShowDividerLine = showDividerLine ?? zl.ShowDividerLine,
                ManualOffsetsByZoneKey = placementChanged ? null : zl.ManualOffsetsByZoneKey
            };
            return c with { ZoneLabel = next };
        });
    }

    public void NudgeZoneLabel(string zoneKey, float dxMm, float dyMm)
    {
        if (string.IsNullOrWhiteSpace(zoneKey)) return;
        if (MathF.Abs(dxMm) < 0.001f && MathF.Abs(dyMm) < 0.001f) return;

        PushUndoSnapshot();
        var zl = Config.EffectiveZoneLabel;
        var nextOffsets = zl.ManualOffsetsByZoneKey != null
            ? new Dictionary<string, ZoneLabelOffsetMm>(zl.ManualOffsetsByZoneKey, StringComparer.Ordinal)
            : new Dictionary<string, ZoneLabelOffsetMm>(StringComparer.Ordinal);
        nextOffsets.TryGetValue(zoneKey, out var prev);
        var maxShift = Math.Max(Config.EffectivePaperWidthMm, Config.EffectivePaperHeightMm);
        nextOffsets[zoneKey] = new ZoneLabelOffsetMm(
            Math.Clamp(prev.DeltaXMm + dxMm, -maxShift, maxShift),
            Math.Clamp(prev.DeltaYMm + dyMm, -maxShift, maxShift));

        UpdateConfig(c => c with { ZoneLabel = c.EffectiveZoneLabel with { ManualOffsetsByZoneKey = nextOffsets } });
    }

    public void SetZoneLabelCustomText(string zoneKey, string? customText)
    {
        if (string.IsNullOrWhiteSpace(zoneKey)) return;
        var zl = Config.EffectiveZoneLabel;
        var nextTexts = zl.CustomTextByZoneKey != null
            ? new Dictionary<string, string>(zl.CustomTextByZoneKey, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        var cleaned = (customText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleaned))
            nextTexts.Remove(zoneKey);
        else
            nextTexts[zoneKey] = cleaned.Length > 24 ? cleaned[..24] : cleaned;

        UpdateConfig(c => c with
        {
            ZoneLabel = c.EffectiveZoneLabel with
            {
                CustomTextByZoneKey = nextTexts.Count > 0 ? nextTexts : null
            }
        });
    }

    public void ResetZoneLabelOffsets()
    {
        var zl = Config.EffectiveZoneLabel;
        if (zl.ManualOffsetsByZoneKey == null || zl.ManualOffsetsByZoneKey.Count == 0) return;
        PushUndoSnapshot();
        UpdateConfig(c => c with { ZoneLabel = c.EffectiveZoneLabel with { ManualOffsetsByZoneKey = null } });
        StatusMessage = "已重置区域标号位置到默认留白居中";
    }

    public QuickBatchExportFormat QuickBatchFormat => _quickBatchFormat;
    public IReadOnlyList<QuickBatchJobItem> QuickBatchJobs => _quickBatchJobs;
    public IReadOnlyList<QuickBatchExportPreset> QuickBatchPresets => _quickBatchPresets;
    public bool IsQuickBatchExporting => _isQuickBatchExporting;
    public int QuickBatchProgressCurrent => _quickBatchProgressCurrent;
    public int QuickBatchProgressTotal => _quickBatchProgressTotal;
    public string QuickBatchProgressLabel => _quickBatchProgressLabel;
    public IReadOnlyList<string> LastQuickBatchExportedPaths => _lastQuickBatchExportedPaths;

    public void UpdateQuickBatchDraft(QuickBatchExportFormat format, IReadOnlyList<QuickBatchJobItem> jobs)
    {
        var normalized = QuickBatchExportPlanner.NormalizeJobs(jobs);
        _quickBatchFormat = format;
        if (normalized.Count > 0)
            _quickBatchJobs = normalized.ToList();
        _prefs?.Update(p => p with
        {
            LastQuickBatchFormat = _quickBatchFormat,
            LastQuickBatchJobs = _quickBatchJobs.ToList()
        });
        StateChanged?.Invoke();
    }

    public void SaveQuickBatchPreset(string name, QuickBatchExportFormat format, IReadOnlyList<QuickBatchJobItem> jobs)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;
        if (trimmed.Length > 32) trimmed = trimmed[..32];

        var normalized = QuickBatchExportPlanner.NormalizeJobs(jobs);
        if (normalized.Count == 0) return;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var existingIdx = _quickBatchPresets.FindIndex(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        var preset = new QuickBatchExportPreset(
            Id: existingIdx >= 0 ? _quickBatchPresets[existingIdx].Id : $"qbp_{Guid.NewGuid().ToString("N")[..8]}",
            Name: trimmed,
            Format: format,
            Jobs: normalized.ToList(),
            UpdatedAtEpochMs: now);

        if (existingIdx >= 0) _quickBatchPresets[existingIdx] = preset;
        else _quickBatchPresets.Insert(0, preset);

        _quickBatchPresets = _quickBatchPresets
            .OrderByDescending(p => p.UpdatedAtEpochMs)
            .Take(20)
            .ToList();
        _quickBatchFormat = format;
        _quickBatchJobs = normalized.ToList();

        _prefs?.Update(p => p with
        {
            LastQuickBatchFormat = _quickBatchFormat,
            LastQuickBatchJobs = _quickBatchJobs.ToList(),
            SavedQuickBatchPresets = _quickBatchPresets.ToList()
        });
        StatusMessage = $"已保存快速批排方案「{trimmed}」（{normalized.Count} 项）";
        StateChanged?.Invoke();
    }

    public void DeleteQuickBatchPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return;
        var removed = _quickBatchPresets.RemoveAll(p => string.Equals(p.Id, presetId, StringComparison.Ordinal));
        if (removed <= 0) return;

        _prefs?.Update(p => p with { SavedQuickBatchPresets = _quickBatchPresets.ToList() });
        StatusMessage = "已删除快速批排方案";
        StateChanged?.Invoke();
    }

    public async Task<IReadOnlyList<string>> ExecuteQuickBatchExportAsync(
        QuickBatchExportFormat format,
        string? sourceGroupId,
        IReadOnlyList<QuickBatchJobItem> jobs,
        string? customBaseName = null,
        string? exportTag = null,
        IReadOnlyDictionary<string, int>? globalAssetWeightOverrides = null)
    {
        if (_isQuickBatchExporting || IsBusy)
            return Array.Empty<string>();

        var normalizedAll = QuickBatchExportPlanner.NormalizeJobs(jobs);
        var enabledJobs = normalizedAll.Where(j => j.Enabled).ToList();
        if (enabledJobs.Count == 0)
        {
            StatusMessage = "请至少勾选 1 个要导出的尺寸条目";
            StateChanged?.Invoke();
            return Array.Empty<string>();
        }

        var sourceAssets = QuickBatchExportPlanner.SelectSourceAssets(_assetsModel, sourceGroupId);
        if (sourceAssets.Count == 0)
        {
            StatusMessage = "所选素材范围内没有可排版的眼珠素材";
            StateChanged?.Invoke();
            return Array.Empty<string>();
        }

        // Persist user's latest quick-batch list & format immediately
        _quickBatchFormat = format;
        _quickBatchJobs = normalizedAll.ToList();
        _prefs?.Update(p => p with
        {
            LastQuickBatchFormat = _quickBatchFormat,
            LastQuickBatchJobs = _quickBatchJobs.ToList()
        });

        var effectiveNaming = new ExportNamingConfig(
            Template: ExportNameTemplate,
            CustomBaseName: customBaseName != null ? customBaseName.Trim() : ExportBaseNameOverride,
            ExportTag: exportTag != null ? exportTag.Trim() : ExportTag);

        IsBusy = true;
        _isQuickBatchExporting = true;
        _quickBatchProgressCurrent = 0;
        _quickBatchProgressTotal = enabledJobs.Count;
        _quickBatchProgressLabel = $"准备快速批排（共 {enabledJobs.Count} 项）...";
        _lastQuickBatchExportedPaths = [];
        StateChanged?.Invoke();

        var exportedPaths = new List<string>();
        var usedBaseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ext = QuickBatchExportPlanner.FileExtensionFor(format);
        var extUpper = ext.ToUpperInvariant();
        var batchStamp = DateTime.Now;

        try
        {
            for (var i = 0; i < enabledJobs.Count; i++)
            {
                var job = enabledJobs[i];
                var prepared = QuickBatchExportPlanner.BuildJobWorkspace(sourceAssets, job, Config, globalAssetWeightOverrides);
                if (prepared == null) continue;

                _quickBatchProgressCurrent = i + 1;
                _quickBatchProgressLabel = $"正在导出 ({i + 1}/{enabledJobs.Count})：{prepared.DisplayLabel}...";
                StatusMessage = $"快速批排 ({i + 1}/{enabledJobs.Count})：正在排版并导出 {prepared.DisplayLabel} ({extUpper})...";
                StateChanged?.Invoke();

                var plan = await Task.Run(() => _printEngine.GeneratePlan(prepared.Assets, prepared.Config));
                var pages = plan.EffectivePages;
                if (pages.Count == 0) continue;

                var assetsMap = prepared.Assets.ToDictionary(a => a.Id, StringComparer.Ordinal);

                if (format == QuickBatchExportFormat.PDF)
                {
                    var rawBase = QuickBatchExportPlanner.BuildJobFileBaseName(
                        prepared, effectiveNaming, ProjectName, LastPresetName,
                        pageIndexZeroBased: null, totalPages: 1, now: batchStamp);
                    var uniqueBase = QuickBatchExportPlanner.DeduplicateFileName(rawBase, usedBaseNames);
                    var cached = BuildCachedExportPath(uniqueBase, "pdf");
                    await _exporter.ExportPrintPdfAsync(plan, assetsMap, prepared.Config, cached);
                    var dest = await CopyFileToExportDirectoryCoreAsync(cached, uniqueBase);
                    exportedPaths.Add(dest);
                }
                else
                {
                    for (var pIdx = 0; pIdx < pages.Count; pIdx++)
                    {
                        var page = pages[pIdx];
                        var rawBase = QuickBatchExportPlanner.BuildJobFileBaseName(
                            prepared, effectiveNaming, ProjectName, LastPresetName,
                            pageIndexZeroBased: pIdx, totalPages: pages.Count, now: batchStamp);
                        var uniqueBase = QuickBatchExportPlanner.DeduplicateFileName(rawBase, usedBaseNames);
                        var cached = BuildCachedExportPath(uniqueBase, ext);
                        if (format == QuickBatchExportFormat.PSD)
                            await _exporter.ExportPrintPsdAsync(page, assetsMap, prepared.Config, cached);
                        else
                            await _exporter.ExportPrintPngAsync(page, assetsMap, prepared.Config, cached);

                        var dest = await CopyFileToExportDirectoryCoreAsync(cached, uniqueBase);
                        exportedPaths.Add(dest);
                    }
                }
            }

            _lastQuickBatchExportedPaths = exportedPaths;
            if (exportedPaths.Count > 0)
            {
                var summary = $"快速批排完成：已导出 {exportedPaths.Count} 个 {extUpper} 文件";
                StatusMessage = $"{summary}（已存入 {ExportDirectoryPath}）";
                if (AutoOpenFolderAfterExport)
                    _shellService.RevealInFileManager(exportedPaths[^1]);
                FireExportSuccessToast(exportedPaths[^1], summary);
            }
            else
            {
                StatusMessage = "快速批排未生成有效输出文件，请检查尺寸与纸张设置";
            }
            return exportedPaths;
        }
        catch (Exception ex)
        {
            StatusMessage = $"快速批排中断（已导出 {exportedPaths.Count} 个）：{ex.Message}";
            _lastQuickBatchExportedPaths = exportedPaths;
            return exportedPaths;
        }
        finally
        {
            _isQuickBatchExporting = false;
            _quickBatchProgressLabel = string.Empty;
            IsBusy = false;
            StateChanged?.Invoke();
        }
    }

    private async Task CompleteExportAsync(string cachedFilePath, string modalTitle, string mimeType, string promptReadyStatus)
    {
        if (DirectSaveExportWithoutPrompt)
        {
            var dest = await CopyFileToExportDirectoryCoreAsync(cachedFilePath);
            LastExport = new ExportResultFeedback(modalTitle, dest, mimeType);
            StatusMessage = $"已导出成功：{Path.GetFileName(dest)}（已存入 {ExportDirectoryPath}）";
            if (AutoOpenFolderAfterExport)
                _shellService.RevealInFileManager(dest);
            FireExportSuccessToast(dest);
            return;
        }

        var fb = new ExportResultFeedback(modalTitle, cachedFilePath, mimeType);
        LastExport = fb;
        StatusMessage = promptReadyStatus;
        if (ExportDialogRequested != null)
            await ExportDialogRequested.Invoke(fb);
    }

    [RelayCommand]
    public async Task ExportCurrentPrintPngAsync()
    {
        if (!HasAssets || !_assetsModel.Any(a => a.Enabled) || CurrentPage == null)
        {
            StatusMessage = !HasAssets ? "请先导入眼珠素材后再导出 PNG" : "当前已关闭所有素材，请至少开启 1 组后再导出";
            return;
        }
        IsBusy = true;
        StatusMessage = $"正在导出高清 PNG（{PaperBackgroundStatusText} · {Config.Dpi} DPI · {Config.ColorMode.DisplayName()}）...";
        try
        {
            var baseName = BuildCurrentExportBaseName(CurrentPage.PageIndex, PageCount, isShowcase: false);
            var file = BuildCachedExportPath(baseName, "png");
            await _exporter.ExportPrintPngAsync(CurrentPage, AssetsById, Config, file);
            await CompleteExportAsync(
                file,
                $"高清打印 PNG 已就绪 ({PaperBackgroundStatusText} · {Config.Dpi} DPI)",
                "image/png",
                $"已生成超清 PNG：{Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"PNG 导出失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExportCurrentPrintPsdAsync()
    {
        if (!HasAssets || !_assetsModel.Any(a => a.Enabled) || CurrentPage == null)
        {
            StatusMessage = !HasAssets ? "请先导入眼珠素材后再导出 PSD" : "当前已关闭所有素材，请至少开启 1 组后再导出";
            return;
        }
        IsBusy = true;
        var hasEyeBase = HasAnyEnabledEyeBase;
        var layerTag = hasEyeBase ? "分层印刷 PSD（眼底+眼柄）" : "单层 1:1 印刷 PSD";
        var psdColorTag = Config.ColorMode == OutputColorMode.CMYK ? "CMYK/8 四色印刷" : "RGB/8";
        StatusMessage = $"正在导出{layerTag}（{PaperBackgroundStatusText} · {Config.Dpi} DPI · {psdColorTag}）...";
        try
        {
            var baseName = BuildCurrentExportBaseName(CurrentPage.PageIndex, PageCount, isShowcase: false);
            var file = BuildCachedExportPath(baseName, "psd");
            await _exporter.ExportPrintPsdAsync(CurrentPage, AssetsById, Config, file);
            await CompleteExportAsync(
                file,
                $"{layerTag}已就绪 ({PaperBackgroundStatusText} · {Config.Dpi} DPI · {psdColorTag})",
                "image/vnd.adobe.photoshop",
                $"已生成 {psdColorTag} {(hasEyeBase ? "分层" : "1:1")} 印刷 PSD：{Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"PSD 导出失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExportAllPagesPdfAsync()
    {
        if (!HasAssets || !_assetsModel.Any(a => a.Enabled))
        {
            StatusMessage = !HasAssets ? "请先导入眼珠素材后再导出 PDF" : "当前已关闭所有素材，请至少开启 1 组后再导出";
            return;
        }
        IsBusy = true;
        StatusMessage = $"正在生成 1:1 精确毫米矢量 PDF（{Config.ColorMode.DisplayName()}）...";
        try
        {
            var baseName = BuildCurrentExportBaseName(pageIndexZeroBased: null, totalPages: 1, isShowcase: false);
            var file = BuildCachedExportPath(baseName, "pdf");
            await _exporter.ExportPrintPdfAsync(Plan, AssetsById, Config, file);
            await CompleteExportAsync(
                file,
                $"精确 1:1 毫米矢量 PDF 已就绪 ({PageCount} 页)",
                "application/pdf",
                $"已生成精确物理尺寸 PDF：{Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"PDF 导出失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExportShowcasePngAsync()
    {
        if (!HasAssets || !_assetsModel.Any(a => a.Enabled))
        {
            StatusMessage = !HasAssets ? "请先导入眼珠素材后再导出色卡展示图" : "当前已关闭所有素材，请至少开启 1 组后再导出";
            return;
        }
        IsBusy = true;
        StatusMessage = "正在渲染高分辨率色卡展示图...";
        try
        {
            ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
            var baseName = BuildCurrentExportBaseName(pageIndexZeroBased: null, totalPages: 1, isShowcase: true);
            var file = BuildCachedExportPath(baseName, "png");
            await _exporter.ExportShowcasePngAsync(ShowcasePlan, AssetsById, Config, file);
            await CompleteExportAsync(
                file,
                $"展示色卡图已就绪 ({ShowcasePlan.WidthPx}px)",
                "image/png",
                $"展示色卡已生成：{Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"色卡导出失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ExportShowcasePsdAsync()
    {
        if (!HasAssets || !_assetsModel.Any(a => a.Enabled))
        {
            StatusMessage = !HasAssets ? "请先导入眼珠素材后再导出色卡 PSD" : "当前已关闭所有素材，请至少开启 1 组后再导出";
            return;
        }
        IsBusy = true;
        var hasEyeBase = HasAnyEnabledEyeBase;
        var psdColorTag = Config.ColorMode == OutputColorMode.CMYK ? "CMYK/8" : "RGB/8";
        var layerLabel = hasEyeBase ? "分层色卡 PSD（眼底+眼柄）" : "展示色卡 PSD";
        StatusMessage = $"正在生成高分辨率{layerLabel}（{psdColorTag}）...";
        try
        {
            ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
            var baseName = BuildCurrentExportBaseName(pageIndexZeroBased: null, totalPages: 1, isShowcase: true);
            var file = BuildCachedExportPath(baseName, "psd");
            await _exporter.ExportShowcasePsdAsync(ShowcasePlan, AssetsById, Config, file);
            await CompleteExportAsync(
                file,
                $"{layerLabel}已就绪 ({ShowcasePlan.WidthPx}px · {psdColorTag})",
                "image/vnd.adobe.photoshop",
                $"{layerLabel} ({psdColorTag}) 已生成：{Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"色卡 PSD 导出失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task TriggerSystemPrintAsync()
    {
        if (!HasAssets || !_assetsModel.Any(a => a.Enabled))
        {
            StatusMessage = !HasAssets ? "请先导入眼珠素材后再打印" : "当前已关闭所有素材，请至少开启 1 组后再打印";
            return;
        }
        IsBusy = true;
        StatusMessage = "正在准备 1:1 物理尺寸打印任务...";
        try
        {
            var printed = await _printService.PrintPlanAsync(Plan, AssetsById, Config, $"{ProjectName}_Print");
            StatusMessage = printed ? "已将 1:1 原比例打印任务发送至打印机" : "已取消打印";
        }
        catch (Exception ex)
        {
            StatusMessage = $"调起系统打印失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<string?> SaveExportToDefaultFolderAsync(ExportResultFeedback feedback, string? customBaseName = null)
    {
        var dest = await CopyFileToExportDirectoryCoreAsync(feedback.FilePath, customBaseName);
        StatusMessage = $"已导出成功：{Path.GetFileName(dest)}（已存入 {ExportDirectoryPath}）";
        if (AutoOpenFolderAfterExport)
            _shellService.RevealInFileManager(dest);
        FireExportSuccessToast(dest);
        return dest;
    }

    public async Task<string?> SaveExportAsAsync(ExportResultFeedback feedback, string? customBaseName = null)
    {
        var ext = Path.GetExtension(feedback.FilePath).TrimStart('.');
        var rawBase = !string.IsNullOrWhiteSpace(customBaseName)
            ? customBaseName
            : Path.GetFileNameWithoutExtension(feedback.FilePath);
        var safeBase = ExportFileNameBuilder.SanitizeFileName(rawBase, "LumiIris");
        var dest = await _shellService.PickSaveFileAsync(
            "另存导出成品",
            safeBase,
            string.IsNullOrEmpty(ext) ? "png" : ext,
            ExportDirectoryPath);
        if (string.IsNullOrWhiteSpace(dest)) return null;
        await Task.Run(() => File.Copy(feedback.FilePath, dest, overwrite: true));
        StatusMessage = $"已导出成功：{Path.GetFileName(dest)}";
        if (AutoOpenFolderAfterExport)
            _shellService.RevealInFileManager(dest);
        FireExportSuccessToast(dest);
        return dest;
    }

    [RelayCommand]
    public async Task SaveCurrentProjectAsync(string? customName = null)
    {
        if (!string.IsNullOrWhiteSpace(customName))
            ProjectName = customName.Trim();
        await FlushProjectSaveNowAsync();
        StatusMessage = $"工程已保存：{ProjectName}";
    }

    public async Task SaveProjectAsNewCopyAsync(string? customName = null)
    {
        await FlushProjectSaveNowAsync();
        var newId = $"proj_{Guid.NewGuid().ToString("N")[..8]}";
        var assetDir = _projectRepo.GetProjectAssetDir(newId);

        string CopyAssetFile(string srcPath, string prefix)
        {
            if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) return srcPath;
            var ext = Path.GetExtension(srcPath);
            if (string.IsNullOrEmpty(ext)) ext = ".png";
            var dest = Path.Combine(assetDir, $"{prefix}_{Guid.NewGuid().ToString("N")[..6]}{ext}");
            File.Copy(srcPath, dest, overwrite: true);
            return dest;
        }

        _assetsModel = await Task.Run(() => _assetsModel.Select((a, idx) => a with
        {
            LocalBitmapPath = CopyAssetFile(a.LocalBitmapPath, $"eye_{idx:D3}_L"),
            PairedRightBitmapPath = string.IsNullOrWhiteSpace(a.PairedRightBitmapPath)
                ? null
                : CopyAssetFile(a.PairedRightBitmapPath!, $"eye_{idx:D3}_R")
        }).ToList());

        _projectId = newId;
        _createdAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ProjectName = string.IsNullOrWhiteSpace(customName)
            ? $"{ProjectName} 副本"
            : customName.Trim();

        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        await FlushProjectSaveNowAsync();
        StatusMessage = $"已另存为新工程「{ProjectName}」";
    }

    public async Task CreateNewProjectAsync(string? customName = null)
    {
        await FlushProjectSaveNowAsync();
        _undoStack.Clear();
        _redoStack.Clear();
        _projectId = $"proj_{Guid.NewGuid().ToString("N")[..8]}";
        _createdAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ProjectName = string.IsNullOrWhiteSpace(customName)
            ? $"新建排版工程 {DateTime.Now:MM-dd HH:mm}"
            : customName.Trim();
        _assetsModel = [];
        SelectedAssetId = null;
        SelectedPlacedInstanceId = null;
        _hasManualFillStrategyOverride = false;
        Config = Config with { FillStrategy = FillStrategy.AUTO_FILL_SINGLE };
        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        await FlushProjectSaveNowAsync();
        StatusMessage = $"已新建空白工程「{ProjectName}」";
    }

    [RelayCommand]
    public async Task ExportProjectBundleAsync(string? customName = null)
    {
        if (!string.IsNullOrWhiteSpace(customName))
            ProjectName = customName.Trim();
        await FlushProjectSaveNowAsync();
        var dest = await _shellService.PickSaveFileAsync("保存 / 导出工程文件", ProjectName, "lumi", ExportDirectoryPath);
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _projectRepo.ExportProjectBundleFileAsync(BuildProjectSnapshot(), dest);
        StatusMessage = $"已导出工程文件：{dest}";
        _shellService.RevealInFileManager(dest);
    }

    public async Task ExportSpecificProjectBundleAsync(IrisProject proj)
    {
        var dest = await _shellService.PickSaveFileAsync("导出工程文件", proj.Name, "lumi", ExportDirectoryPath);
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _projectRepo.ExportProjectBundleFileAsync(proj, dest);
        StatusMessage = $"已导出工程「{proj.Name}」：{dest}";
        _shellService.RevealInFileManager(dest);
    }

    public async Task SaveCurrentAsPresetAsync(
        string name,
        string? exportTag = null,
        string? exportNameTemplate = null,
        bool bindCurrentExportDir = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var cleanName = name.Trim();
        var cleanTag = exportTag != null ? exportTag.Trim() : ExportTag;
        var cleanTpl = !string.IsNullOrWhiteSpace(exportNameTemplate)
            ? exportNameTemplate.Trim()
            : ExportNameTemplate;
        var boundDir = bindCurrentExportDir ? ExportDirectoryPath : null;

        var paper = PaperPresets.ById(Config.PaperPresetId);
        var descParts = new List<string> { $"{paper.Name} · {Config.ArrangementMode.DisplayName()} · {Config.ColorMode.DisplayName()}" };
        if (!string.IsNullOrWhiteSpace(cleanTag))
            descParts.Add($"导出后缀「{cleanTag}」");
        if (!string.IsNullOrWhiteSpace(boundDir))
            descParts.Add($"目录：{Path.GetFileName(boundDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}");

        var template = new LayoutPresetTemplate(
            $"preset_{Guid.NewGuid().ToString("N")[..8]}",
            cleanName,
            string.Join(" · ", descParts),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Config,
            ExportTag: string.IsNullOrWhiteSpace(cleanTag) ? null : cleanTag,
            ExportNameTemplate: cleanTpl,
            ExportDirectoryOverride: boundDir);
        await _projectRepo.SavePresetAsync(template);
        var presets = await _projectRepo.ListPresetsAsync();
        SavedPresets.Clear();
        foreach (var p in presets) SavedPresets.Add(new PresetItemViewModel(p));
        LastPresetName = template.Name;

        // Also sync active export tag/template to match what was just saved
        UpdateExportNaming(template: cleanTpl, exportTag: cleanTag);
        StatusMessage = string.IsNullOrWhiteSpace(cleanTag)
            ? $"已保存设定「{template.Name}」"
            : $"已保存设定「{template.Name}」（导出后缀：{cleanTag}）";
    }

    [RelayCommand]
    public void ApplyPreset(LayoutPresetTemplate template)
    {
        if (template.Config == null) return;
        PushUndoSnapshot();
        LastPresetName = template.Name;
        UpdateConfig(_ => template.Config, manualStrategyChanged: true);
        UpdateExportNaming(
            template: !string.IsNullOrWhiteSpace(template.ExportNameTemplate) ? template.ExportNameTemplate : null,
            exportTag: template.ExportTag ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(template.ExportDirectoryOverride))
            SetExportDirectory(template.ExportDirectoryOverride);
        StatusMessage = !string.IsNullOrWhiteSpace(template.ExportTag)
            ? $"已套用设定「{template.Name}」（导出预览：{ExportFileNamePreview}）"
            : $"已套用设定「{template.Name}」";
    }

    [RelayCommand]
    public void DeletePreset(string templateId)
    {
        if (_projectRepo.DeletePreset(templateId))
        {
            var match = SavedPresets.FirstOrDefault(p => p.Id == templateId);
            if (match != null) SavedPresets.Remove(match);
            StatusMessage = "已删除预设";
        }
    }

    public void LoadProjectFromExternal(IrisProject proj)
    {
        PushUndoSnapshot();
        ApplyLoadedProject(proj, pushUndo: false);
        _ = FlushProjectSaveNowAsync();
    }

    public void UpdateShowcaseConfig(Func<ShowcaseConfig, ShowcaseConfig> transform)
    {
        PushUndoSnapshot(coalesceWindowMs: 350);
        var updatedShowcase = transform(Config.EffectiveShowcaseConfig);
        Config = Config with { ShowcaseConfig = updatedShowcase };
        ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
        OnPropertyChanged(nameof(Config));
        StateChanged?.Invoke();
        _prefs?.SaveShowcaseConfig(updatedShowcase);
        ScheduleAutoSave();
    }

    private void UpdateConfig(Func<LayoutConfig, LayoutConfig> transform, bool manualStrategyChanged = false, int undoCoalesceMs = 350)
    {
        PushUndoSnapshot(coalesceWindowMs: undoCoalesceMs);
        if (manualStrategyChanged) _hasManualFillStrategyOverride = true;
        Config = transform(Config);
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
    }

    private void UpdateAssetModel(string assetId, Func<EyeAsset, EyeAsset> transform)
    {
        PushUndoSnapshot(coalesceWindowMs: 350);
        _assetsModel = _assetsModel.Select(a => a.Id == assetId ? transform(a) : a).ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
    }

    private (string GroupId, string GroupName) AllocateImportGroup(string? preferredLabel = null)
    {
        var existingCount = _assetsModel.Select(a => a.EffectiveImportGroupId).Distinct(StringComparer.Ordinal).Count();
        var seq = existingCount + 1;
        var id = $"igrp_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Guid.NewGuid().ToString("N")[..4]}";
        var raw = (preferredLabel ?? "").Trim();
        var cleanName = string.IsNullOrWhiteSpace(raw)
            ? $"第 {seq} 组导入"
            : (raw.Length > 20 ? raw[..20] : raw);
        return (id, cleanName);
    }

    private void AddAssetsToWorkspace(
        IReadOnlyList<EyeAsset> newAssets,
        bool selectLast,
        LayoutUnitMode? preferredUnitMode = null,
        MultiColorOrderMode? preferredOrderMode = null,
        FillStrategy? preferredFillStrategy = null,
        string? explicitGroupId = null,
        string? importGroupLabel = null)
    {
        if (newAssets.Count == 0) return;

        var (allocGid, allocGname) = !string.IsNullOrWhiteSpace(explicitGroupId)
            ? (explicitGroupId!, string.IsNullOrWhiteSpace(importGroupLabel) ? "导入素材组" : importGroupLabel!.Trim())
            : AllocateImportGroup(importGroupLabel);
        if (allocGname.Length > 20) allocGname = allocGname[..20];

        var stamped = newAssets.Select(a =>
            string.IsNullOrWhiteSpace(a.ImportGroupId)
                ? a with { ImportGroupId = allocGid, ImportGroupName = allocGname }
                : (string.IsNullOrWhiteSpace(a.ImportGroupName) ? a with { ImportGroupName = allocGname } : a)).ToList();

        _assetsModel = _assetsModel.Concat(stamped).ToList();
        if (selectLast) SelectedAssetId = stamped[^1].Id;

        var cfg = Config;
        if (preferredFillStrategy != null)
            cfg = cfg with { FillStrategy = preferredFillStrategy.Value };
        else if (!_hasManualFillStrategyOverride)
            cfg = cfg with { FillStrategy = FillStrategy.AUTO_FILL_SINGLE };
        if (preferredUnitMode != null)
            cfg = cfg with { UnitMode = preferredUnitMode.Value };
        if (preferredOrderMode != null)
            cfg = cfg with { MultiColorOrderMode = preferredOrderMode.Value };

        Config = cfg;
        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
    }

    public void SetGroupDiameter(string groupId, double diameterMm)
    {
        var v = Math.Clamp((float)diameterMm, 1f, 200f);
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        PushUndoSnapshot(coalesceWindowMs: 350);
        _assetsModel = _assetsModel
            .Select(a => a.EffectiveImportGroupId == groupId ? EyeMetrics.ApplyCalibratedVerticalDiameter(a, v) : a)
            .ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已将「{matches[0].EffectiveImportGroupName}」（{matches.Count} 款）尺寸统一设为 {v:F1}mm";
    }

    public void StepGroupDiameter(string groupId, double deltaMm)
    {
        var first = _assetsModel.FirstOrDefault(a => a.EffectiveImportGroupId == groupId);
        if (first == null) return;
        var next = Math.Round((first.NominalDiameterMm + deltaMm) * 2.0) / 2.0;
        SetGroupDiameter(groupId, next);
    }

    public void PatchEyeBaseConfig(
        bool? enabled = null,
        double? defaultDiameterMm = null,
        int? colorArgb = null,
        bool? softRimEnabled = null,
        double? softRimStrength = null,
        bool? stemGuideEnabled = null,
        CutLineStyle? stemGuideStyle = null)
    {
        UpdateConfig(c =>
        {
            var cur = c.EffectiveEyeBase;
            var next = cur with
            {
                Enabled = enabled ?? cur.Enabled,
                DefaultDiameterMm = defaultDiameterMm.HasValue ? Math.Clamp((float)defaultDiameterMm.Value, 2f, 200f) : cur.DefaultDiameterMm,
                ColorArgb = colorArgb ?? cur.ColorArgb,
                SoftRimShadowEnabled = softRimEnabled ?? cur.SoftRimShadowEnabled,
                SoftRimShadowStrength = softRimStrength.HasValue ? Math.Clamp((float)softRimStrength.Value, 0f, 0.85f) : cur.SoftRimShadowStrength,
                StemGuideEnabled = stemGuideEnabled ?? cur.StemGuideEnabled,
                StemGuideStyle = stemGuideStyle ?? cur.StemGuideStyle
            };
            return c with { EyeBase = next };
        });

        var eb = Config.EffectiveEyeBase;
        StatusMessage = eb.Enabled
            ? $"已开启同心眼底（默认 {eb.DefaultDiameterMm:F1}mm）"
            : "已关闭全局同心眼底";
    }

    public void SetGroupEyeBase(string groupId, bool? enabledOverride, double? diameterMmOverride, bool clearOverride = false)
    {
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        PushUndoSnapshot(coalesceWindowMs: 350);
        var globalEb = Config.EffectiveEyeBase;
        var clampedD = diameterMmOverride.HasValue ? Math.Clamp((float)diameterMmOverride.Value, 2f, 200f) : (float?)null;
        _assetsModel = _assetsModel.Select(a =>
        {
            if (a.EffectiveImportGroupId != groupId) return a;
            if (clearOverride)
                return a with { EyeBaseEnabledOverride = null, EyeBaseDiameterMmOverride = null };
            var nextEnabled = enabledOverride ?? a.EyeBaseEnabledOverride ?? (clampedD.HasValue ? true : globalEb.Enabled);
            return a with
            {
                EyeBaseEnabledOverride = nextEnabled,
                EyeBaseDiameterMmOverride = clampedD ?? a.EyeBaseDiameterMmOverride
            };
        }).ToList();

        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        var gName = matches[0].EffectiveImportGroupName;
        StatusMessage = clearOverride
            ? $"已将「{gName}」眼底恢复跟随全局设置"
            : enabledOverride == false
                ? $"已关闭「{gName}」眼底"
                : clampedD.HasValue
                    ? $"已将「{gName}」眼底设为 {clampedD.Value:F1}mm"
                    : $"已开启「{gName}」眼底";
    }

    public void StepGroupEyeBaseDiameter(string groupId, double deltaMm)
    {
        var first = _assetsModel.FirstOrDefault(a => a.EffectiveImportGroupId == groupId);
        if (first == null) return;
        var cur = first.EffectiveEyeBaseDiameterMm(Config.EffectiveEyeBase);
        var next = Math.Round((cur + deltaMm) * 2.0) / 2.0;
        SetGroupEyeBase(groupId, enabledOverride: null, diameterMmOverride: next, clearOverride: false);
    }

    public void SetAssetEyeBase(string? assetId, bool? enabledOverride, double? diameterMmOverride, bool clearOverride = false)
    {
        var targetId = string.IsNullOrWhiteSpace(assetId) ? SelectedAssetId : assetId;
        var target = !string.IsNullOrWhiteSpace(targetId) ? _assetsModel.FirstOrDefault(a => a.Id == targetId) : null;
        if (target == null) return;

        PushUndoSnapshot(coalesceWindowMs: 350);
        var globalEb = Config.EffectiveEyeBase;
        var clampedD = diameterMmOverride.HasValue ? Math.Clamp((float)diameterMmOverride.Value, 2f, 200f) : (float?)null;
        _assetsModel = _assetsModel.Select(a =>
        {
            if (a.Id != target.Id) return a;
            if (clearOverride)
                return a with { EyeBaseEnabledOverride = null, EyeBaseDiameterMmOverride = null };
            var nextEnabled = enabledOverride ?? a.EyeBaseEnabledOverride ?? (clampedD.HasValue ? true : globalEb.Enabled);
            return a with
            {
                EyeBaseEnabledOverride = nextEnabled,
                EyeBaseDiameterMmOverride = clampedD ?? a.EyeBaseDiameterMmOverride
            };
        }).ToList();

        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = clearOverride
            ? $"已将「{target.Name}」眼底恢复跟随全局设置"
            : enabledOverride == false
                ? $"已关闭「{target.Name}」眼底"
                : clampedD.HasValue
                    ? $"已将「{target.Name}」眼底设为 {clampedD.Value:F1}mm"
                    : $"已开启「{target.Name}」眼底";
    }

    public void RestoreGroupOriginalSize(string groupId)
    {
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        PushUndoSnapshot();
        double maxExplicitPpi = 0;
        _assetsModel = _assetsModel.Select(a =>
        {
            if (a.EffectiveImportGroupId != groupId) return a;
            var res = a.SourceDpi > 1f
                ? new PngMetadataHelper.PhysicalImageResolution(a.SourceDpi, a.SourceDpi, true)
                : PngMetadataHelper.ReadImagePhysicalResolution(a.LocalBitmapPath);
            if (res.HasExplicitMetadata)
                maxExplicitPpi = Math.Max(maxExplicitPpi, res.PpiY);
            return EyeMetrics.ApplyOriginalPhysicalSize(a, res.PpiX, res.PpiY);
        }).ToList();

        if (maxExplicitPpi > 0)
            UpgradePrintDpiForOriginalSizeIfNeeded(maxExplicitPpi, true);
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已将「{matches[0].EffectiveImportGroupName}」（{matches.Count} 款）恢复为原图 1:1 真实尺寸";
    }

    public void SetGroupCount(string groupId, int count)
    {
        var c = Math.Clamp(count, 1, 500);
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        PushUndoSnapshot(coalesceWindowMs: 350);
        _assetsModel = _assetsModel
            .Select(a => a.EffectiveImportGroupId == groupId ? a with { DesiredCount = c } : a)
            .ToList();
        if (Config.FillStrategy != FillStrategy.MIXED_BATCH)
        {
            Config = Config with { FillStrategy = FillStrategy.MIXED_BATCH };
            _hasManualFillStrategyOverride = true;
        }
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已将「{matches[0].EffectiveImportGroupName}」（{matches.Count} 款）每款数量设为 {c} 组";
    }

    public void StepGroupCount(string groupId, int delta)
    {
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        PushUndoSnapshot(coalesceWindowMs: 350);
        _assetsModel = _assetsModel
            .Select(a => a.EffectiveImportGroupId == groupId
                ? a with { DesiredCount = Math.Clamp(a.DesiredCount + delta, 1, 500) }
                : a)
            .ToList();
        if (Config.FillStrategy != FillStrategy.MIXED_BATCH)
        {
            Config = Config with { FillStrategy = FillStrategy.MIXED_BATCH };
            _hasManualFillStrategyOverride = true;
        }
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        var updatedFirst = _assetsModel.FirstOrDefault(a => a.EffectiveImportGroupId == groupId);
        StatusMessage = updatedFirst != null
            ? $"已调整「{updatedFirst.EffectiveImportGroupName}」数量（当前 {updatedFirst.DesiredCount} 组）"
            : "已调整分组数量";
    }

    public void RenameAssetGroup(string groupId, string newName)
    {
        var trimmed = (newName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;
        if (trimmed.Length > 24) trimmed = trimmed[..24];
        if (!_assetsModel.Any(a => a.EffectiveImportGroupId == groupId)) return;

        PushUndoSnapshot();
        _assetsModel = _assetsModel
            .Select(a => a.EffectiveImportGroupId == groupId
                ? a with { ImportGroupId = groupId, ImportGroupName = trimmed }
                : a)
            .ToList();
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已将分组重命名为「{trimmed}」";
    }

    public void RemoveAssetGroup(string groupId)
    {
        var removed = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (removed.Count == 0) return;

        PushUndoSnapshot();
        _assetsModel = _assetsModel.Where(a => a.EffectiveImportGroupId != groupId).ToList();
        if (SelectedAssetId != null && _assetsModel.All(a => a.Id != SelectedAssetId))
            SelectedAssetId = _assetsModel.FirstOrDefault()?.Id;
        SelectedPlacedInstanceId = null;

        if (_assetsModel.Count == 0 && !_hasManualFillStrategyOverride)
            Config = Config with { FillStrategy = FillStrategy.AUTO_FILL_SINGLE };

        RegenerateLayouts(resetPage: true);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        StatusMessage = _assetsModel.Count == 0
            ? "已移除分组，画布已清空"
            : $"已移除「{removed[0].EffectiveImportGroupName}」（共 {removed.Count} 款）并重新排版";
        _ = FlushProjectSaveNowAsync();
    }

    public void SetGroupEnabled(string groupId, bool enabled)
    {
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0 || matches.All(a => a.Enabled == enabled)) return;

        PushUndoSnapshot();
        _assetsModel = _assetsModel
            .Select(a => a.EffectiveImportGroupId == groupId ? a with { Enabled = enabled } : a)
            .ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = enabled
            ? $"已开启「{matches[0].EffectiveImportGroupName}」（{matches.Count} 款）参与排版"
            : $"已关闭「{matches[0].EffectiveImportGroupName}」（{matches.Count} 款），暂不参与排版";
    }

    public void ToggleAssetEnabled(string assetId)
    {
        var target = _assetsModel.FirstOrDefault(a => a.Id == assetId);
        if (target == null) return;

        var next = !target.Enabled;
        PushUndoSnapshot();
        _assetsModel = _assetsModel
            .Select(a => a.Id == assetId ? a with { Enabled = next } : a)
            .ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = next
            ? $"已开启「{target.Name}」参与排版"
            : $"已关闭「{target.Name}」，暂不参与排版";
    }

    public void StepAssetWeight(string assetId, int delta)
    {
        var target = _assetsModel.FirstOrDefault(a => a.Id == assetId);
        if (target == null || delta == 0) return;
        SetAssetWeight(assetId, target.ClampedLayoutWeightDelta + delta);
    }

    public void SetAssetWeight(string assetId, int weightDelta)
    {
        var target = _assetsModel.FirstOrDefault(a => a.Id == assetId);
        if (target == null) return;

        var clamped = Math.Clamp(weightDelta, EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);
        if (clamped == target.ClampedLayoutWeightDelta) return;

        PushUndoSnapshot(coalesceWindowMs: 300);
        _assetsModel = _assetsModel
            .Select(a => a.Id == assetId ? a with { LayoutWeightDelta = clamped } : a)
            .ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        var updated = _assetsModel.First(a => a.Id == assetId);
        StatusMessage = clamped == 0
            ? $"已恢复「{target.Name}」铺满默认权重"
            : $"已将「{target.Name}」铺满权重调为 {(clamped > 0 ? "+" : "")}{clamped}（×{updated.EffectiveLayoutWeight:F2}）";
    }

    public void StepGroupWeight(string groupId, int delta)
    {
        if (delta == 0) return;
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        PushUndoSnapshot(coalesceWindowMs: 300);
        _assetsModel = _assetsModel
            .Select(a => a.EffectiveImportGroupId == groupId
                ? a with
                {
                    LayoutWeightDelta = Math.Clamp(
                        a.ClampedLayoutWeightDelta + delta,
                        EyeAsset.MinLayoutWeightDelta,
                        EyeAsset.MaxLayoutWeightDelta)
                }
                : a)
            .ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        var first = _assetsModel.First(a => a.EffectiveImportGroupId == groupId);
        StatusMessage = $"已同步调整「{first.EffectiveImportGroupName}」权重（{(first.ClampedLayoutWeightDelta > 0 ? "+" : "")}{first.ClampedLayoutWeightDelta}）";
    }

    public void ResetAllWeights()
    {
        if (!HasCustomWeights) return;
        PushUndoSnapshot();
        _assetsModel = _assetsModel.Select(a => a with { LayoutWeightDelta = 0 }).ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = "已将全部眼珠的铺满权重重置为默认";
    }

    private int NextAvailableColorFamilyNumber()
    {
        var used = new HashSet<int>();
        foreach (var a in _assetsModel)
        {
            if (string.IsNullOrWhiteSpace(a.ColorFamilyName)) continue;
            var name = a.ColorFamilyName!.Trim();
            if (name.StartsWith("色组", StringComparison.Ordinal))
            {
                var digits = new string(name.Skip(2).Where(char.IsDigit).ToArray());
                if (int.TryParse(digits, out var n) && n > 0)
                    used.Add(n);
            }
        }
        var next = 1;
        while (used.Contains(next)) next++;
        return next;
    }

    private static List<EyeAsset> CleanupSingletonColorFamilies(List<EyeAsset> list)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var a in list)
        {
            if (string.IsNullOrWhiteSpace(a.ColorFamilyId)) continue;
            counts.TryGetValue(a.ColorFamilyId!, out var c);
            counts[a.ColorFamilyId!] = c + 1;
        }
        return list.Select(a =>
            !string.IsNullOrWhiteSpace(a.ColorFamilyId) && (!counts.TryGetValue(a.ColorFamilyId!, out var c) || c < 2)
                ? a with { ColorFamilyId = null, ColorFamilyName = null, ColorFamilyHex = null }
                : a).ToList();
    }

    public async Task AutoDetectColorFamiliesAsync()
    {
        if (_assetsModel.Count < 2)
        {
            StatusMessage = "至少需要 2 款眼珠才能识别同色小组";
            return;
        }

        IsBusy = true;
        try
        {
            var snapshot = _assetsModel.ToList();
            var detected = await Task.Run(() => EyeColorFamilyMatcher.DetectFamiliesAcrossAssets(snapshot));
            if (detected.Count == 0)
            {
                StatusMessage = "未检测到外圈同色的双款/多款眼珠（可点击「绑同色组」手动选择绑定）";
                return;
            }

            PushUndoSnapshot();
            var byAssetId = new Dictionary<string, (string Id, string Name, string Hex)>(StringComparer.Ordinal);
            foreach (var fam in detected)
            {
                foreach (var aid in fam.MemberAssetIds)
                    byAssetId[aid] = (fam.FamilyId, fam.FamilyName, fam.SwatchHex);
            }

            _assetsModel = _assetsModel.Select(a =>
                byAssetId.TryGetValue(a.Id, out var fam)
                    ? a with { ColorFamilyId = fam.Id, ColorFamilyName = fam.Name, ColorFamilyHex = fam.Hex }
                    : a with { ColorFamilyId = null, ColorFamilyName = null, ColorFamilyHex = null })
                .ToList();

            RegenerateLayouts(resetPage: false);
            SyncAssetViewModels();
            NotifyAllWorkspaceProperties();
            ScheduleAutoSave();
            var totalBound = detected.Sum(d => d.MemberAssetIds.Count);
            StatusMessage = $"已自动识别并绑定 {detected.Count} 组同色小组（共 {totalBound} 款眼珠，同色分块避让时将紧挨排布）";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void BindAssetsAsColorFamily(IReadOnlyList<string> assetIds, string? customName = null)
    {
        var idSet = assetIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        if (idSet.Count < 2)
        {
            StatusMessage = "请至少勾选 2 款眼珠以绑定为同色小组";
            return;
        }

        var members = _assetsModel.Where(a => idSet.Contains(a.Id)).ToList();
        if (members.Count < 2) return;

        PushUndoSnapshot();
        var famId = $"cf_{Guid.NewGuid():N}"[..12];
        var label = !string.IsNullOrWhiteSpace(customName)
            ? customName.Trim()
            : $"色组 {NextAvailableColorFamilyNumber()}";
        if (label.Length > 16) label = label[..16];

        var swatchHex = members.Select(m => m.ColorFamilyHex).FirstOrDefault(h => !string.IsNullOrWhiteSpace(h));
        if (string.IsNullOrWhiteSpace(swatchHex))
        {
            var fp = EyeColorFamilyMatcher.ExtractFromBitmapFile(members[0].LocalBitmapPath);
            swatchHex = fp?.SwatchHex ?? "#2563EB";
        }

        var updated = _assetsModel.Select(a =>
            idSet.Contains(a.Id)
                ? a with { ColorFamilyId = famId, ColorFamilyName = label, ColorFamilyHex = swatchHex }
                : a).ToList();
        _assetsModel = CleanupSingletonColorFamilies(updated);

        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已将 {members.Count} 款眼珠绑定为「{label}」，在同色分块避让模式下将作为同色小组紧挨排布";
    }

    public void UnbindAssetFromColorFamily(string assetId)
    {
        var target = _assetsModel.FirstOrDefault(a => a.Id == assetId);
        if (target == null || !target.HasColorFamily) return;

        PushUndoSnapshot();
        var updated = _assetsModel.Select(a =>
            a.Id == assetId
                ? a with { ColorFamilyId = null, ColorFamilyName = null, ColorFamilyHex = null }
                : a).ToList();
        _assetsModel = CleanupSingletonColorFamilies(updated);

        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已将「{target.Name}」从同色小组解绑";
    }

    public void DissolveColorFamily(string colorFamilyId)
    {
        if (string.IsNullOrWhiteSpace(colorFamilyId)) return;
        if (!_assetsModel.Any(a => string.Equals(a.ColorFamilyId, colorFamilyId, StringComparison.Ordinal))) return;

        PushUndoSnapshot();
        var famName = _assetsModel.First(a => string.Equals(a.ColorFamilyId, colorFamilyId, StringComparison.Ordinal)).ColorFamilyName ?? "同色小组";
        _assetsModel = _assetsModel.Select(a =>
            string.Equals(a.ColorFamilyId, colorFamilyId, StringComparison.Ordinal)
                ? a with { ColorFamilyId = null, ColorFamilyName = null, ColorFamilyHex = null }
                : a).ToList();

        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = $"已拆开「{famName}」";
    }

    public void ClearAllColorFamilies()
    {
        if (!HasColorFamilies) return;
        PushUndoSnapshot();
        _assetsModel = _assetsModel.Select(a =>
            a with { ColorFamilyId = null, ColorFamilyName = null, ColorFamilyHex = null }).ToList();
        RegenerateLayouts(resetPage: false);
        SyncAssetViewModels();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
        StatusMessage = "已清空全部同色小组绑定";
    }

    public void RefreshEyeLibrary()
    {
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
    }

    public void SaveAssetToLibrary(string assetId, string? groupName = null)
    {
        var asset = _assetsModel.FirstOrDefault(a => a.Id == assetId);
        if (asset == null) return;

        var saved = _eyeLibraryRepo.SaveAsset(asset, groupName);
        if (saved == null)
        {
            StatusMessage = $"保存失败：未找到「{asset.Name}」本地图片文件";
            return;
        }
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已将「{saved.Name}」存入眼珠库（分组：{saved.EffectiveGroupName}）";
    }

    public void SaveGroupToLibrary(string groupId, string? groupName = null)
    {
        var matches = _assetsModel.Where(a => a.EffectiveImportGroupId == groupId).ToList();
        if (matches.Count == 0) return;

        var targetGroup = string.IsNullOrWhiteSpace(groupName)
            ? matches[0].EffectiveImportGroupName
            : groupName.Trim();
        var saved = _eyeLibraryRepo.SaveAssets(matches, targetGroup);
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = saved.Count > 0
            ? $"已将分组「{targetGroup}」（{saved.Count} 款）存入眼珠库"
            : "未能保存到眼珠库：素材源文件不可用";
    }

    public void SaveAllAssetsToLibrary()
    {
        if (_assetsModel.Count == 0) return;
        var total = 0;
        foreach (var grp in _assetsModel.GroupBy(a => a.EffectiveImportGroupId))
        {
            var items = grp.ToList();
            if (items.Count == 0) continue;
            var saved = _eyeLibraryRepo.SaveAssets(items, items[0].EffectiveImportGroupName);
            total += saved.Count;
        }
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = total > 0
            ? $"已将当前画布 {total} 款眼珠按原分组存入眼珠库"
            : "当前没有可保存的本地眼珠素材";
    }

    public async Task ImportLibraryEntriesAsync(IReadOnlyList<string> entryIds, string? targetGroupName = null)
    {
        if (entryIds.Count == 0) return;

        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        var idSet = entryIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        // Preserve the repository's natural numeric ordering (#01, #02, ..., #10, #11) instead of arbitrary click order
        var selectedEntries = _libraryEntries
            .Where(e => idSet.Contains(e.Id))
            .ToList();

        if (selectedEntries.Count == 0)
        {
            StatusMessage = "未在眼珠库中找到所选眼珠素材";
            NotifyAllWorkspaceProperties();
            return;
        }

        PushUndoSnapshot();
        var createdTotal = 0;
        EyeAsset? lastCreated = null;
        var overrideGroup = string.IsNullOrWhiteSpace(targetGroupName) ? null : targetGroupName.Trim();

        foreach (var grp in selectedEntries.GroupBy(e => overrideGroup ?? e.EffectiveGroupName, StringComparer.Ordinal))
        {
            var (gid, gname) = AllocateImportGroup(grp.Key);
            var batch = new List<EyeAsset>();
            foreach (var entry in grp)
            {
                var created = await Task.Run(() =>
                    _eyeLibraryRepo.CreateWorkspaceAssetFromEntry(entry, _projectRepo, _projectId, gid, gname));
                if (created != null)
                {
                    batch.Add(created);
                    lastCreated = created;
                }
            }
            if (batch.Count > 0)
            {
                AddAssetsToWorkspace(
                    batch,
                    selectLast: true,
                    preferredFillStrategy: Config.FillStrategy,
                    explicitGroupId: gid,
                    importGroupLabel: gname);
                createdTotal += batch.Count;
            }
        }

        if (lastCreated != null) SelectedAssetId = lastCreated.Id;
        await FlushProjectSaveNowAsync();
        StatusMessage = createdTotal > 0
            ? $"已从眼珠库导入 {createdTotal} 款眼珠到当前画布"
            : "眼珠库导入失败：原图文件缺失";
    }

    public Task ImportLibraryGroupAsync(string groupName)
    {
        var target = string.IsNullOrWhiteSpace(groupName) ? "默认眼珠库" : groupName.Trim();
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        var ids = _libraryEntries
            .Where(e => string.Equals(e.EffectiveGroupName, target, StringComparison.Ordinal))
            .Select(e => e.Id)
            .ToList();
        return ImportLibraryEntriesAsync(ids, targetGroupName: target);
    }

    public void RenameLibraryEntry(string entryId, string newName)
    {
        if (!_eyeLibraryRepo.RenameEntry(entryId, newName)) return;
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已重命名眼珠库条目为「{newName.Trim()}」";
    }

    public void RenameLibraryGroup(string oldGroupName, string newGroupName)
    {
        var count = _eyeLibraryRepo.RenameGroup(oldGroupName, newGroupName);
        if (count <= 0) return;
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已将眼珠库分组重命名为「{newGroupName.Trim()}」（共 {count} 款）";
    }

    public void DeleteLibraryEntry(string entryId)
    {
        var existing = _libraryEntries.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
        if (!_eyeLibraryRepo.DeleteEntry(entryId)) return;
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = existing != null
            ? $"已从眼珠库移除「{existing.Name}」"
            : "已从眼珠库移除条目";
    }

    public void DeleteLibraryEntries(IReadOnlyList<string> entryIds)
    {
        var count = _eyeLibraryRepo.DeleteEntries(entryIds);
        if (count <= 0) return;
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已从眼珠库删除 {count} 款眼珠";
    }

    public void DeleteLibraryGroup(string groupName)
    {
        var target = string.IsNullOrWhiteSpace(groupName) ? "默认眼珠库" : groupName.Trim();
        var count = _eyeLibraryRepo.DeleteGroup(target);
        if (count <= 0) return;
        _libraryEntries = _eyeLibraryRepo.ListEntries().ToList();
        NotifyAllWorkspaceProperties();
        StatusMessage = $"已从眼珠库删除分组「{target}」（共 {count} 款）";
    }

    private void ApplyLoadedProject(IrisProject proj, bool pushUndo)
    {
        if (pushUndo) PushUndoSnapshot();
        _projectId = proj.Id;
        ProjectName = proj.Name;
        _createdAtEpochMs = proj.CreatedAtEpochMs;
        Config = proj.EffectiveConfig;
        if (((Config.BackgroundColorArgb >> 24) & 0xFF) != 0 &&
            Config.BackgroundColorArgb != unchecked((int)0xFFFFFFFF))
        {
            _lastCustomPaperColorArgb = Config.BackgroundColorArgb;
        }
        _assetsModel = proj.EffectiveAssets
            .Select(a => string.IsNullOrWhiteSpace(a.ImportGroupId)
                ? a with { ImportGroupId = a.EffectiveImportGroupId, ImportGroupName = a.EffectiveImportGroupName }
                : a)
            .ToList();
        SelectedAssetId = _assetsModel.FirstOrDefault()?.Id;
        SelectedPlacedInstanceId = null;

        var loadedPlan = proj.EffectivePlan;
        Plan = EnsureLoadedPlanFitsPaper(loadedPlan, _assetsModel, Config, SelectedAssetId);
        ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
        CurrentPageIndex = 0;

        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
    }

    private LayoutPlan EnsureLoadedPlanFitsPaper(LayoutPlan loaded, IReadOnlyList<EyeAsset> assets, LayoutConfig cfg, string? selectedId)
    {
        var pages = loaded.EffectivePages;
        if (assets.Count > 0 && pages.Sum(p => p.Items.Count) == 0)
            return _printEngine.GeneratePlan(assets, cfg, selectedId);

        var hasManualEdits = pages.Any(p => p.Items.Any(it =>
            it.Deleted ||
            MathF.Abs(it.ManualOffsetXMm) > 0.01f ||
            MathF.Abs(it.ManualOffsetYMm) > 0.01f));
        if (!hasManualEdits)
            return _printEngine.GeneratePlan(assets, cfg, selectedId);

        var pw = cfg.EffectivePaperWidthMm;
        var ph = cfg.EffectivePaperHeightMm;
        var overflowDetected = pages.Any(p => p.Items.Any(it =>
            it.EffectiveCenterXMm + it.PrintedWidthMm * 0.5f > pw - 0.5f ||
            it.EffectiveCenterYMm + it.PrintedHeightMm * 0.5f > ph - 0.5f ||
            it.EffectiveCenterXMm - it.PrintedWidthMm * 0.5f < 0.5f ||
            it.EffectiveCenterYMm - it.PrintedHeightMm * 0.5f < 0.5f));

        return overflowDetected ? _printEngine.GeneratePlan(assets, cfg, selectedId) : loaded;
    }

    private void RegenerateLayouts(bool resetPage)
    {
        Plan = _printEngine.GeneratePlan(_assetsModel, Config, SelectedAssetId);
        ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
        CurrentPageIndex = resetPage ? 0 : Math.Clamp(CurrentPageIndex, 0, Math.Max(0, PageCount - 1));
    }

    private void SyncAssetViewModels()
    {
        var scale = Config.EffectiveOpticalCompensation.EffectiveScale();
        var eyeBase = Config.EffectiveEyeBase;
        var existingById = Assets.ToDictionary(vm => vm.Id);
        Assets.Clear();

        foreach (var model in _assetsModel)
        {
            if (existingById.TryGetValue(model.Id, out var existing))
            {
                existing.UpdateModel(model, scale, eyeBase);
                existing.IsSelected = model.Id == SelectedAssetId;
                Assets.Add(existing);
            }
            else
            {
                var vm = new AssetItemViewModel(model, scale, eyeBase) { IsSelected = model.Id == SelectedAssetId };
                Assets.Add(vm);
                _ = LoadThumbForAssetVmAsync(vm, model.LocalBitmapPath);
            }
        }
    }

    private async Task LoadThumbForAssetVmAsync(AssetItemViewModel vm, string path)
    {
        var thumb = await _thumbs.LoadThumbnailAsync(path, 320);
        if (thumb != null)
            UiDispatch.Post(() => vm.ThumbnailPath = thumb);
    }

    private void NotifyPlanUpdated()
    {
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(HasMultiplePages));
        OnPropertyChanged(nameof(CurrentPageLabel));
        OnPropertyChanged(nameof(CurrentPlanSummary));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        StateChanged?.Invoke();
    }

    private void NotifyAllWorkspaceProperties()
    {
        _suppressConfigSync = true;
        try
        {
            OnPropertyChanged(nameof(AssetsById));
            OnPropertyChanged(nameof(AssetsList));
            OnPropertyChanged(nameof(LibraryEntries));
            OnPropertyChanged(nameof(HasCustomWeights));
            OnPropertyChanged(nameof(HasColorFamilies));
            OnPropertyChanged(nameof(ExportDirectoryPath));
            OnPropertyChanged(nameof(IsCustomExportDirectory));
            OnPropertyChanged(nameof(ExportNameTemplate));
            OnPropertyChanged(nameof(ExportBaseNameOverride));
            OnPropertyChanged(nameof(ExportTag));
            OnPropertyChanged(nameof(ExportFileNamePreview));
            OnPropertyChanged(nameof(SelectedAsset));
            OnPropertyChanged(nameof(HasAssets));
            OnPropertyChanged(nameof(IsMixedBatchMode));
            OnPropertyChanged(nameof(IsCustomPaper));
            OnPropertyChanged(nameof(PaperPresetId));
            OnPropertyChanged(nameof(CustomPaperWidthMm));
            OnPropertyChanged(nameof(CustomPaperHeightMm));
            OnPropertyChanged(nameof(LandscapePaper));
            OnPropertyChanged(nameof(DisplayUnit));
            OnPropertyChanged(nameof(Dpi));
            OnPropertyChanged(nameof(ColorMode));
            OnPropertyChanged(nameof(ArrangementMode));
            OnPropertyChanged(nameof(UnitMode));
            OnPropertyChanged(nameof(FillStrategy));
            OnPropertyChanged(nameof(MultiColorOrderMode));
            OnPropertyChanged(nameof(GroupSplitDirection));
            OnPropertyChanged(nameof(HorizontalGapMm));
            OnPropertyChanged(nameof(VerticalGapMm));
            OnPropertyChanged(nameof(PairInnerGapMm));
            OnPropertyChanged(nameof(MarginMm));
            OnPropertyChanged(nameof(MarginTopBottomMm));
            OnPropertyChanged(nameof(MarginLeftRightMm));
            OnPropertyChanged(nameof(MarginAlignment));
            OnPropertyChanged(nameof(SafeSpacingGuardEnabled));
            OnPropertyChanged(nameof(PairRightEyeMirror));
            OnPropertyChanged(nameof(AutoMultiPage));
            OnPropertyChanged(nameof(OpticalEnabled));
            OnPropertyChanged(nameof(MagnificationFactor));
            OnPropertyChanged(nameof(CutCircleEnabled));
            OnPropertyChanged(nameof(CutCircleStyle));
            OnPropertyChanged(nameof(BleedMm));
            OnPropertyChanged(nameof(CrosshairEnabled));
            OnPropertyChanged(nameof(IrisGuideEnabled));
            OnPropertyChanged(nameof(LabelEnabled));
            OnPropertyChanged(nameof(ColorCalibrationBarEnabled));
            OnPropertyChanged(nameof(ApplyShowcaseWatermark));
            OnPropertyChanged(nameof(SelectedAssetDiameterMm));
            OnPropertyChanged(nameof(SelectedAssetQuickSliderMm));
            OnPropertyChanged(nameof(AllAssetsCountSummary));
            OnPropertyChanged(nameof(SelectedAssetIrisRatio));
            OnPropertyChanged(nameof(SelectedAssetRotationDeg));
            OnPropertyChanged(nameof(SelectedAssetMirror));
            OnPropertyChanged(nameof(IsPaperTransparent));
            OnPropertyChanged(nameof(IsPaperWhite));
            OnPropertyChanged(nameof(IsPaperCustomColor));
            OnPropertyChanged(nameof(PaperBackgroundColor));
            OnPropertyChanged(nameof(PaperBackgroundHex));
            OnPropertyChanged(nameof(PaperBackgroundStatusText));
            OnPropertyChanged(nameof(PaperBackgroundBadgeHint));
            OnPropertyChanged(nameof(ExportPrintPngButtonText));
            OnPropertyChanged(nameof(ExportPrintPngTooltip));
            OnPropertyChanged(nameof(ExportPrintPsdButtonText));
            OnPropertyChanged(nameof(ExportPrintPsdTooltip));
            OnPropertyChanged(nameof(ImportOriginalSize));
            OnPropertyChanged(nameof(IsPortraitPaper));
            OnPropertyChanged(nameof(IsLandscapePaper));
            OnPropertyChanged(nameof(IsRgbMode));
            OnPropertyChanged(nameof(IsCmykMode));
            OnPropertyChanged(nameof(IsGridArrangement));
            OnPropertyChanged(nameof(IsHoneycombArrangement));
            OnPropertyChanged(nameof(IsSingleUnit));
            OnPropertyChanged(nameof(IsPairUnit));
            OnPropertyChanged(nameof(IsAutoFillStrategy));
            OnPropertyChanged(nameof(IsMixedBatchStrategy));
            OnPropertyChanged(nameof(IsGroupedOrder));
            OnPropertyChanged(nameof(IsInterleavedOrder));
            OnPropertyChanged(nameof(IsSolidCut));
            OnPropertyChanged(nameof(IsDashedCut));
            OnPropertyChanged(nameof(OpticalPreviewText));
            OnPropertyChanged(nameof(AssetCount));
            NotifyPlanUpdated();
        }
        finally
        {
            _suppressConfigSync = false;
        }
    }

    private void PushUndoSnapshot(long coalesceWindowMs = 0)
    {
        var now = Environment.TickCount64;
        if (coalesceWindowMs > 0 && _undoStack.Count > 0 && now - _lastUndoTimestampMs < coalesceWindowMs)
            return;

        _lastUndoTimestampMs = now;
        _undoStack.Add(CaptureSnapshot());
        if (_undoStack.Count > MaxUndoSteps)
            _undoStack.RemoveAt(0);
        _redoStack.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private UndoSnapshot CaptureSnapshot() => new(Config, _assetsModel.ToList(), SelectedAssetId, Plan);

    private void RestoreSnapshot(UndoSnapshot snap)
    {
        Config = snap.Config;
        if (((Config.BackgroundColorArgb >> 24) & 0xFF) != 0 &&
            Config.BackgroundColorArgb != unchecked((int)0xFFFFFFFF))
        {
            _lastCustomPaperColorArgb = Config.BackgroundColorArgb;
        }
        _assetsModel = snap.Assets.ToList();
        SelectedAssetId = snap.SelectedAssetId;
        Plan = snap.Plan;
        ShowcasePlan = _showcaseEngine.GenerateShowcase(_assetsModel, Config);
        CurrentPageIndex = Math.Clamp(CurrentPageIndex, 0, Math.Max(0, PageCount - 1));
        SyncAssetViewModels();
        SyncBatchCountFromAssets();
        NotifyAllWorkspaceProperties();
        ScheduleAutoSave();
    }

    private readonly object _autoSaveGate = new();

    private void CancelPendingAutoSave()
    {
        lock (_autoSaveGate)
        {
            if (_autoSaveCts != null)
            {
                try { _autoSaveCts.Cancel(); } catch { }
                _autoSaveCts.Dispose();
                _autoSaveCts = null;
            }
        }
    }

    private void ScheduleAutoSave()
    {
        CancellationTokenSource cts;
        lock (_autoSaveGate)
        {
            if (_autoSaveCts != null)
            {
                try { _autoSaveCts.Cancel(); } catch { }
                _autoSaveCts.Dispose();
            }
            cts = new CancellationTokenSource();
            _autoSaveCts = cts;
        }
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(650, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                await _projectRepo.SaveProjectAsync(BuildProjectSnapshot()).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        });
    }

    public Task FlushProjectSaveNowAsync()
    {
        CancelPendingAutoSave();
        return _projectRepo.SaveProjectAsync(BuildProjectSnapshot());
    }

    public void FlushProjectSaveNow()
    {
        CancelPendingAutoSave();
        _projectRepo.SaveProject(BuildProjectSnapshot());
    }

    private IrisProject BuildProjectSnapshot() =>
        new(_projectId, ProjectName, _createdAtEpochMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Config, _assetsModel, Plan);

    private float DefaultImportVerticalMm() => _assetsModel.FirstOrDefault()?.NominalDiameterMm ?? 14f;

    private void UpgradePrintDpiForOriginalSizeIfNeeded(double sourcePpi, bool hasExplicitMetadata)
    {
        if (!hasExplicitMetadata || sourcePpi <= Config.Dpi + 0.5)
            return;
        var clamped = (int)Math.Clamp(Math.Round(sourcePpi), 300, 2400);
        int upgraded = clamped switch
        {
            <= 300 => 300,
            <= 600 => 600,
            <= 900 => 900,
            <= 1200 => 1200,
            _ => clamped
        };
        if (upgraded > Config.Dpi)
            Config = Config with { Dpi = upgraded };
    }

    private EyeAsset CreateCalibratedAsset(
        string id,
        string baseName,
        EyeSourceType sourceType,
        string leftPath,
        string? rightPath,
        string? psdPath,
        string? psdGroupId,
        IReadOnlyList<PsdLayerNode>? psdLayers,
        ExistingArtworkMeasurement metrics,
        float targetMm,
        int codeIndexOffset = 0) =>
        CreateImportedAsset(id, baseName, sourceType, leftPath, rightPath, psdPath, psdGroupId, psdLayers, metrics, targetMm, codeIndexOffset, 300.0, 300.0, useOriginalSize: false);

    private string? ResolvePersistedCmykIccPath(string? psdPath)
    {
        if (string.IsNullOrWhiteSpace(psdPath)) return null;
        if (_psdPathToIccPath.TryGetValue(psdPath, out var cached))
            return !string.IsNullOrWhiteSpace(cached) && File.Exists(cached) ? cached : null;
        var extracted = PsdCmykSeparator.TryExtractCmykIccFromPsd(psdPath);
        var persisted = PsdCmykSeparator.PersistCmykIccProfile(extracted, DesktopStoragePaths.IccProfilesDir);
        _psdPathToIccPath[psdPath] = persisted;
        return persisted;
    }

    private EyeAsset CreateImportedAsset(
        string id,
        string baseName,
        EyeSourceType sourceType,
        string leftPath,
        string? rightPath,
        string? psdPath,
        string? psdGroupId,
        IReadOnlyList<PsdLayerNode>? psdLayers,
        ExistingArtworkMeasurement metrics,
        float targetMm,
        int codeIndexOffset,
        double sourcePpiX,
        double sourcePpiY,
        bool useOriginalSize)
    {
        var nextIndex = _assetsModel.Count + codeIndexOffset + 1;
        var sourceIccPath = ResolvePersistedCmykIccPath(psdPath);
        var raw = new EyeAsset(
            id,
            baseName.Length > 22 ? baseName[..22] : baseName,
            $"#{nextIndex:D2}",
            sourceType,
            leftPath,
            rightPath,
            psdPath,
            psdGroupId,
            psdLayers,
            metrics.WidthPx,
            metrics.HeightPx,
            targetMm,
            metrics.VerticalContentRatio,
            SourceDpi: (float)Math.Round(sourcePpiY > 1.0 ? sourcePpiY : 300.0, 2),
            SourceIccProfilePath: sourceIccPath);

        return useOriginalSize
            ? EyeMetrics.ApplyOriginalPhysicalSize(raw, sourcePpiX, sourcePpiY)
            : EyeMetrics.ApplyCalibratedVerticalDiameter(raw, targetMm);
    }

    private static Task<ExistingArtworkMeasurement> SaveMeasuredBitmapAsync(SKBitmap bmp, string destPath, bool trimTransparent, int dpi = 0) =>
        Task.Run(() =>
        {
            var measured = ImageImportHelper.MeasureAndTrimArtwork(bmp, trimTransparent);
            SkiaBitmapCodec.SaveBitmapAsPng(measured.Bitmap, destPath, dpi: dpi);
            var outM = new ExistingArtworkMeasurement(measured.WidthPx, measured.HeightPx, measured.VerticalContentRatio);
            if (measured.ShouldDispose && !ReferenceEquals(measured.Bitmap, bmp))
                measured.Bitmap.Dispose();
            return outM;
        });

    private async Task OpenQuickImportDialogAsync(
        EyeAsset primary,
        IReadOnlyList<string> assetIds,
        LayoutUnitMode unitMode,
        FillStrategy? preferredFillStrategy = null)
    {
        if (QuickImportDialogRequested == null) return;
        var thumb = await _thumbs.LoadThumbnailAsync(primary.LocalBitmapPath, 320);
        var draft = new QuickImportDraft(
            primary,
            assetIds,
            primary.NominalDiameterMm,
            unitMode,
            thumb,
            preferredFillStrategy ?? Config.FillStrategy,
            primary.DesiredCount,
            Config.HorizontalGapMm,
            Config.VerticalGapMm);
        await QuickImportDialogRequested.Invoke(draft);
    }

    private static IReadOnlyList<SplitEyeGroupResult> SortSplitItemsReadingOrder(IReadOnlyList<SplitEyeGroupResult> items)
    {
        if (items.Count <= 1 || items.Any(i => i.BoundsHeightPx <= 0f)) return items;
        var avgH = Math.Max(1f, items.Average(i => i.BoundsHeightPx));
        var rowTol = avgH * 0.55f;
        var byY = items.OrderBy(i => i.CenterY).ToList();
        var rows = new List<List<SplitEyeGroupResult>>();
        foreach (var item in byY)
        {
            var last = rows.LastOrDefault();
            if (last == null) rows.Add([item]);
            else
            {
                var meanY = last.Average(x => x.CenterY);
                if (MathF.Abs(item.CenterY - meanY) <= rowTol) last.Add(item);
                else rows.Add([item]);
            }
        }
        var ordered = new List<SplitEyeGroupResult>(items.Count);
        foreach (var r in rows)
        {
            r.Sort((a, b) => a.CenterX.CompareTo(b.CenterX));
            ordered.AddRange(r);
        }
        return ordered;
    }

    private async Task<string?> RenderSplitMontagePreviewPathAsync(IReadOnlyList<SKBitmap> items, EyeAutoSplitPlan plan)
    {
        if (items.Count == 0) return null;
        if (items.Count == 1) return await _thumbs.SaveTempPreviewAsync(items[0], "split_montage", 1400);

        using var canvasBmp = await Task.Run(() =>
        {
            var cols = items.Count <= 4 ? 2 : 3;
            var rows = (int)Math.Ceiling((double)items.Count / cols);
            const int cell = 240, gap = 12, pad = 16;
            var w = pad * 2 + cols * cell + (cols - 1) * gap;
            var h = pad * 2 + rows * cell + (rows - 1) * gap;
            var bmpOut = SkiaBitmapCodec.CreateBlankBitmap(w, h);
            using (var c = new SKCanvas(bmpOut))
            {
                c.Clear(new SKColor(28, 32, 40));
                using var cellBg = new SKPaint { IsAntialias = true, Color = new SKColor(42, 48, 60) };
                using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f };
                using var badgePaint = new SKPaint { IsAntialias = true };
                using var font = SkiaBitmapCodec.MakeFont(13f, bold: true);
                using var txt = new SKPaint { IsAntialias = true, Color = SKColors.White };
                var recSet = plan.RecommendedIndices.ToHashSet();

                for (var i = 0; i < items.Count; i++)
                {
                    var bmp = items[i];
                    var col = i % cols;
                    var row = i / cols;
                    var x0 = pad + col * (cell + gap);
                    var y0 = pad + row * (cell + gap);
                    var r = new SKRect(x0, y0, x0 + cell, y0 + cell);
                    c.DrawRoundRect(r, 10f, 10f, cellBg);

                    var scale = Math.Min((cell - 22f) / Math.Max(1, bmp.Width), (cell - 22f) / Math.Max(1, bmp.Height));
                    var dw = bmp.Width * scale;
                    var dh = bmp.Height * scale;
                    var dst = new SKRect(x0 + (cell - dw) * 0.5f, y0 + (cell - dh) * 0.5f, x0 + (cell + dw) * 0.5f, y0 + (cell + dh) * 0.5f);
                    using (var img = SKImage.FromBitmap(bmp))
                        c.DrawImage(img, new SKRect(0, 0, bmp.Width, bmp.Height), dst,
                            SkiaBitmapCodec.GetSamplingOptions(bmp.Width, bmp.Height, dw, dh));

                    var badgeColor = recSet.Contains(i) ? new SKColor(16, 185, 129) : new SKColor(148, 163, 184);
                    border.Color = badgeColor;
                    badgePaint.Color = badgeColor;
                    c.DrawRoundRect(r, 10f, 10f, border);
                    c.DrawRoundRect(new SKRect(x0 + 5, y0 + 5, x0 + 34, y0 + 25), 5f, 5f, badgePaint);
                    c.DrawText($"#{i + 1}", x0 + 19.5f, y0 + 19.5f, SKTextAlign.Center, font, txt);
                }
            }
            return bmpOut;
        });
        return await _thumbs.SaveTempPreviewAsync(canvasBmp, "split_montage", 1400);
    }

    private async Task<string?> RenderAnnotatedSplitPreviewPathAsync(SKBitmap src, EyeAutoSplitPlan plan)
    {
        using var canvasBmp = await Task.Run(() =>
        {
            var isDenseMegaSheet = plan.Regions.Count > 24;
            const float maxDim = 1600f;
            var scale = Math.Min(1f, maxDim / Math.Max(1, Math.Max(src.Width, src.Height)));
            int w = Math.Max(1, (int)(src.Width * scale)), h = Math.Max(1, (int)(src.Height * scale));
            var bmpOut = SkiaBitmapCodec.CreateBlankBitmap(w, h);
            using (var canvas = new SKCanvas(bmpOut))
            {
                canvas.Clear(new SKColor(28, 32, 40));
                using (var img = SKImage.FromBitmap(src))
                    canvas.DrawImage(img, new SKRect(0, 0, src.Width, src.Height), new SKRect(0, 0, w, h),
                        SkiaBitmapCodec.GetSamplingOptions(src.Width, src.Height, w, h));

                var recSet = plan.RecommendedIndices.ToHashSet();
                using var boxPaint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = isDenseMegaSheet ? 1.5f : 2.5f, IsAntialias = true };
                using var pairPaint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2f, Color = new SKColor(16, 185, 129), IsAntialias = true };
                using var badgePaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
                using var font = SkiaBitmapCodec.MakeFont(13f, bold: true);
                using var txtPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

                foreach (var reg in plan.Regions)
                {
                    var isRec = recSet.Contains(reg.Index);
                    var color = isDenseMegaSheet
                        ? new SKColor(56, 189, 248, 85)
                        : (isRec ? new SKColor(16, 185, 129) : new SKColor(148, 163, 184));
                    boxPaint.Color = color;
                    badgePaint.Color = color;
                    var rect = new SKRect(reg.CropLeft * scale, reg.CropTop * scale,
                        (reg.CropLeft + reg.EffectiveCropWidth) * scale, (reg.CropTop + reg.EffectiveCropHeight) * scale);
                    canvas.DrawRect(rect, boxPaint);
                    if (!isDenseMegaSheet && rect.Width >= 36f)
                    {
                        canvas.DrawRoundRect(new SKRect(rect.Left, rect.Top, rect.Left + 28, rect.Top + 20), 4, 4, badgePaint);
                        canvas.DrawText($"#{reg.Index + 1}", rect.Left + 14, rect.Top + 14.5f, SKTextAlign.Center, font, txtPaint);
                    }
                }

                if (isDenseMegaSheet && plan.PairGroups.Count > 0)
                {
                    foreach (var (lIdx, rIdx) in plan.PairGroups)
                    {
                        if (lIdx < 0 || lIdx >= plan.Regions.Count || rIdx < 0 || rIdx >= plan.Regions.Count) continue;
                        var rl = plan.Regions[lIdx];
                        var rr = plan.Regions[rIdx];
                        var px0 = Math.Min(rl.CropLeft, rr.CropLeft) * scale;
                        var py0 = Math.Min(rl.CropTop, rr.CropTop) * scale;
                        var px1 = Math.Max(rl.CropLeft + rl.EffectiveCropWidth, rr.CropLeft + rr.EffectiveCropWidth) * scale;
                        var py1 = Math.Max(rl.CropTop + rl.EffectiveCropHeight, rr.CropTop + rr.EffectiveCropHeight) * scale;
                        canvas.DrawRoundRect(new SKRect(px0, py0, px1, py1), 3f, 3f, pairPaint);
                    }
                }
            }
            return bmpOut;
        });
        return await _thumbs.SaveTempPreviewAsync(canvasBmp, "split_annot", 1600);
    }

    private static void DeleteUnusedSplitFiles(PendingMultiEyeSplit pending, HashSet<int> usedIndices, bool deleteUnsplit = true)
    {
        if (deleteUnsplit) TryDeleteFile(pending.UnsplitFullFile);
        foreach (var cand in pending.Candidates)
        {
            if (!usedIndices.Contains(cand.Index))
                TryDeleteFile(cand.CropFilePath);
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void RenderSampleIrisPng(string path, SKColor deepRing, SKColor brightGlow)
    {
        const int size = 512;
        using var bmp = SkiaBitmapCodec.CreateBlankBitmap(size, size);
        using var canvas = new SKCanvas(bmp);
        float c = size * 0.5f, r = size * 0.44f;

        using (var bg = SKShader.CreateRadialGradient(new SKPoint(c, c), r, [new SKColor(250, 252, 255), new SKColor(225, 232, 244)], SKShaderTileMode.Clamp))
        using (var p = new SKPaint { Shader = bg, IsAntialias = true })
            canvas.DrawCircle(c, c, r, p);

        using (var iris = SKShader.CreateRadialGradient(new SKPoint(c, c + r * 0.08f), r * 0.62f, [brightGlow, deepRing, new SKColor(18, 28, 48)], [0.22f, 0.72f, 1.0f], SKShaderTileMode.Clamp))
        using (var p = new SKPaint { Shader = iris, IsAntialias = true })
            canvas.DrawCircle(c, c, r * 0.60f, p);

        using (var fiberPaint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = new SKColor(255, 255, 255, 65), IsAntialias = true })
        {
            for (var i = 0; i < 48; i++)
            {
                var ang = i * (MathF.PI * 2f / 48f);
                canvas.DrawLine(
                    c + MathF.Cos(ang) * r * 0.24f, c + MathF.Sin(ang) * r * 0.24f,
                    c + MathF.Cos(ang) * r * 0.55f, c + MathF.Sin(ang) * r * 0.55f,
                    fiberPaint);
            }
        }

        using (var pupil = new SKPaint { Color = new SKColor(12, 14, 22), IsAntialias = true })
            canvas.DrawCircle(c, c, r * 0.22f, pupil);

        using (var hl = new SKPaint { Color = new SKColor(255, 255, 255, 230), IsAntialias = true })
        {
            canvas.DrawCircle(c - r * 0.19f, c - r * 0.20f, r * 0.09f, hl);
            hl.Color = new SKColor(255, 255, 255, 140);
            canvas.DrawCircle(c + r * 0.16f, c + r * 0.17f, r * 0.045f, hl);
        }

        SkiaBitmapCodec.SaveBitmapAsPng(bmp, path);
    }
}
