using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LumiIris.Core.Models;

namespace LumiIris.Core.Layout;

public sealed record QuickBatchPreparedJob(
    QuickBatchJobItem Job,
    IReadOnlyList<EyeAsset> Assets,
    LayoutConfig Config,
    IReadOnlyList<float> EffectiveSizesMm,
    string DisplayLabel
);

/// <summary>
/// Plans multi-size batch print layouts (single-size full sheets and multi-size split sheets such as 7+8 or 4+5)
/// from a snapshot of source <see cref="EyeAsset"/>s without mutating workspace state.
/// </summary>
public static partial class QuickBatchExportPlanner
{
    public const string AllEnabledScope = "ALL_ENABLED";
    public const float MinSizeMm = 2f;
    public const float MaxSizeMm = 100f;
    public const int MaxSizesPerJob = 4;
    public const int MaxJobsPerBatch = 32;

    [GeneratedRegex(@"([0-9]+(?:\.[0-9]+)?)\s*(?:mm|MM)?\s*(?:\(\s*([+-]?[0-9]+)\s*\))?")]
    private static partial Regex NumberTokenRegex();

    /// <summary>
    /// Built-in default starter batch matching the classic 5-sheet workflow: 13, 12, 10, 7+8, 4+5.
    /// </summary>
    public static IReadOnlyList<QuickBatchJobItem> CreateDefaultJobs() =>
    [
        new("qb_def_13", [13f], QuickBatchSplitOverride.FOLLOW_CURRENT, Enabled: true),
        new("qb_def_12", [12f], QuickBatchSplitOverride.FOLLOW_CURRENT, Enabled: true),
        new("qb_def_10", [10f], QuickBatchSplitOverride.FOLLOW_CURRENT, Enabled: true),
        new("qb_def_7_8", [7f, 8f], QuickBatchSplitOverride.FOLLOW_CURRENT, Enabled: true),
        new("qb_def_4_5", [4f, 5f], QuickBatchSplitOverride.FOLLOW_CURRENT, Enabled: true)
    ];

    public static IReadOnlyList<QuickBatchJobItem> NormalizeJobs(IEnumerable<QuickBatchJobItem>? rawJobs)
    {
        if (rawJobs == null) return Array.Empty<QuickBatchJobItem>();
        var list = new List<QuickBatchJobItem>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in rawJobs)
        {
            if (item == null || item.SizesMm == null || item.SizesMm.Count == 0)
                continue;
            var cleanedSizes = item.SizesMm
                .Where(v => !float.IsNaN(v) && !float.IsInfinity(v) && v >= 1f)
                .Select(v => MathF.Round(Math.Clamp(v, MinSizeMm, MaxSizeMm), 1))
                .Take(MaxSizesPerJob)
                .ToList();
            if (cleanedSizes.Count == 0) continue;

            var id = string.IsNullOrWhiteSpace(item.Id) || !seenIds.Add(item.Id)
                ? $"qb_{Guid.NewGuid().ToString("N")[..8]}"
                : item.Id.Trim();
            seenIds.Add(id);

            var cleanTag = string.IsNullOrWhiteSpace(item.CustomTagOverride)
                ? null
                : item.CustomTagOverride.Trim();

            List<int>? cleanSlotWeights = null;
            if (item.SizeWeightDeltas is { Count: > 0 })
            {
                var sw = new List<int>(cleanedSizes.Count);
                var anyNonZero = false;
                for (var i = 0; i < cleanedSizes.Count; i++)
                {
                    var d = i < item.SizeWeightDeltas.Count
                        ? Math.Clamp(item.SizeWeightDeltas[i], EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta)
                        : 0;
                    if (d != 0) anyNonZero = true;
                    sw.Add(d);
                }
                if (anyNonZero) cleanSlotWeights = sw;
            }

            Dictionary<string, int>? cleanAssetOverrides = null;
            if (item.AssetWeightDeltaOverrides is { Count: > 0 })
            {
                var map = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var kv in item.AssetWeightDeltaOverrides)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    var clamped = Math.Clamp(kv.Value, EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);
                    map[kv.Key.Trim()] = clamped;
                }
                if (map.Count > 0) cleanAssetOverrides = map;
            }

            list.Add(new QuickBatchJobItem(
                id, cleanedSizes, item.SplitDirectionOverride, item.Enabled, cleanTag, cleanSlotWeights, cleanAssetOverrides));
            if (list.Count >= MaxJobsPerBatch) break;
        }
        return list;
    }

    /// <summary>
    /// Parses compact user shorthand like <c>"13, 12, 10, 7+8, 4+5"</c> or <c>"13、12、7和8、4 5"</c>
    /// into normalized <see cref="QuickBatchJobItem"/> entries.
    /// </summary>
    public static IReadOnlyList<QuickBatchJobItem> ParseSpecText(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return Array.Empty<QuickBatchJobItem>();

        var segments = rawText.Split(
            [',', '，', '、', ';', '；', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var result = new List<QuickBatchJobItem>();
        foreach (var seg in segments)
        {
            var matches = NumberTokenRegex().Matches(seg);
            if (matches.Count == 0) continue;
            var sizes = new List<float>(Math.Min(matches.Count, MaxSizesPerJob));
            var weights = new List<int>(Math.Min(matches.Count, MaxSizesPerJob));
            var anyWeight = false;
            foreach (Match m in matches)
            {
                if (float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed >= 1f)
                {
                    sizes.Add(MathF.Round(Math.Clamp(parsed, MinSizeMm, MaxSizeMm), 1));
                    var w = 0;
                    if (m.Groups[2].Success && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pw))
                    {
                        w = Math.Clamp(pw, EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);
                        if (w != 0) anyWeight = true;
                    }
                    weights.Add(w);
                    if (sizes.Count >= MaxSizesPerJob) break;
                }
            }
            if (sizes.Count == 0) continue;
            result.Add(new QuickBatchJobItem(
                $"qb_{Guid.NewGuid().ToString("N")[..8]}",
                sizes,
                QuickBatchSplitOverride.FOLLOW_CURRENT,
                Enabled: true,
                SizeWeightDeltas: anyWeight ? weights : null));
            if (result.Count >= MaxJobsPerBatch) break;
        }
        return result;
    }

    public static IReadOnlyList<EyeAsset> SelectSourceAssets(
        IReadOnlyList<EyeAsset> allAssets,
        string? sourceGroupId)
    {
        if (allAssets == null || allAssets.Count == 0)
            return Array.Empty<EyeAsset>();

        if (string.IsNullOrWhiteSpace(sourceGroupId) ||
            string.Equals(sourceGroupId, AllEnabledScope, StringComparison.OrdinalIgnoreCase))
        {
            return allAssets.Where(a => a.Enabled).ToList();
        }

        var inGroup = allAssets
            .Where(a => string.Equals(a.EffectiveImportGroupId, sourceGroupId, StringComparison.Ordinal))
            .ToList();
        if (inGroup.Count == 0)
            return Array.Empty<EyeAsset>();

        var enabledInGroup = inGroup.Where(a => a.Enabled).ToList();
        return enabledInGroup.Count > 0 ? enabledInGroup : inGroup;
    }

    /// <summary>
    /// Clones <paramref name="sourceAssets"/> into a fresh non-mutating layout batch for one quick-batch sheet.
    /// Single-size jobs scale all source assets to that exact mm diameter; multi-size jobs (e.g. 7+8) clone the
    /// source set once per size into distinct import groups so <see cref="DefaultPrintLayoutEngine"/> partitions
    /// the page cleanly by <see cref="GroupSplitDirection"/>.
    /// </summary>
    public static QuickBatchPreparedJob? BuildJobWorkspace(
        IReadOnlyList<EyeAsset> sourceAssets,
        QuickBatchJobItem job,
        LayoutConfig baseConfig,
        IReadOnlyDictionary<string, int>? globalAssetWeightOverrides = null)
    {
        if (sourceAssets == null || sourceAssets.Count == 0 || job.SizesMm == null || job.SizesMm.Count == 0)
            return null;

        var sizes = job.SizesMm
            .Where(v => !float.IsNaN(v) && !float.IsInfinity(v) && v >= 1f)
            .Select(v => MathF.Round(Math.Clamp(v, MinSizeMm, MaxSizeMm), 1))
            .Take(MaxSizesPerJob)
            .ToList();
        if (sizes.Count == 0)
            return null;

        var distinctNames = sourceAssets
            .Select(a => a.EffectiveImportGroupName.Trim())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (distinctNames.Count > 1)
            distinctNames.RemoveAll(n => n == "默认素材组");
        var sharedGroupLabel = distinctNames.Count switch
        {
            0 => "默认素材组",
            1 => distinctNames[0],
            2 => $"{distinctNames[0]}+{distinctNames[1]}",
            _ => $"{distinctNames[0]}+{distinctNames[1]}等{distinctNames.Count}组"
        };

        var builtAssets = new List<EyeAsset>(sourceAssets.Count * sizes.Count);
        var isMultiSize = sizes.Count > 1;
        var isMixedBatch = baseConfig.FillStrategy == FillStrategy.MIXED_BATCH;

        for (var slot = 0; slot < sizes.Count; slot++)
        {
            var sizeMm = sizes[slot];
            var slotWeightDelta = isMultiSize ? job.EffectiveSizeWeightDelta(slot) : 0;
            var groupId = isMultiSize ? $"qb_slot_{slot}" : "qb_single";
            for (var idx = 0; idx < sourceAssets.Count; idx++)
            {
                var src = sourceAssets[idx];
                var scopedFamilyId = !string.IsNullOrWhiteSpace(src.ColorFamilyId)
                    ? (isMultiSize ? $"qbs{slot}_{src.EffectiveImportGroupId}_{src.ColorFamilyId}" : $"{src.EffectiveImportGroupId}_{src.ColorFamilyId}")
                    : null;
                var scopedPsdGroupId = !string.IsNullOrWhiteSpace(src.PsdGroupId)
                    ? (isMultiSize ? $"qbs{slot}_{src.PsdGroupId}" : src.PsdGroupId)
                    : null;

                var resolvedAssetWeightDelta = src.ClampedLayoutWeightDelta;
                if (globalAssetWeightOverrides != null && globalAssetWeightOverrides.TryGetValue(src.Id, out var globalOverride))
                    resolvedAssetWeightDelta = Math.Clamp(globalOverride, EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);
                if (job.AssetWeightDeltaOverrides != null && job.AssetWeightDeltaOverrides.TryGetValue(src.Id, out var jobOverride))
                    resolvedAssetWeightDelta = Math.Clamp(jobOverride, EyeAsset.MinLayoutWeightDelta, EyeAsset.MaxLayoutWeightDelta);

                var cloned = src with
                {
                    Id = isMultiSize ? $"qb_{slot}_{idx}_{src.Id}" : $"qb_{idx}_{src.Id}",
                    Enabled = true,
                    ImportGroupId = groupId,
                    ImportGroupName = sharedGroupLabel,
                    PsdGroupId = scopedPsdGroupId,
                    ColorFamilyId = scopedFamilyId,
                    LayoutWeightDelta = resolvedAssetWeightDelta,
                    GroupLayoutWeightDelta = slotWeightDelta
                };

                // In MIXED_BATCH mode, reflect slot & asset weight adjustments proportionally onto DesiredCount as well
                if (isMixedBatch && (slotWeightDelta != 0 || resolvedAssetWeightDelta != src.ClampedLayoutWeightDelta))
                {
                    var assetFactor = cloned.EffectiveLayoutWeight / Math.Max(0.1, src.EffectiveLayoutWeight);
                    var scaledCount = Math.Max(1, (int)Math.Round(Math.Max(1, src.DesiredCount) * cloned.EffectiveGroupLayoutWeight * assetFactor));
                    cloned = cloned with { DesiredCount = Math.Clamp(scaledCount, 1, 500) };
                }

                builtAssets.Add(EyeMetrics.ApplyCalibratedVerticalDiameter(cloned, sizeMm));
            }
        }

        var splitDir = job.SplitDirectionOverride switch
        {
            QuickBatchSplitOverride.TOP_BOTTOM => GroupSplitDirection.TOP_BOTTOM,
            QuickBatchSplitOverride.LEFT_RIGHT => GroupSplitDirection.LEFT_RIGHT,
            _ => baseConfig.GroupSplitDirection
        };
        // Inherit reserved zone-label settings cleanly across batch sheets while resetting single-canvas manual offsets/text
        var batchZoneLabel = baseConfig.ZoneLabel is { Enabled: true } zl
            ? zl with { CustomTextByZoneKey = null, ManualOffsetsByZoneKey = null }
            : baseConfig.ZoneLabel;
        var jobConfig = baseConfig with { GroupSplitDirection = splitDir, ZoneLabel = batchZoneLabel };

        var displayLabel = FormatSizesLabel(sizes);
        return new QuickBatchPreparedJob(job, builtAssets, jobConfig, sizes, displayLabel);
    }

    public static string FormatSizesLabel(IReadOnlyList<float> sizesMm)
    {
        if (sizesMm == null || sizesMm.Count == 0) return string.Empty;
        return string.Join(" + ", sizesMm.Select(v => $"{v.ToString("0.#", CultureInfo.InvariantCulture)}mm"));
    }

    public static string FileExtensionFor(QuickBatchExportFormat format) => format switch
    {
        QuickBatchExportFormat.PNG => "png",
        QuickBatchExportFormat.PDF => "pdf",
        _ => "psd"
    };

    public static string BuildJobFileBaseName(
        QuickBatchPreparedJob prepared,
        ExportNamingConfig baseNaming,
        string projectName,
        string? activePresetName,
        int? pageIndexZeroBased = null,
        int totalPages = 1,
        DateTime? now = null)
    {
        var effectiveNaming = !string.IsNullOrWhiteSpace(prepared.Job.CustomTagOverride)
            ? baseNaming with { ExportTag = prepared.Job.CustomTagOverride!.Trim() }
            : baseNaming;
        return ExportFileNameBuilder.BuildBaseName(
            effectiveNaming,
            prepared.Assets,
            prepared.Config,
            projectName,
            activePresetName,
            pageIndexZeroBased,
            totalPages,
            isShowcase: false,
            now: now);
    }

    public static string DeduplicateFileName(string baseName, HashSet<string> usedBaseNames)
    {
        if (usedBaseNames.Add(baseName))
            return baseName;
        for (var n = 2; n < 999; n++)
        {
            var candidate = $"{baseName}-{n}";
            if (usedBaseNames.Add(candidate))
                return candidate;
        }
        return $"{baseName}-{Guid.NewGuid().ToString("N")[..4]}";
    }
}
