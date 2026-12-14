using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiIris.Core.Models;
using LumiIris.Core.Remote;
using LumiIris.Core.Storage;
using LumiIris.Desktop.Services;

namespace LumiIris.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly PreferencesStore _prefs;
    private readonly ProjectRepository _projectRepo;
    private readonly DesktopUpdateClient _updateClient;
    private readonly DesktopShellService _shellService;
    private readonly WorkspaceViewModel _workspace;
    private readonly Action<ThemeColorMode> _applyTheme;
    private readonly Action<DesktopUiThemeStyle> _applyUiStyle;

    [ObservableProperty] private ThemeColorMode _colorMode;
    [ObservableProperty] private DesktopUiThemeStyle _uiStyle;
    [ObservableProperty] private DesktopLayoutDensity _layoutDensity;
    [ObservableProperty] private bool _autoCheckUpdateOnLaunch;
    [ObservableProperty] private bool _developerModeEnabled;
    [ObservableProperty] private string _serverBaseUrl;
    [ObservableProperty] private string _fallbackDownloadUrl;
    [ObservableProperty] private string _serverStatusText = "默认更新源：Gitee（失败时改走备用/天翼云盘链接）";
    [ObservableProperty] private bool _isCheckingUpdate;
    [ObservableProperty] private bool _isDownloadingUpdate;
    [ObservableProperty] private int _downloadProgressPercent;
    [ObservableProperty] private string _updateStatusText = "默认走 Gitee 独立检查更新，若失败可直接走天翼云盘 / 备用链接下载";
    [ObservableProperty] private AppVersionInfo? _availableUpdate;
    [ObservableProperty] private bool _forceUpdateRequired;
    [ObservableProperty] private bool _showFallbackLinkPrompt;
    [ObservableProperty] private string _shortcutStatusText = BuildInitialShortcutStatus();

    public bool IsWindowsPlatform => DesktopStoragePaths.IsWindows;
    public bool CanInstallToLocalPrograms =>
        DesktopStoragePaths.IsWindows &&
        WindowsShortcutHelper.IsSingleFileExecutable(Environment.ProcessPath) &&
        !WindowsShortcutHelper.IsRunningFromInstalledDir(Environment.ProcessPath);

    private static string BuildInitialShortcutStatus()
    {
        if (!DesktopStoragePaths.IsWindows) return "";
        return File.Exists(WindowsShortcutHelper.DesktopShortcutPath)
            ? $"桌面快捷方式已就绪：{WindowsShortcutHelper.DesktopShortcutPath}"
            : "尚未检测到桌面快捷方式（首次运行标准单文件时自动生成，或点击右侧按钮手动创建）";
    }

    public ObservableCollection<ProjectSummaryViewModel> SavedProjects { get; } = [];
    public ObservableCollection<InAppNotice> Notices { get; } = [];
    public ObservableCollection<RemoteResourcePack> RemotePacks { get; } = [];

    public int CurrentVersionCode
    {
        get
        {
            var ver = typeof(SettingsViewModel).Assembly.GetName().Version;
            return ver != null ? ver.Major * 100 + ver.Minor * 10 + Math.Max(0, ver.Build) : 136;
        }
    }
    public string CurrentVersionName
    {
        get
        {
            var ver = typeof(SettingsViewModel).Assembly.GetName().Version;
            return ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.3.6";
        }
    }

    public string CurrentPlatformLabel => DesktopStoragePaths.IsMacOs ? "macOS 桌面端" : "Windows 桌面端 (WebView2 + Skia Core)";
    public string IsolatedUpdateRepoHint => $"独立 Gitee 发布通道：{DesktopReleaseDefaults.GiteeRepoUrl}（备用网盘提取码 {DesktopReleaseDefaults.Cloud189AccessCode}）";
    public string ExportDirectoryPath => DesktopStoragePaths.ResolveExportDirectory(_prefs.Current.CustomExportDirectory);
    public bool IsCustomExportDirectory => !string.IsNullOrWhiteSpace(_prefs.Current.CustomExportDirectory);
    public bool DirectSaveExportWithoutPrompt
    {
        get => _workspace.DirectSaveExportWithoutPrompt;
        set
        {
            _workspace.DirectSaveExportWithoutPrompt = value;
            OnPropertyChanged(nameof(DirectSaveExportWithoutPrompt));
        }
    }
    public bool AutoOpenFolderAfterExport
    {
        get => _workspace.AutoOpenFolderAfterExport;
        set
        {
            _workspace.AutoOpenFolderAfterExport = value;
            OnPropertyChanged(nameof(AutoOpenFolderAfterExport));
        }
    }

    public event Action<InAppNotice>? ActiveBannerNoticeChanged;

    public SettingsViewModel(
        PreferencesStore prefs,
        ProjectRepository projectRepo,
        DesktopUpdateClient updateClient,
        DesktopShellService shellService,
        WorkspaceViewModel workspace,
        Action<ThemeColorMode> applyTheme,
        Action<DesktopUiThemeStyle>? applyUiStyle = null)
    {
        _prefs = prefs;
        _projectRepo = projectRepo;
        _updateClient = updateClient;
        _shellService = shellService;
        _workspace = workspace;
        _applyTheme = applyTheme;
        _applyUiStyle = applyUiStyle ?? (_ => { });

        var cur = prefs.Current;
        _colorMode = cur.ColorMode;
        _uiStyle = cur.UiStyle;
        _workspace.ExportSettingsChanged += () =>
        {
            OnPropertyChanged(nameof(ExportDirectoryPath));
            OnPropertyChanged(nameof(IsCustomExportDirectory));
            OnPropertyChanged(nameof(DirectSaveExportWithoutPrompt));
            OnPropertyChanged(nameof(AutoOpenFolderAfterExport));
        };
        _layoutDensity = cur.LayoutDensity;
        _autoCheckUpdateOnLaunch = cur.AutoCheckUpdateOnLaunch;
        _serverBaseUrl = cur.ServerBaseUrl;
        _fallbackDownloadUrl = cur.FallbackDownloadUrl;
    }

    partial void OnColorModeChanged(ThemeColorMode value)
    {
        _prefs.Update(p => p with { ColorMode = value });
        _applyTheme(value);
    }

    partial void OnUiStyleChanged(DesktopUiThemeStyle value)
    {
        _prefs.Update(p => p with { UiStyle = value });
        _applyUiStyle(value);
    }

    partial void OnLayoutDensityChanged(DesktopLayoutDensity value)
    {
        _prefs.Update(p => p with { LayoutDensity = value });
    }

    public bool CustomPaletteEnabled => _prefs.Current.CustomPaletteEnabled;
    public CustomThemePalette? ActiveCustomPalette => _prefs.Current.ActiveCustomPalette;
    public IReadOnlyList<CustomThemePalette> SavedCustomPalettes => _prefs.Current.EffectiveSavedCustomPalettes;

    private void NotifyCustomPaletteChanged()
    {
        OnPropertyChanged(nameof(CustomPaletteEnabled));
        OnPropertyChanged(nameof(ActiveCustomPalette));
        OnPropertyChanged(nameof(SavedCustomPalettes));
        _applyUiStyle(UiStyle);
    }

    public void ApplyCustomPalette(CustomThemePalette palette)
    {
        _prefs.Update(p => p with
        {
            CustomPaletteEnabled = true,
            ActiveCustomPalette = palette
        });
        NotifyCustomPaletteChanged();
    }

    public void ResetCustomPalette()
    {
        _prefs.Update(p => p with { CustomPaletteEnabled = false });
        NotifyCustomPaletteChanged();
    }

    public void SaveCustomPalette(CustomThemePalette palette)
    {
        var id = string.IsNullOrWhiteSpace(palette.Id)
            ? $"custom_{Guid.NewGuid():N}"[..15]
            : palette.Id.Trim();
        var name = string.IsNullOrWhiteSpace(palette.Name) ? "自定义色盘" : palette.Name.Trim();
        var saved = palette with { Id = id, Name = name };
        _prefs.Update(p =>
        {
            var list = p.EffectiveSavedCustomPalettes
                .Where(x => !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
                .Prepend(saved)
                .Take(24)
                .ToList();
            return p with
            {
                CustomPaletteEnabled = true,
                ActiveCustomPalette = saved,
                SavedCustomPalettes = list
            };
        });
        NotifyCustomPaletteChanged();
    }

    public void DeleteCustomPalette(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _prefs.Update(p =>
        {
            var list = p.EffectiveSavedCustomPalettes
                .Where(x => !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var clearActive = p.ActiveCustomPalette != null &&
                              string.Equals(p.ActiveCustomPalette.Id, id, StringComparison.OrdinalIgnoreCase);
            return p with
            {
                SavedCustomPalettes = list,
                CustomPaletteEnabled = clearActive ? false : p.CustomPaletteEnabled,
                ActiveCustomPalette = clearActive ? null : p.ActiveCustomPalette
            };
        });
        NotifyCustomPaletteChanged();
    }

    partial void OnAutoCheckUpdateOnLaunchChanged(bool value)
    {
        _prefs.Update(p => p with { AutoCheckUpdateOnLaunch = value });
    }

    public async Task RefreshSavedProjectsAsync()
    {
        var projects = await _projectRepo.ListProjectsAsync();
        SavedProjects.Clear();
        foreach (var p in projects)
            SavedProjects.Add(new ProjectSummaryViewModel(p));
    }

    [RelayCommand]
    public void LoadSavedProject(ProjectSummaryViewModel item)
    {
        _workspace.LoadProjectFromExternal(item.Project);
    }

    [RelayCommand]
    public async Task DeleteSavedProjectAsync(ProjectSummaryViewModel item)
    {
        _projectRepo.DeleteProject(item.Id);
        await RefreshSavedProjectsAsync();
    }

    [RelayCommand]
    public void ApplyServerUrl()
    {
        _prefs.SetServerBaseUrl(ServerBaseUrl);
        _prefs.SetFallbackDownloadUrl(FallbackDownloadUrl);
        ServerBaseUrl = _prefs.Current.ServerBaseUrl;
        FallbackDownloadUrl = _prefs.Current.FallbackDownloadUrl;
        ServerStatusText = $"已应用更新源：{ServerBaseUrl} | 备用链接：{FallbackDownloadUrl}";
    }

    [RelayCommand]
    public void ResetDefaultServerUrl()
    {
        ServerBaseUrl = DesktopReleaseDefaults.GiteeRepoUrl;
        FallbackDownloadUrl = DesktopReleaseDefaults.Cloud189ShareUrl;
        ApplyServerUrl();
    }

    [RelayCommand]
    public async Task PingServerAsync()
    {
        ApplyServerUrl();
        ServerStatusText = "正在测试 Gitee 仓库连通性...";
        var (ok, ms, err) = await _updateClient.PingServerAsync(_prefs.Current.ServerBaseUrl);
        if (ok)
        {
            ShowFallbackLinkPrompt = false;
            ServerStatusText = $"Gitee 连通正常 · 响应耗时 {ms}ms";
        }
        else
        {
            ShowFallbackLinkPrompt = true;
            ServerStatusText = $"连接异常：{err}";
        }
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        ShowFallbackLinkPrompt = false;
        UpdateStatusText = "正在优先通过 Gitee 检查电脑版独立更新...";
        try
        {
            var result = await _updateClient.CheckForUpdateAsync(_prefs.Current.ServerBaseUrl, CurrentVersionCode);
            switch (result)
            {
                case UpdateCheckResult.UpToDate:
                    AvailableUpdate = null;
                    ForceUpdateRequired = false;
                    ShowFallbackLinkPrompt = false;
                    UpdateStatusText = $"已是最新桌面版 v{CurrentVersionName} (Code {CurrentVersionCode})";
                    ServerStatusText = $"已连通 Gitee 更新源 ({_updateClient.LastResolvedWebUrl})";
                    await RefreshNoticesAndPacksAsync();
                    break;
                case UpdateCheckResult.UpdateAvailable avail:
                    AvailableUpdate = avail.Info;
                    ForceUpdateRequired = avail.ForceUpdate;
                    ShowFallbackLinkPrompt = DesktopUpdateClient.IsExternalSharePageUrl(avail.Info.PreferredDesktopUrl(DesktopStoragePaths.IsMacOs)) ||
                                             !string.IsNullOrWhiteSpace(avail.Info.ExternalPageUrl);
                    UpdateStatusText = $"发现新版本 v{avail.Info.VersionName}：{(string.IsNullOrWhiteSpace(avail.Info.Changelog) ? "性能优化与稳定性提升" : avail.Info.Changelog)}";
                    ServerStatusText = $"已连通更新源 ({_updateClient.LastResolvedWebUrl})";
                    await RefreshNoticesAndPacksAsync();
                    break;
                case UpdateCheckResult.Failed fail:
                    ShowFallbackLinkPrompt = true;
                    UpdateStatusText = $"Gitee 获取更新失败（{fail.Message}）。可点击下方按钮直接跳转天翼云盘 / 备用链接下载（提取码 {DesktopReleaseDefaults.Cloud189AccessCode}）。";
                    break;
            }
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    public async Task DownloadAndInstallUpdateAsync()
    {
        var info = AvailableUpdate;
        if (info == null || IsDownloadingUpdate) return;

        var pkgUrl = info.PreferredDesktopUrl(DesktopStoragePaths.IsMacOs);
        if (string.IsNullOrWhiteSpace(pkgUrl) || DesktopUpdateClient.IsExternalSharePageUrl(pkgUrl))
        {
            await OpenFallbackDownloadLinkAsync();
            return;
        }

        IsDownloadingUpdate = true;
        DownloadProgressPercent = 0;
        UpdateStatusText = $"正在下载桌面安装包 v{info.VersionName}...";
        try
        {
            var isSetup = pkgUrl.Contains("Setup", StringComparison.OrdinalIgnoreCase);
            var ext = DesktopStoragePaths.IsMacOs ? ".dmg" : (pkgUrl.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ? ".msi" : ".exe");
            var safeVer = string.Join("_", info.VersionName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            var fileName = isSetup ? $"LumiIrisStudio-v{safeVer}-Setup{ext}" : $"LumiIrisStudio_v{safeVer}{ext}";
            var destPath = Path.Combine(DesktopStoragePaths.UpdateDownloadsDir, fileName);

            try
            {
                await _updateClient.DownloadFileAsync(pkgUrl, destPath, info.Sha256, pct => DownloadProgressPercent = (int)MathF.Round(pct * 100f));
            }
            catch when (!DesktopStoragePaths.IsMacOs &&
                        !string.IsNullOrWhiteSpace(info.FallbackWindowsUrl) &&
                        !string.Equals(info.FallbackWindowsUrl, pkgUrl, StringComparison.OrdinalIgnoreCase) &&
                        !DesktopUpdateClient.IsExternalSharePageUrl(info.FallbackWindowsUrl))
            {
                DownloadProgressPercent = 0;
                UpdateStatusText = $"主线路连接较慢，正在自动切换国内高速镜像下载 v{info.VersionName}...";
                await _updateClient.DownloadFileAsync(info.FallbackWindowsUrl, destPath, info.Sha256, pct => DownloadProgressPercent = (int)MathF.Round(pct * 100f));
            }

            UpdateStatusText = isSetup
                ? "安装包 SHA-256 校验通过，正在启动升级安装向导（将自动原地覆盖升级）..."
                : "安装包校验完成，正在启动新版程序...";
            Process.Start(new ProcessStartInfo { FileName = destPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowFallbackLinkPrompt = true;
            UpdateStatusText = $"直连下载失败：{ex.Message}。请点击下方「改走天翼云盘 / 备用链接下载（提取码 {DesktopReleaseDefaults.Cloud189AccessCode}）」。";
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    [RelayCommand]
    public async Task OpenFallbackDownloadLinkAsync()
    {
        var url = AvailableUpdate?.PreferredExternalLink(_prefs.Current.FallbackDownloadUrl);
        if (string.IsNullOrWhiteSpace(url))
            url = DesktopReleaseDefaults.Cloud189ShareUrl;

        var code = string.IsNullOrWhiteSpace(AvailableUpdate?.AccessCode)
            ? DesktopReleaseDefaults.Cloud189AccessCode
            : AvailableUpdate!.AccessCode;

        await _shellService.CopyTextAsync(code);
        _shellService.OpenWithSystemDefault(url);
        UpdateStatusText = $"已复制访问码 {code}，并在浏览器打开下载链接：{url}";
    }

    [RelayCommand]
    public async Task RefreshNoticesAndPacksAsync()
    {
        try
        {
            var notices = await _updateClient.FetchNoticesAsync(_prefs.Current.ServerBaseUrl);
            var dismissed = _prefs.Current.EffectiveDismissedNoticeIds;
            Notices.Clear();
            foreach (var n in notices) Notices.Add(n);

            var unread = notices.FirstOrDefault(n => !dismissed.Contains(n.Id));
            if (unread != null)
                ActiveBannerNoticeChanged?.Invoke(unread);

            var packs = await _updateClient.FetchResourcePacksAsync(_prefs.Current.ServerBaseUrl);
            RemotePacks.Clear();
            foreach (var p in packs) RemotePacks.Add(p);
        }
        catch
        {
            // Silent fail when offline
        }
    }

    [RelayCommand]
    public async Task DownloadHighlightPackAsync(RemoteResourcePack pack)
    {
        if (string.IsNullOrWhiteSpace(pack.DownloadUrl)) return;
        try
        {
            var safeName = string.Join("_", pack.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            var dest = Path.Combine(DesktopStoragePaths.RemoteOverlaysDir, $"{safeName}.png");
            await _updateClient.DownloadFileAsync(pack.DownloadUrl, dest, pack.Sha256);
            ServerStatusText = $"已安装高光素材包「{pack.Name}」";
        }
        catch (Exception ex)
        {
            ServerStatusText = $"素材包下载失败: {ex.Message}";
        }
    }

    public void DismissNotice(string noticeId)
    {
        _prefs.Update(p =>
        {
            var set = p.EffectiveDismissedNoticeIds.ToHashSet();
            set.Add(noticeId);
            return p with { DismissedNoticeIds = set };
        });
    }

    [RelayCommand]
    public async Task CreateDesktopShortcutAsync()
    {
        var res = await Task.Run(() =>
            WindowsShortcutHelper.CreateShortcutsNow(Environment.ProcessPath, installSingleFileToLocalPrograms: false));
        ShortcutStatusText = res.Message;
        _workspace.StatusMessage = res.Message;
    }

    [RelayCommand]
    public async Task InstallToLocalProgramsAndShortcutAsync()
    {
        var res = await Task.Run(() =>
            WindowsShortcutHelper.CreateShortcutsNow(Environment.ProcessPath, installSingleFileToLocalPrograms: true));
        ShortcutStatusText = res.Message;
        _workspace.StatusMessage = res.Message;
        OnPropertyChanged(nameof(CanInstallToLocalPrograms));
    }

    [RelayCommand]
    public void OpenExportDirectory() => _shellService.OpenWithSystemDefault(ExportDirectoryPath);

    [RelayCommand]
    public async Task PickExportDirectoryAsync()
    {
        await _workspace.PickExportDirectoryAsync();
        OnPropertyChanged(nameof(ExportDirectoryPath));
        OnPropertyChanged(nameof(IsCustomExportDirectory));
    }

    [RelayCommand]
    public void ResetExportDirectory()
    {
        _workspace.ResetExportDirectory();
        OnPropertyChanged(nameof(ExportDirectoryPath));
        OnPropertyChanged(nameof(IsCustomExportDirectory));
    }

    [RelayCommand]
    public void OpenDesktopReleasePage() => _shellService.OpenWithSystemDefault(_updateClient.LastResolvedWebUrl);
}
