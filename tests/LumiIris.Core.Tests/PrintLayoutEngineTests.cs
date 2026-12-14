using System;
using System.Collections.Generic;
using System.Linq;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class PrintLayoutEngineTests
{
    private readonly DefaultPrintLayoutEngine _engine = new();

    private static EyeAsset SampleAsset(string id = "a1", float diameterMm = 14f, int count = 4) => new(
        Id: id,
        Name: "Blue Starry",
        Code: "#01",
        LocalBitmapPath: "/tmp/sample.png",
        NominalDiameterMm: diameterMm,
        TargetWidthMm: diameterMm,
        TargetHeightMm: diameterMm,
        DesiredCount: count);

    private static void AssertAllItemsWithinPageMargins(LayoutPlan plan, LayoutConfig cfg)
    {
        var labelExtraH = cfg.EffectiveGuides.LabelEnabled ? 3.2f : 0f;
        var bleed = Math.Max(0f, cfg.EffectiveGuides.BleedMm);
        var m = cfg.EffectiveMargins;
        foreach (var page in plan.EffectivePages)
        {
            var minX = Math.Max(0f, m.Left) + bleed;
            var minY = Math.Max(0f, m.Top) + bleed;
            var maxX = Math.Max(minX + 5f, page.WidthMm - Math.Max(0f, m.Right) - bleed);
            var maxY = Math.Max(minY + 5f, page.HeightMm - Math.Max(0f, m.Bottom) - bleed);
            foreach (var item in page.Items)
            {
                if (item.Deleted) continue;
                var left = item.EffectiveCenterXMm - item.PrintedWidthMm * 0.5f;
                var right = item.EffectiveCenterXMm + item.PrintedWidthMm * 0.5f;
                var top = item.EffectiveCenterYMm - item.PrintedHeightMm * 0.5f;
                var bottom = item.EffectiveCenterYMm + item.PrintedHeightMm * 0.5f + labelExtraH;
                Assert.True(left >= minX - 0.05f, $"Left overflow: {left} < {minX} ({item.InstanceId})");
                Assert.True(right <= maxX + 0.05f, $"Right overflow: {right} > {maxX} ({item.InstanceId})");
                Assert.True(top >= minY - 0.05f, $"Top overflow: {top} < {minY} ({item.InstanceId})");
                Assert.True(bottom <= maxY + 0.05f, $"Bottom overflow: {bottom} > {maxY} ({item.InstanceId})");
            }
        }
    }

    [Fact]
    public void OpticalCompensation_ShrinksPrintedDiameter()
    {
        var cfg = new LayoutConfig(
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.MIXED_BATCH,
            OpticalCompensation: new OpticalCompensationConfig(Enabled: true, MagnificationFactor: 1.08f));
        var plan = _engine.GeneratePlan([SampleAsset(diameterMm: 14f, count: 1)], cfg);
        var active = plan.EffectivePages[0].Items.Where(i => !i.Deleted).ToList();
        Assert.Equal(2, active.Count);
        Assert.InRange(active[0].PrintedWidthMm, 12.90f, 13.02f);
    }

    [Fact]
    public void HoneycombAndGrid_BothStayCleanWithinMargins()
    {
        var asset = SampleAsset(diameterMm: 14f);
        var gridCfg = new LayoutConfig(ArrangementMode: ArrangementMode.GRID, UnitMode: LayoutUnitMode.SINGLE);
        var hexCfg = new LayoutConfig(ArrangementMode: ArrangementMode.HONEYCOMB, UnitMode: LayoutUnitMode.SINGLE);
        var gridPlan = _engine.GeneratePlan([asset], gridCfg);
        var hexPlan = _engine.GeneratePlan([asset], hexCfg);
        AssertAllItemsWithinPageMargins(gridPlan, gridCfg);
        AssertAllItemsWithinPageMargins(hexPlan, hexCfg);
        Assert.True(hexPlan.EffectiveStatistics.TotalActiveItems >= gridPlan.EffectiveStatistics.TotalActiveItems);
    }

    [Fact]
    public void FifteenPsdColorways_FitInsideA4WithoutOverflow()
    {
        var colors = Enumerable.Range(1, 15).Select(idx =>
            SampleAsset($"c_{idx}", 12f, 4) with
            {
                Code = $"#{idx:D2}",
                TargetWidthMm = 11.511111f,
                TargetHeightMm = 11.511111f,
                PsdGroupId = "psd_main",
                PairedRightBitmapPath = $"/tmp/c_{idx}_r.png"
            }).ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            HorizontalGapMm: 5f,
            VerticalGapMm: 5f,
            PairInnerGapMm: 5f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            OpticalCompensation: new OpticalCompensationConfig(Enabled: false),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(colors, cfg);
        AssertAllItemsWithinPageMargins(plan, cfg);
        var placedIds = plan.EffectivePages[0].Items.Select(i => i.AssetId).Distinct().Count();
        Assert.Equal(15, placedIds);
    }

    [Fact]
    public void ExhaustivePaperModesAndBleeds_NeverOverflow()
    {
        PaperPreset[] papers = [PaperPresets.A4, PaperPresets.A5, PaperPresets.Photo4R, PaperPresets.Postcard];
        ArrangementMode[] arrangements = [ArrangementMode.GRID, ArrangementMode.HONEYCOMB];
        LayoutUnitMode[] units = [LayoutUnitMode.SINGLE, LayoutUnitMode.PAIR];
        MultiColorOrderMode[] orders = [MultiColorOrderMode.GROUPED_BLOCKS, MultiColorOrderMode.INTERLEAVED];
        int[] counts = [1, 2, 6, 15, 25];
        float[] bleeds = [0f, 1.0f];

        foreach (var paper in papers)
        foreach (var arr in arrangements)
        foreach (var unit in units)
        foreach (var order in orders)
        foreach (var count in counts)
        foreach (var bleed in bleeds)
        {
            var assets = Enumerable.Range(1, count).Select(i => SampleAsset($"m_{i}", 12f, 3) with
            {
                PsdGroupId = "psd_shared",
                PairedRightBitmapPath = $"/tmp/m_{i}_r.png"
            }).ToList();
            var cfg = new LayoutConfig(
                PaperPresetId: paper.Id,
                PaperWidthMm: paper.WidthMm,
                PaperHeightMm: paper.HeightMm,
                ArrangementMode: arr,
                UnitMode: unit,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
                MultiColorOrderMode: order,
                Guides: new PrintGuidesConfig(LabelEnabled: count % 2 == 1, BleedMm: bleed));

            AssertAllItemsWithinPageMargins(_engine.GeneratePlan(assets, cfg), cfg);
        }
    }

    [Fact]
    public void DistinctDesignGroups_StaySeparatedVertically()
    {
        var d1 = new[] { "d1_red", "d1_blue", "d1_green" }.Select(id => SampleAsset(id, 14f) with { PsdGroupId = "g1", PairedRightBitmapPath = $"/tmp/{id}_r.png" });
        var d2 = new[] { "d2_red", "d2_blue", "d2_green" }.Select(id => SampleAsset(id, 14f) with { PsdGroupId = "g2", PairedRightBitmapPath = $"/tmp/{id}_r.png" });
        var cfg = new LayoutConfig(ArrangementMode: ArrangementMode.GRID, UnitMode: LayoutUnitMode.PAIR, MultiColorOrderMode: MultiColorOrderMode.INTERLEAVED);
        var plan = _engine.GeneratePlan(d1.Concat(d2).ToList(), cfg);
        AssertAllItemsWithinPageMargins(plan, cfg);
        var items = plan.EffectivePages[0].Items;
        var d1MaxY = items.Where(i => i.AssetId.StartsWith("d1_")).Max(i => i.CenterYMm + i.PrintedHeightMm * 0.5f);
        var d2MinY = items.Where(i => i.AssetId.StartsWith("d2_")).Min(i => i.CenterYMm - i.PrintedHeightMm * 0.5f);
        Assert.True(d2MinY - d1MaxY >= 7.5f);
    }

    [Fact]
    public void MarginChangeFrom3To2_5_KeepsTopAndBottomGroupWidthsConsistent()
    {
        // Two vertical groups: top group has 2 color pairs, bottom group has 1 pair (with slight trim width delta)
        var topA = SampleAsset("t1", 14f) with { PsdGroupId = "top_group", TargetWidthMm = 13.8f, PairedRightBitmapPath = "/tmp/t1_r.png" };
        var topB = SampleAsset("t2", 14f) with { PsdGroupId = "top_group", TargetWidthMm = 13.8f, PairedRightBitmapPath = "/tmp/t2_r.png" };
        var botA = SampleAsset("b1", 14f) with { PsdGroupId = "bot_group", TargetWidthMm = 14.0f, PairedRightBitmapPath = "/tmp/b1_r.png" };

        foreach (var arr in new[] { ArrangementMode.GRID, ArrangementMode.HONEYCOMB })
        foreach (var marginMm in new[] { 3.0f, 2.5f })
        {
            var cfg = new LayoutConfig(
                ArrangementMode: arr,
                UnitMode: LayoutUnitMode.PAIR,
                Margins: new MarginsMm(marginMm, marginMm, marginMm, marginMm));
            var plan = _engine.GeneratePlan([topA, topB, botA], cfg);
            AssertAllItemsWithinPageMargins(plan, cfg);

            var items = plan.EffectivePages[0].Items;
            var topItems = items.Where(i => i.AssetId.StartsWith("t")).ToList();
            var botItems = items.Where(i => i.AssetId.StartsWith("b")).ToList();
            Assert.NotEmpty(topItems);
            Assert.NotEmpty(botItems);

            var topSpan = topItems.Max(i => i.CenterXMm + i.PrintedWidthMm * 0.5f) - topItems.Min(i => i.CenterXMm - i.PrintedWidthMm * 0.5f);
            var botSpan = botItems.Max(i => i.CenterXMm + i.PrintedWidthMm * 0.5f) - botItems.Min(i => i.CenterXMm - i.PrintedWidthMm * 0.5f);
            Assert.True(MathF.Abs(topSpan - botSpan) <= 1.2f, $"Top/Bottom width mismatch at margin={marginMm} arr={arr}: top={topSpan}, bot={botSpan}");
        }
    }

    [Fact]
    public void MarginChanges_KeepSymmetricalTopBottomAndLeftRightMarginsAcrossAllModes()
    {
        var uniformAssets = new[]
        {
            SampleAsset("u1", 14f, 4) with { PairedRightBitmapPath = "/tmp/u1_r.png" },
            SampleAsset("u2", 14f, 4) with { PairedRightBitmapPath = "/tmp/u2_r.png" }
        };
        var mixedSizeAssets = new[]
        {
            SampleAsset("m1", 14f, 3) with { PsdGroupId = "g1", TargetWidthMm = 14.0f, TargetHeightMm = 14.0f, PairedRightBitmapPath = "/tmp/m1_r.png" },
            SampleAsset("m2", 12f, 2) with { PsdGroupId = "g2", TargetWidthMm = 12.0f, TargetHeightMm = 12.0f, PairedRightBitmapPath = "/tmp/m2_r.png" }
        };

        foreach (var strategy in new[] { FillStrategy.AUTO_FILL_SINGLE, FillStrategy.MIXED_BATCH })
        foreach (var arr in new[] { ArrangementMode.GRID, ArrangementMode.HONEYCOMB })
        foreach (var marginMm in new[] { 8.0f, 3.0f, 2.5f })
        foreach (var assets in new[] { uniformAssets, mixedSizeAssets })
        {
            var cfg = new LayoutConfig(
                ArrangementMode: arr,
                UnitMode: LayoutUnitMode.PAIR,
                FillStrategy: strategy,
                Margins: new MarginsMm(marginMm, marginMm, marginMm, marginMm),
                Guides: new PrintGuidesConfig(LabelEnabled: false));
            var plan = _engine.GeneratePlan(assets, cfg);
            AssertAllItemsWithinPageMargins(plan, cfg);

            var page = plan.EffectivePages[0];
            var items = page.Items.Where(i => !i.Deleted).ToList();
            Assert.NotEmpty(items);

            var actualLeft = items.Min(i => i.EffectiveCenterXMm - i.PrintedWidthMm * 0.5f);
            var actualRight = page.WidthMm - items.Max(i => i.EffectiveCenterXMm + i.PrintedWidthMm * 0.5f);
            var actualTop = items.Min(i => i.EffectiveCenterYMm - i.PrintedHeightMm * 0.5f);
            var actualBottom = page.HeightMm - items.Max(i => i.EffectiveCenterYMm + i.PrintedHeightMm * 0.5f);

            Assert.True(MathF.Abs(actualTop - actualBottom) <= 0.15f,
                $"Top/Bottom margin asymmetric (strategy={strategy}, arr={arr}, m={marginMm}): top={actualTop:F2}, bottom={actualBottom:F2}");
            Assert.True(MathF.Abs(actualLeft - actualRight) <= 0.15f,
                $"Left/Right margin asymmetric (strategy={strategy}, arr={arr}, m={marginMm}): left={actualLeft:F2}, right={actualRight:F2}");
        }
    }

    [Fact]
    public void ShowcaseTemplates_GridCard_ColorChart_DetailLong_ProduceDistinctLayoutsAndRender()
    {
        var assets = Enumerable.Range(1, 6).Select(i => SampleAsset($"sc_{i}", 14f, 2) with { Name = $"Color {i}", Code = $"#0{i}" }).ToList();
        var showcaseEngine = new DefaultShowcaseLayoutEngine();

        LayoutConfig CfgFor(ShowcaseTemplateStyle style) => new(
            ShowcaseConfig: new ShowcaseConfig(TemplateStyle: style, Columns: 3, ExportWidthPx: 1200));

        var gridPlan = showcaseEngine.GenerateShowcase(assets, CfgFor(ShowcaseTemplateStyle.GRID_CARD));
        var chartPlan = showcaseEngine.GenerateShowcase(assets, CfgFor(ShowcaseTemplateStyle.COLOR_CHART));
        var detailPlan = showcaseEngine.GenerateShowcase(assets, CfgFor(ShowcaseTemplateStyle.DETAIL_LONG));

        Assert.Equal(3, gridPlan.Columns);
        Assert.Equal(3, chartPlan.Columns);
        Assert.Equal(1, detailPlan.Columns);

        // Color chart cards are substantially taller than Grid cards due to top catalog pill + iris 4-swatch strip + HEX readout.
        Assert.True(chartPlan.HeightPx > gridPlan.HeightPx + 120,
            $"ColorChart ({chartPlan.HeightPx}) must differ distinctly in proportion from GridCard ({gridPlan.HeightPx})");
        Assert.True(detailPlan.HeightPx > chartPlan.HeightPx,
            $"DetailLong ({detailPlan.HeightPx}) should be single-column vertical scroll card height > Chart ({chartPlan.HeightPx})");

        var exporter = new SheetExporter();
        var assetsMap = assets.ToDictionary(a => a.Id);
        using var bGrid = exporter.RenderShowcaseBitmap(gridPlan, assetsMap, CfgFor(ShowcaseTemplateStyle.GRID_CARD));
        using var bChart = exporter.RenderShowcaseBitmap(chartPlan, assetsMap, CfgFor(ShowcaseTemplateStyle.COLOR_CHART));
        using var bDetail = exporter.RenderShowcaseBitmap(detailPlan, assetsMap, CfgFor(ShowcaseTemplateStyle.DETAIL_LONG));

        Assert.Equal(gridPlan.HeightPx, bGrid.Height);
        Assert.Equal(chartPlan.HeightPx, bChart.Height);
        Assert.Equal(detailPlan.HeightPx, bDetail.Height);
    }

    [Fact]
    public void MixedBatchAndReplace_LabelsUseNominalHeight_NotPaddedTargetWidth()
    {
        foreach (var mm in new[] { 12f, 13f, 14f, 15f, 16f })
        {
            var raw = SampleAsset($"a_{mm}", mm, 2) with
            {
                Code = "#01",
                VerticalContentRatio = 0.96f
            };
            var asset = EyeMetrics.ApplyCalibratedVerticalDiameter(raw, mm);
            var expectedLabel = $"{(int)mm}mm #01";

            var mixedCfg = new LayoutConfig(
                UnitMode: LayoutUnitMode.PAIR,
                FillStrategy: FillStrategy.MIXED_BATCH,
                Guides: new PrintGuidesConfig(LabelEnabled: true));
            var mixedPlan = _engine.GeneratePlan([asset], mixedCfg);
            var mixedLeft = Assert.IsType<PlacedEyeItem>(mixedPlan.EffectivePages[0].Items.First(i => !i.IsRightEyeInPair));
            Assert.Equal(expectedLabel, mixedLeft.Label);

            var fillCfg = mixedCfg with { FillStrategy = FillStrategy.AUTO_FILL_SINGLE };
            var fillPlan = _engine.GeneratePlan([asset], fillCfg);
            var fillLeft = Assert.IsType<PlacedEyeItem>(fillPlan.EffectivePages[0].Items.First(i => !i.IsRightEyeInPair));
            Assert.Equal(expectedLabel, fillLeft.Label);
        }

        var baseAsset = EyeMetrics.ApplyCalibratedVerticalDiameter(
            SampleAsset("b1", 12f, 2) with { Code = "#01", VerticalContentRatio = 0.96f }, 12f);
        var replaceAsset = EyeMetrics.ApplyCalibratedVerticalDiameter(
            SampleAsset("b2", 13f, 2) with { Code = "#02", VerticalContentRatio = 0.96f }, 13f);
        var plan = _engine.GeneratePlan([baseAsset], new LayoutConfig(UnitMode: LayoutUnitMode.PAIR, FillStrategy: FillStrategy.MIXED_BATCH));
        var targetId = plan.EffectivePages[0].Items[0].InstanceId;
        var replaced = _engine.ReplaceItemAsset(plan, targetId, replaceAsset, new LayoutConfig());
        var replacedItem = replaced.EffectivePages[0].Items.First(i => i.InstanceId == targetId);
        Assert.Equal("13mm #02", replacedItem.Label);
    }

    [Fact]
    public void TwentySplitPairsWithSlightAspectVariance_AutoFillFillsFullA4AndPreservesOrder()
    {
        var assets = Enumerable.Range(1, 20).Select(i => SampleAsset($"p_{i:D2}", 14f, 1) with
        {
            Code = $"#{i:D2}",
            PsdGroupId = "split_sheet_1",
            TargetWidthMm = 13.6f + (i % 7) * 0.11f,
            TargetHeightMm = 13.9f + (i % 4) * 0.06f,
            PairedRightBitmapPath = $"/tmp/p_{i:D2}_r.png"
        }).ToList();

        var autoCfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            Guides: new PrintGuidesConfig(LabelEnabled: true));

        var autoPlan = _engine.GeneratePlan(assets, autoCfg);
        AssertAllItemsWithinPageMargins(autoPlan, autoCfg);
        Assert.True(autoPlan.EffectiveStatistics.TotalActiveItems >= 110,
            $"Expected A4 full fill >= 110 eyes (55+ pairs), got {autoPlan.EffectiveStatistics.TotalActiveItems}");

        var firstSeenOrder = autoPlan.EffectivePages
            .SelectMany(p => p.Items)
            .Where(i => !i.IsRightEyeInPair)
            .Select(i => i.AssetId)
            .Distinct()
            .ToList();
        Assert.Equal(assets.Select(a => a.Id).ToList(), firstSeenOrder);

        var mixedCfg = autoCfg with { FillStrategy = FillStrategy.MIXED_BATCH };
        var mixedPlan = _engine.GeneratePlan(assets, mixedCfg);
        AssertAllItemsWithinPageMargins(mixedPlan, mixedCfg);
        var mixedLeftOrder = mixedPlan.EffectivePages[0].Items
            .Where(i => !i.IsRightEyeInPair)
            .Select(i => i.AssetId)
            .ToList();
        Assert.Equal(assets.Select(a => a.Id).ToList(), mixedLeftOrder);
    }

    [Fact]
    public void HighDensityHoneycomb_PacksStrictlyMoreThanGrid_InBothSingleAndPairModes_WithoutOverlap()
    {
        var asset = SampleAsset("hex_14", 14f, 4) with { PairedRightBitmapPath = "/tmp/hex_14_r.png" };

        foreach (var unit in new[] { LayoutUnitMode.SINGLE, LayoutUnitMode.PAIR })
        foreach (var labels in new[] { false, true })
        {
            var baseCfg = new LayoutConfig(
                PaperPresetId: PaperPresets.A4.Id,
                PaperWidthMm: PaperPresets.A4.WidthMm,
                PaperHeightMm: PaperPresets.A4.HeightMm,
                UnitMode: unit,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
                HorizontalGapMm: 2.5f,
                VerticalGapMm: 2.5f,
                PairInnerGapMm: 5.0f,
                Margins: new MarginsMm(8f, 8f, 8f, 8f),
                OpticalCompensation: new OpticalCompensationConfig(Enabled: false),
                Guides: new PrintGuidesConfig(LabelEnabled: labels));

            var gridPlan = _engine.GeneratePlan([asset], baseCfg with { ArrangementMode = ArrangementMode.GRID });
            var hexPlan = _engine.GeneratePlan([asset], baseCfg with { ArrangementMode = ArrangementMode.HONEYCOMB });

            AssertAllItemsWithinPageMargins(gridPlan, baseCfg);
            AssertAllItemsWithinPageMargins(hexPlan, baseCfg);
            AssertNoCircleOverlap(hexPlan.EffectivePages[0], baseCfg);

            Assert.True(
                hexPlan.EffectiveStatistics.TotalActiveItems > gridPlan.EffectiveStatistics.TotalActiveItems,
                $"Honeycomb ({hexPlan.EffectiveStatistics.TotalActiveItems}) must strictly beat Grid ({gridPlan.EffectiveStatistics.TotalActiveItems}) in unit={unit}, labels={labels}");
            Assert.True(
                hexPlan.EffectiveStatistics.AreaUtilizationPercent > gridPlan.EffectiveStatistics.AreaUtilizationPercent,
                $"Honeycomb utilization ({hexPlan.EffectiveStatistics.AreaUtilizationPercent:F2}%) must beat Grid ({gridPlan.EffectiveStatistics.AreaUtilizationPercent:F2}%) in unit={unit}, labels={labels}");
        }
    }

    private static void AssertNoCircleOverlap(LayoutPage page, LayoutConfig cfg)
    {
        var outerGap = Math.Min(cfg.HorizontalGapMm, cfg.VerticalGapMm);
        var items = page.Items.Where(i => !i.Deleted).ToList();
        for (var i = 0; i < items.Count; i++)
        {
            var a = items[i];
            for (var j = i + 1; j < items.Count; j++)
            {
                var b = items[j];
                var samePair = !string.IsNullOrEmpty(a.PairGroupId) && a.PairGroupId == b.PairGroupId;
                var gap = samePair ? Math.Min(outerGap, cfg.PairInnerGapMm) : outerGap;
                var reqX = (a.PrintedWidthMm + b.PrintedWidthMm) * 0.5f + gap;
                var reqY = (a.PrintedHeightMm + b.PrintedHeightMm) * 0.5f + gap;
                var dx = a.EffectiveCenterXMm - b.EffectiveCenterXMm;
                var dy = a.EffectiveCenterYMm - b.EffectiveCenterYMm;
                var normDistSq = (dx / reqX) * (dx / reqX) + (dy / reqY) * (dy / reqY);
                Assert.True(normDistSq >= 0.99f,
                    $"Circle overlap between {a.InstanceId} ({a.EffectiveCenterXMm:F2},{a.EffectiveCenterYMm:F2}) and {b.InstanceId} ({b.EffectiveCenterXMm:F2},{b.EffectiveCenterYMm:F2}): normDistSq={normDistSq:F4}");
            }
        }
    }

    [Fact]
    public void MarginDrag_DistributeToMargins_MovesOuterEyesFlushWithMarginBoundary()
    {
        var assets = new[] { SampleAsset(diameterMm: 14f) };

        var cfg5 = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.SINGLE,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(5f, 5f, 5f, 5f),
            Guides: new PrintGuidesConfig(LabelEnabled: false),
            MarginAlignment: MarginAlignmentMode.DISTRIBUTE_TO_MARGINS,
            SafeSpacingGuardEnabled: true);

        var cfg15 = cfg5 with { Margins = new MarginsMm(15f, 15f, 15f, 15f) };

        var plan5 = _engine.GeneratePlan(assets, cfg5);
        var plan15 = _engine.GeneratePlan(assets, cfg15);

        AssertAllItemsWithinPageMargins(plan5, cfg5);
        AssertAllItemsWithinPageMargins(plan15, cfg15);

        var p5 = Assert.Single(plan5.EffectivePages);
        var p15 = Assert.Single(plan15.EffectivePages);

        var minLeft5 = p5.Items.Min(x => x.EffectiveCenterXMm - x.PrintedWidthMm * 0.5f);
        var maxRight5 = p5.Items.Max(x => x.EffectiveCenterXMm + x.PrintedWidthMm * 0.5f);
        var minTop5 = p5.Items.Min(x => x.EffectiveCenterYMm - x.PrintedHeightMm * 0.5f);
        var maxBottom5 = p5.Items.Max(x => x.EffectiveCenterYMm + x.PrintedHeightMm * 0.5f);

        var minLeft15 = p15.Items.Min(x => x.EffectiveCenterXMm - x.PrintedWidthMm * 0.5f);
        var maxRight15 = p15.Items.Max(x => x.EffectiveCenterXMm + x.PrintedWidthMm * 0.5f);
        var minTop15 = p15.Items.Min(x => x.EffectiveCenterYMm - x.PrintedHeightMm * 0.5f);
        var maxBottom15 = p15.Items.Max(x => x.EffectiveCenterYMm + x.PrintedHeightMm * 0.5f);

        Assert.InRange(minLeft5, 4.95f, 5.05f);
        Assert.InRange(maxRight5, p5.WidthMm - 5.05f, p5.WidthMm - 4.95f);
        Assert.InRange(minTop5, 4.95f, 5.05f);
        Assert.InRange(maxBottom5, p5.HeightMm - 5.05f, p5.HeightMm - 4.95f);

        Assert.InRange(minLeft15, 14.95f, 15.05f);
        Assert.InRange(maxRight15, p15.WidthMm - 15.05f, p15.WidthMm - 14.95f);
        Assert.InRange(minTop15, 14.95f, 15.05f);
        Assert.InRange(maxBottom15, p15.HeightMm - 15.05f, p15.HeightMm - 14.95f);
    }

    [Fact]
    public void ZeroVerticalGap_WithSafeSpacingGuard_PreservesBaseCuttingClearance_AndAllowsTrueZeroWhenDisabled()
    {
        var assets = new[] { SampleAsset(diameterMm: 14f) };

        var guarded = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.SINGLE,
            HorizontalGapMm: 5f,
            VerticalGapMm: 0f,
            Margins: new MarginsMm(0f, 0f, 0f, 0f),
            Guides: new PrintGuidesConfig(LabelEnabled: false),
            MarginAlignment: MarginAlignmentMode.ANCHOR_TOP_LEFT,
            SafeSpacingGuardEnabled: true);

        var guardedPlan = _engine.GeneratePlan(assets, guarded);
        var guardedPage = Assert.Single(guardedPlan.EffectivePages);
        var guardedRowYs = guardedPage.Items
            .Select(x => MathF.Round(x.EffectiveCenterYMm, 2))
            .Distinct()
            .OrderBy(y => y)
            .ToList();
        Assert.True(guardedRowYs.Count >= 2);
        var guardedMinLeft = guardedPage.Items.Min(x => x.EffectiveCenterXMm - x.PrintedWidthMm * 0.5f);
        var guardedMinTop = guardedPage.Items.Min(x => x.EffectiveCenterYMm - x.PrintedHeightMm * 0.5f);
        Assert.True(guardedMinLeft >= LayoutConfig.BaseSafeMarginMm - 0.02f);
        Assert.True(guardedMinTop >= LayoutConfig.BaseSafeMarginMm - 0.02f);
        Assert.True(guardedRowYs[1] - guardedRowYs[0] >= 14f + LayoutConfig.BaseSafeGapMm - 0.02f);

        var unguarded = guarded with { SafeSpacingGuardEnabled = false };
        var unguardedPlan = _engine.GeneratePlan(assets, unguarded);
        var unguardedPage = Assert.Single(unguardedPlan.EffectivePages);
        var unguardedRowYs = unguardedPage.Items
            .Select(x => MathF.Round(x.EffectiveCenterYMm, 2))
            .Distinct()
            .OrderBy(y => y)
            .ToList();
        var unguardedColXs = unguardedPage.Items
            .Select(x => MathF.Round(x.EffectiveCenterXMm, 2))
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        Assert.InRange(unguardedPage.Items.Min(x => x.EffectiveCenterXMm - x.PrintedWidthMm * 0.5f), -0.02f, 0.05f);
        Assert.InRange(unguardedPage.Items.Min(x => x.EffectiveCenterYMm - x.PrintedHeightMm * 0.5f), -0.02f, 0.05f);
        Assert.InRange(unguardedRowYs[1] - unguardedRowYs[0], 13.95f, 14.05f);
        Assert.InRange(unguardedColXs[1] - unguardedColXs[0], 18.95f, 19.05f);
    }

    [Fact]
    public void AnchorTopLeft_FollowsTopAndLeftMarginChangesDirectly()
    {
        var assets = new[] { SampleAsset(diameterMm: 14f) };

        var cfgA = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.HONEYCOMB,
            UnitMode: LayoutUnitMode.SINGLE,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(4f, 4f, 6f, 6f),
            Guides: new PrintGuidesConfig(LabelEnabled: false),
            MarginAlignment: MarginAlignmentMode.ANCHOR_TOP_LEFT,
            SafeSpacingGuardEnabled: true);

        var cfgB = cfgA with { Margins = new MarginsMm(12f, 4f, 14f, 6f) };

        var pageA = Assert.Single(_engine.GeneratePlan(assets, cfgA).EffectivePages);
        var pageB = Assert.Single(_engine.GeneratePlan(assets, cfgB).EffectivePages);

        Assert.InRange(pageA.Items.Min(x => x.EffectiveCenterXMm - x.PrintedWidthMm * 0.5f), 5.95f, 6.05f);
        Assert.InRange(pageA.Items.Min(x => x.EffectiveCenterYMm - x.PrintedHeightMm * 0.5f), 3.95f, 4.05f);

        Assert.InRange(pageB.Items.Min(x => x.EffectiveCenterXMm - x.PrintedWidthMm * 0.5f), 13.95f, 14.05f);
        Assert.InRange(pageB.Items.Min(x => x.EffectiveCenterYMm - x.PrintedHeightMm * 0.5f), 11.95f, 12.05f);
    }

    [Fact]
    public void AutoFillMulti_ManySeparateGroupsExceedingPageRows_DoesNotStarveEarlyGroups()
    {
        // Reproduces legacy project where 32 distinct PsdGroupId bands (64 assets total)
        // exceeded A4 physical rows, plus one slightly wider asset disabling shareEnvelope.
        var assets = new List<EyeAsset>();
        for (var g = 0; g < 32; g++)
        {
            var groupKey = $"legacy_grp_{g}";
            for (var k = 0; k < 2; k++)
            {
                var isWide = g == 10 && k == 1;
                assets.Add(new EyeAsset(
                    Id: $"a_{g}_{k}",
                    Name: $"Eye {g}-{k}",
                    Code: $"#{g * 2 + k + 1:D2}",
                    LocalBitmapPath: "/tmp/sample.png",
                    NominalDiameterMm: 11f,
                    TargetWidthMm: isWide ? 13.5f : 11f,
                    TargetHeightMm: 11f,
                    DesiredCount: 1,
                    PsdGroupId: groupKey));
            }
        }

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(assets, cfg);
        AssertAllItemsWithinPageMargins(plan, cfg);

        var page = Assert.Single(plan.EffectivePages);
        var distinctAssets = page.Items.Select(x => x.AssetId).Distinct().ToHashSet();
        Assert.Equal(64, distinctAssets.Count);
        Assert.Contains("a_0_0", distinctAssets);
        Assert.Contains("a_31_1", distinctAssets);
    }

    [Fact]
    public void AutoFillMulti_TwoDifferentSizeGroupsWithHeterogeneousGroup_PlacesBothGroupsCleanly()
    {
        var assets = new List<EyeAsset>();
        for (var i = 0; i < 20; i++)
        {
            assets.Add(new EyeAsset(
                Id: $"die_{i}",
                Name: $"Die {i}",
                Code: $"#D{i + 1:D2}",
                LocalBitmapPath: "/tmp/die.png",
                NominalDiameterMm: 14f,
                TargetWidthMm: 14f,
                TargetHeightMm: 14f,
                DesiredCount: 1,
                ImportGroupId: "imp_die",
                ImportGroupName: "蝶1112新"));
        }

        for (var i = 0; i < 30; i++)
        {
            var isWide = i == 7;
            assets.Add(new EyeAsset(
                Id: $"lian_{i}",
                Name: $"Lian {i}",
                Code: $"#L{i + 1:D2}",
                LocalBitmapPath: "/tmp/lian.png",
                NominalDiameterMm: 11f,
                TargetWidthMm: isWide ? 13.5f : 11f,
                TargetHeightMm: 11f,
                DesiredCount: 1,
                ImportGroupId: "imp_lian",
                ImportGroupName: "恋色板cmyk",
                PsdGroupId: $"legacy_split_{i}"));
        }

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(assets, cfg);
        AssertAllItemsWithinPageMargins(plan, cfg);

        var page = Assert.Single(plan.EffectivePages);
        var distinctAssets = page.Items.Select(x => x.AssetId).Distinct().ToHashSet();
        Assert.Equal(50, distinctAssets.Count);
        Assert.Equal(20, distinctAssets.Count(id => id.StartsWith("die_", StringComparison.Ordinal)));
        Assert.Equal(30, distinctAssets.Count(id => id.StartsWith("lian_", StringComparison.Ordinal)));
    }
}
