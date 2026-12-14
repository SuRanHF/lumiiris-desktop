using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LumiIris.Core.Models;
using LumiIris.Core.Storage;
using LumiIris.Desktop.Services;
using LumiIris.Desktop.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace LumiIris.Desktop.WebHost;

public sealed class MainForm : Form
{
    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int HTCAPTION = 2;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private readonly PreferencesStore _prefsStore;
    private readonly MainViewModel _mainVm;
    private readonly DesktopShellService _shellService;
    private readonly WebBridgeController _bridge;
    private WebView2 _webView;
    private readonly bool _diagnosticLaunch;
    private readonly string? _captureThemesDir;
    private readonly string? _startupProjectFile;
    private readonly string? _tempCaptureRoot;
    private bool _closingSaved;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NCCALCSIZE_PARAMS
    {
        public RECT rgrc0, rgrc1, rgrc2;
        public IntPtr lppos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainForm(bool diagnosticLaunch = false, string? captureThemesDir = null, string? startupProjectFile = null)
    {
        _diagnosticLaunch = diagnosticLaunch;
        _captureThemesDir = captureThemesDir;
        _startupProjectFile = startupProjectFile;

        Text = "璃瞳 · LumiIris Studio";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1440, 900);
        MinimumSize = new Size(1040, 680);
        FormBorderStyle = FormBorderStyle.Sizable;
        Padding = Padding.Empty;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;

        TryLoadWindowIcon();
        UiDispatch.CaptureCurrentContext();

        ProjectRepository? customRepo = null;
        if (!string.IsNullOrWhiteSpace(captureThemesDir))
        {
            _tempCaptureRoot = Path.Combine(
                Path.GetTempPath(),
                $"lumi_capture_{Environment.ProcessId}_{Guid.NewGuid().ToString("N")[..6]}");
            Directory.CreateDirectory(_tempCaptureRoot);
            _prefsStore = new PreferencesStore(Path.Combine(_tempCaptureRoot, "prefs.json"));
            customRepo = new ProjectRepository(_tempCaptureRoot);
        }
        else
        {
            _prefsStore = new PreferencesStore();
        }
        _shellService = new DesktopShellService();
        _shellService.AttachHost(this);

        _mainVm = new MainViewModel(
            _prefsStore,
            _shellService,
            PlatformPrintService.Create(),
            mode => UpdateNativeChromeColors(mode, _mainVm?.Settings.UiStyle ?? DesktopUiThemeStyle.ANTIGRAVITY),
            style => UpdateNativeChromeColors(_mainVm?.Settings.ColorMode ?? ThemeColorMode.PRO_DARK, style),
            projectRepo: customRepo);

        _bridge = new WebBridgeController(
            _mainVm,
            _shellService,
            () => WindowState == FormWindowState.Maximized,
            HandleWindowAction);

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            AllowExternalDrop = true
        };
        Controls.Add(_webView);

        UpdateNativeChromeColors(_prefsStore.Current.ColorMode, _prefsStore.Current.UiStyle);

        Resize += (_, _) => _bridge.NotifyWindowStateChanged();
        FormClosing += OnFormClosingHandler;
        FormClosed += (_, _) =>
        {
            _bridge.Dispose();
            if (_tempCaptureRoot != null)
            {
                try { Directory.Delete(_tempCaptureRoot, recursive: true); } catch { }
            }
        };
        Shown += async (_, _) => await InitializeAsync();
    }

    private async Task RunCaptureThemesAsync(CoreWebView2 cw, Task navDoneTask, string outDir)
    {
        var savedStyle = _mainVm.Settings.UiStyle;
        var savedMode = _mainVm.Settings.ColorMode;
        try
        {
            Directory.CreateDirectory(outDir);
            await Task.WhenAny(navDoneTask, Task.Delay(5000));
            for (var waited = 0; waited < 6000 && !_mainVm.Workspace.HasAssets; waited += 120)
                await Task.Delay(120);
            await Task.Delay(900);

            var shots = new (DesktopUiThemeStyle Style, ThemeColorMode Mode, string FileName)[]
            {
                (DesktopUiThemeStyle.REUI, ThemeColorMode.LIGHT, "live_v116_reui_light.png"),
                (DesktopUiThemeStyle.CLAUDE_CODE, ThemeColorMode.LIGHT, "live_v116_claude_light.png"),
                (DesktopUiThemeStyle.ANTIGRAVITY, ThemeColorMode.PRO_DARK, "live_v116_antigravity_dark.png"),
                (DesktopUiThemeStyle.CODEX, ThemeColorMode.LIGHT, "live_v116_codex_light.png")
            };

            foreach (var (style, mode, fileName) in shots)
            {
                _mainVm.Settings.UiStyle = style;
                _mainVm.Settings.ColorMode = mode;
                _bridge.SchedulePushState(immediate: true);
                await Task.Delay(950);

                var dest = Path.Combine(outDir, fileName);
                using var fs = File.Create(dest);
                await cw.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            }
            Program.LogStartup("CaptureThemes completed");
        }
        catch (Exception ex)
        {
            Program.LogStartup("CaptureThemes error", ex);
        }
        finally
        {
            _mainVm.Settings.UiStyle = savedStyle;
            _mainVm.Settings.ColorMode = savedMode;
            if (!IsDisposed) Close();
        }
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            using var s = EmbeddedStaticAssets.OpenStream("assets/app_icon.ico");
            if (s != null) Icon = new Icon(s);
        }
        catch { }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwmRounding();
    }

    private void ApplyDwmRounding()
    {
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { }
    }

    private void UpdateNativeChromeColors(ThemeColorMode colorMode, DesktopUiThemeStyle style)
    {
        UiDispatch.Post(() =>
        {
            var isDark = colorMode == ThemeColorMode.PRO_DARK ||
                         (colorMode == ThemeColorMode.SYSTEM && ResolveWindowsDarkMode());
            var bg = (style, isDark) switch
            {
                (DesktopUiThemeStyle.CLAUDE_CODE, false) => Color.FromArgb(242, 240, 234),
                (DesktopUiThemeStyle.CLAUDE_CODE, true) => Color.FromArgb(22, 22, 21),
                (DesktopUiThemeStyle.REUI, false) => Color.FromArgb(250, 250, 250),
                (DesktopUiThemeStyle.REUI, true) => Color.FromArgb(9, 9, 11),
                (DesktopUiThemeStyle.CODEX, false) => Color.FromArgb(249, 249, 249),
                (DesktopUiThemeStyle.CODEX, true) => Color.FromArgb(23, 23, 23),
                (DesktopUiThemeStyle.ANTIGRAVITY, false) => Color.FromArgb(215, 226, 255),
                _ => Color.FromArgb(28, 36, 70)
            };
            if (_prefsStore.Current.CustomPaletteEnabled && _prefsStore.Current.ActiveCustomPalette is { } cp)
            {
                var tintHex = isDark ? (cp.SidebarDarkHex ?? cp.StageDarkHex) : (cp.SidebarLightHex ?? cp.StageLightHex);
                if (UiArgbColor.TryParseHex(tintHex, out var customBg))
                    bg = Color.FromArgb(255, customBg.R, customBg.G, customBg.B);
            }
            BackColor = bg;
            if (_webView != null && !_webView.IsDisposed)
                _webView.DefaultBackgroundColor = bg;

            if (IsHandleCreated)
            {
                try
                {
                    int darkFlag = isDark ? 1 : 0;
                    DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));
                }
                catch { }
            }
        });
    }

    private static bool ResolveWindowsDarkMode()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { }
        return false;
    }

    private async Task InitializeAsync()
    {
        try
        {
            var userDataFolder = _tempCaptureRoot != null
                ? Path.Combine(_tempCaptureRoot, "webview2_data")
                : Path.Combine(DesktopStoragePaths.CacheDir, "webview2_data");
            Directory.CreateDirectory(userDataFolder);

            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                await _webView.EnsureCoreWebView2Async(env);
            }
            catch (COMException) when (_tempCaptureRoot == null)
            {
                // Multi-instance / runtime upgrade fallback when another window locks shared webview2_data
                var fallbackDir = Path.Combine(DesktopStoragePaths.CacheDir, $"webview2_data_{Environment.ProcessId}");
                Directory.CreateDirectory(fallbackDir);
                Controls.Remove(_webView);
                _webView.Dispose();
                _webView = new WebView2
                {
                    Dock = DockStyle.Fill,
                    AllowExternalDrop = true
                };
                Controls.Add(_webView);
                UpdateNativeChromeColors(_prefsStore.Current.ColorMode, _prefsStore.Current.UiStyle);
                var fallbackEnv = await CoreWebView2Environment.CreateAsync(null, fallbackDir);
                await _webView.EnsureCoreWebView2Async(fallbackEnv);
            }

            var cw = _webView.CoreWebView2;
            cw.Settings.AreDefaultContextMenusEnabled = false;
            cw.Settings.AreDevToolsEnabled = _diagnosticLaunch;
            cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
            cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.IsZoomControlEnabled = false;

            var navDoneTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            cw.NavigationCompleted += (_, _) => navDoneTcs.TrySetResult(true);

            _bridge.AttachWebView(cw);
            cw.Navigate($"{WebBridgeController.AppOrigin}/index.html");
            Program.LogStartup("WebView2 Ready");

            _mainVm.InitializeOnStartup(_diagnosticLaunch, _startupProjectFile);

            if (!string.IsNullOrWhiteSpace(_captureThemesDir))
            {
                await RunCaptureThemesAsync(cw, navDoneTcs.Task, _captureThemesDir);
            }
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            Program.LogStartup("WebView2 runtime missing", ex);
            if (!string.IsNullOrWhiteSpace(_captureThemesDir))
            {
                if (!IsDisposed) Close();
                return;
            }
            MessageBox.Show(
                this,
                "未检测到系统 Microsoft Edge WebView2 运行时，请更新 Windows 10/11 或安装 Evergreen WebView2 Runtime 后重启。",
                "璃瞳 · LumiIris Studio",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            Program.LogStartup("WebView2 initialization failed", ex);
            if (!string.IsNullOrWhiteSpace(_captureThemesDir) && !IsDisposed)
                Close();
        }
    }

    private void HandleWindowAction(string action)
    {
        UiDispatch.Post(() =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            switch (action)
            {
                case "minimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "toggleMaximize":
                    WindowState = WindowState == FormWindowState.Maximized
                        ? FormWindowState.Normal
                        : FormWindowState.Maximized;
                    _bridge.NotifyWindowStateChanged();
                    break;
                case "close":
                    Close();
                    break;
                case "drag":
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
                    break;
                case "resize-w": TriggerSysResize(1); break;
                case "resize-e": TriggerSysResize(2); break;
                case "resize-n": TriggerSysResize(3); break;
                case "resize-nw": TriggerSysResize(4); break;
                case "resize-ne": TriggerSysResize(5); break;
                case "resize-s": TriggerSysResize(6); break;
                case "resize-sw": TriggerSysResize(7); break;
                case "resize-se": TriggerSysResize(8); break;
            }
        });
    }

    private void TriggerSysResize(int wmszDirection)
    {
        if (WindowState == FormWindowState.Maximized) return;
        ReleaseCapture();
        SendMessage(Handle, WM_SYSCOMMAND, new IntPtr(0xF000 + wmszDirection), IntPtr.Zero);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            if (IsZoomed(Handle))
            {
                var p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
                var mon = MonitorFromWindow(Handle, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (mon != IntPtr.Zero)
                {
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(mon, ref mi))
                    {
                        p.rgrc0 = mi.rcWork;
                        Marshal.StructureToPtr(p, m.LParam, false);
                    }
                }
            }
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    private void OnFormClosingHandler(object? sender, FormClosingEventArgs e)
    {
        if (_closingSaved) return;
        _closingSaved = true;
        try
        {
            _mainVm.Workspace.FlushProjectSaveNow();
        }
        catch { }
    }
}
