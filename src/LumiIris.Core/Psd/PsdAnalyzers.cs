using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LumiIris.Core.Imaging;

namespace LumiIris.Core.Psd;

public static class PsdLayerClassifier
{
    private static readonly string[] BackgroundKeywords =
    [
        "background", "背景", "白底", "底色", "底图", "背景板", "纸底", "画布底", "canvas", "matte"
    ];

    public static HashSet<string> FindBackgroundLayerIds(
        ParsedPsdDocument doc,
        string? psdPath = null,
        PsdBinaryParser? parser = null)
    {
        var leafLayers = doc.LayersTopToBottom
            .Where(l => !l.Node.IsGroup)
            .ToList();
        if (leafLayers.Count <= 1) return [];

        var docW = Math.Max(1, doc.Header.Width);
        var docH = Math.Max(1, doc.Header.Height);
        var result = new HashSet<string>();

        foreach (var layer in leafLayers)
        {
            var lower = layer.Node.Name.Trim().ToLowerInvariant();
            if (lower == "bg" || BackgroundKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal)))
                result.Add(layer.Node.Id);
        }

        var bottomMost = leafLayers.LastOrDefault();
        if (bottomMost != null && !result.Contains(bottomMost.Node.Id))
        {
            var lw = Math.Max(0, bottomMost.Node.BoundsRight - bottomMost.Node.BoundsLeft);
            var lh = Math.Max(0, bottomMost.Node.BoundsBottom - bottomMost.Node.BoundsTop);

            if (bottomMost.Extras.Adjustment is PsdAdjustmentSpec.SolidColorFill soco)
            {
                var coversCanvas = (lw == 0 && lh == 0) ||
                    (bottomMost.Node.BoundsLeft <= docW * 0.01f &&
                     bottomMost.Node.BoundsTop <= docH * 0.01f &&
                     bottomMost.Node.BoundsRight >= docW * 0.99f &&
                     bottomMost.Node.BoundsBottom >= docH * 0.99f);
                if (coversCanvas && IsNeutralStudioColor(soco.ColorSrgb))
                    result.Add(bottomMost.Node.Id);
            }
            else if (bottomMost.ChannelSlices.Count > 0 &&
                     psdPath != null &&
                     parser != null &&
                     File.Exists(psdPath))
            {
                var touchesAllEdges =
                    bottomMost.Node.BoundsLeft <= docW * 0.01f &&
                    bottomMost.Node.BoundsTop <= docH * 0.01f &&
                    bottomMost.Node.BoundsRight >= docW * 0.99f &&
                    bottomMost.Node.BoundsBottom >= docH * 0.99f;
                if (touchesAllEdges)
                {
                    try
                    {
                        var probe = parser.DecodeLayerRaster(psdPath, doc, bottomMost, 64);
                        if (IsSolidStudioBackdropProbe(probe))
                            result.Add(bottomMost.Node.Id);
                    }
                    catch
                    {
                        // Conservatively keep unnamed bottom raster layer if probe decoding fails
                    }
                }
            }
        }
        return result;
    }

    private static bool IsNeutralStudioColor(int rgb)
    {
        var r = (rgb >> 16) & 0xFF;
        var g = (rgb >> 8) & 0xFF;
        var b = rgb & 0xFF;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        return max - min <= 18 && (min >= 235 || max <= 25);
    }

    private static bool IsSolidStudioBackdropProbe(DecodedRaster? probe)
    {
        if (probe == null || probe.Width < 2 || probe.Height < 2 || probe.ArgbPixels.Length == 0)
            return false;

        int w = probe.Width, h = probe.Height;
        var px = probe.ArgbPixels;
        var total = px.Length;
        var opaqueCount = 0;
        var border = new List<int>(w * 2 + h * 2);

        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                var argb = px[row + x];
                if (((argb >> 24) & 0xFF) >= 245) opaqueCount++;
                if (x == 0 || x == w - 1 || y == 0 || y == h - 1)
                    border.Add(argb);
            }
        }

        if (opaqueCount < total * 0.96f || border.Count == 0)
            return false;

        var rs = border.Select(p => (p >> 16) & 0xFF).Order().ToArray();
        var gs = border.Select(p => (p >> 8) & 0xFF).Order().ToArray();
        var bs = border.Select(p => p & 0xFF).Order().ToArray();
        var mid = border.Count / 2;
        int medR = rs[mid], medG = gs[mid], medB = bs[mid];
        var chroma = Math.Max(medR, Math.Max(medG, medB)) - Math.Min(medR, Math.Min(medG, medB));
        if (chroma > 18) return false;

        var uniformCount = 0;
        foreach (var argb in px)
        {
            if (((argb >> 24) & 0xFF) < 245) continue;
            int r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
            var diff = Math.Max(Math.Abs(r - medR), Math.Max(Math.Abs(g - medG), Math.Abs(b - medB)));
            if (diff <= 14) uniformCount++;
        }
        return uniformCount >= total * 0.90f;
    }
}

public sealed class PsdColorVariantAnalyzer(PsdBinaryParser? parser = null)
{
    private readonly PsdBinaryParser _parser = parser ?? new PsdBinaryParser();

    private sealed record LayerProbe(
        ParsedPsdLayer Layer, int SwatchArgb,
        float MeanR, float MeanG, float MeanB, float HueDeg, float MeanSat,
        float ChromaticFraction, float CoverageFraction,
        int Left, int Top, int Right, int Bottom)
    {
        public int Width => Math.Max(1, Right - Left);
        public int Height => Math.Max(1, Bottom - Top);
        public float CenterX => (Left + Right) * 0.5f;
        public float CenterY => (Top + Bottom) * 0.5f;
    }

    public PsdColorVariantsAnalysis Analyze(string psdPath, ParsedPsdDocument doc)
    {
        var rasterLayers = doc.LayersTopToBottom.Where(l => !l.Node.IsGroup && l.ChannelSlices.Count > 0).ToList();
        if (rasterLayers.Count < 2) return new PsdColorVariantsAnalysis(Array.Empty<DetectedColorVariantLayer>());

        var docArea = Math.Max(1L, (long)doc.Header.Width * doc.Header.Height);
        var probes = new List<LayerProbe>(rasterLayers.Count);

        foreach (var layer in rasterLayers)
        {
            if (layer.Node.BoundsRight - layer.Node.BoundsLeft < 4 || layer.Node.BoundsBottom - layer.Node.BoundsTop < 4)
                continue;
            try
            {
                var raster = _parser.DecodeLayerRaster(psdPath, doc, layer, 64);
                if (raster != null && ProbeLayer(layer, raster, docArea) is { } p)
                    probes.Add(p);
            }
            catch { }
        }

        if (probes.Count < 2) return new PsdColorVariantsAnalysis(Array.Empty<DetectedColorVariantLayer>());

        var groupNameById = doc.LayersTopToBottom
            .Where(l => l.Node.IsGroup)
            .ToDictionary(l => l.Node.Id, l => l.Node.Name);

        var byParent = probes.GroupBy(p => p.Layer.Node.ParentGroupId ?? "");
        List<LayerProbe> bestCluster = [];
        string? bestParentName = null;

        foreach (var grp in byParent)
        {
            var siblings = grp.ToList();
            if (siblings.Count < 2) continue;
            groupNameById.TryGetValue(grp.Key, out var groupName);
            var inColorFolder = groupName != null && LooksLikeColorFolder(groupName);

            var nonStructural = siblings.Where(p =>
            {
                if (LooksLikeStructuralName(p.Layer.Node.Name)) return false;
                if (p.CoverageFraction > 0.90f && p.ChromaticFraction < 0.08f) return false;
                if (!inColorFolder && p.ChromaticFraction < 0.10f) return false;
                return true;
            }).ToList();

            if (nonStructural.Count < 2) continue;
            var overlapping = FindLargestOverlappingCluster(nonStructural);
            if (overlapping.Count < 2 || !HasDistinctColors(overlapping)) continue;

            // Prevent tiled multi-eye sheets (e.g. 15 visible non-overlapping color tiles plus
            // 2 hidden backup/draft layers that happen to overlap at one tile) from being misclassified
            // as stacked single-position color variants.
            if (!inColorFolder)
            {
                var overlapIds = overlapping.Select(p => p.Layer.Node.Id).ToHashSet(StringComparer.Ordinal);
                var visibleInCluster = overlapping.Count(p => p.Layer.Node.Visible);
                var visibleOutsideCluster = nonStructural.Count(p => !overlapIds.Contains(p.Layer.Node.Id) && p.Layer.Node.Visible);
                if (visibleInCluster == 0 && visibleOutsideCluster >= 2)
                    continue;
                if (visibleOutsideCluster >= 4 && visibleOutsideCluster > overlapping.Count)
                    continue;
            }

            if (overlapping.Count > bestCluster.Count)
            {
                bestCluster = overlapping;
                bestParentName = groupName;
            }
        }

        if (bestCluster.Count < 2) return new PsdColorVariantsAnalysis(Array.Empty<DetectedColorVariantLayer>());

        var result = bestCluster
            .Select(p => new DetectedColorVariantLayer(p.Layer.Node.Id, p.Layer.Node.Name, p.SwatchArgb, p.HueDeg, p.MeanSat))
            .ToList();
        return new PsdColorVariantsAnalysis(result, bestParentName);
    }

    private static LayerProbe? ProbeLayer(ParsedPsdLayer layer, DecodedRaster raster, long docArea)
    {
        int opaque = 0, chrom = 0;
        float sumW = 0, sR = 0, sG = 0, sB = 0, rR = 0, rG = 0, rB = 0, totalSat = 0;
        double sumCos = 0, sumSin = 0;

        foreach (var argb in raster.ArgbPixels)
        {
            var a = (argb >> 24) & 0xFF;
            if (a < 32) continue;
            opaque++;
            var r = (argb >> 16) & 0xFF;
            var g = (argb >> 8) & 0xFF;
            var b = argb & 0xFF;
            rR += r; rG += g; rB += b;

            var maxC = Math.Max(r, Math.Max(g, b));
            var minC = Math.Min(r, Math.Min(g, b));
            float delta = maxC - minC;
            var sat = maxC > 0 ? delta / maxC : 0f;
            var val = maxC / 255f;

            if (sat > 0.14f && val > 0.12f)
            {
                chrom++;
                var w = 0.25f + sat * 2.5f;
                sR += r * w; sG += g * w; sB += b * w;
                sumW += w;
                var hue = ComputeHueDeg(r, g, b, maxC, delta);
                var rad = hue * Math.PI / 180.0;
                sumCos += Math.Cos(rad) * w;
                sumSin += Math.Sin(rad) * w;
            }
            totalSat += sat;
        }

        if (opaque < 4) return null;
        var avgR = sumW > 0 ? sR / sumW : rR / opaque;
        var avgG = sumW > 0 ? sG / sumW : rG / opaque;
        var avgB = sumW > 0 ? sB / sumW : rB / opaque;
        var hueDeg = sumW > 0 ? (float)((Math.Atan2(sumSin, sumCos) * 180.0 / Math.PI + 360.0) % 360.0) : 0f;
        var lw = Math.Max(1L, layer.Node.BoundsRight - layer.Node.BoundsLeft);
        var lh = Math.Max(1L, layer.Node.BoundsBottom - layer.Node.BoundsTop);
        var swArgb = unchecked((int)0xFF000000) |
                     (Math.Clamp((int)MathF.Round(avgR), 0, 255) << 16) |
                     (Math.Clamp((int)MathF.Round(avgG), 0, 255) << 8) |
                     Math.Clamp((int)MathF.Round(avgB), 0, 255);

        return new LayerProbe(
            layer, swArgb, avgR, avgG, avgB, hueDeg,
            totalSat / opaque, (float)chrom / opaque, (float)(lw * lh) / docArea,
            layer.Node.BoundsLeft, layer.Node.BoundsTop, layer.Node.BoundsRight, layer.Node.BoundsBottom);
    }

    private static List<LayerProbe> FindLargestOverlappingCluster(List<LayerProbe> items)
    {
        List<LayerProbe> best = [];
        foreach (var a in items)
        {
            var areaA = (float)a.Width * a.Height;
            var cluster = items.Where(b =>
            {
                var ix0 = Math.Max(a.Left, b.Left);
                var iy0 = Math.Max(a.Top, b.Top);
                var ix1 = Math.Min(a.Right, b.Right);
                var iy1 = Math.Min(a.Bottom, b.Bottom);
                var inter = (float)Math.Max(0, ix1 - ix0) * Math.Max(0, iy1 - iy0);
                var union = areaA + (float)b.Width * b.Height - inter;
                var iou = union > 0 ? inter / union : 0f;
                var dxH = a.CenterX - b.CenterX;
                var dyH = a.CenterY - b.CenterY;
                var dist = MathF.Sqrt(dxH * dxH + dyH * dyH);
                return iou >= 0.25f || dist <= Math.Max(a.Width, a.Height) * 0.45f;
            }).ToList();
            if (cluster.Count > best.Count) best = cluster;
        }
        return best;
    }

    private static bool HasDistinctColors(List<LayerProbe> cluster)
    {
        for (var i = 0; i < cluster.Count; i++)
        for (var j = i + 1; j < cluster.Count; j++)
        {
            var a = cluster[i];
            var b = cluster[j];
            var rgbDist = MathF.Abs(a.MeanR - b.MeanR) + MathF.Abs(a.MeanG - b.MeanG) + MathF.Abs(a.MeanB - b.MeanB);
            var hueDiff = MathF.Abs(a.HueDeg - b.HueDeg);
            if (hueDiff > 180f) hueDiff = 360f - hueDiff;
            if (rgbDist >= 48f || (hueDiff >= 18f && Math.Min(a.MeanSat, b.MeanSat) >= 0.14f))
                return true;
        }
        return false;
    }

    internal static float ComputeHueDeg(int r, int g, int b, int maxC, float delta)
    {
        if (delta <= 0.001f) return 0f;
        var h = maxC == r ? 60f * (((g - b) / delta) % 6f)
              : maxC == g ? 60f * (((b - r) / delta) + 2f)
              : 60f * (((r - g) / delta) + 4f);
        return h < 0f ? h + 360f : h;
    }

    private static bool LooksLikeColorFolder(string name)
    {
        var n = name.ToLowerInvariant();
        return new[] { "色", "color", "iris", "虹膜", "瞳", "调色", "palette", "swatch" }.Any(k => n.Contains(k, StringComparison.Ordinal));
    }

    private static bool LooksLikeStructuralName(string name)
    {
        var n = name.ToLowerInvariant();
        return new[] { "watermark", "水印", "sample", "试看", "高光", "highlight", "light", "瞳孔", "pupil", "眼白", "sclera", "白底", "底色", "background", "背景", "shadow", "阴影", "线稿", "outline", "cut", "裁切" }
            .Any(k => n.Contains(k, StringComparison.Ordinal));
    }
}

public sealed class EyeAutoSplitAnalyzer
{
    private const int PatchSize = 20;
    private const float SimilarityThreshold = 0.87f;
    private const float MaxStrongDiffFraction = 0.12f;

    private sealed record ProxyComponent(int MinX, int MaxX, int MinY, int MaxY, int Area)
    {
        public int Width => Math.Max(1, MaxX - MinX + 1);
        public int Height => Math.Max(1, MaxY - MinY + 1);
        public float CenterX => (MinX + MaxX + 1) * 0.5f;
        public float CenterY => (MinY + MaxY + 1) * 0.5f;
    }

    private sealed record RegionFingerprint(
        int[] PatchPremulRgb,
        int BgR,
        int BgG,
        int BgB,
        float IrisR,
        float IrisG,
        float IrisB,
        float IrisHueDeg,
        float IrisSat);

    public EyeAutoSplitPlan Analyze(DecodedRaster raster)
    {
        var srcW = raster.Width;
        var srcH = raster.Height;
        var pixels = raster.ArgbPixels;
        if (srcW <= 1 || srcH <= 1 || pixels.Length < srcW * srcH)
            return SingleOrEmptyPlan(srcW, srcH, Array.Empty<DetectedEyeRegion>());

        var scale = Math.Min(1f, 1280f / Math.Max(srcW, srcH));
        var pw = Math.Max(1, (int)MathF.Round(srcW * scale));
        var ph = Math.Max(1, (int)MathF.Round(srcH * scale));
        var proxyPixels = new int[pw * ph];
        var proxyMaxAlpha = new int[pw * ph];
        var transparentCells = 0;

        for (var py = 0; py < ph; py++)
        {
            var sy0 = (py * srcH) / ph;
            var sy1 = Math.Clamp(((py + 1) * srcH) / ph, sy0 + 1, srcH);
            var cy = Math.Clamp((sy0 + sy1) / 2, 0, srcH - 1);
            var outOff = py * pw;
            for (var px = 0; px < pw; px++)
            {
                var sx0 = (px * srcW) / pw;
                var sx1 = Math.Clamp(((px + 1) * srcW) / pw, sx0 + 1, srcW);
                var cx = Math.Clamp((sx0 + sx1) / 2, 0, srcW - 1);
                var maxA = 0;
                var repArgb = pixels[cy * srcW + cx];
                for (var sy = sy0; sy < sy1; sy++)
                {
                    var rowOff = sy * srcW;
                    for (var sx = sx0; sx < sx1; sx++)
                    {
                        var argb = pixels[rowOff + sx];
                        var a = (argb >> 24) & 0xFF;
                        if (a > maxA) { maxA = a; repArgb = argb; }
                    }
                }
                proxyPixels[outOff + px] = repArgb;
                proxyMaxAlpha[outOff + px] = maxA;
                if (maxA < 20) transparentCells++;
            }
        }

        var usesAlphaMask = (float)transparentCells / (pw * ph) > 0.12f;
        var (bgR, bgG, bgB) = usesAlphaMask ? (255, 255, 255) : EstimateBorderBgColor(proxyPixels, pw, ph);

        var fg = new bool[pw * ph];
        if (usesAlphaMask)
        {
            for (var i = 0; i < fg.Length; i++)
                fg[i] = proxyMaxAlpha[i] >= 20;
        }
        else
        {
            // Flood-fill outer background (including soft neutral drop shadows) from all 4 borders
            // so internal white sclera / highlights inside each eyeball are never breached.
            var isOuterBg = ComputeOuterSolidBgMask(proxyPixels, proxyMaxAlpha, pw, ph, bgR, bgG, bgB);
            for (var i = 0; i < fg.Length; i++)
            {
                if (isOuterBg[i] || proxyMaxAlpha[i] < 20) continue;
                var argb = proxyPixels[i];
                var diff = MaxChannelDiff(argb, bgR, bgG, bgB);
                fg[i] = diff > 26;
            }
        }

        // Direct 4-connected extraction first so densely packed mega-sheets (2-4px gaps) never fuse;
        // only apply 3x3 closing dilation when <= 2 medium components exist (single/pair high-res eyes).
        var directRaw = ExtractConnectedComponents(fg, fg, pw, ph);
        List<ProxyComponent> raw;
        if (directRaw.Count(c => c.Width >= 8 && c.Height >= 8) <= 2)
        {
            var dilH = new bool[pw * ph];
            for (var y = 0; y < ph; y++)
            {
                var r = y * pw;
                for (var x = 0; x < pw; x++)
                    dilH[r + x] = (x > 0 && fg[r + x - 1]) || fg[r + x] || (x + 1 < pw && fg[r + x + 1]);
            }
            var connected = new bool[pw * ph];
            for (var y = 0; y < ph; y++)
            {
                var r = y * pw;
                var prev = y > 0 ? (y - 1) * pw : r;
                var next = y + 1 < ph ? (y + 1) * pw : r;
                for (var x = 0; x < pw; x++)
                    connected[r + x] = dilH[prev + x] || dilH[r + x] || dilH[next + x];
            }
            raw = ExtractConnectedComponents(connected, fg, pw, ph);
        }
        else
        {
            raw = directRaw;
        }

        var nonFrame = raw.Where(c => !((float)c.Width > pw * 0.88f && (float)c.Height > ph * 0.88f && (float)c.Area / (c.Width * c.Height) < 0.16f)).ToList();
        if (nonFrame.Count == 0) return SingleOrEmptyPlan(srcW, srcH, Array.Empty<DetectedEyeRegion>());

        var splitAdjusted = new List<ProxyComponent>(nonFrame.Count * 2);
        foreach (var comp in nonFrame) splitAdjusted.AddRange(SplitJoinedGridOrPairs(comp, fg, pw));

        var minProxyDim = Math.Max(6, (int)MathF.Round(Math.Min(pw, ph) * 0.011f));
        var plausible = splitAdjusted.Where(c =>
        {
            var asp = (float)Math.Max(c.Width, c.Height) / Math.Max(1, Math.Min(c.Width, c.Height));
            return c.Area >= 20 && c.Width >= minProxyDim && c.Height >= minProxyDim && asp <= 3.5f;
        }).ToList();
        if (plausible.Count == 0) return SingleOrEmptyPlan(srcW, srcH, Array.Empty<DetectedEyeRegion>());

        var circularPlausible = plausible
            .Where(c =>
            {
                var asp = (float)Math.Max(c.Width, c.Height) / Math.Max(1, Math.Min(c.Width, c.Height));
                var fill = (float)c.Area / Math.Max(1, c.Width * c.Height);
                return asp <= 1.85f && fill >= 0.25f;
            })
            .ToList();

        int maxDim;
        List<ProxyComponent> primaries;
        if (circularPlausible.Count >= 2)
        {
            var dims = circularPlausible.Select(c => Math.Max(c.Width, c.Height)).OrderBy(d => d).ToArray();
            var refDim = dims[(int)Math.Clamp(MathF.Floor((dims.Length - 1) * 0.75f), 0, dims.Length - 1)];
            maxDim = refDim;
            primaries = circularPlausible
                .Where(c =>
                {
                    var fill = (float)c.Area / Math.Max(1, c.Width * c.Height);
                    return fill >= 0.22f && Math.Max(c.Width, c.Height) >= Math.Max(4, (int)MathF.Round(refDim * 0.42f));
                })
                .ToList();
        }
        else
        {
            var maxArea = plausible.Max(c => c.Area);
            maxDim = plausible.Max(c => Math.Max(c.Width, c.Height));
            primaries = plausible.Where(c =>
                c.Area >= Math.Max(9, (int)MathF.Round(maxArea * 0.40f)) &&
                Math.Max(c.Width, c.Height) >= Math.Max(4, (int)MathF.Round(maxDim * 0.55f))).ToList();
        }
        if (primaries.Count == 0) primaries.Add(plausible.MaxBy(c => c.Area)!);

        var primarySet = new HashSet<ProxyComponent>(primaries);
        foreach (var part in splitAdjusted)
        {
            if (primarySet.Contains(part) || part.Area < 2) continue;
            var bestIdx = -1;
            var bestEdge = float.MaxValue;
            var bestCenter = float.MaxValue;
            for (var i = 0; i < primaries.Count; i++)
            {
                var p = primaries[i];
                float dx = Math.Max(0, Math.Max(p.MinX - part.MaxX, part.MinX - p.MaxX));
                float dy = Math.Max(0, Math.Max(p.MinY - part.MaxY, part.MinY - p.MaxY));
                var edge = MathF.Sqrt(dx * dx + dy * dy);
                float cdx = part.CenterX - p.CenterX, cdy = part.CenterY - p.CenterY;
                var cd = MathF.Sqrt(cdx * cdx + cdy * cdy);
                if (edge < bestEdge - 0.5f || (MathF.Abs(edge - bestEdge) <= 0.5f && cd < bestCenter))
                {
                    bestEdge = edge; bestCenter = cd; bestIdx = i;
                }
            }
            if (bestIdx >= 0 && bestEdge <= Math.Max(2f, maxDim * 0.25f))
            {
                var p = primaries[bestIdx];
                if (part.Area < p.Area * 0.35f)
                {
                    var mMinX = Math.Min(p.MinX, part.MinX);
                    var mMaxX = Math.Max(p.MaxX, part.MaxX);
                    var mMinY = Math.Min(p.MinY, part.MinY);
                    var mMaxY = Math.Max(p.MaxY, part.MaxY);
                    int mW = mMaxX - mMinX + 1, mH = mMaxY - mMinY + 1;
                    var mergedAspect = (float)Math.Max(mW, mH) / Math.Max(1, Math.Min(mW, mH));
                    if (mergedAspect <= 1.38f)
                        primaries[bestIdx] = new ProxyComponent(mMinX, mMaxX, mMinY, mMaxY, p.Area + part.Area);
                }
            }
        }

        if (primaries.Count <= 1)
        {
            var singleList = primaries.Count == 1
                ? BuildRegions([(primaries[0], 0, 0)], srcW, srcH, pw, ph)
                : Array.Empty<DetectedEyeRegion>();
            return SingleOrEmptyPlan(srcW, srcH, singleList);
        }

        var sorted = SortReadingOrder(primaries);
        var regions = BuildRegions(sorted, srcW, srcH, pw, ph);
        var fps = regions.Select(r => BuildFingerprint(raster, r, usesAlphaMask, bgR, bgG, bgB)).ToList();
        var outerFps = regions.Select(r => EyeColorFamilyMatcher.ExtractFromRaster(raster, r.BoundsLeft, r.BoundsTop, r.BoundsRight, r.BoundsBottom)).ToList();
        return BuildSplitPlan(srcW, srcH, regions, fps, outerFps);
    }

    public EyeAutoSplitPlan AnalyzePreSegmentedRasters(IReadOnlyList<DecodedRaster> rasters)
    {
        if (rasters.Count == 0) return SingleOrEmptyPlan(1, 1, Array.Empty<DetectedEyeRegion>());
        var regions = rasters.Select((r, idx) => new DetectedEyeRegion(
            idx, 0, 0, r.Width, r.Height, 0, 0, Math.Max(1, Math.Max(r.Width, r.Height)),
            r.Width * 0.5f, r.Height * 0.5f, r.Width * r.Height, idx / 2, idx % 2, r.Width, r.Height)).ToList();

        var fps = rasters.Select(r =>
        {
            var hasAlpha = r.ArgbPixels.Any(px => ((px >> 24) & 0xFF) < 32);
            var (bgR, bgG, bgB) = hasAlpha ? (255, 255, 255) : EstimateBorderBgColor(r.ArgbPixels, r.Width, r.Height);
            var reg = new DetectedEyeRegion(0, 0, 0, r.Width, r.Height, 0, 0, Math.Min(r.Width, r.Height), r.Width * 0.5f, r.Height * 0.5f, r.Width * r.Height, 0, 0);
            return BuildFingerprint(r, reg, hasAlpha, bgR, bgG, bgB);
        }).ToList();
        var outerFps = rasters.Select(r => EyeColorFamilyMatcher.ExtractFromRaster(r, 0, 0, r.Width, r.Height)).ToList();

        return BuildSplitPlan(rasters[0].Width, rasters[0].Height, regions, fps, outerFps);
    }

    public DecodedRaster ExtractCropRaster(DecodedRaster source, DetectedEyeRegion region)
    {
        var sl = Math.Clamp(region.CropLeft, 0, Math.Max(0, source.Width - 1));
        var st = Math.Clamp(region.CropTop, 0, Math.Max(0, source.Height - 1));
        var cw = Math.Clamp(region.EffectiveCropWidth, 1, Math.Max(1, source.Width - sl));
        var ch = Math.Clamp(region.EffectiveCropHeight, 1, Math.Max(1, source.Height - st));
        var side = Math.Max(1, Math.Max(cw, ch));
        var outPx = new int[side * side];
        var dx = (side - cw) / 2;
        var dy = (side - ch) / 2;
        for (var y = 0; y < ch; y++)
        {
            var sy = Math.Clamp(st + y, 0, source.Height - 1);
            Array.Copy(source.ArgbPixels, sy * source.Width + sl, outPx, (dy + y) * side + dx, Math.Min(cw, source.Width - sl));
        }
        return new DecodedRaster(side, side, outPx);
    }

    private static (int R, int G, int B) EstimateBorderBgColor(int[] pixels, int w, int h)
    {
        if (w <= 0 || h <= 0 || pixels.Length == 0) return (255, 255, 255);
        var rs = new List<int>(w * 2 + h * 2);
        var gs = new List<int>(w * 2 + h * 2);
        var bs = new List<int>(w * 2 + h * 2);

        void AddPx(int idx)
        {
            var p = pixels[idx];
            if (((p >> 24) & 0xFF) < 20) return;
            rs.Add((p >> 16) & 0xFF);
            gs.Add((p >> 8) & 0xFF);
            bs.Add(p & 0xFF);
        }

        for (var x = 0; x < w; x++) { AddPx(x); if (h > 1) AddPx((h - 1) * w + x); }
        for (var y = 1; y < h - 1; y++) { AddPx(y * w); if (w > 1) AddPx(y * w + w - 1); }

        if (rs.Count == 0) return (255, 255, 255);
        rs.Sort(); gs.Sort(); bs.Sort();
        var mid = rs.Count / 2;
        return (rs[mid], gs[mid], bs[mid]);
    }

    private static int MaxChannelDiff(int argb, int bgR, int bgG, int bgB)
    {
        var r = (argb >> 16) & 0xFF;
        var g = (argb >> 8) & 0xFF;
        var b = argb & 0xFF;
        return Math.Max(Math.Abs(r - bgR), Math.Max(Math.Abs(g - bgG), Math.Abs(b - bgB)));
    }

    private static bool IsBackgroundLikePixel(int argb, int alpha, int bgR, int bgG, int bgB)
    {
        if (alpha < 20) return true;
        var r = (argb >> 16) & 0xFF;
        var g = (argb >> 8) & 0xFF;
        var b = argb & 0xFF;
        var diff = Math.Max(Math.Abs(r - bgR), Math.Max(Math.Abs(g - bgG), Math.Abs(b - bgB)));
        if (diff <= 28) return true;
        if (diff > 42) return false;
        var maxC = Math.Max(r, Math.Max(g, b));
        var minC = Math.Min(r, Math.Min(g, b));
        var sat = maxC > 0 ? (maxC - minC) / (float)maxC : 0f;
        return sat <= 0.16f;
    }

    private static bool[] ComputeOuterSolidBgMask(int[] pixels, int[] maxAlpha, int w, int h, int bgR, int bgG, int bgB)
    {
        var isBg = new bool[w * h];
        var queue = new int[w * h];
        int head = 0, tail = 0;

        void TrySeed(int idx)
        {
            if (isBg[idx]) return;
            if (!IsBackgroundLikePixel(pixels[idx], maxAlpha[idx], bgR, bgG, bgB)) return;
            isBg[idx] = true;
            queue[tail++] = idx;
        }

        for (var x = 0; x < w; x++) { TrySeed(x); TrySeed((h - 1) * w + x); }
        for (var y = 1; y < h - 1; y++) { TrySeed(y * w); TrySeed(y * w + w - 1); }

        while (head < tail)
        {
            var cur = queue[head++];
            int x = cur % w, y = cur / w;
            if (x > 0) TrySeed(cur - 1);
            if (x + 1 < w) TrySeed(cur + 1);
            if (y > 0) TrySeed(cur - w);
            if (y + 1 < h) TrySeed(cur + w);
        }
        return isBg;
    }

    private static List<ProxyComponent> ExtractConnectedComponents(bool[] connected, bool[] fg, int pw, int ph)
    {
        var visited = new bool[pw * ph];
        var queue = new int[pw * ph];
        var res = new List<ProxyComponent>();
        for (var start = 0; start < connected.Length; start++)
        {
            if (!connected[start] || visited[start]) continue;
            int head = 0, tail = 0;
            queue[tail++] = start;
            visited[start] = true;
            int minX = pw, maxX = -1, minY = ph, maxY = -1, area = 0;
            while (head < tail)
            {
                var idx = queue[head++];
                int x = idx % pw, y = idx / pw;
                if (fg[idx])
                {
                    area++;
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
                if (x > 0) { var n = idx - 1; if (connected[n] && !visited[n]) { visited[n] = true; queue[tail++] = n; } }
                if (x + 1 < pw) { var n = idx + 1; if (connected[n] && !visited[n]) { visited[n] = true; queue[tail++] = n; } }
                if (y > 0) { var n = idx - pw; if (connected[n] && !visited[n]) { visited[n] = true; queue[tail++] = n; } }
                if (y + 1 < ph) { var n = idx + pw; if (connected[n] && !visited[n]) { visited[n] = true; queue[tail++] = n; } }
            }
            if (area > 0 && maxX >= minX && maxY >= minY) res.Add(new ProxyComponent(minX, maxX, minY, maxY, area));
        }
        return res;
    }

    private static List<ProxyComponent> SplitJoinedGridOrPairs(ProxyComponent comp, bool[] fg, int pw, int depth = 0)
    {
        if (depth >= 4) return [comp];
        int w = comp.Width, h = comp.Height;

        // Step 1: Split stacked rows along horizontal projection valleys
        if (h >= 24 && h > w * 1.45f)
        {
            var rows = new int[h];
            var peakY = 0;
            for (var dy = 0; dy < h; dy++)
            {
                var c = 0;
                var rowOff = (comp.MinY + dy) * pw;
                for (var x = comp.MinX; x <= comp.MaxX; x++)
                    if (fg[rowOff + x]) c++;
                rows[dy] = c;
                if (c > peakY) peakY = c;
            }

            var valleysY = FindProjectionValleys(rows, h, peakY, minSegLen: 12);
            if (valleysY.Count > 0)
            {
                var rowSlices = SliceAlongHorizontalValleys(comp, valleysY, fg, pw);
                if (rowSlices.Count > 1)
                {
                    var results = new List<ProxyComponent>(rowSlices.Count * 2);
                    foreach (var rs in rowSlices)
                        results.AddRange(SplitJoinedGridOrPairs(rs, fg, pw, depth + 1));
                    return results;
                }
            }
        }

        // Step 2: Split multi-eye rows/chains horizontally along vertical projection valleys
        if (w >= 24 && w > h * 1.45f)
        {
            var cols = new int[w];
            var peakX = 0;
            for (var dx = 0; dx < w; dx++)
            {
                var c = 0;
                for (var y = comp.MinY; y <= comp.MaxY; y++)
                    if (fg[y * pw + comp.MinX + dx]) c++;
                cols[dx] = c;
                if (c > peakX) peakX = c;
            }

            var minColSep = Math.Max(10, (int)MathF.Round(h * 0.65f));
            var valleysX = FindProjectionValleys(cols, w, peakX, minColSep);
            if (valleysX.Count > 0)
            {
                var colSlices = SliceAlongVerticalValleys(comp, valleysX, fg, pw);
                if (colSlices.Count > 1)
                {
                    var maxSliceArea = colSlices.Max(s => s.Area);
                    var validGrid = colSlices.All(s =>
                    {
                        var asp = (float)Math.Max(s.Width, s.Height) / Math.Max(1, Math.Min(s.Width, s.Height));
                        return s.Width >= 8 && s.Height >= 8 && s.Area >= maxSliceArea * 0.35f && asp <= 1.85f;
                    });
                    if (validGrid)
                        return colSlices;
                }
            }

            // Fallback single-valley symmetric 2-eye split
            int s0 = (int)MathF.Round(w * 0.34f), s1 = (int)MathF.Round(w * 0.66f);
            int minDx = -1, minC = int.MaxValue;
            for (var dx = s0; dx <= s1; dx++) if (cols[dx] < minC) { minC = cols[dx]; minDx = dx; }
            if (minDx > 0 && minDx < w - 1 && minC <= Math.Max(1, (int)MathF.Round(peakX * 0.25f)))
            {
                var sx = comp.MinX + minDx;
                var l = TighterSubBounds(fg, pw, comp.MinX, sx - 1, comp.MinY, comp.MaxY);
                var r = TighterSubBounds(fg, pw, sx + 1, comp.MaxX, comp.MinY, comp.MaxY);
                if (l != null && r != null && IsSymmetricPairHalves(l, r)) return [l, r];
            }
        }
        else if (h > w * 1.68f && h >= 24)
        {
            var rows = new int[h]; var peak = 0;
            for (var dy = 0; dy < h; dy++)
            {
                var c = 0;
                for (var x = comp.MinX; x <= comp.MaxX; x++) if (fg[(comp.MinY + dy) * pw + x]) c++;
                rows[dy] = c; if (c > peak) peak = c;
            }
            int s0 = (int)MathF.Round(h * 0.34f), s1 = (int)MathF.Round(h * 0.66f);
            int minDy = -1, minC = int.MaxValue;
            for (var dy = s0; dy <= s1; dy++) if (rows[dy] < minC) { minC = rows[dy]; minDy = dy; }
            if (minDy > 0 && minDy < h - 1 && minC <= Math.Max(1, (int)MathF.Round(peak * 0.25f)))
            {
                var sy = comp.MinY + minDy;
                var t = TighterSubBounds(fg, pw, comp.MinX, comp.MaxX, comp.MinY, sy - 1);
                var b = TighterSubBounds(fg, pw, comp.MinX, comp.MaxX, sy + 1, comp.MaxY);
                if (t != null && b != null && IsSymmetricPairHalves(t, b)) return [t, b];
            }
        }
        return [comp];
    }

    private static List<int> FindProjectionValleys(int[] proj, int len, int peak, int minSegLen)
    {
        var valleys = new List<int>();
        if (peak <= 0 || len < minSegLen * 2) return valleys;
        var thresh = Math.Max(1, (int)MathF.Round(peak * 0.25f));
        var i = minSegLen;
        while (i <= len - minSegLen)
        {
            if (proj[i] > thresh) { i++; continue; }
            var runStart = i;
            var bestPos = i;
            var bestVal = proj[i];
            while (i <= len - minSegLen && proj[i] <= thresh)
            {
                if (proj[i] < bestVal) { bestVal = proj[i]; bestPos = i; }
                i++;
            }
            var prevAnchor = valleys.Count > 0 ? valleys[^1] : 0;
            if (bestPos - prevAnchor >= minSegLen && (len - 1 - bestPos) >= minSegLen)
                valleys.Add(bestPos);
            i = Math.Max(i + 1, runStart + minSegLen);
        }
        return valleys;
    }

    private static List<ProxyComponent> SliceAlongHorizontalValleys(ProxyComponent comp, List<int> valleysY, bool[] fg, int pw)
    {
        var slices = new List<ProxyComponent>(valleysY.Count + 1);
        var startY = comp.MinY;
        foreach (var vy in valleysY)
        {
            var splitY = comp.MinY + vy;
            if (splitY - 1 >= startY)
            {
                var sub = TighterSubBounds(fg, pw, comp.MinX, comp.MaxX, startY, splitY - 1);
                if (sub != null) slices.Add(sub);
            }
            startY = splitY + 1;
        }
        if (startY <= comp.MaxY)
        {
            var tail = TighterSubBounds(fg, pw, comp.MinX, comp.MaxX, startY, comp.MaxY);
            if (tail != null) slices.Add(tail);
        }
        return slices;
    }

    private static List<ProxyComponent> SliceAlongVerticalValleys(ProxyComponent comp, List<int> valleysX, bool[] fg, int pw)
    {
        var slices = new List<ProxyComponent>(valleysX.Count + 1);
        var startX = comp.MinX;
        foreach (var vx in valleysX)
        {
            var splitX = comp.MinX + vx;
            if (splitX - 1 >= startX)
            {
                var sub = TighterSubBounds(fg, pw, startX, splitX - 1, comp.MinY, comp.MaxY);
                if (sub != null) slices.Add(sub);
            }
            startX = splitX + 1;
        }
        if (startX <= comp.MaxX)
        {
            var tail = TighterSubBounds(fg, pw, startX, comp.MaxX, comp.MinY, comp.MaxY);
            if (tail != null) slices.Add(tail);
        }
        return slices;
    }

    private static bool IsSymmetricPairHalves(ProxyComponent a, ProxyComponent b)
    {
        var areaR = (float)Math.Min(a.Area, b.Area) / Math.Max(1, Math.Max(a.Area, b.Area));
        var wR = (float)Math.Min(a.Width, b.Width) / Math.Max(1, Math.Max(a.Width, b.Width));
        var hR = (float)Math.Min(a.Height, b.Height) / Math.Max(1, Math.Max(a.Height, b.Height));
        var aspA = (float)Math.Max(a.Width, a.Height) / Math.Max(1, Math.Min(a.Width, a.Height));
        var aspB = (float)Math.Max(b.Width, b.Height) / Math.Max(1, Math.Min(b.Width, b.Height));
        return areaR >= 0.56f && wR >= 0.65f && hR >= 0.65f && aspA <= 1.55f && aspB <= 1.55f;
    }

    private static ProxyComponent? TighterSubBounds(bool[] fg, int pw, int x0, int x1, int y0, int y1)
    {
        int w = Math.Max(1, x1 - x0 + 1), h = Math.Max(1, y1 - y0 + 1);
        var cols = new int[w]; var rows = new int[h]; int area = 0;
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
            if (fg[y * pw + x]) { area++; cols[x - x0]++; rows[y - y0]++; }
        if (area <= 0) return null;
        int minCol = Math.Max(1, (int)MathF.Round(cols.Max() * 0.18f));
        int minRow = Math.Max(1, (int)MathF.Round(rows.Max() * 0.18f));
        int minX = x0, maxX = x1, minY = y0, maxY = y1;
        while (minX < x1 && cols[minX - x0] < minCol) minX++;
        while (maxX > minX && cols[maxX - x0] < minCol) maxX--;
        while (minY < y1 && rows[minY - y0] < minRow) minY++;
        while (maxY > minY && rows[maxY - y0] < minRow) maxY--;
        var trimmedArea = 0;
        for (var y = minY; y <= maxY; y++)
        for (var x = minX; x <= maxX; x++) if (fg[y * pw + x]) trimmedArea++;
        return trimmedArea > 0 && maxX >= minX && maxY >= minY ? new ProxyComponent(minX, maxX, minY, maxY, trimmedArea) : null;
    }

    private static List<(ProxyComponent Comp, int Row, int Col)> SortReadingOrder(List<ProxyComponent> items)
    {
        // Build local contiguous horizontal chains so staggered catalog sub-blocks never cross-pair across blocks
        var chains = new List<List<ProxyComponent>>();
        foreach (var c in items.OrderBy(i => i.CenterX).ThenBy(i => i.CenterY))
        {
            List<ProxyComponent>? bestChain = null;
            var bestScore = float.MaxValue;
            foreach (var ch in chains)
            {
                var last = ch[^1];
                var dy = MathF.Abs(c.CenterY - last.CenterY);
                var avgH = (c.Height + last.Height) * 0.5f;
                var gapX = c.MinX - last.MaxX;
                var avgW = (c.Width + last.Width) * 0.5f;
                if (dy <= avgH * 0.42f && gapX >= -2f && gapX <= avgW * 1.15f)
                {
                    var score = dy * 2f + Math.Max(0f, gapX);
                    if (score < bestScore) { bestScore = score; bestChain = ch; }
                }
            }
            if (bestChain != null) bestChain.Add(c);
            else chains.Add([c]);
        }

        var orderedChains = chains
            .OrderBy(ch => ch[0].CenterY)
            .ThenBy(ch => ch[0].CenterX)
            .ToList();
        var ordered = new List<(ProxyComponent, int, int)>(items.Count);
        for (var r = 0; r < orderedChains.Count; r++)
        {
            var row = orderedChains[r];
            for (var col = 0; col < row.Count; col++)
                ordered.Add((row[col], r, col));
        }
        return ordered;
    }

    private static IReadOnlyList<DetectedEyeRegion> BuildRegions(
        IReadOnlyList<(ProxyComponent Comp, int Row, int Col)> ordered, int srcW, int srcH, int pw, int ph)
    {
        var sxScale = (float)srcW / pw;
        var syScale = (float)srcH / ph;
        var areaScale = sxScale * syScale;

        var boxes = ordered.Select((entry, idx) =>
        {
            var c = entry.Comp;
            var l = Math.Clamp((int)MathF.Round(c.MinX * sxScale), 0, srcW - 1);
            var t = Math.Clamp((int)MathF.Round(c.MinY * syScale), 0, srcH - 1);
            var r = Math.Clamp((int)MathF.Round((c.MaxX + 1) * sxScale), l + 1, srcW);
            var b = Math.Clamp((int)MathF.Round((c.MaxY + 1) * syScale), t + 1, srcH);
            return (Idx: idx, L: l, T: t, R: r, B: b, Row: entry.Row, Col: entry.Col, Area: (int)MathF.Round(c.Area * areaScale));
        }).ToList();

        return boxes.Select(box =>
        {
            int bw = box.R - box.L, bh = box.B - box.T;
            var padX = Math.Max((int)MathF.Round(bw * 0.10f), 2);
            var padY = Math.Max((int)MathF.Round(bh * 0.10f), 2);
            int cropL = Math.Max(0, box.L - padX), cropT = Math.Max(0, box.T - padY);
            int cropR = Math.Min(srcW, box.R + padX), cropB = Math.Min(srcH, box.B + padY);
            foreach (var o in boxes)
            {
                if (o.Idx == box.Idx) continue;
                if (cropB > o.T && cropT < o.B)
                {
                    if (o.R <= box.L) cropL = Math.Max(cropL, (o.R + box.L) / 2);
                    if (o.L >= box.R) cropR = Math.Min(cropR, (box.R + o.L + 1) / 2);
                }
                if (cropR > o.L && cropL < o.R)
                {
                    if (o.B <= box.T) cropT = Math.Max(cropT, (o.B + box.T) / 2);
                    if (o.T >= box.B) cropB = Math.Min(cropB, (box.B + o.T + 1) / 2);
                }
            }
            cropL = Math.Min(cropL, box.L); cropT = Math.Min(cropT, box.T);
            cropR = Math.Min(srcW, Math.Max(cropR, box.R)); cropB = Math.Min(srcH, Math.Max(cropB, box.B));
            int cropW = Math.Max(1, cropR - cropL), cropH = Math.Max(1, cropB - cropT);
            return new DetectedEyeRegion(
                box.Idx, box.L, box.T, box.R, box.B, cropL, cropT, Math.Max(cropW, cropH),
                (box.L + box.R) * 0.5f, (box.T + box.B) * 0.5f, box.Area, box.Row, box.Col, cropW, cropH);
        }).ToList();
    }

    private static RegionFingerprint BuildFingerprint(DecodedRaster raster, DetectedEyeRegion region, bool usesAlpha, int bgR, int bgG, int bgB)
    {
        var patch = new int[PatchSize * PatchSize * 3];
        var bw = Math.Max(1, region.BoundsRight - region.BoundsLeft);
        var bh = Math.Max(1, region.BoundsBottom - region.BoundsTop);
        var k = 0;
        double sumR = 0, sumG = 0, sumB = 0;
        var irisCount = 0;
        double fallbackR = 0, fallbackG = 0, fallbackB = 0;
        var fallbackCount = 0;

        for (var py = 0; py < PatchSize; py++)
        {
            var sy = Math.Clamp((int)(region.BoundsTop + ((py + 0.5f) / PatchSize) * bh), 0, raster.Height - 1);
            var rowOff = sy * raster.Width;
            var ny = ((py + 0.5f) / PatchSize - 0.5f) * 2f;
            for (var px = 0; px < PatchSize; px++)
            {
                var sx = Math.Clamp((int)(region.BoundsLeft + ((px + 0.5f) / PatchSize) * bw), 0, raster.Width - 1);
                var argb = raster.ArgbPixels[rowOff + sx];
                var a = ((argb >> 24) & 0xFF) / 255f;
                int rr = (argb >> 16) & 0xFF, gg = (argb >> 8) & 0xFF, bb = argb & 0xFF;
                int pr = Math.Clamp((int)MathF.Round(rr * a + bgR * (1f - a)), 0, 255);
                int pg = Math.Clamp((int)MathF.Round(gg * a + bgG * (1f - a)), 0, 255);
                int pb = Math.Clamp((int)MathF.Round(bb * a + bgB * (1f - a)), 0, 255);
                patch[k++] = pr;
                patch[k++] = pg;
                patch[k++] = pb;

                var nx = ((px + 0.5f) / PatchSize - 0.5f) * 2f;
                var rNorm = MathF.Sqrt(nx * nx + ny * ny);
                var isBg = usesAlpha
                    ? a < 0.25f
                    : Math.Max(Math.Abs(pr - bgR), Math.Max(Math.Abs(pg - bgG), Math.Abs(pb - bgB))) <= 20;
                if (!isBg)
                {
                    fallbackR += pr; fallbackG += pg; fallbackB += pb; fallbackCount++;
                    if (rNorm >= 0.22f && rNorm <= 0.82f)
                    {
                        sumR += pr; sumG += pg; sumB += pb; irisCount++;
                    }
                }
            }
        }

        float irisR, irisG, irisB;
        if (irisCount > 0)
        {
            irisR = (float)(sumR / irisCount);
            irisG = (float)(sumG / irisCount);
            irisB = (float)(sumB / irisCount);
        }
        else if (fallbackCount > 0)
        {
            irisR = (float)(fallbackR / fallbackCount);
            irisG = (float)(fallbackG / fallbackCount);
            irisB = (float)(fallbackB / fallbackCount);
        }
        else
        {
            irisR = bgR; irisG = bgG; irisB = bgB;
        }

        int ir = Math.Clamp((int)MathF.Round(irisR), 0, 255);
        int ig = Math.Clamp((int)MathF.Round(irisG), 0, 255);
        int ib = Math.Clamp((int)MathF.Round(irisB), 0, 255);
        int maxC = Math.Max(ir, Math.Max(ig, ib));
        int minC = Math.Min(ir, Math.Min(ig, ib));
        float delta = maxC - minC;
        float irisSat = maxC > 0 ? delta / maxC : 0f;
        float irisHue = PsdColorVariantAnalyzer.ComputeHueDeg(ir, ig, ib, maxC, delta);

        return usesAlpha
            ? new RegionFingerprint(patch, 255, 255, 255, irisR, irisG, irisB, irisHue, irisSat)
            : new RegionFingerprint(patch, bgR, bgG, bgB, irisR, irisG, irisB, irisHue, irisSat);
    }

    private static (float MeanSim, float StrongDiffFraction) ComputeMatchScore(RegionFingerprint a, RegionFingerprint b, bool mirrorB)
    {
        float weightedDiff = 0, activeWeight = 0;
        int activeCount = 0, strongDiffCount = 0;
        for (var y = 0; y < PatchSize; y++)
        for (var x = 0; x < PatchSize; x++)
        {
            var idxA = (y * PatchSize + x) * 3;
            var idxB = (y * PatchSize + (mirrorB ? (PatchSize - 1 - x) : x)) * 3;
            int ar = a.PatchPremulRgb[idxA], ag = a.PatchPremulRgb[idxA + 1], ab = a.PatchPremulRgb[idxA + 2];
            int br = b.PatchPremulRgb[idxB], bg = b.PatchPremulRgb[idxB + 1], bb = b.PatchPremulRgb[idxB + 2];
            var fg = Math.Max(
                Math.Max(Math.Abs(ar - a.BgR), Math.Max(Math.Abs(ag - a.BgG), Math.Abs(ab - a.BgB))),
                Math.Max(Math.Abs(br - b.BgR), Math.Max(Math.Abs(bg - b.BgG), Math.Abs(bb - b.BgB)))) > 20;
            var w = fg ? 1f : 0.1f;
            if (fg)
            {
                activeCount++;
                if (Math.Max(Math.Abs(ar - br), Math.Max(Math.Abs(ag - bg), Math.Abs(ab - bb))) > 44) strongDiffCount++;
            }
            weightedDiff += (Math.Abs(ar - br) + Math.Abs(ag - bg) + Math.Abs(ab - bb)) / (3f * 255f) * w;
            activeWeight += w;
        }
        return (activeWeight <= 0 ? 1f : Math.Clamp(1f - weightedDiff / activeWeight, 0f, 1f),
                activeCount <= 0 ? 0f : (float)strongDiffCount / activeCount);
    }

    private static bool IsSameEyeDesign(IReadOnlyList<RegionFingerprint> fps, int idxA, int idxB)
    {
        var a = fps[idxA];
        var b = fps[idxB];
        var irisRgbDiff = MathF.Abs(a.IrisR - b.IrisR) + MathF.Abs(a.IrisG - b.IrisG) + MathF.Abs(a.IrisB - b.IrisB);
        var irisHueDiff = MathF.Abs(a.IrisHueDeg - b.IrisHueDeg);
        if (irisHueDiff > 180f) irisHueDiff = 360f - irisHueDiff;
        if (irisRgbDiff >= 22f || (irisHueDiff >= 12f && Math.Min(a.IrisSat, b.IrisSat) >= 0.10f))
            return false;

        var d = ComputeMatchScore(a, b, false);
        if (d.MeanSim >= SimilarityThreshold && d.StrongDiffFraction <= MaxStrongDiffFraction) return true;
        var m = ComputeMatchScore(a, b, true);
        return m.MeanSim >= SimilarityThreshold && m.StrongDiffFraction <= MaxStrongDiffFraction;
    }

    private static List<int> GreedyDeduplicate(IReadOnlyList<int> indices, IReadOnlyList<RegionFingerprint> fps)
    {
        var kept = new List<int>();
        foreach (var idx in indices)
            if (!kept.Any(rep => IsSameEyeDesign(fps, rep, idx))) kept.Add(idx);
        return kept;
    }

    private static bool IsSamePairDesign(IReadOnlyList<RegionFingerprint> fps, (int L, int R) a, (int L, int R) b) =>
        (IsSameEyeDesign(fps, a.L, b.L) && IsSameEyeDesign(fps, a.R, b.R)) ||
        (IsSameEyeDesign(fps, a.L, b.R) && IsSameEyeDesign(fps, a.R, b.L));

    private static List<(int Left, int Right)> GroupPairsByRow(IReadOnlyList<DetectedEyeRegion> regions)
    {
        var pairs = new List<(int, int)>();
        foreach (var row in regions.GroupBy(r => r.RowIndex).OrderBy(g => g.Key))
        {
            var items = row.OrderBy(r => r.ColIndex).ToList();
            for (var i = 0; i + 1 < items.Count; i += 2)
                pairs.Add((items[i].Index, items[i + 1].Index));
        }

        if (pairs.Count == 0 && regions.Count >= 2 && regions.Count % 2 == 0)
        {
            for (var i = 0; i + 1 < regions.Count; i += 2)
                pairs.Add((regions[i].Index, regions[i + 1].Index));
        }
        return pairs;
    }

    private static EyeAutoSplitPlan BuildSplitPlan(
        int srcW,
        int srcH,
        IReadOnlyList<DetectedEyeRegion> regions,
        IReadOnlyList<RegionFingerprint> fps,
        IReadOnlyList<OuterIrisFingerprint> outerFps)
    {
        var all = Enumerable.Range(0, regions.Count).ToList();
        return regions.Count switch
        {
            0 or 1 => SingleOrEmptyPlan(srcW, srcH, regions),
            2 => BuildTwoRegionPlan(srcW, srcH, regions, fps, all),
            4 => BuildFourRegionPlan(srcW, srcH, regions, fps, outerFps, all),
            _ => BuildGenericGridPlan(srcW, srcH, regions, fps, outerFps, all)
        };
    }

    private static EyeAutoSplitPlan BuildTwoRegionPlan(int w, int h, IReadOnlyList<DetectedEyeRegion> regions, IReadOnlyList<RegionFingerprint> fps, List<int> all)
    {
        var sym = IsSameEyeDesign(fps, 0, 1);
        var pairs = new[] { (0, 1) };
        return sym
            ? new(w, h, EyeSheetTopology.ONE_PAIR_SYMMETRIC, regions, [0], [0, 1], all, pairs, pairs,
                "检测到 1 对（2 颗）同款眼珠", "自动按【左+右成对】绑定为 1 对，铺满整页排布时左右两眼始终两两相伴。")
            : new(w, h, EyeSheetTopology.ONE_PAIR_ASYMMETRIC, regions, [0, 1], [0, 1], all, pairs, pairs,
                "检测到 1 对（2 颗）左/右独立高光对眼", "自动将左眼与右眼绑定为 1 对（保留各自高光细节，铺满整页两两成对印刷）。");
    }

    private static EyeAutoSplitPlan BuildFourRegionPlan(
        int w,
        int h,
        IReadOnlyList<DetectedEyeRegion> regions,
        IReadOnlyList<RegionFingerprint> fps,
        IReadOnlyList<OuterIrisFingerprint> outerFps,
        List<int> all)
    {
        var rowPairs = GroupPairsByRow(regions);
        var pairs = rowPairs.Count >= 2 ? rowPairs.ToArray() : [(0, 1), (2, 3)];
        if (IsSamePairDesign(fps, pairs[0], pairs[1]))
        {
            var rec = IsSameEyeDesign(fps, pairs[0].Left, pairs[0].Right) ? new[] { pairs[0].Left } : new[] { pairs[0].Left, pairs[0].Right };
            return new(w, h, EyeSheetTopology.TWO_PAIRS_IDENTICAL, regions, rec, [0, 1], all, pairs, [pairs[0]],
                "检测到 2 对（4 颗）重复眼珠 · 已去重折合为 1 对",
                "检测到 2 对重复对眼（#1+#2 与 #3+#4 同款），推荐去重折合为 1 对；亦可保留 2 对各自两两成对。");
        }
        var rec1 = IsSameEyeDesign(fps, pairs[0].Left, pairs[0].Right) ? new[] { pairs[0].Left } : new[] { pairs[0].Left, pairs[0].Right };
        var rec2 = IsSameEyeDesign(fps, pairs[1].Left, pairs[1].Right) ? new[] { pairs[1].Left } : new[] { pairs[1].Left, pairs[1].Right };
        var recDistinct = GreedyDeduplicate(rec1.Concat(rec2).ToList(), fps);
        var (orderedPairs, orderedDeduped, famIndices, swatchArgbs, famCount) =
            AnalyzeAndGroupPairColorFamilies(regions, outerFps, pairs, pairs);
        var detail = famCount > 0
            ? "检测到同色双款对眼（如无爱心/有爱心），已自动绑定为同色小组，在「同色分块避让」时将紧挨排在一起。"
            : "已按行分组绑定为第 1 对（#1+#2）与第 2 对（#3+#4），两两成对并默认铺满整页。";
        return new(w, h, EyeSheetTopology.TWO_PAIRS_DISTINCT, regions, recDistinct, [0, 1], all,
            orderedPairs, orderedDeduped,
            "检测到 2 对（4 颗）眼珠 · 已自动两两成对",
            detail,
            famCount > 0 ? famIndices : null,
            swatchArgbs);
    }

    private static bool IsNearIdenticalCatalogPair(IReadOnlyList<RegionFingerprint> fps, (int L, int R) a, (int L, int R) b)
    {
        static bool ExactEye(IReadOnlyList<RegionFingerprint> fpList, int idxA, int idxB)
        {
            var fa = fpList[idxA];
            var fb = fpList[idxB];
            var rgbDiff = MathF.Abs(fa.IrisR - fb.IrisR) + MathF.Abs(fa.IrisG - fb.IrisG) + MathF.Abs(fa.IrisB - fb.IrisB);
            if (rgbDiff >= 5f) return false;
            var sc = ComputeMatchScore(fa, fb, false);
            return sc.MeanSim >= 0.985f && sc.StrongDiffFraction == 0f;
        }
        return ExactEye(fps, a.L, b.L) && ExactEye(fps, a.R, b.R);
    }

    private static EyeAutoSplitPlan BuildGenericGridPlan(
        int w,
        int h,
        IReadOnlyList<DetectedEyeRegion> regions,
        IReadOnlyList<RegionFingerprint> fps,
        IReadOnlyList<OuterIrisFingerprint> outerFps,
        List<int> all)
    {
        var rec = GreedyDeduplicate(all, fps);
        var pairs = GroupPairsByRow(regions);
        var deduped = new List<(int, int)>();
        var isCatalogSheet = pairs.Count >= 3;
        foreach (var p in pairs)
        {
            var isDup = isCatalogSheet
                ? deduped.Any(e => IsNearIdenticalCatalogPair(fps, e, p))
                : deduped.Any(e => IsSamePairDesign(fps, e, p));
            if (!isDup) deduped.Add(p);
        }

        // Guard against subpixel rounding dropping a single item inside a uniform multi-row grid (e.g. 6, 6, 5, 6):
        // if multiple rows originally shared an identical pair count >= 2, deduplication must either collapse rows
        // cleanly or keep uniform per-row counts rather than dropping 1 middle item.
        if (isCatalogSheet && deduped.Count < pairs.Count)
        {
            var rawRowCounts = pairs
                .GroupBy(p => regions[p.Item1].RowIndex)
                .Select(g => (Row: g.Key, Count: g.Count()))
                .ToList();
            if (rawRowCounts.Count >= 3 && rawRowCounts.All(r => r.Count >= 2 && r.Count == rawRowCounts[0].Count))
            {
                var dedupSet = deduped.ToHashSet();
                var keptPerRow = rawRowCounts.Select(r => pairs.Count(p => regions[p.Item1].RowIndex == r.Row && dedupSet.Contains(p))).ToList();
                var hasMixedDrop = keptPerRow.Any(c => c > 1 && c < rawRowCounts[0].Count);
                if (hasMixedDrop)
                    deduped = pairs.ToList();
            }
        }

        var (orderedPairs, orderedDeduped, famIndices, swatchArgbs, famCount) =
            AnalyzeAndGroupPairColorFamilies(regions, outerFps, pairs, deduped);

        var summaryDetail = orderedDeduped.Count > 0
            ? (famCount > 0
                ? $"检测到 {famCount} 组同色双款/多款（共 {orderedDeduped.Count} 对），已自动按同色相邻排序并绑定同色小组。"
                : $"已按子区域智能配对为 {orderedDeduped.Count} 对（完整保留不同颜色与款式），或切换下方按单颗拆开导入。")
            : $"已按视觉特征智能去重为 {rec.Count} 款独立眼珠，也可全部拆开导入。";

        return new(w, h, EyeSheetTopology.MULTI_EYE_GRID, regions, rec,
            regions.Count >= 2 ? [0, 1] : rec, all, orderedPairs, orderedDeduped,
            orderedPairs.Count > 0 ? $"检测到 {orderedPairs.Count} 对（{regions.Count} 颗）眼珠" : $"检测到 {regions.Count} 颗独立眼珠",
            summaryDetail,
            famCount > 0 ? famIndices : null,
            swatchArgbs);
    }

    private static (
        IReadOnlyList<(int Left, int Right)> OrderedPairs,
        IReadOnlyList<(int Left, int Right)> OrderedDeduped,
        IReadOnlyList<int> PairColorFamilyIndices,
        IReadOnlyList<int> PairSwatchArgbs,
        int FamilyCount)
        AnalyzeAndGroupPairColorFamilies(
            IReadOnlyList<DetectedEyeRegion> regions,
            IReadOnlyList<OuterIrisFingerprint> outerFps,
            IReadOnlyList<(int Left, int Right)> pairs,
            IReadOnlyList<(int Left, int Right)> deduped)
    {
        if (pairs.Count == 0)
            return (pairs, deduped, Array.Empty<int>(), Array.Empty<int>(), 0);

        var defaultSwatches = pairs.Select(p => outerFps[p.Left].SwatchArgb).ToList();
        if (deduped.Count < 2 || deduped.Count > 60)
            return (pairs, deduped, new int[pairs.Count], defaultSwatches, 0);

        var m = deduped.Count;
        var parent = Enumerable.Range(0, m).ToArray();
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

        float PairCenterX((int Left, int Right) p) => (regions[p.Left].CenterX + regions[p.Right].CenterX) * 0.5f;
        float PairWidth((int Left, int Right) p) => Math.Max(1f, Math.Max(regions[p.Left].BoundsRight, regions[p.Right].BoundsRight) - Math.Min(regions[p.Left].BoundsLeft, regions[p.Right].BoundsLeft));
        int PairRow((int Left, int Right) p) => regions[p.Left].RowIndex;

        var avgPairW = deduped.Average(PairWidth);
        var requireDistinctInner = m > 40;
        var verticalMatched = 0;

        // Pass 1: Vertically aligned same-color variants in consecutive rows (e.g. 2x2 color blocks: top plain, bottom heart)
        for (var i = 0; i < m; i++)
        {
            var rowA = PairRow(deduped[i]);
            var cxA = PairCenterX(deduped[i]);
            var fpA = outerFps[deduped[i].Left];
            var bestJ = -1;
            var bestDist = float.MaxValue;
            for (var j = i + 1; j < m; j++)
            {
                if (PairRow(deduped[j]) != rowA + 1) continue;
                var cxB = PairCenterX(deduped[j]);
                if (MathF.Abs(cxA - cxB) > avgPairW * 0.34f) continue;

                var fpB = outerFps[deduped[j].Left];
                if (!EyeColorFamilyMatcher.IsSameColorVariant(fpA, fpB, requireDistinctInner))
                    continue;
                var cmp = EyeColorFamilyMatcher.Compare(fpA, fpB);
                if (cmp.MeanRgbDistance < bestDist)
                {
                    bestDist = cmp.MeanRgbDistance;
                    bestJ = j;
                }
            }
            if (bestJ >= 0)
            {
                Union(i, bestJ);
                verticalMatched++;
            }
        }

        // Pass 2: Horizontally adjacent same-color variants in the same row when no vertical blocks were detected
        if (verticalMatched == 0 && m <= 40)
        {
            for (var i = 0; i + 1 < m; i++)
            {
                if (PairRow(deduped[i]) != PairRow(deduped[i + 1])) continue;
                var fpA = outerFps[deduped[i].Left];
                var fpB = outerFps[deduped[i + 1].Left];
                if (EyeColorFamilyMatcher.IsSameColorVariant(fpA, fpB, requireDistinctInner: true))
                    Union(i, i + 1);
            }
        }

        var clusters = new Dictionary<int, List<int>>();
        for (var i = 0; i < m; i++)
        {
            var r = Find(i);
            if (!clusters.TryGetValue(r, out var list))
            {
                list = new List<int>();
                clusters[r] = list;
            }
            list.Add(i);
        }

        var multiClusterRoots = clusters.Where(kv => kv.Value.Count >= 2).Select(kv => kv.Key).ToHashSet();
        if (multiClusterRoots.Count == 0)
            return (pairs, deduped, new int[pairs.Count], defaultSwatches, 0);

        // Assign 1-based family IDs in natural reading order of each cluster's first member
        var rootToFamilyIdx = new Dictionary<int, int>();
        var nextFam = 1;
        var orderedDeduped = new List<(int Left, int Right)>(m);
        var dedupFamilyIdx = new Dictionary<(int Left, int Right), int>();

        foreach (var kv in clusters.OrderBy(k => k.Value[0]))
        {
            var famIdx = 0;
            if (kv.Value.Count >= 2)
            {
                famIdx = nextFam++;
                rootToFamilyIdx[kv.Key] = famIdx;
            }
            foreach (var idx in kv.Value)
            {
                var p = deduped[idx];
                orderedDeduped.Add(p);
                dedupFamilyIdx[p] = famIdx;
            }
        }

        // Rebuild full pairs list with ordered deduped pairs first, followed by any non-deduped duplicates
        var dedupSet = orderedDeduped.ToHashSet();
        var orderedPairs = new List<(int Left, int Right)>(pairs.Count);
        orderedPairs.AddRange(orderedDeduped);
        foreach (var p in pairs)
        {
            if (!dedupSet.Contains(p))
                orderedPairs.Add(p);
        }

        var famIndices = new int[orderedPairs.Count];
        var swatches = new int[orderedPairs.Count];
        for (var i = 0; i < orderedPairs.Count; i++)
        {
            var p = orderedPairs[i];
            famIndices[i] = dedupFamilyIdx.TryGetValue(p, out var fi) ? fi : 0;
            swatches[i] = outerFps[p.Left].SwatchArgb;
        }

        return (orderedPairs, orderedDeduped, famIndices, swatches, nextFam - 1);
    }

    private static EyeAutoSplitPlan SingleOrEmptyPlan(int w, int h, IReadOnlyList<DetectedEyeRegion> regions)
    {
        var indices = Enumerable.Range(0, regions.Count).ToList();
        return new(w, h, EyeSheetTopology.SINGLE_OR_EMPTY, regions, indices, indices, indices,
            Array.Empty<(int, int)>(), Array.Empty<(int, int)>(), "单颗眼珠原图", "无需切分，直接进入排版。");
    }
}
