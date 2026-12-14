using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using SkiaSharp;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class QuickBatchExportTests
{
    [Fact]
    public void ParseSpecText_SupportsChineseSeparatorsAndMixedSingleAndComboSizes()
    {
        var parsed = QuickBatchExportPlanner.ParseSpecText("13, 12、10; 7+8，4和5\n6.5 9.5");
        Assert.Equal(6, parsed.Count);
        Assert.Equal([13f], parsed[0].SizesMm);
        Assert.Equal([12f], parsed[1].SizesMm);
        Assert.Equal([10f], parsed[2].SizesMm);
        Assert.Equal([7f, 8f], parsed[3].SizesMm);
        Assert.Equal([4f, 5f], parsed[4].SizesMm);
        Assert.Equal([6.5f, 9.5f], parsed[5].SizesMm);
    }

    [Fact]
    public void DefaultFiveSheetBatch_13_12_10_7Plus8_4Plus5_GeneratesCleanFilenamesAndIsolatedRegions()
    {
        var baseAssets = new[]
        {
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a1", "蓝紫", "#01", DesiredCount: 2, ImportGroupId: "grp_lian", ImportGroupName: "恋", ColorFamilyId: "cf_purple"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a2", "蓝紫爱心", "#02", DesiredCount: 2, ImportGroupId: "grp_lian", ImportGroupName: "恋", ColorFamilyId: "cf_purple"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a3", "樱粉", "#03", DesiredCount: 2, ImportGroupId: "grp_lian", ImportGroupName: "恋", ColorFamilyId: "cf_pink"), 12f),
        };

        var baseCfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            UnitMode: LayoutUnitMode.SINGLE,
            GroupSplitDirection: GroupSplitDirection.TOP_BOTTOM,
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var naming = new ExportNamingConfig(ExportFileNameBuilder.DefaultTemplate, CustomBaseName: "", ExportTag: "UV");
        var engine = new DefaultPrintLayoutEngine();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var defaultJobs = QuickBatchExportPlanner.CreateDefaultJobs();
        Assert.Equal(5, defaultJobs.Count);

        var generatedNames = new List<string>();
        foreach (var job in defaultJobs)
        {
            var prepared = QuickBatchExportPlanner.BuildJobWorkspace(baseAssets, job, baseCfg);
            Assert.NotNull(prepared);
            var plan = engine.GeneratePlan(prepared!.Assets, prepared.Config);
            var page = Assert.Single(plan.EffectivePages);
            Assert.NotEmpty(page.Items);

            var rawName = QuickBatchExportPlanner.BuildJobFileBaseName(prepared, naming, "工程", null);
            var uniq = QuickBatchExportPlanner.DeduplicateFileName(rawName, usedNames);
            generatedNames.Add(uniq);

            if (job.SizesMm.Count == 1)
            {
                var target = job.SizesMm[0];
                Assert.All(page.Items, it => Assert.InRange(it.PrintedHeightMm, target - 0.08f, target + 0.08f));
            }
            else
            {
                // 7+8 and 4+5 must place smaller size in upper region and larger size in lower region without overlap
                var sz0 = job.SizesMm[0];
                var sz1 = job.SizesMm[1];
                var topItems = page.Items.Where(it => MathF.Abs(it.PrintedHeightMm - sz0) < 0.1f).ToList();
                var botItems = page.Items.Where(it => MathF.Abs(it.PrintedHeightMm - sz1) < 0.1f).ToList();
                Assert.NotEmpty(topItems);
                Assert.NotEmpty(botItems);
                Assert.True(topItems.Max(i => i.EffectiveCenterYMm + i.PrintedHeightMm * 0.5f) <
                            botItems.Min(i => i.EffectiveCenterYMm - i.PrintedHeightMm * 0.5f) + 0.05f,
                    $"Expected {sz0}mm above {sz1}mm in TOP_BOTTOM split");
            }
        }

        Assert.Equal(["恋-13-UV", "恋-12-UV", "恋-10-UV", "恋-7_8-UV", "恋-4_5-UV"], generatedNames);

        // Original workspace assets must remain untouched at 12mm
        Assert.All(baseAssets, a => Assert.InRange(a.NominalDiameterMm, 11.95f, 12.05f));
    }

    [Fact]
    public void MultiSizeCombo_LeftRightOverride_PartitionsSmallOnLeftAndLargeOnRight()
    {
        var baseAssets = new[]
        {
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a1", "色1", "#01", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "组A"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a2", "色2", "#02", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "组A"), 12f),
        };
        var baseCfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            UnitMode: LayoutUnitMode.SINGLE,
            GroupSplitDirection: GroupSplitDirection.TOP_BOTTOM,
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var job = new QuickBatchJobItem("lr_7_8", [7f, 8f], QuickBatchSplitOverride.LEFT_RIGHT, Enabled: true);
        var prepared = QuickBatchExportPlanner.BuildJobWorkspace(baseAssets, job, baseCfg)!;
        Assert.Equal(GroupSplitDirection.LEFT_RIGHT, prepared.Config.GroupSplitDirection);

        var page = Assert.Single(new DefaultPrintLayoutEngine().GeneratePlan(prepared.Assets, prepared.Config).EffectivePages);
        var leftItems = page.Items.Where(i => MathF.Abs(i.PrintedHeightMm - 7f) < 0.1f).ToList();
        var rightItems = page.Items.Where(i => MathF.Abs(i.PrintedHeightMm - 8f) < 0.1f).ToList();
        Assert.NotEmpty(leftItems);
        Assert.NotEmpty(rightItems);
        Assert.True(leftItems.Max(i => i.EffectiveCenterXMm + i.PrintedWidthMm * 0.5f) <
                    rightItems.Min(i => i.EffectiveCenterXMm - i.PrintedWidthMm * 0.5f) + 0.05f);
    }

    [Fact]
    public void SourceScopeSelection_SupportsAllEnabledAndSpecificGroupAndDeduplicatesCollisions()
    {
        var g1 = new EyeAsset("e1", "一", "#01", ImportGroupId: "g1", ImportGroupName: "恋", Enabled: true);
        var g2 = new EyeAsset("e2", "二", "#02", ImportGroupId: "g2", ImportGroupName: "蝶", Enabled: true);
        var g3Disabled = new EyeAsset("e3", "三", "#03", ImportGroupId: "g3", ImportGroupName: "停用组", Enabled: false);

        var allEnabled = QuickBatchExportPlanner.SelectSourceAssets([g1, g2, g3Disabled], QuickBatchExportPlanner.AllEnabledScope);
        Assert.Equal(["e1", "e2"], allEnabled.Select(a => a.Id).ToArray());

        var onlyG2 = QuickBatchExportPlanner.SelectSourceAssets([g1, g2, g3Disabled], "g2");
        Assert.Equal(["e2"], onlyG2.Select(a => a.Id).ToArray());

        var onlyG3 = QuickBatchExportPlanner.SelectSourceAssets([g1, g2, g3Disabled], "g3");
        Assert.Equal(["e3"], onlyG3.Select(a => a.Id).ToArray());

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("恋-7_8", QuickBatchExportPlanner.DeduplicateFileName("恋-7_8", used));
        Assert.Equal("恋-7_8-2", QuickBatchExportPlanner.DeduplicateFileName("恋-7_8", used));
        Assert.Equal("恋-7_8-3", QuickBatchExportPlanner.DeduplicateFileName("恋-7_8", used));
    }

    [Fact]
    public async Task EndToEndQuickBatch_ExportsMultipleCmykPsdsWithDistinctSizes()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_qb_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcPng = Path.Combine(tmpDir, "eye.png");
            using (var bmp = SkiaBitmapCodec.CreateUnpremulBitmap(120, 120))
            {
                using (var c = new SKCanvas(bmp))
                {
                    c.Clear(SKColors.Transparent);
                    using var p = new SKPaint { IsAntialias = true, Color = new SKColor(158, 109, 171, 255) };
                    c.DrawCircle(60, 60, 54, p);
                }
                SkiaBitmapCodec.SaveBitmapAsPng(bmp, srcPng, 300);
            }

            var srcAsset = new EyeAsset("e1", "紫瞳", "#01", LocalBitmapPath: srcPng, OriginalWidthPx: 120, OriginalHeightPx: 120,
                ImportGroupId: "grp_a", ImportGroupName: "恋", DesiredCount: 1);
            var cfg = new LayoutConfig(
                PaperPresetId: "custom", PaperWidthMm: 80f, PaperHeightMm: 60f, Dpi: 150,
                BackgroundColorArgb: 0, ColorMode: OutputColorMode.CMYK,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE, UnitMode: LayoutUnitMode.SINGLE,
                Guides: new PrintGuidesConfig(CutCircleEnabled: false, LabelEnabled: false, ColorCalibrationBarEnabled: false));
            var naming = new ExportNamingConfig(ExportFileNameBuilder.DefaultTemplate, "", "水贴");
            var engine = new DefaultPrintLayoutEngine();
            var exporter = new SheetExporter();
            var parser = new PsdBinaryParser();

            var jobs = new[]
            {
                new QuickBatchJobItem("j1", [13f]),
                new QuickBatchJobItem("j2", [7f, 8f], QuickBatchSplitOverride.TOP_BOTTOM)
            };
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var job in jobs)
            {
                var prepared = QuickBatchExportPlanner.BuildJobWorkspace([srcAsset], job, cfg)!;
                var plan = engine.GeneratePlan(prepared.Assets, prepared.Config);
                var baseName = QuickBatchExportPlanner.DeduplicateFileName(
                    QuickBatchExportPlanner.BuildJobFileBaseName(prepared, naming, "P", null), used);
                var outPsd = Path.Combine(tmpDir, $"{baseName}.psd");
                await exporter.ExportPrintPsdAsync(
                    plan.EffectivePages[0],
                    prepared.Assets.ToDictionary(a => a.Id),
                    prepared.Config,
                    outPsd);
                Assert.True(File.Exists(outPsd));
                var meta = parser.ParseMetadata(outPsd);
                Assert.Equal(PsdColorMode.Cmyk, meta.Header.ColorMode);
            }

            Assert.True(File.Exists(Path.Combine(tmpDir, "恋-13-水贴.psd")));
            Assert.True(File.Exists(Path.Combine(tmpDir, "恋-7_8-水贴.psd")));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void ParseSpecText_SupportsInlineGroupWeightSyntax()
    {
        var parsed = QuickBatchExportPlanner.ParseSpecText("4(-2)+5+6, 7(-1)+8(+2), 13");
        Assert.Equal(3, parsed.Count);
        Assert.Equal([4f, 5f, 6f], parsed[0].SizesMm);
        Assert.Equal([-2, 0, 0], parsed[0].SizeWeightDeltas);
        Assert.Equal([7f, 8f], parsed[1].SizesMm);
        Assert.Equal([-1, 2], parsed[1].SizeWeightDeltas);
        Assert.Equal([13f], parsed[2].SizesMm);
        Assert.Null(parsed[2].SizeWeightDeltas);
    }

    [Fact]
    public void MultiSizeCombo_4_5_6_GroupWeightReducesSlot4ZoneAndCount_InBothTopBottomAndLeftRight()
    {
        var baseAssets = new[]
        {
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("red", "红色", "#01", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("blue", "蓝色", "#02", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("purple", "紫色", "#03", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f),
        };
        var engine = new DefaultPrintLayoutEngine();

        foreach (var split in new[] { QuickBatchSplitOverride.TOP_BOTTOM, QuickBatchSplitOverride.LEFT_RIGHT })
        {
            var baseCfg = new LayoutConfig(
                PaperPresetId: PaperPresets.A4.Id,
                PaperWidthMm: PaperPresets.A4.WidthMm,
                PaperHeightMm: PaperPresets.A4.HeightMm,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
                UnitMode: LayoutUnitMode.SINGLE,
                Guides: new PrintGuidesConfig(LabelEnabled: false));

            var equalJob = new QuickBatchJobItem("eq_456", [4f, 5f, 6f], split, Enabled: true);
            var less4Job = new QuickBatchJobItem("less4_456", [4f, 5f, 6f], split, Enabled: true, SizeWeightDeltas: [-3, 0, 0]);

            var eqPrep = QuickBatchExportPlanner.BuildJobWorkspace(baseAssets, equalJob, baseCfg)!;
            var lessPrep = QuickBatchExportPlanner.BuildJobWorkspace(baseAssets, less4Job, baseCfg)!;

            var eqPage = Assert.Single(engine.GeneratePlan(eqPrep.Assets, eqPrep.Config).EffectivePages);
            var lessPage = Assert.Single(engine.GeneratePlan(lessPrep.Assets, lessPrep.Config).EffectivePages);

            var eq4Count = eqPage.Items.Count(i => MathF.Abs(i.PrintedHeightMm - 4f) < 0.1f);
            var eq5Count = eqPage.Items.Count(i => MathF.Abs(i.PrintedHeightMm - 5f) < 0.1f);
            var eq6Count = eqPage.Items.Count(i => MathF.Abs(i.PrintedHeightMm - 6f) < 0.1f);

            var less4Count = lessPage.Items.Count(i => MathF.Abs(i.PrintedHeightMm - 4f) < 0.1f);
            var less5Count = lessPage.Items.Count(i => MathF.Abs(i.PrintedHeightMm - 5f) < 0.1f);
            var less6Count = lessPage.Items.Count(i => MathF.Abs(i.PrintedHeightMm - 6f) < 0.1f);

            Assert.True(less4Count < eq4Count, $"[{split}] Expected 4mm count to drop when weighted -3: equal={eq4Count}, weighted={less4Count}");
            Assert.True(less5Count + less6Count > eq5Count + eq6Count,
                $"[{split}] Expected 5mm+6mm counts to grow when 4mm is weighted -3: equal={eq5Count + eq6Count}, weighted={less5Count + less6Count}");
        }
    }

    [Fact]
    public void QuickBatch_PerJobAndGlobalAssetWeightOverrides_ReducesRedIn456WithoutChanging13()
    {
        var baseAssets = new[]
        {
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("red", "红色", "#01", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("blue", "蓝色", "#02", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f),
            EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("purple", "紫色", "#03", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f),
        };
        var baseCfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            UnitMode: LayoutUnitMode.SINGLE,
            GroupSplitDirection: GroupSplitDirection.TOP_BOTTOM,
            Guides: new PrintGuidesConfig(LabelEnabled: false));
        var engine = new DefaultPrintLayoutEngine();

        // Job A: 4+5+6 with 4mm group weight -2 AND red asset weight -3
        var job456 = new QuickBatchJobItem(
            "j456",
            [4f, 5f, 6f],
            QuickBatchSplitOverride.TOP_BOTTOM,
            Enabled: true,
            SizeWeightDeltas: [-2, 0, 0],
            AssetWeightDeltaOverrides: new Dictionary<string, int> { ["red"] = -3 });
        var prep456 = QuickBatchExportPlanner.BuildJobWorkspace(baseAssets, job456, baseCfg)!;
        var page456 = Assert.Single(engine.GeneratePlan(prep456.Assets, prep456.Config).EffectivePages);

        var red456 = page456.Items.Count(i => i.AssetId.EndsWith("_red", StringComparison.Ordinal));
        var blue456 = page456.Items.Count(i => i.AssetId.EndsWith("_blue", StringComparison.Ordinal));
        var purple456 = page456.Items.Count(i => i.AssetId.EndsWith("_purple", StringComparison.Ordinal));
        Assert.True(red456 < blue456 && red456 < purple456,
            $"Expected red count ({red456}) < blue ({blue456}) and purple ({purple456}) in 4+5+6 sheet");

        // Job B: 13mm without per-job override keeps balanced counts
        var job13 = new QuickBatchJobItem("j13", [13f]);
        var prep13 = QuickBatchExportPlanner.BuildJobWorkspace(baseAssets, job13, baseCfg)!;
        var page13 = Assert.Single(engine.GeneratePlan(prep13.Assets, prep13.Config).EffectivePages);
        var red13 = page13.Items.Count(i => i.AssetId.EndsWith("_red", StringComparison.Ordinal));
        var blue13 = page13.Items.Count(i => i.AssetId.EndsWith("_blue", StringComparison.Ordinal));
        Assert.True(Math.Abs(red13 - blue13) <= page13.Items.Count / 6,
            $"Unmodified 13mm sheet should stay balanced: red={red13}, blue={blue13}");

        // Global batch override applies to 13mm when per-job override is absent
        var prep13GlobalRedLess = QuickBatchExportPlanner.BuildJobWorkspace(
            baseAssets, job13, baseCfg, new Dictionary<string, int> { ["red"] = -3 })!;
        var page13Global = Assert.Single(engine.GeneratePlan(prep13GlobalRedLess.Assets, prep13GlobalRedLess.Config).EffectivePages);
        var red13Global = page13Global.Items.Count(i => i.AssetId.EndsWith("_red", StringComparison.Ordinal));
        var blue13Global = page13Global.Items.Count(i => i.AssetId.EndsWith("_blue", StringComparison.Ordinal));
        Assert.True(red13Global < blue13Global,
            $"Global red=-3 override should reduce red on 13mm sheet: red={red13Global}, blue={blue13Global}");
    }

    [Fact]
    public void ZoneLabel_NineAndEightSplit_ReservesCleanBlankStripWithZeroEyeOverlapAndLabels9And8()
    {
        var g9 = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("e9", "九号", "#01", DesiredCount: 2, ImportGroupId: "grp_9", ImportGroupName: "9mm组"), 9f);
        var g8 = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("e8", "八号", "#02", DesiredCount: 2, ImportGroupId: "grp_8", ImportGroupName: "8mm组"), 8f);
        var engine = new DefaultPrintLayoutEngine();

        // 1. TOP_BOTTOM + RIGHT_STRIP (14mm reserved blank band on right)
        var cfgRight = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            UnitMode: LayoutUnitMode.SINGLE,
            GroupSplitDirection: GroupSplitDirection.TOP_BOTTOM,
            Guides: new PrintGuidesConfig(LabelEnabled: false),
            ZoneLabel: new ZoneLabelConfig(
                Enabled: true,
                Placement: ZoneLabelPlacement.RIGHT_STRIP,
                ReserveBandMm: 14f,
                FontSizePt: 22f));

        var pageR = Assert.Single(engine.GeneratePlan([g9, g8], cfgRight).EffectivePages);
        var labelsR = pageR.EffectiveZoneLabels;
        Assert.Equal(2, labelsR.Count);
        Assert.Equal(["9", "8"], labelsR.Select(l => l.Text).ToArray());

        // Right strip starts at 210 - 8 - 14 = 188mm; NO eye may encroach into the 14mm reserved strip!
        const float stripStartX = 210f - 8f - 14f;
        Assert.All(pageR.Items, it =>
            Assert.True(it.EffectiveCenterXMm + it.PrintedWidthMm * 0.5f <= stripStartX + 0.05f,
                $"Eye at X={it.EffectiveCenterXMm:F2} encroached into right reserved strip (> {stripStartX})"));
        // Label "9" sits above label "8" inside the right strip
        Assert.InRange(labelsR[0].EffectiveCenterXMm, stripStartX, 202f);
        Assert.InRange(labelsR[1].EffectiveCenterXMm, stripStartX, 202f);
        Assert.True(labelsR[0].EffectiveCenterYMm < labelsR[1].EffectiveCenterYMm - 20f);

        // 2. LEFT_RIGHT + TOP_STRIP + Prefix/Suffix + CustomText + ManualOffset
        var cfgTop = cfgRight with
        {
            GroupSplitDirection = GroupSplitDirection.LEFT_RIGHT,
            ZoneLabel = new ZoneLabelConfig(
                Enabled: true,
                Placement: ZoneLabelPlacement.TOP_STRIP,
                ReserveBandMm: 14f,
                FontSizePt: 20f,
                Suffix: "mm",
                CustomTextByZoneKey: new Dictionary<string, string> { ["size_8"] = "小8" },
                ManualOffsetsByZoneKey: new Dictionary<string, ZoneLabelOffsetMm> { ["size_9"] = new(3.5f, -1.2f) })
        };
        var pageT = Assert.Single(engine.GeneratePlan([g9, g8], cfgTop).EffectivePages);
        var labelsT = pageT.EffectiveZoneLabels;
        Assert.Equal(2, labelsT.Count);
        Assert.Equal(["9mm", "小8"], labelsT.Select(l => l.Text).ToArray());
        // Top strip ends at 8 + 14 = 22mm; NO eye may encroach into top reserved strip
        Assert.All(pageT.Items, it =>
            Assert.True(it.EffectiveCenterYMm - it.PrintedHeightMm * 0.5f >= 22f - 0.05f));
        Assert.Equal(3.5f, labelsT[0].ManualOffsetXMm, 2);
        Assert.Equal(-1.2f, labelsT[0].ManualOffsetYMm, 2);
        Assert.True(labelsT[0].CenterXMm < labelsT[1].CenterXMm - 20f);
    }

    [Fact]
    public async Task ZoneLabel_ExportPngPsdPdf_RendersInkPixelsInReservedBlankStrip()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_zlabel_exp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcPng = Path.Combine(tmpDir, "eye.png");
            using (var bmp = SkiaBitmapCodec.CreateUnpremulBitmap(100, 100))
            {
                using (var c = new SKCanvas(bmp))
                {
                    c.Clear(SKColors.Transparent);
                    using var p = new SKPaint { IsAntialias = true, Color = new SKColor(60, 140, 220, 255) };
                    c.DrawCircle(50, 50, 44, p);
                }
                SkiaBitmapCodec.SaveBitmapAsPng(bmp, srcPng, 300);
            }

            var a9 = EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a9", "九", "#01", LocalBitmapPath: srcPng, OriginalWidthPx: 100, OriginalHeightPx: 100,
                    ImportGroupId: "g9", ImportGroupName: "9组", DesiredCount: 1), 9f);
            var a8 = EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("a8", "八", "#02", LocalBitmapPath: srcPng, OriginalWidthPx: 100, OriginalHeightPx: 100,
                    ImportGroupId: "g8", ImportGroupName: "8组", DesiredCount: 1), 8f);

            var cfg = new LayoutConfig(
                PaperPresetId: "custom", PaperWidthMm: 80f, PaperHeightMm: 60f, Dpi: 150,
                Margins: new MarginsMm(4f, 4f, 4f, 4f),
                BackgroundColorArgb: 0,
                ColorMode: OutputColorMode.RGB,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
                UnitMode: LayoutUnitMode.SINGLE,
                GroupSplitDirection: GroupSplitDirection.TOP_BOTTOM,
                Guides: new PrintGuidesConfig(CutCircleEnabled: false, LabelEnabled: false, ColorCalibrationBarEnabled: false),
                ZoneLabel: new ZoneLabelConfig(
                    Enabled: true,
                    Placement: ZoneLabelPlacement.RIGHT_STRIP,
                    ReserveBandMm: 14f,
                    FontSizePt: 24f,
                    ColorArgb: unchecked((int)0xFF111827)));

            var plan = new DefaultPrintLayoutEngine().GeneratePlan([a9, a8], cfg);
            var page = Assert.Single(plan.EffectivePages);
            Assert.Equal(["9", "8"], page.EffectiveZoneLabels.Select(l => l.Text).ToArray());

            var assetsMap = new Dictionary<string, EyeAsset> { [a9.Id] = a9, [a8.Id] = a8 };
            var exporter = new SheetExporter();
            var outPng = Path.Combine(tmpDir, "zlabel.png");
            var outPsd = Path.Combine(tmpDir, "zlabel.psd");
            var outPdf = Path.Combine(tmpDir, "zlabel.pdf");

            await exporter.ExportPrintPngAsync(page, assetsMap, cfg, outPng);
            await exporter.ExportPrintPsdAsync(page, assetsMap, cfg, outPsd);
            await exporter.ExportPrintPdfAsync(plan, assetsMap, cfg, outPdf);

            Assert.True(File.Exists(outPng));
            Assert.True(File.Exists(outPsd));
            Assert.True(File.Exists(outPdf) && new FileInfo(outPdf).Length > 500);

            // Verify rendered dark label pixels inside the right reserved strip of exported PNG
            using var decodedPng = SkiaBitmapCodec.DecodeFile(outPng)!;
            var px = SkiaBitmapCodec.ReadArgbPixels(decodedPng);
            var pxPerMm = 150f / 25.4f;
            var stripX0 = (int)((80f - 4f - 14f) * pxPerMm);
            var stripX1 = Math.Min(decodedPng.Width - 1, (int)((80f - 4f) * pxPerMm));
            var darkInkPixelsInStrip = 0;
            for (var y = 0; y < decodedPng.Height; y++)
            for (var x = stripX0; x <= stripX1; x++)
            {
                var pVal = px[y * decodedPng.Width + x];
                if (((pVal >> 24) & 0xFF) > 180 && ((pVal >> 16) & 0xFF) < 60)
                    darkInkPixelsInStrip++;
            }
            Assert.True(darkInkPixelsInStrip >= 30, $"Expected dark rendered '9'/'8' ink pixels inside right blank strip, got {darkInkPixelsInStrip}");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void ZoneLabel_QuickBatchInheritsPlacementAndClearsSingleCanvasManualOffsets()
    {
        var src = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("a1", "紫瞳", "#01", ImportGroupId: "grp_1", ImportGroupName: "恋"), 12f);
        var baseCfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            UnitMode: LayoutUnitMode.SINGLE,
            Guides: new PrintGuidesConfig(LabelEnabled: false),
            ZoneLabel: new ZoneLabelConfig(
                Enabled: true,
                Placement: ZoneLabelPlacement.RIGHT_STRIP,
                ReserveBandMm: 12f,
                CustomTextByZoneKey: new Dictionary<string, string> { ["size_12"] = "旧手写" },
                ManualOffsetsByZoneKey: new Dictionary<string, ZoneLabelOffsetMm> { ["size_12"] = new(10f, 10f) }));

        var job98 = new QuickBatchJobItem("qb_98", [9f, 8f], QuickBatchSplitOverride.TOP_BOTTOM);
        var prepared = QuickBatchExportPlanner.BuildJobWorkspace([src], job98, baseCfg)!;
        Assert.True(prepared.Config.EffectiveZoneLabel.Enabled);
        Assert.Null(prepared.Config.EffectiveZoneLabel.ManualOffsetsByZoneKey);
        Assert.Null(prepared.Config.EffectiveZoneLabel.CustomTextByZoneKey);

        var page = Assert.Single(new DefaultPrintLayoutEngine().GeneratePlan(prepared.Assets, prepared.Config).EffectivePages);
        Assert.Equal(["9", "8"], page.EffectiveZoneLabels.Select(l => l.Text).ToArray());
    }
}
