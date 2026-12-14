using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using SkiaSharp;

namespace LumiIris.Core.Imaging;

public sealed record OuterIrisFingerprint(
    float[] CellR,
    float[] CellG,
    float[] CellB,
    bool[] CellValid,
    float MeanR,
    float MeanG,
    float MeanB,
    float HueDeg,
    float Saturation,
    int SwatchArgb
)
{
    public string SwatchHex => $"#{(SwatchArgb >> 16) & 0xFF:X2}{(SwatchArgb >> 8) & 0xFF:X2}{SwatchArgb & 0xFF:X2}";
}

public readonly record struct OuterIrisMatchResult(
    float OuterSimilarity,
    float InnerSimilarity,
    float MeanRgbDistance,
    float HueDiffDeg,
    float MinSaturation
);

public sealed record DetectedColorFamilyGroup(
    string FamilyId,
    string FamilyName,
    string SwatchHex,
    IReadOnlyList<string> MemberAssetIds
);

/// <summary>
/// Matches same-color eye variants (e.g. heart-pupil vs plain-pupil of the same colorway)
/// by comparing the outer iris ring (0.45..0.85 normalized radius) while ignoring center pupil motifs.
/// </summary>
public static class EyeColorFamilyMatcher
{
    private const int GridN = 12;

    public static OuterIrisFingerprint ExtractFromRaster(
        DecodedRaster raster,
        int boundsLeft,
        int boundsTop,
        int boundsRight,
        int boundsBottom)
    {
        var cellR = new float[GridN * GridN];
        var cellG = new float[GridN * GridN];
        var cellB = new float[GridN * GridN];
        var cellValid = new bool[GridN * GridN];

        if (raster.Width <= 0 || raster.Height <= 0 || raster.ArgbPixels.Length < raster.Width * raster.Height)
            return new OuterIrisFingerprint(cellR, cellG, cellB, cellValid, 128, 128, 128, 0, 0, unchecked((int)0xFF808080));

        var l = Math.Clamp(boundsLeft, 0, raster.Width - 1);
        var t = Math.Clamp(boundsTop, 0, raster.Height - 1);
        var r = Math.Clamp(boundsRight, l + 1, raster.Width);
        var b = Math.Clamp(boundsBottom, t + 1, raster.Height);
        var bw = Math.Max(1, r - l);
        var bh = Math.Max(1, b - t);

        var pixels = raster.ArgbPixels;
        var w = raster.Width;
        var h = raster.Height;

        // Detect whether crop uses transparency or solid background (estimate border bg if opaque)
        var transparentSamples = 0;
        var totalBorderSamples = 0;
        double borderR = 0, borderG = 0, borderB = 0;
        var stepBX = Math.Max(1, bw / 12);
        var stepBY = Math.Max(1, bh / 12);
        for (var sx = l; sx < r; sx += stepBX)
        {
            SampleBorder(pixels[t * w + sx]);
            SampleBorder(pixels[Math.Min(h - 1, b - 1) * w + sx]);
        }
        for (var sy = t; sy < b; sy += stepBY)
        {
            SampleBorder(pixels[sy * w + l]);
            SampleBorder(pixels[sy * w + Math.Min(w - 1, r - 1)]);
        }

        void SampleBorder(int argb)
        {
            totalBorderSamples++;
            if (((argb >> 24) & 0xFF) < 64)
            {
                transparentSamples++;
            }
            else
            {
                borderR += (argb >> 16) & 0xFF;
                borderG += (argb >> 8) & 0xFF;
                borderB += argb & 0xFF;
            }
        }

        var useAlpha = totalBorderSamples > 0 && transparentSamples >= totalBorderSamples * 0.25;
        var opaqueBorderCount = Math.Max(1, totalBorderSamples - transparentSamples);
        var bgR = (int)Math.Round(borderR / opaqueBorderCount);
        var bgG = (int)Math.Round(borderG / opaqueBorderCount);
        var bgB = (int)Math.Round(borderB / opaqueBorderCount);

        double outerSumR = 0, outerSumG = 0, outerSumB = 0;
        var outerCellCount = 0;
        double satSumR = 0, satSumG = 0, satSumB = 0, satWeight = 0;

        for (var cy = 0; cy < GridN; cy++)
        {
            var y0 = t + (cy * bh) / GridN;
            var y1 = Math.Max(y0 + 1, t + ((cy + 1) * bh) / GridN);
            var ny = ((cy + 0.5f) / GridN - 0.5f) * 2f;
            var stepY = Math.Max(1, (y1 - y0) / 4);

            for (var cx = 0; cx < GridN; cx++)
            {
                var x0 = l + (cx * bw) / GridN;
                var x1 = Math.Max(x0 + 1, l + ((cx + 1) * bw) / GridN);
                var nx = ((cx + 0.5f) / GridN - 0.5f) * 2f;
                var stepX = Math.Max(1, (x1 - x0) / 4);

                double sr = 0, sg = 0, sb = 0;
                var cnt = 0;
                for (var sy = y0; sy < y1; sy += stepY)
                {
                    var rowOff = Math.Clamp(sy, 0, h - 1) * w;
                    for (var sx = x0; sx < x1; sx += stepX)
                    {
                        var argb = pixels[rowOff + Math.Clamp(sx, 0, w - 1)];
                        var a = (argb >> 24) & 0xFF;
                        if (a <= 128) continue;
                        var pr = (argb >> 16) & 0xFF;
                        var pg = (argb >> 8) & 0xFF;
                        var pb = argb & 0xFF;
                        if (!useAlpha &&
                            Math.Abs(pr - bgR) <= 22 &&
                            Math.Abs(pg - bgG) <= 22 &&
                            Math.Abs(pb - bgB) <= 22)
                            continue;

                        sr += pr;
                        sg += pg;
                        sb += pb;
                        cnt++;
                    }
                }

                var idx = cy * GridN + cx;
                if (cnt <= 0) continue;

                var mr = (float)(sr / cnt);
                var mg = (float)(sg / cnt);
                var mb = (float)(sb / cnt);
                cellValid[idx] = true;
                cellR[idx] = mr;
                cellG[idx] = mg;
                cellB[idx] = mb;

                var rn = MathF.Sqrt(nx * nx + ny * ny);
                if (rn >= 0.45f && rn <= 0.85f)
                {
                    outerSumR += mr;
                    outerSumG += mg;
                    outerSumB += mb;
                    outerCellCount++;

                    // Prefer vivid iris pixels for display swatch dot (avoiding dark outer rim)
                    var cMax = MathF.Max(mr, MathF.Max(mg, mb));
                    var cMin = MathF.Min(mr, MathF.Min(mg, mb));
                    var chroma = cMax - cMin;
                    var wSwatch = 0.25 + (chroma / 255.0) * 2.5 + (cMax > 45 ? 0.5 : 0.0);
                    satSumR += mr * wSwatch;
                    satSumG += mg * wSwatch;
                    satSumB += mb * wSwatch;
                    satWeight += wSwatch;
                }
            }
        }

        float meanR = 128f, meanG = 128f, meanB = 128f;
        if (outerCellCount > 0)
        {
            meanR = (float)(outerSumR / outerCellCount);
            meanG = (float)(outerSumG / outerCellCount);
            meanB = (float)(outerSumB / outerCellCount);
        }

        var swR = satWeight > 0 ? Math.Clamp((int)Math.Round(satSumR / satWeight), 0, 255) : Math.Clamp((int)MathF.Round(meanR), 0, 255);
        var swG = satWeight > 0 ? Math.Clamp((int)Math.Round(satSumG / satWeight), 0, 255) : Math.Clamp((int)MathF.Round(meanG), 0, 255);
        var swB = satWeight > 0 ? Math.Clamp((int)Math.Round(satSumB / satWeight), 0, 255) : Math.Clamp((int)MathF.Round(meanB), 0, 255);
        var swatchArgb = unchecked((int)0xFF000000) | (swR << 16) | (swG << 8) | swB;

        var ir = Math.Clamp((int)MathF.Round(meanR), 0, 255);
        var ig = Math.Clamp((int)MathF.Round(meanG), 0, 255);
        var ib = Math.Clamp((int)MathF.Round(meanB), 0, 255);
        var maxC = Math.Max(ir, Math.Max(ig, ib));
        var minC = Math.Min(ir, Math.Min(ig, ib));
        float delta = maxC - minC;
        var sat = maxC > 0 ? delta / maxC : 0f;
        var hue = PsdColorVariantAnalyzer.ComputeHueDeg(ir, ig, ib, maxC, delta);

        return new OuterIrisFingerprint(cellR, cellG, cellB, cellValid, meanR, meanG, meanB, hue, sat, swatchArgb);
    }

    public static OuterIrisFingerprint? ExtractFromBitmapFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            using var raw = SKBitmap.Decode(path);
            if (raw == null || raw.Width <= 1 || raw.Height <= 1) return null;

            const int maxSide = 192;
            SKBitmap work = raw;
            var ownsWork = false;
            if (Math.Max(raw.Width, raw.Height) > maxSide)
            {
                var scale = (float)maxSide / Math.Max(raw.Width, raw.Height);
                var nw = Math.Max(16, (int)MathF.Round(raw.Width * scale));
                var nh = Math.Max(16, (int)MathF.Round(raw.Height * scale));
                var resized = new SKBitmap(nw, nh, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                if (raw.ScalePixels(resized, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
                {
                    work = resized;
                    ownsWork = true;
                }
                else
                {
                    resized.Dispose();
                }
            }

            try
            {
                var px = SkiaBitmapCodec.ReadArgbPixels(work);
                var (l, t, r, b) = FindTightVisibleBounds(px, work.Width, work.Height);
                return ExtractFromRaster(new DecodedRaster(work.Width, work.Height, px), l, t, r, b);
            }
            finally
            {
                if (ownsWork) work.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    public static OuterIrisMatchResult Compare(OuterIrisFingerprint a, OuterIrisFingerprint b)
    {
        double outerSumDiff = 0, innerSumDiff = 0;
        int outerCnt = 0, innerCnt = 0;
        double mr1 = 0, mg1 = 0, mb1 = 0, mr2 = 0, mg2 = 0, mb2 = 0;

        for (var cy = 0; cy < GridN; cy++)
        {
            var ny = ((cy + 0.5f) / GridN - 0.5f) * 2f;
            for (var cx = 0; cx < GridN; cx++)
            {
                var nx = ((cx + 0.5f) / GridN - 0.5f) * 2f;
                var rn = MathF.Sqrt(nx * nx + ny * ny);
                var idx = cy * GridN + cx;
                if (!a.CellValid[idx] || !b.CellValid[idx]) continue;

                var d = (MathF.Abs(a.CellR[idx] - b.CellR[idx]) +
                         MathF.Abs(a.CellG[idx] - b.CellG[idx]) +
                         MathF.Abs(a.CellB[idx] - b.CellB[idx])) / (3f * 255f);

                if (rn >= 0.45f && rn <= 0.85f)
                {
                    outerSumDiff += d;
                    outerCnt++;
                    mr1 += a.CellR[idx]; mg1 += a.CellG[idx]; mb1 += a.CellB[idx];
                    mr2 += b.CellR[idx]; mg2 += b.CellG[idx]; mb2 += b.CellB[idx];
                }
                else if (rn < 0.38f)
                {
                    innerSumDiff += d;
                    innerCnt++;
                }
            }
        }

        var outerSim = outerCnt > 0 ? Math.Clamp((float)(1.0 - outerSumDiff / outerCnt), 0f, 1f) : 0f;
        var innerSim = innerCnt > 0 ? Math.Clamp((float)(1.0 - innerSumDiff / innerCnt), 0f, 1f) : 1f;
        var meanDist = outerCnt > 0
            ? (float)Math.Sqrt(
                Math.Pow((mr1 - mr2) / outerCnt, 2) +
                Math.Pow((mg1 - mg2) / outerCnt, 2) +
                Math.Pow((mb1 - mb2) / outerCnt, 2))
            : 999f;

        var hueDiff = MathF.Abs(a.HueDeg - b.HueDeg);
        if (hueDiff > 180f) hueDiff = 360f - hueDiff;
        var minSat = MathF.Min(a.Saturation, b.Saturation);

        return new OuterIrisMatchResult(outerSim, innerSim, meanDist, hueDiff, minSat);
    }

    public static bool IsSameColorVariant(
        OuterIrisFingerprint a,
        OuterIrisFingerprint b,
        bool requireDistinctInner = false)
    {
        var m = Compare(a, b);
        if (m.OuterSimilarity < 0.935f || m.MeanRgbDistance > 7.5f)
            return false;
        if (m.MinSaturation >= 0.12f && m.HueDiffDeg > 12.0f)
            return false;
        if (requireDistinctInner && m.InnerSimilarity > 0.968f)
            return false;
        return true;
    }

    /// <summary>
    /// Detects same-color variant subgroups across a list of workspace EyeAssets
    /// (works within a single group or across separate groups such as No-Heart + Heart).
    /// </summary>
    public static IReadOnlyList<DetectedColorFamilyGroup> DetectFamiliesAcrossAssets(IReadOnlyList<EyeAsset> assets)
    {
        var n = assets.Count;
        if (n < 2) return Array.Empty<DetectedColorFamilyGroup>();

        var fps = new OuterIrisFingerprint?[n];
        for (var i = 0; i < n; i++)
            fps[i] = ExtractFromBitmapFile(assets[i].LocalBitmapPath);

        // Union-Find using strict outer-iris match on compatible nominal diameters
        var parent = Enumerable.Range(0, n).ToArray();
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

        // Collect all valid candidate edges sorted by lowest RGB distance
        var edges = new List<(int A, int B, float Dist)>();
        for (var i = 0; i < n; i++)
        {
            var fi = fps[i];
            if (fi == null) continue;
            var di = assets[i].NominalDiameterMm;
            for (var j = i + 1; j < n; j++)
            {
                var fj = fps[j];
                if (fj == null) continue;
                var dj = assets[j].NominalDiameterMm;
                var sizeTol = MathF.Max(2.2f, MathF.Max(di, dj) * 0.20f);
                if (MathF.Abs(di - dj) > sizeTol) continue;

                var m = Compare(fi, fj);
                if (m.OuterSimilarity >= 0.935f &&
                    m.MeanRgbDistance <= 7.5f &&
                    (m.MinSaturation < 0.12f || m.HueDiffDeg <= 12.0f))
                {
                    edges.Add((i, j, m.MeanRgbDistance));
                }
            }
        }

        edges.Sort((x, y) => x.Dist.CompareTo(y.Dist));
        foreach (var (a, b, _) in edges)
        {
            // Keep color families cohesive (guard against chaining distant colors across transitive hops)
            var ra = Find(a);
            var rb = Find(b);
            if (ra == rb) continue;
            var membersA = Enumerable.Range(0, n).Where(k => Find(k) == ra).ToList();
            var membersB = Enumerable.Range(0, n).Where(k => Find(k) == rb).ToList();
            var allCompatible = true;
            foreach (var ma in membersA)
            {
                foreach (var mb in membersB)
                {
                    if (fps[ma] == null || fps[mb] == null || !IsSameColorVariant(fps[ma]!, fps[mb]!))
                    {
                        allCompatible = false;
                        break;
                    }
                }
                if (!allCompatible) break;
            }
            if (allCompatible)
                Union(ra, rb);
        }

        var groupsByRoot = new Dictionary<int, List<int>>();
        for (var i = 0; i < n; i++)
        {
            var r = Find(i);
            if (!groupsByRoot.TryGetValue(r, out var list))
            {
                list = new List<int>();
                groupsByRoot[r] = list;
            }
            list.Add(i);
        }

        var result = new List<DetectedColorFamilyGroup>();
        var seq = 1;
        foreach (var kv in groupsByRoot.OrderBy(k => k.Value[0]))
        {
            if (kv.Value.Count < 2) continue;
            var repFp = fps[kv.Value[0]];
            var swatchHex = repFp?.SwatchHex ?? "#2563EB";
            var famId = $"cf_{Guid.NewGuid():N}"[..12];
            result.Add(new DetectedColorFamilyGroup(
                famId,
                $"色组 {seq++}",
                swatchHex,
                kv.Value.Select(idx => assets[idx].Id).ToList()));
        }

        return result;
    }

    private static (int Left, int Top, int Right, int Bottom) FindTightVisibleBounds(int[] px, int w, int h)
    {
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
        {
            var off = y * w;
            for (var x = 0; x < w; x++)
            {
                if (((px[off + x] >> 24) & 0xFF) > 24)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        return maxX >= minX && maxY >= minY ? (minX, minY, maxX + 1, maxY + 1) : (0, 0, w, h);
    }
}
