using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace LumiIris.Core.Models;

public enum ThemeColorMode
{
    SYSTEM,
    LIGHT,
    PRO_DARK
}

public enum DesktopUiThemeStyle
{
    REUI,
    CLAUDE_CODE,
    ANTIGRAVITY,
    CODEX
}

public enum DesktopLayoutDensity
{
    COZY,
    COMPACT
}

public readonly record struct UiArgbColor(byte A, byte R, byte G, byte B)
{
    public static UiArgbColor FromArgb(int argb)
    {
        var u = unchecked((uint)argb);
        return new UiArgbColor((byte)(u >> 24), (byte)(u >> 16), (byte)(u >> 8), (byte)u);
    }

    public static UiArgbColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);

    public int ToArgb() => unchecked((int)(((uint)A << 24) | ((uint)R << 16) | ((uint)G << 8) | B));

    public string ToHexRgb() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? hex, out UiArgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 6 &&
            byte.TryParse(s[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(s[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(s[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            color = new UiArgbColor(255, r, g, b);
            return true;
        }
        return false;
    }
}

public static class UiThemeLabels
{
    public static string DisplayName(this ThemeColorMode mode) => mode switch
    {
        ThemeColorMode.SYSTEM => "跟随系统",
        ThemeColorMode.LIGHT => "明亮工作室",
        ThemeColorMode.PRO_DARK => "暗房专业模式",
        _ => "暗房专业模式"
    };

    public static string DisplayName(this DesktopUiThemeStyle style) => style switch
    {
        DesktopUiThemeStyle.REUI => "REUI 极简",
        DesktopUiThemeStyle.CLAUDE_CODE => "Claude Code",
        DesktopUiThemeStyle.ANTIGRAVITY => "反重力 Antigravity",
        DesktopUiThemeStyle.CODEX => "Codex 素雅",
        _ => "反重力 Antigravity"
    };

    public static string DisplayName(this DesktopLayoutDensity density) => density switch
    {
        DesktopLayoutDensity.COZY => "标准工作台",
        DesktopLayoutDensity.COMPACT => "紧凑高密度",
        _ => "标准工作台"
    };
}

public static class DesktopReleaseDefaults
{
    public const string GiteeRepoUrl = "https://gitee.com/wanoujj/lumiiris-desktop-releases";
    public const string GitHubFallbackRepoUrl = "https://github.com/SuRanHF/lumiiris-desktop-releases";
    public const string Cloud189ShareUrl = "https://cloud.189.cn/web/share?code=NRfquinUjm6r";
    public const string Cloud189AccessCode = "9tv6";

    public static bool IsLegacyCloud189Url(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.Contains("yyuMzu2euaIr", StringComparison.OrdinalIgnoreCase);

    public static bool IsLegacyMobileRepoUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var norm = url.Trim()
            .Replace("https://", "", StringComparison.OrdinalIgnoreCase)
            .Replace("http://", "", StringComparison.OrdinalIgnoreCase)
            .TrimEnd('/');
        if (norm.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            norm = norm[..^4];
        norm = norm.ToLowerInvariant();
        return norm == "gitee.com/wanoujj/lumiiris-releases" ||
               norm == "github.com/suranhf/lumiiris-releases";
    }
}

public sealed record CustomThemePalette(
    string Id,
    string Name,
    string AccentHex,
    string? StageLightHex = null,
    string? StageDarkHex = null,
    string? SidebarLightHex = null,
    string? SidebarDarkHex = null
);

public enum QuickBatchExportFormat
{
    PSD,
    PNG,
    PDF
}

public enum QuickBatchSplitOverride
{
    FOLLOW_CURRENT,
    TOP_BOTTOM,
    LEFT_RIGHT
}

public sealed record QuickBatchJobItem(
    string Id,
    IReadOnlyList<float> SizesMm,
    QuickBatchSplitOverride SplitDirectionOverride = QuickBatchSplitOverride.FOLLOW_CURRENT,
    bool Enabled = true,
    string? CustomTagOverride = null,
    IReadOnlyList<int>? SizeWeightDeltas = null,
    IReadOnlyDictionary<string, int>? AssetWeightDeltaOverrides = null
)
{
    public int EffectiveSizeWeightDelta(int slotIndex)
    {
        if (SizeWeightDeltas == null || slotIndex < 0 || slotIndex >= SizeWeightDeltas.Count)
            return 0;
        return Math.Clamp(SizeWeightDeltas[slotIndex], EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);
    }
}

public sealed record QuickBatchExportPreset(
    string Id,
    string Name,
    QuickBatchExportFormat Format = QuickBatchExportFormat.PSD,
    IReadOnlyList<QuickBatchJobItem>? Jobs = null,
    long UpdatedAtEpochMs = 0L
)
{
    [JsonIgnore] public IReadOnlyList<QuickBatchJobItem> EffectiveJobs => Jobs ?? Array.Empty<QuickBatchJobItem>();
}

public sealed record AppPreferencesModel(
    ThemeColorMode ColorMode = ThemeColorMode.PRO_DARK,
    DesktopLayoutDensity LayoutDensity = DesktopLayoutDensity.COZY,
    string ServerBaseUrl = DesktopReleaseDefaults.GiteeRepoUrl,
    string FallbackDownloadUrl = DesktopReleaseDefaults.Cloud189ShareUrl,
    bool AutoCheckUpdateOnLaunch = true,
    bool EnableBackgroundNoticeSync = true,
    int LastSeenNoticeVersion = 0,
    IReadOnlySet<string>? DismissedNoticeIds = null,
    ShowcaseConfig? SavedShowcaseConfig = null,
    bool DesktopShortcutInitialized = false,
    bool MigratedDefaultTransparentPaper = false,
    DesktopUiThemeStyle UiStyle = DesktopUiThemeStyle.ANTIGRAVITY,
    bool CustomPaletteEnabled = false,
    CustomThemePalette? ActiveCustomPalette = null,
    IReadOnlyList<CustomThemePalette>? SavedCustomPalettes = null,
    bool ImportOriginalSizeByDefault = false,
    string? CustomExportDirectory = null,
    ExportNamingConfig? ExportNaming = null,
    bool DirectSaveExportWithoutPrompt = true,
    bool AutoOpenFolderAfterExport = false,
    QuickBatchExportFormat LastQuickBatchFormat = QuickBatchExportFormat.PSD,
    IReadOnlyList<QuickBatchJobItem>? LastQuickBatchJobs = null,
    IReadOnlyList<QuickBatchExportPreset>? SavedQuickBatchPresets = null
)
{
    [JsonIgnore] public IReadOnlySet<string> EffectiveDismissedNoticeIds => DismissedNoticeIds ?? new HashSet<string>();
    [JsonIgnore] public IReadOnlyList<CustomThemePalette> EffectiveSavedCustomPalettes => SavedCustomPalettes ?? Array.Empty<CustomThemePalette>();
    [JsonIgnore] public ExportNamingConfig EffectiveExportNaming => ExportNaming ?? new ExportNamingConfig();
    [JsonIgnore] public IReadOnlyList<QuickBatchExportPreset> EffectiveSavedQuickBatchPresets => SavedQuickBatchPresets ?? Array.Empty<QuickBatchExportPreset>();
}

public sealed record AppVersionInfo(
    int VersionCode,
    string VersionName,
    int MinSupportedVersionCode = 1,
    bool ForceUpdate = false,
    string Changelog = "",
    string ApkUrl = "",
    string WindowsInstallerUrl = "",
    string FallbackWindowsUrl = "",
    string ExternalPageUrl = "",
    string AccessCode = "",
    string MacDmgUrl = "",
    string Sha256 = "",
    long FileSizeBytes = 0L,
    string PublishedAt = ""
)
{
    public bool HasDesktopPackage() =>
        !string.IsNullOrWhiteSpace(WindowsInstallerUrl) ||
        !string.IsNullOrWhiteSpace(FallbackWindowsUrl) ||
        !string.IsNullOrWhiteSpace(ExternalPageUrl) ||
        !string.IsNullOrWhiteSpace(MacDmgUrl);

    public string PreferredDesktopUrl(bool isMacOs) =>
        isMacOs
            ? (string.IsNullOrWhiteSpace(MacDmgUrl) ? "" : MacDmgUrl)
            : (!string.IsNullOrWhiteSpace(WindowsInstallerUrl) ? WindowsInstallerUrl : FallbackWindowsUrl);

    public string PreferredExternalLink(string? fallbackDefault = null) =>
        !string.IsNullOrWhiteSpace(ExternalPageUrl) ? ExternalPageUrl.Trim() :
        !string.IsNullOrWhiteSpace(FallbackWindowsUrl) ? FallbackWindowsUrl.Trim() :
        (fallbackDefault ?? DesktopReleaseDefaults.Cloud189ShareUrl);
}

public sealed record InAppNotice(
    string Id,
    string Title,
    string Body,
    string Priority = "NORMAL",
    string? ActionLabel = null,
    string? ActionUrl = null,
    bool ShowAsModalOnStartup = false,
    string PublishedAt = "",
    string? ExpiresAt = null
);

public sealed record RemoteResourcePack(
    string Id,
    string Name,
    string Type,
    string Description,
    int Version = 1,
    string DownloadUrl = "",
    string? PreviewUrl = null,
    string Sha256 = "",
    long FileSizeBytes = 0L
);

public sealed record LayoutPresetTemplate(
    string Id,
    string Name,
    string Description = "",
    long CreatedAtEpochMs = 0L,
    LayoutConfig? Config = null,
    string? ExportTag = null,
    string? ExportNameTemplate = null,
    string? ExportDirectoryOverride = null
);

public sealed record IrisProject(
    string Id,
    string Name,
    long CreatedAtEpochMs,
    long UpdatedAtEpochMs,
    LayoutConfig? Config = null,
    IReadOnlyList<EyeAsset>? Assets = null,
    LayoutPlan? Plan = null
)
{
    [JsonIgnore] public LayoutConfig EffectiveConfig => Config ?? new LayoutConfig();
    [JsonIgnore] public IReadOnlyList<EyeAsset> EffectiveAssets => Assets ?? Array.Empty<EyeAsset>();
    [JsonIgnore] public LayoutPlan EffectivePlan => Plan ?? new LayoutPlan();
}

public sealed record EyeLibraryEntry(
    string Id,
    string Name,
    string Code = "#01",
    string GroupName = "默认眼珠库",
    EyeSourceType SourceType = EyeSourceType.IMAGE,
    string LocalBitmapPath = "",
    string? PairedRightBitmapPath = null,
    int OriginalWidthPx = 1000,
    int OriginalHeightPx = 1000,
    float NominalDiameterMm = 14.0f,
    float VerticalContentRatio = 1.0f,
    float TargetWidthMm = 14.0f,
    float TargetHeightMm = 14.0f,
    bool LockAspectRatio = true,
    float IrisRatio = 0.52f,
    float SourceDpi = 0f,
    bool CircularCrop = false,
    ColorAdjustment? ColorAdjustment = null,
    WhiteBgRemovalConfig? WhiteBgRemoval = null,
    OverlayConfig? Overlay = null,
    bool? EyeBaseEnabledOverride = null,
    float? EyeBaseDiameterMmOverride = null,
    long CreatedAtEpochMs = 0L,
    long UpdatedAtEpochMs = 0L,
    string? ColorFamilyId = null,
    string? ColorFamilyName = null,
    string? ColorFamilyHex = null,
    string? SourceIccProfilePath = null
)
{
    [JsonIgnore] public bool IsPairedAsset => !string.IsNullOrWhiteSpace(PairedRightBitmapPath);
    [JsonIgnore] public string EffectiveGroupName => string.IsNullOrWhiteSpace(GroupName) ? "默认眼珠库" : GroupName.Trim();
    [JsonIgnore] public float OriginalPhysicalHeightMm => Math.Clamp(
        (float)(Math.Max(1, OriginalHeightPx) * 25.4 / (SourceDpi > 1f ? SourceDpi : 300f)) * Math.Clamp(VerticalContentRatio, 0.25f, 1.0f),
        1f, 200f);
}

public sealed record EyeLibraryManifest(
    IReadOnlyList<EyeLibraryEntry>? Entries = null
)
{
    [JsonIgnore] public IReadOnlyList<EyeLibraryEntry> EffectiveEntries => Entries ?? Array.Empty<EyeLibraryEntry>();
}

public static class DesktopStoragePaths
{
    public static bool IsMacOs => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public static string AppDataDir
    {
        get
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir)) baseDir = ".";
            var dir = Path.Combine(baseDir, "LumiIrisStudio");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string CacheDir
    {
        get
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir)) baseDir = ".";
            var dir = Path.Combine(baseDir, "LumiIrisStudio");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string RemoteOverlaysDir => EnsureDir(Path.Combine(AppDataDir, "remote_overlays"));
    public static string WatermarksDir => EnsureDir(Path.Combine(AppDataDir, "watermarks"));
    public static string IccProfilesDir => EnsureDir(Path.Combine(AppDataDir, "icc_profiles"));
    public static string ExportsCacheDir => EnsureDir(Path.Combine(CacheDir, "exports"));
    public static string PsdTempDir => EnsureDir(Path.Combine(CacheDir, "psd_imports"));
    public static string PsdThumbsDir => EnsureDir(Path.Combine(CacheDir, "psd_thumbs"));
    public static string UpdateDownloadsDir => EnsureDir(Path.Combine(CacheDir, "updates"));

    public static string DefaultDesktopExportDir
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(docs))
                docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return EnsureDir(Path.Combine(docs, "LumiIris Exports"));
        }
    }

    public static string ResolveExportDirectory(string? customDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            var trimmed = customDirectory.Trim();
            try
            {
                Directory.CreateDirectory(trimmed);
                if (Directory.Exists(trimmed))
                    return trimmed;
            }
            catch
            {
                // Fall back to default Documents\LumiIris Exports when custom path is unavailable
            }
        }
        return DefaultDesktopExportDir;
    }

    private static string EnsureDir(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
