using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using LumiIris.Core.Storage;
using SkiaSharp;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class ColorFamilyGroupingTests
{
    private readonly DefaultPrintLayoutEngine _engine = new();
    private readonly EyeAutoSplitAnalyzer _splitAnalyzer = new();

    private static EyeAsset MakeBoundAsset(
        string id,
        string famId,
        string famName,
        string importGroupId = "grp_lian",
        float diameterMm = 11f,
        int desiredCount = 3,
        string bitmapPath = "/tmp/sample.png") => new(
        Id: id,
        Name: id,
        Code: id,
        LocalBitmapPath: bitmapPath,
        NominalDiameterMm: diameterMm,
        TargetWidthMm: diameterMm,
        TargetHeightMm: diameterMm,
        DesiredCount: desiredCount,
        ImportGroupId: importGroupId,
        ImportGroupName: importGroupId,
        ColorFamilyId: famId,
        ColorFamilyName: famName,
        ColorFamilyHex: "#883344");

    private static void DrawEyeVariant(int[] px, int w, float cx, float cy, float r, int irisArgb, bool withHeartPupil)
    {
        var h = px.Length / w;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var dx = (x - cx) / r;
            var dy = (y - cy) / r;
            var d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > 1.0f) continue;

            var col = unchecked((int)0xFF1C2028); // outer limbal ring
            if (d < 0.86f) col = irisArgb;
            if (d < 0.30f) col = withHeartPupil ? unchecked((int)0xFFFDF2F8) : unchecked((int)0xFF111318);
            px[y * w + x] = col;
        }
    }

    private static string WriteEyePng(string dir, string fileName, int irisArgb, bool withHeartPupil)
    {
        const int s = 128;
        var px = new int[s * s];
        Array.Fill(px, 0);
        DrawEyeVariant(px, s, s * 0.5f, s * 0.5f, s * 0.45f, irisArgb, withHeartPupil);
        using var bmp = SkiaBitmapCodec.CreateBitmapFromArgb(px, s, s);
        var path = Path.Combine(dir, fileName);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
        return path;
    }

    [Fact]
    public void AutoSplitAnalyzer_Detects2x2SameColorHeartAndPlainBlocks_AndReordersAdjacent()
    {
        // 2 color columns (Red on left, Blue on right) x 2 stacked rows (Row 0 = plain, Row 1 = heart pupil)
        const int w = 520;
        const int h = 280;
        var px = new int[w * h];
        Array.Fill(px, 0);

        var redIris = unchecked((int)0xFFC82848);
        var blueIris = unchecked((int)0xFF2878C8);

        // Row 0: Plain Red (L,R) and Plain Blue (L,R)
        DrawEyeVariant(px, w, 64, 68, 44, redIris, withHeartPupil: false);
        DrawEyeVariant(px, w, 168, 68, 44, redIris, withHeartPupil: false);
        DrawEyeVariant(px, w, 344, 68, 44, blueIris, withHeartPupil: false);
        DrawEyeVariant(px, w, 448, 68, 44, blueIris, withHeartPupil: false);

        // Row 1: Heart Red (L,R) and Heart Blue (L,R)
        DrawEyeVariant(px, w, 64, 198, 44, redIris, withHeartPupil: true);
        DrawEyeVariant(px, w, 168, 198, 44, redIris, withHeartPupil: true);
        DrawEyeVariant(px, w, 344, 198, 44, blueIris, withHeartPupil: true);
        DrawEyeVariant(px, w, 448, 198, 44, blueIris, withHeartPupil: true);

        var plan = _splitAnalyzer.Analyze(new DecodedRaster(w, h, px));
        Assert.Equal(4, plan.PairGroups.Count);
        Assert.Equal(4, plan.DedupedPairGroups.Count);
        Assert.NotNull(plan.PairColorFamilyIndices);
        Assert.Equal(new[] { 1, 1, 2, 2 }, plan.PairColorFamilyIndices);

        // Verify reordered pairs put Red Plain + Red Heart first (same cx ~ 116), then Blue Plain + Blue Heart (cx ~ 396)
        float PairCx((int Left, int Right) p) => (plan.Regions[p.Left].CenterX + plan.Regions[p.Right].CenterX) * 0.5f;
        Assert.InRange(MathF.Abs(PairCx(plan.PairGroups[0]) - PairCx(plan.PairGroups[1])), 0f, 12f);
        Assert.InRange(MathF.Abs(PairCx(plan.PairGroups[2]) - PairCx(plan.PairGroups[3])), 0f, 12f);
        Assert.True(PairCx(plan.PairGroups[2]) - PairCx(plan.PairGroups[0]) > 200f);
    }

    [Fact]
    public void ColorFamilyMatcher_DetectFamiliesAcrossAssets_GroupsSameOuterIrisIgnoresDifferentColors()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_cf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var redIris = unchecked((int)0xFFC82848);
            var blueIris = unchecked((int)0xFF2878C8);
            var greenIris = unchecked((int)0xFF2E9E56);

            var assets = new[]
            {
                MakeBoundAsset("red_plain", "", "", "grp_plain", 11f, 2, WriteEyePng(tmpDir, "rp.png", redIris, false)) with { ColorFamilyId = null },
                MakeBoundAsset("blue_plain", "", "", "grp_plain", 11f, 2, WriteEyePng(tmpDir, "bp.png", blueIris, false)) with { ColorFamilyId = null },
                MakeBoundAsset("green_solo", "", "", "grp_plain", 11f, 2, WriteEyePng(tmpDir, "gs.png", greenIris, false)) with { ColorFamilyId = null },
                MakeBoundAsset("red_heart", "", "", "grp_heart", 11f, 2, WriteEyePng(tmpDir, "rh.png", redIris, true)) with { ColorFamilyId = null },
                MakeBoundAsset("blue_heart", "", "", "grp_heart", 11f, 2, WriteEyePng(tmpDir, "bh.png", blueIris, true)) with { ColorFamilyId = null }
            };

            var families = EyeColorFamilyMatcher.DetectFamiliesAcrossAssets(assets);
            Assert.Equal(2, families.Count);
            Assert.Equal(new[] { "red_plain", "red_heart" }, families[0].MemberAssetIds);
            Assert.Equal(new[] { "blue_plain", "blue_heart" }, families[1].MemberAssetIds);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void AutoFillGroupedBlocks_ColumnCluster_BindsSameColorTightlyAndSeparatesDifferentColors()
    {
        var assets = new[]
        {
            MakeBoundAsset("red_plain", "cf_red", "色组 1", "grp_plain"),
            MakeBoundAsset("yel_plain", "cf_yel", "色组 2", "grp_plain"),
            MakeBoundAsset("blu_plain", "cf_blu", "色组 3", "grp_plain"),
            MakeBoundAsset("red_heart", "cf_red", "色组 1", "grp_heart"),
            MakeBoundAsset("yel_heart", "cf_yel", "色组 2", "grp_heart"),
            MakeBoundAsset("blu_heart", "cf_blu", "色组 3", "grp_heart")
        };

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(assets, cfg);
        var page = Assert.Single(plan.EffectivePages);
        var firstRowLefts = page.Items
            .Where(i => !i.IsRightEyeInPair)
            .GroupBy(i => MathF.Round(i.EffectiveCenterYMm, 2))
            .OrderBy(g => g.Key)
            .First()
            .OrderBy(i => i.EffectiveCenterXMm)
            .ToList();

        Assert.Equal(
            new[] { "red_plain", "red_heart", "yel_plain", "yel_heart", "blu_plain", "blu_heart" },
            firstRowLefts.Select(i => i.AssetId).ToArray());

        // Intra-color spacing (red_plain -> red_heart) must be strictly tighter than inter-color corridor (red_heart -> yel_plain)
        var intraDx = firstRowLefts[1].EffectiveCenterXMm - firstRowLefts[0].EffectiveCenterXMm;
        var interDx = firstRowLefts[2].EffectiveCenterXMm - firstRowLefts[1].EffectiveCenterXMm;
        Assert.True(interDx > intraDx + 1.5f, $"Expected inter-color aisle > intra-color spacing, got inter={interDx:F2}, intra={intraDx:F2}");
    }

    [Fact]
    public void AutoFillGroupedBlocks_RowCluster_BindsSameColorRowsTightlyAndAddsCorridorBetweenColors()
    {
        // 5 colors x 2 styles = 10 assets on 6 cols x 21 rows -> triggers BuildClusterRowGroupedItems
        var assets = new List<EyeAsset>();
        for (var c = 1; c <= 5; c++)
            assets.Add(MakeBoundAsset($"c{c}_plain", $"cf_{c}", $"色组 {c}", "grp_lian"));
        for (var c = 1; c <= 5; c++)
            assets.Add(MakeBoundAsset($"c{c}_heart", $"cf_{c}", $"色组 {c}", "grp_lian"));

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(assets, cfg);
        var page = Assert.Single(plan.EffectivePages);
        var rows = page.Items
            .Where(i => !i.IsRightEyeInPair)
            .GroupBy(i => MathF.Round(i.EffectiveCenterYMm, 2))
            .OrderBy(g => g.Key)
            .Select(g => (Y: g.Key, Families: g.Select(x => x.AssetId.Split('_')[0]).Distinct().ToList()))
            .ToList();

        // Every row belongs exclusively to 1 color family, and each color family appears in 1 contiguous run of rows
        Assert.All(rows, r => Assert.Single(r.Families));
        var famSequence = rows.Select(r => r.Families[0]).ToList();
        var transitions = 0;
        for (var i = 1; i < famSequence.Count; i++)
            if (famSequence[i] != famSequence[i - 1]) transitions++;
        Assert.Equal(4, transitions); // Exactly 5 contiguous color blocks -> 4 boundaries

        // Inter-color vertical step must be strictly larger than intra-color vertical step
        var intraSteps = new List<float>();
        var interSteps = new List<float>();
        for (var i = 1; i < rows.Count; i++)
        {
            var dy = rows[i].Y - rows[i - 1].Y;
            if (famSequence[i] == famSequence[i - 1]) intraSteps.Add(dy);
            else interSteps.Add(dy);
        }
        Assert.True(interSteps.Min() > intraSteps.Max() + 0.5f,
            $"Expected inter-color gap > intra-color gap, got interMin={interSteps.Min():F2}, intraMax={intraSteps.Max():F2}");
    }

    [Fact]
    public void AutoFillGroupedBlocks_15Colors30Styles_KeepsEveryColorSubgroupContiguous()
    {
        // Mirrors full 恋色板cmyk.psd (15 colors x 2 styles = 30 pairs, scrambled plain-then-heart order)
        var assets = new List<EyeAsset>();
        for (var c = 1; c <= 15; c++)
            assets.Add(MakeBoundAsset($"c{c:D2}_plain", $"cf_{c}", $"色组 {c}", "grp_lian"));
        for (var c = 1; c <= 15; c++)
            assets.Add(MakeBoundAsset($"c{c:D2}_heart", $"cf_{c}", $"色组 {c}", "grp_lian"));

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(assets, cfg);
        var page = Assert.Single(plan.EffectivePages);
        var readingOrder = page.Items
            .Where(i => !i.IsRightEyeInPair)
            .OrderBy(i => MathF.Round(i.EffectiveCenterYMm, 1))
            .ThenBy(i => i.EffectiveCenterXMm)
            .Select(i => i.AssetId)
            .ToList();

        Assert.Equal(30, readingOrder.Distinct().Count());

        // Collapse consecutive duplicates -> must see c01_plain immediately followed by c01_heart, ..., c15_plain -> c15_heart
        var runs = new List<string>();
        foreach (var id in readingOrder)
            if (runs.Count == 0 || runs[^1] != id) runs.Add(id);

        Assert.Equal(30, runs.Count);
        for (var c = 0; c < 15; c++)
        {
            Assert.Equal($"c{c + 1:D2}_plain", runs[c * 2]);
            Assert.Equal($"c{c + 1:D2}_heart", runs[c * 2 + 1]);
        }
    }

    [Fact]
    public void MixedBatchGroupedBlocks_PacksSameColorVariantsOnSameRow_AndEyeLibraryPreservesColorFamily()
    {
        var assets = new[]
        {
            MakeBoundAsset("red_plain", "cf_red", "色组 1", "grp_lian", 11f, 3),
            MakeBoundAsset("yel_plain", "cf_yel", "色组 2", "grp_lian", 11f, 3),
            MakeBoundAsset("blu_plain", "cf_blu", "色组 3", "grp_lian", 11f, 3),
            MakeBoundAsset("red_heart", "cf_red", "色组 1", "grp_lian", 11f, 3),
            MakeBoundAsset("yel_heart", "cf_yel", "色组 2", "grp_lian", 11f, 3),
            MakeBoundAsset("blu_heart", "cf_blu", "色组 3", "grp_lian", 11f, 3)
        };

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.MIXED_BATCH,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var plan = _engine.GeneratePlan(assets, cfg);
        var page = Assert.Single(plan.EffectivePages);
        var rows = page.Items
            .Where(i => !i.IsRightEyeInPair)
            .GroupBy(i => MathF.Round(i.EffectiveCenterYMm, 2))
            .OrderBy(g => g.Key)
            .Select(g => g.OrderBy(x => x.EffectiveCenterXMm).Select(x => x.AssetId).ToArray())
            .ToList();

        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "red_plain", "red_plain", "red_plain", "red_heart", "red_heart", "red_heart" }, rows[0]);
        Assert.Equal(new[] { "yel_plain", "yel_plain", "yel_plain", "yel_heart", "yel_heart", "yel_heart" }, rows[1]);
        Assert.Equal(new[] { "blu_plain", "blu_plain", "blu_plain", "blu_heart", "blu_heart", "blu_heart" }, rows[2]);

        // Also verify EyeLibrary roundtrip preserves ColorFamilyId/Name/Hex
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_lib_cf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var png = WriteEyePng(tmpDir, "eye.png", unchecked((int)0xFFC82848), false);
            var libRepo = new EyeLibraryRepository(Path.Combine(tmpDir, "lib"));
            var projRepo = new ProjectRepository(Path.Combine(tmpDir, "proj"));
            var srcAsset = MakeBoundAsset("red_plain", "cf_red", "红系小组", "恋色板", 11f, 2, png);
            var saved = libRepo.SaveAsset(srcAsset);
            Assert.NotNull(saved);
            Assert.Equal("cf_red", saved!.ColorFamilyId);
            Assert.Equal("红系小组", saved.ColorFamilyName);
            Assert.Equal("#883344", saved.ColorFamilyHex);

            var reimported = libRepo.CreateWorkspaceAssetFromEntry(saved, projRepo, "p1", "ig1", "恋色板");
            Assert.NotNull(reimported);
            Assert.Equal("ig1_cf_red", reimported!.ColorFamilyId);
            Assert.Equal("红系小组", reimported.ColorFamilyName);
            Assert.Equal("#883344", reimported.ColorFamilyHex);

            var reimportedGrp2 = libRepo.CreateWorkspaceAssetFromEntry(saved, projRepo, "p1", "ig2", "恋色板");
            Assert.NotNull(reimportedGrp2);
            Assert.Equal("ig2_cf_red", reimportedGrp2!.ColorFamilyId);
            Assert.NotEqual(reimported.ColorFamilyId, reimportedGrp2.ColorFamilyId);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void TwoSizeGroups9mmAnd10mm_TopBottomAndLeftRight_StayInSeparateZonesEvenWithLegacySharedFamilyIds()
    {
        // Reproduces user's exact project: Group 1 (9mm, 30 pairs, 15 families) + Group 2 (10mm, 30 pairs, same legacy family IDs)
        var assets = new List<EyeAsset>();
        for (var c = 1; c <= 15; c++)
        {
            assets.Add(MakeBoundAsset($"g9_c{c:D2}_p", $"cf_{c}", $"色组 {c}", "grp_9mm", 9f, 1));
            assets.Add(MakeBoundAsset($"g9_c{c:D2}_h", $"cf_{c}", $"色组 {c}", "grp_9mm", 9f, 1));
        }
        for (var c = 1; c <= 15; c++)
        {
            assets.Add(MakeBoundAsset($"g10_c{c:D2}_p", $"cf_{c}", $"色组 {c}", "grp_10mm", 10f, 1));
            assets.Add(MakeBoundAsset($"g10_c{c:D2}_h", $"cf_{c}", $"色组 {c}", "grp_10mm", 10f, 1));
        }

        // 1. TOP_BOTTOM ("上下分排"): 9mm strictly in top half, 10mm strictly in bottom half
        var cfgTB = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            GroupSplitDirection: GroupSplitDirection.TOP_BOTTOM,
            HorizontalGapMm: 2f,
            VerticalGapMm: 2f,
            Margins: new MarginsMm(8f, 8f, 8f, 8f),
            Guides: new PrintGuidesConfig(LabelEnabled: false));

        var planTB = _engine.GeneratePlan(assets, cfgTB);
        var pageTB = Assert.Single(planTB.EffectivePages);
        var items9TB = pageTB.Items.Where(i => i.AssetId.StartsWith("g9_", StringComparison.Ordinal)).ToList();
        var items10TB = pageTB.Items.Where(i => i.AssetId.StartsWith("g10_", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(items9TB);
        Assert.NotEmpty(items10TB);
        var max9Bottom = items9TB.Max(i => i.EffectiveCenterYMm + i.PrintedHeightMm * 0.5f);
        var min10Top = items10TB.Min(i => i.EffectiveCenterYMm - i.PrintedHeightMm * 0.5f);
        Assert.True(min10Top >= max9Bottom + 2f, $"TOP_BOTTOM should separate 9mm top from 10mm bottom: max9={max9Bottom:F2}, min10={min10Top:F2}");

        // 2. LEFT_RIGHT ("左右分排"): 9mm strictly in left half, 10mm strictly in right half
        var cfgLR = cfgTB with { GroupSplitDirection = GroupSplitDirection.LEFT_RIGHT };
        var planLR = _engine.GeneratePlan(assets, cfgLR);
        var pageLR = Assert.Single(planLR.EffectivePages);
        var items9LR = pageLR.Items.Where(i => i.AssetId.StartsWith("g9_", StringComparison.Ordinal)).ToList();
        var items10LR = pageLR.Items.Where(i => i.AssetId.StartsWith("g10_", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(items9LR);
        Assert.NotEmpty(items10LR);
        var max9Right = items9LR.Max(i => i.EffectiveCenterXMm + i.PrintedWidthMm * 0.5f);
        var min10Left = items10LR.Min(i => i.EffectiveCenterXMm - i.PrintedWidthMm * 0.5f);
        Assert.True(min10Left >= max9Right + 2f, $"LEFT_RIGHT should separate 9mm left from 10mm right: max9R={max9Right:F2}, min10L={min10Left:F2}");

        // Unique InstanceIds across combined zones
        Assert.Equal(pageLR.Items.Count, pageLR.Items.Select(i => i.InstanceId).Distinct().Count());
    }

    [Fact]
    public void EyeLibrary_ListEntries_UsesNaturalNumericOrder()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_lib_ord_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var png = WriteEyePng(tmpDir, "eye.png", unchecked((int)0xFFC82848), false);
            var libRepo = new EyeLibraryRepository(Path.Combine(tmpDir, "lib"));
            var batch = Enumerable.Range(1, 15).Select(i => new EyeAsset(
                Id: $"a_{i}",
                Name: $"恋色板cmyk·第{i}对",
                Code: $"#{i:D2}",
                LocalBitmapPath: png,
                NominalDiameterMm: 10f,
                TargetWidthMm: 10f,
                TargetHeightMm: 10f,
                ImportGroupId: "grp_lian",
                ImportGroupName: "恋")).ToList();

            libRepo.SaveAssets(batch, "恋");
            var listed = libRepo.ListEntries();
            Assert.Equal(15, listed.Count);
            for (var i = 0; i < 15; i++)
            {
                Assert.Equal($"#{i + 1:D2}", listed[i].Code);
                Assert.Equal($"恋色板cmyk·第{i + 1}对", listed[i].Name);
            }
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }
}
