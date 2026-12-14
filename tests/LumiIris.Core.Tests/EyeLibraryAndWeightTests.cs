using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using LumiIris.Core.Storage;
using LumiIris.Desktop.Services;
using LumiIris.Desktop.ViewModels;
using SkiaSharp;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class EyeLibraryAndWeightTests
{
    private readonly DefaultPrintLayoutEngine _engine = new();

    private sealed class FakePrintService : IPrintService
    {
        public Task<bool> PrintPlanAsync(LayoutPlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string jobName) =>
            Task.FromResult(true);
    }

    private static EyeAsset MakeAsset(string id, float diameterMm = 12f, string groupId = "grp_1", string groupName = "默认一组", int weightDelta = 0) => new(
        Id: id,
        Name: $"Iris {id}",
        Code: $"#{id}",
        LocalBitmapPath: $"/tmp/{id}_L.png",
        PairedRightBitmapPath: $"/tmp/{id}_R.png",
        NominalDiameterMm: diameterMm,
        TargetWidthMm: diameterMm,
        TargetHeightMm: diameterMm,
        ImportGroupId: groupId,
        ImportGroupName: groupName,
        LayoutWeightDelta: weightDelta);

    private static Dictionary<string, int> CountPlacedUnits(LayoutPlan plan)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var page in plan.EffectivePages)
        {
            foreach (var item in page.Items)
            {
                if (item.Deleted || item.IsRightEyeInPair) continue;
                counts.TryGetValue(item.AssetId, out var c);
                counts[item.AssetId] = c + 1;
            }
        }
        return counts;
    }

    private static void CreateTestPng(string path, SKColor color)
    {
        using var bmp = SkiaBitmapCodec.CreateBlankBitmap(120, 120);
        using (var canvas = new SKCanvas(bmp))
        using (var paint = new SKPaint { Color = color, IsAntialias = true })
            canvas.DrawCircle(60, 60, 48, paint);
        SkiaBitmapCodec.SaveBitmapAsPng(bmp, path, dpi: 300);
    }

    [Fact]
    public void EyeLibrary_SaveRenameReimportAndDelete_DecoupledFromSourceFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_lib_test_{Guid.NewGuid():N}");
        var srcDir = Path.Combine(tempRoot, "src");
        var libDir = Path.Combine(tempRoot, "library");
        var projDir = Path.Combine(tempRoot, "proj_root");
        Directory.CreateDirectory(srcDir);

        try
        {
            var leftPath = Path.Combine(srcDir, "star_L.png");
            var rightPath = Path.Combine(srcDir, "star_R.png");
            CreateTestPng(leftPath, SKColors.RoyalBlue);
            CreateTestPng(rightPath, SKColors.DeepSkyBlue);

            var libRepo = new EyeLibraryRepository(libDir);
            var projRepo = new ProjectRepository(projDir);

            var srcAsset = new EyeAsset(
                Id: "eye_src_1",
                Name: "星海渐变",
                Code: "#07",
                LocalBitmapPath: leftPath,
                PairedRightBitmapPath: rightPath,
                OriginalWidthPx: 120,
                OriginalHeightPx: 120,
                NominalDiameterMm: 14f,
                TargetWidthMm: 14f,
                TargetHeightMm: 14f,
                SourceDpi: 600f,
                ImportGroupId: "grp_star",
                ImportGroupName: "星空系列",
                EyeBaseEnabledOverride: true,
                EyeBaseDiameterMmOverride: 16f);

            var saved = libRepo.SaveAsset(srcAsset);
            Assert.NotNull(saved);
            Assert.True(File.Exists(saved!.LocalBitmapPath));
            Assert.NotNull(saved.PairedRightBitmapPath);
            Assert.True(File.Exists(saved.PairedRightBitmapPath!));

            // Deleting original source files must NOT affect stored library entries
            File.Delete(leftPath);
            File.Delete(rightPath);

            var listed = libRepo.ListEntries();
            Assert.Single(listed);
            Assert.Equal("星空系列", listed[0].EffectiveGroupName);
            Assert.Equal(600f, listed[0].SourceDpi);
            Assert.Equal(16f, listed[0].EyeBaseDiameterMmOverride);

            // Rename entry and group
            Assert.True(libRepo.RenameEntry(saved.Id, "星海渐变 Pro"));
            Assert.Equal(1, libRepo.RenameGroup("星空系列", "畅销常用组"));

            listed = libRepo.ListEntries();
            Assert.Equal("星海渐变 Pro", listed[0].Name);
            Assert.Equal("畅销常用组", listed[0].EffectiveGroupName);

            // Import from library into an isolated workspace project
            var imported = libRepo.CreateWorkspaceAssetFromEntry(
                listed[0], projRepo, "proj_new", "igrp_imp", "畅销常用组");
            Assert.NotNull(imported);
            Assert.NotEqual(listed[0].LocalBitmapPath, imported!.LocalBitmapPath);
            Assert.True(File.Exists(imported.LocalBitmapPath));
            Assert.True(File.Exists(imported.PairedRightBitmapPath!));

            // Deleting from library must NOT delete files already copied into the workspace project
            Assert.True(libRepo.DeleteEntry(saved.Id));
            Assert.Empty(libRepo.ListEntries());
            Assert.False(File.Exists(saved.LocalBitmapPath));
            Assert.True(File.Exists(imported.LocalBitmapPath));
            Assert.True(File.Exists(imported.PairedRightBitmapPath!));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AutoFill_AllZeroWeights_MatchesEqualDistribution()
    {
        var assets = Enumerable.Range(0, 4)
            .Select(i => MakeAsset($"c{i}", 14f, weightDelta: 0))
            .ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS);

        var plan = _engine.GeneratePlan(assets, cfg);
        var counts = CountPlacedUnits(plan);
        Assert.Equal(4, counts.Count);
        var vals = counts.Values.ToList();
        Assert.True(vals.Max() - vals.Min() <= 6, $"Expected balanced default counts, got {string.Join(",", vals)}");
    }

    [Fact]
    public void AutoFill_WeightedBoostAndReduce_KeepsPageFullAndAdjustsCounts()
    {
        var baseAssets = Enumerable.Range(0, 6)
            .Select(i => MakeAsset($"c{i}", 14f, weightDelta: 0))
            .ToList();

        var weightedAssets = baseAssets.Select((a, idx) => idx switch
        {
            0 => a with { LayoutWeightDelta = 3 },
            5 => a with { LayoutWeightDelta = -2 },
            _ => a
        }).ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS);

        var basePlan = _engine.GeneratePlan(baseAssets, cfg);
        var weightedPlan = _engine.GeneratePlan(weightedAssets, cfg);

        var baseCounts = CountPlacedUnits(basePlan);
        var weightedCounts = CountPlacedUnits(weightedPlan);

        Assert.Equal(baseCounts.Values.Sum(), weightedCounts.Values.Sum());
        Assert.True(weightedCounts["c0"] > weightedCounts["c1"],
            $"Boosted c0 ({weightedCounts["c0"]}) should exceed baseline c1 ({weightedCounts["c1"]})");
        Assert.True(weightedCounts["c1"] > weightedCounts["c5"],
            $"Baseline c1 ({weightedCounts["c1"]}) should exceed reduced c5 ({weightedCounts["c5"]})");
        Assert.True(weightedCounts["c5"] >= 1);
    }

    [Fact]
    public void AutoFill_Weighted18ColorsOn18Rows_StillTakesVisibleEffect()
    {
        var baseAssets = Enumerable.Range(0, 18)
            .Select(i => MakeAsset($"c{i:D2}", 10f, weightDelta: 0))
            .ToList();

        var weightedAssets = baseAssets.Select((a, idx) => idx switch
        {
            0 => a with { LayoutWeightDelta = 3 },
            17 => a with { LayoutWeightDelta = -3 },
            _ => a
        }).ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.GROUPED_BLOCKS,
            HorizontalGapMm: 3f,
            VerticalGapMm: 3f,
            PairInnerGapMm: 3f);

        var basePlan = _engine.GeneratePlan(baseAssets, cfg);
        var weightedPlan = _engine.GeneratePlan(weightedAssets, cfg);

        var baseCounts = CountPlacedUnits(basePlan);
        var weightedCounts = CountPlacedUnits(weightedPlan);

        Assert.Equal(baseCounts.Values.Sum(), weightedCounts.Values.Sum());
        Assert.Equal(18, weightedCounts.Count);
        Assert.All(weightedCounts.Values, v => Assert.True(v >= 1));
        Assert.True(weightedCounts["c00"] > weightedCounts["c01"],
            $"Expected c00 ({weightedCounts["c00"]}) > c01 ({weightedCounts["c01"]}) even on exact row count");
        Assert.True(weightedCounts["c01"] > weightedCounts["c17"],
            $"Expected c01 ({weightedCounts["c01"]}) > c17 ({weightedCounts["c17"]})");
    }

    [Fact]
    public void AutoFill_WeightedInterleavedMode_PreservesExactWeightedCounts()
    {
        var baseAssets = Enumerable.Range(0, 4)
            .Select(i => MakeAsset($"c{i}", 14f, weightDelta: 0))
            .ToList();

        var weightedAssets = baseAssets.Select((a, idx) => idx switch
        {
            0 => a with { LayoutWeightDelta = 4 },
            3 => a with { LayoutWeightDelta = -2 },
            _ => a
        }).ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.HONEYCOMB,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
            MultiColorOrderMode: MultiColorOrderMode.INTERLEAVED);

        var basePlan = _engine.GeneratePlan(baseAssets, cfg);
        var weightedPlan = _engine.GeneratePlan(weightedAssets, cfg);

        var baseCounts = CountPlacedUnits(basePlan);
        var weightedCounts = CountPlacedUnits(weightedPlan);

        Assert.Equal(baseCounts.Values.Sum(), weightedCounts.Values.Sum());
        Assert.True(weightedCounts["c0"] > weightedCounts["c1"]);
        Assert.True(weightedCounts["c1"] > weightedCounts["c3"]);
        Assert.True(weightedCounts["c3"] >= 1);

        // Interleaved order spreads c0 across the page rather than placing only in first quarter
        var items = weightedPlan.EffectivePages[0].Items.Where(i => !i.Deleted && !i.IsRightEyeInPair).ToList();
        var secondHalf = items.Skip(items.Count / 2).ToList();
        Assert.Contains(secondHalf, it => it.AssetId == "c0");
    }

    [Fact]
    public void AutoFill_MultiGroupBands_WeightsDistributeBandRows()
    {
        var groupA = Enumerable.Range(0, 2)
            .Select(i => MakeAsset($"a{i}", 14f, "grp_a", "A组", weightDelta: 4))
            .ToList();
        var groupB = Enumerable.Range(0, 2)
            .Select(i => MakeAsset($"b{i}", 14f, "grp_b", "B组", weightDelta: 0))
            .ToList();

        var cfg = new LayoutConfig(
            PaperPresetId: PaperPresets.A4.Id,
            PaperWidthMm: PaperPresets.A4.WidthMm,
            PaperHeightMm: PaperPresets.A4.HeightMm,
            ArrangementMode: ArrangementMode.GRID,
            UnitMode: LayoutUnitMode.PAIR,
            FillStrategy: FillStrategy.AUTO_FILL_SINGLE);

        var plan = _engine.GeneratePlan(groupA.Concat(groupB).ToList(), cfg);
        var counts = CountPlacedUnits(plan);
        var totalA = counts.GetValueOrDefault("a0") + counts.GetValueOrDefault("a1");
        var totalB = counts.GetValueOrDefault("b0") + counts.GetValueOrDefault("b1");

        Assert.True(totalA > totalB, $"Weighted GroupA ({totalA}) should receive more pairs than GroupB ({totalB})");
        Assert.True(totalB >= 2);
    }

    [Fact]
    public async Task WorkspaceViewModel_LibraryGroupRenameAndWeightSteps_WorkCleanly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lumi_vm_lib_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var repo = new ProjectRepository(tempRoot);
            var libRepo = new EyeLibraryRepository(Path.Combine(tempRoot, "library"));
            var vm = new WorkspaceViewModel(
                new DefaultPrintLayoutEngine(),
                new DefaultShowcaseLayoutEngine(),
                repo,
                new DesktopShellService(),
                new DesktopThumbnailService(),
                new FakePrintService(),
                new SheetExporter(),
                new PsdSkiaService(),
                prefs: null,
                eyeLibraryRepo: libRepo);

            await vm.InitializeAsync();
            Assert.True(vm.Assets.Count >= 2);

            var firstId = vm.Assets[0].Id;
            var secondId = vm.Assets[1].Id;
            var gid = vm.Assets[0].Asset.EffectiveImportGroupId;

            // Group rename
            vm.RenameAssetGroup(gid, "常用星空瞳");
            Assert.All(vm.Assets, a => Assert.Equal("常用星空瞳", a.Asset.EffectiveImportGroupName));

            // Save group to library
            vm.SaveGroupToLibrary(gid);
            Assert.True(vm.LibraryEntries.Count >= 2);
            Assert.All(vm.LibraryEntries, e => Assert.Equal("常用星空瞳", e.EffectiveGroupName));

            // Step layout weight in AUTO_FILL_SINGLE
            var beforeFirstCount = CountPlacedUnits(vm.Plan).GetValueOrDefault(firstId);
            vm.StepAssetWeight(firstId, +3);
            vm.StepAssetWeight(secondId, -2);
            Assert.True(vm.HasCustomWeights);
            var afterCounts = CountPlacedUnits(vm.Plan);
            Assert.True(afterCounts[firstId] > afterCounts[secondId]);
            Assert.True(afterCounts[firstId] >= beforeFirstCount);

            // Reset weights
            vm.ResetAllWeights();
            Assert.False(vm.HasCustomWeights);

            // Clear workspace & re-import from library group
            vm.ClearAllAssets();
            Assert.False(vm.HasAssets);
            await vm.ImportLibraryGroupAsync("常用星空瞳");
            Assert.True(vm.HasAssets);
            Assert.True(vm.Assets.Count >= 2);

            // Batch delete selected library entries (mirrors Select All -> Delete Selected)
            var allLibIds = vm.LibraryEntries.Select(e => e.Id).ToList();
            Assert.True(allLibIds.Count >= 2);
            vm.DeleteLibraryEntries(allLibIds);
            Assert.Empty(vm.LibraryEntries);
            Assert.Contains("眼珠库", vm.StatusMessage);
        }
        finally
        {
            await Task.Delay(80);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ProjectRepository_ConcurrentSaveProjectAsync_DoesNotThrowSharingViolation()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "lumi_concurrent_save_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var repo = new ProjectRepository(tempRoot);
            var project = new IrisProject(
                Id: "proj_concurrent",
                Name: "并发写盘压测工程",
                CreatedAtEpochMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                UpdatedAtEpochMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Config: new LayoutConfig(),
                Assets: Array.Empty<EyeAsset>(),
                Plan: null);

            var tasks = Enumerable.Range(0, 16)
                .Select(i => i % 2 == 0
                    ? repo.SaveProjectAsync(project with { Name = $"并发快照-{i}" })
                    : Task.Run(() => repo.SaveProject(project with { Name = $"同步快照-{i}" })))
                .ToArray();

            await Task.WhenAll(tasks);

            var loaded = (await repo.ListProjectsAsync()).FirstOrDefault(p => p.Id == "proj_concurrent");
            Assert.NotNull(loaded);
            Assert.Equal("proj_concurrent", loaded!.Id);
            Assert.True(
                loaded.Name.StartsWith("并发快照-", StringComparison.Ordinal) ||
                loaded.Name.StartsWith("同步快照-", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
