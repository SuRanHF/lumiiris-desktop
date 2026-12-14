using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LumiIris.Core.Models;

namespace LumiIris.Core.Layout;

public interface IPrintLayoutEngine
{
    LayoutPlan GeneratePlan(IReadOnlyList<EyeAsset> assets, LayoutConfig config, string? primaryAssetId = null);
    LayoutPlan NudgeItem(LayoutPlan plan, string instanceId, float deltaXMm, float deltaYMm);
    LayoutPlan DeleteItem(LayoutPlan plan, string instanceId);
    LayoutPlan ReplaceItemAsset(LayoutPlan plan, string instanceId, EyeAsset newAsset, LayoutConfig config);
}

public interface IShowcaseLayoutEngine
{
    ShowcasePlan GenerateShowcase(IReadOnlyList<EyeAsset> assets, LayoutConfig config);
}

public sealed class DefaultPrintLayoutEngine : IPrintLayoutEngine
{
    private sealed record UnitSpec(
        EyeAsset Asset,
        float PrintedW,
        float PrintedH,
        float UnitW,
        float UnitH,
        string SerialLabel,
        float StemW = 0f,
        float StemH = 0f,
        float BaseD = 0f
    );

    private static (float OuterW, float OuterH, float StemW, float StemH, float BaseD) ComputePrintedFootprint(
        EyeAsset asset, LayoutConfig config, float scale)
    {
        var eb = config.EffectiveEyeBase;
        var stemW = Math.Max(2f, asset.TargetWidthMm * scale);
        var stemH = Math.Max(2f, asset.TargetHeightMm * scale);
        if (!asset.IsEyeBaseActive(eb))
            return (stemW, stemH, stemW, stemH, 0f);
        var baseD = Math.Max(2f, asset.EffectiveEyeBaseDiameterMm(eb) * scale);
        return (Math.Max(stemW, baseD), Math.Max(stemH, baseD), stemW, stemH, baseD);
    }

    private readonly record struct LatticeSlot(float X, float Y);

    private sealed record LatticeGeometry(
        IReadOnlyList<LatticeSlot> Slots,
        int Cols,
        int OddCols,
        int Rows,
        float StepX,
        float RowStepY,
        float MinRowStepY,
        float StaggerX,
        float EvenStartX,
        float OddStartX,
        float EvenSpanW,
        float RowSpanH,
        bool IsColumnStagger
    );

    public LayoutPlan GeneratePlan(IReadOnlyList<EyeAsset> assets, LayoutConfig config, string? primaryAssetId = null)
    {
        assets = assets.Where(a => a.Enabled).ToList();
        var paperW = Math.Max(40f, config.EffectivePaperWidthMm);
        var paperH = Math.Max(40f, config.EffectivePaperHeightMm);

        if (assets.Count == 0)
        {
            return new LayoutPlan(
                Pages: new[] { new LayoutPage(0, paperW, paperH, Array.Empty<PlacedEyeItem>()) },
                Statistics: new LayoutStatistics(PageCount: 1)
            );
        }

        var scale = config.EffectiveOpticalCompensation.EffectiveScale();
        var guides = config.EffectiveGuides;
        var margins = config.EffectiveMargins;
        var labelExtraH = guides.LabelEnabled ? 3.2f : 0f;

        var rawMinX = config.EffectiveMarginMm(margins.Left);
        var rawMinY = config.EffectiveMarginMm(margins.Top);
        var rawMaxX = Math.Max(rawMinX + 5f, paperW - config.EffectiveMarginMm(margins.Right));
        var rawMaxY = Math.Max(rawMinY + 5f, paperH - config.EffectiveMarginMm(margins.Bottom));
        var rawUsableW = rawMaxX - rawMinX;
        var rawUsableH = rawMaxY - rawMinY;

        var bleedPad = Math.Max(0f, guides.BleedMm);
        var applyBleedInset = rawUsableW > bleedPad * 2f + 5f && rawUsableH > bleedPad * 2f + 5f;
        var minX = rawMinX + (applyBleedInset ? bleedPad : 0f);
        var minY = rawMinY + (applyBleedInset ? bleedPad : 0f);
        var maxX = rawMaxX - (applyBleedInset ? bleedPad : 0f);
        var maxY = rawMaxY - (applyBleedInset ? bleedPad : 0f);
        var usableW = Math.Max(5f, maxX - minX);
        var usableH = Math.Max(5f, maxY - minY);

        // Optional reserved blank strip for per-zone size labels (guaranteed non-overlapping with eyes)
        var zoneCfg = config.EffectiveZoneLabel;
        float stripLeft = 0f, stripTop = 0f, stripW = 0f, stripH = 0f;
        if (zoneCfg.Enabled)
        {
            var maxBand = Math.Min(40f, Math.Min(usableW, usableH) * 0.35f);
            var bandMm = Math.Clamp(zoneCfg.ReserveBandMm, 6f, Math.Max(6f, maxBand));
            switch (zoneCfg.Placement)
            {
                case ZoneLabelPlacement.RIGHT_STRIP:
                    stripLeft = maxX - bandMm;
                    stripTop = minY;
                    stripW = bandMm;
                    stripH = usableH;
                    maxX -= bandMm;
                    break;
                case ZoneLabelPlacement.LEFT_STRIP:
                    stripLeft = minX;
                    stripTop = minY;
                    stripW = bandMm;
                    stripH = usableH;
                    minX += bandMm;
                    break;
                case ZoneLabelPlacement.TOP_STRIP:
                case ZoneLabelPlacement.CORNER_TOP_LEFT:
                    stripLeft = minX;
                    stripTop = minY;
                    stripW = usableW;
                    stripH = bandMm;
                    minY += bandMm;
                    break;
                case ZoneLabelPlacement.BOTTOM_STRIP:
                case ZoneLabelPlacement.CORNER_BOTTOM_RIGHT:
                    stripLeft = minX;
                    stripTop = maxY - bandMm;
                    stripW = usableW;
                    stripH = bandMm;
                    maxY -= bandMm;
                    break;
            }
            usableW = Math.Max(5f, maxX - minX);
            usableH = Math.Max(5f, maxY - minY);
        }

        var plan = config.FillStrategy switch
        {
            FillStrategy.AUTO_FILL_SINGLE when assets.Count <= 1 =>
                LayoutSingleFill(
                    assets.FirstOrDefault(a => a.Id == primaryAssetId) ?? assets[0],
                    config, scale, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH),
            FillStrategy.AUTO_FILL_SINGLE =>
                LayoutAutoFillMulti(assets, config, scale, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH),
            _ =>
                LayoutMixedBatch(assets, config, scale, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH)
        };

        return zoneCfg.Enabled
            ? AttachZoneLabelsToPlan(plan, assets, config, stripLeft, stripTop, stripW, stripH)
            : plan;
    }

    private LayoutPlan LayoutSingleFill(
        EyeAsset asset, LayoutConfig config, float scale,
        float minX, float minY, float maxX, float maxY,
        float paperW, float paperH, float labelExtraH, float usableW, float usableH)
    {
        var (pw, ph, stemW, stemH, baseD) = ComputePrintedFootprint(asset, config, scale);
        var isPair = config.UnitMode == LayoutUnitMode.PAIR;
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var uw = isPair ? pw * 2f + effPairGap : pw;
        var spec = new UnitSpec(asset, pw, ph, uw, ph, FormatNominalItemLabel(asset, config), stemW, stemH, baseD);
        var items = new List<PlacedEyeItem>();

        var lattice = SolveLattice(pw, ph, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: true);
        if (lattice != null)
        {
            for (var i = 0; i < lattice.Slots.Count; i++)
            {
                var s = lattice.Slots[i];
                AddUnitItems(items, spec.Asset, 0, s.X, s.Y, spec.PrintedW, spec.PrintedH, config, i + 1);
            }
            FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
        }

        var page = new LayoutPage(0, paperW, paperH, items);
        return new LayoutPlan(new[] { page }, ComputeStats(new[] { page }, usableW, usableH, 0));
    }

    private static string DesignGroupKey(EyeAsset asset)
    {
        if (!string.IsNullOrWhiteSpace(asset.ImportGroupId)) return $"imp:{asset.ImportGroupId}";
        if (!string.IsNullOrWhiteSpace(asset.PsdGroupId)) return $"grp:{asset.PsdGroupId}";
        if (!string.IsNullOrWhiteSpace(asset.PsdSourcePath)) return $"psd:{asset.PsdSourcePath}";
        return "manual";
    }

    private static bool IsCompatibleCellGroup(IReadOnlyList<UnitSpec> specs)
    {
        if (specs.Count <= 1) return true;
        var minPw = specs.Min(s => s.PrintedW);
        var maxPw = specs.Max(s => s.PrintedW);
        var minPh = specs.Min(s => s.PrintedH);
        var maxPh = specs.Max(s => s.PrintedH);
        return (maxPw - minPw) <= Math.Max(1.8f, maxPw * 0.16f) &&
               (maxPh - minPh) <= Math.Max(1.8f, maxPh * 0.16f);
    }

    private LayoutPlan LayoutAutoFillMulti(
        IReadOnlyList<EyeAsset> assets, LayoutConfig config, float scale,
        float minX, float minY, float maxX, float maxY,
        float paperW, float paperH, float labelExtraH, float usableW, float usableH)
    {
        var isPair = config.UnitMode == LayoutUnitMode.PAIR;
        var effHGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var effVGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);

        var specs = assets.Select(asset =>
        {
            var (pw, ph, stemW, stemH, baseD) = ComputePrintedFootprint(asset, config, scale);
            var uw = isPair ? pw * 2f + effPairGap : pw;
            return new UnitSpec(asset, pw, ph, uw, ph, FormatNominalItemLabel(asset, config), stemW, stemH, baseD);
        }).ToList();

        var groupsMap = new Dictionary<string, List<UnitSpec>>();
        var groupEntries = new List<List<UnitSpec>>();
        foreach (var sp in specs)
        {
            var k = DesignGroupKey(sp.Asset);
            if (!groupsMap.TryGetValue(k, out var gl))
            {
                gl = new List<UnitSpec>();
                groupsMap[k] = gl;
                groupEntries.Add(gl);
            }
            gl.Add(sp);
        }

        // In GROUPED_BLOCKS ("同色分块避让") under TOP_BOTTOM mode, if assets from different import groups
        // share a ColorFamilyId with matching diameters AND bridge incomplete singletons across groups
        // (e.g. "无爱心" imported separately from "有爱心"), merge those linked groups.
        // Never merge groups with different diameters (e.g. 9mm vs 10mm) or in explicit LEFT_RIGHT split mode.
        var isGroupedBlocks = config.MultiColorOrderMode != MultiColorOrderMode.INTERLEAVED;
        if (isGroupedBlocks && config.GroupSplitDirection == GroupSplitDirection.TOP_BOTTOM && groupEntries.Count > 1)
        {
            groupEntries = MergeGroupsLinkedByColorFamily(groupEntries);
        }

        if (isGroupedBlocks)
        {
            for (var gi = 0; gi < groupEntries.Count; gi++)
            {
                var (clusters, hasMulti) = BuildColorFamilyClusters(groupEntries[gi]);
                if (hasMulti)
                    groupEntries[gi] = clusters.SelectMany(c => c).ToList();
            }
        }

        // Single design group with compatible dimensions (covers identical assets and trimmed split pairs/sets):
        if (groupEntries.Count == 1 && IsCompatibleCellGroup(groupEntries[0]))
        {
            var singleSpecs = groupEntries[0];
            var pages = FillSingleDesignCompatiblePages(
                singleSpecs, config, isPair, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH);
            var overflowCount = pages.Count == 1 && singleSpecs.Count > pages[0].Items.Count / (isPair ? 2 : 1)
                ? singleSpecs.Count - pages[0].Items.Count / (isPair ? 2 : 1)
                : 0;
            return new LayoutPlan(pages, ComputeStats(pages, usableW, usableH, Math.Max(0, overflowCount)));
        }

        // Multi-group LEFT_RIGHT ("左右分排"): each group occupies its own clean vertical column zone (e.g. 9mm Left, 10mm Right)
        if (groupEntries.Count >= 2 && config.GroupSplitDirection == GroupSplitDirection.LEFT_RIGHT)
        {
            var leftRightPlan = TryLayoutAutoFillMultiLeftRight(
                groupEntries, config, isPair, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH);
            if (leftRightPlan != null)
                return leftRightPlan;
        }

        // Multi-group or heterogeneous single group (TOP_BOTTOM: e.g. 9mm Top Half, 10mm Bottom Half)
        var items = new List<PlacedEyeItem>();
        var gCount = Math.Max(1, groupEntries.Count);
        var isHoneycomb = config.ArrangementMode == ArrangementMode.HONEYCOMB;
        var desiredCorridorGapY = isHoneycomb
            ? Math.Max(8.0f, effVGap * 1.8f)
            : Math.Max(8.0f, effVGap * 3.0f);

        if (gCount >= 2 && groupEntries.All(g => IsCompatibleCellGroup(g)))
        {
            var maxCellW = groupEntries.Max(g => g.Max(x => x.PrintedW));
            var maxCellH = groupEntries.Max(g => g.Max(x => x.PrintedH));
            var maxCellUw = isPair ? maxCellW * 2f + effPairGap : maxCellW;
            var groupUnitWVariance = groupEntries.Max(g => g.Max(x => x.UnitW)) - groupEntries.Min(g => g.Min(x => x.UnitW));
            var groupCellHVariance = maxCellH - groupEntries.Min(g => g.Min(x => x.PrintedH));
            // Only share one unified cell envelope when groups actually share the same physical eye size;
            // distinct sizes (e.g. 9mm vs 10mm) should each solve their own optimal top/bottom zone lattice.
            var shareEnvelope = groupUnitWVariance <= 0.45f && groupCellHVariance <= 0.45f;

            var requireUniformRows = config.MultiColorOrderMode != MultiColorOrderMode.INTERLEAVED &&
                                     groupEntries.Any(g => g.Count > 1);
            var sharedLattice = shareEnvelope
                ? SolveLattice(maxCellW, maxCellH, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: false, requireUniformRowCols: requireUniformRows)
                : null;

            var bandCells = shareEnvelope
                ? groupEntries.Select(g => (Group: g, CellW: maxCellW, CellH: maxCellH, CellUw: maxCellUw, Lattice: sharedLattice)).ToList()
                : [];

            var validBands = shareEnvelope ? bandCells.Where(b => b.Lattice != null).ToList() : [];
            if (validBands.Count > 0)
            {
                var repLat = validBands[0].Lattice!;
                var minStepY = repLat.MinRowStepY;
                var rowSpanH = repLat.RowSpanH;
                var aCount = validBands.Count;
                var maxPhysicalRows = 1 + Math.Max(0, (int)((usableH - rowSpanH + 0.005f) / minStepY));

                // When there are more groups than physical rows on the sheet, avoid silently dropping
                // tail groups — merge compatible specs into a unified full-page fill instead.
                if (aCount > maxPhysicalRows && IsCompatibleCellGroup(specs))
                {
                    var mergedPages = FillSingleDesignCompatiblePages(
                        specs, config, isPair, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH);
                    var overflowCount = mergedPages.Count == 1 && specs.Count > mergedPages[0].Items.Count / (isPair ? 2 : 1)
                        ? specs.Count - mergedPages[0].Items.Count / (isPair ? 2 : 1)
                        : 0;
                    return new LayoutPlan(mergedPages, ComputeStats(mergedPages, usableW, usableH, Math.Max(0, overflowCount)));
                }

                var effectiveTotalRows = aCount;
                var effectiveCorridorGapY = 0f;
                if (maxPhysicalRows >= aCount)
                {
                    var foundFull = false;
                    for (var cand = maxPhysicalRows; cand >= aCount; cand--)
                    {
                        var neededH = (cand - aCount) * minStepY + aCount * rowSpanH + (aCount - 1) * desiredCorridorGapY;
                        if (neededH <= usableH + 0.005f)
                        {
                            effectiveTotalRows = cand;
                            effectiveCorridorGapY = desiredCorridorGapY;
                            foundFull = true;
                            break;
                        }
                    }
                    if (!foundFull && aCount > 1)
                    {
                        effectiveTotalRows = aCount;
                        var slack = Math.Max(0f, usableH - aCount * rowSpanH);
                        effectiveCorridorGapY = Math.Clamp(slack / (aCount - 1), 0f, desiredCorridorGapY);
                    }
                }
                else if (aCount > 1)
                {
                    var slack = Math.Max(0f, usableH - aCount * rowSpanH);
                    effectiveCorridorGapY = Math.Clamp(slack / (aCount - 1), 0f, desiredCorridorGapY);
                }

                // Absorb residual slack vertically only when bands actually fill page row capacity
                var stepYUse = minStepY;
                var baseUsedH = (effectiveTotalRows - aCount) * stepYUse + aCount * rowSpanH + (aCount - 1) * effectiveCorridorGapY;
                var residualSlackH = Math.Max(0f, usableH - baseUsedH);
                if (config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS &&
                    effectiveTotalRows >= maxPhysicalRows &&
                    residualSlackH > 0.05f)
                {
                    var intraSteps = effectiveTotalRows - aCount;
                    if (intraSteps > 0)
                    {
                        stepYUse += residualSlackH / intraSteps;
                    }
                    else if (aCount > 1)
                    {
                        effectiveCorridorGapY += residualSlackH / (aCount - 1);
                    }
                }

                var anyBandCustomWeight = validBands.Any(b => b.Group.Any(s =>
                    s.Asset.ClampedLayoutWeightDelta != 0 || s.Asset.ClampedGroupLayoutWeightDelta != 0));
                var bandWeights = validBands.Select(b =>
                    b.Group.Sum(s => s.Asset.EffectiveLayoutWeight) * ComputeGroupWeightMultiplier(b.Group)).ToArray();
                var bandRowTargets = AllocateWeightedCountsForWeights(bandWeights, effectiveTotalRows, !anyBandCustomWeight);
                var totalUsedH = (effectiveTotalRows - aCount) * stepYUse + aCount * rowSpanH + (aCount - 1) * effectiveCorridorGapY;
                var cursorY = config.MarginAlignment == MarginAlignmentMode.CENTER_COMPACT
                    ? minY + Math.Max(0f, (usableH - totalUsedH) * 0.5f)
                    : minY;
                var serial = 1;

                for (var gIdx = 0; gIdx < aCount; gIdx++)
                {
                    var band = validBands[gIdx];
                    var lat = band.Lattice!;
                    var wantRows = Math.Max(1, bandRowTargets[gIdx]);
                    if (cursorY + lat.RowSpanH > minY + usableH + 0.01f) break;
                    var availRows = 1 + Math.Max(0, (int)((minY + usableH - cursorY - lat.RowSpanH + 0.005f) / stepYUse));
                    var bandRows = Math.Min(wantRows, availRows);
                    if (bandRows <= 0) break;

                    var bandSlots = new List<LatticeSlot>();
                    for (var r = 0; r < bandRows; r++)
                    {
                        var isOdd = isHoneycomb && r % 2 == 1;
                        var rCols = isOdd ? lat.OddCols : lat.Cols;
                        var x = isOdd ? lat.OddStartX : lat.EvenStartX;
                        var y = cursorY + r * stepYUse;
                        for (var c = 0; c < rCols; c++)
                        {
                            bandSlots.Add(new LatticeSlot(x, y));
                            x += lat.StepX;
                        }
                    }

                    serial = PlaceSpecsIntoSlots(
                        items, band.Group, bandSlots, band.CellUw, band.CellH,
                        config, isPair, pageIndex: 0, serial, useInterleaved: config.MultiColorOrderMode == MultiColorOrderMode.INTERLEAVED);
                    cursorY += (bandRows - 1) * stepYUse + lat.RowSpanH + effectiveCorridorGapY;
                }

                FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                var page = new LayoutPage(0, paperW, paperH, items);
                return new LayoutPlan(new[] { page }, ComputeStats(new[] { page }, usableW, usableH, 0));
            }
        }

        // General heterogeneous groups / mixed-size items inside the same group:
        var minGroupHeights = groupEntries.Select(g => g.Min(x => x.PrintedH + labelExtraH)).ToArray();
        var minGroupHeightSum = minGroupHeights.Sum();

        // If too many separate groups exist to give every group even 1 row vertically,
        // never starve groups 0..N-2 and hand the whole sheet to group N-1.
        if (gCount > 1 && minGroupHeightSum > usableH + 0.01f)
        {
            if (IsCompatibleCellGroup(specs))
            {
                var mergedPages = FillSingleDesignCompatiblePages(
                    specs, config, isPair, minX, minY, maxX, maxY, paperW, paperH, labelExtraH, usableW, usableH);
                var overflowCount = mergedPages.Count == 1 && specs.Count > mergedPages[0].Items.Count / (isPair ? 2 : 1)
                    ? specs.Count - mergedPages[0].Items.Count / (isPair ? 2 : 1)
                    : 0;
                return new LayoutPlan(mergedPages, ComputeStats(mergedPages, usableW, usableH, Math.Max(0, overflowCount)));
            }

            groupEntries = new List<List<UnitSpec>> { specs };
            gCount = 1;
            minGroupHeights = new[] { specs.Min(x => x.PrintedH + labelExtraH) };
            minGroupHeightSum = minGroupHeights[0];
        }

        var genCorridorGapY = gCount > 1
            ? Math.Min(desiredCorridorGapY, Math.Max(0f, usableH - minGroupHeightSum) / (gCount - 1))
            : 0f;
        var groupShareWeights = groupEntries
            .Select(g => Math.Max(0.05, g.Sum(s => s.Asset.EffectiveLayoutWeight) * ComputeGroupWeightMultiplier(g)))
            .ToArray();
        var bandCursorY = minY;
        var runningSerial = 1;

        for (var gIdx = 0; gIdx < groupEntries.Count; gIdx++)
        {
            var groupSpecs = groupEntries[gIdx];
            var remainingMinH = 0f;
            var remainingWeightSum = 0.0;
            for (var k = gIdx; k < groupEntries.Count; k++)
            {
                remainingWeightSum += groupShareWeights[k];
                if (k > gIdx)
                    remainingMinH += minGroupHeights[k] + genCorridorGapY;
            }
            if (remainingWeightSum <= 1e-6) remainingWeightSum = 1.0;

            var maxAllowedH = Math.Max(minGroupHeights[gIdx], (minY + usableH - bandCursorY) - remainingMinH);
            var remainingSlackH = Math.Max(0f, maxAllowedH - minGroupHeights[gIdx]);
            var targetBandH = minGroupHeights[gIdx] + (float)(remainingSlackH * (groupShareWeights[gIdx] / remainingWeightSum));
            var availBandH = gIdx == gCount - 1
                ? (minY + usableH - bandCursorY)
                : Math.Min(Math.Max(minGroupHeights[gIdx], targetBandH), maxAllowedH);
            if (availBandH <= 0.5f) break;

            var blockMaxY = Math.Min(maxY, bandCursorY + availBandH);
            if (IsCompatibleCellGroup(groupSpecs))
            {
                var zoneCfg = config with { AutoMultiPage = false };
                var zonePages = FillSingleDesignCompatiblePages(
                    groupSpecs, zoneCfg, isPair, minX, bandCursorY, maxX, blockMaxY, paperW, paperH, labelExtraH, usableW, availBandH);
                if (zonePages.Count > 0 && zonePages[0].Items.Count > 0)
                {
                    var zoneItems = zonePages[0].Items;
                    AppendReindexedZoneItems(items, zoneItems, gIdx);
                    var bandMaxY = zoneItems.Max(it => it.CenterYMm + it.PrintedHeightMm * 0.5f + labelExtraH);
                    bandCursorY = bandMaxY + genCorridorGapY;
                    continue;
                }
            }

            // Genuinely mixed disparate sizes inside one group: binary-search the exact max slot count
            // that fits inside availBandH so late items in grouped mode are never pushed off the bottom!
            var fitSpecs = groupSpecs.Where(sp => sp.UnitW <= usableW + 0.01f && sp.PrintedH + labelExtraH <= availBandH + 0.01f).ToList();
            if (fitSpecs.Count == 0) continue;

            var interleaved = config.MultiColorOrderMode == MultiColorOrderMode.INTERLEAVED;
            var hasCustomWrapWeights = fitSpecs.Any(s => s.Asset.ClampedLayoutWeightDelta != 0);
            var minUnitArea = Math.Max(4f, fitSpecs.Min(s => (s.UnitW + effHGap) * (s.PrintedH + labelExtraH + effVGap)));
            var upperSlots = Math.Clamp((int)MathF.Ceiling(usableW * availBandH / minUnitArea) + fitSpecs.Count, fitSpecs.Count, 800);

            List<UnitSpec> BuildSeqForTotal(int totalSlots)
            {
                var counts = AllocateWeightedCounts(fitSpecs, totalSlots);
                var seq = new List<UnitSpec>(totalSlots);
                if (interleaved)
                {
                    if (!hasCustomWrapWeights)
                    {
                        for (var i = 0; i < totalSlots; i++)
                            seq.Add(fitSpecs[i % fitSpecs.Count]);
                    }
                    else
                    {
                        AppendWeightedInterleavedSpecs(seq, fitSpecs, counts, totalSlots);
                    }
                }
                else
                {
                    for (var i = 0; i < fitSpecs.Count; i++)
                    {
                        for (var c = 0; c < counts[i]; c++)
                            seq.Add(fitSpecs[i]);
                    }
                }
                return seq;
            }

            bool SeqFitsInBand(List<UnitSpec> seq)
            {
                var testY = bandCursorY;
                var testX = minX;
                var testRowMaxH = 0f;
                var testRowIdx = 0;
                foreach (var sp in seq)
                {
                    if (testX + sp.UnitW > maxX + 0.01f)
                    {
                        testY += testRowMaxH + effVGap + labelExtraH;
                        testRowIdx++;
                        testRowMaxH = 0f;
                        var stagger = isHoneycomb && testRowIdx % 2 == 1 ? ComputeGenericHoneycombStaggerX(sp, isPair, effHGap, effPairGap, usableW) : 0f;
                        testX = minX + stagger;
                        if (testX + sp.UnitW > maxX + 0.01f) testX = minX;
                    }
                    if (testY + sp.PrintedH + labelExtraH > blockMaxY + 0.01f) return false;
                    testX += sp.UnitW + effHGap;
                    testRowMaxH = Math.Max(testRowMaxH, sp.PrintedH);
                }
                return true;
            }

            var lo = 1;
            var hi = upperSlots;
            var bestSlots = 1;
            while (lo <= hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (SeqFitsInBand(BuildSeqForTotal(mid)))
                {
                    bestSlots = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            var seqList = BuildSeqForTotal(bestSlots);

            var placedUnits = new List<(UnitSpec Spec, float X, float Y)>();
            var rowY = bandCursorY;
            var rowX = minX;
            var rowMaxH = 0f;
            var rowIdx = 0;
            var rowStart = 0;

            foreach (var sp in seqList)
            {
                if (rowX + sp.UnitW > maxX + 0.01f)
                {
                    DistributeOrAlignTempRow(placedUnits, rowStart, placedUnits.Count, minX, usableW, config.MarginAlignment, isHoneycomb);
                    rowY += rowMaxH + effVGap + labelExtraH;
                    rowIdx++;
                    rowMaxH = 0f;
                    var stagger = isHoneycomb && rowIdx % 2 == 1 ? ComputeGenericHoneycombStaggerX(sp, isPair, effHGap, effPairGap, usableW) : 0f;
                    rowX = minX + stagger;
                    if (rowX + sp.UnitW > maxX + 0.01f) rowX = minX;
                    rowStart = placedUnits.Count;
                }
                if (rowY + sp.PrintedH + labelExtraH > blockMaxY + 0.01f) break;
                placedUnits.Add((sp, rowX, rowY));
                rowX += sp.UnitW + effHGap;
                rowMaxH = Math.Max(rowMaxH, sp.PrintedH);
            }
            DistributeOrAlignTempRow(placedUnits, rowStart, placedUnits.Count, minX, usableW, config.MarginAlignment, isHoneycomb);

            foreach (var p in placedUnits)
                AddUnitItems(items, p.Spec.Asset, 0, p.X, p.Y, p.Spec.PrintedW, p.Spec.PrintedH, config, runningSerial++);

            if (placedUnits.Count > 0)
                bandCursorY = placedUnits.Max(p => p.Y + p.Spec.PrintedH + labelExtraH) + genCorridorGapY;
        }

        FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
        var finalPage = new LayoutPage(0, paperW, paperH, items);
        return new LayoutPlan(new[] { finalPage }, ComputeStats(new[] { finalPage }, usableW, usableH, 0));
    }

    private List<LayoutPage> FillSingleDesignCompatiblePages(
        IReadOnlyList<UnitSpec> specs,
        LayoutConfig config,
        bool isPair,
        float minX, float minY, float maxX, float maxY,
        float paperW, float paperH, float labelExtraH, float usableW, float usableH)
    {
        var cellW = specs.Max(s => s.PrintedW);
        var cellH = specs.Max(s => s.PrintedH);
        var effHGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var effVGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var cellUw = isPair ? cellW * 2f + effPairGap : cellW;
        var isHoneycomb = config.ArrangementMode == ArrangementMode.HONEYCOMB;
        var isInterleaved = specs.Count > 1 && config.MultiColorOrderMode == MultiColorOrderMode.INTERLEAVED;
        var (colorClusters, hasMultiMemberFamily) = !isInterleaved
            ? BuildColorFamilyClusters(specs)
            : (specs.Select(s => new List<UnitSpec> { s }).ToList(), false);
        var orderedSpecs = hasMultiMemberFamily
            ? colorClusters.SelectMany(c => c).ToList()
            : specs;
        var hasCustomWeights = orderedSpecs.Any(s => s.Asset.ClampedLayoutWeightDelta != 0);
        var requireUniformRows = !isInterleaved && orderedSpecs.Count > 1;

        var lattice = SolveLattice(cellW, cellH, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: true, requireUniformRowCols: requireUniformRows);
        if (lattice == null || lattice.Slots.Count == 0)
            return new List<LayoutPage> { new(0, paperW, paperH, Array.Empty<PlacedEyeItem>()) };

        // Color-family aware column-block split in GRID mode:
        // keep styles of the SAME color tightly adjacent while adding vertical aisles ONLY between DIFFERENT color groups.
        if (!hasCustomWeights && !isHoneycomb && !isInterleaved && hasMultiMemberFamily &&
            colorClusters.Count > 1 && lattice.Cols >= colorClusters.Count && (lattice.Cols % colorClusters.Count == 0))
        {
            var colsPerCluster = lattice.Cols / colorClusters.Count;
            if (colorClusters.All(cl => cl.Count <= colsPerCluster && colsPerCluster % cl.Count == 0))
            {
                const float minColAisleExtraMm = 2.2f;
                var compactSpanW = (lattice.Cols - 1) * (cellUw + effHGap) + cellUw;
                var rawSlackW = usableW - compactSpanW;
                if (rawSlackW >= (colorClusters.Count - 1) * minColAisleExtraMm)
                {
                    var desiredColAisleExtraMm = Math.Max(5.0f, effHGap * 2.0f);
                    var extraColGap = config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS
                        ? rawSlackW / (colorClusters.Count - 1)
                        : Math.Min(desiredColAisleExtraMm, rawSlackW / (colorClusters.Count - 1));
                    var compactStepX = cellUw + effHGap;
                    var blockTotalW = compactSpanW + (colorClusters.Count - 1) * extraColGap;
                    var startX = config.MarginAlignment switch
                    {
                        MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minX,
                        _ => minX + Math.Max(0f, (usableW - blockTotalW) * 0.5f)
                    };
                    var items = new List<PlacedEyeItem>();
                    var serial = 1;
                    for (var r = 0; r < lattice.Rows; r++)
                    {
                        var y = minY + r * lattice.RowStepY;
                        var x = startX;
                        for (var c = 0; c < lattice.Cols; c++)
                        {
                            var clIdx = Math.Clamp(c / colsPerCluster, 0, colorClusters.Count - 1);
                            if (c > 0 && clIdx != ((c - 1) / colsPerCluster))
                                x += extraColGap;
                            var cl = colorClusters[clIdx];
                            var inClCol = c % colsPerCluster;
                            var colsPerStyle = Math.Max(1, colsPerCluster / cl.Count);
                            var spec = cl[Math.Clamp(inClCol / colsPerStyle, 0, cl.Count - 1)];
                            var px = x + (cellUw - spec.UnitW) * 0.5f;
                            var py = y + (cellH - spec.PrintedH) * 0.5f;
                            AddUnitItems(items, spec.Asset, 0, px, py, spec.PrintedW, spec.PrintedH, config, serial++);
                            x += compactStepX;
                        }
                    }
                    FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                    return new List<LayoutPage> { new(0, paperW, paperH, items) };
                }
            }
        }

        // Column-block split in GRID mode when user wants easy vertical column cutting (only with uniform default weights & no multi-style families)
        if (!hasCustomWeights && !isHoneycomb && !isInterleaved && !hasMultiMemberFamily &&
            orderedSpecs.Count > 1 && lattice.Cols >= orderedSpecs.Count && (lattice.Cols % orderedSpecs.Count == 0))
        {
            const float minColAisleExtraMm = 2.2f;
            var compactSpanW = (lattice.Cols - 1) * (cellUw + effHGap) + cellUw;
            var rawSlackW = usableW - compactSpanW;
            if (rawSlackW >= (orderedSpecs.Count - 1) * minColAisleExtraMm)
            {
                var desiredColAisleExtraMm = Math.Max(5.0f, effHGap * 2.0f);
                var extraColGap = config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS
                    ? rawSlackW / (orderedSpecs.Count - 1)
                    : Math.Min(desiredColAisleExtraMm, rawSlackW / (orderedSpecs.Count - 1));
                var compactStepX = cellUw + effHGap;
                var blockTotalW = compactSpanW + (orderedSpecs.Count - 1) * extraColGap;
                var startX = config.MarginAlignment switch
                {
                    MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minX,
                    _ => minX + Math.Max(0f, (usableW - blockTotalW) * 0.5f)
                };
                var colGroupSize = lattice.Cols / orderedSpecs.Count;
                var items = new List<PlacedEyeItem>();
                var serial = 1;
                for (var r = 0; r < lattice.Rows; r++)
                {
                    var y = minY + r * lattice.RowStepY;
                    var x = startX;
                    for (var c = 0; c < lattice.Cols; c++)
                    {
                        if (c > 0 && (c / colGroupSize) != ((c - 1) / colGroupSize))
                            x += extraColGap;
                        var spec = orderedSpecs[Math.Clamp(c / colGroupSize, 0, orderedSpecs.Count - 1)];
                        var px = x + (cellUw - spec.UnitW) * 0.5f;
                        var py = y + (cellH - spec.PrintedH) * 0.5f;
                        AddUnitItems(items, spec.Asset, 0, px, py, spec.PrintedW, spec.PrintedH, config, serial++);
                        x += compactStepX;
                    }
                }
                FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                return new List<LayoutPage> { new(0, paperW, paperH, items) };
            }
        }

        // Color-family row-block grouping (BOTH GRID and HONEYCOMB):
        // binds same-color styles (e.g. No-Heart + Heart) tightly in consecutive rows/slots as one color subgroup,
        // and concentrates available vertical breathing room between DIFFERENT color subgroups.
        if (!isInterleaved && hasMultiMemberFamily && colorClusters.Count >= 2)
        {
            var rowLattice = lattice.IsColumnStagger
                ? (SolveLattice(cellW, cellH, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: false, requireUniformRowCols: requireUniformRows) ?? lattice)
                : lattice;

            if (!rowLattice.IsColumnStagger && rowLattice.Cols > 0 && rowLattice.Rows >= colorClusters.Count)
            {
                var clusterWeights = colorClusters.Select(cl => cl.Sum(s => s.Asset.EffectiveLayoutWeight)).ToArray();
                var allDefaultClusterW = !hasCustomWeights && colorClusters.All(cl => cl.Count == colorClusters[0].Count);
                var clusterRowSpans = AllocateWeightedCountsForWeights(clusterWeights, rowLattice.Rows, allDefaultClusterW);

                var minClRows = clusterRowSpans.Min();
                var maxClRows = clusterRowSpans.Max();
                var everyClusterFitsMembers = Enumerable.Range(0, colorClusters.Count)
                    .All(ci => clusterRowSpans[ci] * rowLattice.Cols >= colorClusters[ci].Count);
                var balancedEnough = hasCustomWeights || minClRows >= 2 || maxClRows == minClRows;

                if (everyClusterFitsMembers && balancedEnough)
                {
                    var items = BuildClusterRowGroupedItems(
                        colorClusters, rowLattice, clusterRowSpans, cellUw, cellH, effVGap, config, isHoneycomb,
                        minX, maxX, minY, maxY, usableH, labelExtraH, pageIndex: 0);
                    return new List<LayoutPage> { new(0, paperW, paperH, items) };
                }
            }
        }

        // GROUPED_BLOCKS for uniform column-staggered Honeycomb sub-rows (lattice.Cols % 2 == 0) when enough sub-rows exist
        if (!isInterleaved && !hasMultiMemberFamily && orderedSpecs.Count > 1 && lattice.IsColumnStagger && lattice.Cols >= 2 && lattice.Cols % 2 == 0)
        {
            var subCols = lattice.Cols / 2;
            var subRows = lattice.Slots.Count / subCols;
            if (subRows >= orderedSpecs.Count && lattice.Slots.Count == subRows * subCols)
            {
                var rowSpans = AllocateWeightedCounts(orderedSpecs, subRows);
                var canUseWeightedSubRows = !hasCustomWeights ||
                    (subRows >= orderedSpecs.Count * 2 && AllocationPreservesWeightContrast(orderedSpecs, rowSpans));
                if (canUseWeightedSubRows)
                {
                    var rowToAsset = new int[subRows];
                    var curR = 0;
                    for (var ai = 0; ai < orderedSpecs.Count; ai++)
                    {
                        var span = rowSpans[ai];
                        for (var k = 0; k < span && curR < subRows; k++)
                            rowToAsset[curR++] = ai;
                    }

                    var items = new List<PlacedEyeItem>();
                    var serial = 1;
                    for (var sr = 0; sr < subRows; sr++)
                    {
                        var spec = orderedSpecs[rowToAsset[sr]];
                        for (var c = 0; c < subCols; c++)
                        {
                            var slot = lattice.Slots[sr * subCols + c];
                            var px = slot.X + (cellUw - spec.UnitW) * 0.5f;
                            var py = slot.Y + (cellH - spec.PrintedH) * 0.5f;
                            AddUnitItems(items, spec.Asset, 0, px, py, spec.PrintedW, spec.PrintedH, config, serial++);
                        }
                    }
                    FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                    return new List<LayoutPage> { new(0, paperW, paperH, items) };
                }
            }
        }

        // GROUPED_BLOCKS: strict 1-color-per-row assignment in BOTH GRID and HONEYCOMB when every color gets >= 1 full row
        // (and when custom weights exist, only if whole-row allocation preserves weight contrast); otherwise fall through to full-page slot fill
        if (!isInterleaved && orderedSpecs.Count > 1)
        {
            var rowLattice = lattice.IsColumnStagger
                ? (SolveLattice(cellW, cellH, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: false, requireUniformRowCols: requireUniformRows) ?? lattice)
                : lattice;

            if (!rowLattice.IsColumnStagger && rowLattice.Cols > 0 && rowLattice.Rows >= orderedSpecs.Count)
            {
                var rowSpans = AllocateWeightedCounts(orderedSpecs, rowLattice.Rows);
                var canUseWeightedRows = !hasCustomWeights ||
                    (rowLattice.Rows >= orderedSpecs.Count * 2 && AllocationPreservesWeightContrast(orderedSpecs, rowSpans));
                if (canUseWeightedRows)
                {
                    var items = BuildPureRowGroupedItems(
                        orderedSpecs, rowLattice, rowSpans, cellUw, cellH, config, isHoneycomb, minX, maxX, minY, maxY, labelExtraH, pageIndex: 0);
                    return new List<LayoutPage> { new(0, paperW, paperH, items) };
                }
            }
        }

        // Standard single-page / multi-page continuous slot fill (INTERLEAVED or > slotsPerPage colors fallback)
        var slotsPerPage = lattice.Slots.Count;
        if (orderedSpecs.Count <= slotsPerPage || !config.AutoMultiPage)
        {
            var items = new List<PlacedEyeItem>();
            PlaceSpecsIntoSlots(items, orderedSpecs, lattice.Slots, cellUw, cellH, config, isPair, pageIndex: 0, startSerial: 1, useInterleaved: isInterleaved);
            FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
            return new List<LayoutPage> { new(0, paperW, paperH, items) };
        }

        var resultPages = new List<LayoutPage>();
        var cursor = 0;
        var pIdx = 0;
        while (cursor < orderedSpecs.Count)
        {
            var batch = orderedSpecs.Skip(cursor).Take(slotsPerPage).ToList();
            cursor += batch.Count;
            var pageItems = new List<PlacedEyeItem>();
            PlaceSpecsIntoSlots(pageItems, batch, lattice.Slots, cellUw, cellH, config, isPair, pageIndex: pIdx, startSerial: 1, useInterleaved: isInterleaved);
            FinalizePageAlignment(pageItems, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
            resultPages.Add(new LayoutPage(pIdx, paperW, paperH, pageItems));
            pIdx++;
        }
        return resultPages;
    }

    private static int PlaceSpecsIntoSlots(
        List<PlacedEyeItem> target,
        IReadOnlyList<UnitSpec> specs,
        IReadOnlyList<LatticeSlot> slots,
        float cellUw,
        float cellH,
        LayoutConfig config,
        bool isPair,
        int pageIndex,
        int startSerial,
        bool useInterleaved)
    {
        if (specs.Count == 0 || slots.Count == 0) return startSerial;
        var n = specs.Count;
        var totalSlots = slots.Count;
        var serial = startSerial;
        var hasCustomWeights = specs.Any(s => s.Asset.ClampedLayoutWeightDelta != 0);

        if (n <= totalSlots)
        {
            var counts = AllocateWeightedCounts(specs, totalSlots);
            if (useInterleaved)
            {
                if (!hasCustomWeights)
                {
                    for (var s = 0; s < totalSlots; s++)
                    {
                        var sp = specs[s % n];
                        var slot = slots[s];
                        var px = slot.X + (cellUw - sp.UnitW) * 0.5f;
                        var py = slot.Y + (cellH - sp.PrintedH) * 0.5f;
                        AddUnitItems(target, sp.Asset, pageIndex, px, py, sp.PrintedW, sp.PrintedH, config, serial++);
                    }
                }
                else
                {
                    var interleavedSpecs = new List<UnitSpec>(totalSlots);
                    AppendWeightedInterleavedSpecs(interleavedSpecs, specs, counts, totalSlots);
                    for (var s = 0; s < totalSlots && s < interleavedSpecs.Count; s++)
                    {
                        var sp = interleavedSpecs[s];
                        var slot = slots[s];
                        var px = slot.X + (cellUw - sp.UnitW) * 0.5f;
                        var py = slot.Y + (cellH - sp.PrintedH) * 0.5f;
                        AddUnitItems(target, sp.Asset, pageIndex, px, py, sp.PrintedW, sp.PrintedH, config, serial++);
                    }
                }
            }
            else
            {
                var slotIdx = 0;
                for (var i = 0; i < n; i++)
                {
                    var copies = counts[i];
                    var sp = specs[i];
                    for (var c = 0; c < copies && slotIdx < totalSlots; c++)
                    {
                        var slot = slots[slotIdx++];
                        var px = slot.X + (cellUw - sp.UnitW) * 0.5f;
                        var py = slot.Y + (cellH - sp.PrintedH) * 0.5f;
                        AddUnitItems(target, sp.Asset, pageIndex, px, py, sp.PrintedW, sp.PrintedH, config, serial++);
                    }
                }
            }
        }
        else
        {
            var limit = Math.Min(n, totalSlots);
            var ordered = hasCustomWeights
                ? specs.Select((sp, idx) => (Spec: sp, Index: idx))
                    .OrderByDescending(x => x.Spec.Asset.EffectiveLayoutWeight)
                    .ThenBy(x => x.Index)
                    .Take(limit)
                    .OrderBy(x => x.Index)
                    .Select(x => x.Spec)
                    .ToList()
                : specs.Take(limit).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var sp = ordered[i];
                var slot = slots[i];
                var px = slot.X + (cellUw - sp.UnitW) * 0.5f;
                var py = slot.Y + (cellH - sp.PrintedH) * 0.5f;
                AddUnitItems(target, sp.Asset, pageIndex, px, py, sp.PrintedW, sp.PrintedH, config, serial++);
            }
        }

        return serial;
    }

    private static List<PlacedEyeItem> BuildPureRowGroupedItems(
        IReadOnlyList<UnitSpec> batchSpecs,
        LatticeGeometry rowLattice,
        int[] rowSpans,
        float cellUw,
        float cellH,
        LayoutConfig config,
        bool isHoneycomb,
        float minX,
        float maxX,
        float minY,
        float maxY,
        float labelExtraH,
        int pageIndex)
    {
        var bestRows = rowLattice.Rows;
        var rowToAsset = new int[bestRows];
        var curR = 0;
        for (var ai = 0; ai < batchSpecs.Count; ai++)
        {
            var span = rowSpans[ai];
            for (var k = 0; k < span && curR < bestRows; k++)
                rowToAsset[curR++] = ai;
        }

        var rowStepUse = config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS && bestRows >= 2
            ? rowLattice.RowStepY
            : rowLattice.MinRowStepY;

        var items = new List<PlacedEyeItem>();
        var serial = 1;
        for (var r = 0; r < bestRows; r++)
        {
            var y = minY + r * rowStepUse;
            var isOdd = isHoneycomb && r % 2 == 1;
            var x = isOdd ? rowLattice.OddStartX : rowLattice.EvenStartX;
            var spec = batchSpecs[rowToAsset[r]];
            for (var c = 0; c < rowLattice.Cols; c++)
            {
                var px = x + (cellUw - spec.UnitW) * 0.5f;
                var py = y + (cellH - spec.PrintedH) * 0.5f;
                AddUnitItems(items, spec.Asset, pageIndex, px, py, spec.PrintedW, spec.PrintedH, config, serial++);
                x += rowLattice.StepX;
            }
        }
        FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
        return items;
    }

    private static (List<List<UnitSpec>> Clusters, bool HasMultiMemberFamily) BuildColorFamilyClusters(IReadOnlyList<UnitSpec> specs)
    {
        var clusters = new List<List<UnitSpec>>();
        var byFamily = new Dictionary<string, List<UnitSpec>>(StringComparer.Ordinal);
        foreach (var sp in specs)
        {
            var fid = sp.Asset.ColorFamilyId;
            if (!string.IsNullOrWhiteSpace(fid))
            {
                if (!byFamily.TryGetValue(fid!, out var cl))
                {
                    cl = new List<UnitSpec>();
                    byFamily[fid!] = cl;
                    clusters.Add(cl);
                }
                cl.Add(sp);
            }
            else
            {
                clusters.Add(new List<UnitSpec> { sp });
            }
        }
        return (clusters, clusters.Any(c => c.Count >= 2));
    }

    private static List<List<UnitSpec>> MergeGroupsLinkedByColorFamily(List<List<UnitSpec>> groupEntries)
    {
        var gCount = groupEntries.Count;
        var parent = Enumerable.Range(0, gCount).ToArray();
        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
            {
                if (ra < rb) parent[rb] = ra;
                else parent[ra] = rb;
            }
        }

        var familyToGroup = new Dictionary<string, int>(StringComparer.Ordinal);
        var groupAvgDiam = groupEntries
            .Select(g => g.Count > 0 ? g.Average(s => s.Asset.NominalDiameterMm) : 0f)
            .ToArray();
        var perGroupFamCounts = groupEntries
            .Select(g => g
                .Where(s => !string.IsNullOrWhiteSpace(s.Asset.ColorFamilyId))
                .GroupBy(s => s.Asset.ColorFamilyId!, StringComparer.Ordinal)
                .ToDictionary(gr => gr.Key, gr => gr.Count(), StringComparer.Ordinal))
            .ToArray();

        for (var g = 0; g < gCount; g++)
        {
            foreach (var sp in groupEntries[g])
            {
                var fid = sp.Asset.ColorFamilyId;
                if (string.IsNullOrWhiteSpace(fid)) continue;
                if (familyToGroup.TryGetValue(fid!, out var prevG))
                {
                    var ra = Find(prevG);
                    var rb = Find(g);
                    if (ra != rb)
                    {
                        // Never cross-merge groups with distinct eye diameters (e.g. 9mm vs 10mm)
                        if (MathF.Abs(groupAvgDiam[prevG] - groupAvgDiam[g]) > 0.25f)
                            continue;

                        // Never cross-merge when BOTH groups already have >= 2 members of this family internally
                        // (e.g. duplicate imports of the same dual-style colorway sheet)
                        var cntPrev = perGroupFamCounts[prevG].TryGetValue(fid!, out var c1) ? c1 : 0;
                        var cntCur = perGroupFamCounts[g].TryGetValue(fid!, out var c2) ? c2 : 0;
                        if (cntPrev >= 2 && cntCur >= 2)
                            continue;

                        var combined = new List<UnitSpec>();
                        for (var k = 0; k < gCount; k++)
                        {
                            var rk = Find(k);
                            if (rk == ra || rk == rb)
                                combined.AddRange(groupEntries[k]);
                        }
                        if (IsCompatibleCellGroup(combined))
                            Union(ra, rb);
                    }
                }
                else
                {
                    familyToGroup[fid!] = g;
                }
            }
        }

        var mergedByRoot = new Dictionary<int, List<UnitSpec>>();
        for (var g = 0; g < gCount; g++)
        {
            var r = Find(g);
            if (!mergedByRoot.TryGetValue(r, out var list))
            {
                list = new List<UnitSpec>();
                mergedByRoot[r] = list;
            }
            list.AddRange(groupEntries[g]);
        }

        return mergedByRoot.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
    }

    private static void AppendReindexedZoneItems(
        List<PlacedEyeItem> target,
        IReadOnlyList<PlacedEyeItem> zoneItems,
        int zoneIdx)
    {
        var prefix = $"z{zoneIdx}_";
        for (var i = 0; i < zoneItems.Count; i++)
        {
            var it = zoneItems[i];
            target.Add(it with
            {
                InstanceId = prefix + it.InstanceId,
                PairGroupId = string.IsNullOrWhiteSpace(it.PairGroupId) ? null : prefix + it.PairGroupId
            });
        }
    }

    private LayoutPlan? TryLayoutAutoFillMultiLeftRight(
        List<List<UnitSpec>> groupEntries,
        LayoutConfig config,
        bool isPair,
        float minX, float minY, float maxX, float maxY,
        float paperW, float paperH, float labelExtraH, float usableW, float usableH)
    {
        var gCount = groupEntries.Count;
        if (gCount < 2) return null;

        var effHGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var effVGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var isHoneycomb = config.ArrangementMode == ArrangementMode.HONEYCOMB;
        var desiredCorridorGapX = Math.Max(6.0f, effHGap * 2.5f);

        var minGroupWidths = groupEntries
            .Select(g => IsCompatibleCellGroup(g) ? g.Max(x => x.UnitW) : g.Min(x => x.UnitW))
            .ToArray();
        var minWidthSum = minGroupWidths.Sum();
        if (minWidthSum > usableW + 0.01f)
            return null; // Too many groups horizontally — caller falls back cleanly to TOP_BOTTOM

        var corridorGapX = Math.Min(desiredCorridorGapX, Math.Max(0f, usableW - minWidthSum) / (gCount - 1));

        // Weight horizontal zone widths by group layout weight & natural unit width so multi-size splits stay proportional
        var shareWeights = groupEntries
            .Select(g =>
            {
                var wSum = Math.Max(0.05, g.Sum(s => s.Asset.EffectiveLayoutWeight) * ComputeGroupWeightMultiplier(g));
                var avgUw = Math.Max(4.0, g.Average(s => (double)s.UnitW));
                return wSum * Math.Sqrt(avgUw);
            })
            .ToArray();

        var items = new List<PlacedEyeItem>();
        var cursorX = minX;
        var zoneCfg = config with { AutoMultiPage = false };
        var runningSerial = 1;

        for (var gIdx = 0; gIdx < gCount; gIdx++)
        {
            var groupSpecs = groupEntries[gIdx];
            var remainingMinW = 0f;
            var remainingWeightSum = 0.0;
            for (var k = gIdx; k < gCount; k++)
            {
                remainingWeightSum += shareWeights[k];
                if (k > gIdx)
                    remainingMinW += minGroupWidths[k] + corridorGapX;
            }
            if (remainingWeightSum <= 1e-6) remainingWeightSum = 1.0;

            var maxAllowedW = Math.Max(minGroupWidths[gIdx], (minX + usableW - cursorX) - remainingMinW);
            var remainingSlackW = Math.Max(0f, maxAllowedW - minGroupWidths[gIdx]);
            var targetZoneW = minGroupWidths[gIdx] + (float)(remainingSlackW * (shareWeights[gIdx] / remainingWeightSum));
            var availZoneW = gIdx == gCount - 1
                ? Math.Max(minGroupWidths[gIdx], minX + usableW - cursorX)
                : Math.Min(Math.Max(minGroupWidths[gIdx], targetZoneW), maxAllowedW);
            if (availZoneW <= 0.5f) break;

            var zoneMaxX = Math.Min(maxX, cursorX + availZoneW);
            if (IsCompatibleCellGroup(groupSpecs))
            {
                var zonePages = FillSingleDesignCompatiblePages(
                    groupSpecs, zoneCfg, isPair, cursorX, minY, zoneMaxX, maxY, paperW, paperH, labelExtraH, availZoneW, usableH);
                if (zonePages.Count > 0 && zonePages[0].Items.Count > 0)
                {
                    var zoneItems = zonePages[0].Items;
                    AppendReindexedZoneItems(items, zoneItems, gIdx);
                    var actualMaxX = zoneItems.Max(it => it.CenterXMm + it.PrintedWidthMm * 0.5f);
                    cursorX = actualMaxX + corridorGapX;
                    continue;
                }
            }

            // Heterogeneous group inside a vertical zone: row-wrap within [cursorX .. zoneMaxX] x [minY .. maxY]
            var fitSpecs = groupSpecs.Where(sp => sp.UnitW <= availZoneW + 0.01f && sp.PrintedH + labelExtraH <= usableH + 0.01f).ToList();
            if (fitSpecs.Count == 0)
            {
                cursorX = zoneMaxX + corridorGapX;
                continue;
            }

            var placed = new List<(UnitSpec Spec, float X, float Y)>();
            var rowY = minY;
            var rowX = cursorX;
            var rowMaxH = 0f;
            var rowIdx = 0;
            var rowStart = 0;
            var interleaved = config.MultiColorOrderMode == MultiColorOrderMode.INTERLEAVED;
            var minArea = Math.Max(4f, fitSpecs.Min(s => (s.UnitW + effHGap) * (s.PrintedH + labelExtraH + effVGap)));
            var estTotal = Math.Clamp((int)MathF.Floor(availZoneW * usableH / minArea), fitSpecs.Count, 400);
            var counts = AllocateWeightedCounts(fitSpecs, estTotal);
            var seq = new List<UnitSpec>(estTotal);
            if (interleaved)
            {
                AppendWeightedInterleavedSpecs(seq, fitSpecs, counts, estTotal);
            }
            else
            {
                for (var i = 0; i < fitSpecs.Count; i++)
                    for (var c = 0; c < counts[i]; c++) seq.Add(fitSpecs[i]);
            }

            foreach (var sp in seq)
            {
                if (rowX > cursorX + 0.01f && rowX + sp.UnitW > zoneMaxX + 0.01f)
                {
                    DistributeOrAlignTempRow(placed, rowStart, placed.Count, cursorX, availZoneW, config.MarginAlignment, isHoneycomb);
                    rowY += rowMaxH + effVGap + labelExtraH;
                    rowIdx++;
                    rowMaxH = 0f;
                    var stagger = isHoneycomb && rowIdx % 2 == 1 ? ComputeGenericHoneycombStaggerX(sp, isPair, effHGap, effPairGap, availZoneW) : 0f;
                    rowX = cursorX + stagger;
                    if (rowX + sp.UnitW > zoneMaxX + 0.01f) rowX = cursorX;
                    rowStart = placed.Count;
                }
                if (rowY + sp.PrintedH + labelExtraH > maxY + 0.01f) break;
                placed.Add((sp, rowX, rowY));
                rowX += sp.UnitW + effHGap;
                rowMaxH = Math.Max(rowMaxH, sp.PrintedH);
            }
            DistributeOrAlignTempRow(placed, rowStart, placed.Count, cursorX, availZoneW, config.MarginAlignment, isHoneycomb);

            foreach (var p in placed)
                AddUnitItems(items, p.Spec.Asset, 0, p.X, p.Y, p.Spec.PrintedW, p.Spec.PrintedH, config, runningSerial++);
            cursorX = placed.Count > 0
                ? placed.Max(p => p.X + p.Spec.UnitW) + corridorGapX
                : zoneMaxX + corridorGapX;
        }

        if (items.Count == 0) return null;
        FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
        var finalPage = new LayoutPage(0, paperW, paperH, items);
        return new LayoutPlan(new[] { finalPage }, ComputeStats(new[] { finalPage }, usableW, usableH, 0));
    }

    private static List<PlacedEyeItem> BuildClusterRowGroupedItems(
        IReadOnlyList<List<UnitSpec>> clusters,
        LatticeGeometry rowLattice,
        int[] clusterRowSpans,
        float cellUw,
        float cellH,
        float effVGap,
        LayoutConfig config,
        bool isHoneycomb,
        float minX,
        float maxX,
        float minY,
        float maxY,
        float usableH,
        float labelExtraH,
        int pageIndex)
    {
        var totalRows = Math.Min(rowLattice.Rows, clusterRowSpans.Sum());
        var rowToCluster = new int[totalRows];
        var rowSpecs = new List<UnitSpec>[totalRows];

        var curR = 0;
        for (var ci = 0; ci < clusters.Count && curR < totalRows; ci++)
        {
            var cl = clusters[ci];
            var span = Math.Min(clusterRowSpans[ci], totalRows - curR);
            if (span <= 0) continue;

            var clHasCustomW = cl.Any(s => s.Asset.ClampedLayoutWeightDelta != 0);
            var canGiveWholeRowsPerStyle = !clHasCustomW && span >= cl.Count && (cl.Count == 1 || span % cl.Count == 0);

            if (canGiveWholeRowsPerStyle)
            {
                var styleRows = span / cl.Count;
                for (var si = 0; si < cl.Count && curR < totalRows; si++)
                {
                    var sp = cl[si];
                    for (var k = 0; k < styleRows && curR < totalRows; k++)
                    {
                        rowToCluster[curR] = ci;
                        var line = new List<UnitSpec>(rowLattice.Cols);
                        for (var c = 0; c < rowLattice.Cols; c++) line.Add(sp);
                        rowSpecs[curR] = line;
                        curR++;
                    }
                }
            }
            else
            {
                // Fill the color subgroup's dedicated rows contiguously: all copies of Style 1 immediately followed by Style 2
                var totalClusterSlots = span * rowLattice.Cols;
                var styleCounts = AllocateWeightedCounts(cl, totalClusterSlots);
                var flat = new List<UnitSpec>(totalClusterSlots);
                for (var si = 0; si < cl.Count; si++)
                {
                    for (var k = 0; k < styleCounts[si]; k++)
                        flat.Add(cl[si]);
                }
                var idx = 0;
                for (var rOff = 0; rOff < span && curR < totalRows; rOff++)
                {
                    rowToCluster[curR] = ci;
                    var line = new List<UnitSpec>(rowLattice.Cols);
                    for (var c = 0; c < rowLattice.Cols && idx < flat.Count; c++)
                        line.Add(flat[idx++]);
                    rowSpecs[curR] = line;
                    curR++;
                }
            }
        }

        // Compute Y coordinates: tight MinRowStepY within the SAME color subgroup,
        // and concentrate extra vertical breathing room between DIFFERENT color subgroups.
        var boundaries = 0;
        for (var r = 1; r < curR; r++)
            if (rowToCluster[r] != rowToCluster[r - 1]) boundaries++;
        var intraSteps = Math.Max(0, (curR - 1) - boundaries);

        var compactUsedH = curR > 0 ? (curR - 1) * rowLattice.MinRowStepY + rowLattice.RowSpanH : 0f;
        var slackY = Math.Max(0f, usableH - compactUsedH);
        var intraStepY = rowLattice.MinRowStepY;
        var interExtraY = 0f;

        if (boundaries > 0 && slackY > 0.25f)
        {
            if (config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS)
            {
                var maxReasonableAisle = Math.Max(6.5f, effVGap * 2.5f);
                interExtraY = Math.Min(maxReasonableAisle, slackY / boundaries);
                var leftover = Math.Max(0f, slackY - interExtraY * boundaries);
                if (leftover > 0.05f)
                {
                    if (intraSteps > 0)
                        intraStepY += leftover / intraSteps;
                    else
                        interExtraY += leftover / boundaries;
                }
            }
            else
            {
                var desiredAisle = Math.Max(2.5f, effVGap * 1.15f);
                interExtraY = Math.Min(desiredAisle, slackY / boundaries);
            }
        }
        else if (boundaries == 0 && intraSteps > 0 && config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS && slackY > 0.05f)
        {
            intraStepY += slackY / intraSteps;
        }

        var items = new List<PlacedEyeItem>();
        var serial = 1;
        var y = minY;
        for (var r = 0; r < curR; r++)
        {
            if (r > 0)
                y += rowToCluster[r] != rowToCluster[r - 1]
                    ? (rowLattice.MinRowStepY + interExtraY)
                    : intraStepY;

            var isOdd = isHoneycomb && r % 2 == 1;
            var x = isOdd ? rowLattice.OddStartX : rowLattice.EvenStartX;
            var line = rowSpecs[r];
            for (var c = 0; c < line.Count; c++)
            {
                var spec = line[c];
                var px = x + (cellUw - spec.UnitW) * 0.5f;
                var py = y + (cellH - spec.PrintedH) * 0.5f;
                AddUnitItems(items, spec.Asset, pageIndex, px, py, spec.PrintedW, spec.PrintedH, config, serial++);
                x += rowLattice.StepX;
            }
        }

        FinalizePageAlignment(items, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
        return items;
    }

    private static int[] AllocateWeightedCounts(IReadOnlyList<UnitSpec> specs, int totalSlots)
    {
        if (specs.Count == 0 || totalSlots <= 0)
            return new int[specs.Count];
        var allDefault = specs.All(s => s.Asset.ClampedLayoutWeightDelta == 0);
        var weights = specs.Select(s => s.Asset.EffectiveLayoutWeight).ToArray();
        return AllocateWeightedCountsForWeights(weights, totalSlots, allDefault);
    }

    private static int[] AllocateWeightedCountsForWeights(IReadOnlyList<double> weights, int totalSlots, bool allDefaultWeights)
    {
        var n = weights.Count;
        var counts = new int[n];
        if (n == 0 || totalSlots <= 0) return counts;

        if (allDefaultWeights)
        {
            if (totalSlots >= n)
            {
                var baseC = totalSlots / n;
                var rem = totalSlots % n;
                for (var i = 0; i < n; i++)
                    counts[i] = baseC + (i < rem ? 1 : 0);
            }
            else
            {
                for (var i = 0; i < totalSlots; i++)
                    counts[i] = 1;
            }
            return counts;
        }

        if (totalSlots <= n)
        {
            foreach (var idx in Enumerable.Range(0, n)
                         .OrderByDescending(i => Math.Max(0.05, weights[i]))
                         .ThenBy(i => i)
                         .Take(totalSlots))
            {
                counts[idx] = 1;
            }
            return counts;
        }

        var safeW = weights.Select(w => Math.Max(0.05, w)).ToArray();
        var sumW = safeW.Sum();
        var exact = new double[n];
        for (var i = 0; i < n; i++)
        {
            exact[i] = totalSlots * (safeW[i] / sumW);
            counts[i] = Math.Max(1, (int)Math.Floor(exact[i]));
        }

        var diff = totalSlots - counts.Sum();
        if (diff > 0)
        {
            var order = Enumerable.Range(0, n)
                .OrderByDescending(i => exact[i] - counts[i])
                .ThenByDescending(i => safeW[i])
                .ThenBy(i => i)
                .ToArray();
            var idx = 0;
            while (diff > 0)
            {
                counts[order[idx % n]]++;
                idx++;
                diff--;
            }
        }
        else if (diff < 0)
        {
            var reduce = -diff;
            while (reduce > 0)
            {
                var bestIdx = -1;
                var minSlack = double.MaxValue;
                var minW = double.MaxValue;
                for (var i = n - 1; i >= 0; i--)
                {
                    if (counts[i] <= 1) continue;
                    var slack = exact[i] - counts[i];
                    if (slack < minSlack - 1e-9 || (Math.Abs(slack - minSlack) <= 1e-9 && safeW[i] < minW - 1e-9))
                    {
                        minSlack = slack;
                        minW = safeW[i];
                        bestIdx = i;
                    }
                }
                if (bestIdx < 0) break;
                counts[bestIdx]--;
                reduce--;
            }
        }

        return counts;
    }

    private static bool AllocationPreservesWeightContrast(IReadOnlyList<UnitSpec> specs, int[] counts)
    {
        if (specs.Count <= 1 || counts.Length != specs.Count) return true;
        var weights = specs.Select(s => s.Asset.EffectiveLayoutWeight).ToArray();
        var minW = weights.Min();
        var maxW = weights.Max();
        if (maxW - minW <= 1e-6) return true;

        var maxGroupMinCount = int.MaxValue;
        var minGroupMaxCount = 0;
        for (var i = 0; i < specs.Count; i++)
        {
            if (weights[i] >= maxW - 1e-6)
                maxGroupMinCount = Math.Min(maxGroupMinCount, counts[i]);
            if (weights[i] <= minW + 1e-6)
                minGroupMaxCount = Math.Max(minGroupMaxCount, counts[i]);
        }

        return maxGroupMinCount > minGroupMaxCount;
    }

    private static void AppendWeightedInterleavedSpecs(
        List<UnitSpec> target,
        IReadOnlyList<UnitSpec> specs,
        int[] counts,
        int totalSlots)
    {
        var n = specs.Count;
        var emitted = new int[n];
        for (var s = 0; s < totalSlots; s++)
        {
            var bestIdx = -1;
            var bestDeficit = double.NegativeInfinity;
            var progress = (s + 1.0) / totalSlots;
            for (var i = 0; i < n; i++)
            {
                if (emitted[i] >= counts[i]) continue;
                var deficit = counts[i] * progress - emitted[i];
                if (deficit > bestDeficit + 1e-9)
                {
                    bestDeficit = deficit;
                    bestIdx = i;
                }
            }
            if (bestIdx < 0) break;
            target.Add(specs[bestIdx]);
            emitted[bestIdx]++;
        }
    }

    private LayoutPlan LayoutMixedBatch(
        IReadOnlyList<EyeAsset> assets, LayoutConfig config, float scale,
        float minX, float minY, float maxX, float maxY,
        float paperW, float paperH, float labelExtraH, float usableW, float usableH)
    {
        var isPair = config.UnitMode == LayoutUnitMode.PAIR;
        var isHoneycomb = config.ArrangementMode == ArrangementMode.HONEYCOMB;
        var effHGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var effVGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);

        // Multi-group LEFT_RIGHT ("左右分排") in MIXED_BATCH: give each distinct group its own vertical zone
        if (config.GroupSplitDirection == GroupSplitDirection.LEFT_RIGHT)
        {
            var groupedAssets = assets
                .Where(a => Math.Max(0, a.DesiredCount) > 0)
                .GroupBy(DesignGroupKey, StringComparer.Ordinal)
                .Select(g => g.ToList())
                .ToList();
            if (groupedAssets.Count >= 2)
            {
                var desiredCorridorX = Math.Max(6.0f, effHGap * 2.5f);
                var minWidths = groupedAssets.Select(g =>
                {
                    var maxPw = g.Max(a => ComputePrintedFootprint(a, config, scale).OuterW);
                    return isPair ? maxPw * 2f + effPairGap : maxPw;
                }).ToArray();
                var minSumW = minWidths.Sum();
                if (minSumW <= usableW + 0.01f)
                {
                    var gCnt = groupedAssets.Count;
                    var corridorX = Math.Min(desiredCorridorX, Math.Max(0f, usableW - minSumW) / (gCnt - 1));
                    var slackW = Math.Max(0f, usableW - minSumW - corridorX * (gCnt - 1));
                    var weights = groupedAssets.Select((g, i) =>
                    {
                        var groupMult = Math.Max(0.1, g.Average(a => a.EffectiveGroupLayoutWeight));
                        return Math.Max(1.0, g.Sum(a => (double)Math.Max(1, a.DesiredCount))) * groupMult * Math.Sqrt(Math.Max(4.0, minWidths[i]));
                    }).ToArray();
                    var sumW = weights.Sum();
                    var subCfg = config with { GroupSplitDirection = GroupSplitDirection.TOP_BOTTOM, AutoMultiPage = false };
                    var combinedItems = new List<PlacedEyeItem>();
                    var totalOverflow = 0;
                    var cx = minX;

                    for (var gi = 0; gi < gCnt; gi++)
                    {
                        var remMinW = 0f;
                        for (var k = gi + 1; k < gCnt; k++) remMinW += minWidths[k] + corridorX;
                        var maxW = Math.Max(minWidths[gi], (minX + usableW - cx) - remMinW);
                        var targetW = minWidths[gi] + (float)(slackW * (weights[gi] / sumW));
                        var zoneW = gi == gCnt - 1
                            ? Math.Max(minWidths[gi], minX + usableW - cx)
                            : Math.Min(Math.Max(minWidths[gi], targetW), maxW);
                        var zoneMaxX = Math.Min(maxX, cx + zoneW);
                        var subPlan = LayoutMixedBatch(
                            groupedAssets[gi], subCfg, scale, cx, minY, zoneMaxX, maxY,
                            paperW, paperH, labelExtraH, zoneW, usableH);
                        var subItems = subPlan.EffectivePages[0].Items;
                        AppendReindexedZoneItems(combinedItems, subItems, gi);
                        totalOverflow += subPlan.EffectiveStatistics.OverflowCount;
                        cx = subItems.Count > 0
                            ? subItems.Max(it => it.CenterXMm + it.PrintedWidthMm * 0.5f) + corridorX
                            : zoneMaxX + corridorX;
                    }

                    if (combinedItems.Count > 0)
                    {
                        FinalizePageAlignment(combinedItems, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                        var page = new LayoutPage(0, paperW, paperH, combinedItems);
                        return new LayoutPlan(new[] { page }, ComputeStats(new[] { page }, usableW, usableH, totalOverflow));
                    }
                }
            }
        }

        var perAsset = new List<List<UnitSpec>>();
        foreach (var asset in assets)
        {
            var count = Math.Max(0, asset.DesiredCount);
            if (count == 0) continue;
            var (pw, ph, stemW, stemH, baseD) = ComputePrintedFootprint(asset, config, scale);
            var uw = isPair ? pw * 2f + effPairGap : pw;
            var tag = string.IsNullOrWhiteSpace(asset.Code) ? asset.Name : asset.Code;
            var list = new List<UnitSpec>(count);
            for (var i = 1; i <= count; i++)
                list.Add(new UnitSpec(asset, pw, ph, uw, ph, $"{tag} #{i}", stemW, stemH, baseD));
            perAsset.Add(list);
        }

        var isGroupedMixed = config.MultiColorOrderMode != MultiColorOrderMode.INTERLEAVED;
        var mixedRowGroups = new List<List<UnitSpec>>();
        var hasMultiFamilyMixed = false;
        if (isGroupedMixed)
        {
            var famToGroup = new Dictionary<string, List<UnitSpec>>(StringComparer.Ordinal);
            foreach (var list in perAsset)
            {
                if (list.Count == 0) continue;
                var a0 = list[0].Asset;
                var fid = a0.ColorFamilyId;
                if (!string.IsNullOrWhiteSpace(fid))
                {
                    // Scope by nominal diameter so 9mm and 10mm imports never merge together in MIXED_BATCH
                    var scopedKey = $"{fid}@{MathF.Round(a0.NominalDiameterMm, 1):F1}";
                    if (!famToGroup.TryGetValue(scopedKey, out var merged))
                    {
                        merged = new List<UnitSpec>();
                        famToGroup[scopedKey] = merged;
                        mixedRowGroups.Add(merged);
                    }
                    else
                    {
                        hasMultiFamilyMixed = true;
                    }
                    merged.AddRange(list);
                }
                else
                {
                    mixedRowGroups.Add(new List<UnitSpec>(list));
                }
            }
        }

        var orderedQueue = new List<UnitSpec>();
        if (config.MultiColorOrderMode == MultiColorOrderMode.INTERLEAVED && perAsset.Count > 1)
        {
            var maxCount = perAsset.Max(l => l.Count);
            for (var c = 0; c < maxCount; c++)
            {
                foreach (var list in perAsset)
                    if (c < list.Count) orderedQueue.Add(list[c]);
            }
        }
        else if (hasMultiFamilyMixed)
        {
            foreach (var grp in mixedRowGroups)
                orderedQueue.AddRange(grp);
        }
        else
        {
            foreach (var list in perAsset)
                orderedQueue.AddRange(list);
        }

        if (orderedQueue.Count == 0)
            return new LayoutPlan(new[] { new LayoutPage(0, paperW, paperH, Array.Empty<PlacedEyeItem>()) }, new LayoutStatistics());

        var fitSpecs = orderedQueue.Where(u => u.UnitW <= usableW + 0.01f && u.UnitH + labelExtraH <= usableH + 0.01f).ToList();
        var overflowCount = orderedQueue.Count - fitSpecs.Count;

        if (fitSpecs.Count > 0 && IsCompatibleCellGroup(fitSpecs))
        {
            var cellW = fitSpecs.Max(u => u.PrintedW);
            var cellH = fitSpecs.Max(u => u.PrintedH);
            var cellUw = isPair ? cellW * 2f + effPairGap : cellW;
            var requireUniformMixedRows = isGroupedMixed &&
                                          (hasMultiFamilyMixed
                                              ? mixedRowGroups.Count > 1
                                              : perAsset.Count > 1 && perAsset.Any(l => l.Count > 1));
            var lattice = SolveLattice(cellW, cellH, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: true, requireUniformRowCols: requireUniformMixedRows);
            if (lattice != null && lattice.Slots.Count > 0)
            {
                // In MIXED_BATCH + GROUPED_BLOCKS, keep each color (or bound color subgroup) aligned on whole/fresh rows when it fits cleanly on 1 page
                if (requireUniformMixedRows && !lattice.IsColumnStagger && lattice.Cols >= 2)
                {
                    var sourceGroups = hasMultiFamilyMixed ? mixedRowGroups : perAsset;
                    var rowGroups = sourceGroups
                        .Select(l => l.Where(u => u.UnitW <= usableW + 0.01f && u.UnitH + labelExtraH <= usableH + 0.01f).ToList())
                        .Where(l => l.Count > 0)
                        .ToList();
                    var totalNeededRows = rowGroups.Sum(g => (g.Count + lattice.Cols - 1) / lattice.Cols);
                    var rowLat = lattice.IsColumnStagger
                        ? (SolveLattice(cellW, cellH, isPair, config, labelExtraH, minX, minY, usableW, usableH, allowColumnStagger: false, requireUniformRowCols: true) ?? lattice)
                        : lattice;

                    if (!rowLat.IsColumnStagger && rowLat.Rows >= totalNeededRows)
                    {
                        var pageItems = new List<PlacedEyeItem>();
                        var curRow = 0;
                        var serial = 1;
                        var rowStepUse = totalNeededRows < rowLat.Rows && config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS
                            ? rowLat.MinRowStepY
                            : rowLat.RowStepY;

                        var boundaries = Math.Max(0, rowGroups.Count - 1);
                        var interGroupExtraY = 0f;
                        if (hasMultiFamilyMixed && boundaries > 0)
                        {
                            var baseH = totalNeededRows > 0 ? (totalNeededRows - 1) * rowLat.MinRowStepY + rowLat.RowSpanH : 0f;
                            var availSlack = Math.Max(0f, usableH - baseH);
                            if (availSlack > 0.5f)
                            {
                                rowStepUse = rowLat.MinRowStepY;
                                interGroupExtraY = Math.Min(Math.Max(2.0f, effVGap * 0.85f), availSlack / boundaries);
                            }
                        }

                        var yCursor = minY;
                        for (var gIdx = 0; gIdx < rowGroups.Count; gIdx++)
                        {
                            if (gIdx > 0) yCursor += interGroupExtraY;
                            var grp = rowGroups[gIdx];
                            var idxInGrp = 0;
                            while (idxInGrp < grp.Count && curRow < rowLat.Rows)
                            {
                                var takeCols = Math.Min(rowLat.Cols, grp.Count - idxInGrp);
                                var isOdd = isHoneycomb && curRow % 2 == 1;
                                var baseX = isOdd ? rowLat.OddStartX : rowLat.EvenStartX;
                                var colOffset = takeCols < rowLat.Cols && config.MarginAlignment != MarginAlignmentMode.ANCHOR_TOP_LEFT
                                    ? (rowLat.Cols - takeCols) * 0.5f
                                    : 0f;
                                for (var c = 0; c < takeCols; c++)
                                {
                                    var u = grp[idxInGrp++];
                                    var x = baseX + (colOffset + c) * rowLat.StepX;
                                    var px = x + (cellUw - u.UnitW) * 0.5f;
                                    var py = yCursor + (cellH - u.PrintedH) * 0.5f;
                                    AddUnitItems(pageItems, u.Asset, 0, px, py, u.PrintedW, u.PrintedH, config, serial++);
                                }
                                curRow++;
                                yCursor += rowStepUse;
                            }
                        }

                        FinalizePageAlignment(pageItems, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                        var singlePageList = new List<LayoutPage> { new(0, paperW, paperH, pageItems) };
                        return new LayoutPlan(singlePageList, ComputeStats(singlePageList, usableW, usableH, overflowCount));
                    }
                }

                var pages = new List<LayoutPage>();
                var idx = 0;
                var pIdx = 0;
                while (idx < fitSpecs.Count)
                {
                    if (!config.AutoMultiPage && pIdx > 0)
                    {
                        overflowCount += fitSpecs.Count - idx;
                        break;
                    }
                    var pageItems = new List<PlacedEyeItem>();
                    var take = Math.Min(lattice.Slots.Count, fitSpecs.Count - idx);

                    // Keep compact MinRowStepY vertically whenever MIXED_BATCH rows don't fill page capacity
                    // so dragging VerticalGapMm directly adjusts row spacing instead of stretching to usableH.
                    IReadOnlyList<LatticeSlot> slotsToUse = lattice.Slots;
                    if (config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS &&
                        take < lattice.Slots.Count &&
                        lattice.Rows > 1 &&
                        !lattice.IsColumnStagger)
                    {
                        var lastTakenY = lattice.Slots[take - 1].Y;
                        var usedApproxRows = 1 + (int)MathF.Round((lastTakenY - minY) / Math.Max(0.1f, lattice.RowStepY));
                        if (usedApproxRows < lattice.Rows)
                        {
                            slotsToUse = BuildCompactYFromLattice(lattice, minY);
                        }
                    }

                    for (var s = 0; s < take; s++)
                    {
                        var u = fitSpecs[idx++];
                        var slot = slotsToUse[s];
                        var px = slot.X + (cellUw - u.UnitW) * 0.5f;
                        var py = slot.Y + (cellH - u.PrintedH) * 0.5f;
                        AddUnitItems(pageItems, u.Asset, pIdx, px, py, u.PrintedW, u.PrintedH, config, idx);
                    }
                    FinalizePageAlignment(pageItems, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);
                    pages.Add(new LayoutPage(pIdx, paperW, paperH, pageItems));
                    pIdx++;
                }
                return new LayoutPlan(pages, ComputeStats(pages, usableW, usableH, overflowCount));
            }
        }

        // Heterogeneous heights/diameters flow packing
        var pagesItems = new List<List<PlacedEyeItem>> { new() };
        var pageIndex = 0;
        var rowIndex = 0;
        var cursorY = minY;
        var cursorX = minX;
        var rowMaxH = 0f;
        var rowStartIdx = 0;
        var rowUnits = new List<UnitSpec>();
        UnitSpec? lastUnit = null;

        for (var idx = 0; idx < orderedQueue.Count; idx++)
        {
            var unit = orderedQueue[idx];
            if (unit.UnitW > usableW + 0.01f || unit.UnitH + labelExtraH > usableH + 0.01f)
                continue;

            if (cursorX + unit.UnitW > maxX + 0.01f)
            {
                if (!isHoneycomb)
                {
                    if (config.MarginAlignment == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS)
                        DistributePlacedRowHorizontally(pagesItems[pageIndex], rowStartIdx, pagesItems[pageIndex].Count, minX, usableW, isPair);
                    else if (config.MarginAlignment == MarginAlignmentMode.CENTER_COMPACT)
                        CenterRangeHorizontally(pagesItems[pageIndex], rowStartIdx, pagesItems[pageIndex].Count, minX, usableW);
                }

                var compatRow = rowUnits.Count > 0 &&
                                MathF.Abs(rowUnits.Max(u => u.PrintedH) - unit.PrintedH) <= Math.Max(1.8f, unit.PrintedH * 0.16f) &&
                                MathF.Abs(rowUnits.Max(u => u.PrintedW) - unit.PrintedW) <= Math.Max(1.8f, unit.PrintedW * 0.16f);

                float staggerX = 0f;
                float rowAdvance = rowMaxH + effVGap + labelExtraH;
                if (isHoneycomb && compatRow && lastUnit != null)
                {
                    var cw = Math.Max(rowUnits.Max(u => u.PrintedW), unit.PrintedW);
                    var ch = Math.Max(rowUnits.Max(u => u.PrintedH), unit.PrintedH);
                    var opt = SolveRowStaggerParams(cw, ch, isPair, config, labelExtraH, usableW, usableH, fixedCols: null);
                    var nextOdd = (rowIndex + 1) % 2 == 1;
                    staggerX = nextOdd ? opt.StaggerX : 0f;
                    rowAdvance = opt.RowStepY;
                }

                cursorY += rowAdvance;
                rowIndex++;
                rowMaxH = 0f;
                rowUnits.Clear();
                lastUnit = null;

                if (cursorY + unit.UnitH + labelExtraH > maxY + 0.01f)
                {
                    if (!config.AutoMultiPage)
                    {
                        overflowCount += orderedQueue.Count - idx;
                        rowStartIdx = pagesItems[pageIndex].Count;
                        break;
                    }
                    pageIndex++;
                    pagesItems.Add(new List<PlacedEyeItem>());
                    cursorY = minY;
                    rowIndex = 0;
                    staggerX = 0f;
                }

                rowStartIdx = pagesItems[pageIndex].Count;
                cursorX = minX + staggerX;
                if (cursorX + unit.UnitW > maxX + 0.01f) cursorX = minX;
            }

            if (cursorY + unit.UnitH + labelExtraH > maxY + 0.01f)
            {
                if (!isHoneycomb && config.MarginAlignment == MarginAlignmentMode.CENTER_COMPACT)
                    CenterRangeHorizontally(pagesItems[pageIndex], rowStartIdx, pagesItems[pageIndex].Count, minX, usableW);
                if (!config.AutoMultiPage)
                {
                    overflowCount += orderedQueue.Count - idx;
                    rowStartIdx = pagesItems[pageIndex].Count;
                    break;
                }
                pageIndex++;
                pagesItems.Add(new List<PlacedEyeItem>());
                cursorY = minY;
                cursorX = minX;
                rowIndex = 0;
                rowMaxH = 0f;
                rowStartIdx = 0;
                rowUnits.Clear();
            }

            AddUnitItems(pagesItems[pageIndex], unit.Asset, pageIndex, cursorX, cursorY, unit.PrintedW, unit.PrintedH, config, idx + 1);
            cursorX += unit.UnitW + effHGap;
            rowMaxH = Math.Max(rowMaxH, unit.UnitH);
            rowUnits.Add(unit);
            lastUnit = unit;
        }

        if (pagesItems.Count > pageIndex && !isHoneycomb && config.MarginAlignment == MarginAlignmentMode.CENTER_COMPACT)
            CenterRangeHorizontally(pagesItems[pageIndex], rowStartIdx, pagesItems[pageIndex].Count, minX, usableW);

        foreach (var pageItems in pagesItems)
            FinalizePageAlignment(pageItems, minX, maxX, minY, maxY, labelExtraH, config.MarginAlignment);

        var finalPages = pagesItems.Select((list, i) => new LayoutPage(i, paperW, paperH, list)).ToList();
        return new LayoutPlan(finalPages, ComputeStats(finalPages, usableW, usableH, overflowCount));
    }

    private static List<LatticeSlot> BuildCompactYFromLattice(LatticeGeometry lat, float minY)
    {
        var slots = new List<LatticeSlot>(lat.Slots.Count);
        for (var r = 0; r < lat.Rows; r++)
        {
            var y = minY + r * lat.MinRowStepY;
            var isOdd = lat.StaggerX > 0f && r % 2 == 1;
            var rCols = isOdd ? lat.OddCols : lat.Cols;
            var x = isOdd ? lat.OddStartX : lat.EvenStartX;
            for (var c = 0; c < rCols; c++)
            {
                slots.Add(new LatticeSlot(x, y));
                x += lat.StepX;
            }
        }
        return slots;
    }

    private static float ComputeGenericHoneycombStaggerX(UnitSpec spec, bool isPair, float effHGap, float effPairGap, float usableW)
    {
        if (!isPair)
            return Math.Min((spec.UnitW + effHGap) * 0.5f, Math.Max(0f, usableW - spec.UnitW));
        var p = spec.PrintedW + effPairGap;
        return Math.Min(p * 0.5f, Math.Max(0f, usableW - spec.UnitW));
    }

    private readonly record struct RowStaggerSolution(
        int Cols,
        int OddCols,
        int Rows,
        int TotalUnits,
        float StepX,
        float RowStepY,
        float MinRowStepY,
        float StaggerX,
        float EvenStartOffsetX,
        float OddStartOffsetX,
        float EvenSpanW,
        float RowSpanH
    );

    private static LatticeGeometry? SolveLattice(
        float pw, float ph, bool isPair, LayoutConfig config, float labelExtraH,
        float minX, float minY, float usableW, float usableH,
        bool allowColumnStagger, int? fixedCols = null, bool requireUniformRowCols = false)
    {
        var effHGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var effVGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var unitW = isPair ? pw * 2f + effPairGap : pw;
        var rowSpanH = ph + labelExtraH;
        if (unitW > usableW + 0.01f || rowSpanH > usableH + 0.01f)
            return null;

        var align = config.MarginAlignment;

        if (config.ArrangementMode != ArrangementMode.HONEYCOMB)
        {
            var minStepX = unitW + effHGap;
            var cols = fixedCols ?? Math.Max(1, (int)((usableW + effHGap + 0.01f) / minStepX));
            var minRowStepY = ph + effVGap + labelExtraH;
            var rows = 1 + Math.Max(0, (int)((usableH - rowSpanH + 0.005f) / minRowStepY));

            var stepX = align == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS && cols >= 2
                ? Math.Max(minStepX, (usableW - unitW) / (cols - 1))
                : minStepX;
            var rowStepY = align == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS && rows >= 2
                ? Math.Max(minRowStepY, (usableH - rowSpanH) / (rows - 1))
                : minRowStepY;

            var evenSpanW = (cols - 1) * stepX + unitW;
            var startX = align switch
            {
                MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minX,
                _ => minX + Math.Max(0f, (usableW - evenSpanW) * 0.5f)
            };

            var slots = new List<LatticeSlot>(rows * cols);
            for (var r = 0; r < rows; r++)
            {
                var y = minY + r * rowStepY;
                for (var c = 0; c < cols; c++)
                    slots.Add(new LatticeSlot(startX + c * stepX, y));
            }
            return new LatticeGeometry(slots, cols, cols, rows, stepX, rowStepY, minRowStepY, 0f, startX, startX, evenSpanW, rowSpanH, IsColumnStagger: false);
        }

        // High-Density Honeycomb Solver
        var rowBest = SolveRowStaggerParams(pw, ph, isPair, config, labelExtraH, usableW, usableH, fixedCols, requireUniformRowCols);
        rowBest = ApplyRowMarginAlignment(rowBest, pw, ph, isPair, config, labelExtraH, usableW, usableH);
        var bestRowSlots = BuildRowStaggerSlots(rowBest, minX, minY, usableH);

        if (allowColumnStagger && !fixedCols.HasValue)
        {
            var colBest = TrySolveColumnStaggerLattice(pw, ph, isPair, config, labelExtraH, minX, minY, usableW, usableH);
            if (colBest != null &&
                (!requireUniformRowCols || (colBest.Cols % 2 == 0 && colBest.Slots.Count % Math.Max(1, colBest.Cols / 2) == 0)) &&
                colBest.Slots.Count > bestRowSlots.Count)
                return colBest;
        }

        return new LatticeGeometry(
            bestRowSlots,
            rowBest.Cols,
            rowBest.OddCols,
            rowBest.Rows,
            rowBest.StepX,
            rowBest.RowStepY,
            rowBest.MinRowStepY,
            rowBest.StaggerX,
            minX + rowBest.EvenStartOffsetX,
            minX + rowBest.OddStartOffsetX,
            rowBest.EvenSpanW,
            rowBest.RowSpanH,
            IsColumnStagger: false);
    }

    private static RowStaggerSolution ApplyRowMarginAlignment(
        RowStaggerSolution sol,
        float pw, float ph, bool isPair, LayoutConfig config, float labelExtraH,
        float usableW, float usableH)
    {
        if (config.MarginAlignment == MarginAlignmentMode.ANCHOR_TOP_LEFT)
        {
            return sol with
            {
                EvenStartOffsetX = 0f,
                OddStartOffsetX = sol.StaggerX
            };
        }

        if (config.MarginAlignment != MarginAlignmentMode.DISTRIBUTE_TO_MARGINS)
            return sol;

        var effHGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var effVGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var unitW = isPair ? pw * 2f + effPairGap : pw;
        var cols = sol.Cols;
        var oddCols = sol.OddCols;
        var rows = sol.Rows;

        var stepX = sol.StepX;
        var staggerX = sol.StaggerX;
        var minRowStepY = sol.MinRowStepY;

        if (cols >= 2)
        {
            var maxAvailRowStepY = rows >= 2 ? (usableH - sol.RowSpanH) / (rows - 1) : usableH;
            var hasOddInBlock = rows >= 2 && oddCols > 0;

            if (hasOddInBlock && oddCols == cols)
            {
                if (!isPair)
                {
                    var candStepX = (usableW - unitW) / (cols - 0.5f);
                    var candStaggerX = candStepX * 0.5f;
                    var candMinDy = ComputeSafeStaggerRowStepY(pw, ph, effHGap, effVGap, labelExtraH, candStaggerX);
                    if (candStepX >= sol.StepX - 0.005f && candMinDy <= maxAvailRowStepY + 0.005f)
                    {
                        stepX = candStepX;
                        staggerX = candStaggerX;
                        minRowStepY = candMinDy;
                    }
                }
                else
                {
                    var pGap = pw + effPairGap;
                    var bestExpandedDx = -1f;
                    var bestExpandedStepX = stepX;
                    var bestExpandedStagger = staggerX;
                    var bestExpandedMinDy = minRowStepY;

                    var maxAllowedStagger = Math.Max(0f, usableW - ((cols - 1) * sol.StepX + unitW));
                    var candStaggers = new List<float> { sol.StaggerX, pGap * 0.5f, sol.StepX * 0.25f, maxAllowedStagger };
                    for (var k = 1; k <= 16; k++)
                        candStaggers.Add(maxAllowedStagger * (k / 16f));

                    foreach (var sCand in candStaggers)
                    {
                        if (sCand < 0f || sCand > maxAllowedStagger + 0.002f) continue;
                        var st = Math.Clamp(sCand, 0f, maxAllowedStagger);
                        var sx = (usableW - unitW - st) / (cols - 1);
                        if (sx < sol.StepX - 0.005f) continue;
                        var dx = ComputeFinitePairDxMin(cols, cols, sx, st, pGap);
                        var mdy = ComputeSafeStaggerRowStepY(pw, ph, effHGap, effVGap, labelExtraH, dx);
                        if (mdy <= maxAvailRowStepY + 0.005f && dx > bestExpandedDx)
                        {
                            bestExpandedDx = dx;
                            bestExpandedStepX = sx;
                            bestExpandedStagger = st;
                            bestExpandedMinDy = mdy;
                        }
                    }

                    if (bestExpandedDx >= 0f)
                    {
                        stepX = bestExpandedStepX;
                        staggerX = bestExpandedStagger;
                        minRowStepY = bestExpandedMinDy;
                    }
                }
            }
            else
            {
                // Even row is full-width outer envelope ([0, usableW])
                var candStepX = (usableW - unitW) / (cols - 1);
                if (!hasOddInBlock)
                {
                    stepX = Math.Max(sol.StepX, candStepX);
                }
                else if (!isPair)
                {
                    var candStaggerX = candStepX * 0.5f;
                    var candMinDy = ComputeSafeStaggerRowStepY(pw, ph, effHGap, effVGap, labelExtraH, candStaggerX);
                    if (candStepX >= sol.StepX - 0.005f && candMinDy <= maxAvailRowStepY + 0.005f)
                    {
                        stepX = candStepX;
                        staggerX = candStaggerX;
                        minRowStepY = candMinDy;
                    }
                }
                else
                {
                    var pGap = pw + effPairGap;
                    var oddMaxStagger = Math.Max(0f, usableW - ((oddCols - 1) * candStepX + unitW));
                    var candStaggers = new List<float> { sol.StaggerX, pGap * 0.5f, candStepX * 0.5f, candStepX * 0.25f };
                    for (var k = 1; k <= 16; k++)
                        candStaggers.Add(oddMaxStagger * (k / 16f));

                    var bestDx = -1f;
                    var bestStagger = staggerX;
                    var bestMinDy = minRowStepY;
                    foreach (var sCand in candStaggers)
                    {
                        if (sCand < 0f || sCand > oddMaxStagger + 0.002f) continue;
                        var st = Math.Clamp(sCand, 0f, oddMaxStagger);
                        var dx = ComputeFinitePairDxMin(cols, oddCols, candStepX, st, pGap);
                        var mdy = ComputeSafeStaggerRowStepY(pw, ph, effHGap, effVGap, labelExtraH, dx);
                        if (mdy <= maxAvailRowStepY + 0.005f && dx > bestDx)
                        {
                            bestDx = dx;
                            bestStagger = st;
                            bestMinDy = mdy;
                        }
                    }
                    if (bestDx >= 0f && candStepX >= sol.StepX - 0.005f)
                    {
                        stepX = candStepX;
                        staggerX = bestStagger;
                        minRowStepY = bestMinDy;
                    }
                }
            }
        }

        var rowStepY = rows >= 2
            ? Math.Max(minRowStepY, (usableH - sol.RowSpanH) / (rows - 1))
            : sol.RowStepY;

        var evenSpanW = (cols - 1) * stepX + unitW;
        var oddSpanW = Math.Max(0, oddCols - 1) * stepX + unitW;
        var totalW = (rows >= 2 && oddCols == cols)
            ? Math.Max(evenSpanW, staggerX + oddSpanW)
            : evenSpanW;
        var evenStartOff = cols >= 2 ? 0f : Math.Max(0f, (usableW - totalW) * 0.5f);
        var oddStartOff = evenStartOff + staggerX;

        return new RowStaggerSolution(
            cols, oddCols, rows, sol.TotalUnits, stepX, rowStepY, minRowStepY,
            staggerX, evenStartOff, oddStartOff, evenSpanW, sol.RowSpanH);
    }

    private static List<LatticeSlot> BuildRowStaggerSlots(RowStaggerSolution sol, float minX, float minY, float usableH)
    {
        var slots = new List<LatticeSlot>(sol.TotalUnits);
        var evenX0 = minX + sol.EvenStartOffsetX;
        var oddX0 = minX + sol.OddStartOffsetX;
        for (var r = 0; r < sol.Rows; r++)
        {
            var y = minY + r * sol.RowStepY;
            if (y + sol.RowSpanH > minY + usableH + 0.01f) break;
            var isOdd = r % 2 == 1;
            var rCols = isOdd ? sol.OddCols : sol.Cols;
            var x = isOdd ? oddX0 : evenX0;
            for (var c = 0; c < rCols; c++)
            {
                slots.Add(new LatticeSlot(x, y));
                x += sol.StepX;
            }
        }
        return slots;
    }

    private static float ComputeFinitePairDxMin(int cols, int oddCols, float stepX, float staggerX, float pGap)
    {
        var dxMin = float.MaxValue;
        for (var ce = 0; ce < cols; ce++)
        {
            var ex0 = ce * stepX;
            var ex1 = ex0 + pGap;
            for (var co = 0; co < oddCols; co++)
            {
                var ox0 = staggerX + co * stepX;
                var ox1 = ox0 + pGap;
                dxMin = Math.Min(dxMin, MathF.Abs(ex0 - ox0));
                dxMin = Math.Min(dxMin, MathF.Abs(ex0 - ox1));
                dxMin = Math.Min(dxMin, MathF.Abs(ex1 - ox0));
                dxMin = Math.Min(dxMin, MathF.Abs(ex1 - ox1));
            }
        }
        return dxMin;
    }

    private static RowStaggerSolution SolveRowStaggerParams(
        float pw, float ph, bool isPair, LayoutConfig config, float labelExtraH,
        float usableW, float usableH, int? fixedCols, bool requireUniformRowCols = false)
    {
        var hGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var vGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var unitW = isPair ? pw * 2f + effPairGap : pw;
        var stepX = unitW + hGap;
        var cols = fixedCols ?? Math.Max(1, (int)((usableW + hGap + 0.01f) / stepX));
        var evenSpanW = (cols - 1) * stepX + unitW;
        var rowSpanH = ph + labelExtraH;

        var candidateStaggers = new List<float>();
        var maxSlackW = Math.Max(0f, usableW - evenSpanW);
        if (!isPair)
        {
            candidateStaggers.Add(stepX * 0.5f);
            if (requireUniformRowCols)
            {
                candidateStaggers.Add(0f);
                if (maxSlackW > 0.05f && maxSlackW < stepX)
                    candidateStaggers.Add(maxSlackW);
            }
            else if (maxSlackW >= stepX * 0.25f && evenSpanW + stepX * 0.5f > usableW + 0.005f)
            {
                candidateStaggers.Add(maxSlackW);
            }
        }
        else
        {
            if (requireUniformRowCols)
            {
                candidateStaggers.Add(0f);
                if (maxSlackW > 0.05f && maxSlackW < stepX)
                    candidateStaggers.Add(maxSlackW);
            }
            var p = pw + effPairGap;
            float[] seeds =
            [
                p * 0.5f,
                MathF.Abs(stepX - p) * 0.5f,
                (stepX + p) * 0.5f,
                stepX * 0.25f,
                stepX * 0.5f,
                maxSlackW
            ];
            foreach (var s in seeds)
            {
                var wrapped = s >= stepX ? s % stepX : s;
                if (wrapped >= 0f) candidateStaggers.Add(wrapped);
            }
            const int sweepSteps = 32;
            for (var k = 1; k <= sweepSteps; k++)
                candidateStaggers.Add(stepX * (k / (float)(sweepSteps + 1)) * 0.72f);
        }

        RowStaggerSolution? best = null;
        var pGap = isPair ? pw + effPairGap : 0f;

        foreach (var rawStagger in candidateStaggers.OrderBy(x => x))
        {
            if (rawStagger < 0f || rawStagger >= stepX) continue;

            var oddCandidates = requireUniformRowCols
                ? (evenSpanW + rawStagger <= usableW + 0.005f ? new[] { cols } : Array.Empty<int>())
                : (evenSpanW + rawStagger <= usableW + 0.005f
                    ? (cols >= 2 ? new[] { cols, cols - 1 } : new[] { cols })
                    : (cols >= 2 ? new[] { cols - 1 } : new[] { cols }));

            foreach (var oddCols in oddCandidates)
            {
                var oddSpanW = (oddCols - 1) * stepX + unitW;
                if (rawStagger + oddSpanW > usableW + 0.005f)
                {
                    if (oddCols == 1 && rawStagger == 0f) { }
                    else continue;
                }

                float dxMin;
                if (isPair)
                {
                    dxMin = ComputeFinitePairDxMin(cols, oddCols, stepX, rawStagger, pGap);
                }
                else
                {
                    dxMin = float.MaxValue;
                    for (var ce = 0; ce < cols; ce++)
                    {
                        var ex0 = ce * stepX;
                        for (var co = 0; co < oddCols; co++)
                            dxMin = Math.Min(dxMin, MathF.Abs(ex0 - (rawStagger + co * stepX)));
                    }
                }
                if (cols == 1 && oddCols == 1 && dxMin > stepX)
                    dxMin = rawStagger;

                var rowStepY = ComputeSafeStaggerRowStepY(pw, ph, hGap, vGap, labelExtraH, dxMin);
                var rows = 1 + Math.Max(0, (int)((usableH - rowSpanH + 0.005f) / rowStepY));
                var totalUnits = 0;
                for (var r = 0; r < rows; r++)
                    totalUnits += r % 2 == 1 ? oddCols : cols;

                var evenStartOff = oddCols == cols
                    ? Math.Max(0f, (usableW - Math.Max(evenSpanW, rawStagger + oddSpanW)) * 0.5f)
                    : Math.Max(0f, (usableW - evenSpanW) * 0.5f);
                var oddStartOff = evenStartOff + rawStagger;

                var cand = new RowStaggerSolution(
                    cols, oddCols, rows, totalUnits, stepX, rowStepY, rowStepY,
                    rawStagger, evenStartOff, oddStartOff, evenSpanW, rowSpanH);

                if (IsBetterRowStagger(cand, best))
                    best = cand;
            }
        }

        if (best.HasValue) return best.Value;

        var fallbackStart = Math.Max(0f, (usableW - evenSpanW) * 0.5f);
        var fallbackStepY = ph + vGap + labelExtraH;
        var fallbackRows = 1 + Math.Max(0, (int)((usableH - rowSpanH + 0.005f) / fallbackStepY));
        return new RowStaggerSolution(
            cols, cols, fallbackRows, cols * fallbackRows, stepX, fallbackStepY, fallbackStepY,
            0f, fallbackStart, fallbackStart, evenSpanW, rowSpanH);
    }

    private static bool IsBetterRowStagger(RowStaggerSolution cand, RowStaggerSolution? best)
    {
        if (!best.HasValue) return true;
        var b = best.Value;
        if (cand.TotalUnits != b.TotalUnits)
            return cand.TotalUnits > b.TotalUnits;
        if (cand.OddCols != b.OddCols)
            return cand.OddCols > b.OddCols;
        if (MathF.Abs(cand.RowStepY - b.RowStepY) > 0.05f)
            return cand.RowStepY < b.RowStepY;
        return cand.StaggerX > b.StaggerX;
    }

    private static float ComputeSafeStaggerRowStepY(
        float pw, float ph, float effHGap, float effVGap, float labelExtraH, float dxMin)
    {
        // Independent X/Y elliptical clearance: setting VerticalGap = 0 no longer collapses horizontal gap!
        var reqX = pw + effHGap;
        var reqY = ph + effVGap;
        var ratioX = reqX > 1e-4f ? dxMin / reqX : 1f;
        var dySafe = ratioX >= 1f
            ? 0f
            : reqY * MathF.Sqrt(Math.Max(0f, 1f - ratioX * ratioX));

        if (labelExtraH <= 0.01f)
            return Math.Max(dySafe, ph * 0.55f);

        var fullLabelClear = ph + labelExtraH + effVGap;
        if (dxMin < pw * 0.48f)
            return Math.Max(dySafe, fullLabelClear);

        var valleyLabelClear = ph * 0.72f + labelExtraH * 0.72f + effVGap * 0.5f;
        return Math.Max(dySafe, valleyLabelClear);
    }

    private static LatticeGeometry? TrySolveColumnStaggerLattice(
        float pw, float ph, bool isPair, LayoutConfig config, float labelExtraH,
        float minX, float minY, float usableW, float usableH)
    {
        var hGap = config.EffectiveGapMm(config.HorizontalGapMm);
        var vGap = config.EffectiveGapMm(config.VerticalGapMm);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var align = config.MarginAlignment;
        var unitW = isPair ? pw * 2f + effPairGap : pw;
        var rowSpanH = ph + labelExtraH;
        var minStepY = ph + vGap + labelExtraH;
        var evenRows = 1 + Math.Max(0, (int)((usableH - rowSpanH + 0.005f) / minStepY));
        if (evenRows <= 0) return null;

        var evenSpanH = (evenRows - 1) * minStepY + rowSpanH;
        var staggerY = minStepY * 0.5f;
        var maxSlackH = Math.Max(0f, usableH - evenSpanH);
        if (evenSpanH + staggerY > usableH + 0.005f && maxSlackH >= minStepY * 0.25f)
            staggerY = maxSlackH;
        var oddFitsAll = evenSpanH + staggerY <= usableH + 0.005f;
        var oddRows = oddFitsAll ? evenRows : Math.Max(0, evenRows - 1);
        if (oddRows == 0) return null;

        var dyMin = Math.Min(staggerY, minStepY - staggerY);
        var reqX = pw + hGap;
        var reqY = ph + vGap;
        var ry = reqY > 1e-4f ? dyMin / reqY : 1f;
        var dxMin = ry >= 1f ? 0f : reqX * MathF.Sqrt(Math.Max(0f, 1f - ry * ry));

        var stepYUse = minStepY;
        var staggerYUse = staggerY;
        if (align == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS && evenRows >= 2)
        {
            if (oddFitsAll)
            {
                var candStepY = (usableH - rowSpanH) / (evenRows - 0.5f);
                if (candStepY >= minStepY - 0.005f)
                {
                    stepYUse = candStepY;
                    staggerYUse = candStepY * 0.5f;
                }
            }
            else
            {
                var candStepY = (usableH - rowSpanH) / (evenRows - 1);
                if (candStepY >= minStepY - 0.005f)
                {
                    stepYUse = candStepY;
                    staggerYUse = Math.Min(candStepY * 0.5f, Math.Max(0f, usableH - ((oddRows - 1) * candStepY + rowSpanH)));
                }
            }
        }

        if (!isPair)
        {
            var minColStepX = Math.Max(dxMin, (pw + hGap) * 0.5f);
            if (minColStepX < pw * 0.65f + hGap * 0.5f && labelExtraH > 0.01f)
                minColStepX = Math.Max(minColStepX, pw * 0.65f + hGap * 0.5f);

            var cCols = 1 + Math.Max(0, (int)((usableW - unitW + 0.005f) / minColStepX));
            if (cCols <= 1) return null;

            var colStepX = align == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS
                ? Math.Max(minColStepX, (usableW - unitW) / (cCols - 1))
                : minColStepX;

            var totalSpanW = (cCols - 1) * colStepX + unitW;
            var startX = align switch
            {
                MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minX,
                _ => minX + Math.Max(0f, (usableW - totalSpanW) * 0.5f)
            };
            var totalSpanH = oddFitsAll ? ((evenRows - 1) * stepYUse + staggerYUse + rowSpanH) : ((evenRows - 1) * stepYUse + rowSpanH);
            var startY = align switch
            {
                MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minY,
                _ => minY + Math.Max(0f, (usableH - totalSpanH) * 0.5f)
            };

            var slots = new List<LatticeSlot>();
            var maxBand = Math.Max(evenRows, oddRows);
            for (var r = 0; r < maxBand; r++)
            {
                if (r < evenRows)
                {
                    var yEven = startY + r * stepYUse;
                    for (var c = 0; c < cCols; c += 2)
                        slots.Add(new LatticeSlot(startX + c * colStepX, yEven));
                }
                if (r < oddRows)
                {
                    var yOdd = startY + staggerYUse + r * stepYUse;
                    for (var c = 1; c < cCols; c += 2)
                        slots.Add(new LatticeSlot(startX + c * colStepX, yOdd));
                }
            }
            return new LatticeGeometry(slots, cCols, cCols, maxBand, colStepX, stepYUse, minStepY, 0f, startX, startX, totalSpanW, rowSpanH, IsColumnStagger: true);
        }
        else
        {
            var p = pw + effPairGap;
            var minColStepX = Math.Max(p + dxMin, pw + (effPairGap + hGap) * 0.5f);
            var cCols = 1 + Math.Max(0, (int)((usableW - unitW + 0.005f) / minColStepX));
            if (cCols <= 1) return null;

            while (cCols > 1 && (minColStepX * 2f - p < pw + hGap - 0.001f ||
                                 MathF.Max(0f, minColStepX - p) * MathF.Max(0f, minColStepX - p) / (reqX * reqX) + dyMin * dyMin / (reqY * reqY) < 0.999f))
            {
                minColStepX += 0.25f;
                cCols = 1 + Math.Max(0, (int)((usableW - unitW + 0.005f) / minColStepX));
            }
            if (cCols <= 1) return null;

            var colStepX = align == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS
                ? Math.Max(minColStepX, (usableW - unitW) / (cCols - 1))
                : minColStepX;

            var totalSpanW = (cCols - 1) * colStepX + unitW;
            var startX = align switch
            {
                MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minX,
                _ => minX + Math.Max(0f, (usableW - totalSpanW) * 0.5f)
            };
            var totalSpanH = oddFitsAll ? ((evenRows - 1) * stepYUse + staggerYUse + rowSpanH) : ((evenRows - 1) * stepYUse + rowSpanH);
            var startY = align switch
            {
                MarginAlignmentMode.ANCHOR_TOP_LEFT or MarginAlignmentMode.DISTRIBUTE_TO_MARGINS => minY,
                _ => minY + Math.Max(0f, (usableH - totalSpanH) * 0.5f)
            };

            var slots = new List<LatticeSlot>();
            var maxBand = Math.Max(evenRows, oddRows);
            for (var r = 0; r < maxBand; r++)
            {
                if (r < evenRows)
                {
                    var yEven = startY + r * stepYUse;
                    for (var c = 0; c < cCols; c += 2)
                        slots.Add(new LatticeSlot(startX + c * colStepX, yEven));
                }
                if (r < oddRows)
                {
                    var yOdd = startY + staggerYUse + r * stepYUse;
                    for (var c = 1; c < cCols; c += 2)
                        slots.Add(new LatticeSlot(startX + c * colStepX, yOdd));
                }
            }
            return new LatticeGeometry(slots, cCols, cCols, maxBand, colStepX, stepYUse, minStepY, 0f, startX, startX, totalSpanW, rowSpanH, IsColumnStagger: true);
        }
    }

    private static void DistributeOrAlignTempRow(
        List<(UnitSpec Spec, float X, float Y)> units,
        int startInclusive, int endExclusive,
        float minX, float usableW,
        MarginAlignmentMode align, bool isHoneycomb)
    {
        if (isHoneycomb || endExclusive <= startInclusive) return;
        var count = endExclusive - startInclusive;
        if (align == MarginAlignmentMode.ANCHOR_TOP_LEFT) return;

        if (align == MarginAlignmentMode.DISTRIBUTE_TO_MARGINS && count >= 2)
        {
            var sumUnitW = 0f;
            for (var i = startInclusive; i < endExclusive; i++)
                sumUnitW += units[i].Spec.UnitW;
            if (usableW > sumUnitW)
            {
                var gap = (usableW - sumUnitW) / (count - 1);
                var cursorX = minX;
                for (var i = startInclusive; i < endExclusive; i++)
                {
                    units[i] = (units[i].Spec, cursorX, units[i].Y);
                    cursorX += units[i].Spec.UnitW + gap;
                }
                return;
            }
        }

        CenterTempRowHorizontally(units, startInclusive, endExclusive, minX, usableW);
    }

    private static void CenterTempRowHorizontally(List<(UnitSpec Spec, float X, float Y)> units, int startInclusive, int endExclusive, float minX, float usableW)
    {
        if (endExclusive <= startInclusive) return;
        var left = float.MaxValue;
        var right = float.MinValue;
        for (var i = startInclusive; i < endExclusive; i++)
        {
            left = MathF.Min(left, units[i].X);
            right = MathF.Max(right, units[i].X + units[i].Spec.UnitW);
        }
        var shiftX = minX + Math.Max(0f, (usableW - (right - left)) * 0.5f) - left;
        if (MathF.Abs(shiftX) <= 0.01f) return;
        for (var i = startInclusive; i < endExclusive; i++)
            units[i] = (units[i].Spec, units[i].X + shiftX, units[i].Y);
    }

    private static void DistributePlacedRowHorizontally(
        List<PlacedEyeItem> items, int startInclusive, int endExclusive,
        float minX, float usableW, bool isPair)
    {
        if (endExclusive <= startInclusive) return;
        if (!isPair)
        {
            var count = endExclusive - startInclusive;
            if (count < 2)
            {
                CenterRangeHorizontally(items, startInclusive, endExclusive, minX, usableW);
                return;
            }
            var totalItemW = 0f;
            for (var i = startInclusive; i < endExclusive; i++) totalItemW += items[i].PrintedWidthMm;
            if (usableW <= totalItemW) return;
            var gap = (usableW - totalItemW) / (count - 1);
            var cxLeft = minX;
            for (var i = startInclusive; i < endExclusive; i++)
            {
                var it = items[i];
                items[i] = it with { CenterXMm = cxLeft + it.PrintedWidthMm * 0.5f };
                cxLeft += it.PrintedWidthMm + gap;
            }
            return;
        }

        var unitCount = (endExclusive - startInclusive) / 2;
        if (unitCount < 2)
        {
            CenterRangeHorizontally(items, startInclusive, endExclusive, minX, usableW);
            return;
        }
        var totalUnitW = 0f;
        for (var u = 0; u < unitCount; u++)
        {
            var l = items[startInclusive + u * 2];
            var r = items[startInclusive + u * 2 + 1];
            totalUnitW += (r.CenterXMm + r.PrintedWidthMm * 0.5f) - (l.CenterXMm - l.PrintedWidthMm * 0.5f);
        }
        if (usableW <= totalUnitW) return;
        var pairGap = (usableW - totalUnitW) / (unitCount - 1);
        var xCursor = minX;
        for (var u = 0; u < unitCount; u++)
        {
            var li = startInclusive + u * 2;
            var ri = li + 1;
            var l = items[li];
            var r = items[ri];
            var oldLeft = l.CenterXMm - l.PrintedWidthMm * 0.5f;
            var unitWidth = (r.CenterXMm + r.PrintedWidthMm * 0.5f) - oldLeft;
            var dx = xCursor - oldLeft;
            items[li] = l with { CenterXMm = l.CenterXMm + dx };
            items[ri] = r with { CenterXMm = r.CenterXMm + dx };
            xCursor += unitWidth + pairGap;
        }
    }

    private static void CenterRangeHorizontally(List<PlacedEyeItem> items, int startInclusive, int endExclusive, float minX, float usableW)
    {
        if (endExclusive <= startInclusive) return;
        var placedLeft = float.MaxValue;
        var placedRight = float.MinValue;
        for (var i = startInclusive; i < endExclusive; i++)
        {
            var item = items[i];
            placedLeft = MathF.Min(placedLeft, item.CenterXMm - item.PrintedWidthMm * 0.5f);
            placedRight = MathF.Max(placedRight, item.CenterXMm + item.PrintedWidthMm * 0.5f);
        }
        var targetLeft = minX + Math.Max(0f, (usableW - (placedRight - placedLeft)) * 0.5f);
        var shiftX = targetLeft - placedLeft;
        if (MathF.Abs(shiftX) <= 0.01f) return;
        for (var i = startInclusive; i < endExclusive; i++)
            items[i] = items[i] with { CenterXMm = items[i].CenterXMm + shiftX };
    }

    private static void FinalizePageAlignment(
        List<PlacedEyeItem> items,
        float minX, float maxX, float minY, float maxY,
        float labelExtraH,
        MarginAlignmentMode alignment)
    {
        if (items.Count == 0) return;

        var leftMin = float.MaxValue;
        var rightMax = float.MinValue;
        var topMin = float.MaxValue;
        var bottomVisualMax = float.MinValue;
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            leftMin = MathF.Min(leftMin, it.CenterXMm - it.PrintedWidthMm * 0.5f);
            rightMax = MathF.Max(rightMax, it.CenterXMm + it.PrintedWidthMm * 0.5f);
            topMin = MathF.Min(topMin, it.CenterYMm - it.PrintedHeightMm * 0.5f);
            bottomVisualMax = MathF.Max(bottomVisualMax, it.CenterYMm + it.PrintedHeightMm * 0.5f + labelExtraH);
        }

        float dx, dy;
        if (alignment == MarginAlignmentMode.ANCHOR_TOP_LEFT)
        {
            dx = minX - leftMin;
            dy = minY - topMin;
        }
        else
        {
            var usableCenterX = (minX + maxX) * 0.5f;
            var usableCenterY = (minY + maxY) * 0.5f;
            var contentCenterX = (leftMin + rightMax) * 0.5f;
            var contentCenterY = (topMin + bottomVisualMax) * 0.5f;
            dx = usableCenterX - contentCenterX;
            dy = usableCenterY - contentCenterY;
        }

        if (leftMin + dx < minX) dx = minX - leftMin;
        if (rightMax + dx > maxX) dx = maxX - rightMax;
        if (topMin + dy < minY) dy = minY - topMin;
        if (bottomVisualMax + dy > maxY) dy = maxY - bottomVisualMax;

        if (MathF.Abs(dx) <= 0.005f && MathF.Abs(dy) <= 0.005f) return;
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            items[i] = it with { CenterXMm = it.CenterXMm + dx, CenterYMm = it.CenterYMm + dy };
        }
    }

    private static string FormatShortMm(float mm)
    {
        var rounded = MathF.Round(mm);
        return MathF.Abs(mm - rounded) < 0.05f
            ? $"{(int)rounded}"
            : string.Create(CultureInfo.InvariantCulture, $"{mm:F1}");
    }

    private static string FormatNominalItemLabel(EyeAsset asset, LayoutConfig? config = null)
    {
        var dStr = FormatShortMm(asset.NominalDiameterMm);
        var sizePart = $"{dStr}mm";
        if (config != null && asset.IsEyeBaseActive(config.EffectiveEyeBase))
        {
            var baseMm = asset.EffectiveEyeBaseDiameterMm(config.EffectiveEyeBase);
            if (MathF.Abs(baseMm - asset.NominalDiameterMm) >= 0.05f)
                sizePart = $"{dStr}/底{FormatShortMm(baseMm)}mm";
        }
        return string.IsNullOrWhiteSpace(asset.Code) ? sizePart : $"{sizePart} {asset.Code}";
    }

    private static void AddUnitItems(
        List<PlacedEyeItem> target, EyeAsset asset, int pageIndex,
        float x, float y, float printedW, float printedH,
        LayoutConfig config, int serial, string? overrideLabel = null)
    {
        var label = overrideLabel ?? FormatNominalItemLabel(asset, config);
        var effPairGap = config.EffectiveGapMm(config.PairInnerGapMm);
        var scale = config.EffectiveOpticalCompensation.EffectiveScale();
        var (_, _, stemW, stemH, baseD) = ComputePrintedFootprint(asset, config, scale);
        var outerTargetW = baseD > 0f ? Math.Max(asset.TargetWidthMm, asset.EffectiveEyeBaseDiameterMm(config.EffectiveEyeBase)) : asset.TargetWidthMm;
        var outerTargetH = baseD > 0f ? Math.Max(asset.TargetHeightMm, asset.EffectiveEyeBaseDiameterMm(config.EffectiveEyeBase)) : asset.TargetHeightMm;

        if (config.UnitMode == LayoutUnitMode.SINGLE)
        {
            target.Add(new PlacedEyeItem(
                InstanceId: $"p{pageIndex}_{asset.Id}_{serial}",
                AssetId: asset.Id,
                PairGroupId: null,
                IsRightEyeInPair: false,
                PageIndex: pageIndex,
                CenterXMm: x + printedW * 0.5f,
                CenterYMm: y + printedH * 0.5f,
                PrintedWidthMm: printedW,
                PrintedHeightMm: printedH,
                TargetWidthMm: outerTargetW,
                TargetHeightMm: outerTargetH,
                RotationDeg: asset.RotationDeg,
                MirrorHorizontal: asset.MirrorHorizontal,
                IrisRatio: asset.IrisRatio,
                Label: label,
                StemPrintedWidthMm: stemW,
                StemPrintedHeightMm: stemH,
                PrintedBaseDiameterMm: baseD));
        }
        else
        {
            var pairId = $"pair_{pageIndex}_{asset.Id}_{serial}";
            target.Add(new PlacedEyeItem(
                InstanceId: $"{pairId}_L",
                AssetId: asset.Id,
                PairGroupId: pairId,
                IsRightEyeInPair: false,
                PageIndex: pageIndex,
                CenterXMm: x + printedW * 0.5f,
                CenterYMm: y + printedH * 0.5f,
                PrintedWidthMm: printedW,
                PrintedHeightMm: printedH,
                TargetWidthMm: outerTargetW,
                TargetHeightMm: outerTargetH,
                RotationDeg: asset.RotationDeg,
                MirrorHorizontal: asset.MirrorHorizontal,
                IrisRatio: asset.IrisRatio,
                Label: label,
                StemPrintedWidthMm: stemW,
                StemPrintedHeightMm: stemH,
                PrintedBaseDiameterMm: baseD));

            target.Add(new PlacedEyeItem(
                InstanceId: $"{pairId}_R",
                AssetId: asset.Id,
                PairGroupId: pairId,
                IsRightEyeInPair: true,
                PageIndex: pageIndex,
                CenterXMm: x + printedW + effPairGap + printedW * 0.5f,
                CenterYMm: y + printedH * 0.5f,
                PrintedWidthMm: printedW,
                PrintedHeightMm: printedH,
                TargetWidthMm: outerTargetW,
                TargetHeightMm: outerTargetH,
                RotationDeg: asset.RotationDeg,
                MirrorHorizontal: asset.IsPairedAsset ? asset.MirrorHorizontal : (asset.MirrorHorizontal ^ config.PairRightEyeMirror),
                IrisRatio: asset.IrisRatio,
                Label: "",
                StemPrintedWidthMm: stemW,
                StemPrintedHeightMm: stemH,
                PrintedBaseDiameterMm: baseD));
        }
    }

    public LayoutPlan NudgeItem(LayoutPlan plan, string instanceId, float deltaXMm, float deltaYMm)
    {
        var pages = plan.EffectivePages.Select(p => p with
        {
            Items = p.Items.Select(item => item.InstanceId == instanceId
                ? item with { ManualOffsetXMm = item.ManualOffsetXMm + deltaXMm, ManualOffsetYMm = item.ManualOffsetYMm + deltaYMm }
                : item).ToList()
        }).ToList();
        return plan with { Pages = pages };
    }

    public LayoutPlan DeleteItem(LayoutPlan plan, string instanceId)
    {
        var pages = plan.EffectivePages.Select(p => p with
        {
            Items = p.Items.Select(item => item.InstanceId == instanceId ? item with { Deleted = true } : item).ToList()
        }).ToList();
        var first = pages.FirstOrDefault();
        var usableArea = first != null ? first.WidthMm * first.HeightMm : 1f;
        return plan with { Pages = pages, Statistics = ComputeStatsFromArea(pages, usableArea, plan.EffectiveStatistics.OverflowCount) };
    }

    public LayoutPlan ReplaceItemAsset(LayoutPlan plan, string instanceId, EyeAsset newAsset, LayoutConfig config)
    {
        var scale = config.EffectiveOpticalCompensation.EffectiveScale();
        var (outerW, outerH, stemW, stemH, baseD) = ComputePrintedFootprint(newAsset, config, scale);
        var outerTargetW = baseD > 0f ? Math.Max(newAsset.TargetWidthMm, newAsset.EffectiveEyeBaseDiameterMm(config.EffectiveEyeBase)) : newAsset.TargetWidthMm;
        var outerTargetH = baseD > 0f ? Math.Max(newAsset.TargetHeightMm, newAsset.EffectiveEyeBaseDiameterMm(config.EffectiveEyeBase)) : newAsset.TargetHeightMm;
        var pages = plan.EffectivePages.Select(p => p with
        {
            Items = p.Items.Select(item =>
            {
                if (item.InstanceId != instanceId) return item;
                return item with
                {
                    AssetId = newAsset.Id,
                    PrintedWidthMm = outerW,
                    PrintedHeightMm = outerH,
                    TargetWidthMm = outerTargetW,
                    TargetHeightMm = outerTargetH,
                    RotationDeg = newAsset.RotationDeg,
                    MirrorHorizontal = item.IsRightEyeInPair
                        ? (newAsset.MirrorHorizontal ^ config.PairRightEyeMirror)
                        : newAsset.MirrorHorizontal,
                    IrisRatio = newAsset.IrisRatio,
                    Label = string.IsNullOrWhiteSpace(item.Label) ? "" : FormatNominalItemLabel(newAsset, config),
                    StemPrintedWidthMm = stemW,
                    StemPrintedHeightMm = stemH,
                    PrintedBaseDiameterMm = baseD
                };
            }).ToList()
        }).ToList();
        return plan with { Pages = pages };
    }

    private static LayoutPlan AttachZoneLabelsToPlan(
        LayoutPlan plan,
        IReadOnlyList<EyeAsset> assets,
        LayoutConfig config,
        float stripLeft,
        float stripTop,
        float stripW,
        float stripH)
    {
        var zoneCfg = config.EffectiveZoneLabel;
        if (!zoneCfg.Enabled || stripW <= 0.5f || stripH <= 0.5f)
            return plan;

        var assetsById = new Dictionary<string, EyeAsset>(assets.Count, StringComparer.Ordinal);
        foreach (var a in assets) assetsById[a.Id] = a;

        var fontHeightMm = Math.Clamp(zoneCfg.FontSizePt, 8f, 72f) * (25.4f / 72f);
        var prefix = zoneCfg.Prefix ?? string.Empty;
        var suffix = zoneCfg.Suffix ?? string.Empty;
        var isVerticalStrip = zoneCfg.Placement is ZoneLabelPlacement.RIGHT_STRIP or ZoneLabelPlacement.LEFT_STRIP;

        var updatedPages = new List<LayoutPage>(plan.EffectivePages.Count);
        foreach (var page in plan.EffectivePages)
        {
            var activeItems = page.Items.Where(i => !i.Deleted).ToList();
            if (activeItems.Count == 0)
            {
                updatedPages.Add(page with { ZoneLabels = Array.Empty<PageZoneLabelItem>() });
                continue;
            }

            // Group active items into spatial size zones by (ImportGroupId, rounded nominal diameter)
            var bucketMap = new Dictionary<string, (double SizeMm, float MinX, float MaxX, float MinY, float MaxY, int Count)>(StringComparer.Ordinal);
            foreach (var it in activeItems)
            {
                var hasAsset = assetsById.TryGetValue(it.AssetId, out var a);
                var sizeMm = Math.Round(hasAsset ? a!.NominalDiameterMm : it.TargetHeightMm, 1);
                var grpId = hasAsset ? a!.EffectiveImportGroupId : "default";
                var key = $"{grpId}|{sizeMm:0.#}";
                var x0 = it.EffectiveCenterXMm - it.PrintedWidthMm * 0.5f;
                var x1 = it.EffectiveCenterXMm + it.PrintedWidthMm * 0.5f;
                var y0 = it.EffectiveCenterYMm - it.PrintedHeightMm * 0.5f;
                var y1 = it.EffectiveCenterYMm + it.PrintedHeightMm * 0.5f;
                if (bucketMap.TryGetValue(key, out var cur))
                {
                    bucketMap[key] = (
                        cur.SizeMm,
                        Math.Min(cur.MinX, x0),
                        Math.Max(cur.MaxX, x1),
                        Math.Min(cur.MinY, y0),
                        Math.Max(cur.MaxY, y1),
                        cur.Count + 1);
                }
                else
                {
                    bucketMap[key] = (sizeMm, x0, x1, y0, y1, 1);
                }
            }

            var zones = bucketMap.Values
                .Select(v => (
                    v.SizeMm,
                    v.MinX,
                    v.MaxX,
                    v.MinY,
                    v.MaxY,
                    CenterX: (v.MinX + v.MaxX) * 0.5f,
                    CenterY: (v.MinY + v.MaxY) * 0.5f))
                .ToList();

            // Deterministic reading order matching strip orientation
            zones = isVerticalStrip
                ? zones.OrderBy(z => z.CenterY).ThenBy(z => z.CenterX).ToList()
                : zones.OrderBy(z => z.CenterX).ThenBy(z => z.CenterY).ToList();

            // Assign stable ZoneKeys (e.g. "size_9", "size_8", or "size_9_2" if two zones share identical size)
            var sizeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var keyedZones = new List<(string ZoneKey, string Text, double SizeMm, float MinX, float MaxX, float MinY, float MaxY, float CenterX, float CenterY)>(zones.Count);
            foreach (var z in zones)
            {
                var sizeStr = z.SizeMm.ToString("0.#", CultureInfo.InvariantCulture);
                sizeCounts.TryGetValue(sizeStr, out var seen);
                seen++;
                sizeCounts[sizeStr] = seen;
                var zoneKey = seen == 1 ? $"size_{sizeStr}" : $"size_{sizeStr}_{seen}";
                var defaultText = $"{prefix}{sizeStr}{suffix}";
                var text = zoneCfg.CustomTextByZoneKey != null &&
                           zoneCfg.CustomTextByZoneKey.TryGetValue(zoneKey, out var custom) &&
                           !string.IsNullOrWhiteSpace(custom)
                    ? custom.Trim()
                    : defaultText;
                keyedZones.Add((zoneKey, text, z.SizeMm, z.MinX, z.MaxX, z.MinY, z.MaxY, z.CenterX, z.CenterY));
            }

            // Detect whether multiple zones are primarily stacked vertically or side-by-side horizontally
            var stackedVertically = false;
            var sideBySideHorizontally = false;
            if (keyedZones.Count >= 2)
            {
                var ySpread = keyedZones.Max(z => z.CenterY) - keyedZones.Min(z => z.CenterY);
                var xSpread = keyedZones.Max(z => z.CenterX) - keyedZones.Min(z => z.CenterX);
                stackedVertically = ySpread >= xSpread && ySpread >= 12f;
                sideBySideHorizontally = xSpread > ySpread && xSpread >= 12f;
            }

            var n = keyedZones.Count;
            var centersX = new float[n];
            var centersY = new float[n];
            var boxLs = new float[n];
            var boxTs = new float[n];
            var boxWs = new float[n];
            var boxHs = new float[n];

            switch (zoneCfg.Placement)
            {
                case ZoneLabelPlacement.RIGHT_STRIP:
                case ZoneLabelPlacement.LEFT_STRIP:
                {
                    var cx = stripLeft + stripW * 0.5f;
                    for (var i = 0; i < n; i++)
                    {
                        var z = keyedZones[i];
                        centersX[i] = cx;
                        if (n == 1)
                        {
                            centersY[i] = stripTop + stripH * 0.5f;
                            boxLs[i] = stripLeft; boxTs[i] = stripTop; boxWs[i] = stripW; boxHs[i] = stripH;
                        }
                        else if (stackedVertically)
                        {
                            var topClamp = Math.Clamp(z.MinY, stripTop, stripTop + stripH);
                            var botClamp = Math.Clamp(z.MaxY, topClamp + 1f, stripTop + stripH);
                            centersY[i] = (topClamp + botClamp) * 0.5f;
                            boxLs[i] = stripLeft; boxTs[i] = topClamp; boxWs[i] = stripW; boxHs[i] = Math.Max(4f, botClamp - topClamp);
                        }
                        else
                        {
                            var sliceH = stripH / n;
                            centersY[i] = stripTop + sliceH * (i + 0.5f);
                            boxLs[i] = stripLeft; boxTs[i] = stripTop + sliceH * i; boxWs[i] = stripW; boxHs[i] = sliceH;
                        }
                    }

                    // De-overlap vertically inside the strip if labels are too close
                    var minGapY = Math.Max(8f, fontHeightMm * 1.4f);
                    for (var i = 1; i < n; i++)
                    {
                        if (centersY[i] - centersY[i - 1] < minGapY)
                            centersY[i] = Math.Min(stripTop + stripH - fontHeightMm * 0.6f, centersY[i - 1] + minGapY);
                    }
                    break;
                }

                case ZoneLabelPlacement.TOP_STRIP:
                case ZoneLabelPlacement.BOTTOM_STRIP:
                {
                    var cy = stripTop + stripH * 0.5f;
                    for (var i = 0; i < n; i++)
                    {
                        var z = keyedZones[i];
                        centersY[i] = cy;
                        if (n == 1)
                        {
                            centersX[i] = stripLeft + stripW * 0.5f;
                            boxLs[i] = stripLeft; boxTs[i] = stripTop; boxWs[i] = stripW; boxHs[i] = stripH;
                        }
                        else if (sideBySideHorizontally)
                        {
                            var leftClamp = Math.Clamp(z.MinX, stripLeft, stripLeft + stripW);
                            var rightClamp = Math.Clamp(z.MaxX, leftClamp + 1f, stripLeft + stripW);
                            centersX[i] = (leftClamp + rightClamp) * 0.5f;
                            boxLs[i] = leftClamp; boxTs[i] = stripTop; boxWs[i] = Math.Max(6f, rightClamp - leftClamp); boxHs[i] = stripH;
                        }
                        else
                        {
                            var sliceW = stripW / n;
                            centersX[i] = stripLeft + sliceW * (i + 0.5f);
                            boxLs[i] = stripLeft + sliceW * i; boxTs[i] = stripTop; boxWs[i] = sliceW; boxHs[i] = stripH;
                        }
                    }

                    var minGapX = Math.Max(12f, fontHeightMm * 1.6f);
                    for (var i = 1; i < n; i++)
                    {
                        if (centersX[i] - centersX[i - 1] < minGapX)
                            centersX[i] = Math.Min(stripLeft + stripW - fontHeightMm * 0.8f, centersX[i - 1] + minGapX);
                    }
                    break;
                }

                case ZoneLabelPlacement.CORNER_TOP_LEFT:
                {
                    var cy = stripTop + stripH * 0.5f;
                    var slotW = Math.Clamp(fontHeightMm * 2.2f, 12f, stripW / Math.Max(1, n));
                    for (var i = 0; i < n; i++)
                    {
                        var left = stripLeft + i * slotW;
                        centersX[i] = left + slotW * 0.5f;
                        centersY[i] = cy;
                        boxLs[i] = left; boxTs[i] = stripTop; boxWs[i] = slotW; boxHs[i] = stripH;
                    }
                    break;
                }

                case ZoneLabelPlacement.CORNER_BOTTOM_RIGHT:
                {
                    var cy = stripTop + stripH * 0.5f;
                    var slotW = Math.Clamp(fontHeightMm * 2.2f, 12f, stripW / Math.Max(1, n));
                    var totalBlockW = slotW * n;
                    var startLeft = Math.Max(stripLeft, stripLeft + stripW - totalBlockW);
                    for (var i = 0; i < n; i++)
                    {
                        var left = startLeft + i * slotW;
                        centersX[i] = left + slotW * 0.5f;
                        centersY[i] = cy;
                        boxLs[i] = left; boxTs[i] = stripTop; boxWs[i] = slotW; boxHs[i] = stripH;
                    }
                    break;
                }
            }

            var pageLabels = new List<PageZoneLabelItem>(n);
            for (var i = 0; i < n; i++)
            {
                var z = keyedZones[i];
                float offX = 0f, offY = 0f;
                if (zoneCfg.ManualOffsetsByZoneKey != null &&
                    zoneCfg.ManualOffsetsByZoneKey.TryGetValue(z.ZoneKey, out var off))
                {
                    offX = off.DeltaXMm;
                    offY = off.DeltaYMm;
                }
                pageLabels.Add(new PageZoneLabelItem(
                    z.ZoneKey,
                    z.Text,
                    centersX[i],
                    centersY[i],
                    boxLs[i],
                    boxTs[i],
                    boxWs[i],
                    boxHs[i],
                    offX,
                    offY));
            }

            updatedPages.Add(page with { ZoneLabels = pageLabels });
        }

        return plan with { Pages = updatedPages };
    }

    private static double ComputeGroupWeightMultiplier(IReadOnlyList<UnitSpec> group)
    {
        if (group == null || group.Count == 0) return 1.0;
        double sum = 0.0;
        for (var i = 0; i < group.Count; i++)
            sum += group[i].Asset.EffectiveGroupLayoutWeight;
        return Math.Max(0.1, sum / group.Count);
    }

    private static LayoutStatistics ComputeStats(IReadOnlyList<LayoutPage> pages, float usableW, float usableH, int overflowCount) =>
        ComputeStatsFromArea(pages, Math.Max(1f, usableW * usableH), overflowCount);

    private static LayoutStatistics ComputeStatsFromArea(IReadOnlyList<LayoutPage> pages, float singlePageUsableArea, int overflowCount)
    {
        var active = pages.SelectMany(p => p.Items).Where(i => !i.Deleted).ToList();
        var pairCount = active.Where(i => !string.IsNullOrEmpty(i.PairGroupId)).Select(i => i.PairGroupId).Distinct().Count();
        var eyeArea = active.Sum(i => Math.PI * (i.PrintedWidthMm * 0.5) * (i.PrintedHeightMm * 0.5));
        var totalArea = Math.Max(1.0, singlePageUsableArea * Math.Max(1, pages.Count));
        var utilPct = Math.Clamp((float)(eyeArea / totalArea * 100.0), 0f, 100f);
        return new LayoutStatistics(active.Count, pairCount, Math.Max(1, pages.Count), utilPct, overflowCount);
    }
}
