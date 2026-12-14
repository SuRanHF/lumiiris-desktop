using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Models;
using LumiIris.Desktop.Services;
using LumiIris.Desktop.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace LumiIris.Desktop.WebHost;

public sealed class WebBridgeController : IDisposable
{
    public const string AppOrigin = "https://app.lumiiris.local";

    private static readonly JsonSerializerOptions BridgeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MainViewModel _main;
    private readonly DesktopShellService _shell;
    private readonly SheetExporter _showcaseExporter = new();
    private readonly MediaTokenRegistry _mediaTokens = new();
    private readonly StudioCatalogDto _catalog = BuildCatalog();
    private readonly Func<bool> _isMaximizedProvider;
    private readonly Action<string>? _windowActionHandler;

    private CoreWebView2? _webView;
    private readonly object _pushLock = new();
    private System.Threading.Timer? _debounceTimer;
    private long _showcaseVersion = 1;
    private byte[]? _cachedShowcasePng;
    private long _cachedShowcaseKey = -1;
    private bool _disposed;

    // Active async modal continuations matching WorkspaceViewModel event delegates
    private PsdImportSession? _activePsdSession;
    private TaskCompletionSource<PsdImportChoice?>? _psdTcs;

    private PendingMultiEyeSplit? _activeSplitPending;
    private TaskCompletionSource<MultiEyeSplitChoice?>? _splitTcs;

    private QuickImportDraft? _activeQuickDraft;
    private TaskCompletionSource<bool>? _quickImportTcs;

    private BatchResizeDto? _activeBatchResize;
    private TaskCompletionSource<double?>? _batchResizeTcs;

    private AssetEditDto? _activeAssetEdit;
    private TaskCompletionSource<bool>? _assetEditTcs;

    private ExportCompleteDto? _activeExportComplete;
    private ExportResultFeedback? _activeExportFeedback;
    private TaskCompletionSource<bool>? _exportTcs;

    public WebBridgeController(
        MainViewModel main,
        DesktopShellService shell,
        Func<bool> isMaximizedProvider,
        Action<string>? windowActionHandler = null)
    {
        _main = main;
        _shell = shell;
        _isMaximizedProvider = isMaximizedProvider;
        _windowActionHandler = windowActionHandler;

        WireViewModelEvents();
        WireModalDelegates();
    }

    public void AttachWebView(CoreWebView2 webView)
    {
        _webView = webView;
        _webView.AddWebResourceRequestedFilter($"{AppOrigin}/*", CoreWebView2WebResourceContext.All);
        _webView.WebResourceRequested += OnWebResourceRequested;
        _webView.WebMessageReceived += OnWebMessageReceived;
        SchedulePushState(immediate: true);
    }

    public void NotifyWindowStateChanged() => SchedulePushState(immediate: true);

    private void WireViewModelEvents()
    {
        _main.PropertyChanged += OnAnyVmPropertyChanged;
        _main.Workspace.PropertyChanged += OnAnyVmPropertyChanged;
        _main.Workspace.StateChanged += () =>
        {
            Interlocked.Increment(ref _showcaseVersion);
            SchedulePushState();
        };
        _main.Workspace.Assets.CollectionChanged += OnCollectionChanged;
        _main.Workspace.SavedPresets.CollectionChanged += OnCollectionChanged;
        _main.Showcase.PropertyChanged += OnShowcaseVmPropertyChanged;
        _main.Settings.PropertyChanged += OnAnyVmPropertyChanged;
        _main.Settings.SavedProjects.CollectionChanged += OnCollectionChanged;
        _main.Settings.Notices.CollectionChanged += OnCollectionChanged;
        _main.Settings.RemotePacks.CollectionChanged += OnCollectionChanged;
    }

    private void OnAnyVmPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void OnShowcaseVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Interlocked.Increment(ref _showcaseVersion);
        SchedulePushState();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Interlocked.Increment(ref _showcaseVersion);
        SchedulePushState();
    }

    private void WireModalDelegates()
    {
        _main.Workspace.PsdDialogRequested += session =>
        {
            CancelPsdModal();
            var tcs = new TaskCompletionSource<PsdImportChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activePsdSession = session;
            _psdTcs = tcs;
            foreach (var v in session.VariantCandidates) v.PropertyChanged += OnModalVmChanged;
            foreach (var n in session.LayerNodes) n.PropertyChanged += OnModalVmChanged;
            foreach (var s in session.TopLevelSplitItems) s.PropertyChanged += OnModalVmChanged;
            session.PropertyChanged += OnModalVmChanged;
            SchedulePushState(immediate: true);
            return tcs.Task;
        };

        _main.Workspace.MultiEyeSplitDialogRequested += pending =>
        {
            CancelSplitModal();
            var tcs = new TaskCompletionSource<MultiEyeSplitChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeSplitPending = pending;
            _splitTcs = tcs;
            foreach (var c in pending.Candidates) c.PropertyChanged += OnModalVmChanged;
            foreach (var p in pending.PairCandidates) p.PropertyChanged += OnModalVmChanged;
            pending.PropertyChanged += OnModalVmChanged;
            SchedulePushState(immediate: true);
            return tcs.Task;
        };

        _main.Workspace.QuickImportDialogRequested += async draft =>
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeQuickDraft = draft;
            _quickImportTcs = tcs;
            SchedulePushState(immediate: true);
            var confirmed = await tcs.Task;
            if (confirmed)
                await _main.Workspace.ConfirmQuickImportAsync(draft);
        };

        _main.Workspace.BatchResizeDialogRequested += async () =>
        {
            var initial = _main.Workspace.SelectedAsset?.NominalDiameterMm ?? 14.0;
            var tcs = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeBatchResize = new BatchResizeDto(Math.Clamp(initial, 3, 100), _main.Workspace.Assets.Count);
            _batchResizeTcs = tcs;
            SchedulePushState(immediate: true);
            var chosen = await tcs.Task;
            if (chosen is { } mm)
                await _main.Workspace.ApplyBatchResizeAsync(mm);
        };

        _main.Workspace.AssetEditDialogRequested += async asset =>
        {
            var wb = asset.EffectiveWhiteBgRemoval;
            var adj = asset.EffectiveColorAdjustment;
            var ov = asset.EffectiveOverlay;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeAssetEdit = new AssetEditDto(
                asset.Id,
                asset.Name,
                asset.Code,
                asset.CircularCrop,
                wb.Enabled,
                wb.Threshold,
                wb.Feather,
                adj.HueShiftDeg,
                adj.Saturation,
                adj.Brightness,
                adj.Contrast,
                ov.OverlayId ?? "",
                ov.Opacity);
            _assetEditTcs = tcs;
            SchedulePushState(immediate: true);
            await tcs.Task;
        };

        _main.Workspace.ExportDialogRequested += async feedback =>
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeExportFeedback = feedback;
            var suggestedBase = Path.GetFileNameWithoutExtension(feedback.FilePath);
            var ext = Path.GetExtension(feedback.FilePath);
            if (string.IsNullOrEmpty(ext)) ext = ".png";
            _activeExportComplete = new ExportCompleteDto(
                feedback.Title,
                feedback.FilePath,
                feedback.MimeType,
                suggestedBase,
                ext,
                _main.Workspace.ExportDirectoryPath);
            _exportTcs = tcs;
            SchedulePushState(immediate: true);
            await tcs.Task;
        };
    }

    private void OnModalVmChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void CancelPsdModal()
    {
        if (_activePsdSession != null)
        {
            _activePsdSession.PropertyChanged -= OnModalVmChanged;
            foreach (var v in _activePsdSession.VariantCandidates) v.PropertyChanged -= OnModalVmChanged;
            foreach (var n in _activePsdSession.LayerNodes) n.PropertyChanged -= OnModalVmChanged;
            foreach (var s in _activePsdSession.TopLevelSplitItems) s.PropertyChanged -= OnModalVmChanged;
        }
        _activePsdSession = null;
        _psdTcs?.TrySetResult(null);
        _psdTcs = null;
    }

    private void CancelSplitModal()
    {
        if (_activeSplitPending != null)
        {
            _activeSplitPending.PropertyChanged -= OnModalVmChanged;
            foreach (var c in _activeSplitPending.Candidates) c.PropertyChanged -= OnModalVmChanged;
            foreach (var p in _activeSplitPending.PairCandidates) p.PropertyChanged -= OnModalVmChanged;
        }
        _activeSplitPending = null;
        _splitTcs?.TrySetResult(null);
        _splitTcs = null;
    }

    public void SchedulePushState(bool immediate = false)
    {
        if (_disposed || _webView == null) return;
        lock (_pushLock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = new System.Threading.Timer(
                _ => UiDispatch.Post(PushStateNow),
                null,
                immediate ? 0 : 18,
                Timeout.Infinite);
        }
    }

    private void PushStateNow()
    {
        if (_disposed || _webView == null) return;
        try
        {
            var dto = BuildStateSnapshot();
            var json = JsonSerializer.Serialize(dto, BridgeJsonOptions);
            _webView.PostWebMessageAsJson(json);
        }
        catch
        {
        }
    }

    public AppStateDto BuildStateSnapshot()
    {
        var ws = _main.Workspace;
        var sc = _main.Showcase;
        var st = _main.Settings;
        var cfg = ws.Config;
        var pages = ws.Plan.EffectivePages;
        var currentPage = ws.CurrentPage;
        var showVer = Interlocked.Read(ref _showcaseVersion);

        var eyeBase = cfg.EffectiveEyeBase;
        var placedCountsByAsset = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pg in pages)
        {
            foreach (var it in pg.Items)
            {
                if (it.Deleted || it.IsRightEyeInPair) continue;
                placedCountsByAsset.TryGetValue(it.AssetId, out var prevCount);
                placedCountsByAsset[it.AssetId] = prevCount + 1;
            }
        }

        var colorFamilyMemberCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var vm in ws.Assets)
        {
            var fid = vm.Asset.ColorFamilyId;
            if (string.IsNullOrWhiteSpace(fid)) continue;
            colorFamilyMemberCounts.TryGetValue(fid!, out var prev);
            colorFamilyMemberCounts[fid!] = prev + 1;
        }

        var assetsDto = ws.Assets.Select(vm =>
        {
            var a = vm.Asset;
            var hash = ComputeRenderHash(a, cfg.ColorMode);
            placedCountsByAsset.TryGetValue(a.Id, out var placedCount);
            var famMembers = !string.IsNullOrWhiteSpace(a.ColorFamilyId) &&
                             colorFamilyMemberCounts.TryGetValue(a.ColorFamilyId!, out var fc)
                ? fc
                : 0;
            return new AssetItemDto(
                a.Id,
                a.Name,
                a.Code,
                a.NominalDiameterMm,
                vm.PrintedSizeMm,
                a.TargetWidthMm,
                a.TargetHeightMm,
                a.IrisRatio,
                a.RotationDeg,
                a.MirrorHorizontal,
                a.DesiredCount,
                vm.HasPairedRight,
                vm.SizeSummary,
                vm.SourceBadge,
                vm.IsSelected,
                _mediaTokens.RegisterUrl(vm.ThumbnailPath),
                $"/api/eye-render?assetId={Uri.EscapeDataString(a.Id)}&side=left&mode={cfg.ColorMode}&v={hash}",
                vm.HasPairedRight
                    ? $"/api/eye-render?assetId={Uri.EscapeDataString(a.Id)}&side=right&mode={cfg.ColorMode}&v={hash}"
                    : null,
                a.OriginalPhysicalHeightMm,
                a.SourceDpi > 1f ? a.SourceDpi : 300f,
                a.EffectiveImportGroupId,
                a.EffectiveImportGroupName,
                a.Enabled,
                a.EyeBaseEnabledOverride,
                a.EyeBaseDiameterMmOverride,
                a.IsEyeBaseActive(eyeBase),
                a.EffectiveEyeBaseDiameterMm(eyeBase),
                a.ClampedLayoutWeightDelta,
                Math.Round(a.EffectiveLayoutWeight, 2),
                placedCount,
                a.ColorFamilyId,
                a.ColorFamilyName,
                a.ColorFamilyHex,
                famMembers);
        }).ToList();

        var libraryDtos = ws.LibraryEntries
            .Select(e => new EyeLibraryEntryDto(
                e.Id,
                e.Name,
                e.Code,
                e.EffectiveGroupName,
                e.NominalDiameterMm,
                e.IsPairedAsset,
                e.SourceDpi > 1f ? e.SourceDpi : 300f,
                e.OriginalPhysicalHeightMm,
                _mediaTokens.RegisterUrl(e.LocalBitmapPath),
                !string.IsNullOrWhiteSpace(e.PairedRightBitmapPath)
                    ? _mediaTokens.RegisterUrl(e.PairedRightBitmapPath)
                    : null,
                e.CreatedAtEpochMs,
                e.UpdatedAtEpochMs,
                e.EyeBaseDiameterMmOverride))
            .ToList();

        var assetGroupsDto = new List<AssetGroupDto>();
        foreach (var grp in assetsDto.GroupBy(x => x.ImportGroupId ?? "igrp_default"))
        {
            var items = grp.ToList();
            if (items.Count == 0) continue;
            var minD = items.Min(x => x.NominalDiameterMm);
            var maxD = items.Max(x => x.NominalDiameterMm);
            var dispD = (float)Math.Round(items[0].NominalDiameterMm, 1);
            var diamSummary = Math.Abs(maxD - minD) < 0.05f ? $"{minD:F1}mm" : $"{minD:F1}~{maxD:F1}mm";
            var minC = items.Min(x => x.DesiredCount);
            var maxC = items.Max(x => x.DesiredCount);
            var sumC = items.Sum(x => x.DesiredCount);
            var dispC = items[0].DesiredCount;
            var countSummary = minC == maxC ? $"每款 {minC} 组 · 共 {sumC} 组" : $"{minC}~{maxC} 组 · 共 {sumC} 组";
            var enabledCount = items.Count(x => x.Enabled);
            var hasEbOverride = items.Any(x => x.EyeBaseEnabledOverride.HasValue || x.EyeBaseDiameterMmOverride.HasValue);
            var grpEbActive = items.Any(x => x.EffectiveEyeBaseActive);
            var dispEbDiam = (float)Math.Round(items[0].EffectiveEyeBaseDiameterMm, 1);
            var minEb = items.Min(x => x.EffectiveEyeBaseDiameterMm);
            var maxEb = items.Max(x => x.EffectiveEyeBaseDiameterMm);
            var ebSummary = grpEbActive
                ? (Math.Abs(maxEb - minEb) < 0.05f ? $"底{minEb:F1}mm" : $"底{minEb:F1}~{maxEb:F1}mm")
                : "眼底已关";
            assetGroupsDto.Add(new AssetGroupDto(
                grp.Key,
                items[0].ImportGroupName ?? "默认素材组",
                items.Count,
                minD,
                maxD,
                dispD,
                diamSummary,
                minC,
                maxC,
                dispC,
                countSummary,
                items,
                enabledCount > 0,
                enabledCount,
                hasEbOverride,
                grpEbActive,
                dispEbDiam,
                ebSummary));
        }

        var presetsDto = ws.SavedPresets
            .Select(p => new PresetItemDto(
                p.Id,
                p.Name,
                p.Description,
                p.Template.ExportTag,
                p.Template.ExportNameTemplate,
                p.Template.ExportDirectoryOverride))
            .ToList();

        var quickBatchDto = new QuickBatchStateDto(
            ws.QuickBatchFormat.ToString(),
            ws.QuickBatchJobs.Select(j => new QuickBatchJobDto(
                j.Id,
                j.SizesMm,
                j.SplitDirectionOverride.ToString(),
                j.Enabled,
                j.CustomTagOverride,
                j.SizeWeightDeltas,
                j.AssetWeightDeltaOverrides)).ToList(),
            ws.QuickBatchPresets.Select(p => new QuickBatchPresetDto(
                p.Id,
                p.Name,
                p.Format.ToString(),
                p.EffectiveJobs.Select(j => new QuickBatchJobDto(
                    j.Id,
                    j.SizesMm,
                    j.SplitDirectionOverride.ToString(),
                    j.Enabled,
                    j.CustomTagOverride,
                    j.SizeWeightDeltas,
                    j.AssetWeightDeltaOverrides)).ToList())).ToList(),
            ws.IsQuickBatchExporting,
            ws.QuickBatchProgressCurrent,
            ws.QuickBatchProgressTotal,
            ws.QuickBatchProgressLabel,
            ws.LastQuickBatchExportedPaths);

        var wsDto = new WorkspaceStateDto(
            ws.ProjectId,
            ws.ProjectName,
            cfg,
            currentPage,
            Math.Clamp(ws.CurrentPageIndex, 0, Math.Max(0, pages.Count - 1)),
            pages.Count,
            ws.HasAssets,
            ws.HasMultiplePages,
            ws.CanUndo,
            ws.CanRedo,
            ws.SelectedAssetId,
            ws.SelectedPlacedInstanceId,
            ws.ShowSnapGrid,
            ws.ZoomPercent,
            ws.IsBusy,
            ws.StatusMessage,
            ws.LastPresetName,
            ws.InspectorTabIndex,
            ws.BatchAllAssetsCount,
            ws.AllAssetsCountSummary,
            ws.CurrentPageLabel,
            ws.CurrentPlanSummary,
            ws.OpticalPreviewText,
            ws.IsPaperTransparent,
            ws.IsPaperWhite,
            ws.IsPaperCustomColor,
            ws.PaperBackgroundHex,
            ws.PaperBackgroundStatusText,
            ws.PaperBackgroundBadgeHint,
            ws.ExportPrintPngButtonText,
            ws.ExportPrintPngTooltip,
            ws.IsCustomPaper,
            ws.IsMixedBatchMode,
            assetsDto,
            presetsDto,
            ws.ImportOriginalSize,
            ws.ExportPrintPsdButtonText,
            ws.ExportPrintPsdTooltip,
            assetGroupsDto,
            libraryDtos,
            ws.HasCustomWeights,
            ws.HasColorFamilies,
            ws.ExportDirectoryPath,
            ws.IsCustomExportDirectory,
            ws.ExportNameTemplate,
            ws.ExportBaseNameOverride,
            ws.ExportTag,
            ws.ExportFileNamePreview,
            ws.ExportToastSeq,
            ws.ExportToastMessage,
            ws.ExportToastFilePath,
            quickBatchDto);

        var sp = ws.ShowcasePlan;
        var scDto = new ShowcaseStateDto(
            cfg.EffectiveShowcaseConfig,
            sc.PlanSummary,
            sp.WidthPx,
            sp.HeightPx,
            sp.Columns,
            sp.Cards.Count,
            sc.BackgroundColorHex,
            sc.CardColorHex,
            $"/api/showcase-preview?v={showVer}");

        var stDto = new SettingsStateDto(
            st.CurrentVersionCode,
            st.CurrentVersionName,
            st.CurrentPlatformLabel,
            st.IsolatedUpdateRepoHint,
            st.ExportDirectoryPath,
            st.ShortcutStatusText,
            st.CanInstallToLocalPrograms,
            st.IsWindowsPlatform,
            st.AutoCheckUpdateOnLaunch,
            st.DeveloperModeEnabled,
            st.ServerBaseUrl,
            st.FallbackDownloadUrl,
            st.ServerStatusText,
            st.IsCheckingUpdate,
            st.IsDownloadingUpdate,
            st.DownloadProgressPercent,
            st.UpdateStatusText,
            st.AvailableUpdate,
            st.ForceUpdateRequired,
            st.ShowFallbackLinkPrompt,
            st.SavedProjects.Select(p => new ProjectSummaryDto(p.Id, p.Name, p.Subtitle, p.AssetCount)).ToList(),
            st.Notices.ToList(),
            st.RemotePacks.ToList(),
            st.IsCustomExportDirectory,
            st.DirectSaveExportWithoutPrompt,
            st.AutoOpenFolderAfterExport);

        var modalsDto = new ModalsStateDto(
            BuildPsdModalDto(),
            BuildSplitModalDto(),
            BuildQuickImportDto(),
            _activeBatchResize,
            _activeAssetEdit,
            _activeExportComplete);

        return new AppStateDto(
            _main.SelectedNavIndex,
            st.UiStyle,
            st.ColorMode,
            ResolveEffectiveDark(st.ColorMode),
            st.LayoutDensity,
            _isMaximizedProvider(),
            _main.CloudDriveTip,
            _main.ActiveBannerNotice,
            _catalog,
            wsDto,
            scDto,
            stDto,
            modalsDto,
            st.CustomPaletteEnabled,
            st.ActiveCustomPalette,
            st.SavedCustomPalettes);
    }

    private PsdImportSessionDto? BuildPsdModalDto()
    {
        var s = _activePsdSession;
        if (s == null) return null;
        return new PsdImportSessionDto(
            s.SourceFileName,
            s.HeaderSummary,
            s.SelectedModeIndex,
            s.IncludeBackground,
            s.OrderMode,
            s.IsGridVariantView,
            s.HasColorVariants,
            s.HasTopLevelSplitItems,
            s.ColorModeTabTitle,
            s.SplitModeTabTitle,
            s.VariantSelectionStatus,
            s.SelectedVariantCount,
            s.SelectedSplitCount,
            _mediaTokens.RegisterUrl(s.CompositePreviewPath),
            s.VariantCandidates.Select(v => new PsdColorVariantCandidateDto(
                v.LayerId, v.Name, v.SwatchHex, v.IsSelected, _mediaTokens.RegisterUrl(v.ThumbnailPath))).ToList(),
            s.LayerNodes.Select(n => new PsdLayerNodeDto(
                n.Id, n.Name, n.IsGroup, n.Depth, n.IndentPx, n.KindBadge, n.Visible, n.IsSelectedForSplit, n.Opacity)).ToList(),
            s.TopLevelSplitItems.Select(t => new PsdLayerNodeDto(
                t.Id, t.Name, t.IsGroup, t.Depth, t.IndentPx, t.KindBadge, t.Visible, t.IsSelectedForSplit, t.Opacity)).ToList(),
            s.UseOriginalSize,
            s.DpiSummary);
    }

    private MultiEyeSplitDto? BuildSplitModalDto()
    {
        var p = _activeSplitPending;
        if (p == null) return null;
        return new MultiEyeSplitDto(
            p.SourceFileName,
            p.Plan.SummaryTitle,
            p.StepSubtitle,
            _mediaTokens.RegisterUrl(p.PreviewImagePath),
            p.IsSingleModeExpanded,
            p.AutoStripWhiteBackground,
            p.CanImportUnsplit,
            p.HasPairGroups,
            p.IsColorVariantBatch,
            p.ColorVariantCount,
            p.SelectedCount,
            p.SelectedPairCount,
            p.CanConfirmPairs,
            p.CanConfirmSingles,
            p.CanManualPairFromSingles,
            p.ManualPairCount,
            p.PrimaryPairConfirmText,
            p.PrimarySingleConfirmText,
            p.ManualPairConfirmText,
            p.Candidates.Select(c => new SplitCandidateDto(
                c.Index, c.Title, c.Subtitle, c.IsRecommended, c.IsPairRepresentative, c.IsSelected, _mediaTokens.RegisterUrl(c.ThumbnailPath))).ToList(),
            p.PairCandidates.Select(pair => new SplitPairCandidateDto(
                pair.PairIndex, pair.LeftIndex, pair.RightIndex, pair.Title, pair.Subtitle, pair.IsRecommended, pair.IsSelected,
                _mediaTokens.RegisterUrl(pair.LeftThumbPath), _mediaTokens.RegisterUrl(pair.RightThumbPath),
                pair.ColorFamilyIndex, pair.ColorFamilyLabel, pair.SwatchHex)).ToList(),
            p.UseOriginalSize,
            p.DpiSummary);
    }

    private QuickImportDraftDto? BuildQuickImportDto()
    {
        var d = _activeQuickDraft;
        if (d == null) return null;
        var cal = EyeMetrics.ApplyCalibratedVerticalDiameter(d.PrimaryAsset, (float)Math.Clamp(d.DiameterMm, 1, 200));
        return new QuickImportDraftDto(
            d.HeaderText,
            d.PrimaryAsset.Name,
            _mediaTokens.RegisterUrl(d.PreviewImagePath),
            d.DiameterMm,
            d.IrisRatio,
            d.FillStrategy,
            d.DesiredCount,
            d.HorizontalGapMm,
            d.VerticalGapMm,
            d.UnitMode,
            d.PrimaryAsset.VerticalContentRatio,
            cal.TargetWidthMm,
            cal.TargetHeightMm,
            d.UseOriginalSize,
            d.NativeSizeSummary);
    }

    private static bool ResolveEffectiveDark(ThemeColorMode mode)
    {
        if (mode == ThemeColorMode.PRO_DARK) return true;
        if (mode == ThemeColorMode.LIGHT) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val == 0;
        }
        catch { }
        return false;
    }

    private static string ComputeRenderHash(EyeAsset asset, OutputColorMode mode)
    {
        var raw = $"{asset.LocalBitmapPath}|{asset.PairedRightBitmapPath}|{asset.EffectiveColorAdjustment}|{asset.EffectiveWhiteBgRemoval}|{asset.CircularCrop}|{asset.EffectiveOverlay}|{mode}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..10];
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_webView == null) return;
        try
        {
            var uri = new Uri(e.Request.Uri);
            if (!string.Equals($"{uri.Scheme}://{uri.Host}", AppOrigin, StringComparison.OrdinalIgnoreCase))
                return;

            var path = uri.AbsolutePath;
            var query = ParseQuery(uri.Query);

            if (path.Equals("/api/app-icon", StringComparison.OrdinalIgnoreCase))
            {
                var stream = EmbeddedStaticAssets.OpenStream("assets/app_icon.png");
                if (stream != null)
                {
                    e.Response = _webView.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: image/png\r\nCache-Control: max-age=3600");
                    return;
                }
            }

            if (path.Equals("/api/file", StringComparison.OrdinalIgnoreCase))
            {
                var token = query.Get("token") ?? "";
                if (_mediaTokens.TryResolvePath(token, out var diskPath))
                {
                    var bytes = File.ReadAllBytes(diskPath);
                    var ms = new MemoryStream(bytes);
                    e.Response = _webView.Environment.CreateWebResourceResponse(ms, 200, "OK", $"Content-Type: {EmbeddedStaticAssets.GetMimeType(diskPath)}\r\nCache-Control: no-cache");
                    return;
                }
                e.Response = _webView.Environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "");
                return;
            }

            if (path.Equals("/api/eye-render", StringComparison.OrdinalIgnoreCase))
            {
                var assetId = query.Get("assetId") ?? "";
                var right = string.Equals(query.Get("side"), "right", StringComparison.OrdinalIgnoreCase);
                var mode = Enum.TryParse<OutputColorMode>(query.Get("mode"), true, out var cm) ? cm : _main.Workspace.Config.ColorMode;
                if (_main.Workspace.AssetsById.TryGetValue(assetId, out var asset))
                {
                    var png = _main.Workspace.Thumbnails.GetOrRenderProcessedEyePng(asset, right, mode, 2048);
                    if (png != null)
                    {
                        e.Response = _webView.Environment.CreateWebResourceResponse(
                            new MemoryStream(png), 200, "OK", "Content-Type: image/png\r\nCache-Control: max-age=600");
                        return;
                    }
                }
                e.Response = _webView.Environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "");
                return;
            }

            if (path.Equals("/api/showcase-preview", StringComparison.OrdinalIgnoreCase))
            {
                var ver = Interlocked.Read(ref _showcaseVersion);
                byte[]? png;
                if (_cachedShowcaseKey == ver && _cachedShowcasePng != null)
                {
                    png = _cachedShowcasePng;
                }
                else
                {
                    using var bmp = _showcaseExporter.RenderShowcaseBitmap(
                        _main.Workspace.ShowcasePlan, _main.Workspace.AssetsById, _main.Workspace.Config,
                        targetMaxWidthPx: Math.Clamp(_main.Workspace.Config.EffectiveShowcaseConfig.ExportWidthPx, 2400, 3600));
                    png = SkiaBitmapCodec.EncodePngBytes(bmp);
                    _cachedShowcasePng = png;
                    _cachedShowcaseKey = ver;
                }
                e.Response = _webView.Environment.CreateWebResourceResponse(
                    new MemoryStream(png), 200, "OK", "Content-Type: image/png\r\nCache-Control: no-store");
                return;
            }

            if (path.Equals("/api/asset-edit-preview", StringComparison.OrdinalIgnoreCase))
            {
                var assetId = query.Get("assetId") ?? "";
                if (_main.Workspace.AssetsById.TryGetValue(assetId, out var orig))
                {
                    var draft = orig with
                    {
                        CircularCrop = ParseBool(query.Get("circularCrop"), orig.CircularCrop),
                        WhiteBgRemoval = new WhiteBgRemovalConfig(
                            ParseBool(query.Get("removeBg"), orig.EffectiveWhiteBgRemoval.Enabled),
                            ParseFloat(query.Get("threshold"), orig.EffectiveWhiteBgRemoval.Threshold),
                            ParseFloat(query.Get("feather"), orig.EffectiveWhiteBgRemoval.Feather)),
                        ColorAdjustment = new ColorAdjustment(
                            ParseFloat(query.Get("hue"), orig.EffectiveColorAdjustment.HueShiftDeg),
                            ParseFloat(query.Get("sat"), orig.EffectiveColorAdjustment.Saturation),
                            ParseFloat(query.Get("bri"), orig.EffectiveColorAdjustment.Brightness),
                            ParseFloat(query.Get("con"), orig.EffectiveColorAdjustment.Contrast)),
                        Overlay = new OverlayConfig(
                            string.IsNullOrEmpty(query.Get("overlayId")) ? null : query.Get("overlayId"),
                            ParseFloat(query.Get("overlayOpacity"), orig.EffectiveOverlay.Opacity))
                    };
                    var bytes = _main.Workspace.RenderAssetEditPreviewBytesAsync(draft).GetAwaiter().GetResult();
                    if (bytes != null)
                    {
                        e.Response = _webView.Environment.CreateWebResourceResponse(
                            new MemoryStream(bytes), 200, "OK", "Content-Type: image/png\r\nCache-Control: no-store");
                        return;
                    }
                }
                e.Response = _webView.Environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "");
                return;
            }

            // Static embedded SPA assets
            var cleanRel = path.TrimStart('/');
            if (string.IsNullOrEmpty(cleanRel)) cleanRel = "index.html";
            var streamRes = EmbeddedStaticAssets.OpenStream($"wwwroot/{cleanRel}");
            var resolvedPath = cleanRel;
            if (streamRes == null && !Path.HasExtension(cleanRel))
            {
                resolvedPath = "index.html";
                streamRes = EmbeddedStaticAssets.OpenStream("wwwroot/index.html");
            }
            if (streamRes != null)
            {
                e.Response = _webView.Environment.CreateWebResourceResponse(
                    streamRes, 200, "OK", $"Content-Type: {EmbeddedStaticAssets.GetMimeType(resolvedPath)}");
                return;
            }

            e.Response = _webView.Environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "");
        }
        catch (Exception ex)
        {
            Program.LogStartup("WebResource error", ex);
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var rawJson = e.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(rawJson)) return;

            if (rawJson == "\"dropFiles\"" || rawJson == "dropFiles")
            {
                var files = new List<string>();
                if (e.AdditionalObjects != null)
                {
                    foreach (var obj in e.AdditionalObjects)
                    {
                        if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                            files.Add(file.Path);
                    }
                }
                if (files.Count > 0)
                {
                    _main.SelectedNavIndex = 0;
                    await _main.Workspace.ImportFilesAsync(files);
                }
                return;
            }

            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("cmd", out var cmdProp)) return;
            var cmd = cmdProp.GetString() ?? "";
            var payload = root.TryGetProperty("payload", out var p) ? p : default;

            await HandleCommandAsync(cmd, payload);
        }
        catch (Exception ex)
        {
            Program.LogStartup("Bridge command error", ex);
        }
    }

    private async Task HandleCommandAsync(string cmd, JsonElement payload)
    {
        var ws = _main.Workspace;
        var sc = _main.Showcase;
        var st = _main.Settings;

        switch (cmd)
        {
            case "ready":
                SchedulePushState(immediate: true);
                break;

            case "windowAction":
                _windowActionHandler?.Invoke(GetStr(payload, "action") ?? "");
                break;

            case "switchTab":
                _main.SwitchTab(GetInt(payload, "index", 0));
                break;

            case "setUiStyle":
                if (Enum.TryParse<DesktopUiThemeStyle>(GetStr(payload, "style"), true, out var style))
                    _main.SetUiStyle(style);
                break;

            case "setColorMode":
                if (Enum.TryParse<ThemeColorMode>(GetStr(payload, "mode"), true, out var mode))
                    st.ColorMode = mode;
                break;

            case "toggleQuickTheme":
                _main.ToggleQuickTheme();
                break;

            case "setLayoutDensity":
                if (Enum.TryParse<DesktopLayoutDensity>(GetStr(payload, "density"), true, out var dens))
                    st.LayoutDensity = dens;
                break;

            case "applyCustomPalette":
                st.ApplyCustomPalette(ParseCustomPalettePayload(payload, ensureId: false));
                SchedulePushState(immediate: true);
                break;

            case "resetCustomPalette":
                st.ResetCustomPalette();
                SchedulePushState(immediate: true);
                break;

            case "saveCustomPalette":
                st.SaveCustomPalette(ParseCustomPalettePayload(payload, ensureId: true));
                SchedulePushState(immediate: true);
                break;

            case "deleteCustomPalette":
                if (GetStr(payload, "id") is { } delPalId)
                {
                    st.DeleteCustomPalette(delPalId);
                    SchedulePushState(immediate: true);
                }
                break;

            case "openImportPicker":
                await ws.OpenImportPickerAsync();
                break;

            case "openOriginalSizeImportPicker":
                await ws.OpenOriginalSizeImportPickerAsync();
                break;

            case "setImportOriginalSize":
                ws.ImportOriginalSize = GetBool(payload, "value", ws.ImportOriginalSize);
                break;

            case "restoreAssetOriginalSize":
                ws.RestoreSelectedAssetOriginalSize();
                break;

            case "restoreAllOriginalSizes":
                await ws.RestoreAllAssetsOriginalSizeAsync();
                break;

            case "selectAsset":
                if (GetStr(payload, "assetId") is { } selId) ws.SelectAsset(selId);
                break;

            case "removeAsset":
                if (GetStr(payload, "assetId") is { } remId) ws.RemoveAsset(remId);
                break;

            case "clearAllAssets":
                ws.ClearAllAssets();
                break;

            case "stepAssetCount":
                if (GetStr(payload, "assetId") is { } cntId)
                {
                    if (GetInt(payload, "delta", 0) > 0) ws.IncrementAssetCount(cntId);
                    else ws.DecrementAssetCount(cntId);
                }
                break;

            case "setGroupDiameter":
                if (GetStr(payload, "groupId") is { } gdId)
                    ws.SetGroupDiameter(gdId, GetDouble(payload, "mm", 14.0));
                break;

            case "stepGroupDiameter":
                if (GetStr(payload, "groupId") is { } sgdId)
                    ws.StepGroupDiameter(sgdId, GetDouble(payload, "delta", 0.5));
                break;

            case "restoreGroupOriginalSize":
                if (GetStr(payload, "groupId") is { } rgoId)
                    ws.RestoreGroupOriginalSize(rgoId);
                break;

            case "setGroupCount":
                if (GetStr(payload, "groupId") is { } gcId)
                    ws.SetGroupCount(gcId, GetInt(payload, "count", 1));
                break;

            case "stepGroupCount":
                if (GetStr(payload, "groupId") is { } sgcId)
                    ws.StepGroupCount(sgcId, GetInt(payload, "delta", 1));
                break;

            case "renameAssetGroup":
                if (GetStr(payload, "groupId") is { } ragId && GetStr(payload, "name") is { } ragName)
                    ws.RenameAssetGroup(ragId, ragName);
                break;

            case "removeAssetGroup":
                if (GetStr(payload, "groupId") is { } remGId)
                    ws.RemoveAssetGroup(remGId);
                break;

            case "setGroupEnabled":
                if (GetStr(payload, "groupId") is { } enGId)
                    ws.SetGroupEnabled(enGId, GetBool(payload, "enabled", true));
                break;

            case "toggleAssetEnabled":
                if (GetStr(payload, "assetId") is { } togAssetId)
                    ws.ToggleAssetEnabled(togAssetId);
                break;

            case "stepAssetWeight":
                if (GetStr(payload, "assetId") is { } wtAssetId)
                    ws.StepAssetWeight(wtAssetId, GetInt(payload, "delta", 0));
                break;

            case "setAssetWeight":
                if (GetStr(payload, "assetId") is { } swAssetId)
                    ws.SetAssetWeight(swAssetId, GetInt(payload, "weight", 0));
                break;

            case "stepGroupWeight":
                if (GetStr(payload, "groupId") is { } wgId)
                    ws.StepGroupWeight(wgId, GetInt(payload, "delta", 0));
                break;

            case "resetAllWeights":
                ws.ResetAllWeights();
                break;

            case "refreshEyeLibrary":
                ws.RefreshEyeLibrary();
                break;

            case "saveAssetToLibrary":
                if (GetStr(payload, "assetId") is { } libAssetId)
                    ws.SaveAssetToLibrary(libAssetId, GetStr(payload, "groupName"));
                break;

            case "saveGroupToLibrary":
                if (GetStr(payload, "groupId") is { } libGrpId)
                    ws.SaveGroupToLibrary(libGrpId, GetStr(payload, "groupName"));
                break;

            case "saveAllToLibrary":
                ws.SaveAllAssetsToLibrary();
                break;

            case "importLibraryEntries":
            {
                var ids = GetStrList(payload, "entryIds");
                if (ids.Count > 0)
                    await ws.ImportLibraryEntriesAsync(ids, GetStr(payload, "groupName"));
                break;
            }

            case "importLibraryGroup":
                if (GetStr(payload, "groupName") is { } impGrpName)
                    await ws.ImportLibraryGroupAsync(impGrpName);
                break;

            case "renameLibraryEntry":
                if (GetStr(payload, "entryId") is { } rleId && GetStr(payload, "name") is { } rleName)
                    ws.RenameLibraryEntry(rleId, rleName);
                break;

            case "renameLibraryGroup":
                if (GetStr(payload, "oldGroupName") is { } oldLg && GetStr(payload, "newGroupName") is { } newLg)
                    ws.RenameLibraryGroup(oldLg, newLg);
                break;

            case "deleteLibraryEntry":
                if (GetStr(payload, "entryId") is { } dleId)
                    ws.DeleteLibraryEntry(dleId);
                break;

            case "deleteLibraryEntries":
            {
                var delIds = GetStrList(payload, "entryIds");
                if (delIds.Count > 0)
                    ws.DeleteLibraryEntries(delIds);
                break;
            }

            case "deleteLibraryGroup":
                if (GetStr(payload, "groupName") is { } dlgName)
                    ws.DeleteLibraryGroup(dlgName);
                break;

            case "autoDetectColorFamilies":
                await ws.AutoDetectColorFamiliesAsync();
                break;

            case "bindColorFamily":
            {
                var bindIds = GetStrList(payload, "assetIds");
                if (bindIds.Count >= 2)
                    ws.BindAssetsAsColorFamily(bindIds, GetStr(payload, "name"));
                break;
            }

            case "unbindColorFamilyAsset":
                if (GetStr(payload, "assetId") is { } ucfAid)
                    ws.UnbindAssetFromColorFamily(ucfAid);
                break;

            case "dissolveColorFamily":
                if (GetStr(payload, "colorFamilyId") is { } dcfId)
                    ws.DissolveColorFamily(dcfId);
                break;

            case "clearAllColorFamilies":
                ws.ClearAllColorFamilies();
                break;

            case "setGroupEyeBase":
                if (GetStr(payload, "groupId") is { } ebGid)
                {
                    bool? ebEnabled = TryGetBool(payload, "enabledOverride", out var bVal) ? bVal : null;
                    double? ebDiam = TryGetDouble(payload, "mm", out var dVal) ? dVal : null;
                    bool clear = TryGetBool(payload, "clearOverride", out var cVal) && cVal;
                    ws.SetGroupEyeBase(ebGid, ebEnabled, ebDiam, clear);
                }
                break;

            case "stepGroupEyeBaseDiameter":
                if (GetStr(payload, "groupId") is { } sebGid)
                    ws.StepGroupEyeBaseDiameter(sebGid, GetDouble(payload, "delta", 0.5));
                break;

            case "setAssetEyeBase":
            {
                var ebAid = GetStr(payload, "assetId");
                bool? ebEnabled = TryGetBool(payload, "enabledOverride", out var bVal) ? bVal : null;
                double? ebDiam = TryGetDouble(payload, "mm", out var dVal) ? dVal : null;
                bool clear = TryGetBool(payload, "clearOverride", out var cVal) && cVal;
                ws.SetAssetEyeBase(ebAid, ebEnabled, ebDiam, clear);
                break;
            }

            case "incrementAllAssetsCount":
                ws.IncrementAllAssetsCount();
                break;

            case "decrementAllAssetsCount":
                ws.DecrementAllAssetsCount();
                break;

            case "setBatchAllAssetsCount":
                ws.BatchAllAssetsCount = Math.Clamp(GetInt(payload, "count", 4), 1, 500);
                break;

            case "applyBatchAllAssetsCount":
                ws.BatchAllAssetsCount = Math.Clamp(GetInt(payload, "count", ws.BatchAllAssetsCount), 1, 500);
                ws.ApplyBatchAllAssetsCount();
                break;

            case "setAllAssetsCountPreset":
                ws.SetAllAssetsCount(GetInt(payload, "count", 1));
                break;

            case "setSelectedDiameter":
                ws.SelectedAssetDiameterMm = GetDouble(payload, "mm", ws.SelectedAssetDiameterMm);
                break;

            case "updateSelectedAsset":
                if (TryGetDouble(payload, "diameterMm", out var dm)) ws.SelectedAssetDiameterMm = dm;
                if (TryGetDouble(payload, "irisRatio", out var ir)) ws.SelectedAssetIrisRatio = ir;
                if (TryGetDouble(payload, "rotationDeg", out var rot)) ws.SelectedAssetRotationDeg = rot;
                if (TryGetBool(payload, "mirrorHorizontal", out var mir)) ws.SelectedAssetMirror = mir;
                break;

            case "setInspectorTab":
                ws.InspectorTabIndex = Math.Clamp(GetInt(payload, "index", 0), 0, 2);
                break;

            case "setShowSnapGrid":
                ws.ShowSnapGrid = GetBool(payload, "value", ws.ShowSnapGrid);
                break;

            case "setZoomPercent":
                ws.ZoomPercent = Math.Clamp(GetInt(payload, "value", 100), 35, 800);
                break;

            case "relayout":
                ws.Relayout();
                break;

            case "prevPage":
                ws.PrevPage();
                break;

            case "nextPage":
                ws.NextPage();
                break;

            case "selectPage":
                ws.SelectPage(GetInt(payload, "index", 0));
                break;

            case "undo":
                ws.Undo();
                break;

            case "redo":
                ws.Redo();
                break;

            case "selectPlacedItem":
                ws.SelectedPlacedInstanceId = GetStr(payload, "instanceId");
                break;

            case "nudgePlacedItem":
                if (GetStr(payload, "instanceId") is { } nid)
                    ws.NudgePlacedItem(nid, (float)GetDouble(payload, "dxMm", 0), (float)GetDouble(payload, "dyMm", 0));
                break;

            case "resetPlacedItemOffset":
                if (GetStr(payload, "instanceId") is { } rid) ws.ResetPlacedItemOffset(rid);
                break;

            case "nudgeZoneLabel":
                if (GetStr(payload, "zoneKey") is { } zKey)
                    ws.NudgeZoneLabel(zKey, (float)GetDouble(payload, "dxMm", 0), (float)GetDouble(payload, "dyMm", 0));
                break;

            case "setZoneLabelCustomText":
                if (GetStr(payload, "zoneKey") is { } ztKey)
                    ws.SetZoneLabelCustomText(ztKey, GetStr(payload, "text"));
                break;

            case "resetZoneLabelOffsets":
                ws.ResetZoneLabelOffsets();
                break;

            case "deletePlacedItem":
                if (GetStr(payload, "instanceId") is { } did) ws.DeletePlacedItem(did);
                break;

            case "replacePlacedItemWithSelected":
                if (GetStr(payload, "instanceId") is { } rpid) ws.ReplacePlacedItemWithSelected(rpid);
                break;

            case "updateLayoutConfig":
                ApplyLayoutConfigPatch(ws, payload);
                break;

            case "openBatchResize":
                await ws.OpenBatchResizeAsync();
                break;

            case "resolveBatchResize":
                var confirmedBatch = GetBool(payload, "confirm", false);
                var batchMm = GetDouble(payload, "diameterMm", 14.0);
                _activeBatchResize = null;
                var btcs = _batchResizeTcs;
                _batchResizeTcs = null;
                btcs?.TrySetResult(confirmedBatch ? Math.Clamp(batchMm, 3.0, 100.0) : null);
                SchedulePushState(immediate: true);
                break;

            case "openAssetEdit":
                await ws.OpenAssetEditAsync(GetStr(payload, "assetId"));
                break;

            case "resolveAssetEdit":
                await HandleResolveAssetEditAsync(ws, payload);
                break;

            case "resolveQuickImport":
                HandleResolveQuickImport(payload);
                break;

            case "updatePsdSession":
                HandleUpdatePsdSession(payload);
                break;

            case "resolvePsdDialog":
                HandleResolvePsdDialog(payload);
                break;

            case "updateMultiEyeSplit":
                HandleUpdateMultiEyeSplit(payload);
                break;

            case "resolveMultiEyeSplit":
                HandleResolveMultiEyeSplit(payload);
                break;

            case "exportPrintPng":
                await ws.ExportCurrentPrintPngAsync();
                break;

            case "exportPrintPsd":
                await ws.ExportCurrentPrintPsdAsync();
                break;

            case "exportPrintPdf":
                await ws.ExportAllPagesPdfAsync();
                break;

            case "updateQuickBatchDraft":
            {
                var qbFmt = ParseQuickBatchFormat(GetStr(payload, "format"), ws.QuickBatchFormat);
                var qbJobs = ParseQuickBatchJobs(payload);
                ws.UpdateQuickBatchDraft(qbFmt, qbJobs);
                break;
            }

            case "saveQuickBatchPreset":
            {
                var qbName = GetStr(payload, "name");
                if (!string.IsNullOrWhiteSpace(qbName))
                {
                    var qbFmt = ParseQuickBatchFormat(GetStr(payload, "format"), ws.QuickBatchFormat);
                    var qbJobs = ParseQuickBatchJobs(payload);
                    ws.SaveQuickBatchPreset(qbName, qbFmt, qbJobs);
                }
                break;
            }

            case "deleteQuickBatchPreset":
            {
                var qbPresetId = GetStr(payload, "presetId");
                if (!string.IsNullOrWhiteSpace(qbPresetId))
                    ws.DeleteQuickBatchPreset(qbPresetId);
                break;
            }

            case "executeQuickBatchExport":
            {
                var qbFmt = ParseQuickBatchFormat(GetStr(payload, "format"), ws.QuickBatchFormat);
                var qbScope = GetStr(payload, "sourceGroupId");
                var qbJobs = ParseQuickBatchJobs(payload);
                var qbBase = payload.TryGetProperty("customBaseName", out var qbBaseEl) && qbBaseEl.ValueKind == JsonValueKind.String
                    ? qbBaseEl.GetString()
                    : null;
                var qbTag = payload.TryGetProperty("exportTag", out var qbTagEl) && qbTagEl.ValueKind == JsonValueKind.String
                    ? qbTagEl.GetString()
                    : null;
                var globalWeightOverrides = ParseAssetWeightOverrideMap(payload, "globalAssetWeightOverrides");
                await ws.ExecuteQuickBatchExportAsync(qbFmt, qbScope, qbJobs, qbBase, qbTag, globalWeightOverrides);
                break;
            }

            case "exportShowcasePng":
                await ws.ExportShowcasePngAsync();
                break;

            case "exportShowcasePsd":
                await ws.ExportShowcasePsdAsync();
                break;

            case "triggerSystemPrint":
                await ws.TriggerSystemPrintAsync();
                break;

            case "exportAction":
                await HandleExportCompleteActionAsync(ws, GetStr(payload, "action") ?? "close", GetStr(payload, "fileName"));
                break;

            case "pickExportDirectory":
                await st.PickExportDirectoryAsync();
                if (_activeExportComplete != null)
                    _activeExportComplete = _activeExportComplete with { TargetExportDirectory = ws.ExportDirectoryPath };
                SchedulePushState(immediate: true);
                break;

            case "resetExportDirectory":
                st.ResetExportDirectory();
                if (_activeExportComplete != null)
                    _activeExportComplete = _activeExportComplete with { TargetExportDirectory = ws.ExportDirectoryPath };
                SchedulePushState(immediate: true);
                break;

            case "updateExportNaming":
                ws.UpdateExportNaming(
                    template: payload.TryGetProperty("template", out var tplEl) && tplEl.ValueKind == JsonValueKind.String ? tplEl.GetString() : null,
                    customBaseName: payload.TryGetProperty("customBaseName", out var baseEl) && baseEl.ValueKind == JsonValueKind.String ? baseEl.GetString() : null,
                    exportTag: payload.TryGetProperty("exportTag", out var tagEl) && tagEl.ValueKind == JsonValueKind.String ? tagEl.GetString() : null);
                break;

            case "setDirectSaveExport":
                st.DirectSaveExportWithoutPrompt = GetBool(payload, "value", st.DirectSaveExportWithoutPrompt);
                break;

            case "setAutoOpenFolderAfterExport":
                st.AutoOpenFolderAfterExport = GetBool(payload, "value", st.AutoOpenFolderAfterExport);
                break;

            case "openExportedFile":
                ws.OpenExportedFile(GetStr(payload, "path"));
                break;

            case "saveProject":
                await ws.SaveCurrentProjectAsync(GetStr(payload, "name"));
                await st.RefreshSavedProjectsAsync();
                break;

            case "saveProjectAsCopy":
                await ws.SaveProjectAsNewCopyAsync(GetStr(payload, "name"));
                await st.RefreshSavedProjectsAsync();
                break;

            case "newProject":
                await ws.CreateNewProjectAsync(GetStr(payload, "name"));
                await st.RefreshSavedProjectsAsync();
                _main.SwitchTab(0);
                break;

            case "openProjectFile":
                if (await ws.OpenProjectPickerAndLoadAsync())
                {
                    await st.RefreshSavedProjectsAsync();
                    _main.SwitchTab(0);
                }
                break;

            case "exportProjectBundle":
                await ws.ExportProjectBundleAsync(GetStr(payload, "name"));
                await st.RefreshSavedProjectsAsync();
                break;

            case "exportSavedProjectBundle":
                if (GetStr(payload, "id") is { } epId)
                {
                    var matchProj = st.SavedProjects.FirstOrDefault(p => p.Id == epId);
                    if (matchProj != null)
                        await ws.ExportSpecificProjectBundleAsync(matchProj.Project);
                }
                break;

            case "savePreset":
                if (GetStr(payload, "name") is { } pname && !string.IsNullOrWhiteSpace(pname))
                {
                    var pTag = payload.TryGetProperty("exportTag", out var ptEl) && ptEl.ValueKind == JsonValueKind.String
                        ? ptEl.GetString()
                        : null;
                    var pTpl = payload.TryGetProperty("exportNameTemplate", out var ptplEl) && ptplEl.ValueKind == JsonValueKind.String
                        ? ptplEl.GetString()
                        : null;
                    var bindDir = GetBool(payload, "bindCurrentExportDir", false);
                    await ws.SaveCurrentAsPresetAsync(pname, pTag, pTpl, bindDir);
                }
                break;

            case "applyPreset":
                if (GetStr(payload, "id") is { } pid)
                {
                    var match = ws.SavedPresets.FirstOrDefault(p => p.Id == pid);
                    if (match != null) ws.ApplyPreset(match.Template);
                }
                break;

            case "deletePreset":
                if (GetStr(payload, "id") is { } delPid) ws.DeletePreset(delPid);
                break;

            case "updateShowcaseConfig":
                ApplyShowcaseConfigPatch(sc, payload);
                break;

            case "applyShowcaseThemePreset":
                sc.ApplyThemePreset(GetStr(payload, "key") ?? "light");
                break;

            case "setWatermarkTextPreset":
                sc.SetWatermarkText(GetStr(payload, "text") ?? "");
                break;

            case "applyWatermarkDensityPreset":
                sc.ApplyWatermarkDensityPreset(GetStr(payload, "key") ?? "medium");
                break;

            case "pickWatermarkImage":
                await sc.PickWatermarkImageAsync();
                break;

            case "clearWatermarkImage":
                sc.ClearWatermarkImage();
                break;

            case "openExportDirectory":
                st.OpenExportDirectory();
                break;

            case "createDesktopShortcut":
                await st.CreateDesktopShortcutAsync();
                break;

            case "installToLocalPrograms":
                await st.InstallToLocalProgramsAndShortcutAsync();
                break;

            case "openDesktopReleasePage":
                st.OpenDesktopReleasePage();
                break;

            case "checkForUpdates":
                await st.CheckForUpdatesAsync();
                break;

            case "downloadAndInstallUpdate":
                await st.DownloadAndInstallUpdateAsync();
                break;

            case "openFallbackDownloadLink":
                await st.OpenFallbackDownloadLinkAsync();
                break;

            case "openCloudDrive":
                await _main.OpenCloudDriveAsync();
                break;

            case "dismissBannerNotice":
                _main.DismissBannerNotice();
                break;

            case "setAutoCheckUpdate":
                st.AutoCheckUpdateOnLaunch = GetBool(payload, "value", st.AutoCheckUpdateOnLaunch);
                break;

            case "setDeveloperMode":
                st.DeveloperModeEnabled = GetBool(payload, "value", st.DeveloperModeEnabled);
                break;

            case "updateServerUrls":
                if (GetStr(payload, "serverBaseUrl") is { } sUrl) st.ServerBaseUrl = sUrl;
                if (GetStr(payload, "fallbackDownloadUrl") is { } fUrl) st.FallbackDownloadUrl = fUrl;
                st.ApplyServerUrl();
                break;

            case "resetDefaultServerUrl":
                st.ResetDefaultServerUrl();
                break;

            case "pingServer":
                if (GetStr(payload, "serverBaseUrl") is { } psUrl) st.ServerBaseUrl = psUrl;
                if (GetStr(payload, "fallbackDownloadUrl") is { } pfUrl) st.FallbackDownloadUrl = pfUrl;
                await st.PingServerAsync();
                break;

            case "refreshSavedProjects":
                await st.RefreshSavedProjectsAsync();
                break;

            case "loadSavedProject":
                if (GetStr(payload, "id") is { } lpId)
                {
                    await ws.FlushProjectSaveNowAsync();
                    var proj = st.SavedProjects.FirstOrDefault(p => p.Id == lpId);
                    if (proj != null)
                    {
                        st.LoadSavedProject(proj);
                        await st.RefreshSavedProjectsAsync();
                        _main.SwitchTab(0);
                    }
                }
                break;

            case "deleteSavedProject":
                if (GetStr(payload, "id") is { } dpId)
                {
                    var proj = st.SavedProjects.FirstOrDefault(p => p.Id == dpId);
                    if (proj != null) await st.DeleteSavedProjectAsync(proj);
                }
                break;

            case "refreshNoticesAndPacks":
                await st.RefreshNoticesAndPacksAsync();
                break;

            case "downloadHighlightPack":
                if (GetStr(payload, "id") is { } packId)
                {
                    var pack = st.RemotePacks.FirstOrDefault(p => p.Id == packId);
                    if (pack != null) await st.DownloadHighlightPackAsync(pack);
                }
                break;
        }
    }

    private void ApplyLayoutConfigPatch(WorkspaceViewModel ws, JsonElement p)
    {
        if (GetStr(p, "paperPresetId") is { } preset) ws.PaperPresetId = preset;
        if (TryGetDouble(p, "customPaperWidthMm", out var cw)) ws.CustomPaperWidthMm = cw;
        if (TryGetDouble(p, "customPaperHeightMm", out var ch)) ws.CustomPaperHeightMm = ch;
        if (TryGetBool(p, "landscapePaper", out var lp)) ws.LandscapePaper = lp;
        if (GetStr(p, "displayUnit") is { } du && Enum.TryParse<UnitType>(du, true, out var dut)) ws.DisplayUnit = dut;
        if (TryGetInt(p, "dpi", out var dpi)) ws.Dpi = dpi;
        if (GetStr(p, "colorMode") is { } cm && Enum.TryParse<OutputColorMode>(cm, true, out var ocm)) ws.ColorMode = ocm;
        if (GetStr(p, "arrangementMode") is { } am && Enum.TryParse<ArrangementMode>(am, true, out var arr)) ws.ArrangementMode = arr;
        if (GetStr(p, "unitMode") is { } um && Enum.TryParse<LayoutUnitMode>(um, true, out var umd)) ws.UnitMode = umd;
        if (GetStr(p, "fillStrategy") is { } fs && Enum.TryParse<FillStrategy>(fs, true, out var fst)) ws.FillStrategy = fst;
        if (GetStr(p, "multiColorOrderMode") is { } mc && Enum.TryParse<MultiColorOrderMode>(mc, true, out var mco)) ws.MultiColorOrderMode = mco;
        if (GetStr(p, "groupSplitDirection") is { } gsd && Enum.TryParse<GroupSplitDirection>(gsd, true, out var gsdVal)) ws.GroupSplitDirection = gsdVal;
        if (TryGetDouble(p, "horizontalGapMm", out var hg)) ws.HorizontalGapMm = hg;
        if (TryGetDouble(p, "verticalGapMm", out var vg)) ws.VerticalGapMm = vg;
        if (TryGetDouble(p, "pairInnerGapMm", out var pg)) ws.PairInnerGapMm = pg;
        if (TryGetDouble(p, "marginMm", out var mm)) ws.MarginMm = mm;
        if (TryGetDouble(p, "marginTopBottomMm", out var mtb)) ws.MarginTopBottomMm = mtb;
        if (TryGetDouble(p, "marginLeftRightMm", out var mlr)) ws.MarginLeftRightMm = mlr;
        if (GetStr(p, "marginAlignment") is { } ma && Enum.TryParse<MarginAlignmentMode>(ma, true, out var mam)) ws.MarginAlignment = mam;
        if (TryGetBool(p, "safeSpacingGuardEnabled", out var ssg)) ws.SafeSpacingGuardEnabled = ssg;
        if (GetStr(p, "spacingPreset") is { } spKey) ws.ApplySpacingStandardPreset(spKey);
        if (TryGetBool(p, "pairRightEyeMirror", out var prm)) ws.PairRightEyeMirror = prm;
        if (TryGetBool(p, "autoMultiPage", out var amp)) ws.AutoMultiPage = amp;
        if (TryGetBool(p, "opticalEnabled", out var oe)) ws.OpticalEnabled = oe;
        if (TryGetDouble(p, "magnificationFactor", out var mf)) ws.MagnificationFactor = mf;
        if (TryGetBool(p, "cutCircleEnabled", out var cce)) ws.CutCircleEnabled = cce;
        if (GetStr(p, "cutCircleStyle") is { } cs && Enum.TryParse<CutLineStyle>(cs, true, out var cls)) ws.CutCircleStyle = cls;
        if (TryGetDouble(p, "bleedMm", out var bm)) ws.BleedMm = bm;
        if (TryGetBool(p, "crosshairEnabled", out var che)) ws.CrosshairEnabled = che;
        if (TryGetBool(p, "irisGuideEnabled", out var ige)) ws.IrisGuideEnabled = ige;
        if (TryGetBool(p, "labelEnabled", out var le)) ws.LabelEnabled = le;
        if (TryGetBool(p, "colorCalibrationBarEnabled", out var ccbe)) ws.ColorCalibrationBarEnabled = ccbe;
        if (TryGetBool(p, "applyShowcaseWatermark", out var asw)) ws.ApplyShowcaseWatermark = asw;
        if (GetStr(p, "paperBgMode") is { } bgMode)
        {
            switch (bgMode)
            {
                case "transparent": ws.IsPaperTransparent = true; break;
                case "white": ws.IsPaperWhite = true; break;
                case "custom": ws.IsPaperCustomColor = true; break;
            }
        }
        if (GetStr(p, "paperBackgroundHex") is { } hex) ws.PaperBackgroundHex = hex;

        bool? ebEn = TryGetBool(p, "eyeBaseEnabled", out var ebEVal) ? ebEVal : null;
        double? ebDia = TryGetDouble(p, "eyeBaseDefaultDiameterMm", out var ebDVal) ? ebDVal : null;
        int? ebCol = GetStr(p, "eyeBaseColorHex") is { } ebHex && UiArgbColor.TryParseHex(ebHex, out var ebParsed)
            ? unchecked((int)0xFF000000) | (ebParsed.ToArgb() & 0x00FFFFFF)
            : null;
        bool? ebRim = TryGetBool(p, "eyeBaseSoftRimEnabled", out var ebRVal) ? ebRVal : null;
        double? ebRimStr = TryGetDouble(p, "eyeBaseSoftRimStrength", out var ebSVal) ? ebSVal : null;
        bool? ebStem = TryGetBool(p, "eyeBaseStemGuideEnabled", out var ebStVal) ? ebStVal : null;
        CutLineStyle? ebStyle = GetStr(p, "eyeBaseStemGuideStyle") is { } ebStStr && Enum.TryParse<CutLineStyle>(ebStStr, true, out var ebCls)
            ? ebCls
            : null;
        if (ebEn.HasValue || ebDia.HasValue || ebCol.HasValue || ebRim.HasValue || ebRimStr.HasValue || ebStem.HasValue || ebStyle.HasValue)
            ws.PatchEyeBaseConfig(ebEn, ebDia, ebCol, ebRim, ebRimStr, ebStem, ebStyle);

        bool? zlEn = TryGetBool(p, "zoneLabelEnabled", out var zlEVal) ? zlEVal : null;
        ZoneLabelPlacement? zlPlace = GetStr(p, "zoneLabelPlacement") is { } zlPlStr && Enum.TryParse<ZoneLabelPlacement>(zlPlStr, true, out var zlPlVal)
            ? zlPlVal
            : null;
        double? zlBand = TryGetDouble(p, "zoneLabelReserveBandMm", out var zlBVal) ? zlBVal : null;
        double? zlFont = TryGetDouble(p, "zoneLabelFontSizePt", out var zlFVal) ? zlFVal : null;
        int? zlCol = GetStr(p, "zoneLabelColorHex") is { } zlHex && UiArgbColor.TryParseHex(zlHex, out var zlParsed)
            ? unchecked((int)0xFF000000) | (zlParsed.ToArgb() & 0x00FFFFFF)
            : null;
        bool? zlBold = TryGetBool(p, "zoneLabelBold", out var zlBdVal) ? zlBdVal : null;
        string? zlPrefix = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("zoneLabelPrefix", out var zlPrEl) && zlPrEl.ValueKind == JsonValueKind.String
            ? zlPrEl.GetString()
            : null;
        string? zlSuffix = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("zoneLabelSuffix", out var zlSuEl) && zlSuEl.ValueKind == JsonValueKind.String
            ? zlSuEl.GetString()
            : null;
        bool? zlDiv = TryGetBool(p, "zoneLabelShowDividerLine", out var zlDvVal) ? zlDvVal : null;
        if (zlEn.HasValue || zlPlace.HasValue || zlBand.HasValue || zlFont.HasValue || zlCol.HasValue || zlBold.HasValue || zlPrefix != null || zlSuffix != null || zlDiv.HasValue)
            ws.PatchZoneLabelConfig(zlEn, zlPlace, zlBand, zlFont, zlCol, zlBold, zlPrefix, zlSuffix, zlDiv);
    }

    private void ApplyShowcaseConfigPatch(ShowcaseViewModel sc, JsonElement p)
    {
        if (GetStr(p, "templateStyle") is { } ts && Enum.TryParse<ShowcaseTemplateStyle>(ts, true, out var tpl)) sc.TemplateStyle = tpl;
        if (TryGetInt(p, "columns", out var cols)) sc.Columns = cols;
        if (TryGetDouble(p, "itemSpacingMm", out var isp)) sc.ItemSpacingMm = isp;
        if (TryGetDouble(p, "cornerRadiusMm", out var cr)) sc.CornerRadiusMm = cr;
        if (TryGetBool(p, "shadowEnabled", out var sh)) sc.ShadowEnabled = sh;
        if (TryGetBool(p, "showItemCode", out var sic)) sc.ShowItemCode = sic;
        if (TryGetBool(p, "showSizeBadge", out var ssb)) sc.ShowSizeBadge = ssb;
        if (GetStr(p, "headerTitle") is { } ht) sc.HeaderTitle = ht;
        if (GetStr(p, "subtitle") is { } sub) sc.Subtitle = sub;
        if (TryGetBool(p, "watermarkEnabled", out var we)) sc.WatermarkEnabled = we;
        if (GetStr(p, "watermarkText") is { } wt) sc.WatermarkText = wt;
        if (GetStr(p, "watermarkPosition") is { } wp && Enum.TryParse<WatermarkPosition>(wp, true, out var wpos)) sc.WatermarkPosition = wpos;
        if (TryGetDouble(p, "watermarkOpacity", out var wo)) sc.WatermarkOpacity = wo;
        if (TryGetDouble(p, "watermarkDensity", out var wd)) sc.WatermarkDensity = wd;
        if (TryGetDouble(p, "watermarkScale", out var wscl)) sc.WatermarkScale = wscl;
        if (TryGetDouble(p, "watermarkAngleDeg", out var wa)) sc.WatermarkAngleDeg = wa;
        if (GetStr(p, "backgroundColorHex") is { } bhex) sc.BackgroundColorHex = bhex;
        if (GetStr(p, "cardColorHex") is { } chex) sc.CardColorHex = chex;
        if (TryGetInt(p, "exportWidthPx", out var ew)) sc.ExportWidthPx = ew;
        if (GetStr(p, "colorMode") is { } cm && Enum.TryParse<OutputColorMode>(cm, true, out var ocm)) _main.Workspace.ColorMode = ocm;
    }

    private async Task HandleResolveAssetEditAsync(WorkspaceViewModel ws, JsonElement p)
    {
        var action = GetStr(p, "action") ?? "cancel";
        var assetId = _activeAssetEdit?.AssetId ?? GetStr(p, "assetId") ?? "";
        var orig = ws.AssetsList.FirstOrDefault(a => a.Id == assetId);

        _activeAssetEdit = null;
        var tcs = _assetEditTcs;
        _assetEditTcs = null;
        tcs?.TrySetResult(action != "cancel");
        SchedulePushState(immediate: true);

        if (orig == null || action == "cancel") return;

        var ovId = GetStr(p, "overlayId");
        var edited = orig with
        {
            CircularCrop = GetBool(p, "circularCrop", orig.CircularCrop),
            WhiteBgRemoval = new WhiteBgRemovalConfig(
                GetBool(p, "removeBgEnabled", orig.EffectiveWhiteBgRemoval.Enabled),
                (float)GetDouble(p, "bgThreshold", orig.EffectiveWhiteBgRemoval.Threshold),
                (float)GetDouble(p, "bgFeather", orig.EffectiveWhiteBgRemoval.Feather)),
            ColorAdjustment = new ColorAdjustment(
                (float)GetDouble(p, "hueShiftDeg", orig.EffectiveColorAdjustment.HueShiftDeg),
                (float)GetDouble(p, "saturation", orig.EffectiveColorAdjustment.Saturation),
                (float)GetDouble(p, "brightness", orig.EffectiveColorAdjustment.Brightness),
                (float)GetDouble(p, "contrast", orig.EffectiveColorAdjustment.Contrast)),
            Overlay = new OverlayConfig(string.IsNullOrEmpty(ovId) ? null : ovId, (float)GetDouble(p, "overlayOpacity", orig.EffectiveOverlay.Opacity))
        };

        if (action == "save")
        {
            await ws.ApplyAssetEditAsync(edited);
        }
        else if (action == "fission")
        {
            var useCurated = GetBool(p, "useCuratedPalette", true);
            var count = Math.Clamp(GetInt(p, "variantCount", 6), 2, 16);
            await ws.GenerateColorVariantsAsync(edited, useCurated, count);
        }
    }

    private void HandleResolveQuickImport(JsonElement p)
    {
        var draft = _activeQuickDraft;
        var confirm = GetBool(p, "confirm", false);
        if (draft != null && confirm)
        {
            draft.UseOriginalSize = GetBool(p, "useOriginalSize", draft.UseOriginalSize);
            draft.DiameterMm = Math.Clamp(GetDouble(p, "diameterMm", draft.DiameterMm), 1.0, 200.0);
            if (GetStr(p, "unitMode") is { } um && Enum.TryParse<LayoutUnitMode>(um, true, out var umd)) draft.UnitMode = umd;
            if (GetStr(p, "fillStrategy") is { } fs && Enum.TryParse<FillStrategy>(fs, true, out var fst)) draft.FillStrategy = fst;
            draft.DesiredCount = Math.Clamp(GetInt(p, "desiredCount", draft.DesiredCount), 1, 500);
            draft.HorizontalGapMm = Math.Clamp(GetDouble(p, "horizontalGapMm", draft.HorizontalGapMm), 0.0, 25.0);
            draft.VerticalGapMm = Math.Clamp(GetDouble(p, "verticalGapMm", draft.VerticalGapMm), 0.0, 25.0);
        }
        _activeQuickDraft = null;
        var tcs = _quickImportTcs;
        _quickImportTcs = null;
        tcs?.TrySetResult(confirm);
        SchedulePushState(immediate: true);
    }

    private void HandleUpdatePsdSession(JsonElement p)
    {
        var s = _activePsdSession;
        if (s == null) return;
        if (TryGetInt(p, "selectedModeIndex", out var mi)) s.SelectedModeIndex = mi;
        if (TryGetBool(p, "includeBackground", out var ib)) s.IncludeBackground = ib;
        if (TryGetBool(p, "useOriginalSize", out var uos)) s.UseOriginalSize = uos;
        if (GetStr(p, "orderMode") is { } om && Enum.TryParse<MultiColorOrderMode>(om, true, out var mco)) s.OrderMode = mco;
        if (TryGetBool(p, "isGridVariantView", out var gv)) s.IsGridVariantView = gv;
        if (GetStr(p, "toggleVariantId") is { } vid)
        {
            var cand = s.VariantCandidates.FirstOrDefault(v => v.LayerId == vid);
            if (cand != null) cand.IsSelected = !cand.IsSelected;
        }
        if (GetStr(p, "variantBatchOp") is { } vop)
        {
            foreach (var v in s.VariantCandidates)
                v.IsSelected = vop == "all" || (vop == "invert" && !v.IsSelected);
        }
        if (GetStr(p, "toggleLayerId") is { } lid)
        {
            var node = s.LayerNodes.FirstOrDefault(n => n.Id == lid);
            if (node != null) node.Visible = !node.Visible;
        }
        if (GetStr(p, "layerId") is { } olid && TryGetDouble(p, "opacity", out var op))
        {
            var node = s.LayerNodes.FirstOrDefault(n => n.Id == olid);
            if (node != null) node.Opacity = Math.Clamp(op, 0.0, 1.0);
        }
        if (GetStr(p, "toggleSplitId") is { } sid)
        {
            var sp = s.TopLevelSplitItems.FirstOrDefault(n => n.Id == sid);
            if (sp != null) sp.IsSelectedForSplit = !sp.IsSelectedForSplit;
        }
        if (GetStr(p, "splitBatchOp") is { } sop)
        {
            foreach (var sp in s.TopLevelSplitItems)
                sp.IsSelectedForSplit = sop == "all";
        }
        SchedulePushState(immediate: true);
    }

    private void HandleResolvePsdDialog(JsonElement p)
    {
        var s = _activePsdSession;
        var tcs = _psdTcs;
        var kind = GetStr(p, "kind") ?? "cancel";
        PsdImportChoice? choice = null;

        if (s != null && kind != "cancel")
        {
            var incBg = s.IncludeBackground;
            var useOrig = s.UseOriginalSize;
            choice = kind switch
            {
                "colorVariants" => new PsdImportChoice(
                    PsdImportActionKind.ColorVariants,
                    Variants: s.VariantCandidates.Where(c => c.IsSelected).Select(c => c.Variant).ToList(),
                    OrderMode: s.OrderMode,
                    IncludeBackground: incBg,
                    UseOriginalSize: useOrig),
                "composite" => new PsdImportChoice(PsdImportActionKind.Composite, IncludeBackground: incBg, UseOriginalSize: useOrig),
                "customLayers" => new PsdImportChoice(
                    PsdImportActionKind.CustomLayers,
                    CustomNodes: s.LayerNodes.Select(n => n.ToEditedNode()).ToList(),
                    IncludeBackground: incBg,
                    UseOriginalSize: useOrig),
                "splitBatch" => new PsdImportChoice(
                    PsdImportActionKind.SplitBatch,
                    SplitIds: s.TopLevelSplitItems
                        .Where(n => n.IsSelectedForSplit || (!n.IsGroup && n.Visible))
                        .Select(n => n.Id).ToHashSet(),
                    IncludeBackground: incBg,
                    UseOriginalSize: useOrig),
                _ => null
            };
        }

        if (s != null)
        {
            s.PropertyChanged -= OnModalVmChanged;
            foreach (var v in s.VariantCandidates) v.PropertyChanged -= OnModalVmChanged;
            foreach (var n in s.LayerNodes) n.PropertyChanged -= OnModalVmChanged;
            foreach (var t in s.TopLevelSplitItems) t.PropertyChanged -= OnModalVmChanged;
        }
        _activePsdSession = null;
        _psdTcs = null;
        tcs?.TrySetResult(choice);
        SchedulePushState(immediate: true);
    }

    private void HandleUpdateMultiEyeSplit(JsonElement p)
    {
        var s = _activeSplitPending;
        if (s == null) return;
        if (TryGetBool(p, "isSingleModeExpanded", out var exp)) s.IsSingleModeExpanded = exp;
        if (TryGetBool(p, "autoStripWhiteBackground", out var strip)) s.AutoStripWhiteBackground = strip;
        if (TryGetBool(p, "useOriginalSize", out var uos)) s.UseOriginalSize = uos;
        if (TryGetInt(p, "togglePairIndex", out var pidx))
        {
            var pair = s.PairCandidates.FirstOrDefault(x => x.PairIndex == pidx);
            if (pair != null) pair.IsSelected = !pair.IsSelected;
        }
        if (TryGetInt(p, "toggleCandidateIndex", out var cidx))
        {
            var cand = s.Candidates.FirstOrDefault(x => x.Index == cidx);
            if (cand != null) cand.IsSelected = !cand.IsSelected;
        }
        if (GetStr(p, "pairBatchOp") is { } pop)
        {
            foreach (var pair in s.PairCandidates)
                pair.IsSelected = pop == "all" || (pop == "recommended" && pair.IsRecommended);
        }
        if (GetStr(p, "singleBatchOp") is { } sop)
        {
            foreach (var c in s.Candidates)
                c.IsSelected = sop switch
                {
                    "all" => true,
                    "recommended" => c.IsRecommended,
                    "pairReps" => c.IsPairRepresentative,
                    _ => false
                };
        }
        SchedulePushState(immediate: true);
    }

    private void HandleResolveMultiEyeSplit(JsonElement p)
    {
        var s = _activeSplitPending;
        var tcs = _splitTcs;
        var kind = GetStr(p, "kind") ?? "cancel";
        MultiEyeSplitChoice? choice = null;

        if (s != null && kind != "cancel")
        {
            choice = kind switch
            {
                "pairs" => new MultiEyeSplitChoice(
                    MultiEyeSplitActionKind.Pairs,
                    s.PairCandidates.Where(x => x.IsSelected).Select(x => (x.LeftIndex, x.RightIndex)).ToList(),
                    [],
                    s.AutoStripWhiteBackground,
                    s.UseOriginalSize),
                "manualPairs" => BuildManualPairChoice(s),
                "singles" => new MultiEyeSplitChoice(
                    MultiEyeSplitActionKind.Singles,
                    [],
                    s.Candidates.Where(x => x.IsSelected).Select(x => x.Index).ToList(),
                    s.AutoStripWhiteBackground,
                    s.UseOriginalSize),
                "unsplit" => new MultiEyeSplitChoice(MultiEyeSplitActionKind.Unsplit, [], [], false, s.UseOriginalSize),
                _ => null
            };
        }

        if (s != null)
        {
            s.PropertyChanged -= OnModalVmChanged;
            foreach (var c in s.Candidates) c.PropertyChanged -= OnModalVmChanged;
            foreach (var pair in s.PairCandidates) pair.PropertyChanged -= OnModalVmChanged;
        }
        _activeSplitPending = null;
        _splitTcs = null;
        tcs?.TrySetResult(choice);
        SchedulePushState(immediate: true);
    }

    private static MultiEyeSplitChoice? BuildManualPairChoice(PendingMultiEyeSplit s)
    {
        var indices = s.Candidates.Where(c => c.IsSelected).Select(c => c.Index).ToList();
        if (indices.Count < 2 || indices.Count % 2 != 0) return null;
        var manualPairs = new List<(int, int)>(indices.Count / 2);
        for (var i = 0; i + 1 < indices.Count; i += 2)
            manualPairs.Add((indices[i], indices[i + 1]));
        return new MultiEyeSplitChoice(MultiEyeSplitActionKind.Pairs, manualPairs, [], s.AutoStripWhiteBackground, s.UseOriginalSize);
    }

    private async Task HandleExportCompleteActionAsync(WorkspaceViewModel ws, string action, string? customFileName = null)
    {
        var fb = _activeExportFeedback;
        switch (action)
        {
            case "open":
                if (fb != null) _shell.OpenWithSystemDefault(fb.FilePath);
                return;
            case "reveal":
                if (fb != null) _shell.RevealInFileManager(fb.FilePath);
                return;
            case "pickDir":
                await ws.PickExportDirectoryAsync();
                if (_activeExportComplete != null)
                    _activeExportComplete = _activeExportComplete with { TargetExportDirectory = ws.ExportDirectoryPath };
                SchedulePushState(immediate: true);
                return;
            case "saveDefault":
                if (fb != null) await ws.SaveExportToDefaultFolderAsync(fb, customFileName);
                break;
            case "saveAs":
                if (fb != null)
                {
                    var dest = await ws.SaveExportAsAsync(fb, customFileName);
                    if (string.IsNullOrWhiteSpace(dest)) return;
                }
                break;
        }

        _activeExportComplete = null;
        _activeExportFeedback = null;
        var tcs = _exportTcs;
        _exportTcs = null;
        tcs?.TrySetResult(action != "close");
        SchedulePushState(immediate: true);
    }

    private static StudioCatalogDto BuildCatalog() => new(
        StudioChoiceCatalog.PaperPresets.Select(o => new OptionDto<string>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.DisplayUnits.Select(o => new OptionDto<UnitType>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.ColorModes.Select(o => new OptionDto<OutputColorMode>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.ArrangementModes.Select(o => new OptionDto<ArrangementMode>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.UnitModes.Select(o => new OptionDto<LayoutUnitMode>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.FillStrategies.Select(o => new OptionDto<FillStrategy>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.MultiColorOrderModes.Select(o => new OptionDto<MultiColorOrderMode>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.CutLineStyles.Select(o => new OptionDto<CutLineStyle>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.DpiOptions.Select(o => new OptionDto<int>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.ShowcaseTemplates.Select(o => new OptionDto<ShowcaseTemplateStyle>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.WatermarkPositions.Select(o => new OptionDto<WatermarkPosition>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.ThemeModes.Select(o => new OptionDto<ThemeColorMode>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.UiStyles.Select(o => new OptionDto<DesktopUiThemeStyle>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.Densities.Select(o => new OptionDto<DesktopLayoutDensity>(o.Value, o.Label, o.Subtitle)).ToList(),
        StudioChoiceCatalog.EyeSizePresets.Select(p => new PresetSizeDto(p.DiameterMm, p.BaseDiameterMm, p.Label, p.ScaleHint)).ToList(),
        StudioChoiceCatalog.GetHighlightOverlayOptions().Select(o => new OptionDto<string>(o.Value, o.Label, o.Subtitle)).ToList());

    private static NameValueCollection ParseQuery(string query)
    {
        var nvc = new NameValueCollection();
        if (string.IsNullOrEmpty(query)) return nvc;
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq < 0) nvc[Uri.UnescapeDataString(part)] = "";
            else nvc[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return nvc;
    }

    private static CustomThemePalette ParseCustomPalettePayload(JsonElement payload, bool ensureId)
    {
        var rawId = GetStr(payload, "id");
        var id = string.IsNullOrWhiteSpace(rawId)
            ? (ensureId ? $"custom_{Guid.NewGuid():N}"[..15] : "live_custom")
            : rawId.Trim();
        var rawName = GetStr(payload, "name");
        var name = string.IsNullOrWhiteSpace(rawName) ? "自定义色盘" : rawName.Trim();
        var accent = NormalizeHexOrNull(GetStr(payload, "accentHex")) ?? "#5B5BD6";
        return new CustomThemePalette(
            id,
            name,
            accent,
            NormalizeHexOrNull(GetStr(payload, "stageLightHex")),
            NormalizeHexOrNull(GetStr(payload, "stageDarkHex")),
            NormalizeHexOrNull(GetStr(payload, "sidebarLightHex")),
            NormalizeHexOrNull(GetStr(payload, "sidebarDarkHex")));
    }

    private static string? NormalizeHexOrNull(string? raw) =>
        UiArgbColor.TryParseHex(raw, out var c) ? c.ToHexRgb() : null;

    private static string? GetStr(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static List<string> GetStrList(JsonElement e, string key)
    {
        var list = new List<string>();
        if (e.ValueKind == JsonValueKind.Object &&
            e.TryGetProperty(key, out var p) &&
            p.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in p.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                    list.Add(s);
            }
        }
        return list;
    }

    private static int GetInt(JsonElement e, string key, int def) =>
        TryGetInt(e, key, out var v) ? v : def;

    private static bool TryGetInt(JsonElement e, string key, out int value)
    {
        value = 0;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p))
        {
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out value)) return true;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d)) { value = (int)Math.Round(d); return true; }
        }
        return false;
    }

    private static double GetDouble(JsonElement e, string key, double def) =>
        TryGetDouble(e, key, out var v) ? v : def;

    private static bool TryGetDouble(JsonElement e, string key, out double value)
    {
        value = 0;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number)
            return p.TryGetDouble(out value);
        return false;
    }

    private static bool GetBool(JsonElement e, string key, bool def) =>
        TryGetBool(e, key, out var v) ? v : def;

    private static bool TryGetBool(JsonElement e, string key, out bool value)
    {
        value = false;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p))
        {
            if (p.ValueKind == JsonValueKind.True) { value = true; return true; }
            if (p.ValueKind == JsonValueKind.False) { value = false; return true; }
        }
        return false;
    }

    private static bool ParseBool(string? s, bool def) =>
        bool.TryParse(s, out var b) ? b : def;

    private static float ParseFloat(string? s, float def) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : def;

    private static QuickBatchExportFormat ParseQuickBatchFormat(string? raw, QuickBatchExportFormat fallback) =>
        !string.IsNullOrWhiteSpace(raw) && Enum.TryParse<QuickBatchExportFormat>(raw.Trim(), ignoreCase: true, out var parsed)
            ? parsed
            : fallback;

    private static IReadOnlyList<QuickBatchJobItem> ParseQuickBatchJobs(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("jobs", out var arr) ||
            arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<QuickBatchJobItem>();

        var list = new List<QuickBatchJobItem>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var id = GetStr(el, "id") ?? $"qb_{Guid.NewGuid().ToString("N")[..8]}";
            var sizes = new List<float>();
            if (el.TryGetProperty("sizesMm", out var sizesEl) && sizesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var sEl in sizesEl.EnumerateArray())
                {
                    if (sEl.ValueKind == JsonValueKind.Number && sEl.TryGetSingle(out var fv))
                        sizes.Add(fv);
                    else if (sEl.ValueKind == JsonValueKind.String &&
                             float.TryParse(sEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sv))
                        sizes.Add(sv);
                }
            }
            if (sizes.Count == 0) continue;

            var splitRaw = GetStr(el, "splitDirectionOverride");
            var split = !string.IsNullOrWhiteSpace(splitRaw) &&
                        Enum.TryParse<QuickBatchSplitOverride>(splitRaw.Trim(), ignoreCase: true, out var parsedSplit)
                ? parsedSplit
                : QuickBatchSplitOverride.FOLLOW_CURRENT;
            var enabled = GetBool(el, "enabled", true);
            var tagOverride = GetStr(el, "customTagOverride");
            List<int>? slotWeights = null;
            if (el.TryGetProperty("sizeWeightDeltas", out var swEl) && swEl.ValueKind == JsonValueKind.Array)
            {
                slotWeights = new List<int>();
                foreach (var item in swEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var iv))
                        slotWeights.Add(iv);
                    else
                        slotWeights.Add(0);
                }
            }
            var assetOverrides = ParseAssetWeightOverrideMap(el, "assetWeightDeltaOverrides");
            list.Add(new QuickBatchJobItem(
                id,
                sizes,
                split,
                enabled,
                string.IsNullOrWhiteSpace(tagOverride) ? null : tagOverride.Trim(),
                slotWeights,
                assetOverrides));
        }
        return LumiIris.Core.Layout.QuickBatchExportPlanner.NormalizeJobs(list);
    }

    private static IReadOnlyDictionary<string, int>? ParseAssetWeightOverrideMap(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object ||
            !parent.TryGetProperty(propertyName, out var obj) ||
            obj.ValueKind != JsonValueKind.Object)
            return null;

        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var iv))
                map[prop.Name] = Math.Clamp(iv, EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);
        }
        return map.Count > 0 ? map : null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer?.Dispose();
        CancelPsdModal();
        CancelSplitModal();
        _quickImportTcs?.TrySetResult(false);
        _batchResizeTcs?.TrySetResult(null);
        _assetEditTcs?.TrySetResult(false);
        _exportTcs?.TrySetResult(false);
    }
}
