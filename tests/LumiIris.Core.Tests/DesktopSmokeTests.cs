using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using LumiIris.Core.Storage;
using LumiIris.Desktop.Services;
using LumiIris.Desktop.ViewModels;
using LumiIris.Desktop.WebHost;
using SkiaSharp;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class DesktopSmokeTests
{
    private sealed class FakePrintService : IPrintService
    {
        public Task<bool> PrintPlanAsync(LayoutPlan plan, System.Collections.Generic.IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string jobName) =>
            Task.FromResult(true);
    }

    [Fact]
    public async Task WorkspaceViewModel_InitializeImportRelayoutAndBatchResize_WorksWithoutOverflow()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_vm_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var repo = new ProjectRepository(tempRoot);
            var vm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                repo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                new SheetExporter(),
                new PsdSkiaService());

            await vm.InitializeAsync();
            Assert.True(vm.HasAssets);
            Assert.True(vm.Assets.Count >= 2);
            Assert.NotNull(vm.CurrentPage);
            Assert.All(vm.CurrentPage!.Items, item =>
            {
                Assert.True(item.EffectiveCenterXMm - item.PrintedWidthMm * 0.5f >= 0f);
                Assert.True(item.EffectiveCenterXMm + item.PrintedWidthMm * 0.5f <= vm.CurrentPage.WidthMm);
                Assert.True(item.EffectiveCenterYMm - item.PrintedHeightMm * 0.5f >= 0f);
                Assert.True(item.EffectiveCenterYMm + item.PrintedHeightMm * 0.5f <= vm.CurrentPage.HeightMm);
            });

            await vm.ApplyBatchResizeAsync(16.0);
            Assert.All(vm.Assets, a => Assert.Equal(16f, a.NominalDiameterMm, 1));
            Assert.True(vm.CanUndo);

            vm.Undo();
            Assert.True(vm.CanRedo);
            vm.Redo();
            Assert.Equal(16f, vm.Assets[0].NominalDiameterMm, 1);

            // Generate color variants from first asset
            await vm.GenerateColorVariantsAsync(vm.Assets[0].Asset, useCuratedPalette: true, customCount: 3);
            Assert.True(vm.Assets.Count >= 5);

            // Switch arrangement, optical compensation, and paper presets cleanly
            vm.IsHoneycombArrangement = false; // GRID
            vm.OpticalEnabled = true;
            vm.MagnificationFactor = 1.12;
            vm.PaperPresetId = "a5";
            Assert.Contains("1.12", vm.OpticalPreviewText);
            Assert.Contains("A5", vm.CurrentPlanSummary);

            // Import a synthetic PNG file via full drag/drop ImportFilesAsync entry point
            var singlePng = Path.Combine(tempRoot, "drop_eye.png");
            using (var bmp = SkiaBitmapCodec.CreateBlankBitmap(180, 180))
            {
                using (var c = new SKCanvas(bmp))
                using (var p = new SKPaint { Color = SKColors.DeepSkyBlue, IsAntialias = true })
                    c.DrawCircle(90, 90, 72, p);
                SkiaBitmapCodec.SaveBitmapAsPng(bmp, singlePng);
            }
            var prevCount = vm.Assets.Count;
            await vm.ImportFilesAsync([singlePng]);
            Assert.Equal(prevCount + 1, vm.Assets.Count);
        }
        finally
        {
            await Task.Delay(80);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MainViewModel_UsesIsolatedDesktopRepoAndSwitchesTabs()
    {
        var tempPrefs = Path.Combine(Path.GetTempPath(), $"lumi_prefs_{Guid.NewGuid():N}.json");
        try
        {
            var store = new PreferencesStore(tempPrefs);
            var mainVm = new MainViewModel(store, new DesktopShellService(), new FakePrintService());

            Assert.Contains("lumiiris-desktop-releases", mainVm.Settings.ServerBaseUrl);
            Assert.True(mainVm.IsWorkspaceTab);

            mainVm.SwitchTab(1);
            Assert.True(mainVm.IsShowcaseTab);

            mainVm.SwitchTab(2);
            Assert.True(mainVm.IsSettingsTab);
        }
        finally
        {
            if (File.Exists(tempPrefs)) File.Delete(tempPrefs);
        }
    }

    [Fact]
    public void BjdEyePresets_Cover3To18MmWithAnimeReferenceMapping()
    {
        var values = BjdEyePresets.All.Select(p => (int)p.DiameterMm).ToList();
        Assert.Equal(Enumerable.Range(3, 16).ToList(), values);

        var expectedPairs = new Dictionary<int, (string Label, float BaseMm)>
        {
            [5] = ("5(8)mm", 8f),
            [6] = ("6(10)mm", 10f),
            [7] = ("7(12)mm", 12f),
            [8] = ("8(14)mm", 14f),
            [9] = ("9(16)mm", 16f),
            [12] = ("12(18)mm", 18f),
            [13] = ("13(20)mm", 20f),
            [15] = ("15(22)mm", 22f)
        };
        foreach (var (stemMm, (expectedLabel, expectedBase)) in expectedPairs)
        {
            var preset = Assert.Single(BjdEyePresets.All, p => (int)p.DiameterMm == stemMm);
            Assert.Equal(expectedLabel, preset.Label);
            Assert.Equal(expectedBase, preset.BaseDiameterMm);
        }
    }

    [Fact]
    public async Task PsdWorkflow_Composite_And_ColorThenPairOrSingleSelection_WorkEndToEnd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_psd_flow_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var psdPath = Path.Combine(tempRoot, "eyes_2color_2pair.psd");
            WriteLayered4Eye2ColorPsd(psdPath);

            var repo = new ProjectRepository(tempRoot);
            var exporter = new SheetExporter();
            var vm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                repo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                exporter,
                new PsdSkiaService());

            // 1) Color batch -> select pairs (checked pairs)
            PsdImportChoice? nextPsdChoice = null;
            MultiEyeSplitChoice? nextSplitChoice = null;
            vm.PsdDialogRequested += session =>
            {
                Assert.True(session.HasColorVariants);
                if (nextPsdChoice?.Kind == PsdImportActionKind.ColorVariants && nextPsdChoice.Variants == null)
                    return Task.FromResult<PsdImportChoice?>(nextPsdChoice with { Variants = session.VariantCandidates.Select(v => v.Variant).ToList() });
                return Task.FromResult(nextPsdChoice);
            };
            vm.MultiEyeSplitDialogRequested += pending =>
            {
                Assert.True(pending.PairCandidates.Count >= 1);
                return Task.FromResult(nextSplitChoice);
            };

            nextPsdChoice = new PsdImportChoice(
                PsdImportActionKind.ColorVariants,
                Variants: null,
                OrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
                IncludeBackground: false);

            nextSplitChoice = new MultiEyeSplitChoice(
                MultiEyeSplitActionKind.Pairs,
                SelectedPairs: [(0, 1)],
                SelectedSingleIndices: []);

            await vm.ImportFilesAsync([psdPath]);
            Assert.False(vm.IsBusy);
            Assert.Equal(2, vm.Assets.Count);
            Assert.All(vm.Assets, a => Assert.True(a.HasPairedRight));
            Assert.Equal(LayoutUnitMode.PAIR, vm.Config.UnitMode);

            // 2) Showcase bitmap renders cleanly with those assets
            using var showcaseBmp = exporter.RenderShowcaseBitmap(vm.ShowcasePlan, vm.AssetsById, vm.Config, targetMaxWidthPx: 1000);
            Assert.True(PsdSkiaService.HasVisibleOpaquePixels(showcaseBmp));

            // 3) Color batch -> single selection mode ("单选导入")
            nextSplitChoice = new MultiEyeSplitChoice(
                MultiEyeSplitActionKind.Singles,
                SelectedPairs: [],
                SelectedSingleIndices: [0, 2]);
            await vm.ImportFilesAsync([psdPath]);
            Assert.False(vm.IsBusy);
            Assert.Equal(6, vm.Assets.Count); // +4 single assets (2 colors x 2 selected single regions)
            Assert.Equal(LayoutUnitMode.SINGLE, vm.Config.UnitMode);

            // 4) Composite import -> unsplit or pair
            nextPsdChoice = new PsdImportChoice(PsdImportActionKind.Composite, IncludeBackground: false);
            nextSplitChoice = new MultiEyeSplitChoice(MultiEyeSplitActionKind.Unsplit, [], []);
            await vm.ImportFilesAsync([psdPath]);
            Assert.False(vm.IsBusy);
            Assert.Equal(7, vm.Assets.Count);
        }
        finally
        {
            await Task.Delay(80);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void WriteLayered4Eye2ColorPsd(string path)
    {
        const int w = 160;
        const int h = 160;
        byte[] MakeChan(Func<int, int, byte> f)
        {
            var buf = new byte[w * h];
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                buf[y * w + x] = f(x, y);
            return buf;
        }
        bool InFourEyes(int x, int y)
        {
            (int Cx, int Cy)[] centers = [(42, 42), (118, 42), (42, 118), (118, 118)];
            return centers.Any(c => (x - c.Cx) * (x - c.Cx) + (y - c.Cy) * (y - c.Cy) <= 20 * 20);
        }
        byte[][] MakeLayer(byte r, byte g, byte b, bool whiteBg) =>
        [
            MakeChan((x, y) => whiteBg ? (byte)255 : (byte)(InFourEyes(x, y) ? 255 : 0)),
            MakeChan((_, _) => r),
            MakeChan((_, _) => g),
            MakeChan((_, _) => b)
        ];

        var layers = new[]
        {
            (Name: "Background", Vis: true, Ch: MakeLayer(255, 255, 255, true)),
            (Name: "RubyRed", Vis: true, Ch: MakeLayer(230, 45, 75, false)),
            (Name: "OceanBlue", Vis: true, Ch: MakeLayer(45, 130, 235, false))
        };

        using var lms = new MemoryStream();
        void LW16(short v) { lms.WriteByte((byte)(v >> 8)); lms.WriteByte((byte)v); }
        void LWU16(ushort v) { lms.WriteByte((byte)(v >> 8)); lms.WriteByte((byte)v); }
        void LW32(int v) { lms.WriteByte((byte)(v >> 24)); lms.WriteByte((byte)(v >> 16)); lms.WriteByte((byte)(v >> 8)); lms.WriteByte((byte)v); }

        LW16((short)layers.Length);
        foreach (var l in layers)
        {
            LW32(0); LW32(0); LW32(h); LW32(w);
            LWU16(4);
            foreach (var cid in new[] { -1, 0, 1, 2 }) { LW16((short)cid); LW32(2 + w * h); }
            lms.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
            lms.WriteByte(255); lms.WriteByte(0);
            lms.WriteByte((byte)(l.Vis ? 0 : 2)); lms.WriteByte(0);
            var nb = Encoding.ASCII.GetBytes(l.Name);
            var pad = (4 - ((1 + nb.Length) % 4)) % 4;
            LW32(8 + 1 + nb.Length + pad);
            LW32(0); LW32(0);
            lms.WriteByte((byte)nb.Length); lms.Write(nb);
            for (var p = 0; p < pad; p++) lms.WriteByte(0);
        }
        foreach (var l in layers)
            for (var c = 0; c < 4; c++) { LW16(0); lms.Write(l.Ch[c]); }

        var lBytes = lms.ToArray();
        if (lBytes.Length % 2 != 0) Array.Resize(ref lBytes, lBytes.Length + 1);

        using var ms = new MemoryStream();
        void W16(ushort v) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        void W32(int v) { ms.WriteByte((byte)(v >> 24)); ms.WriteByte((byte)(v >> 16)); ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        ms.Write(Encoding.ASCII.GetBytes("8BPS")); W16(1); ms.Write(new byte[6]);
        W16(4); W32(h); W32(w); W16(8); W16(3);
        W32(0); W32(0);
        W32(4 + lBytes.Length); W32(lBytes.Length); ms.Write(lBytes);
        W16(0);
        var merged = MakeLayer(45, 130, 235, true);
        ms.Write(merged[1]); ms.Write(merged[2]); ms.Write(merged[3]); ms.Write(merged[0]);
        File.WriteAllBytes(path, ms.ToArray());
    }

    [Fact]
    public async Task WorkspaceViewModel_PaperBackground_DefaultsTransparent_TogglesAndMigratesOnce()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_bg_vm_{Guid.NewGuid():N}");
        var tempPrefs = Path.Combine(tempRoot, "prefs.json");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var prefs = new PreferencesStore(tempPrefs);
            var repo = new ProjectRepository(tempRoot);
            var vm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                repo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                new SheetExporter(),
                new PsdSkiaService(),
                prefs);

            // 1. Fresh instance starts transparent by default
            Assert.True(vm.IsPaperTransparent);
            Assert.False(vm.IsPaperWhite);
            Assert.False(vm.IsPaperCustomColor);
            Assert.Equal("透明底 PNG", vm.PaperBackgroundStatusText);
            Assert.Equal("导出透明 PNG", vm.ExportPrintPngButtonText);

            // 2. Toggle to pure white
            vm.IsPaperWhite = true;
            Assert.Equal(unchecked((int)0xFFFFFFFF), vm.Config.BackgroundColorArgb);
            Assert.True(vm.IsPaperWhite);
            Assert.False(vm.IsPaperTransparent);
            Assert.Equal("纯白底（非透明）", vm.PaperBackgroundStatusText);
            Assert.Equal("导出白底 PNG", vm.ExportPrintPngButtonText);

            // 3. Toggle to custom color & Undo back to white
            vm.IsPaperCustomColor = true;
            Assert.True(vm.IsPaperCustomColor);
            Assert.Contains("非透明", vm.PaperBackgroundStatusText);
            Assert.Equal("导出实底 PNG", vm.ExportPrintPngButtonText);

            vm.Undo();
            Assert.True(vm.IsPaperWhite);

            // 4. One-time upgrade migration on a pre-saved legacy white project
            var legacyDir = Path.Combine(tempRoot, "legacy_proj");
            var legacyPrefsFile = Path.Combine(tempRoot, "legacy_prefs.json");
            var legacyRepo = new ProjectRepository(legacyDir);
            var legacyPrefs = new PreferencesStore(legacyPrefsFile);
            var whiteCfg = new LayoutConfig(BackgroundColorArgb: unchecked((int)0xFFFFFFFF));
            var legacyProj = new IrisProject(
                "proj_legacy",
                "旧版工程",
                1000,
                1000,
                whiteCfg,
                Array.Empty<EyeAsset>(),
                new DefaultPrintLayoutEngine().GeneratePlan(Array.Empty<EyeAsset>(), whiteCfg));
            legacyRepo.SaveProject(legacyProj);

            var migratedVm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                legacyRepo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                new SheetExporter(),
                new PsdSkiaService(),
                legacyPrefs);
            await migratedVm.InitializeAsync();
            Assert.True(migratedVm.IsPaperTransparent);
            Assert.True(legacyPrefs.Current.MigratedDefaultTransparentPaper);

            // User explicitly switches back to white -> second launch must preserve white
            migratedVm.IsPaperWhite = true;
            migratedVm.FlushProjectSaveNow();

            var relaunchedVm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                legacyRepo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                new SheetExporter(),
                new PsdSkiaService(),
                new PreferencesStore(legacyPrefsFile));
            await relaunchedVm.InitializeAsync();
            Assert.True(relaunchedVm.IsPaperWhite);
            Assert.Equal(unchecked((int)0xFFFFFFFF), relaunchedVm.Config.BackgroundColorArgb);
        }
        finally
        {
            await Task.Delay(50);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WorkspaceViewModel_BatchAllAssetsCount_And_100MmLimit_WorkWithUndo()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_batch_100_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var repo = new ProjectRepository(tempRoot);
            var vm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                repo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                new SheetExporter(),
                new PsdSkiaService());

            await vm.InitializeAsync();
            Assert.True(vm.Assets.Count >= 2);

            // Set all assets count via quick preset (also switches to MIXED_BATCH cleanly)
            vm.SetAllAssetsCountPresetCommand.Execute("2");
            Assert.Equal(FillStrategy.MIXED_BATCH, vm.FillStrategy);
            Assert.Equal(2, vm.BatchAllAssetsCount);
            Assert.All(vm.Assets, a => Assert.Equal(2, a.DesiredCount));

            // Increment & decrement all assets at once
            vm.IncrementAllAssetsCountCommand.Execute(null);
            Assert.All(vm.Assets, a => Assert.Equal(3, a.DesiredCount));
            vm.DecrementAllAssetsCountCommand.Execute(null);
            Assert.All(vm.Assets, a => Assert.Equal(2, a.DesiredCount));

            // Manual BatchAllAssetsCount + Apply
            vm.BatchAllAssetsCount = 5;
            vm.ApplyBatchAllAssetsCountCommand.Execute(null);
            Assert.All(vm.Assets, a => Assert.Equal(5, a.DesiredCount));
            Assert.Contains("5 组", vm.AllAssetsCountSummary);

            // Undo restores previous 2-group counts
            vm.Undo();
            Assert.All(vm.Assets, a => Assert.Equal(2, a.DesiredCount));

            // Selected asset can reach 100mm manually while quick slider stays clamped to 18mm without snapping value back
            vm.SelectedAssetDiameterMm = 100.0;
            Assert.Equal(100.0, vm.SelectedAssetDiameterMm, 1);
            Assert.Equal(18.0, vm.SelectedAssetQuickSliderMm, 1);

            // Batch resize also allows 100mm
            await vm.ApplyBatchResizeAsync(100.0);
            Assert.All(vm.Assets, a => Assert.Equal(100f, a.NominalDiameterMm, 1));
        }
        finally
        {
            await Task.Delay(50);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WebBridgeController_BuildsStateSnapshotAndSwitchesFourUiStyles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_bridge_root_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var tempPrefs = Path.Combine(tempRoot, "prefs.json");
        try
        {
            var store = new PreferencesStore(tempPrefs);
            var repo = new ProjectRepository(tempRoot);
            var shell = new DesktopShellService();
            var mainVm = new MainViewModel(store, shell, new FakePrintService(), projectRepo: repo);
            await mainVm.Workspace.InitializeAsync();

            using var bridge = new WebBridgeController(mainVm, shell, () => false);
            var snap = bridge.BuildStateSnapshot();
            Assert.Equal(4, snap.Catalog.UiStyles.Count);
            Assert.True(snap.Workspace.HasAssets);
            Assert.NotNull(snap.Workspace.CurrentPage);

            mainVm.SetUiStyle(DesktopUiThemeStyle.CLAUDE_CODE);
            var claudeSnap = bridge.BuildStateSnapshot();
            Assert.Equal(DesktopUiThemeStyle.CLAUDE_CODE, claudeSnap.UiStyle);

            mainVm.SetUiStyle(DesktopUiThemeStyle.CODEX);
            Assert.Equal(DesktopUiThemeStyle.CODEX, store.Current.UiStyle);
            Assert.NotNull(EmbeddedStaticAssets.OpenStream("wwwroot/index.html"));

            var customPalette = new CustomThemePalette("mint", "薄荷青瓷", "#0D9488", "#F7FEFD", "#111F1E", "#EBFBF7", "#0B1514");
            mainVm.Settings.SaveCustomPalette(customPalette);
            var palSnap = bridge.BuildStateSnapshot();
            Assert.True(palSnap.CustomPaletteEnabled);
            Assert.Equal("#0D9488", palSnap.ActiveCustomPalette?.AccentHex);
            Assert.Single(palSnap.SavedCustomPalettes);

            mainVm.Settings.ResetCustomPalette();
            Assert.False(bridge.BuildStateSnapshot().CustomPaletteEnabled);

            mainVm.Settings.ApplyCustomPalette(customPalette);
            Assert.True(bridge.BuildStateSnapshot().CustomPaletteEnabled);

            mainVm.Settings.DeleteCustomPalette("mint");
            var deletedSnap = bridge.BuildStateSnapshot();
            Assert.False(deletedSnap.CustomPaletteEnabled);
            Assert.Empty(deletedSnap.SavedCustomPalettes);
        }
        finally
        {
            await Task.Delay(50);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BackgroundClassifier_DoesNotHideFullPageTransparentEyeArtworkLayer()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_bg_cls_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var artPsd = Path.Combine(tempRoot, "transparent_fullpage_art.psd");
            WriteTwoLayerPsd(artPsd, bottomName: "图层 7", bottomL: 2, bottomT: 1, bottomR: 98, bottomB: 99, bottomOpaqueSolidWhite: false);
            var parser = new PsdBinaryParser();
            var artDoc = parser.ParseMetadata(artPsd);
            var bgIdsArt = PsdLayerClassifier.FindBackgroundLayerIds(artDoc, artPsd, parser);
            Assert.Empty(bgIdsArt);

            var whitePsd = Path.Combine(tempRoot, "unnamed_solid_white_bg.psd");
            WriteTwoLayerPsd(whitePsd, bottomName: "Layer 0", bottomL: 0, bottomT: 0, bottomR: 100, bottomB: 100, bottomOpaqueSolidWhite: true);
            var whiteDoc = parser.ParseMetadata(whitePsd);
            var bgIdsWhite = PsdLayerClassifier.FindBackgroundLayerIds(whiteDoc, whitePsd, parser);
            Assert.Single(bgIdsWhite);
            Assert.Contains(whiteDoc.LayersTopToBottom.Last().Node.Id, bgIdsWhite);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SelfContainedLumiProjectBundle_RoundTripsAssetsEvenAfterOriginalFilesDeleted()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_bundle_{Guid.NewGuid():N}");
        var repoRoot1 = Path.Combine(tempRoot, "repo1");
        var repoRoot2 = Path.Combine(tempRoot, "repo2");
        var srcDir = Path.Combine(tempRoot, "sources");
        Directory.CreateDirectory(repoRoot1);
        Directory.CreateDirectory(repoRoot2);
        Directory.CreateDirectory(srcDir);

        try
        {
            var leftPath = Path.Combine(srcDir, "eye_L.png");
            var rightPath = Path.Combine(srcDir, "eye_R.png");
            var expectedL = new SKColor(28, 128, 224, 255);
            var expectedR = new SKColor(220, 72, 136, 255);

            using (var bl = SkiaBitmapCodec.CreateUnpremulBitmap(16, 16))
            {
                bl.Erase(expectedL);
                SkiaBitmapCodec.SaveBitmapAsPng(bl, leftPath);
            }
            using (var br = SkiaBitmapCodec.CreateUnpremulBitmap(16, 16))
            {
                br.Erase(expectedR);
                SkiaBitmapCodec.SaveBitmapAsPng(br, rightPath);
            }

            var asset = EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a1", "测试双色", "#01", EyeSourceType.IMAGE, leftPath, rightPath), 14f);
            var cfg = new LayoutConfig(UnitMode: LayoutUnitMode.PAIR);
            var plan = new DefaultPrintLayoutEngine().GeneratePlan([asset], cfg);
            var proj = new IrisProject("proj_orig", "打包测试工程", 1000, 2000, cfg, [asset], plan);

            var repo1 = new ProjectRepository(repoRoot1);
            var lumiFile = Path.Combine(tempRoot, "portable_backup.lumi");
            await repo1.ExportProjectBundleFileAsync(proj, lumiFile);
            Assert.True(File.Exists(lumiFile));

            // Delete original source images before importing .lumi into fresh repo2
            Directory.Delete(srcDir, recursive: true);

            var repo2 = new ProjectRepository(repoRoot2);
            var imported = await repo2.ImportProjectFromFileAsync(lumiFile);
            Assert.Equal("打包测试工程", imported.Name);
            var restored = Assert.Single(imported.EffectiveAssets);
            Assert.True(File.Exists(restored.LocalBitmapPath));
            Assert.True(File.Exists(restored.PairedRightBitmapPath));

            using var decL = SkiaBitmapCodec.DecodeFile(restored.LocalBitmapPath);
            using var decR = SkiaBitmapCodec.DecodeFile(restored.PairedRightBitmapPath!);
            Assert.NotNull(decL);
            Assert.NotNull(decR);
            Assert.Equal(expectedL, decL!.GetPixel(8, 8));
            Assert.Equal(expectedR, decR!.GetPixel(8, 8));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void WriteTwoLayerPsd(string path, string bottomName, int bottomL, int bottomT, int bottomR, int bottomB, bool bottomOpaqueSolidWhite)
    {
        const int docW = 100, docH = 100;
        var bw = bottomR - bottomL;
        var bh = bottomB - bottomT;

        var bottomCh = new byte[4][];
        for (var c = 0; c < 4; c++) bottomCh[c] = new byte[bw * bh];
        for (var y = 0; y < bh; y++)
        for (var x = 0; x < bw; x++)
        {
            var idx = y * bw + x;
            if (bottomOpaqueSolidWhite)
            {
                bottomCh[0][idx] = 255; bottomCh[1][idx] = 255; bottomCh[2][idx] = 255; bottomCh[3][idx] = 255;
            }
            else
            {
                var gx = bottomL + x;
                var gy = bottomT + y;
                var inEye = (gx - 70) * (gx - 70) + (gy - 70) * (gy - 70) <= 15 * 15;
                bottomCh[0][idx] = inEye ? (byte)255 : (byte)0;
                bottomCh[1][idx] = inEye ? (byte)40 : (byte)0;
                bottomCh[2][idx] = inEye ? (byte)160 : (byte)0;
                bottomCh[3][idx] = inEye ? (byte)240 : (byte)0;
            }
        }

        const int tw = 40, th = 40;
        var topCh = Enumerable.Range(0, 4).Select(c =>
        {
            var buf = new byte[tw * th];
            Array.Fill(buf, c switch { 0 => (byte)255, 1 => (byte)220, 2 => (byte)60, _ => (byte)90 });
            return buf;
        }).ToArray();

        using var lms = new MemoryStream();
        void LW16(short v) { lms.WriteByte((byte)(v >> 8)); lms.WriteByte((byte)v); }
        void LWU16(ushort v) { lms.WriteByte((byte)(v >> 8)); lms.WriteByte((byte)v); }
        void LW32(int v) { lms.WriteByte((byte)(v >> 24)); lms.WriteByte((byte)(v >> 16)); lms.WriteByte((byte)(v >> 8)); lms.WriteByte((byte)v); }

        void WriteLayerHeader(string name, int t, int l, int b, int r, int chCount)
        {
            var cw = r - l; var ch = b - t;
            LW32(t); LW32(l); LW32(b); LW32(r);
            LWU16((ushort)chCount);
            foreach (var cid in new[] { -1, 0, 1, 2 }) { LW16((short)cid); LW32(2 + cw * ch); }
            lms.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
            lms.WriteByte(255); lms.WriteByte(0); lms.WriteByte(0); lms.WriteByte(0);
            var nb = Encoding.UTF8.GetBytes(name);
            var pad = (4 - ((1 + nb.Length) % 4)) % 4;
            LW32(8 + 1 + nb.Length + pad);
            LW32(0); LW32(0);
            lms.WriteByte((byte)nb.Length); lms.Write(nb);
            for (var p = 0; p < pad; p++) lms.WriteByte(0);
        }

        LW16(2);
        WriteLayerHeader(bottomName, bottomT, bottomL, bottomB, bottomR, 4);
        WriteLayerHeader("TopEye", 5, 5, 45, 45, 4);
        for (var c = 0; c < 4; c++) { LW16(0); lms.Write(bottomCh[c]); }
        for (var c = 0; c < 4; c++) { LW16(0); lms.Write(topCh[c]); }

        var lBytes = lms.ToArray();
        if (lBytes.Length % 2 != 0) Array.Resize(ref lBytes, lBytes.Length + 1);

        using var ms = new MemoryStream();
        void W16(ushort v) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        void W32(int v) { ms.WriteByte((byte)(v >> 24)); ms.WriteByte((byte)(v >> 16)); ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        ms.Write(Encoding.ASCII.GetBytes("8BPS")); W16(1); ms.Write(new byte[6]);
        W16(4); W32(docH); W32(docW); W16(8); W16(3);
        W32(0); W32(0);
        W32(4 + lBytes.Length); W32(lBytes.Length); ms.Write(lBytes);
        W16(0);
        for (var c = 0; c < 4; c++) ms.Write(new byte[docW * docH]);
        File.WriteAllBytes(path, ms.ToArray());
    }
}
