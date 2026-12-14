using System;
using System.Buffers.Binary;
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

public sealed class OriginalSizeAndPsdExportTests
{
    private static SKBitmap CreateCircularEyeBitmap(int sizePx, SKColor irisColor)
    {
        var bmp = SkiaBitmapCodec.CreateBlankBitmap(sizePx, sizePx);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        var cx = sizePx * 0.5f;
        var cy = sizePx * 0.5f;
        var r = sizePx * 0.48f;
        using var sclera = new SKPaint { IsAntialias = false, Color = SKColors.White };
        using var iris = new SKPaint { IsAntialias = false, Color = irisColor };
        using var pupil = new SKPaint { IsAntialias = false, Color = new SKColor(20, 22, 28, 255) };
        canvas.DrawCircle(cx, cy, r, sclera);
        canvas.DrawCircle(cx, cy, r * 0.55f, iris);
        canvas.DrawCircle(cx, cy, r * 0.24f, pupil);
        return bmp;
    }

    [Fact]
    public void OriginalSizeImport_1CmPngAt300And1200Dpi_Preserves10MmPhysicalSizeAndNativePixels()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_orig_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var p300 = Path.Combine(tmpDir, "eye_300dpi.png");
            var p1200 = Path.Combine(tmpDir, "eye_1200dpi.png");

            using var b300 = CreateCircularEyeBitmap(118, new SKColor(38, 122, 214, 255));
            using var b1200 = CreateCircularEyeBitmap(472, new SKColor(186, 62, 134, 255));
            SkiaBitmapCodec.SaveBitmapAsPng(b300, p300, dpi: 300);
            SkiaBitmapCodec.SaveBitmapAsPng(b1200, p1200, dpi: 1200);

            var r300 = PngMetadataHelper.ReadImagePhysicalResolution(p300);
            var r1200 = PngMetadataHelper.ReadImagePhysicalResolution(p1200);

            Assert.True(r300.HasExplicitMetadata);
            Assert.True(r1200.HasExplicitMetadata);
            Assert.InRange(r300.PpiY, 299.5, 300.5);
            Assert.InRange(r1200.PpiY, 1199.0, 1201.0);

            var raw300 = new EyeAsset("e300", "300DPI", LocalBitmapPath: p300, OriginalWidthPx: 118, OriginalHeightPx: 118, DesiredCount: 2);
            var raw1200 = new EyeAsset("e1200", "1200DPI", LocalBitmapPath: p1200, OriginalWidthPx: 472, OriginalHeightPx: 472, DesiredCount: 2);

            var cal300 = EyeMetrics.ApplyOriginalPhysicalSize(raw300, r300.PpiX, r300.PpiY);
            var cal1200 = EyeMetrics.ApplyOriginalPhysicalSize(raw1200, r1200.PpiX, r1200.PpiY);

            Assert.InRange(cal300.NominalDiameterMm, 9.95f, 10.05f);
            Assert.InRange(cal1200.NominalDiameterMm, 9.95f, 10.05f);
            Assert.Equal(472, cal1200.OriginalWidthPx);
            Assert.Equal(472, cal1200.OriginalHeightPx);
            Assert.InRange(cal1200.SourceDpi, 1198f, 1202f);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void OriginalSizeImport_MultiSizeEyes_EachEyeRetainsIndividualMillimeterSize()
    {
        var assets = new[]
        {
            EyeMetrics.ApplyOriginalPhysicalSize(new EyeAsset("a10", "10mm", OriginalWidthPx: 118, OriginalHeightPx: 118, DesiredCount: 1), 300, 300),
            EyeMetrics.ApplyOriginalPhysicalSize(new EyeAsset("a14", "14mm", OriginalWidthPx: 165, OriginalHeightPx: 165, DesiredCount: 1), 300, 300),
            EyeMetrics.ApplyOriginalPhysicalSize(new EyeAsset("a18", "18mm", OriginalWidthPx: 213, OriginalHeightPx: 213, DesiredCount: 1), 300, 300),
        };

        Assert.InRange(assets[0].NominalDiameterMm, 9.9f, 10.1f);
        Assert.InRange(assets[1].NominalDiameterMm, 13.9f, 14.1f);
        Assert.InRange(assets[2].NominalDiameterMm, 17.9f, 18.1f);

        var engine = new DefaultPrintLayoutEngine();
        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.MIXED_BATCH,
            UnitMode: LayoutUnitMode.SINGLE);

        var plan = engine.GeneratePlan(assets, cfg);
        var page = Assert.Single(plan.EffectivePages);
        Assert.Equal(3, page.Items.Count);
        Assert.InRange(page.Items.First(x => x.AssetId == "a10").PrintedHeightMm, 9.9f, 10.1f);
        Assert.InRange(page.Items.First(x => x.AssetId == "a14").PrintedHeightMm, 13.9f, 14.1f);
        Assert.InRange(page.Items.First(x => x.AssetId == "a18").PrintedHeightMm, 17.9f, 18.1f);
    }

    [Fact]
    public async Task PsdExport_SingleLayerPrintPsd_RoundTripsDimensionsDpiTransparencyAndColors()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_psd_exp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcPath = Path.Combine(tmpDir, "eye_src.png");
            using (var srcBmp = CreateCircularEyeBitmap(165, new SKColor(42, 168, 220, 255)))
                SkiaBitmapCodec.SaveBitmapAsPng(srcBmp, srcPath, dpi: 300);

            var asset = EyeMetrics.ApplyOriginalPhysicalSize(
                new EyeAsset("e1", "Azure", "#01", LocalBitmapPath: srcPath, OriginalWidthPx: 165, OriginalHeightPx: 165, DesiredCount: 2),
                300, 300);

            var engine = new DefaultPrintLayoutEngine();
            var cfgTransparent = new LayoutConfig(
                PaperPresetId: "custom",
                PaperWidthMm: 60f,
                PaperHeightMm: 40f,
                Dpi: 300,
                BackgroundColorArgb: 0,
                FillStrategy: FillStrategy.MIXED_BATCH,
                UnitMode: LayoutUnitMode.SINGLE,
                Guides: new PrintGuidesConfig(CutCircleEnabled: false, LabelEnabled: false, ColorCalibrationBarEnabled: false));

            var plan = engine.GeneratePlan([asset], cfgTransparent);
            var page = Assert.Single(plan.EffectivePages);
            var assetsMap = new Dictionary<string, EyeAsset> { [asset.Id] = asset };

            var exporter = new SheetExporter();
            var outPsdTransparent = Path.Combine(tmpDir, "print_transparent.psd");
            var outPsdWhite = Path.Combine(tmpDir, "print_white.psd");
            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgTransparent, outPsdTransparent);
            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgTransparent with { BackgroundColorArgb = unchecked((int)0xFFFFFFFF) }, outPsdWhite);

            var parser = new PsdBinaryParser();
            var docTrans = parser.ParseMetadata(outPsdTransparent);
            Assert.Equal(300, docTrans.Header.ResolutionDpi);
            Assert.InRange(docTrans.Header.EffectiveHorizontalPpi, 299.9, 300.1);
            Assert.Equal((int)MathF.Round(UnitConverter.MmToPxFloat(60f, 300)), docTrans.Header.Width);
            Assert.Equal((int)MathF.Round(UnitConverter.MmToPxFloat(40f, 300)), docTrans.Header.Height);
            Assert.True(docTrans.HasMergedTransparency);
            var layer = Assert.Single(docTrans.LayersTopToBottom);
            Assert.Equal("璃瞳 1:1 印刷排版 P1", layer.Node.Name);

            var layerRaster = parser.DecodeLayerRaster(outPsdTransparent, docTrans, layer, maxOutputDimension: 4096);
            Assert.NotNull(layerRaster);
            Assert.Equal(docTrans.Header.Width, layerRaster!.Width);
            Assert.Equal(docTrans.Header.Height, layerRaster.Height);
            // Corner background must remain completely transparent
            Assert.Equal(0, (layerRaster.ArgbPixels[0] >> 24) & 0xFF);
            // Must contain opaque azure pixels from the iris
            Assert.Contains(layerRaster.ArgbPixels, px => ((px >> 24) & 0xFF) == 255 && ((px >> 16) & 0xFF) == 42 && ((px >> 8) & 0xFF) == 168 && (px & 0xFF) == 220);

            var mergedTrans = parser.DecodeMergedComposite(outPsdTransparent, docTrans, maxOutputDimension: 4096);
            Assert.NotNull(mergedTrans);
            Assert.Equal(0, (mergedTrans!.ArgbPixels[0] >> 24) & 0xFF);

            var docWhite = parser.ParseMetadata(outPsdWhite);
            Assert.False(docWhite.HasMergedTransparency);
            var mergedWhite = parser.DecodeMergedComposite(outPsdWhite, docWhite, maxOutputDimension: 4096);
            Assert.NotNull(mergedWhite);
            Assert.Equal(unchecked((int)0xFFFFFFFF), mergedWhite!.ArgbPixels[0]);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void MultiImportGroups_DifferentSizes18MmAnd10Mm_LayoutCleanlyWithoutOverlapInAutoFillAndMixedBatch()
    {
        var g1a = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g1a", "大号青蓝", "#01", DesiredCount: 3, ImportGroupId: "grp_big", ImportGroupName: "第一批18mm"), 18f);
        var g1b = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g1b", "大号琥珀", "#02", DesiredCount: 3, ImportGroupId: "grp_big", ImportGroupName: "第一批18mm"), 18f);
        var g2a = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g2a", "小号蔷薇", "#03", DesiredCount: 4, ImportGroupId: "grp_small", ImportGroupName: "第二批10mm"), 10f);
        var g2b = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g2b", "小号薄荷", "#04", DesiredCount: 4, ImportGroupId: "grp_small", ImportGroupName: "第二批10mm"), 10f);

        var assets = new[] { g1a, g1b, g2a, g2b };
        var engine = new DefaultPrintLayoutEngine();

        foreach (var strategy in new[] { FillStrategy.AUTO_FILL_SINGLE, FillStrategy.MIXED_BATCH })
        foreach (var arr in new[] { ArrangementMode.GRID, ArrangementMode.HONEYCOMB })
        {
            var cfg = new LayoutConfig(
                PaperPresetId: PaperPresets.A4.Id,
                PaperWidthMm: PaperPresets.A4.WidthMm,
                PaperHeightMm: PaperPresets.A4.HeightMm,
                FillStrategy: strategy,
                ArrangementMode: arr,
                UnitMode: LayoutUnitMode.SINGLE,
                HorizontalGapMm: 2f,
                VerticalGapMm: 2f,
                Margins: new MarginsMm(6f, 6f, 6f, 6f),
                Guides: new PrintGuidesConfig(LabelEnabled: false));

            var plan = engine.GeneratePlan(assets, cfg);
            var page = Assert.Single(plan.EffectivePages);
            Assert.Contains(page.Items, i => i.PrintedHeightMm is >= 17.9f and <= 18.1f);
            Assert.Contains(page.Items, i => i.PrintedHeightMm is >= 9.9f and <= 10.1f);

            var active = page.Items.Where(i => !i.Deleted).ToList();
            for (var i = 0; i < active.Count; i++)
            {
                var a = active[i];
                Assert.True(a.EffectiveCenterXMm - a.PrintedWidthMm * 0.5f >= 5.95f);
                Assert.True(a.EffectiveCenterXMm + a.PrintedWidthMm * 0.5f <= page.WidthMm - 5.95f);
                Assert.True(a.EffectiveCenterYMm - a.PrintedHeightMm * 0.5f >= 5.95f);
                Assert.True(a.EffectiveCenterYMm + a.PrintedHeightMm * 0.5f <= page.HeightMm - 5.95f);
                for (var j = i + 1; j < active.Count; j++)
                {
                    var b = active[j];
                    var dx = a.EffectiveCenterXMm - b.EffectiveCenterXMm;
                    var dy = a.EffectiveCenterYMm - b.EffectiveCenterYMm;
                    var minR = (a.PrintedWidthMm + b.PrintedWidthMm) * 0.5f + 1.9f;
                    Assert.True(dx * dx + dy * dy >= minR * minR * 0.98f,
                        $"Overlap between {a.AssetId} ({a.EffectiveCenterXMm:F1},{a.EffectiveCenterYMm:F1}) and {b.AssetId} ({b.EffectiveCenterXMm:F1},{b.EffectiveCenterYMm:F1}) in {strategy}/{arr}");
                }
            }
        }
    }

    [Fact]
    public void MultiColorPsd_HoneycombAndGrid_StrictOneColorPerRowWithIdenticalCountsTopMiddleAndBottom()
    {
        var engine = new DefaultPrintLayoutEngine();

        foreach (var colorCount in new[] { 6, 8, 10, 12 })
        foreach (var diameter in new[] { 12f, 14f })
        foreach (var arr in new[] { ArrangementMode.HONEYCOMB, ArrangementMode.GRID })
        foreach (var unit in new[] { LayoutUnitMode.PAIR, LayoutUnitMode.SINGLE })
        {
            var assets = Enumerable.Range(1, colorCount)
                .Select(i => new EyeAsset(
                    Id: $"psd_c{i:D2}",
                    Name: $"色号{i:D2}",
                    Code: $"#{i:D2}",
                    LocalBitmapPath: $"/tmp/c{i}.png",
                    PairedRightBitmapPath: $"/tmp/c{i}_r.png",
                    NominalDiameterMm: diameter,
                    TargetWidthMm: diameter,
                    TargetHeightMm: diameter,
                    DesiredCount: 4,
                    PsdGroupId: "psd_batch_1",
                    ImportGroupId: "igrp_psd_1"))
                .ToList();

            var cfg = new LayoutConfig(
                PaperPresetId: PaperPresets.A4.Id,
                PaperWidthMm: PaperPresets.A4.WidthMm,
                PaperHeightMm: PaperPresets.A4.HeightMm,
                ArrangementMode: arr,
                UnitMode: unit,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
                MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS);

            var plan = engine.GeneratePlan(assets, cfg);
            var items = plan.EffectivePages[0].Items.Where(i => !i.Deleted).ToList();
            Assert.NotEmpty(items);

            // Group items into visual horizontal rows by CenterYMm
            var rows = new List<List<PlacedEyeItem>>();
            foreach (var it in items.OrderBy(i => i.EffectiveCenterYMm).ThenBy(i => i.EffectiveCenterXMm))
            {
                if (rows.Count == 0 || MathF.Abs(rows[^1][0].EffectiveCenterYMm - it.EffectiveCenterYMm) > 0.5f)
                    rows.Add([it]);
                else
                    rows[^1].Add(it);
            }

            Assert.True(rows.Count >= colorCount, $"Expected >= {colorCount} rows, got {rows.Count}");
            var expectedCountPerRow = rows[0].Count;
            foreach (var row in rows)
            {
                // Every row (top, middle, bottom) must have exact same count and strictly 1 color
                Assert.Equal(expectedCountPerRow, row.Count);
                Assert.Single(row.Select(x => x.AssetId).Distinct());
            }
        }
    }

    [Fact]
    public void MultiRowRepeatedEyeSheet_AutoSplitPreservesConsistentCountPerRow()
    {
        const int w = 720, h = 440;
        var px = new int[w * h];
        Array.Fill(px, unchecked((int)0xFFFFFFFF));

        // 4 rows x 6 pairs per row (24 pairs = 48 eyes): rows differ only cleanly by iris color
        int[] rowColors =
        [
            unchecked((int)0xFFDC2626), // Red
            unchecked((int)0xFF16A34A), // Green
            unchecked((int)0xFF2563EB), // Blue
            unchecked((int)0xFF9333EA), // Purple
        ];
        for (var r = 0; r < 4; r++)
        {
            var cy = 56f + r * 108f;
            for (var p = 0; p < 6; p++)
            {
                var cxL = 42f + p * 116f;
                var cxR = cxL + 44f;
                DrawCircleEye(px, w, cxL, cy, 18f, rowColors[r]);
                DrawCircleEye(px, w, cxR, cy, 18f, rowColors[r]);
            }
        }

        var analyzer = new EyeAutoSplitAnalyzer();
        var plan = analyzer.Analyze(new DecodedRaster(w, h, px));
        Assert.Equal(48, plan.Regions.Count);
        Assert.Equal(24, plan.PairGroups.Count);
        var countsByRow = plan.DedupedPairGroups
            .GroupBy(p => plan.Regions[p.Left].RowIndex)
            .Select(g => g.Count())
            .ToList();
        Assert.Equal(4, countsByRow.Count);
        Assert.All(countsByRow, c => Assert.Equal(countsByRow[0], c));
    }

    [Fact]
    public void TwentyColors_12_1Mm_Pairs_OnSingleA4_UsesContinuous6And5SlotFillAcrossFullPage()
    {
        var assets = Enumerable.Range(1, 20)
            .Select(i => EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset($"c_{i:D2}", $"Color {i:D2}", $"#{i:D2}", DesiredCount: 1,
                    ImportGroupId: "grp_20", ImportGroupName: "组1 默认素材组",
                    PairedRightBitmapPath: $"/tmp/c_{i:D2}_r.png"),
                12.1f))
            .ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            AutoMultiPage: false,
            HorizontalGapMm: 3.0f,
            VerticalGapMm: 3.0f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = new DefaultPrintLayoutEngine().GeneratePlan(assets, cfg);
        var page = Assert.Single(plan.EffectivePages);
        Assert.Equal(216, page.Items.Count); // 18 rows * 6 pairs * 2 eyes = 216 eyes

        var leftEyes = page.Items.Where(i => !i.IsRightEyeInPair).ToList();
        var countsByColor = leftEyes.GroupBy(i => i.AssetId).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(20, countsByColor.Count);
        for (var i = 1; i <= 8; i++)
            Assert.Equal(6, countsByColor[$"c_{i:D2}"]);
        for (var i = 9; i <= 20; i++)
            Assert.Equal(5, countsByColor[$"c_{i:D2}"]);
    }

    [Fact]
    public void DisabledAssetGroup_ExcludedFromPrintAndShowcaseLayoutsUntilReEnabled()
    {
        var g1 = Enumerable.Range(1, 3)
            .Select(i => EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset($"g1_{i}", $"开启款{i}", $"#A{i}", DesiredCount: 2, ImportGroupId: "grp_1", ImportGroupName: "组1", Enabled: true),
                12f))
            .ToList();
        var g2 = Enumerable.Range(1, 3)
            .Select(i => EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset($"g2_{i}", $"关闭款{i}", $"#B{i}", DesiredCount: 2, ImportGroupId: "grp_2", ImportGroupName: "组2", Enabled: false),
                16f))
            .ToList();

        var all = g1.Concat(g2).ToList();
        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.MIXED_BATCH,
            UnitMode: LayoutUnitMode.SINGLE);

        var printEngine = new DefaultPrintLayoutEngine();
        var showcaseEngine = new DefaultShowcaseLayoutEngine();

        var planDisabled = printEngine.GeneratePlan(all, cfg);
        Assert.All(planDisabled.EffectivePages.SelectMany(p => p.Items), item => Assert.StartsWith("g1_", item.AssetId));

        var scDisabled = showcaseEngine.GenerateShowcase(all, cfg);
        Assert.Equal(3, scDisabled.Cards.Count);
        Assert.All(scDisabled.Cards, c => Assert.StartsWith("g1_", c.AssetId));

        var reEnabled = all.Select(a => a with { Enabled = true }).ToList();
        var planEnabled = printEngine.GeneratePlan(reEnabled, cfg);
        Assert.Contains(planEnabled.EffectivePages.SelectMany(p => p.Items), item => item.AssetId.StartsWith("g2_"));
        var scEnabled = showcaseEngine.GenerateShowcase(reEnabled, cfg);
        Assert.Equal(6, scEnabled.Cards.Count);
    }

    [Fact]
    public void ThirtyColors_14Mm_Pairs_AutoFillGroupedBlocks_FillsAllPageSlotsEquallyPlusRemainder()
    {
        var assets = Enumerable.Range(1, 30)
            .Select(i => EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset($"m_{i:D2}", $"Color {i:D2}", $"#{i:D2}", DesiredCount: 1,
                    ImportGroupId: "grp_30", ImportGroupName: "组30",
                    PairedRightBitmapPath: $"/tmp/m_{i:D2}_r.png"),
                14f))
            .ToList();

        var printEngine = new DefaultPrintLayoutEngine();
        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            AutoMultiPage: false,
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var page = Assert.Single(printEngine.GeneratePlan(assets, cfg).EffectivePages);
        var leftEyes = page.Items.Where(i => !i.IsRightEyeInPair).ToList();
        var countsByColor = leftEyes.GroupBy(i => i.AssetId).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(30, countsByColor.Count);
        Assert.True(countsByColor.Values.Max() - countsByColor.Values.Min() <= 1);
    }

    [Fact]
    public void VerticalGapSlider_StrictlyChangesRowSpacing_AcrossTwentyColors_SixColors_AndMixedBatch()
    {
        var engine = new DefaultPrintLayoutEngine();

        static List<float> GetRowYs(LayoutPage page) => page.Items
            .Where(i => !i.IsRightEyeInPair)
            .Select(i => MathF.Round(i.CenterYMm, 3))
            .Distinct()
            .OrderBy(y => y)
            .ToList();

        // 1. 20 colors * 12.1mm (AutoMultiPage = false):
        //    micro-tightens 3.0 -> 2.05mm to fit 20 pure rows, while preserving 0..2.0mm and 4..10mm monotonic control
        var twenty = Enumerable.Range(1, 20)
            .Select(i => EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset($"v_{i:D2}", $"V {i:D2}", $"#{i:D2}", DesiredCount: 1,
                    ImportGroupId: "grp_v20", ImportGroupName: "20色组",
                    PairedRightBitmapPath: $"/tmp/v_{i:D2}_r.png"),
                12.1f))
            .ToList();

        var baseCfg20 = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            AutoMultiPage: false,
            HorizontalGapMm: 3.0f,
            VerticalGapMm: 0f,
            SafeSpacingGuardEnabled: false,
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var smallSteps = new[] { 0f, 1.0f, 2.0f };
        var smallDeltas = smallSteps.Select(g =>
        {
            var pg = Assert.Single(engine.GeneratePlan(twenty, baseCfg20 with { VerticalGapMm = g }).EffectivePages);
            var ys = GetRowYs(pg);
            Assert.True(ys.Count >= 20, $"Expected >= 20 full-page rows at vGap={g}, got {ys.Count}");
            return ys[1] - ys[0];
        }).ToList();
        for (var i = 1; i < smallDeltas.Count; i++)
            Assert.True(smallDeltas[i] > smallDeltas[i - 1] + 0.5f,
                $"Expected monotonic row delta growth across DISTRIBUTE_TO_MARGINS steps: {string.Join(", ", smallDeltas)}");

        var anchorSmallSteps = new[] { 0f, 1.0f, 1.5f, 2.0f };
        var anchorSmallDeltas = anchorSmallSteps.Select(g =>
        {
            var pg = Assert.Single(engine.GeneratePlan(twenty, baseCfg20 with
            {
                VerticalGapMm = g,
                MarginAlignment = MarginAlignmentMode.ANCHOR_TOP_LEFT
            }).EffectivePages);
            var ys = GetRowYs(pg);
            Assert.True(ys.Count >= 20);
            return ys[1] - ys[0];
        }).ToList();
        for (var i = 1; i < anchorSmallDeltas.Count; i++)
            Assert.True(anchorSmallDeltas[i] > anchorSmallDeltas[i - 1] + 0.45f,
                $"Expected monotonic row delta growth across ANCHOR_TOP_LEFT steps: {string.Join(", ", anchorSmallDeltas)}");

        var largeSteps = new[] { 4.0f, 6.0f, 10.0f };
        var largeDeltasDistribute = largeSteps.Select(g =>
        {
            var pg = Assert.Single(engine.GeneratePlan(twenty, baseCfg20 with { VerticalGapMm = g }).EffectivePages);
            var ys = GetRowYs(pg);
            return ys[1] - ys[0];
        }).ToList();
        Assert.True(largeDeltasDistribute[0] < largeDeltasDistribute[1] && largeDeltasDistribute[1] < largeDeltasDistribute[2],
            $"Expected monotonic row delta growth across large steps: {string.Join(", ", largeDeltasDistribute)}");

        var largeDeltasAnchor = largeSteps.Select(g =>
        {
            var pg = Assert.Single(engine.GeneratePlan(twenty, baseCfg20 with
            {
                VerticalGapMm = g,
                MarginAlignment = MarginAlignmentMode.ANCHOR_TOP_LEFT
            }).EffectivePages);
            var ys = GetRowYs(pg);
            return ys[1] - ys[0];
        }).ToList();
        Assert.InRange(largeDeltasAnchor[0], 16.05f, 16.15f);
        Assert.InRange(largeDeltasAnchor[1], 18.05f, 18.15f);
        Assert.InRange(largeDeltasAnchor[2], 22.05f, 22.15f);

        // 20 colors with AutoMultiPage = true and VerticalGapMm = 5mm -> slotsPerPage >= 20 fits 1 full page with >= 17.1mm row step
        var multi20 = engine.GeneratePlan(twenty, baseCfg20 with { AutoMultiPage = true, VerticalGapMm = 5.0f, SafeSpacingGuardEnabled = true });
        var multiPg = Assert.Single(multi20.EffectivePages);
        Assert.True(GetRowYs(multiPg)[1] - GetRowYs(multiPg)[0] >= 17.05f);

        // 2. 6 colors * 12mm (AUTO_FILL_SINGLE, GROUPED_BLOCKS): equal rows/color + monotonic spacing
        var six = twenty.Take(6).Select(a => EyeMetrics.ApplyCalibratedVerticalDiameter(a, 12.0f)).ToList();
        var sixCfg = baseCfg20 with { AutoMultiPage = true, SafeSpacingGuardEnabled = true };
        var sixDeltas = new[] { 1.5f, 4.0f, 8.0f }.Select(g =>
        {
            var pg = Assert.Single(engine.GeneratePlan(six, sixCfg with { VerticalGapMm = g }).EffectivePages);
            var ys = GetRowYs(pg);
            return ys[1] - ys[0];
        }).ToList();
        Assert.True(sixDeltas[1] > sixDeltas[0] + 1.5f && sixDeltas[2] > sixDeltas[1] + 2.5f,
            $"Expected 6-color row delta growth: {string.Join(", ", sixDeltas)}");

        // 3. MIXED_BATCH (4 colors * 6 pairs = 4 rows): slider increases vertical spacing linearly
        var four = six.Take(4).Select(a => a with { DesiredCount = 6 }).ToList();
        var mixCfg = sixCfg with { FillStrategy = FillStrategy.MIXED_BATCH };
        var mixDeltas = new[] { 1.5f, 3.0f, 6.0f, 10.0f }.Select(g =>
        {
            var pg = Assert.Single(engine.GeneratePlan(four, mixCfg with { VerticalGapMm = g }).EffectivePages);
            var ys = GetRowYs(pg);
            Assert.Equal(4, ys.Count);
            return ys[1] - ys[0];
        }).ToList();
        Assert.InRange(mixDeltas[0], 13.45f, 13.55f);
        Assert.InRange(mixDeltas[1], 14.95f, 15.05f);
        Assert.InRange(mixDeltas[2], 17.95f, 18.05f);
        Assert.InRange(mixDeltas[3], 21.95f, 22.05f);
    }

    [Fact]
    public void TwentyColors_13Mm_And_5Mm_AtVerticalGap3_FillFullA4PageAndRespondToVerticalGap()
    {
        var engine = new DefaultPrintLayoutEngine();

        var assets13 = Enumerable.Range(1, 20)
            .Select(i => EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset($"f13_{i:D2}", $"Color {i:D2}", $"#{i:D2}", DesiredCount: 1,
                    ImportGroupId: "grp_13", ImportGroupName: "13mm组",
                    PairedRightBitmapPath: $"/tmp/f13_{i:D2}_r.png"),
                13.0f))
            .ToList();

        var cfg13 = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            AutoMultiPage: false,
            HorizontalGapMm: 3.0f,
            VerticalGapMm: 3.0f,
            PairInnerGapMm: 3.0f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            SafeSpacingGuardEnabled: false,
            MarginAlignment: MarginAlignmentMode.DISTRIBUTE_TO_MARGINS,
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var pg13 = Assert.Single(engine.GeneratePlan(assets13, cfg13).EffectivePages);
        var ys13 = pg13.Items.Where(i => !i.IsRightEyeInPair).Select(i => MathF.Round(i.CenterYMm, 2)).Distinct().OrderBy(y => y).ToList();
        Assert.Equal(17, ys13.Count); // Full 17 rows on A4 at 13mm + vGap 3mm (102 pairs: first 2 get 6, remaining 18 get 5)
        Assert.InRange(ys13[0] - 6.5f, 7.9f, 8.1f);
        Assert.InRange(ys13[^1] + 6.5f, 288.9f, 289.1f);
        var counts13 = pg13.Items.Where(i => !i.IsRightEyeInPair).GroupBy(i => i.AssetId).ToDictionary(g => g.Key, g => g.Count());
        for (var i = 1; i <= 2; i++) Assert.Equal(6, counts13[$"f13_{i:D2}"]);
        for (var i = 3; i <= 20; i++) Assert.Equal(5, counts13[$"f13_{i:D2}"]);

        // Slider response across 0 -> 1.5 -> 3 -> 5 -> 8 -> 12 for 13mm * 20 colors
        var prevGapStep = 0f;
        foreach (var g in new[] { 0f, 1.5f, 3.0f, 5.0f, 8.0f, 12.0f })
        {
            var pg = Assert.Single(engine.GeneratePlan(assets13, cfg13 with { VerticalGapMm = g }).EffectivePages);
            var ys = pg.Items.Where(i => !i.IsRightEyeInPair).Select(i => MathF.Round(i.CenterYMm, 3)).Distinct().OrderBy(y => y).ToList();
            var step = ys[1] - ys[0];
            Assert.True(step > prevGapStep + 0.3f, $"Expected monotonic step growth at vGap={g}: prev={prevGapStep}, step={step}");
            prevGapStep = step;
        }

        // 5mm * 20 colors at vGap = 3.0 fills all 35 pure single-color rows edge-to-edge on A4
        var assets5 = assets13.Select(a => EyeMetrics.ApplyCalibratedVerticalDiameter(a, 5.0f)).ToList();
        var pg5 = Assert.Single(engine.GeneratePlan(assets5, cfg13).EffectivePages);
        var ys5 = pg5.Items.Where(i => !i.IsRightEyeInPair).Select(i => MathF.Round(i.CenterYMm, 2)).Distinct().OrderBy(y => y).ToList();
        Assert.Equal(35, ys5.Count);
        Assert.InRange(ys5[0] - 2.5f, 7.9f, 8.1f);
        Assert.InRange(ys5[^1] + 2.5f, 288.9f, 289.1f);

        var ys5Loose = Assert.Single(engine.GeneratePlan(assets5, cfg13 with { VerticalGapMm = 6.0f }).EffectivePages)
            .Items.Where(i => !i.IsRightEyeInPair).Select(i => MathF.Round(i.CenterYMm, 2)).Distinct().OrderBy(y => y).ToList();
        Assert.True((ys5Loose[1] - ys5Loose[0]) > (ys5[1] - ys5[0]) + 2.0f);
    }

    [Fact]
    public async Task PsdExport_CmykMode_WritesTruePhotoshopMode4CmykChannels_WithAndWithoutTransparency_AndRoundTrips()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_cmyk_psd_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcPath = Path.Combine(tmpDir, "eye_cmyk_src.png");
            using (var srcBmp = CreateCircularEyeBitmap(165, new SKColor(42, 168, 220, 255)))
                SkiaBitmapCodec.SaveBitmapAsPng(srcBmp, srcPath, dpi: 300);

            var asset = EyeMetrics.ApplyOriginalPhysicalSize(
                new EyeAsset("e1", "Azure", "#01", LocalBitmapPath: srcPath, OriginalWidthPx: 165, OriginalHeightPx: 165, DesiredCount: 2),
                300, 300);

            var engine = new DefaultPrintLayoutEngine();
            var cfgCmykTrans = new LayoutConfig(
                PaperPresetId: "custom",
                PaperWidthMm: 60f,
                PaperHeightMm: 40f,
                Dpi: 300,
                BackgroundColorArgb: 0,
                ColorMode: OutputColorMode.CMYK,
                FillStrategy: FillStrategy.MIXED_BATCH,
                UnitMode: LayoutUnitMode.SINGLE,
                Guides: new PrintGuidesConfig(CutCircleEnabled: false, LabelEnabled: false, ColorCalibrationBarEnabled: false));
            var cfgCmykWhite = cfgCmykTrans with { BackgroundColorArgb = unchecked((int)0xFFFFFFFF) };
            var cfgRgbTrans = cfgCmykTrans with { ColorMode = OutputColorMode.RGB };

            var page = Assert.Single(engine.GeneratePlan([asset], cfgCmykTrans).EffectivePages);
            var assetsMap = new Dictionary<string, EyeAsset> { [asset.Id] = asset };

            var exporter = new SheetExporter();
            var outCmykTrans = Path.Combine(tmpDir, "print_cmyk_trans.psd");
            var outCmykWhite = Path.Combine(tmpDir, "print_cmyk_white.psd");
            var outShowcaseCmyk = Path.Combine(tmpDir, "showcase_cmyk.psd");
            var outRgbTrans = Path.Combine(tmpDir, "print_rgb_trans.psd");

            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgCmykTrans, outCmykTrans);
            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgCmykWhite, outCmykWhite);
            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgRgbTrans, outRgbTrans);

            var showcasePlan = new DefaultShowcaseLayoutEngine().GenerateShowcase([asset], cfgCmykTrans);
            await exporter.ExportShowcasePsdAsync(showcasePlan, assetsMap, cfgCmykTrans, outShowcaseCmyk);

            static (ushort Channels, ushort Depth, ushort Mode) ReadPsdHeaderTuple(string path)
            {
                using var fs = File.OpenRead(path);
                Span<byte> hdr = stackalloc byte[26];
                fs.ReadExactly(hdr);
                Assert.Equal("8BPS", System.Text.Encoding.ASCII.GetString(hdr[..4]));
                return (
                    BinaryPrimitives.ReadUInt16BigEndian(hdr.Slice(12, 2)),
                    BinaryPrimitives.ReadUInt16BigEndian(hdr.Slice(22, 2)),
                    BinaryPrimitives.ReadUInt16BigEndian(hdr.Slice(24, 2)));
            }

            Assert.Equal((5, 8, 4), ReadPsdHeaderTuple(outCmykTrans));
            Assert.Equal((4, 8, 4), ReadPsdHeaderTuple(outCmykWhite));
            Assert.Equal((4, 8, 4), ReadPsdHeaderTuple(outShowcaseCmyk));
            Assert.Equal((4, 8, 3), ReadPsdHeaderTuple(outRgbTrans));

            var parser = new PsdBinaryParser();
            var docTrans = parser.ParseMetadata(outCmykTrans);
            Assert.Equal(PsdColorMode.Cmyk, docTrans.Header.ColorMode);
            Assert.Equal(300, docTrans.Header.ResolutionDpi);
            Assert.True(docTrans.HasMergedTransparency);
            var layer = Assert.Single(docTrans.LayersTopToBottom);

            var layerRaster = parser.DecodeLayerRaster(outCmykTrans, docTrans, layer, maxOutputDimension: 4096);
            Assert.NotNull(layerRaster);
            Assert.Equal(0, (layerRaster!.ArgbPixels[0] >> 24) & 0xFF);
            // White sclera
            Assert.Contains(layerRaster.ArgbPixels, px =>
                ((px >> 24) & 0xFF) == 255 &&
                ((px >> 16) & 0xFF) >= 248 &&
                ((px >> 8) & 0xFF) >= 248 &&
                (px & 0xFF) >= 248);
            // Dark pupil
            Assert.Contains(layerRaster.ArgbPixels, px =>
                ((px >> 24) & 0xFF) == 255 &&
                ((px >> 16) & 0xFF) <= 35 &&
                ((px >> 8) & 0xFF) <= 35 &&
                (px & 0xFF) <= 35);
            // Azure iris
            Assert.Contains(layerRaster.ArgbPixels, px =>
            {
                if (((px >> 24) & 0xFF) != 255) return false;
                int r = (px >> 16) & 0xFF, g = (px >> 8) & 0xFF, b = px & 0xFF;
                return b > g && g > r && b >= 175;
            });

            var mergedTrans = parser.DecodeMergedComposite(outCmykTrans, docTrans, maxOutputDimension: 4096);
            Assert.NotNull(mergedTrans);
            Assert.Equal(0, (mergedTrans!.ArgbPixels[0] >> 24) & 0xFF);

            var docWhite = parser.ParseMetadata(outCmykWhite);
            Assert.Equal(PsdColorMode.Cmyk, docWhite.Header.ColorMode);
            Assert.False(docWhite.HasMergedTransparency);
            var mergedWhite = parser.DecodeMergedComposite(outCmykWhite, docWhite, maxOutputDimension: 4096);
            Assert.NotNull(mergedWhite);
            Assert.Equal(unchecked((int)0xFFFFFFFF), mergedWhite!.ArgbPixels[0]);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void ConvertSrgbToPsdCmykBytes_EnforcesZeroInkWhite_PurePrimaries_And300PercentTotalInkLimit()
    {
        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(255, 255, 255, out var wc, out var wm, out var wy, out var wk);
        Assert.Equal((255, 255, 255, 255), (wc, wm, wy, wk));

        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(0, 255, 255, out var cc, out var cm, out var cy, out var ck);
        Assert.Equal((0, 255, 255, 255), (cc, cm, cy, ck));

        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(255, 0, 255, out var mc, out var mm, out var my, out var mk);
        Assert.Equal((255, 0, 255, 255), (mc, mm, my, mk));

        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(255, 255, 0, out var yc, out var ym, out var yy, out var yk);
        Assert.Equal((255, 255, 0, 255), (yc, ym, yy, yk));

        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(0, 0, 255, out var bc, out var bm, out var by, out var bk);
        Assert.Equal(0, bc);
        Assert.InRange(bm, 26, 79);
        Assert.Equal(255, by);
        Assert.Equal(255, bk);

        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(0, 0, 0, out var kc, out var km, out var ky, out var kk);
        Assert.True(255 - kk >= 220, $"Rich black K ink should be >= 220, got {255 - kk}");
        var totalInk = (255 - kc) + (255 - km) + (255 - ky) + (255 - kk);
        Assert.True(totalInk <= 770, $"Total ink limit (~300% <= 770) exceeded: {totalInk}");
    }

    [Fact]
    public void EyeBase_ConcentricFootprint_ExpandsGridSpacingAndSupportsPerAssetOverrides()
    {
        var stemGlobal = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g1", "GlobalStem", "#01", DesiredCount: 2), 8f);
        var stemBigOverride = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g2", "Override16", "#02", DesiredCount: 1, EyeBaseEnabledOverride: true, EyeBaseDiameterMmOverride: 16f), 8f);
        var stemDisabled = EyeMetrics.ApplyCalibratedVerticalDiameter(
            new EyeAsset("g3", "NoBase", "#03", DesiredCount: 1, EyeBaseEnabledOverride: false), 8f);

        var engine = new DefaultPrintLayoutEngine();
        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.MIXED_BATCH,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.SINGLE,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            SafeSpacingGuardEnabled: false,
            EyeBase: new EyeBaseConfig(Enabled: true, DefaultDiameterMm: 14f));

        var plan = engine.GeneratePlan([stemGlobal, stemBigOverride, stemDisabled], cfg);
        var page = Assert.Single(plan.EffectivePages);

        var i1 = page.Items.First(i => i.AssetId == "g1");
        Assert.InRange(i1.PrintedWidthMm, 13.95f, 14.05f);
        Assert.InRange(i1.PrintedHeightMm, 13.95f, 14.05f);
        Assert.InRange(i1.EffectiveStemPrintedWidthMm, 7.95f, 8.05f);
        Assert.InRange(i1.PrintedBaseDiameterMm, 13.95f, 14.05f);

        var i2 = page.Items.Single(i => i.AssetId == "g2");
        Assert.InRange(i2.PrintedWidthMm, 15.95f, 16.05f);
        Assert.InRange(i2.PrintedBaseDiameterMm, 15.95f, 16.05f);
        Assert.InRange(i2.EffectiveStemPrintedWidthMm, 7.95f, 8.05f);

        var i3 = page.Items.Single(i => i.AssetId == "g3");
        Assert.InRange(i3.PrintedWidthMm, 7.95f, 8.05f);
        Assert.Equal(0f, i3.PrintedBaseDiameterMm);

        // Ensure adjacent items maintain full outer footprint spacing without overlap
        for (var a = 0; a < page.Items.Count; a++)
        for (var b = a + 1; b < page.Items.Count; b++)
        {
            var ia = page.Items[a];
            var ib = page.Items[b];
            var dx = ia.EffectiveCenterXMm - ib.EffectiveCenterXMm;
            var dy = ia.EffectiveCenterYMm - ib.EffectiveCenterYMm;
            var minDist = (ia.PrintedWidthMm + ib.PrintedWidthMm) * 0.5f + 1.9f;
            Assert.True(dx * dx + dy * dy >= minDist * minDist * 0.98f);
        }
    }

    [Fact]
    public async Task EyeBase_MultiLayerPsdExport_SeparatesBaseStemAndGuideLayers_InRgbAndCmyk()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_eyebase_psd_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcPath = Path.Combine(tmpDir, "stem_8mm.png");
            using (var srcBmp = CreateCircularEyeBitmap(190, new SKColor(42, 168, 220, 255)))
                SkiaBitmapCodec.SaveBitmapAsPng(srcBmp, srcPath, dpi: 300);

            var asset = EyeMetrics.ApplyCalibratedVerticalDiameter(
                new EyeAsset("eb1", "Azure", "#01", LocalBitmapPath: srcPath, OriginalWidthPx: 190, OriginalHeightPx: 190, DesiredCount: 1),
                8f);

            var baseCfg = new EyeBaseConfig(
                Enabled: true,
                DefaultDiameterMm: 16f,
                ColorArgb: unchecked((int)0xFFFFFFFF),
                SoftRimShadowEnabled: true,
                SoftRimShadowStrength: 0.24f,
                StemGuideEnabled: true,
                StemGuideStyle: CutLineStyle.DASHED);

            var cfgCmyk = new LayoutConfig(
                PaperPresetId: "custom",
                PaperWidthMm: 40f,
                PaperHeightMm: 40f,
                Dpi: 300,
                BackgroundColorArgb: 0,
                ColorMode: OutputColorMode.CMYK,
                FillStrategy: FillStrategy.MIXED_BATCH,
                UnitMode: LayoutUnitMode.SINGLE,
                MarginAlignment: MarginAlignmentMode.CENTER_COMPACT,
                Margins: new MarginsMm(2f, 2f, 2f, 2f),
                SafeSpacingGuardEnabled: false,
                Guides: new PrintGuidesConfig(CutCircleEnabled: true, IrisGuideEnabled: false, LabelEnabled: false, ColorCalibrationBarEnabled: false),
                EyeBase: baseCfg);
            var cfgRgb = cfgCmyk with { ColorMode = OutputColorMode.RGB };

            var engine = new DefaultPrintLayoutEngine();
            var page = Assert.Single(engine.GeneratePlan([asset], cfgCmyk).EffectivePages);
            var placed = Assert.Single(page.Items);
            var assetsMap = new Dictionary<string, EyeAsset> { [asset.Id] = asset };

            var exporter = new SheetExporter();
            var cmykPsd = Path.Combine(tmpDir, "print_eyebase_cmyk.psd");
            var rgbPsd = Path.Combine(tmpDir, "print_eyebase_rgb.psd");
            var showcaseCmykPsd = Path.Combine(tmpDir, "showcase_eyebase_cmyk.psd");

            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgCmyk, cmykPsd);
            await exporter.ExportPrintPsdAsync(page, assetsMap, cfgRgb, rgbPsd);
            var showcasePlan = new DefaultShowcaseLayoutEngine().GenerateShowcase([asset], cfgCmyk);
            await exporter.ExportShowcasePsdAsync(showcasePlan, assetsMap, cfgCmyk, showcaseCmykPsd);

            var parser = new PsdBinaryParser();

            // 1. Verify CMYK Multi-Layer Print PSD
            var docCmyk = parser.ParseMetadata(cmykPsd);
            Assert.Equal(PsdColorMode.Cmyk, docCmyk.Header.ColorMode);
            Assert.Equal(300, docCmyk.Header.ResolutionDpi);
            Assert.True(docCmyk.HasMergedTransparency);
            Assert.Equal(["裁切与标号辅助层", "眼柄图案层", "眼底垫片层"], docCmyk.LayersTopToBottom.Select(l => l.Node.Name).ToArray());

            var pxPerMm = 300f / 25.4f;
            var cx = (int)MathF.Round(placed.EffectiveCenterXMm * pxPerMm);
            var cy = (int)MathF.Round(placed.EffectiveCenterYMm * pxPerMm);
            var ringX = cx + (int)MathF.Round(6.0f * pxPerMm); // inside 16mm EyeBase (r=8mm), outside 8mm stem (r=4mm)

            var baseLayer = docCmyk.LayersTopToBottom.Single(l => l.Node.Name == "眼底垫片层");
            var baseRaster = parser.DecodeLayerRaster(cmykPsd, docCmyk, baseLayer, maxOutputDimension: 4096)!;
            Assert.Equal(0, (baseRaster.ArgbPixels[0] >> 24) & 0xFF);
            var ringPxOnBase = baseRaster.ArgbPixels[cy * baseRaster.Width + ringX];
            Assert.Equal(255, (ringPxOnBase >> 24) & 0xFF);
            Assert.True(((ringPxOnBase >> 16) & 0xFF) >= 210 && ((ringPxOnBase >> 8) & 0xFF) >= 210 && (ringPxOnBase & 0xFF) >= 210);
            // EyeBase layer must not contain dark pupil center
            var centerOnBase = baseRaster.ArgbPixels[cy * baseRaster.Width + cx];
            Assert.True(((centerOnBase >> 16) & 0xFF) >= 240);

            var stemLayer = docCmyk.LayersTopToBottom.Single(l => l.Node.Name == "眼柄图案层");
            var stemRaster = parser.DecodeLayerRaster(cmykPsd, docCmyk, stemLayer, maxOutputDimension: 4096)!;
            // Ring point outside 8mm stem must be completely transparent on stem layer
            Assert.Equal(0, (stemRaster.ArgbPixels[cy * stemRaster.Width + ringX] >> 24) & 0xFF);
            // Center on stem layer must have opaque dark pupil
            var centerOnStem = stemRaster.ArgbPixels[cy * stemRaster.Width + cx];
            Assert.Equal(255, (centerOnStem >> 24) & 0xFF);
            Assert.True(((centerOnStem >> 16) & 0xFF) <= 35 && ((centerOnStem >> 8) & 0xFF) <= 35 && (centerOnStem & 0xFF) <= 35);

            // 2. Verify RGB Multi-Layer Print PSD
            var docRgb = parser.ParseMetadata(rgbPsd);
            Assert.Equal(PsdColorMode.Rgb, docRgb.Header.ColorMode);
            Assert.Equal(3, docRgb.LayersTopToBottom.Count);

            // 3. Verify CMYK Multi-Layer Showcase PSD
            var docShow = parser.ParseMetadata(showcaseCmykPsd);
            Assert.Equal(PsdColorMode.Cmyk, docShow.Header.ColorMode);
            Assert.Equal(
                ["色号文字与水印层", "眼柄图案层", "眼底垫片层", "色卡背景与卡片层"],
                docShow.LayersTopToBottom.Select(l => l.Node.Name).ToArray());
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    private static void DrawCircleEye(int[] px, int stride, float cx, float cy, float radius, int irisArgb)
    {
        for (var y = Math.Max(0, (int)(cy - radius - 1)); y <= Math.Min(px.Length / stride - 1, (int)(cy + radius + 1)); y++)
        for (var x = Math.Max(0, (int)(cx - radius - 1)); x <= Math.Min(stride - 1, (int)(cx + radius + 1)); x++)
        {
            var dx = x - cx;
            var dy = y - cy;
            var dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist <= radius * 0.38f)
                px[y * stride + x] = unchecked((int)0xFF111111);
            else if (dist <= radius)
                px[y * stride + x] = irisArgb;
        }
    }
}
