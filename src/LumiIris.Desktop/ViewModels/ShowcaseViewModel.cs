using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LumiIris.Core.Imaging;
using LumiIris.Core.Models;
using LumiIris.Desktop.Services;

namespace LumiIris.Desktop.ViewModels;

public sealed partial class ShowcaseViewModel : ViewModelBase
{
    private readonly WorkspaceViewModel _workspace;
    private readonly DesktopShellService _shellService;
    private bool _suppressSync;

    public WorkspaceViewModel Workspace => _workspace;
    private ShowcaseConfig Sc => _workspace.Config.EffectiveShowcaseConfig;

    public ShowcaseTemplateStyle TemplateStyle
    {
        get => Sc.TemplateStyle;
        set { if (!_suppressSync && Sc.TemplateStyle != value) Update(s => s with { TemplateStyle = value }); }
    }

    public int Columns
    {
        get => Sc.Columns;
        set { if (!_suppressSync) Update(s => s with { Columns = Math.Clamp(value, 1, 8) }); }
    }

    public double CardPaddingMm
    {
        get => Sc.CardPaddingMm;
        set { if (!_suppressSync) Update(s => s with { CardPaddingMm = Math.Clamp((float)value, 2f, 24f) }); }
    }

    public double ItemSpacingMm
    {
        get => Sc.ItemSpacingMm;
        set { if (!_suppressSync) Update(s => s with { ItemSpacingMm = Math.Clamp((float)value, 2f, 24f) }); }
    }

    public double CornerRadiusMm
    {
        get => Sc.CornerRadiusMm;
        set { if (!_suppressSync) Update(s => s with { CornerRadiusMm = Math.Clamp((float)value, 0f, 18f) }); }
    }

    public bool ShadowEnabled
    {
        get => Sc.ShadowEnabled;
        set { if (!_suppressSync && Sc.ShadowEnabled != value) Update(s => s with { ShadowEnabled = value }); }
    }

    public bool ShowItemCode
    {
        get => Sc.ShowItemCode;
        set { if (!_suppressSync && Sc.ShowItemCode != value) Update(s => s with { ShowItemCode = value }); }
    }

    public bool ShowSizeBadge
    {
        get => Sc.ShowSizeBadge;
        set { if (!_suppressSync && Sc.ShowSizeBadge != value) Update(s => s with { ShowSizeBadge = value }); }
    }

    public string HeaderTitle
    {
        get => Sc.HeaderTitle;
        set { if (!_suppressSync && Sc.HeaderTitle != value) Update(s => s with { HeaderTitle = value }); }
    }

    public string Subtitle
    {
        get => Sc.Subtitle;
        set { if (!_suppressSync && Sc.Subtitle != value) Update(s => s with { Subtitle = value }); }
    }

    public bool WatermarkEnabled
    {
        get => Sc.WatermarkEnabled;
        set { if (!_suppressSync && Sc.WatermarkEnabled != value) Update(s => s with { WatermarkEnabled = value }); }
    }

    public string WatermarkText
    {
        get => Sc.WatermarkText;
        set { if (!_suppressSync && Sc.WatermarkText != value) Update(s => s with { WatermarkText = value }); }
    }

    public WatermarkPosition WatermarkPosition
    {
        get => Sc.WatermarkPosition;
        set { if (!_suppressSync && Sc.WatermarkPosition != value) Update(s => s with { WatermarkPosition = value }); }
    }

    public double WatermarkOpacity
    {
        get => Sc.WatermarkOpacity;
        set { if (!_suppressSync) Update(s => s with { WatermarkOpacity = Math.Clamp((float)value, 0.05f, 1f) }); }
    }

    public double WatermarkDensity
    {
        get => Sc.WatermarkDensity;
        set { if (!_suppressSync) Update(s => s with { WatermarkDensity = Math.Clamp((float)value, 0.4f, 2.6f) }); }
    }

    public double WatermarkScale
    {
        get => Sc.WatermarkScale;
        set { if (!_suppressSync) Update(s => s with { WatermarkScale = Math.Clamp((float)value, 0.5f, 2.5f) }); }
    }

    public double WatermarkAngleDeg
    {
        get => Sc.WatermarkAngleDeg;
        set { if (!_suppressSync) Update(s => s with { WatermarkAngleDeg = Math.Clamp((float)value, -65f, 65f) }); }
    }

    public string? WatermarkCustomImagePath => Sc.WatermarkCustomImagePath;
    public bool HasCustomWatermarkImage => !string.IsNullOrWhiteSpace(Sc.WatermarkCustomImagePath);

    public UiArgbColor BackgroundColor
    {
        get => UiArgbColor.FromArgb(Sc.BackgroundColorArgb);
        set
        {
            if (_suppressSync) return;
            var argb = value.ToArgb();
            if (Sc.BackgroundColorArgb != argb) Update(s => s with { BackgroundColorArgb = argb });
        }
    }

    public string BackgroundColorHex
    {
        get => BackgroundColor.ToHexRgb();
        set { if (!_suppressSync && UiArgbColor.TryParseHex(value, out var c)) BackgroundColor = c; }
    }

    public UiArgbColor CardColor
    {
        get => UiArgbColor.FromArgb(Sc.CardColorArgb);
        set
        {
            if (_suppressSync) return;
            var argb = value.ToArgb();
            if (Sc.CardColorArgb != argb) Update(s => s with { CardColorArgb = argb });
        }
    }

    public string CardColorHex
    {
        get => CardColor.ToHexRgb();
        set { if (!_suppressSync && UiArgbColor.TryParseHex(value, out var c)) CardColor = c; }
    }

    public int ExportWidthPx
    {
        get => Sc.ExportWidthPx;
        set { if (!_suppressSync) Update(s => s with { ExportWidthPx = Math.Clamp(value, 1200, 6000) }); }
    }

    public string PlanSummary =>
        $"画布 {Workspace.ShowcasePlan.WidthPx}×{Workspace.ShowcasePlan.HeightPx}px · {Workspace.ShowcasePlan.Columns} 列 · {Workspace.ShowcasePlan.Cards.Count} 张卡片";

    public bool IsGridCardTemplate { get => TemplateStyle == ShowcaseTemplateStyle.GRID_CARD; set { if (!_suppressSync && value) TemplateStyle = ShowcaseTemplateStyle.GRID_CARD; } }
    public bool IsColorChartTemplate { get => TemplateStyle == ShowcaseTemplateStyle.COLOR_CHART; set { if (!_suppressSync && value) TemplateStyle = ShowcaseTemplateStyle.COLOR_CHART; } }
    public bool IsDetailLongTemplate { get => TemplateStyle == ShowcaseTemplateStyle.DETAIL_LONG; set { if (!_suppressSync && value) TemplateStyle = ShowcaseTemplateStyle.DETAIL_LONG; } }

    public bool IsWmBottomRight { get => WatermarkPosition == WatermarkPosition.BOTTOM_RIGHT; set { if (!_suppressSync && value) WatermarkPosition = WatermarkPosition.BOTTOM_RIGHT; } }
    public bool IsWmBottomCenter { get => WatermarkPosition == WatermarkPosition.BOTTOM_CENTER; set { if (!_suppressSync && value) WatermarkPosition = WatermarkPosition.BOTTOM_CENTER; } }
    public bool IsWmTiled { get => WatermarkPosition == WatermarkPosition.TILED; set { if (!_suppressSync && value) WatermarkPosition = WatermarkPosition.TILED; } }

    public bool IsExport2400 { get => ExportWidthPx < 3000; set { if (!_suppressSync && value) ExportWidthPx = 2400; } }
    public bool IsExport3600 { get => ExportWidthPx is >= 3000 and < 4200; set { if (!_suppressSync && value) ExportWidthPx = 3600; } }
    public bool IsExport4800 { get => ExportWidthPx >= 4200; set { if (!_suppressSync && value) ExportWidthPx = 4800; } }

    public bool IsShowcaseRgb { get => _workspace.IsRgbMode; set { if (!_suppressSync && value) _workspace.IsRgbMode = true; } }
    public bool IsShowcaseCmyk { get => _workspace.IsCmykMode; set { if (!_suppressSync && value) _workspace.IsCmykMode = true; } }

    [RelayCommand]
    public void SetWatermarkText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Update(s => s with { WatermarkEnabled = true, WatermarkText = text });
    }

    [RelayCommand]
    public void ApplyWatermarkDensityPreset(string presetKey)
    {
        var d = presetKey switch
        {
            "sparse" => 0.65f,
            "medium" => 1.0f,
            "dense" => 1.55f,
            "ultra" => 2.2f,
            _ => 1.0f
        };
        Update(s => s with
        {
            WatermarkEnabled = true,
            WatermarkPosition = WatermarkPosition.TILED,
            WatermarkDensity = d
        });
    }

    [RelayCommand]
    public void ApplyThemePreset(string presetKey)
    {
        switch (presetKey)
        {
            case "light":
                Update(s => s with { BackgroundColorArgb = unchecked((int)0xFFF3F4F6), CardColorArgb = unchecked((int)0xFFFFFFFF) });
                break;
            case "rose":
                Update(s => s with { BackgroundColorArgb = unchecked((int)0xFFFDF2F8), CardColorArgb = unchecked((int)0xFFFFFFFF) });
                break;
            case "mint":
                Update(s => s with { BackgroundColorArgb = unchecked((int)0xFFECFDF5), CardColorArgb = unchecked((int)0xFFFFFFFF) });
                break;
            case "dark":
                Update(s => s with { BackgroundColorArgb = unchecked((int)0xFF141720), CardColorArgb = unchecked((int)0xFF1E2230) });
                break;
        }
    }

    public ShowcaseViewModel(WorkspaceViewModel workspace, DesktopShellService shellService)
    {
        _workspace = workspace;
        _shellService = shellService;
        _workspace.StateChanged += NotifyAll;
    }

    [RelayCommand]
    public async Task PickWatermarkImageAsync()
    {
        var path = await _shellService.PickSingleImageAsync("选择水印 / 工作室 Logo PNG");
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var dest = Path.Combine(DesktopStoragePaths.WatermarksDir, $"wm_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.png");
            await Task.Run(() =>
            {
                using var bmp = SkiaBitmapCodec.DecodeFile(path, 1024);
                if (bmp != null) SkiaBitmapCodec.SaveBitmapAsPng(bmp, dest);
            });
            if (File.Exists(dest))
                Update(s => s with { WatermarkEnabled = true, WatermarkCustomImagePath = dest });
        }
        catch (Exception ex)
        {
            _workspace.StatusMessage = $"水印读取失败: {ex.Message}";
        }
    }

    [RelayCommand]
    public void ClearWatermarkImage()
    {
        Update(s => s with { WatermarkCustomImagePath = null });
    }

    [RelayCommand]
    public Task ExportShowcasePngAsync() => _workspace.ExportShowcasePngAsync();

    [RelayCommand]
    public Task ExportShowcasePsdAsync() => _workspace.ExportShowcasePsdAsync();

    private void Update(Func<ShowcaseConfig, ShowcaseConfig> transform)
    {
        _workspace.UpdateShowcaseConfig(transform);
        NotifyAll();
    }

    private void NotifyAll()
    {
        _suppressSync = true;
        try
        {
            OnPropertyChanged(nameof(TemplateStyle));
            OnPropertyChanged(nameof(Columns));
            OnPropertyChanged(nameof(CardPaddingMm));
            OnPropertyChanged(nameof(ItemSpacingMm));
            OnPropertyChanged(nameof(CornerRadiusMm));
            OnPropertyChanged(nameof(ShadowEnabled));
            OnPropertyChanged(nameof(ShowItemCode));
            OnPropertyChanged(nameof(ShowSizeBadge));
            OnPropertyChanged(nameof(HeaderTitle));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(WatermarkEnabled));
            OnPropertyChanged(nameof(WatermarkText));
            OnPropertyChanged(nameof(WatermarkPosition));
            OnPropertyChanged(nameof(WatermarkOpacity));
            OnPropertyChanged(nameof(WatermarkDensity));
            OnPropertyChanged(nameof(WatermarkScale));
            OnPropertyChanged(nameof(WatermarkAngleDeg));
            OnPropertyChanged(nameof(WatermarkCustomImagePath));
            OnPropertyChanged(nameof(HasCustomWatermarkImage));
            OnPropertyChanged(nameof(BackgroundColor));
            OnPropertyChanged(nameof(BackgroundColorHex));
            OnPropertyChanged(nameof(CardColor));
            OnPropertyChanged(nameof(CardColorHex));
            OnPropertyChanged(nameof(ExportWidthPx));
            OnPropertyChanged(nameof(PlanSummary));
            OnPropertyChanged(nameof(IsGridCardTemplate));
            OnPropertyChanged(nameof(IsColorChartTemplate));
            OnPropertyChanged(nameof(IsDetailLongTemplate));
            OnPropertyChanged(nameof(IsWmBottomRight));
            OnPropertyChanged(nameof(IsWmBottomCenter));
            OnPropertyChanged(nameof(IsWmTiled));
            OnPropertyChanged(nameof(IsExport2400));
            OnPropertyChanged(nameof(IsExport3600));
            OnPropertyChanged(nameof(IsExport4800));
            OnPropertyChanged(nameof(IsShowcaseRgb));
            OnPropertyChanged(nameof(IsShowcaseCmyk));
        }
        finally
        {
            _suppressSync = false;
        }
    }
}
