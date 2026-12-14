using System;
using System.Collections.Generic;
using LumiIris.Core.Models;

namespace LumiIris.Core.Psd;

internal sealed record ScaledRasterBuffer(
    int Left,
    int Top,
    int Width,
    int Height,
    int[] Pixels
);

internal interface IPsdLayerPixelSource
{
    ScaledRasterBuffer? DecodeLayerRasterForRoi(
        ParsedPsdLayer layer,
        int roiLeft,
        int roiTop,
        int roiRight,
        int roiBottom,
        int outW,
        int outH,
        float scale);

    byte[]? DecodeLayerMaskForRoi(
        ParsedPsdLayer layer,
        int roiLeft,
        int roiTop,
        int outW,
        int outH,
        float scale);
}

internal static class PsdBlendCompositor
{
    private abstract record CompositeNode;
    private sealed record LeafNode(ParsedPsdLayer Parsed, PsdLayerNode EffectiveNode) : CompositeNode;
    private sealed record GroupNode(ParsedPsdLayer Header, PsdLayerNode EffectiveNode, List<CompositeNode> ChildrenTopToBottom) : CompositeNode;

    private readonly record struct RenderContext(
        ParsedPsdDocument Doc,
        IPsdLayerPixelSource PixelSource,
        int RoiLeft,
        int RoiTop,
        int RoiRight,
        int RoiBottom,
        int OutW,
        int OutH,
        float Scale
    );

    public static int[] ComposeRegion(
        ParsedPsdDocument doc,
        IReadOnlyList<PsdLayerNode>? effectiveNodes,
        IPsdLayerPixelSource pixelSource,
        int roiLeft,
        int roiTop,
        int roiRight,
        int roiBottom,
        int outW,
        int outH)
    {
        var outBuf = new int[outW * outH];
        if (outW <= 0 || outH <= 0 || roiRight <= roiLeft || roiBottom <= roiTop) return outBuf;

        var scale = (float)outW / (roiRight - roiLeft);
        Dictionary<string, PsdLayerNode>? nodeById = null;
        if (effectiveNodes != null)
        {
            nodeById = new Dictionary<string, PsdLayerNode>(effectiveNodes.Count, StringComparer.Ordinal);
            foreach (var n in effectiveNodes) nodeById[n.Id] = n;
        }
        var rootNodes = BuildCompositeTree(doc.LayersTopToBottom, nodeById);

        var ctx = new RenderContext(doc, pixelSource, roiLeft, roiTop, roiRight, roiBottom, outW, outH, scale);
        RenderChildrenBottomToTop(rootNodes, outBuf, ctx);
        return outBuf;
    }

    private static List<CompositeNode> BuildCompositeTree(
        IReadOnlyList<ParsedPsdLayer> layersTopToBottom,
        Dictionary<string, PsdLayerNode>? overrideById)
    {
        var idx = 0;
        List<CompositeNode> ParseList(string? expectedParentId)
        {
            var result = new List<CompositeNode>();
            while (idx < layersTopToBottom.Count)
            {
                var parsed = layersTopToBottom[idx];
                if (parsed.SectionDividerType == 3)
                {
                    idx++;
                    continue;
                }
                if (parsed.Node.ParentGroupId != expectedParentId)
                    return result;

                var effective = overrideById != null && overrideById.TryGetValue(parsed.Node.Id, out var ov)
                    ? ov
                    : parsed.Node;
                idx++;
                if (parsed.Node.IsGroup || parsed.SectionDividerType is 1 or 2)
                {
                    var children = ParseList(parsed.Node.Id);
                    result.Add(new GroupNode(parsed, effective, children));
                }
                else
                {
                    result.Add(new LeafNode(parsed, effective));
                }
            }
            return result;
        }
        return ParseList(null);
    }

    private static void RenderChildrenBottomToTop(
        List<CompositeNode> childrenTopToBottom,
        int[] backdrop,
        RenderContext ctx)
    {
        if (childrenTopToBottom.Count == 0) return;
        var bottomToTop = new List<CompositeNode>(childrenTopToBottom.Count);
        for (var k = childrenTopToBottom.Count - 1; k >= 0; k--)
            bottomToTop.Add(childrenTopToBottom[k]);

        var i = 0;
        while (i < bottomToTop.Count)
        {
            var node = bottomToTop[i];
            var clipped = new List<CompositeNode>();
            var j = i + 1;
            while (j < bottomToTop.Count)
            {
                var next = bottomToTop[j];
                var isClipped = next switch
                {
                    LeafNode l => l.Parsed.Extras.Clipping,
                    GroupNode g => g.Header.Extras.Clipping,
                    _ => false
                };
                if (!isClipped) break;
                clipped.Add(next);
                j++;
            }
            i = j;

            if (!IsNodeVisible(node)) continue;

            if (clipped.Count == 0)
                RenderSingleNode(node, backdrop, clipAlphaMask: null, ctx);
            else
                RenderBaseWithClippedNodes(node, clipped, backdrop, ctx);
        }
    }

    private static bool IsNodeVisible(CompositeNode node) => node switch
    {
        LeafNode l => l.EffectiveNode.Visible && l.EffectiveNode.Opacity > 0.001f,
        GroupNode g => g.EffectiveNode.Visible && g.EffectiveNode.Opacity > 0.001f,
        _ => false
    };

    private static void RenderBaseWithClippedNodes(
        CompositeNode baseNode,
        List<CompositeNode> clippedNodes,
        int[] backdrop,
        RenderContext ctx)
    {
        var visibleClipped = new List<CompositeNode>(clippedNodes.Count);
        foreach (var cn in clippedNodes)
        {
            if (IsNodeVisible(cn)) visibleClipped.Add(cn);
        }
        if (visibleClipped.Count == 0)
        {
            RenderSingleNode(baseNode, backdrop, null, ctx);
            return;
        }

        var baseParsed = baseNode switch
        {
            LeafNode l => l.Parsed,
            GroupNode g => g.Header,
            _ => throw new InvalidOperationException()
        };
        var baseEffective = baseNode switch
        {
            LeafNode l => l.EffectiveNode,
            GroupNode g => g.EffectiveNode,
            _ => throw new InvalidOperationException()
        };
        var blendClippedAsGroup = baseParsed.Extras.BlendClippedAsGroup;
        var pixelCount = ctx.OutW * ctx.OutH;

        var baseIsolated = new int[pixelCount];
        RenderNodePixelsAtFullOpacity(baseNode, baseIsolated, ctx);

        var clipMask = new byte[pixelCount];
        for (var p = 0; p < pixelCount; p++)
            clipMask[p] = (byte)((baseIsolated[p] >> 24) & 0xFF);

        if (blendClippedAsGroup)
        {
            foreach (var clipChild in visibleClipped)
                RenderSingleNode(clipChild, baseIsolated, clipMask, ctx);

            for (var p = 0; p < pixelCount; p++)
            {
                var baseA = clipMask[p] & 0xFF;
                baseIsolated[p] = (baseA << 24) | (baseIsolated[p] & 0x00FFFFFF);
            }

            var fx = baseParsed.Extras.Effects is { MasterEnabled: true } mfx ? mfx : null;
            if (fx != null)
            {
                RenderOuterEffectsBehind(baseIsolated, ctx.OutW, ctx.OutH, ctx.Scale, fx, backdrop);
                ApplyInteriorEffects(baseIsolated, baseIsolated, baseParsed.Extras.FillOpacity, ctx, fx);
            }
            BlendBufferOntoBackdrop(
                baseIsolated, 0, 0, ctx.OutW, ctx.OutH, backdrop, ctx.OutW, ctx.OutH,
                NormalizeBlendKey(baseEffective), baseEffective.Opacity,
                fx != null ? 1f : baseParsed.Extras.FillOpacity, null);
            if (fx?.Stroke != null)
                RenderStrokeEffect(baseIsolated, ctx.OutW, ctx.OutH, ctx.Scale, fx.Stroke, backdrop, baseEffective.Opacity, null);
        }
        else
        {
            RenderSingleNode(baseNode, backdrop, null, ctx);
            foreach (var clipChild in visibleClipped)
                RenderSingleNode(clipChild, backdrop, clipMask, ctx);
        }
    }

    private static void RenderNodePixelsAtFullOpacity(CompositeNode node, int[] target, RenderContext ctx)
    {
        switch (node)
        {
            case GroupNode g:
            {
                RenderChildrenBottomToTop(g.ChildrenTopToBottom, target, ctx);
                var mask = ctx.PixelSource.DecodeLayerMaskForRoi(g.Header, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
                if (mask != null) ApplyMaskInPlace(target, 0, 0, ctx.OutW, ctx.OutH, mask, ctx.OutW);
                break;
            }
            case LeafNode l:
            {
                var adj = l.Parsed.Extras.Adjustment;
                if (adj is PsdAdjustmentSpec.SolidColorFill or PsdAdjustmentSpec.GradientFill)
                {
                    var buf = GenerateFillLayerBuffer(l.Parsed, adj, ctx);
                    var mask = ctx.PixelSource.DecodeLayerMaskForRoi(l.Parsed, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
                    if (mask != null) ApplyMaskInPlace(buf, 0, 0, ctx.OutW, ctx.OutH, mask, ctx.OutW);
                    Array.Copy(buf, 0, target, 0, target.Length);
                }
                else
                {
                    var raster = ctx.PixelSource.DecodeLayerRasterForRoi(
                        l.Parsed, ctx.RoiLeft, ctx.RoiTop, ctx.RoiRight, ctx.RoiBottom, ctx.OutW, ctx.OutH, ctx.Scale);
                    if (raster == null) return;
                    var mask = ctx.PixelSource.DecodeLayerMaskForRoi(l.Parsed, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
                    if (mask != null) ApplyMaskInPlace(raster.Pixels, raster.Left, raster.Top, raster.Width, raster.Height, mask, ctx.OutW);
                    CopyRegionIntoFull(raster, target, ctx.OutW, ctx.OutH);
                }
                break;
            }
        }
    }

    private static void RenderSingleNode(CompositeNode node, int[] backdrop, byte[]? clipAlphaMask, RenderContext ctx)
    {
        switch (node)
        {
            case GroupNode g: RenderGroupNode(g, backdrop, clipAlphaMask, ctx); break;
            case LeafNode l: RenderLeafNode(l, backdrop, clipAlphaMask, ctx); break;
        }
    }

    private static void RenderGroupNode(GroupNode group, int[] backdrop, byte[]? clipAlphaMask, RenderContext ctx)
    {
        var blendKey = NormalizeGroupBlendKey(group.Header, group.EffectiveNode);
        var opacity = Math.Clamp(group.EffectiveNode.Opacity, 0f, 1f);
        var fillOpacity = Math.Clamp(group.Header.Extras.FillOpacity, 0f, 1f);
        var groupMask = ctx.PixelSource.DecodeLayerMaskForRoi(group.Header, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
        var fx = group.Header.Extras.Effects is { MasterEnabled: true } mfx ? mfx : null;

        if (blendKey == "pass")
        {
            var needsSnapshot = opacity < 0.999f || groupMask != null || clipAlphaMask != null || fx != null;
            if (!needsSnapshot)
            {
                RenderChildrenBottomToTop(group.ChildrenTopToBottom, backdrop, ctx);
                return;
            }
            var orig = (int[])backdrop.Clone();
            RenderChildrenBottomToTop(group.ChildrenTopToBottom, backdrop, ctx);
            for (var p = 0; p < backdrop.Length; p++)
            {
                var w = opacity;
                if (groupMask != null) w *= (groupMask[p] & 0xFF) / 255f;
                if (clipAlphaMask != null) w *= (clipAlphaMask[p] & 0xFF) / 255f;
                if (w >= 0.999f) continue;
                if (w <= 0.001f)
                {
                    backdrop[p] = orig[p];
                    continue;
                }
                backdrop[p] = LerpPremulPixel(orig[p], backdrop[p], w);
            }
            return;
        }

        var groupBuf = new int[ctx.OutW * ctx.OutH];
        RenderChildrenBottomToTop(group.ChildrenTopToBottom, groupBuf, ctx);
        if (groupMask != null)
            ApplyMaskInPlace(groupBuf, 0, 0, ctx.OutW, ctx.OutH, groupMask, ctx.OutW);
        if (fx != null)
        {
            RenderOuterEffectsBehind(groupBuf, ctx.OutW, ctx.OutH, ctx.Scale, fx, backdrop);
            ApplyInteriorEffects(groupBuf, groupBuf, fillOpacity, ctx, fx);
        }
        BlendBufferOntoBackdrop(
            groupBuf, 0, 0, ctx.OutW, ctx.OutH, backdrop, ctx.OutW, ctx.OutH,
            blendKey, opacity, fx != null ? 1f : fillOpacity, clipAlphaMask);
        if (fx?.Stroke != null)
            RenderStrokeEffect(groupBuf, ctx.OutW, ctx.OutH, ctx.Scale, fx.Stroke, backdrop, opacity, clipAlphaMask);
    }

    private static void RenderLeafNode(LeafNode leaf, int[] backdrop, byte[]? clipAlphaMask, RenderContext ctx)
    {
        var parsed = leaf.Parsed;
        var effective = leaf.EffectiveNode;
        var blendKey = NormalizeBlendKey(effective);
        var opacity = Math.Clamp(effective.Opacity, 0f, 1f);
        var fillOpacity = Math.Clamp(parsed.Extras.FillOpacity, 0f, 1f);
        var adj = parsed.Extras.Adjustment;
        var fx = parsed.Extras.Effects is { MasterEnabled: true } mfx ? mfx : null;

        if (adj is PsdAdjustmentSpec.SolidColorFill or PsdAdjustmentSpec.GradientFill)
        {
            var mask = ctx.PixelSource.DecodeLayerMaskForRoi(parsed, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
            var fillBuf = GenerateFillLayerBuffer(parsed, adj, ctx);
            if (mask != null) ApplyMaskInPlace(fillBuf, 0, 0, ctx.OutW, ctx.OutH, mask, ctx.OutW);
            BlendWithEffects(fillBuf, 0, 0, ctx.OutW, ctx.OutH, backdrop, ctx, blendKey, opacity, fillOpacity, clipAlphaMask, fx);
            return;
        }

        if (adj != null)
        {
            var mask = ctx.PixelSource.DecodeLayerMaskForRoi(parsed, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
            if (mask == null && parsed.Extras.MaskMeta is { Disabled: false } mm)
            {
                mask = new byte[ctx.OutW * ctx.OutH];
                Array.Fill(mask, (byte)Math.Clamp(mm.DefaultColor, 0, 255));
            }
            ApplyAdjustmentLayerToBackdrop(adj, backdrop, ctx.OutW, ctx.OutH, blendKey, opacity, fillOpacity, mask, clipAlphaMask);
            return;
        }

        var raster = ctx.PixelSource.DecodeLayerRasterForRoi(
            parsed, ctx.RoiLeft, ctx.RoiTop, ctx.RoiRight, ctx.RoiBottom, ctx.OutW, ctx.OutH, ctx.Scale);
        if (raster == null) return;

        var layerMask = ctx.PixelSource.DecodeLayerMaskForRoi(parsed, ctx.RoiLeft, ctx.RoiTop, ctx.OutW, ctx.OutH, ctx.Scale);
        if (layerMask != null)
            ApplyMaskInPlace(raster.Pixels, raster.Left, raster.Top, raster.Width, raster.Height, layerMask, ctx.OutW);

        BlendWithEffects(raster.Pixels, raster.Left, raster.Top, raster.Width, raster.Height, backdrop, ctx, blendKey, opacity, fillOpacity, clipAlphaMask, fx);
    }

    private static void BlendWithEffects(
        int[] srcPixels, int srcLeft, int srcTop, int srcW, int srcH,
        int[] backdrop, RenderContext ctx, string blendKey, float opacity, float fillOpacity,
        byte[]? clipAlphaMask, PsdLayerEffects? fx)
    {
        if (fx == null)
        {
            BlendBufferOntoBackdrop(srcPixels, srcLeft, srcTop, srcW, srcH, backdrop, ctx.OutW, ctx.OutH, blendKey, opacity, fillOpacity, clipAlphaMask);
            return;
        }

        int[] fullBuf;
        if (srcLeft == 0 && srcTop == 0 && srcW == ctx.OutW && srcH == ctx.OutH)
        {
            fullBuf = srcPixels;
        }
        else
        {
            fullBuf = new int[ctx.OutW * ctx.OutH];
            for (var y = 0; y < srcH; y++)
            {
                var dy = srcTop + y;
                if (dy < 0 || dy >= ctx.OutH) continue;
                var rowDst = dy * ctx.OutW;
                var rowSrc = y * srcW;
                for (var x = 0; x < srcW; x++)
                {
                    var dx = srcLeft + x;
                    if (dx >= 0 && dx < ctx.OutW)
                        fullBuf[rowDst + dx] = srcPixels[rowSrc + x];
                }
            }
        }

        RenderOuterEffectsBehind(fullBuf, ctx.OutW, ctx.OutH, ctx.Scale, fx, backdrop);
        var hasInteriorOverlay = fx.SolidFill != null || fx.GradientFill != null || fx.InnerShadow != null || fx.InnerGlow != null;
        var effectiveBuf = hasInteriorOverlay ? (int[])fullBuf.Clone() : fullBuf;
        if (hasInteriorOverlay)
            ApplyInteriorEffects(effectiveBuf, fullBuf, fillOpacity, ctx, fx);

        BlendBufferOntoBackdrop(
            effectiveBuf, 0, 0, ctx.OutW, ctx.OutH, backdrop, ctx.OutW, ctx.OutH,
            blendKey, opacity, hasInteriorOverlay ? 1f : fillOpacity, clipAlphaMask);
        if (fx.Stroke != null)
            RenderStrokeEffect(fullBuf, ctx.OutW, ctx.OutH, ctx.Scale, fx.Stroke, backdrop, opacity, clipAlphaMask);
    }

    private static int[] GenerateFillLayerBuffer(ParsedPsdLayer parsed, PsdAdjustmentSpec adj, RenderContext ctx)
    {
        var outBuf = new int[ctx.OutW * ctx.OutH];
        if (adj is PsdAdjustmentSpec.SolidColorFill sf)
        {
            var packed = unchecked((int)0xFF000000) | (sf.ColorSrgb & 0x00FFFFFF);
            Array.Fill(outBuf, packed);
        }
        else if (adj is PsdAdjustmentSpec.GradientFill gf)
        {
            var g = gf.Gradient;
            var hasLayerBox = parsed.Node.BoundsRight > parsed.Node.BoundsLeft && parsed.Node.BoundsBottom > parsed.Node.BoundsTop;
            var boxLeft = g.AlignWithLayer && hasLayerBox ? (float)parsed.Node.BoundsLeft : 0f;
            var boxTop = g.AlignWithLayer && hasLayerBox ? (float)parsed.Node.BoundsTop : 0f;
            var boxW = g.AlignWithLayer && hasLayerBox ? (float)(parsed.Node.BoundsRight - parsed.Node.BoundsLeft) : ctx.Doc.Header.Width;
            var boxH = g.AlignWithLayer && hasLayerBox ? (float)(parsed.Node.BoundsBottom - parsed.Node.BoundsTop) : ctx.Doc.Header.Height;
            var invScale = 1f / ctx.Scale;
            for (var y = 0; y < ctx.OutH; y++)
            {
                var py = ctx.RoiTop + (y + 0.5f) * invScale;
                var row = y * ctx.OutW;
                for (var x = 0; x < ctx.OutW; x++)
                {
                    var px = ctx.RoiLeft + (x + 0.5f) * invScale;
                    var t = g.ComputeParameterAt(px, py, boxLeft, boxTop, boxW, boxH);
                    outBuf[row + x] = g.Evaluate(t);
                }
            }
        }
        return outBuf;
    }

    private static void ApplyAdjustmentLayerToBackdrop(
        PsdAdjustmentSpec spec,
        int[] backdrop,
        int outW,
        int outH,
        string blendKey,
        float opacity,
        float fillOpacity,
        byte[]? layerMask,
        byte[]? clipAlphaMask)
    {
        var effOp = Math.Clamp(opacity * fillOpacity, 0f, 1f);
        if (effOp <= 0.001f) return;
        var special8 = IsSpecial8Mode(blendKey);

        for (var p = 0; p < backdrop.Length; p++)
        {
            var d = backdrop[p];
            var da = (d >> 24) & 0xFF;
            if (da == 0) continue;

            var maskFactor = effOp;
            if (layerMask != null) maskFactor *= (layerMask[p] & 0xFF) / 255f;
            if (clipAlphaMask != null) maskFactor *= (clipAlphaMask[p] & 0xFF) / 255f;
            if (maskFactor <= 0.001f) continue;

            var dr = (d >> 16) & 0xFF;
            var dg = (d >> 8) & 0xFF;
            var db = d & 0xFF;

            var adjRgb = PsdAdjustmentEngine.ApplyAdjustment(spec, dr, dg, db);
            var sr = (adjRgb >> 16) & 0xFF;
            var sg = (adjRgb >> 8) & 0xFF;
            var sb = adjRgb & 0xFF;

            int finalRgb;
            if (blendKey == "norm")
            {
                var or = Math.Clamp(PsdMath.RoundToInt(dr + (sr - dr) * maskFactor), 0, 255);
                var og = Math.Clamp(PsdMath.RoundToInt(dg + (sg - dg) * maskFactor), 0, 255);
                var ob = Math.Clamp(PsdMath.RoundToInt(db + (sb - db) * maskFactor), 0, 255);
                finalRgb = (or << 16) | (og << 8) | ob;
            }
            else
            {
                var (br, bg, bb) = EvaluateBlendRgb(
                    dr / 255f, dg / 255f, db / 255f,
                    sr / 255f, sg / 255f, sb / 255f,
                    blendKey, special8 ? fillOpacity : 1f, p % outW, p / outW, maskFactor);
                var blendW = special8 ? Math.Clamp(maskFactor / MathF.Max(1e-4f, fillOpacity), 0f, 1f) : maskFactor;
                var or = Math.Clamp(PsdMath.RoundToInt((dr / 255f + (br - dr / 255f) * blendW) * 255f), 0, 255);
                var og = Math.Clamp(PsdMath.RoundToInt((dg / 255f + (bg - dg / 255f) * blendW) * 255f), 0, 255);
                var ob = Math.Clamp(PsdMath.RoundToInt((db / 255f + (bb - db / 255f) * blendW) * 255f), 0, 255);
                finalRgb = (or << 16) | (og << 8) | ob;
            }

            backdrop[p] = (da << 24) | finalRgb;
        }
    }

    private static void RenderOuterEffectsBehind(
        int[] shapeBuf, int w, int h, float scale, PsdLayerEffects fx, int[] backdrop)
    {
        var count = w * h;
        var alphaBase = new float[count];
        for (var i = 0; i < count; i++) alphaBase[i] = ((shapeBuf[i] >> 24) & 0xFF) / 255f;

        if (fx.OuterGlow is { } glow)
        {
            var blurRadius = Math.Max(1, PsdMath.RoundToInt(glow.SizePx * scale * 0.5f));
            var glowAlpha = ApplyChokeAndBlur(alphaBase, w, h, glow.ChokeOrSpreadPct, blurRadius);
            var effectBuf = new int[count];
            for (var p = 0; p < count; p++)
            {
                var a = glowAlpha[p];
                if (glow.LayerKnocksOut) a = MathF.Max(0f, a - alphaBase[p]);
                var aInt = Math.Clamp(PsdMath.RoundToInt(a * 255f), 0, 255);
                if (aInt > 0) effectBuf[p] = (aInt << 24) | (glow.ColorSrgb & 0x00FFFFFF);
            }
            BlendBufferOntoBackdrop(effectBuf, 0, 0, w, h, backdrop, w, h, glow.BlendKey, glow.Opacity, 1f, null);
        }

        if (fx.DropShadow is { } sh)
        {
            var rad = sh.AngleDeg * Math.PI / 180.0;
            var dx = PsdMath.RoundToInt(-Math.Cos(rad) * sh.DistancePx * scale);
            var dy = PsdMath.RoundToInt(Math.Sin(rad) * sh.DistancePx * scale);
            var shifted = new float[count];
            for (var y = 0; y < h; y++)
            {
                var sy = y - dy;
                if (sy < 0 || sy >= h) continue;
                var dstRow = y * w;
                var srcRow = sy * w;
                for (var x = 0; x < w; x++)
                {
                    var sx = x - dx;
                    if (sx >= 0 && sx < w) shifted[dstRow + x] = alphaBase[srcRow + sx];
                }
            }
            var blurRadius = Math.Max(0, PsdMath.RoundToInt(sh.SizePx * scale * 0.5f));
            var blurred = ApplyChokeAndBlur(shifted, w, h, sh.ChokeOrSpreadPct, blurRadius);
            var effectBuf = new int[count];
            for (var p = 0; p < count; p++)
            {
                var a = blurred[p];
                if (sh.LayerKnocksOut) a = MathF.Max(0f, a * (1f - alphaBase[p]));
                var aInt = Math.Clamp(PsdMath.RoundToInt(a * 255f), 0, 255);
                if (aInt > 0) effectBuf[p] = (aInt << 24) | (sh.ColorSrgb & 0x00FFFFFF);
            }
            BlendBufferOntoBackdrop(effectBuf, 0, 0, w, h, backdrop, w, h, sh.BlendKey, sh.Opacity, 1f, null);
        }
    }

    private static void ApplyInteriorEffects(
        int[] dstBuf, int[] origShapeBuf, float fillOpacity, RenderContext ctx, PsdLayerEffects fx)
    {
        var w = ctx.OutW;
        var h = ctx.OutH;
        var count = w * h;

        for (var p = 0; p < count; p++)
        {
            var orig = origShapeBuf[p];
            var shapeA = (orig >> 24) & 0xFF;
            if (shapeA == 0)
            {
                dstBuf[p] = 0;
                continue;
            }
            var bodyA = Math.Clamp(PsdMath.RoundToInt(shapeA * fillOpacity), 0, 255);
            dstBuf[p] = (bodyA << 24) | (orig & 0x00FFFFFF);
        }

        if (fx.GradientFill is { } gFill)
        {
            var gradBuf = new int[count];
            var invScale = 1f / ctx.Scale;
            var g = gFill.Gradient;
            var docW = MathF.Max(1f, ctx.Doc.Header.Width);
            var docH = MathF.Max(1f, ctx.Doc.Header.Height);
            for (var p = 0; p < count; p++)
            {
                var shapeA = (origShapeBuf[p] >> 24) & 0xFF;
                if (shapeA == 0) continue;
                var x = p % w;
                var y = p / w;
                var px = ctx.RoiLeft + (x + 0.5f) * invScale;
                var py = ctx.RoiTop + (y + 0.5f) * invScale;
                var t = g.ComputeParameterAt(px, py, 0f, 0f, docW, docH);
                var gArgb = g.Evaluate(t);
                var ga = (((gArgb >> 24) & 0xFF) * shapeA + 127) / 255;
                gradBuf[p] = (ga << 24) | (gArgb & 0x00FFFFFF);
            }
            BlendBufferOntoBackdrop(gradBuf, 0, 0, w, h, dstBuf, w, h, gFill.BlendKey, gFill.Opacity, 1f, null);
        }

        if (fx.SolidFill is { } soFi)
        {
            var overlayBuf = new int[count];
            var clr = soFi.ColorSrgb & 0x00FFFFFF;
            for (var p = 0; p < count; p++)
            {
                var shapeA = (origShapeBuf[p] >> 24) & 0xFF;
                if (shapeA > 0) overlayBuf[p] = (shapeA << 24) | clr;
            }
            BlendBufferOntoBackdrop(overlayBuf, 0, 0, w, h, dstBuf, w, h, soFi.BlendKey, soFi.Opacity, 1f, null);
        }

        if (fx.InnerShadow != null || fx.InnerGlow != null)
        {
            var invAlpha = new float[count];
            for (var i = 0; i < count; i++) invAlpha[i] = 1f - (((origShapeBuf[i] >> 24) & 0xFF) / 255f);

            if (fx.InnerGlow is { } ig)
            {
                var radius = Math.Max(1, PsdMath.RoundToInt(ig.SizePx * ctx.Scale * 0.5f));
                var blurred = ApplyChokeAndBlur(invAlpha, w, h, ig.ChokeOrSpreadPct, radius);
                var glowBuf = new int[count];
                for (var p = 0; p < count; p++)
                {
                    var shapeA = ((origShapeBuf[p] >> 24) & 0xFF) / 255f;
                    if (shapeA <= 0f) continue;
                    var raw = ig.InnerGlowFromCenter ? 1f - blurred[p] : blurred[p];
                    var aInt = Math.Clamp(PsdMath.RoundToInt(raw * shapeA * 255f), 0, 255);
                    if (aInt > 0) glowBuf[p] = (aInt << 24) | (ig.ColorSrgb & 0x00FFFFFF);
                }
                BlendBufferOntoBackdrop(glowBuf, 0, 0, w, h, dstBuf, w, h, ig.BlendKey, ig.Opacity, 1f, null);
            }

            if (fx.InnerShadow is { } ishw)
            {
                var rad = ishw.AngleDeg * Math.PI / 180.0;
                var dx = PsdMath.RoundToInt(-Math.Cos(rad) * ishw.DistancePx * ctx.Scale);
                var dy = PsdMath.RoundToInt(Math.Sin(rad) * ishw.DistancePx * ctx.Scale);
                var shifted = new float[count];
                for (var y = 0; y < h; y++)
                {
                    var sy = y - dy;
                    var dstRow = y * w;
                    for (var x = 0; x < w; x++)
                    {
                        var sx = x - dx;
                        shifted[dstRow + x] = (sy >= 0 && sy < h && sx >= 0 && sx < w) ? invAlpha[sy * w + sx] : 1f;
                    }
                }
                var radius = Math.Max(1, PsdMath.RoundToInt(ishw.SizePx * ctx.Scale * 0.5f));
                var blurred = ApplyChokeAndBlur(shifted, w, h, ishw.ChokeOrSpreadPct, radius);
                var shBuf = new int[count];
                for (var p = 0; p < count; p++)
                {
                    var shapeA = ((origShapeBuf[p] >> 24) & 0xFF) / 255f;
                    if (shapeA <= 0f) continue;
                    var aInt = Math.Clamp(PsdMath.RoundToInt(blurred[p] * shapeA * 255f), 0, 255);
                    if (aInt > 0) shBuf[p] = (aInt << 24) | (ishw.ColorSrgb & 0x00FFFFFF);
                }
                BlendBufferOntoBackdrop(shBuf, 0, 0, w, h, dstBuf, w, h, ishw.BlendKey, ishw.Opacity, 1f, null);
            }
        }

        for (var p = 0; p < count; p++)
        {
            var maxA = (origShapeBuf[p] >> 24) & 0xFF;
            var curA = (dstBuf[p] >> 24) & 0xFF;
            if (curA > maxA)
                dstBuf[p] = (maxA << 24) | (dstBuf[p] & 0x00FFFFFF);
        }
    }

    private static void RenderStrokeEffect(
        int[] shapeBuf, int w, int h, float scale, StrokeEffect stroke, int[] backdrop, float layerOpacity, byte[]? clipAlphaMask)
    {
        var radiusPx = Math.Max(1, PsdMath.RoundToInt(stroke.SizePx * scale));
        var count = w * h;
        var alphaBase = new float[count];
        for (var i = 0; i < count; i++) alphaBase[i] = ((shapeBuf[i] >> 24) & 0xFF) / 255f;

        var outerR = stroke.Position switch
        {
            "InsF" => 0,
            "CtrF" => Math.Max(1, radiusPx / 2),
            _ => radiusPx
        };
        var innerR = stroke.Position switch
        {
            "OutF" => 0,
            "CtrF" => Math.Max(1, (radiusPx + 1) / 2),
            _ => radiusPx
        };

        var dilated = outerR > 0 ? MorphDilateAlpha(alphaBase, w, h, outerR) : alphaBase;
        var eroded = innerR > 0 ? MorphErodeAlpha(alphaBase, w, h, innerR) : alphaBase;

        var strokeBuf = new int[count];
        for (var p = 0; p < count; p++)
        {
            var edgeA = Math.Clamp(dilated[p] - eroded[p], 0f, 1f);
            var aInt = Math.Clamp(PsdMath.RoundToInt(edgeA * 255f), 0, 255);
            if (aInt == 0) continue;
            int rgb;
            if (stroke.Gradient is { } grad)
            {
                var x = p % w;
                var y = p / w;
                var t = grad.ComputeParameterAt(x, y, 0f, 0f, w, h);
                rgb = grad.Evaluate(t) & 0x00FFFFFF;
            }
            else
            {
                rgb = stroke.ColorSrgb & 0x00FFFFFF;
            }
            strokeBuf[p] = (aInt << 24) | rgb;
        }
        BlendBufferOntoBackdrop(strokeBuf, 0, 0, w, h, backdrop, w, h, stroke.BlendKey, stroke.Opacity * layerOpacity, 1f, clipAlphaMask);
    }

    private static float[] MorphDilateAlpha(float[] src, int w, int h, int r)
    {
        var tmp = new float[src.Length];
        var outArr = new float[src.Length];
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                var m = 0f;
                var x0 = Math.Max(0, x - r);
                var x1 = Math.Min(w - 1, x + r);
                for (var xx = x0; xx <= x1; xx++)
                {
                    var v = src[row + xx];
                    if (v > m) m = v;
                }
                tmp[row + x] = m;
            }
        }
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            var y0 = Math.Max(0, y - r);
            var y1 = Math.Min(h - 1, y + r);
            for (var x = 0; x < w; x++)
            {
                var m = 0f;
                for (var yy = y0; yy <= y1; yy++)
                {
                    var v = tmp[yy * w + x];
                    if (v > m) m = v;
                }
                outArr[row + x] = m;
            }
        }
        return outArr;
    }

    private static float[] MorphErodeAlpha(float[] src, int w, int h, int r)
    {
        var tmp = new float[src.Length];
        var outArr = new float[src.Length];
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                var m = 1f;
                var x0 = Math.Max(0, x - r);
                var x1 = Math.Min(w - 1, x + r);
                for (var xx = x0; xx <= x1; xx++)
                {
                    var v = src[row + xx];
                    if (v < m) m = v;
                }
                tmp[row + x] = m;
            }
        }
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            var y0 = Math.Max(0, y - r);
            var y1 = Math.Min(h - 1, y + r);
            for (var x = 0; x < w; x++)
            {
                var m = 1f;
                for (var yy = y0; yy <= y1; yy++)
                {
                    var v = tmp[yy * w + x];
                    if (v < m) m = v;
                }
                outArr[row + x] = m;
            }
        }
        return outArr;
    }

    private static float[] ApplyChokeAndBlur(float[] src, int w, int h, float chokePct, int radius)
    {
        var spread = Math.Clamp(chokePct / 100f, 0f, 1f);
        var dilated = spread > 0.01f && radius > 0
            ? MorphDilateAlpha(src, w, h, Math.Max(1, PsdMath.RoundToInt(radius * spread)))
            : src;
        var blurred = radius > 0 ? GaussianBoxBlurFloat(dilated, w, h, radius) : (float[])dilated.Clone();
        if (spread > 0.01f)
        {
            var gain = 1f / MathF.Max(0.1f, 1f - spread * 0.85f);
            for (var i = 0; i < blurred.Length; i++)
                blurred[i] = Math.Clamp(blurred[i] * gain, 0f, 1f);
        }
        return blurred;
    }

    internal static float[] GaussianBoxBlurFloat(float[] src, int w, int h, int radius)
    {
        if (radius <= 0 || w <= 1 || h <= 1) return (float[])src.Clone();
        var cur = (float[])src.Clone();
        var tmp = new float[src.Length];
        var r = Math.Min(Math.Max(w, h), Math.Max(1, PsdMath.RoundToInt(radius / 1.5f)));
        var win = 2 * r + 1;
        var invWin = 1f / win;

        for (var pass = 0; pass < 2; pass++)
        {
            for (var y = 0; y < h; y++)
            {
                var row = y * w;
                var sum = 0f;
                for (var dx = -r; dx <= r; dx++)
                    sum += cur[row + Math.Clamp(dx, 0, w - 1)];
                for (var x = 0; x < w; x++)
                {
                    tmp[row + x] = sum * invWin;
                    var addIdx = Math.Clamp(x + r + 1, 0, w - 1);
                    var remIdx = Math.Clamp(x - r, 0, w - 1);
                    sum += cur[row + addIdx] - cur[row + remIdx];
                }
            }
            for (var x = 0; x < w; x++)
            {
                var sum = 0f;
                for (var dy = -r; dy <= r; dy++)
                    sum += tmp[Math.Clamp(dy, 0, h - 1) * w + x];
                for (var y = 0; y < h; y++)
                {
                    cur[y * w + x] = Math.Clamp(sum * invWin, 0f, 1f);
                    var addY = Math.Clamp(y + r + 1, 0, h - 1);
                    var remY = Math.Clamp(y - r, 0, h - 1);
                    sum += tmp[addY * w + x] - tmp[remY * w + x];
                }
            }
        }
        return cur;
    }

    private static void ApplyMaskInPlace(
        int[] pixels, int bufLeft, int bufTop, int bufW, int bufH, byte[] maskFull, int fullW)
    {
        var fullH = maskFull.Length / fullW;
        for (var y = 0; y < bufH; y++)
        {
            var gy = bufTop + y;
            if (gy < 0 || gy >= fullH) continue;
            var rowSrc = y * bufW;
            var rowMask = gy * fullW;
            for (var x = 0; x < bufW; x++)
            {
                var gx = bufLeft + x;
                if (gx < 0 || gx >= fullW) continue;
                var argb = pixels[rowSrc + x];
                var a = (argb >> 24) & 0xFF;
                if (a == 0) continue;
                var ma = maskFull[rowMask + gx] & 0xFF;
                var combined = (a * ma + 127) / 255;
                pixels[rowSrc + x] = (combined << 24) | (argb & 0x00FFFFFF);
            }
        }
    }

    private static void CopyRegionIntoFull(ScaledRasterBuffer src, int[] full, int fullW, int fullH)
    {
        for (var y = 0; y < src.Height; y++)
        {
            var dy = src.Top + y;
            if (dy < 0 || dy >= fullH) continue;
            var dstRow = dy * fullW;
            var srcRow = y * src.Width;
            for (var x = 0; x < src.Width; x++)
            {
                var dx = src.Left + x;
                if (dx >= 0 && dx < fullW)
                    full[dstRow + dx] = src.Pixels[srcRow + x];
            }
        }
    }

    internal static void BlendBufferOntoBackdrop(
        int[] src, int srcLeft, int srcTop, int srcW, int srcH,
        int[] backdrop, int outW, int outH,
        string blendKey, float opacity, float fillOpacity, byte[]? clipAlphaMask)
    {
        var op = Math.Clamp(opacity, 0f, 1f);
        var fill = Math.Clamp(fillOpacity, 0f, 1f);
        if (op <= 0.001f || fill <= 0.001f) return;

        var special8 = IsSpecial8Mode(blendKey);
        var startY = Math.Max(0, srcTop);
        var endY = Math.Min(outH, srcTop + srcH);
        var startX = Math.Max(0, srcLeft);
        var endX = Math.Min(outW, srcLeft + srcW);
        if (startY >= endY || startX >= endX) return;

        for (var y = startY; y < endY; y++)
        {
            var sy = y - srcTop;
            var srcRow = sy * srcW - srcLeft;
            var dstRow = y * outW;
            for (var x = startX; x < endX; x++)
            {
                var s = src[srcRow + x];
                var saByte = (s >> 24) & 0xFF;
                if (saByte == 0) continue;

                var sa = (saByte / 255f) * op;
                if (clipAlphaMask != null)
                    sa *= (clipAlphaMask[dstRow + x] & 0xFF) / 255f;
                if (sa <= 1e-4f) continue;

                var sr = ((s >> 16) & 0xFF) / 255f;
                var sg = ((s >> 8) & 0xFF) / 255f;
                var sb = (s & 0xFF) / 255f;

                var d = backdrop[dstRow + x];
                var daByte = (d >> 24) & 0xFF;

                if (blendKey == "diss")
                {
                    var threshold = sa * fill;
                    if (SpatialHash(x, y) < threshold)
                    {
                        var rr = Math.Clamp(PsdMath.RoundToInt(sr * 255f), 0, 255);
                        var rg = Math.Clamp(PsdMath.RoundToInt(sg * 255f), 0, 255);
                        var rb = Math.Clamp(PsdMath.RoundToInt(sb * 255f), 0, 255);
                        backdrop[dstRow + x] = unchecked((int)0xFF000000) | (rr << 16) | (rg << 8) | rb;
                    }
                    continue;
                }

                if (daByte == 0)
                {
                    var outA0 = Math.Clamp(PsdMath.RoundToInt(sa * fill * 255f), 0, 255);
                    backdrop[dstRow + x] = (outA0 << 24) | (s & 0x00FFFFFF);
                    continue;
                }

                var da = daByte / 255f;
                var br = ((d >> 16) & 0xFF) / 255f;
                var bg = ((d >> 8) & 0xFF) / 255f;
                var bb = (d & 0xFF) / 255f;

                var aBlendOnBackdrop = special8 ? sa : sa * fill;
                var aOnEmpty = sa * fill;
                var ao = da + aOnEmpty * (1f - da);
                if (ao <= 1e-5f)
                {
                    backdrop[dstRow + x] = 0;
                    continue;
                }

                if (blendKey == "norm")
                {
                    var invA = 1f - aBlendOnBackdrop;
                    var keepD = invA * da;
                    var putS = aBlendOnBackdrop;
                    var outR0 = Math.Clamp(PsdMath.RoundToInt((keepD * br + putS * sr) / ao * 255f), 0, 255);
                    var outG0 = Math.Clamp(PsdMath.RoundToInt((keepD * bg + putS * sg) / ao * 255f), 0, 255);
                    var outB0 = Math.Clamp(PsdMath.RoundToInt((keepD * bb + putS * sb) / ao * 255f), 0, 255);
                    var outA0 = Math.Clamp(PsdMath.RoundToInt(ao * 255f), 0, 255);
                    backdrop[dstRow + x] = (outA0 << 24) | (outR0 << 16) | (outG0 << 8) | outB0;
                    continue;
                }

                var (mr, mg, mb) = EvaluateBlendRgb(br, bg, bb, sr, sg, sb, blendKey, fill, x, y, sa);

                var invAs = 1f - aBlendOnBackdrop;
                var invAb = 1f - da;
                var bothA = aBlendOnBackdrop * da;
                var pr = invAs * da * br + invAb * aOnEmpty * sr + bothA * mr;
                var pg = invAs * da * bg + invAb * aOnEmpty * sg + bothA * mg;
                var pb = invAs * da * bb + invAb * aOnEmpty * sb + bothA * mb;

                var outR = Math.Clamp(PsdMath.RoundToInt(pr / ao * 255f), 0, 255);
                var outG = Math.Clamp(PsdMath.RoundToInt(pg / ao * 255f), 0, 255);
                var outB = Math.Clamp(PsdMath.RoundToInt(pb / ao * 255f), 0, 255);
                var outA = Math.Clamp(PsdMath.RoundToInt(ao * 255f), 0, 255);
                backdrop[dstRow + x] = (outA << 24) | (outR << 16) | (outG << 8) | outB;
            }
        }
    }

    internal static bool IsSpecial8Mode(string blendKey) =>
        blendKey is "idiv" or "lbrn" or "div " or "lddg" or "vLit" or "lLit" or "hMix" or "diff";

    internal static (float R, float G, float B) EvaluateBlendRgb(
        float cbR, float cbG, float cbB,
        float csR, float csG, float csB,
        string blendKey,
        float fill,
        int x = 0,
        int y = 0,
        float alpha = 1f)
    {
        switch (blendKey)
        {
            case "norm": return (csR, csG, csB);
            case "diss": return SpatialHash(x, y) < alpha * fill ? (csR, csG, csB) : (cbR, cbG, cbB);
            case "dkCl": return Lum(csR, csG, csB) < Lum(cbR, cbG, cbB) ? (csR, csG, csB) : (cbR, cbG, cbB);
            case "lgCl": return Lum(csR, csG, csB) > Lum(cbR, cbG, cbB) ? (csR, csG, csB) : (cbR, cbG, cbB);
            case "hue ":
            {
                var s = Sat(cbR, cbG, cbB);
                var l = Lum(cbR, cbG, cbB);
                var (sr, sg, sb) = SetSat(csR, csG, csB, s);
                return SetLumClip(sr, sg, sb, l);
            }
            case "sat ":
            {
                var s = Sat(csR, csG, csB);
                var l = Lum(cbR, cbG, cbB);
                var (sr, sg, sb) = SetSat(cbR, cbG, cbB, s);
                return SetLumClip(sr, sg, sb, l);
            }
            case "colr": return SetLumClip(csR, csG, csB, Lum(cbR, cbG, cbB));
            case "lum ": return SetLumClip(cbR, cbG, cbB, Lum(csR, csG, csB));
            default:
                return (
                    BlendChannel(cbR, csR, blendKey, fill),
                    BlendChannel(cbG, csG, blendKey, fill),
                    BlendChannel(cbB, csB, blendKey, fill));
        }
    }

    private static float BlendChannel(float cb, float cs, string blendKey, float fill)
    {
        switch (blendKey)
        {
            case "dark": return MathF.Min(cb, cs);
            case "mul ": return cb * cs;
            case "idiv":
            {
                var s = 1f - fill + fill * cs;
                if (cb >= 1f) return 1f;
                if (s <= 1e-6f) return 0f;
                return Math.Clamp(1f - MathF.Min(1f, (1f - cb) / s), 0f, 1f);
            }
            case "lbrn":
            {
                var s = 1f - fill + fill * cs;
                return Math.Clamp(cb + s - 1f, 0f, 1f);
            }
            case "lite": return MathF.Max(cb, cs);
            case "scrn": return cb + cs - cb * cs;
            case "div ":
            {
                var s = fill * cs;
                if (cb <= 0f) return 0f;
                if (s >= 0.99999f) return 1f;
                return Math.Clamp(MathF.Min(1f, cb / (1f - s)), 0f, 1f);
            }
            case "lddg": return Math.Clamp(cb + fill * cs, 0f, 1f);
            case "over": return cb <= 0.5f ? 2f * cb * cs : 1f - 2f * (1f - cb) * (1f - cs);
            case "sLit":
                if (cs <= 0.5f)
                    return Math.Clamp(cb - (1f - 2f * cs) * cb * (1f - cb), 0f, 1f);
                var d = cb <= 0.25f ? ((16f * cb - 12f) * cb + 4f) * cb : MathF.Sqrt(cb);
                return Math.Clamp(cb + (2f * cs - 1f) * (d - cb), 0f, 1f);
            case "hLit": return cs <= 0.5f ? 2f * cb * cs : 1f - 2f * (1f - cb) * (1f - cs);
            case "vLit":
            {
                var s = 0.5f * (1f - fill) + fill * cs;
                if (s <= 0.5f)
                {
                    var sBurn = 2f * s;
                    if (sBurn <= 1e-6f) return cb >= 1f ? 1f : 0f;
                    return Math.Clamp(1f - MathF.Min(1f, (1f - cb) / sBurn), 0f, 1f);
                }
                var sDodge = 2f * (s - 0.5f);
                if (cb <= 0f) return 0f;
                if (sDodge >= 0.99999f) return 1f;
                return Math.Clamp(MathF.Min(1f, cb / (1f - sDodge)), 0f, 1f);
            }
            case "lLit":
            {
                var s = 0.5f * (1f - fill) + fill * cs;
                return Math.Clamp(cb + 2f * s - 1f, 0f, 1f);
            }
            case "pLit": return cs <= 0.5f ? MathF.Min(cb, 2f * cs) : MathF.Max(cb, 2f * cs - 1f);
            case "hMix":
                return fill >= 0.9999f
                    ? (cb + cs >= 1f ? 1f : 0f)
                    : Math.Clamp((cb - (1f - cs) * fill) / (1f - fill), 0f, 1f);
            case "diff": return MathF.Abs(cb - fill * cs);
            case "smud": return cb + cs - 2f * cb * cs;
            case "fsub": return MathF.Max(0f, cb - cs);
            case "fdiv": return cs <= 1e-6f ? 1f : MathF.Min(1f, cb / cs);
            default: return cs;
        }
    }

    private static float Lum(float r, float g, float b) => 0.3f * r + 0.59f * g + 0.11f * b;

    private static float Sat(float r, float g, float b) => MathF.Max(r, MathF.Max(g, b)) - MathF.Min(r, MathF.Min(g, b));

    private static (float R, float G, float B) SetSat(float r, float g, float b, float s)
    {
        Span<float> c = stackalloc float[3];
        c[0] = r; c[1] = g; c[2] = b;
        int iMin = 0, iMid = 1, iMax = 2;
        if (c[iMin] > c[iMid]) (iMin, iMid) = (iMid, iMin);
        if (c[iMid] > c[iMax]) (iMid, iMax) = (iMax, iMid);
        if (c[iMin] > c[iMid]) (iMin, iMid) = (iMid, iMin);

        if (c[iMax] > c[iMin])
        {
            c[iMid] = ((c[iMid] - c[iMin]) * s) / (c[iMax] - c[iMin]);
            c[iMax] = s;
        }
        else
        {
            c[iMid] = 0f;
            c[iMax] = 0f;
        }
        c[iMin] = 0f;
        return (c[0], c[1], c[2]);
    }

    private static (float R, float G, float B) SetLumClip(float r, float g, float b, float targetL) =>
        PsdAdjustmentEngine.SetLumClip(r, g, b, targetL);

    private static float SpatialHash(int x, int y)
    {
        unchecked
        {
            var h = (uint)(x * 374761393) ^ (uint)(y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFu) / 65535f;
        }
    }

    private static int LerpPremulPixel(int a, int b, float t)
    {
        var aA = ((a >> 24) & 0xFF) / 255f;
        var bA = ((b >> 24) & 0xFF) / 255f;
        var outA = aA + (bA - aA) * t;
        if (outA <= 1e-5f) return 0;
        var aR = ((a >> 16) & 0xFF) / 255f * aA;
        var aG = ((a >> 8) & 0xFF) / 255f * aA;
        var aB = (a & 0xFF) / 255f * aA;
        var bR = ((b >> 16) & 0xFF) / 255f * bA;
        var bG = ((b >> 8) & 0xFF) / 255f * bA;
        var bB = (b & 0xFF) / 255f * bA;
        var oR = Math.Clamp(PsdMath.RoundToInt((aR + (bR - aR) * t) / outA * 255f), 0, 255);
        var oG = Math.Clamp(PsdMath.RoundToInt((aG + (bG - aG) * t) / outA * 255f), 0, 255);
        var oB = Math.Clamp(PsdMath.RoundToInt((aB + (bB - aB) * t) / outA * 255f), 0, 255);
        var oAlpha = Math.Clamp(PsdMath.RoundToInt(outA * 255f), 0, 255);
        return (oAlpha << 24) | (oR << 16) | (oG << 8) | oB;
    }

    private static string NormalizeBlendKey(PsdLayerNode effective)
    {
        var k = effective.BlendKey;
        if (k == "pass") return "norm";
        return k.Length >= 4 ? k[..4] : k.PadRight(4, ' ');
    }

    private static string NormalizeGroupBlendKey(ParsedPsdLayer header, PsdLayerNode effective)
    {
        var explicitKey = header.Extras.SectionDividerBlendKey;
        var candidate = effective.BlendKey != header.Node.BlendKey
            ? effective.BlendKey
            : (explicitKey ?? effective.BlendKey);
        return candidate.Length >= 4 ? candidate[..4] : candidate.PadRight(4, ' ');
    }
}
