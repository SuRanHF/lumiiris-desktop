using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using LumiIris.Core.Storage;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class ExportNamingAndPresetTests
{
    private static EyeAsset MakeAsset(string id, string groupName, float diameterMm, bool enabled = true) => new(
        Id: id,
        Name: id,
        Code: "#01",
        LocalBitmapPath: "/tmp/eye.png",
        NominalDiameterMm: diameterMm,
        TargetWidthMm: diameterMm,
        TargetHeightMm: diameterMm,
        ImportGroupId: $"grp_{groupName}",
        ImportGroupName: groupName,
        Enabled: enabled);

    [Fact]
    public void BuildBaseName_GroupNameAndSize_MatchesUserExamplesExactly()
    {
        var assets = new[] { MakeAsset("a1", "列", 13f) };
        var cfg = new LayoutConfig();

        var plain = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig(Template: "{group}-{size}-{tag}", CustomBaseName: "", ExportTag: ""),
            assets, cfg, "默认工程");
        Assert.Equal("列-13", plain);

        var waterDecal = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig(Template: "{group}-{size}-{tag}", CustomBaseName: "", ExportTag: "水贴"),
            assets, cfg, "默认工程");
        Assert.Equal("列-13-水贴", waterDecal);

        var halfMmUv = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig(Template: "{group}-{size}-{tag}", CustomBaseName: "", ExportTag: "UV"),
            new[] { MakeAsset("a2", "列", 12.5f) }, cfg, "默认工程");
        Assert.Equal("列-12.5-UV", halfMmUv);
    }

    [Fact]
    public void BuildBaseName_IgnoresDisabledGroups_SupportsOverrideMultiSizeMultiPageAndShowcase()
    {
        var assets = new[]
        {
            MakeAsset("a1", "蝶", 14f, enabled: false),
            MakeAsset("a2", "列", 11f, enabled: true),
            MakeAsset("a3", "列", 13f, enabled: true)
        };
        var cfg = new LayoutConfig();

        var multiSize = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig("{group}-{size}-{tag}", "", "水贴"),
            assets, cfg, "工程A");
        Assert.Equal("列-11_13-水贴", multiSize);

        var multiPage = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig("{group}-{size}-{tag}", "自定义名", ""),
            assets, cfg, "工程A", pageIndexZeroBased: 1, totalPages: 3);
        Assert.Equal("自定义名-11_13-P2", multiPage);

        var showcase = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig("{group}-{size}-{tag}", "", "水贴"),
            new[] { MakeAsset("a4", "列", 13f) }, cfg, "工程A", isShowcase: true);
        Assert.Equal("列-13-水贴-色卡", showcase);
    }

    [Fact]
    public void BuildBaseName_ExpandsAllTokensAndSanitizesIllegalCharacters()
    {
        var assets = new[] { MakeAsset("a1", "列/特:款*", 13f) };
        var cfg = new LayoutConfig(
            Dpi: 600,
            ColorMode: OutputColorMode.CMYK,
            EyeBase: new EyeBaseConfig(Enabled: true, DefaultDiameterMm: 14f));

        var full = ExportFileNameBuilder.BuildBaseName(
            new ExportNamingConfig("{group}-{size}-{base}-{color}-{dpi}-{date}-{tag}", "", "水贴?"),
            assets, cfg, "工程", now: new DateTime(2026, 12, 12));

        Assert.Equal("列-特-款-13-底14-CMYK-600dpi-20261212-水贴", full);
        Assert.Equal("CON_file", ExportFileNameBuilder.SanitizeFileName("CON"));
    }

    [Fact]
    public async Task PresetAndExportDirectory_PersistExportTagTemplateAndCustomFolder()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_exp_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var customExportDir = Path.Combine(tmpDir, "my_exports");
            var resolved = DesktopStoragePaths.ResolveExportDirectory(customExportDir);
            Assert.Equal(customExportDir, resolved);
            Assert.True(Directory.Exists(customExportDir));

            var prefsPath = Path.Combine(tmpDir, "prefs.json");
            var store = new PreferencesStore(prefsPath);
            Assert.True(store.Current.DirectSaveExportWithoutPrompt);
            Assert.False(store.Current.AutoOpenFolderAfterExport);
            store.Update(p => p with
            {
                CustomExportDirectory = customExportDir,
                ExportNaming = new ExportNamingConfig("{group}-{size}-{tag}", "列", "水贴"),
                DirectSaveExportWithoutPrompt = false,
                AutoOpenFolderAfterExport = true
            });
            var reloadedStore = new PreferencesStore(prefsPath);
            Assert.Equal(customExportDir, reloadedStore.Current.CustomExportDirectory);
            Assert.Equal("水贴", reloadedStore.Current.EffectiveExportNaming.ExportTag);
            Assert.Equal("列", reloadedStore.Current.EffectiveExportNaming.CustomBaseName);
            Assert.False(reloadedStore.Current.DirectSaveExportWithoutPrompt);
            Assert.True(reloadedStore.Current.AutoOpenFolderAfterExport);

            var projRepo = new ProjectRepository(Path.Combine(tmpDir, "repo"));
            var preset = new LayoutPresetTemplate(
                Id: "preset_wt",
                Name: "水贴",
                Description: "A4 · 600DPI · 水贴",
                CreatedAtEpochMs: 1000,
                Config: new LayoutConfig(Dpi: 600),
                ExportTag: "水贴",
                ExportNameTemplate: "{group}-{size}-{tag}",
                ExportDirectoryOverride: customExportDir);
            await projRepo.SavePresetAsync(preset);

            var list = await projRepo.ListPresetsAsync();
            var loaded = Assert.Single(list);
            Assert.Equal("水贴", loaded.ExportTag);
            Assert.Equal("{group}-{size}-{tag}", loaded.ExportNameTemplate);
            Assert.Equal(customExportDir, loaded.ExportDirectoryOverride);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }
}
