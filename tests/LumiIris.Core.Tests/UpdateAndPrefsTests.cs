using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using LumiIris.Core.Remote;
using LumiIris.Core.Storage;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class UpdateAndPrefsTests
{
    [Fact]
    public void DesktopDefaults_StrictlySeparatedFromMobileRepo()
    {
        Assert.Equal("https://gitee.com/wanoujj/lumiiris-desktop-releases", DesktopReleaseDefaults.GiteeRepoUrl);
        Assert.Equal("https://github.com/SuRanHF/lumiiris-desktop-releases", DesktopReleaseDefaults.GitHubFallbackRepoUrl);
        Assert.Equal("https://cloud.189.cn/web/share?code=NRfquinUjm6r", DesktopReleaseDefaults.Cloud189ShareUrl);
        Assert.Equal("9tv6", DesktopReleaseDefaults.Cloud189AccessCode);
        Assert.True(DesktopReleaseDefaults.IsLegacyMobileRepoUrl("https://gitee.com/wanoujj/lumiiris-releases"));
        Assert.True(DesktopReleaseDefaults.IsLegacyMobileRepoUrl("https://github.com/SuRanHF/lumiiris-releases.git"));
        Assert.False(DesktopReleaseDefaults.IsLegacyMobileRepoUrl("https://gitee.com/wanoujj/lumiiris-desktop-releases"));
        Assert.True(DesktopReleaseDefaults.IsLegacyCloud189Url("https://cloud.189.cn/web/share?code=yyuMzu2euaIr"));
    }

    [Fact]
    public void PreferencesStore_AutoMigratesLegacyMobileUrl()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"prefs_test_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tmpFile, """{"serverBaseUrl":"https://gitee.com/wanoujj/lumiiris-releases","fallbackDownloadUrl":"https://cloud.189.cn/web/share?code=yyuMzu2euaIr"}""");
            var store = new PreferencesStore(tmpFile);
            Assert.Equal(DesktopReleaseDefaults.GiteeRepoUrl, store.Current.ServerBaseUrl);
            Assert.Equal(DesktopReleaseDefaults.Cloud189ShareUrl, store.Current.FallbackDownloadUrl);
            Assert.Contains("lumiiris-desktop-releases", File.ReadAllText(tmpFile));
            Assert.Contains("NRfquinUjm6r", File.ReadAllText(tmpFile));

            store.SetServerBaseUrl("https://github.com/SuRanHF/lumiiris-releases");
            store.SetFallbackDownloadUrl("https://cloud.189.cn/web/share?code=yyuMzu2euaIr");
            Assert.Equal(DesktopReleaseDefaults.GiteeRepoUrl, store.Current.ServerBaseUrl);
            Assert.Equal(DesktopReleaseDefaults.Cloud189ShareUrl, store.Current.FallbackDownloadUrl);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public async Task UpdateClient_RejectsMobileApkOnlyManifestAndLegacyRepos()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var httpListener = new HttpListener();
        httpListener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Stop();
        httpListener.Start();

        _ = Task.Run(async () =>
        {
            while (httpListener.IsListening)
            {
                try
                {
                    var ctx = await httpListener.GetContextAsync();
                    var json = ctx.Request.RawUrl?.Contains("mobile") == true
                        ? """{"versionCode":99,"versionName":"9.9.0","apkUrl":"https://example.com/mobile.apk"}"""
                        : """{"versionCode":2,"versionName":"1.0.1","windowsInstallerUrl":"https://example.com/LumiIris-1.0.1.exe"}""";
                    var data = Encoding.UTF8.GetBytes(json);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentLength64 = data.Length;
                    await ctx.Response.OutputStream.WriteAsync(data);
                    ctx.Response.Close();
                }
                catch { break; }
            }
        });

        try
        {
            using var client = new DesktopUpdateClient();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.FetchLatestVersionAsync($"http://127.0.0.1:{port}/mobile-version.json"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.FetchLatestVersionAsync("https://gitee.com/wanoujj/lumiiris-releases"));

            var valid = await client.FetchLatestVersionAsync($"http://127.0.0.1:{port}/desktop-version.json");
            Assert.Equal(2, valid.VersionCode);
            Assert.Equal("https://example.com/LumiIris-1.0.1.exe", valid.PreferredDesktopUrl(isMacOs: false));
        }
        finally
        {
            httpListener.Stop();
        }
    }

    [Fact]
    public async Task GiteeDefaultPolicy_DoesNotSilentlyFallbackToGitHubRepo_AndSupportsLinkFallback()
    {
        var hitGitHub = false;
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            if (url.Contains("github.com", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            {
                hitGitHub = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (url.Contains("gitee.com/wanoujj/lumiiris-desktop-releases/raw/main/desktop-version.json", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"versionCode":104,"versionName":"1.0.4","windowsInstallerUrl":"https://gitee.com/wanoujj/lumiiris-desktop-releases/releases/download/v1.0.4/LumiIrisStudio-v1.0.4.exe","externalPageUrl":"https://cloud.189.cn/web/share?code=NRfquinUjm6r","accessCode":"9tv6"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        using var client = new DesktopUpdateClient(http);

        // 1. Gitee returns 404 when checking another Gitee repo -> fails cleanly WITHOUT contacting GitHub!
        var (ok404, _, err404) = await client.PingServerAsync("https://gitee.com/wanoujj/nonexistent-repo");
        Assert.False(ok404);
        Assert.False(hitGitHub);
        Assert.NotNull(err404);

        var failCheck = await client.CheckForUpdateAsync("https://gitee.com/wanoujj/nonexistent-repo", 103);
        Assert.IsType<UpdateCheckResult.Failed>(failCheck);
        Assert.False(hitGitHub);

        // 2. When Gitee succeeds, parses manifest + external Tianyi Cloud link & access code cleanly!
        var (okGitee, _, _) = await client.PingServerAsync(DesktopReleaseDefaults.GiteeRepoUrl);
        Assert.True(okGitee);
        var avail = await client.CheckForUpdateAsync(DesktopReleaseDefaults.GiteeRepoUrl, 103);
        var updateAvail = Assert.IsType<UpdateCheckResult.UpdateAvailable>(avail);
        Assert.Equal("1.0.4", updateAvail.Info.VersionName);
        Assert.Equal("9tv6", updateAvail.Info.AccessCode);
        Assert.Equal("https://cloud.189.cn/web/share?code=NRfquinUjm6r", updateAvail.Info.PreferredExternalLink());
        Assert.True(DesktopUpdateClient.IsExternalSharePageUrl(updateAvail.Info.PreferredExternalLink()));
        Assert.False(hitGitHub);
    }

    [Fact]
    public void PreferencesStore_PersistsShowcaseConfigAcrossReloads()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"prefs_showcase_{Guid.NewGuid():N}.json");
        try
        {
            var store1 = new PreferencesStore(tmpFile);
            var customSc = new ShowcaseConfig(
                TemplateStyle: ShowcaseTemplateStyle.COLOR_CHART,
                Columns: 4,
                ItemSpacingMm: 10.5f,
                CornerRadiusMm: 8.5f,
                ShadowEnabled: false,
                ShowItemCode: false,
                HeaderTitle: "我的定制色卡",
                Subtitle: "测试保存",
                WatermarkEnabled: true,
                WatermarkText: "@测试工作室",
                WatermarkPosition: WatermarkPosition.TILED,
                WatermarkOpacity: 0.42f,
                WatermarkDensity: 1.55f,
                WatermarkScale: 1.35f,
                WatermarkAngleDeg: -30f,
                BackgroundColorArgb: unchecked((int)0xFF141720),
                CardColorArgb: unchecked((int)0xFF1E2230),
                ExportWidthPx: 4800);
            store1.SaveShowcaseConfig(customSc);

            var store2 = new PreferencesStore(tmpFile);
            Assert.NotNull(store2.Current.SavedShowcaseConfig);
            Assert.Equal(customSc, store2.Current.SavedShowcaseConfig);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public void WindowsShortcutHelper_CreatesValidLnkAndGuardsDiagnostic()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_lnk_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        var prefsPath = Path.Combine(tmpDir, "prefs.json");
        var fakeExe = Path.Combine(tmpDir, "LumiIrisStudio.exe");
        var lnkPath = Path.Combine(tmpDir, "璃瞳 · LumiIris.lnk");
        try
        {
            File.WriteAllBytes(fakeExe, [0x4D, 0x5A]);
            var prefs = new PreferencesStore(prefsPath);

            // Diagnostic launches must never modify preferences or create desktop shortcuts
            var diagRes = WindowsShortcutHelper.EnsureFirstRunShortcuts(prefs, fakeExe, skipForDiagnostic: true);
            Assert.False(diagRes.Attempted);
            Assert.False(prefs.Current.DesktopShortcutInitialized);

            // Real shortcut creation writes valid ShellLink (.lnk) bytes starting with 0x4C header size
            if (DesktopStoragePaths.IsWindows)
            {
                var ok = WindowsShortcutHelper.TryCreateShortcut(lnkPath, fakeExe, tmpDir, fakeExe, 0, "Test LumiIris");
                Assert.True(ok);
                Assert.True(File.Exists(lnkPath));
                var header = File.ReadAllBytes(lnkPath);
                Assert.True(header.Length >= 76);
                Assert.Equal(0x4C, header[0]);
            }

            prefs.MarkDesktopShortcutInitialized();
            var reloaded = new PreferencesStore(prefsPath);
            Assert.True(reloaded.Current.DesktopShortcutInitialized);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void PreferencesStore_PersistsAllFourDesktopUiThemeStyles()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"prefs_uistyle_{Guid.NewGuid():N}.json");
        try
        {
            var store = new PreferencesStore(tmpFile);
            Assert.Equal(DesktopUiThemeStyle.ANTIGRAVITY, store.Current.UiStyle);

            foreach (var style in new[]
            {
                DesktopUiThemeStyle.REUI,
                DesktopUiThemeStyle.CLAUDE_CODE,
                DesktopUiThemeStyle.ANTIGRAVITY,
                DesktopUiThemeStyle.CODEX
            })
            {
                store.Update(p => p with { UiStyle = style });
                var reloaded = new PreferencesStore(tmpFile);
                Assert.Equal(style, reloaded.Current.UiStyle);
            }

            var custom = new CustomThemePalette("sakura", "樱雾蔷薇", "#E15B8C", "#FFF9FB", "#20151B", "#FCEEF4", "#160E13");
            store.Update(p => p with
            {
                CustomPaletteEnabled = true,
                ActiveCustomPalette = custom,
                SavedCustomPalettes = [custom]
            });
            var reloadedCustom = new PreferencesStore(tmpFile);
            Assert.True(reloadedCustom.Current.CustomPaletteEnabled);
            Assert.Equal("#E15B8C", reloadedCustom.Current.ActiveCustomPalette?.AccentHex);
            Assert.Single(reloadedCustom.Current.EffectiveSavedCustomPalettes);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public async Task DesktopUpdateClient_PrefersSetupInstallerOverPortableAndSupportsDevBranchUrls()
    {
        var requestedUrls = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            requestedUrls.Add(url);

            if (url == "https://gitee.com/wanoujj/lumiiris-desktop-releases/raw/dev/desktop-version.json")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"versionCode":137,"versionName":"1.3.7-dev","windowsInstallerUrl":"https://github.com/SuRanHF/lumiiris-desktop/releases/download/beta-latest/LumiIrisStudio-v1.3.7-dev-win-x64-Setup.exe","fallbackWindowsUrl":"https://ghfast.top/https://github.com/SuRanHF/lumiiris-desktop/releases/download/beta-latest/LumiIrisStudio-v1.3.7-dev-win-x64-Setup.exe"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            if (url == "https://api.github.com/repos/SuRanHF/lumiiris-desktop/releases/tags/beta-latest")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """
                        {
                          "tag_name": "v1.3.7-beta.1",
                          "name": "璃瞳测试版",
                          "body": "versionCode: 137",
                          "assets": [
                            { "name": "LumiIrisStudio-v1.3.7-dev-win-x64-Portable.exe", "browser_download_url": "https://example.com/portable.exe", "size": 57000000 },
                            { "name": "LumiIrisStudio-v1.3.7-dev-win-x64-Setup.exe", "browser_download_url": "https://example.com/setup.exe", "size": 46000000 }
                          ]
                        }
                        """,
                        Encoding.UTF8,
                        "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new DesktopUpdateClient(new HttpClient(handler));

        // 1. Gitee dev branch URL fetches raw/dev/desktop-version.json first
        var giteeDev = await client.FetchLatestVersionAsync("https://gitee.com/wanoujj/lumiiris-desktop-releases/tree/dev");
        Assert.Equal(137, giteeDev.VersionCode);
        Assert.Contains("Setup.exe", giteeDev.WindowsInstallerUrl);

        // 2. GitHub dev branch falls back to beta-latest release API and prefers Setup.exe over Portable.exe
        var ghDev = await client.FetchLatestVersionAsync("https://github.com/SuRanHF/lumiiris-desktop/tree/dev");
        Assert.Equal(137, ghDev.VersionCode);
        Assert.Equal("https://example.com/setup.exe", ghDev.WindowsInstallerUrl);
        Assert.Contains(requestedUrls, u => u.Contains("/raw/dev/desktop-version.json"));
        Assert.Contains(requestedUrls, u => u.EndsWith("/releases/tags/beta-latest"));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
