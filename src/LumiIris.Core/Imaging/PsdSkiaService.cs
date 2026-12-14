using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using SkiaSharp;

namespace LumiIris.Core.Imaging;

public sealed record SplitEyeGroupResult(
    string GroupOrLayerId,
    string Name,
    SKBitmap Bitmap,
    float CenterX,
    float CenterY,
    float BoundsHeightPx
);

public sealed record BitmapMultiEyeAnalysis(
    EyeAutoSplitPlan Plan,
    IReadOnlyList<SKBitmap> Crops
);

public sealed class PsdSkiaService
{
    public const int MaxNativeDimension = 16384;

    private readonly PsdBinaryParser _parser = new();
    private readonly PsdColorVariantAnalyzer _colorAnalyzer;
    private readonly EyeAutoSplitAnalyzer _autoSplitter = new();

    public PsdSkiaService()
    {
        _colorAnalyzer = new PsdColorVariantAnalyzer(_parser);
    }

    private static int ResolveMaxDim(int maxDimension) =>
        maxDimension <= 0 ? MaxNativeDimension : maxDimension;

    public Task<ParsedPsdDocument> ParseMetadataAsync(string psdPath) =>
        Task.Run(() => _parser.ParseMetadata(psdPath));

    public Task<PsdColorVariantsAnalysis> AnalyzeColorVariantsAsync(string psdPath, ParsedPsdDocument doc) =>
        Task.Run(() => _colorAnalyzer.Analyze(psdPath, doc));

    public SKBitmap ToBitmap(DecodedRaster raster) =>
        SkiaBitmapCodec.CreateBitmapFromArgb(raster.ArgbPixels, raster.Width, raster.Height);

    public HashSet<string> FindBackgroundLayerIds(string psdPath, ParsedPsdDocument doc) =>
        PsdLayerClassifier.FindBackgroundLayerIds(doc, psdPath, _parser);

    private static List<PsdLayerNode> BuildColorVariantOverrideNodes(
        ParsedPsdDocument doc,
        HashSet<string> bgIds,
        string activeVariantId,
        HashSet<string> allVariantIds)
    {
        var nodeMap = doc.LayersTopToBottom.ToDictionary(l => l.Node.Id, l => l.Node);
        var ancestors = new HashSet<string>();
        var cur = nodeMap.GetValueOrDefault(activeVariantId)?.ParentGroupId;
        for (var guard = 0; cur != null && guard < 32; guard++)
        {
            ancestors.Add(cur);
            cur = nodeMap.GetValueOrDefault(cur)?.ParentGroupId;
        }

        return doc.LayersTopToBottom.Select(parsed =>
        {
            var n = parsed.Node;
            if (bgIds.Contains(n.Id)) return n with { Visible = false };
            if (allVariantIds.Contains(n.Id)) return n with { Visible = n.Id == activeVariantId };
            if (ancestors.Contains(n.Id)) return n with { Visible = true };
            return n;
        }).ToList();
    }

    public Task<SKBitmap> RenderColorVariantPreviewAsync(
        string psdPath, ParsedPsdDocument doc, string activeVariantId, HashSet<string> allVariantIds,
        bool includeBackground = false, int maxOutputDimension = 0) => Task.Run(() =>
    {
        var bgIds = includeBackground ? [] : FindBackgroundLayerIds(psdPath, doc);
        var overrideNodes = BuildColorVariantOverrideNodes(doc, bgIds, activeVariantId, allVariantIds);
        var effectiveMax = ResolveMaxDim(maxOutputDimension);
        var composed = ComposeLayersInternal(psdPath, doc, overrideNodes, effectiveMax);
        if (!includeBackground && bgIds.Count == 0 && doc.LayersTopToBottom.Count <= 1)
            return StripBorderSolidBackground(composed);
        return composed;
    });

    /// <summary>
    /// Renders specific eyeball ROIs for a color variant directly at 1:1 native document pixel resolution
    /// (with a 16px safety margin for layer styles/drop shadows before exact crop back).
    /// </summary>
    public Task<IReadOnlyList<SKBitmap>> RenderColorVariantCropsAsync(
        string psdPath,
        ParsedPsdDocument doc,
        string activeVariantId,
        HashSet<string> allVariantIds,
        IReadOnlyList<(int Left, int Top, int Width, int Height)> cropRects,
        bool includeBackground = false) => Task.Run<IReadOnlyList<SKBitmap>>(() =>
    {
        var results = new List<SKBitmap>(cropRects.Count);
        if (cropRects.Count == 0) return results;

        var docW = Math.Max(1, doc.Header.Width);
        var docH = Math.Max(1, doc.Header.Height);
        var bgIds = includeBackground ? [] : FindBackgroundLayerIds(psdPath, doc);
        var overrideNodes = BuildColorVariantOverrideNodes(doc, bgIds, activeVariantId, allVariantIds);
        using var session = _parser.OpenPixelSession(psdPath, doc);
        var compositorSource = session.AsCompositorSource();

        const int safetyPadPx = 16;
        foreach (var (left, top, width, height) in cropRects)
        {
            var reqL = Math.Clamp(left, 0, docW - 1);
            var reqT = Math.Clamp(top, 0, docH - 1);
            var reqW = Math.Clamp(width, 1, docW - reqL);
            var reqH = Math.Clamp(height, 1, docH - reqT);
            var reqR = reqL + reqW;
            var reqB = reqT + reqH;

            var padL = Math.Max(0, reqL - safetyPadPx);
            var padT = Math.Max(0, reqT - safetyPadPx);
            var padR = Math.Min(docW, reqR + safetyPadPx);
            var padB = Math.Min(docH, reqB + safetyPadPx);
            var padW = Math.Max(1, padR - padL);
            var padH = Math.Max(1, padB - padT);

            var pixels = PsdBlendCompositor.ComposeRegion(
                doc, overrideNodes, compositorSource,
                roiLeft: padL, roiTop: padT, roiRight: padR, roiBottom: padB,
                outW: padW, outH: padH);
            using var padded = SkiaBitmapCodec.CreateBitmapFromArgb(pixels, padW, padH);
            results.Add(SkiaBitmapCodec.CropBitmap(padded, reqL - padL, reqT - padT, reqW, reqH));
        }
        return results;
    });

    public Task<SKBitmap?> GetMergedPreviewBitmapAsync(
        string psdPath, ParsedPsdDocument doc, bool includeBackground = false, int maxOutputDimension = 0) => Task.Run(() =>
    {
        var effectiveMax = ResolveMaxDim(maxOutputDimension);
        if (!includeBackground)
        {
            var bgIds = FindBackgroundLayerIds(psdPath, doc);
            if (bgIds.Count > 0)
            {
                var nodes = doc.LayersTopToBottom
                    .Select(p => bgIds.Contains(p.Node.Id) ? p.Node with { Visible = false } : p.Node)
                    .ToList();
                var layerBmp = ComposeLayersInternal(psdPath, doc, nodes, effectiveMax);
                if (HasVisibleOpaquePixels(layerBmp))
                    return (SKBitmap?)layerBmp;
                layerBmp.Dispose();
            }
        }

        var isFlat = doc.LayersTopToBottom.Count <= 1;
        var merged = _parser.DecodeMergedComposite(psdPath, doc, effectiveMax);
        if (merged != null)
        {
            var bmp = ToBitmap(merged);
            return (SKBitmap?)(!includeBackground && isFlat
                ? StripBorderSolidBackground(bmp)
                : bmp);
        }
        var composed = ComposeLayersInternal(psdPath, doc, doc.LayersTopToBottom.Select(p => p.Node).ToList(), effectiveMax);
        if (HasVisibleOpaquePixels(composed))
            return (SKBitmap?)(!includeBackground && isFlat ? StripBorderSolidBackground(composed) : composed);
        composed.Dispose();
        return (SKBitmap?)null;
    });

    public static bool HasVisibleOpaquePixels(SKBitmap? bmp)
    {
        if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) return false;
        var px = SkiaBitmapCodec.ReadArgbPixels(bmp);
        var step = Math.Max(1, px.Length / 8192);
        for (var i = 0; i < px.Length; i += step)
        {
            if (((px[i] >> 24) & 0xFF) > 8) return true;
        }
        return false;
    }

    public Task<SKBitmap> ComposeLayersAsync(
        string psdPath, ParsedPsdDocument doc, IReadOnlyList<PsdLayerNode> layerNodes, int maxOutputDimension = 0) =>
        Task.Run(() => ComposeLayersInternal(psdPath, doc, layerNodes, maxOutputDimension));

    private SKBitmap ComposeLayersInternal(
        string psdPath, ParsedPsdDocument doc, IReadOnlyList<PsdLayerNode> layerNodes, int maxOutputDimension)
    {
        var effectiveMax = ResolveMaxDim(maxOutputDimension);
        var docW = Math.Max(1, doc.Header.Width);
        var docH = Math.Max(1, doc.Header.Height);
        var docMax = Math.Max(docW, docH);
        var scale = docMax > effectiveMax ? (float)effectiveMax / docMax : 1f;
        var outW = Math.Max(1, (int)(docW * scale));
        var outH = Math.Max(1, (int)(docH * scale));

        using var session = _parser.OpenPixelSession(psdPath, doc);
        var pixels = PsdBlendCompositor.ComposeRegion(
            doc,
            layerNodes,
            session.AsCompositorSource(),
            roiLeft: 0,
            roiTop: 0,
            roiRight: docW,
            roiBottom: docH,
            outW: outW,
            outH: outH);
        return SkiaBitmapCodec.CreateBitmapFromArgb(pixels, outW, outH);
    }

    public Task<IReadOnlyList<SplitEyeGroupResult>> SplitIntoIndependentEyesAsync(
        string psdPath, ParsedPsdDocument doc, HashSet<string>? selectedIds = null, bool includeBackground = false, int maxItemDimension = 0) =>
        Task.Run(() =>
        {
            var effectiveMaxItem = ResolveMaxDim(maxItemDimension);
            var bgIds = includeBackground ? [] : FindBackgroundLayerIds(psdPath, doc);
            var topGroups = doc.LayersTopToBottom.Where(l => l.Node.IsGroup && l.Node.Depth == 0).ToList();
            var results = new List<SplitEyeGroupResult>();

            using var session = _parser.OpenPixelSession(psdPath, doc);
            var compositorSource = session.AsCompositorSource();

            foreach (var grp in topGroups)
            {
                var gid = grp.Node.Id;
                if (bgIds.Contains(gid) || (selectedIds != null && !selectedIds.Contains(gid))) continue;

                var descendants = doc.LayersTopToBottom.Where(l =>
                    !l.Node.isGroupOrEmpty() &&
                    !bgIds.Contains(l.Node.Id) &&
                    IsDescendantOf(l.Node, gid, doc.LayersTopToBottom)).ToList();

                var visibleBounded = descendants.Where(it =>
                    it.Node.Visible &&
                    it.ChannelSlices.Any(s => s.ChannelId >= -1) &&
                    it.Node.BoundsRight > it.Node.BoundsLeft &&
                    it.Node.BoundsBottom > it.Node.BoundsTop).ToList();
                if (visibleBounded.Count == 0) continue;

                var activeIds = doc.LayersTopToBottom
                    .Where(it => it.Node.Id == gid || (!bgIds.Contains(it.Node.Id) && IsDescendantOf(it.Node, gid, doc.LayersTopToBottom)))
                    .Select(it => it.Node.Id)
                    .ToHashSet();

                var effectiveNodes = doc.LayersTopToBottom.Select(parsed =>
                {
                    var n = parsed.Node;
                    if (n.Id == gid) return n with { Visible = true };
                    if (activeIds.Contains(n.Id)) return n;
                    return n with { Visible = false };
                }).ToList();

                var cropped = RenderSubsetCroppedTight(doc, compositorSource, visibleBounded, effectiveNodes, effectiveMaxItem);
                if (cropped == null) continue;
                var (cx, cy, bh) = ComputeBoundsCenter(visibleBounded);
                results.Add(new SplitEyeGroupResult(gid, grp.Node.Name, cropped, cx, cy, bh));
            }

            var standaloneRasters = doc.LayersTopToBottom.Where(l =>
                !l.Node.IsGroup &&
                l.Node.ParentGroupId == null &&
                !l.Extras.Clipping &&
                !bgIds.Contains(l.Node.Id) &&
                l.ChannelSlices.Any(s => s.ChannelId >= -1)).ToList();

            foreach (var layer in standaloneRasters)
            {
                var lid = layer.Node.Id;
                if (selectedIds != null && !selectedIds.Contains(lid)) continue;
                if (!layer.Node.Visible) continue;

                var baseIdx = -1;
                for (var idx = 0; idx < doc.LayersTopToBottom.Count; idx++)
                {
                    if (doc.LayersTopToBottom[idx].Node.Id == lid) { baseIdx = idx; break; }
                }
                var clippedAboveIds = new HashSet<string>();
                for (var k = baseIdx - 1; k >= 0; k--)
                {
                    var above = doc.LayersTopToBottom[k];
                    if (above.Node.ParentGroupId == null && above.Extras.Clipping && !bgIds.Contains(above.Node.Id))
                        clippedAboveIds.Add(above.Node.Id);
                    else
                        break;
                }

                var effectiveNodes = doc.LayersTopToBottom.Select(parsed =>
                {
                    var n = parsed.Node;
                    return n.Id == lid || clippedAboveIds.Contains(n.Id) ? n : n with { Visible = false };
                }).ToList();

                var cropped = RenderSubsetCroppedTight(doc, compositorSource, [layer], effectiveNodes, effectiveMaxItem);
                if (cropped == null) continue;
                var (cx, cy, bh) = ComputeBoundsCenter([layer]);
                results.Add(new SplitEyeGroupResult(lid, layer.Node.Name, cropped, cx, cy, bh));
            }
            return (IReadOnlyList<SplitEyeGroupResult>)results;
        });

    public SKBitmap StripBorderSolidBackground(SKBitmap source)
    {
        int w = source.Width, h = source.Height;
        if (w <= 2 || h <= 2) return source;
        var pixels = SkiaBitmapCodec.ReadArgbPixels(source);

        var perim = new List<int>(w * 2 + h * 2);
        for (var x = 0; x < w; x++) { perim.Add(x); perim.Add((h - 1) * w + x); }
        for (var y = 1; y < h - 1; y++) { perim.Add(y * w); perim.Add(y * w + w - 1); }

        var transparentEdges = perim.Count(idx => ((pixels[idx] >> 24) & 0xFF) < 32);
        if (transparentEdges > perim.Count * 0.25f) return source;

        int[] anchors = [pixels[0], pixels[w - 1], pixels[(h - 1) * w], pixels[h * w - 1], pixels[w / 2], pixels[(h - 1) * w + w / 2], pixels[(h / 2) * w], pixels[(h / 2) * w + w - 1]];
        var rs = anchors.Select(p => (p >> 16) & 0xFF).Order().ToArray();
        var gs = anchors.Select(p => (p >> 8) & 0xFF).Order().ToArray();
        var bs = anchors.Select(p => p & 0xFF).Order().ToArray();
        int bgR = rs[4], bgG = gs[4], bgB = bs[4];
        var maxBg = Math.Max(bgR, Math.Max(bgG, bgB));
        var minBg = Math.Min(bgR, Math.Min(bgG, bgB));
        if (maxBg - minBg > 14 || (minBg < 244 && maxBg > 18)) return source;

        bool IsBg(int argb)
        {
            if (((argb >> 24) & 0xFF) < 24) return true;
            int r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
            return Math.Max(Math.Abs(r - bgR), Math.Max(Math.Abs(g - bgG), Math.Abs(b - bgB))) <= 12;
        }

        var visited = new bool[w * h];
        var queue = new int[w * h];
        int head = 0, tail = 0;
        foreach (var idx in perim)
            if (!visited[idx] && IsBg(pixels[idx])) { visited[idx] = true; queue[tail++] = idx; }
        if (tail == 0) return source;

        while (head < tail)
        {
            var cur = queue[head++];
            pixels[cur] &= 0x00FFFFFF;
            int x = cur % w, y = cur / w;
            if (x > 0) { var n = cur - 1; if (!visited[n] && IsBg(pixels[n])) { visited[n] = true; queue[tail++] = n; } }
            if (x + 1 < w) { var n = cur + 1; if (!visited[n] && IsBg(pixels[n])) { visited[n] = true; queue[tail++] = n; } }
            if (y > 0) { var n = cur - w; if (!visited[n] && IsBg(pixels[n])) { visited[n] = true; queue[tail++] = n; } }
            if (y + 1 < h) { var n = cur + w; if (!visited[n] && IsBg(pixels[n])) { visited[n] = true; queue[tail++] = n; } }
        }

        var outBmp = SkiaBitmapCodec.CreateBitmapFromArgb(pixels, w, h);
        source.Dispose();
        return outBmp;
    }

    public EyeAutoSplitPlan AnalyzeMultiEyeBitmap(SKBitmap source)
    {
        var srcW = Math.Max(1, source.Width);
        var srcH = Math.Max(1, source.Height);
        var scale = Math.Max(srcW, srcH) > 1800 ? 1800f / Math.Max(srcW, srcH) : 1f;
        var aw = Math.Max(1, (int)(srcW * scale));
        var ah = Math.Max(1, (int)(srcH * scale));
        using var proxy = (aw == srcW && ah == srcH)
            ? SkiaBitmapCodec.CopyBitmap(source)
            : SkiaBitmapCodec.ScaleNearest(source, aw, ah);
        var rawPlan = _autoSplitter.Analyze(new DecodedRaster(aw, ah, SkiaBitmapCodec.ReadArgbPixels(proxy)));
        if (aw == srcW && ah == srcH) return rawPlan;

        var invX = (float)srcW / aw;
        var invY = (float)srcH / ah;
        var mapped = rawPlan.Regions.Select(reg =>
        {
            var l = Math.Clamp((int)(reg.BoundsLeft * invX), 0, srcW - 1);
            var t = Math.Clamp((int)(reg.BoundsTop * invY), 0, srcH - 1);
            var r = Math.Clamp((int)(reg.BoundsRight * invX), l + 1, srcW);
            var b = Math.Clamp((int)(reg.BoundsBottom * invY), t + 1, srcH);
            var cropL = Math.Min(Math.Clamp((int)(reg.CropLeft * invX), 0, srcW - 1), l);
            var cropT = Math.Min(Math.Clamp((int)(reg.CropTop * invY), 0, srcH - 1), t);
            var cropR = Math.Clamp(Math.Max(PsdMath.RoundToInt((reg.CropLeft + reg.EffectiveCropWidth) * invX), r), cropL + 1, srcW);
            var cropB = Math.Clamp(Math.Max(PsdMath.RoundToInt((reg.CropTop + reg.EffectiveCropHeight) * invY), b), cropT + 1, srcH);
            int cw = Math.Max(1, cropR - cropL), ch = Math.Max(1, cropB - cropT);
            return reg with
            {
                BoundsLeft = l, BoundsTop = t, BoundsRight = r, BoundsBottom = b,
                CropLeft = cropL, CropTop = cropT, CropSize = Math.Max(cw, ch),
                CenterX = reg.CenterX * invX, CenterY = reg.CenterY * invY,
                AreaPixels = (int)(reg.AreaPixels * invX * invY), CropWidth = cw, CropHeight = ch
            };
        }).ToList();

        return rawPlan with { SourceWidth = srcW, SourceHeight = srcH, Regions = mapped };
    }

    public Task<BitmapMultiEyeAnalysis> ExtractMultiEyeCropsAsync(SKBitmap source, bool stripSolidBackground = false) => Task.Run(() =>
    {
        var plan = AnalyzeMultiEyeBitmap(source);
        var crops = new List<SKBitmap>();
        if (plan.Regions.Count >= 2)
        {
            foreach (var r in plan.Regions)
            {
                var rawCrop = SkiaBitmapCodec.CropBitmap(source, r.CropLeft, r.CropTop, r.EffectiveCropWidth, r.EffectiveCropHeight);
                if (stripSolidBackground)
                {
                    crops.Add(ImageImportHelper.StripOuterSolidBackgroundAndTrim(rawCrop, true));
                    rawCrop.Dispose();
                }
                else
                {
                    crops.Add(rawCrop);
                }
            }
        }
        return new BitmapMultiEyeAnalysis(plan, crops);
    });

    public Task<EyeAutoSplitPlan> AnalyzePreSegmentedBitmapsAsync(IReadOnlyList<SKBitmap> bitmaps) => Task.Run(() =>
    {
        var rasters = bitmaps.Select(bmp =>
        {
            var scale = Math.Min(1f, 96f / Math.Max(1, Math.Max(bmp.Width, bmp.Height)));
            var w = Math.Max(1, (int)(bmp.Width * scale));
            var h = Math.Max(1, (int)(bmp.Height * scale));
            using var proxy = (w == bmp.Width && h == bmp.Height) ? SkiaBitmapCodec.CopyBitmap(bmp) : SkiaBitmapCodec.ScaleBitmap(bmp, w, h);
            return new DecodedRaster(w, h, SkiaBitmapCodec.ReadArgbPixels(proxy));
        }).ToList();
        return _autoSplitter.AnalyzePreSegmentedRasters(rasters);
    });

    public SKBitmap TrimTransparentToSquare(SKBitmap source)
    {
        int w = source.Width, h = source.Height;
        if (w <= 2 || h <= 2) return SkiaBitmapCodec.CopyBitmap(source);
        var px = SkiaBitmapCodec.ReadArgbPixels(source);
        int minX = w, maxX = -1, minY = h, maxY = -1, trans = 0;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            if (((px[y * w + x] >> 24) & 0xFF) > 0)
            {
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
            else trans++;
        }
        if (maxX < minX || maxY < minY || trans < w * h * 0.05f)
        {
            if (w == h) return SkiaBitmapCodec.CopyBitmap(source);
            var side = Math.Max(w, h);
            var outBmp = SkiaBitmapCodec.CreateBlankBitmap(side, side);
            using var canvas = new SKCanvas(outBmp);
            using var img = SKImage.FromBitmap(source);
            canvas.DrawImage(img, (side - w) * 0.5f, (side - h) * 0.5f);
            return outBmp;
        }
        int bw = maxX - minX + 1, bh = maxY - minY + 1;
        var pad = Math.Max(4, PsdMath.RoundToInt(Math.Max(bw, bh) * 0.04f));
        int l = Math.Max(0, minX - pad), t = Math.Max(0, minY - pad);
        int r = Math.Min(w, maxX + 1 + pad), b = Math.Min(h, maxY + 1 + pad);
        return SkiaBitmapCodec.CropBitmap(source, l, t, Math.Max(1, r - l), Math.Max(1, b - t));
    }

    private static SKBitmap? RenderSubsetCroppedTight(
        ParsedPsdDocument doc,
        IPsdLayerPixelSource compositorSource,
        List<ParsedPsdLayer> boundedLayers,
        List<PsdLayerNode> effectiveNodes,
        int maxItemDimension)
    {
        int minL = int.MaxValue, minT = int.MaxValue, maxR = int.MinValue, maxB = int.MinValue;
        foreach (var l in boundedLayers)
        {
            if (!l.Node.Visible) continue;
            if (l.Node.BoundsRight <= l.Node.BoundsLeft || l.Node.BoundsBottom <= l.Node.BoundsTop) continue;
            var fxPad = ComputeEffectMargin(l.Extras.Effects);
            minL = Math.Min(minL, l.Node.BoundsLeft - fxPad);
            minT = Math.Min(minT, l.Node.BoundsTop - fxPad);
            maxR = Math.Max(maxR, l.Node.BoundsRight + fxPad);
            maxB = Math.Max(maxB, l.Node.BoundsBottom + fxPad);
        }
        if (minL >= maxR || minT >= maxB) return null;

        var roiL = Math.Clamp(minL, 0, Math.Max(0, doc.Header.Width - 1));
        var roiT = Math.Clamp(minT, 0, Math.Max(0, doc.Header.Height - 1));
        var roiR = Math.Clamp(maxR, roiL + 1, doc.Header.Width);
        var roiB = Math.Clamp(maxB, roiT + 1, doc.Header.Height);

        var rawW = roiR - roiL;
        var rawH = roiB - roiT;
        var scale = Math.Max(rawW, rawH) > maxItemDimension ? (float)maxItemDimension / Math.Max(rawW, rawH) : 1f;
        var outW = Math.Clamp(PsdMath.RoundToInt(rawW * scale), 1, maxItemDimension);
        var outH = Math.Clamp(PsdMath.RoundToInt(rawH * scale), 1, maxItemDimension);

        var pixels = PsdBlendCompositor.ComposeRegion(
            doc, effectiveNodes, compositorSource, roiL, roiT, roiR, roiB, outW, outH);
        return SkiaBitmapCodec.CreateBitmapFromArgb(pixels, outW, outH);
    }

    private static int ComputeEffectMargin(PsdLayerEffects? fx)
    {
        if (fx == null || !fx.MasterEnabled) return 0;
        var pad = 0;
        if (fx.DropShadow is { } ds) pad = Math.Max(pad, (int)MathF.Ceiling(ds.DistancePx + ds.SizePx));
        if (fx.OuterGlow is { } og) pad = Math.Max(pad, (int)MathF.Ceiling(og.SizePx));
        if (fx.Stroke is { } st && st.Position != "InsF") pad = Math.Max(pad, (int)MathF.Ceiling(st.SizePx));
        return Math.Min(pad, 256);
    }

    private static (float Cx, float Cy, float Height) ComputeBoundsCenter(IEnumerable<ParsedPsdLayer> layers)
    {
        int minL = int.MaxValue, minT = int.MaxValue, maxR = int.MinValue, maxB = int.MinValue;
        foreach (var l in layers)
        {
            if (!l.Node.Visible || l.ChannelSlices.Count == 0 || l.Node.BoundsRight <= l.Node.BoundsLeft || l.Node.BoundsBottom <= l.Node.BoundsTop) continue;
            minL = Math.Min(minL, l.Node.BoundsLeft); minT = Math.Min(minT, l.Node.BoundsTop);
            maxR = Math.Max(maxR, l.Node.BoundsRight); maxB = Math.Max(maxB, l.Node.BoundsBottom);
        }
        return minL >= maxR || minT >= maxB ? (0, 0, 0) : ((minL + maxR) * 0.5f, (minT + maxB) * 0.5f, maxB - minT);
    }

    private static bool IsDescendantOf(PsdLayerNode node, string ancestorId, IReadOnlyList<ParsedPsdLayer> all)
    {
        var cur = node.ParentGroupId;
        for (var guard = 0; cur != null && guard < 32; guard++)
        {
            if (cur == ancestorId) return true;
            cur = all.FirstOrDefault(x => x.Node.Id == cur)?.Node.ParentGroupId;
        }
        return false;
    }
}

internal static class PsdLayerNodeExtensions
{
    public static bool isGroupOrEmpty(this PsdLayerNode node) => node.IsGroup;
}
