using System.Collections.Generic;
using LumiIris.Core.Models;

namespace LumiIris.Desktop.WebHost;

public sealed record OptionDto<T>(T Value, string Label, string? Subtitle = null);

public sealed record PresetSizeDto(float DiameterMm, float? BaseDiameterMm, string Label, string ScaleHint);

public sealed record StudioCatalogDto(
    IReadOnlyList<OptionDto<string>> PaperPresets,
    IReadOnlyList<OptionDto<UnitType>> DisplayUnits,
    IReadOnlyList<OptionDto<OutputColorMode>> ColorModes,
    IReadOnlyList<OptionDto<ArrangementMode>> ArrangementModes,
    IReadOnlyList<OptionDto<LayoutUnitMode>> UnitModes,
    IReadOnlyList<OptionDto<FillStrategy>> FillStrategies,
    IReadOnlyList<OptionDto<MultiColorOrderMode>> MultiColorOrderModes,
    IReadOnlyList<OptionDto<CutLineStyle>> CutLineStyles,
    IReadOnlyList<OptionDto<int>> DpiOptions,
    IReadOnlyList<OptionDto<ShowcaseTemplateStyle>> ShowcaseTemplates,
    IReadOnlyList<OptionDto<WatermarkPosition>> WatermarkPositions,
    IReadOnlyList<OptionDto<ThemeColorMode>> ThemeModes,
    IReadOnlyList<OptionDto<DesktopUiThemeStyle>> UiStyles,
    IReadOnlyList<OptionDto<DesktopLayoutDensity>> Densities,
    IReadOnlyList<PresetSizeDto> EyeSizePresets,
    IReadOnlyList<OptionDto<string>> HighlightOverlays
);

public sealed record AssetItemDto(
    string Id,
    string Name,
    string Code,
    float NominalDiameterMm,
    float PrintedSizeMm,
    float TargetWidthMm,
    float TargetHeightMm,
    float IrisRatio,
    float RotationDeg,
    bool MirrorHorizontal,
    int DesiredCount,
    bool HasPairedRight,
    string SizeSummary,
    string SourceBadge,
    bool IsSelected,
    string? ThumbUrl,
    string LeftRenderUrl,
    string? RightRenderUrl,
    float OriginalPhysicalHeightMm = 14f,
    float SourceDpi = 300f,
    string? ImportGroupId = null,
    string? ImportGroupName = null,
    bool Enabled = true,
    bool? EyeBaseEnabledOverride = null,
    float? EyeBaseDiameterMmOverride = null,
    bool EffectiveEyeBaseActive = false,
    float EffectiveEyeBaseDiameterMm = 14f,
    int LayoutWeightDelta = 0,
    double EffectiveLayoutWeight = 1.0,
    int PlacedUnitCount = 0,
    string? ColorFamilyId = null,
    string? ColorFamilyName = null,
    string? ColorFamilyHex = null,
    int ColorFamilyMemberCount = 0
);

public sealed record AssetGroupDto(
    string Id,
    string Name,
    int AssetCount,
    float MinDiameterMm,
    float MaxDiameterMm,
    float DisplayDiameterMm,
    string DiameterSummary,
    int MinDesiredCount,
    int MaxDesiredCount,
    int DisplayDesiredCount,
    string CountSummary,
    IReadOnlyList<AssetItemDto> Assets,
    bool Enabled = true,
    int EnabledCount = 0,
    bool HasEyeBaseOverride = false,
    bool EffectiveEyeBaseActive = false,
    float DisplayEyeBaseDiameterMm = 14f,
    string EyeBaseSummary = ""
);

public sealed record PresetItemDto(
    string Id,
    string Name,
    string Description,
    string? ExportTag = null,
    string? ExportNameTemplate = null,
    string? ExportDirectoryOverride = null
);

public sealed record EyeLibraryEntryDto(
    string Id,
    string Name,
    string Code,
    string GroupName,
    float NominalDiameterMm,
    bool HasPairedRight,
    float SourceDpi,
    float OriginalPhysicalHeightMm,
    string? ThumbUrl,
    string? RightThumbUrl,
    long CreatedAtEpochMs,
    long UpdatedAtEpochMs,
    float? EyeBaseDiameterMmOverride = null
);

public sealed record QuickBatchJobDto(
    string Id,
    IReadOnlyList<float> SizesMm,
    string SplitDirectionOverride,
    bool Enabled,
    string? CustomTagOverride = null,
    IReadOnlyList<int>? SizeWeightDeltas = null,
    IReadOnlyDictionary<string, int>? AssetWeightDeltaOverrides = null
);

public sealed record QuickBatchPresetDto(
    string Id,
    string Name,
    string Format,
    IReadOnlyList<QuickBatchJobDto> Jobs
);

public sealed record QuickBatchStateDto(
    string Format,
    IReadOnlyList<QuickBatchJobDto> Jobs,
    IReadOnlyList<QuickBatchPresetDto> Presets,
    bool IsExporting,
    int ProgressCurrent,
    int ProgressTotal,
    string ProgressLabel,
    IReadOnlyList<string> LastExportedPaths
);

public sealed record WorkspaceStateDto(
    string CurrentProjectId,
    string ProjectName,
    LayoutConfig Config,
    LayoutPage? CurrentPage,
    int CurrentPageIndex,
    int PageCount,
    bool HasAssets,
    bool HasMultiplePages,
    bool CanUndo,
    bool CanRedo,
    string? SelectedAssetId,
    string? SelectedPlacedInstanceId,
    bool ShowSnapGrid,
    int ZoomPercent,
    bool IsBusy,
    string StatusMessage,
    string? LastPresetName,
    int InspectorTabIndex,
    int BatchAllAssetsCount,
    string AllAssetsCountSummary,
    string CurrentPageLabel,
    string CurrentPlanSummary,
    string OpticalPreviewText,
    bool IsPaperTransparent,
    bool IsPaperWhite,
    bool IsPaperCustomColor,
    string PaperBackgroundHex,
    string PaperBackgroundStatusText,
    string PaperBackgroundBadgeHint,
    string ExportPrintPngButtonText,
    string ExportPrintPngTooltip,
    bool IsCustomPaper,
    bool IsMixedBatchMode,
    IReadOnlyList<AssetItemDto> Assets,
    IReadOnlyList<PresetItemDto> SavedPresets,
    bool ImportOriginalSize = false,
    string ExportPrintPsdButtonText = "导出透明 PSD",
    string ExportPrintPsdTooltip = "",
    IReadOnlyList<AssetGroupDto>? AssetGroups = null,
    IReadOnlyList<EyeLibraryEntryDto>? LibraryEntries = null,
    bool HasCustomWeights = false,
    bool HasColorFamilies = false,
    string ExportDirectoryPath = "",
    bool IsCustomExportDirectory = false,
    string ExportNameTemplate = "{group}-{size}-{tag}",
    string ExportBaseNameOverride = "",
    string ExportTag = "",
    string ExportFileNamePreview = "LumiIris",
    int ExportToastSeq = 0,
    string ExportToastMessage = "",
    string? ExportToastFilePath = null,
    QuickBatchStateDto? QuickBatch = null
);

public sealed record ShowcaseStateDto(
    ShowcaseConfig Config,
    string PlanSummary,
    int WidthPx,
    int HeightPx,
    int Columns,
    int CardCount,
    string BackgroundColorHex,
    string CardColorHex,
    string PreviewUrl
);

public sealed record ProjectSummaryDto(string Id, string Name, string Subtitle, int AssetCount);

public sealed record SettingsStateDto(
    int CurrentVersionCode,
    string CurrentVersionName,
    string CurrentPlatformLabel,
    string IsolatedUpdateRepoHint,
    string ExportDirectoryPath,
    string ShortcutStatusText,
    bool CanInstallToLocalPrograms,
    bool IsWindowsPlatform,
    bool AutoCheckUpdateOnLaunch,
    bool DeveloperModeEnabled,
    string ServerBaseUrl,
    string FallbackDownloadUrl,
    string ServerStatusText,
    bool IsCheckingUpdate,
    bool IsDownloadingUpdate,
    int DownloadProgressPercent,
    string UpdateStatusText,
    AppVersionInfo? AvailableUpdate,
    bool ForceUpdateRequired,
    bool ShowFallbackLinkPrompt,
    IReadOnlyList<ProjectSummaryDto> SavedProjects,
    IReadOnlyList<InAppNotice> Notices,
    IReadOnlyList<RemoteResourcePack> RemotePacks,
    bool IsCustomExportDirectory = false,
    bool DirectSaveExportWithoutPrompt = true,
    bool AutoOpenFolderAfterExport = false
);

public sealed record PsdColorVariantCandidateDto(
    string LayerId,
    string Name,
    string SwatchHex,
    bool IsSelected,
    string? ThumbUrl
);

public sealed record PsdLayerNodeDto(
    string Id,
    string Name,
    bool IsGroup,
    int Depth,
    int IndentPx,
    string KindBadge,
    bool Visible,
    bool IsSelectedForSplit,
    double Opacity
);

public sealed record PsdImportSessionDto(
    string SourceFileName,
    string HeaderSummary,
    int SelectedModeIndex,
    bool IncludeBackground,
    MultiColorOrderMode OrderMode,
    bool IsGridVariantView,
    bool HasColorVariants,
    bool HasTopLevelSplitItems,
    string ColorModeTabTitle,
    string SplitModeTabTitle,
    string VariantSelectionStatus,
    int SelectedVariantCount,
    int SelectedSplitCount,
    string? CompositePreviewUrl,
    IReadOnlyList<PsdColorVariantCandidateDto> VariantCandidates,
    IReadOnlyList<PsdLayerNodeDto> LayerNodes,
    IReadOnlyList<PsdLayerNodeDto> TopLevelSplitItems,
    bool UseOriginalSize = false,
    string DpiSummary = ""
);

public sealed record SplitCandidateDto(
    int Index,
    string Title,
    string Subtitle,
    bool IsRecommended,
    bool IsPairRepresentative,
    bool IsSelected,
    string? ThumbUrl
);

public sealed record SplitPairCandidateDto(
    int PairIndex,
    int LeftIndex,
    int RightIndex,
    string Title,
    string Subtitle,
    bool IsRecommended,
    bool IsSelected,
    string? LeftThumbUrl,
    string? RightThumbUrl,
    int ColorFamilyIndex = 0,
    string? ColorFamilyLabel = null,
    string? SwatchHex = null
);

public sealed record MultiEyeSplitDto(
    string SourceFileName,
    string SummaryTitle,
    string StepSubtitle,
    string? PreviewImageUrl,
    bool IsSingleModeExpanded,
    bool AutoStripWhiteBackground,
    bool CanImportUnsplit,
    bool HasPairGroups,
    bool IsColorVariantBatch,
    int ColorVariantCount,
    int SelectedCount,
    int SelectedPairCount,
    bool CanConfirmPairs,
    bool CanConfirmSingles,
    bool CanManualPairFromSingles,
    int ManualPairCount,
    string PrimaryPairConfirmText,
    string PrimarySingleConfirmText,
    string ManualPairConfirmText,
    IReadOnlyList<SplitCandidateDto> Candidates,
    IReadOnlyList<SplitPairCandidateDto> PairCandidates,
    bool UseOriginalSize = false,
    string DpiSummary = ""
);

public sealed record QuickImportDraftDto(
    string HeaderText,
    string AssetName,
    string? PreviewImageUrl,
    double DiameterMm,
    double IrisRatio,
    FillStrategy FillStrategy,
    int DesiredCount,
    double HorizontalGapMm,
    double VerticalGapMm,
    LayoutUnitMode UnitMode,
    float VerticalContentRatio,
    float TargetWidthMm,
    float TargetHeightMm,
    bool UseOriginalSize = false,
    string NativeSizeSummary = ""
);

public sealed record BatchResizeDto(
    double InitialDiameterMm,
    int AssetCount
);

public sealed record AssetEditDto(
    string AssetId,
    string Name,
    string Code,
    bool CircularCrop,
    bool RemoveBgEnabled,
    float BgThreshold,
    float BgFeather,
    float HueShiftDeg,
    float Saturation,
    float Brightness,
    float Contrast,
    string OverlayId,
    float OverlayOpacity
);

public sealed record ExportCompleteDto(
    string Title,
    string FilePath,
    string MimeType,
    string SuggestedBaseName = "",
    string Extension = ".png",
    string TargetExportDirectory = ""
);

public sealed record ModalsStateDto(
    PsdImportSessionDto? PsdImport,
    MultiEyeSplitDto? MultiEyeSplit,
    QuickImportDraftDto? QuickImport,
    BatchResizeDto? BatchResize,
    AssetEditDto? AssetEdit,
    ExportCompleteDto? ExportComplete
);

public sealed record AppStateDto(
    int NavIndex,
    DesktopUiThemeStyle UiStyle,
    ThemeColorMode ColorMode,
    bool EffectiveDark,
    DesktopLayoutDensity LayoutDensity,
    bool IsMaximized,
    string CloudDriveTip,
    InAppNotice? ActiveBannerNotice,
    StudioCatalogDto Catalog,
    WorkspaceStateDto Workspace,
    ShowcaseStateDto Showcase,
    SettingsStateDto Settings,
    ModalsStateDto Modals,
    bool CustomPaletteEnabled,
    CustomThemePalette? ActiveCustomPalette,
    IReadOnlyList<CustomThemePalette> SavedCustomPalettes
);
