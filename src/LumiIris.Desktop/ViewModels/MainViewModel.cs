using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Remote;
using LumiIris.Core.Storage;
using LumiIris.Desktop.Services;

namespace LumiIris.Desktop.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly PreferencesStore _prefs;
    private readonly ProjectRepository _projectRepo;
    private readonly DesktopUpdateClient _updateClient;
    private readonly DesktopShellService _shellService;

    public WorkspaceViewModel Workspace { get; }
    public ShowcaseViewModel Showcase { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private InAppNotice? _activeBannerNotice;
    [ObservableProperty] private string _cloudDriveTip = $"天翼云盘 · 提取码 {DesktopReleaseDefaults.Cloud189AccessCode}";

    public bool IsWorkspaceTab { get => SelectedNavIndex == 0; set { if (value) SelectedNavIndex = 0; } }
    public bool IsShowcaseTab { get => SelectedNavIndex == 1; set { if (value) SelectedNavIndex = 1; } }
    public bool IsSettingsTab { get => SelectedNavIndex == 2; set { if (value) SelectedNavIndex = 2; } }
    public bool HasBannerNotice => ActiveBannerNotice != null;

    [RelayCommand]
    public void ToggleQuickTheme()
    {
        Settings.ColorMode = Settings.ColorMode == ThemeColorMode.LIGHT
            ? ThemeColorMode.PRO_DARK
            : ThemeColorMode.LIGHT;
    }

    [RelayCommand]
    public void SetUiStyle(DesktopUiThemeStyle style)
    {
        Settings.UiStyle = style;
    }

    [RelayCommand]
    public void ApplyColorPalette(string paletteKey)
    {
        if (Enum.TryParse<DesktopUiThemeStyle>(paletteKey, ignoreCase: true, out var parsed))
            Settings.UiStyle = parsed;
    }

    public MainViewModel(
        PreferencesStore prefsStore,
        DesktopShellService shellService,
        IPrintService printService,
        Action<ThemeColorMode>? applyTheme = null,
        Action<DesktopUiThemeStyle>? applyUiStyle = null,
        ProjectRepository? projectRepo = null,
        EyeLibraryRepository? eyeLibraryRepo = null)
    {
        _prefs = prefsStore;
        _projectRepo = projectRepo ?? new ProjectRepository();
        _updateClient = new DesktopUpdateClient();
        _shellService = shellService;

        var printEngine = new DefaultPrintLayoutEngine();
        var showcaseEngine = new DefaultShowcaseLayoutEngine();
        var thumbs = new DesktopThumbnailService();
        var exporter = new SheetExporter();
        var psdService = new PsdSkiaService();

        Workspace = new WorkspaceViewModel(
            printEngine, showcaseEngine, _projectRepo, shellService, thumbs, printService, exporter, psdService, _prefs, eyeLibraryRepo);
        Showcase = new ShowcaseViewModel(Workspace, shellService);
        Settings = new SettingsViewModel(
            _prefs, _projectRepo, _updateClient, shellService, Workspace, applyTheme ?? (_ => { }), applyUiStyle);

        Settings.ActiveBannerNoticeChanged += notice => ActiveBannerNotice = notice;
    }

    partial void OnSelectedNavIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsWorkspaceTab));
        OnPropertyChanged(nameof(IsShowcaseTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        if (value == 2)
            _ = Settings.RefreshSavedProjectsAsync();
    }

    partial void OnActiveBannerNoticeChanged(InAppNotice? value) =>
        OnPropertyChanged(nameof(HasBannerNotice));

    public void InitializeOnStartup(bool isDiagnosticLaunch = false, string? startupProjectFile = null)
    {
        _ = RunStartupAsync(isDiagnosticLaunch, startupProjectFile);
    }

    private async Task RunStartupAsync(bool isDiagnosticLaunch, string? startupProjectFile)
    {
        await Workspace.InitializeAsync();
        if (!string.IsNullOrWhiteSpace(startupProjectFile) && File.Exists(startupProjectFile))
            await Workspace.ImportProjectFileAsync(startupProjectFile);
        await Settings.RefreshSavedProjectsAsync();

        if (!isDiagnosticLaunch && DesktopStoragePaths.IsWindows)
        {
            var res = await Task.Run(() =>
                WindowsShortcutHelper.EnsureFirstRunShortcuts(_prefs, Environment.ProcessPath, skipForDiagnostic: false));
            if (res.Attempted && !string.IsNullOrWhiteSpace(res.Message))
            {
                Settings.ShortcutStatusText = res.Message;
                if (res.DesktopCreated)
                    Workspace.StatusMessage = res.Message;
            }
        }

        if (_prefs.Current.AutoCheckUpdateOnLaunch)
            _ = Settings.CheckForUpdatesAsync();
        if (_prefs.Current.EnableBackgroundNoticeSync)
            _ = Settings.RefreshNoticesAndPacksAsync();
    }

    [RelayCommand]
    public void DismissBannerNotice()
    {
        if (ActiveBannerNotice is { } notice)
            Settings.DismissNotice(notice.Id);
        ActiveBannerNotice = null;
    }

    [RelayCommand]
    public void SwitchTab(int index) => SelectedNavIndex = index;

    [RelayCommand]
    public async Task OpenCloudDriveAsync()
    {
        var url = _prefs.Current.FallbackDownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
            url = DesktopReleaseDefaults.Cloud189ShareUrl;

        var code = string.IsNullOrWhiteSpace(Settings.AvailableUpdate?.AccessCode)
            ? DesktopReleaseDefaults.Cloud189AccessCode
            : Settings.AvailableUpdate!.AccessCode;

        await _shellService.CopyTextAsync(code);
        _shellService.OpenWithSystemDefault(url);
        CloudDriveTip = $"已复制提取码 {code}，并在浏览器打开天翼云盘";
        Workspace.StatusMessage = $"已复制天翼云盘提取码 {code}，正在前往网盘下载";
    }
}
