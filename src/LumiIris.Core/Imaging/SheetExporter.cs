using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using SkiaSharp;

namespace LumiIris.Core.Imaging;

public sealed class SheetExporter
{
    private const double MaxExportPixels = 260_000_000.0;

    private enum PrintRenderPass
    {
        All,
        BackgroundOnly,
        EyeBaseOnly,
        StemArtworkOnly,
        GuidesAndOverlaysOnly
    }

    private enum ShowcaseRenderPass
    {
        All,
        BackgroundAndCardsOnly,
        EyeBaseOnly,
        StemArtworkOnly,
        TextAndWatermarkOnly
    }

    public Task<string> ExportPrintPngAsync(
        LayoutPage page,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        LayoutConfig config,
        string outputFilePath,
        bool includeIrisGuide = false) => Task.Run(() =>
    {
        var reqDpi = Math.Clamp(config.Dpi, 150, 2400);
        var rawW = UnitConverter.MmToPxFloat(page.WidthMm, reqDpi);
        var rawH = UnitConverter.MmToPxFloat(page.HeightMm, reqDpi);
        var rawPx = (double)rawW * rawH;
        var curDpi = rawPx > MaxExportPixels ? Math.Max(150f, reqDpi * (float)Math.Sqrt(MaxExportPixels / rawPx)) : reqDpi;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var pxPerMm = curDpi / 25.4f;
            var outW = Math.Max(100, (int)MathF.Round(page.WidthMm * pxPerMm));
            var outH = Math.Max(100, (int)MathF.Round(page.HeightMm * pxPerMm));
            try
            {
                using var outBmp = SkiaBitmapCodec.CreateBlankBitmap(outW, outH);
                using var canvas = new SKCanvas(outBmp);
                var processed = new Dictionary<string, SKBitmap>();
                var resampled = new Dictionary<string, SKBitmap>();
                try
                {
                    DrawPrintPageOnSkiaCanvas(canvas, page, assetsById, config, pxPerMm, includeIrisGuide, processed, resampled);
                }
                finally
                {
                    foreach (var b in processed.Values) b.Dispose();
                    foreach (var b in resampled.Values) b.Dispose();
                }
                return SkiaBitmapCodec.SaveBitmapAsPng(outBmp, outputFilePath, dpi: (int)MathF.Round(curDpi));
            }
            catch (OutOfMemoryException) when (attempt < 2 && curDpi > 150f)
            {
                curDpi = Math.Max(150f, curDpi * 0.72f);
                GC.Collect();
            }
        }
        throw new OutOfMemoryException("导出高清打印 PNG 时可用内存不足。");
    });

    /// <summary>
    /// Exports current 1:1 physical-scale print page as a single-layer Adobe Photoshop PSD (.psd/.psb)
    /// preserving exact print PPI metadata, transparency, and PackBits compression.
    /// </summary>
    public Task<string> ExportPrintPsdAsync(
        LayoutPage page,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        LayoutConfig config,
        string outputFilePath,
        bool includeIrisGuide = false) => Task.Run(() =>
    {
        var reqDpi = Math.Clamp(config.Dpi, 150, 2400);
        var rawW = UnitConverter.MmToPxFloat(page.WidthMm, reqDpi);
        var rawH = UnitConverter.MmToPxFloat(page.HeightMm, reqDpi);
        var rawPx = (double)rawW * rawH;
        var curDpi = rawPx > MaxExportPixels ? Math.Max(150f, reqDpi * (float)Math.Sqrt(MaxExportPixels / rawPx)) : reqDpi;

        var hasAnyEyeBase = page.Items.Any(i => !i.Deleted && i.PrintedBaseDiameterMm > 0.01f);
        var guides = config.EffectiveGuides;
        var cmykSeparator = config.ColorMode == OutputColorMode.CMYK
            ? ResolveCmykSeparator(
                page.Items
                    .Where(i => !i.Deleted && assetsById.ContainsKey(i.AssetId))
                    .Select(i => assetsById[i.AssetId]))
            : null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var pxPerMm = curDpi / 25.4f;
            var outW = Math.Max(100, (int)MathF.Round(page.WidthMm * pxPerMm));
            var outH = Math.Max(100, (int)MathF.Round(page.HeightMm * pxPerMm));
            try
            {
                var processed = new Dictionary<string, SKBitmap>();
                var resampled = new Dictionary<string, SKBitmap>();
                var renderConfig = config.ColorMode == OutputColorMode.CMYK
                    ? config with { ColorMode = OutputColorMode.RGB }
                    : config;
                try
                {
                    if (!hasAnyEyeBase)
                    {
                        using var outBmp = SkiaBitmapCodec.CreateBlankBitmap(outW, outH);
                        using var canvas = new SKCanvas(outBmp);
                        DrawPrintPageOnSkiaCanvas(canvas, page, assetsById, renderConfig, pxPerMm, includeIrisGuide, processed, resampled);
                        PsdDocumentWriter.WriteSingleLayerPsd(outBmp, outputFilePath, curDpi, $"璃瞳 1:1 印刷排版 P{page.PageIndex + 1}", config.ColorMode, cmykSeparator);
                        return outputFilePath;
                    }

                    using var mergedBmp = SkiaBitmapCodec.CreateBlankBitmap(outW, outH);
                    var encodedLayers = new List<EncodedPsdLayer>(4);
                    {
                        using var mergedCanvas = new SKCanvas(mergedBmp);
                        mergedCanvas.Clear(SKColors.Transparent);
                        using var layerBmp = SkiaBitmapCodec.CreateBlankBitmap(outW, outH);
                        using var layerCanvas = new SKCanvas(layerBmp);

                        void AddPassLayer(PrintRenderPass pass, string layerName)
                        {
                            layerBmp.Erase(SKColors.Transparent);
                            DrawPrintPageOnSkiaCanvas(layerCanvas, page, assetsById, renderConfig, pxPerMm, includeIrisGuide, processed, resampled, pass);
                            using (var img = SKImage.FromBitmap(layerBmp))
                                mergedCanvas.DrawImage(img, 0, 0);
                            encodedLayers.Add(PsdDocumentWriter.EncodeLayer(layerBmp, layerName, config.ColorMode, cmykSeparator));
                        }

                        if (((renderConfig.BackgroundColorArgb >> 24) & 0xFF) != 0)
                            AddPassLayer(PrintRenderPass.BackgroundOnly, "画布底色层");
                        AddPassLayer(PrintRenderPass.EyeBaseOnly, "眼底垫片层");
                        AddPassLayer(PrintRenderPass.StemArtworkOnly, "眼柄图案层");

                        var hasGuidesPass = guides.CutCircleEnabled ||
                                            (includeIrisGuide && guides.IrisGuideEnabled) ||
                                            guides.CrosshairEnabled ||
                                            guides.LabelEnabled ||
                                            guides.ColorCalibrationBarEnabled ||
                                            guides.ApplyShowcaseWatermark ||
                                            (config.EffectiveZoneLabel.Enabled && page.EffectiveZoneLabels.Count > 0);
                        if (hasGuidesPass)
                            AddPassLayer(PrintRenderPass.GuidesAndOverlaysOnly, "裁切与标号辅助层");
                    }

                    PsdDocumentWriter.WriteMultiLayerPsd(mergedBmp, encodedLayers, outputFilePath, curDpi, config.ColorMode, cmykSeparator);
                    return outputFilePath;
                }
                finally
                {
                    foreach (var b in processed.Values) b.Dispose();
                    foreach (var b in resampled.Values) b.Dispose();
                }
            }
            catch (OutOfMemoryException) when (attempt < 2 && curDpi > 150f)
            {
                curDpi = Math.Max(150f, curDpi * 0.72f);
                GC.Collect();
            }
        }
        throw new OutOfMemoryException("导出高清印刷 PSD 时可用内存不足。");
    });

    /// <summary>
    /// Exports exact 1:1 physical-scale multi-page vector+high-DPI PDF (1 inch = 72 pt) using SkiaSharp PDF backend.
    /// </summary>
    public Task<string> ExportPrintPdfAsync(
        LayoutPlan plan,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        LayoutConfig config,
        string outputFilePath,
        bool includeIrisGuide = false) => Task.Run(() =>
    {
        var dir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        const float ptPerMm = 72f / 25.4f;
        var targetPxPerMm = Math.Max(ptPerMm, Math.Clamp(config.Dpi, 300, 2400) / 25.4f);
        var guides = config.EffectiveGuides;
        var bleedMm = Math.Max(0f, guides.BleedMm);

        var processedCache = new Dictionary<string, SKBitmap>();
        var resampledCache = new Dictionary<string, SKBitmap>();

        try
        {
            using var doc = SKDocument.CreatePdf(outputFilePath);
            using var labelFont = SkiaBitmapCodec.MakeFont(guides.LabelFontSizePt, bold: false);

            foreach (var page in plan.EffectivePages)
            {
                var ptW = Math.Max(72f, UnitConverter.MmToPt(page.WidthMm));
                var ptH = Math.Max(72f, UnitConverter.MmToPt(page.HeightMm));
                using var canvas = doc.BeginPage(ptW, ptH);

                var bgArgb = EyeBitmapProcessor.ProofArgbColor(config.BackgroundColorArgb, config.ColorMode);
                if (((bgArgb >> 24) & 0xFF) != 0)
                    canvas.Clear(new SKColor((uint)bgArgb));

                var cutColor = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(guides.CutCircleColorArgb, config.ColorMode));
                var irisColor = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(guides.IrisGuideColorArgb, config.ColorMode));
                var labelColor = ((bgArgb >> 24) & 0xFF) == 0 ? new SKColor(0xFF40444C) : new SKColor((uint)ContrastTextColor(bgArgb));

                using var cutPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = cutColor, StrokeWidth = Math.Max(0.4f, guides.CutCircleStrokeMm * ptPerMm) };
                if (guides.CutCircleStyle == CutLineStyle.DASHED)
                {
                    var dash = 1.6f * ptPerMm;
                    cutPaint.PathEffect = SKPathEffect.CreateDash([dash, dash * 0.8f], 0);
                }

                using var irisPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    Color = irisColor,
                    StrokeWidth = Math.Max(0.35f, 0.16f * ptPerMm),
                    PathEffect = SKPathEffect.CreateDash([1.1f * ptPerMm, 1.1f * ptPerMm], 0)
                };
                using var crossPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = cutColor, StrokeWidth = Math.Max(0.35f, 0.14f * ptPerMm) };
                using var labelPaint = new SKPaint { IsAntialias = true, Color = labelColor };
                using var imgPaint = new SKPaint { IsAntialias = true };

                foreach (var item in page.Items)
                {
                    if (item.Deleted || !assetsById.TryGetValue(item.AssetId, out var asset)) continue;
                    var useRight = item.IsRightEyeInPair && asset.IsPairedAsset;
                    var cacheKey = useRight ? $"{asset.Id}_R" : $"{asset.Id}_L";
                    if (!processedCache.TryGetValue(cacheKey, out var processedBmp))
                    {
                        using var raw = SkiaBitmapCodec.DecodeFile(asset.BitmapPathFor(item.IsRightEyeInPair));
                        processedBmp = raw != null
                            ? EyeBitmapProcessor.ProcessAssetBitmap(raw, asset, config.ColorMode)
                            : SkiaBitmapCodec.CreateBlankBitmap(64, 64);
                        processedCache[cacheKey] = processedBmp;
                    }

                    var hasBase = item.PrintedBaseDiameterMm > 0.01f;
                    var stemWMm = item.EffectiveStemPrintedWidthMm;
                    var stemHMm = item.EffectiveStemPrintedHeightMm;
                    var baseCoversOuter = hasBase && item.PrintedBaseDiameterMm >= Math.Max(stemWMm, stemHMm) - 0.01f;
                    var stemBleedMm = baseCoversOuter ? 0f : bleedMm;
                    var baseBleedPt = baseCoversOuter ? bleedMm * ptPerMm : 0f;

                    var targetW = Math.Clamp((int)MathF.Round((stemWMm + stemBleedMm * 2f) * targetPxPerMm), 32, 8192);
                    var targetH = Math.Clamp((int)MathF.Round((stemHMm + stemBleedMm * 2f) * targetPxPerMm), 32, 8192);
                    var imgKey = $"{cacheKey}_{targetW}x{targetH}";
                    var drawBmp = GetOrBuildResampled(processedBmp, imgKey, targetW, targetH, resampledCache);

                    var cx = item.EffectiveCenterXMm * ptPerMm;
                    var cy = item.EffectiveCenterYMm * ptPerMm;
                    var wPt = item.PrintedWidthMm * ptPerMm;
                    var hPt = item.PrintedHeightMm * ptPerMm;
                    var wStemPt = stemWMm * ptPerMm;
                    var hStemPt = stemHMm * ptPerMm;
                    var bleedPt = bleedMm * ptPerMm;
                    var stemBleedPt = stemBleedMm * ptPerMm;
                    var halfStemW = wStemPt * 0.5f + stemBleedPt;
                    var halfStemH = hStemPt * 0.5f + stemBleedPt;

                    if (hasBase)
                    {
                        DrawConcentricEyeBase(
                            canvas, cx, cy,
                            item.PrintedBaseDiameterMm * ptPerMm * 0.5f + baseBleedPt,
                            wStemPt * 0.5f, hStemPt * 0.5f,
                            ptPerMm, config.EffectiveEyeBase, config.ColorMode);
                    }

                    canvas.Save();
                    canvas.Translate(cx, cy);
                    if (item.RotationDeg != 0f) canvas.RotateDegrees(item.RotationDeg);
                    if (item.MirrorHorizontal) canvas.Scale(-1f, 1f);
                    var rot = MathF.Abs(item.RotationDeg) > 0.01f;
                    using (var img = SKImage.FromBitmap(drawBmp))
                        canvas.DrawImage(img, new SKRect(0, 0, drawBmp.Width, drawBmp.Height), new SKRect(-halfStemW, -halfStemH, halfStemW, halfStemH),
                            SkiaBitmapCodec.GetSamplingOptions(drawBmp.Width, drawBmp.Height, halfStemW * 2f, halfStemH * 2f, rot), imgPaint);
                    canvas.Restore();

                    if (guides.CutCircleEnabled)
                        canvas.DrawOval(new SKRect(cx - wPt * 0.5f, cy - hPt * 0.5f, cx + wPt * 0.5f, cy + hPt * 0.5f), cutPaint);

                    if (includeIrisGuide && guides.IrisGuideEnabled)
                    {
                        var rw = wStemPt * 0.5f * item.IrisRatio;
                        var rh = hStemPt * 0.5f * item.IrisRatio;
                        canvas.DrawOval(new SKRect(cx - rw, cy - rh, cx + rw, cy + rh), irisPaint);
                    }

                    if (guides.CrosshairEnabled)
                    {
                        var arm = Math.Min(wPt, hPt) * 0.14f;
                        canvas.DrawLine(cx - arm, cy, cx + arm, cy, crossPaint);
                        canvas.DrawLine(cx, cy - arm, cx, cy + arm, crossPaint);
                    }

                    if (guides.LabelEnabled && !string.IsNullOrWhiteSpace(item.Label))
                    {
                        var baseLineY = cy + hPt * 0.5f + bleedPt + 2.4f * ptPerMm;
                        SkiaBitmapCodec.DrawAlignedText(canvas, item.Label, cx, baseLineY, labelFont, labelPaint, SKTextAlign.Center);
                    }
                }

                if (config.EffectiveZoneLabel.Enabled && page.EffectiveZoneLabels.Count > 0)
                    DrawZoneLabels(canvas, page, config, ptPerMm);

                if (guides.ColorCalibrationBarEnabled)
                    DrawCalibrationBar(canvas, ptW, ptH, ptPerMm, config.ColorMode, config.EffectiveMargins.Bottom);

                var footer = $"LumiIris · {page.WidthMm:F0}×{page.HeightMm:F0}mm · P{page.PageIndex + 1}/{plan.EffectivePages.Count} · 1:1 真实物理尺寸";
                var bottomM = Math.Max(0f, config.EffectiveMargins.Bottom);
                var footBottomOffsetMm = bottomM >= 4f ? 2.2f : Math.Max(0.75f, bottomM * 0.35f);
                using var footFont = SkiaBitmapCodec.MakeFont(bottomM >= 4f ? 6f : 4.5f, bold: false);
                using var footPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF6B7280) };
                SkiaBitmapCodec.DrawAlignedText(canvas, footer, Math.Max(2f, config.EffectiveMargins.Left) * ptPerMm, ptH - footBottomOffsetMm * ptPerMm, footFont, footPaint);

                doc.EndPage();
            }
            doc.Close();
        }
        finally
        {
            foreach (var b in processedCache.Values) b.Dispose();
            foreach (var b in resampledCache.Values) b.Dispose();
        }
        return outputFilePath;
    });

    public SKBitmap? RenderPrintPageToBitmap(
        LayoutPage page,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        LayoutConfig config,
        float pxPerMm,
        bool includeIrisGuide)
    {
        var outW = Math.Max(10, (int)MathF.Round(page.WidthMm * pxPerMm));
        var outH = Math.Max(10, (int)MathF.Round(page.HeightMm * pxPerMm));
        var bmp = SkiaBitmapCodec.CreateBlankBitmap(outW, outH);
        using var canvas = new SKCanvas(bmp);
        var processed = new Dictionary<string, SKBitmap>();
        var resampled = new Dictionary<string, SKBitmap>();
        try
        {
            DrawPrintPageOnSkiaCanvas(canvas, page, assetsById, config, pxPerMm, includeIrisGuide, processed, resampled);
        }
        finally
        {
            foreach (var b in processed.Values) b.Dispose();
            foreach (var b in resampled.Values) b.Dispose();
        }
        return bmp;
    }

    public Task<string> ExportShowcasePngAsync(
        ShowcasePlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string outputFilePath) =>
        Task.Run(() =>
        {
            using var outBmp = RenderShowcaseBitmap(plan, assetsById, config, targetMaxWidthPx: plan.WidthPx);
            return SkiaBitmapCodec.SaveBitmapAsPng(outBmp, outputFilePath);
        });

    public Task<string> ExportShowcasePsdAsync(
        ShowcasePlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string outputFilePath) =>
        Task.Run(() =>
        {
            var renderConfig = config.ColorMode == OutputColorMode.CMYK
                ? config with { ColorMode = OutputColorMode.RGB }
                : config;
            var cmykSeparator = config.ColorMode == OutputColorMode.CMYK
                ? ResolveCmykSeparator(
                    plan.Cards
                        .Where(c => assetsById.ContainsKey(c.AssetId))
                        .Select(c => assetsById[c.AssetId]))
                : null;
            var hasAnyEyeBase = plan.Cards.Any(c =>
                assetsById.TryGetValue(c.AssetId, out var a) && a.IsEyeBaseActive(config.EffectiveEyeBase));
            if (!hasAnyEyeBase)
            {
                using var outBmp = RenderShowcaseBitmap(plan, assetsById, renderConfig, targetMaxWidthPx: plan.WidthPx);
                PsdDocumentWriter.WriteSingleLayerPsd(outBmp, outputFilePath, 300.0, "璃瞳展示色卡", config.ColorMode, cmykSeparator);
                return outputFilePath;
            }

            var sc = renderConfig.EffectiveShowcaseConfig;
            var w = Math.Max(200, plan.WidthPx);
            var h = Math.Max(200, plan.HeightPx);
            var processed = new Dictionary<string, SKBitmap>();
            var resampled = new Dictionary<string, SKBitmap>();
            var imageCache = new Dictionary<string, SKImage>();
            using var logoBmp = !string.IsNullOrWhiteSpace(sc.WatermarkCustomImagePath)
                ? SkiaBitmapCodec.DecodeFile(sc.WatermarkCustomImagePath!, 1024)
                : null;
            using var logoImg = logoBmp != null ? SKImage.FromBitmap(logoBmp) : null;

            try
            {
                using var mergedBmp = SkiaBitmapCodec.CreateBlankBitmap(w, h);
                var encodedLayers = new List<EncodedPsdLayer>(4);
                {
                    using var mergedCanvas = new SKCanvas(mergedBmp);
                    mergedCanvas.Clear(SKColors.Transparent);
                    using var layerBmp = SkiaBitmapCodec.CreateBlankBitmap(w, h);
                    using var layerCanvas = new SKCanvas(layerBmp);

                    void AddShowcasePassLayer(ShowcaseRenderPass pass, string layerName)
                    {
                        layerBmp.Erase(SKColors.Transparent);
                        DrawShowcaseSceneInternal(
                            layerCanvas, w, h, plan, renderConfig,
                            (assetId, targetDim) => ResolveShowcaseAssetImage(
                                assetId, targetDim, assetsById, renderConfig.ColorMode, processed, resampled, imageCache),
                            assetsById, logoImg, pass);
                        using (var img = SKImage.FromBitmap(layerBmp))
                            mergedCanvas.DrawImage(img, 0, 0);
                        encodedLayers.Add(PsdDocumentWriter.EncodeLayer(layerBmp, layerName, config.ColorMode, cmykSeparator));
                    }

                    AddShowcasePassLayer(ShowcaseRenderPass.BackgroundAndCardsOnly, "色卡背景与卡片层");
                    AddShowcasePassLayer(ShowcaseRenderPass.EyeBaseOnly, "眼底垫片层");
                    AddShowcasePassLayer(ShowcaseRenderPass.StemArtworkOnly, "眼柄图案层");
                    AddShowcasePassLayer(ShowcaseRenderPass.TextAndWatermarkOnly, "色号文字与水印层");
                }

                PsdDocumentWriter.WriteMultiLayerPsd(mergedBmp, encodedLayers, outputFilePath, 300.0, config.ColorMode, cmykSeparator);
                return outputFilePath;
            }
            finally
            {
                foreach (var img in imageCache.Values) img.Dispose();
                foreach (var b in processed.Values) b.Dispose();
                foreach (var b in resampled.Values) b.Dispose();
            }
        });

    /// <summary>
    /// Resolves the best CMYK ICC profile separator for PSD export:
    /// 1) Persisted source CMYK ICC profile from any active asset (<see cref="EyeAsset.SourceIccProfilePath"/>),
    /// 2) Embedded CMYK ICC extracted directly from an existing source PSD (<see cref="EyeAsset.PsdSourcePath"/>)
    ///    so previously imported projects benefit immediately without re-importing,
    /// 3) Installed OS/Adobe Coated CMYK ICC profile fallback (e.g. JapanColor2001Coated.icc / RSWOP.icm).
    /// </summary>
    private static PsdCmykSeparator? ResolveCmykSeparator(IEnumerable<EyeAsset> activeAssets)
    {
        var seenIccPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var psdFallbacks = new List<string>();
        var seenPsdPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var asset in activeAssets)
        {
            if (!string.IsNullOrWhiteSpace(asset.SourceIccProfilePath) && seenIccPaths.Add(asset.SourceIccProfilePath))
            {
                var sep = PsdCmykSeparator.TryFromIccFile(asset.SourceIccProfilePath);
                if (sep != null) return sep;
            }
            if (!string.IsNullOrWhiteSpace(asset.PsdSourcePath) && seenPsdPaths.Add(asset.PsdSourcePath))
                psdFallbacks.Add(asset.PsdSourcePath);
        }

        foreach (var psdPath in psdFallbacks)
        {
            var iccBytes = PsdCmykSeparator.TryExtractCmykIccFromPsd(psdPath);
            if (iccBytes != null)
            {
                var sep = PsdCmykSeparator.TryFromIccProfile(iccBytes);
                if (sep != null) return sep;
            }
        }

        return PsdCmykSeparator.TryLoadDefaultSystemCmyk();
    }

    private static SKImage? ResolveShowcaseAssetImage(
        string assetId,
        int targetDim,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        OutputColorMode colorMode,
        Dictionary<string, SKBitmap> processed,
        Dictionary<string, SKBitmap> resampled,
        Dictionary<string, SKImage> imageCache)
    {
        if (!assetsById.TryGetValue(assetId, out var asset)) return null;
        if (!processed.TryGetValue(asset.Id, out var bmp))
        {
            using var raw = SkiaBitmapCodec.DecodeFile(asset.LocalBitmapPath);
            bmp = raw != null
                ? EyeBitmapProcessor.ProcessAssetBitmap(raw, asset, colorMode)
                : SkiaBitmapCodec.CreateBlankBitmap(64, 64);
            processed[asset.Id] = bmp;
        }
        var rKey = $"{asset.Id}_{targetDim}";
        var drawBmp = GetOrBuildResampled(bmp, rKey, targetDim, targetDim, resampled);
        if (!imageCache.TryGetValue(rKey, out var skImg))
        {
            skImg = SKImage.FromBitmap(drawBmp);
            imageCache[rKey] = skImg;
        }
        return skImg;
    }

    public SKBitmap RenderShowcaseBitmap(
        ShowcasePlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, int targetMaxWidthPx = 0)
    {
        var sc = config.EffectiveShowcaseConfig;
        var scale = targetMaxWidthPx > 0 && plan.WidthPx > targetMaxWidthPx ? (float)targetMaxWidthPx / plan.WidthPx : 1f;
        var w = Math.Max(200, (int)MathF.Round(plan.WidthPx * scale));
        var h = Math.Max(200, (int)MathF.Round(plan.HeightPx * scale));

        var outBmp = SkiaBitmapCodec.CreateBlankBitmap(w, h);
        var processed = new Dictionary<string, SKBitmap>();
        var resampled = new Dictionary<string, SKBitmap>();
        var imageCache = new Dictionary<string, SKImage>();
        using var logoBmp = !string.IsNullOrWhiteSpace(sc.WatermarkCustomImagePath)
            ? SkiaBitmapCodec.DecodeFile(sc.WatermarkCustomImagePath!, 1024)
            : null;
        using var logoImg = logoBmp != null ? SKImage.FromBitmap(logoBmp) : null;

        try
        {
            using var canvas = new SKCanvas(outBmp);
            DrawShowcaseSceneInternal(
                canvas, w, h, plan, config,
                (assetId, targetDim) => ResolveShowcaseAssetImage(
                    assetId, targetDim, assetsById, config.ColorMode, processed, resampled, imageCache),
                assetsById, logoImg, ShowcaseRenderPass.All);
        }
        finally
        {
            foreach (var img in imageCache.Values) img.Dispose();
            foreach (var b in processed.Values) b.Dispose();
            foreach (var b in resampled.Values) b.Dispose();
        }
        return outBmp;
    }

    /// <summary>
    /// Shared GPU/raster showcase vector drawing routine used by both live preview canvas and high-DPI PNG export.
    /// </summary>
    public static void DrawShowcaseScene(
        SKCanvas canvas,
        int w,
        int h,
        ShowcasePlan plan,
        LayoutConfig config,
        Func<string, int, SKImage?> resolveAssetImage,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        SKImage? watermarkLogo = null) =>
        DrawShowcaseSceneInternal(canvas, w, h, plan, config, resolveAssetImage, assetsById, watermarkLogo, ShowcaseRenderPass.All);

    private static void DrawShowcaseSceneInternal(
        SKCanvas canvas,
        int w,
        int h,
        ShowcasePlan plan,
        LayoutConfig config,
        Func<string, int, SKImage?> resolveAssetImage,
        IReadOnlyDictionary<string, EyeAsset> assetsById,
        SKImage? watermarkLogo,
        ShowcaseRenderPass pass)
    {
        var drawBgCards = pass is ShowcaseRenderPass.All or ShowcaseRenderPass.BackgroundAndCardsOnly;
        var drawEyeBase = pass is ShowcaseRenderPass.All or ShowcaseRenderPass.EyeBaseOnly;
        var drawStem = pass is ShowcaseRenderPass.All or ShowcaseRenderPass.StemArtworkOnly;
        var drawText = pass is ShowcaseRenderPass.All or ShowcaseRenderPass.TextAndWatermarkOnly;

        var sc = config.EffectiveShowcaseConfig;
        var eb = config.EffectiveEyeBase;
        var bgArgb = EyeBitmapProcessor.ProofArgbColor(sc.BackgroundColorArgb, config.ColorMode);
        var cardArgb = EyeBitmapProcessor.ProofArgbColor(sc.CardColorArgb, config.ColorMode);
        if (drawBgCards) canvas.Clear(new SKColor((uint)bgArgb));
        else canvas.Clear(SKColors.Transparent);

        var headerH = w * 0.14f;
        var padding = w * 0.04f;
        var gap = w * (Math.Clamp(sc.ItemSpacingMm, 2f, 22f) / 320f);
        var cols = Math.Max(1, plan.Columns);
        var cardW = (w - padding * 2f - gap * (cols - 1)) / cols;
        var cardH = sc.TemplateStyle switch
        {
            ShowcaseTemplateStyle.DETAIL_LONG => cardW * 0.54f,
            ShowcaseTemplateStyle.COLOR_CHART => cardW * 1.44f,
            _ => cardW * 1.14f
        };
        var cornerPx = sc.CornerRadiusMm * (w / 140f);
        var isCardLight = (0.299f * ((cardArgb >> 16) & 0xFF) + 0.587f * ((cardArgb >> 8) & 0xFF) + 0.114f * (cardArgb & 0xFF)) > 140f;

        using var titleFont = SkiaBitmapCodec.MakeFont(w * 0.036f, bold: true);
        using var subFont = SkiaBitmapCodec.MakeFont(w * 0.019f, bold: false);
        using var labelFont = SkiaBitmapCodec.MakeFont(cardW * 0.082f, bold: true);
        using var badgeFont = SkiaBitmapCodec.MakeFont(cardW * 0.064f, bold: false);
        using var chartHexFont = SkiaBitmapCodec.MakeFont(cardW * 0.056f, bold: false);

        if (drawText)
        {
            using (var titlePaint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)ContrastTextColor(bgArgb)) })
                SkiaBitmapCodec.DrawAlignedText(canvas, sc.HeaderTitle, w * 0.5f, headerH * 0.48f, titleFont, titlePaint, SKTextAlign.Center);

            if (!string.IsNullOrWhiteSpace(sc.Subtitle))
            {
                using var subPaint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)AdjustAlpha(ContrastTextColor(bgArgb), 0.65f)) };
                SkiaBitmapCodec.DrawAlignedText(canvas, sc.Subtitle, w * 0.5f, headerH * 0.74f, subFont, subPaint, SKTextAlign.Center);
            }
        }

        using var cardPaint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)cardArgb) };
        using var cardBorderPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, w * 0.0012f),
            Color = new SKColor(isCardLight ? 0x1A000000u : 0x26FFFFFFu)
        };
        using var chartMatPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(isCardLight ? 0x0A0F172Au : 0x14FFFFFFu)
        };
        using var chartPillPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(isCardLight ? 0xFFEDE9FEu : 0xFF2D2548u)
        };
        using var chartPillTextPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(isCardLight ? 0xFF6D28D9u : 0xFFD8B4FEu)
        };
        using var swatchPaint = new SKPaint { IsAntialias = true };
        using var swatchOutline = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(0.8f, w * 0.0008f),
            Color = new SKColor(isCardLight ? 0x24000000u : 0x30FFFFFFu)
        };
        using var shadowPaint = sc.ShadowEnabled
            ? new SKPaint { IsAntialias = true, Color = new SKColor(0x26000000), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, w * 0.006f) }
            : null;
        using var labelPaint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)ContrastTextColor(cardArgb)) };
        using var badgePaint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)AdjustAlpha(ContrastTextColor(cardArgb), 0.62f)) };
        using var bmpPaint = new SKPaint { IsAntialias = true };
        var paletteCache = new Dictionary<string, uint[]>();

        SKImage? DrawCardEyeSpecimen(float boxLeft, float boxTop, float boxDim, EyeAsset asset, bool needResolvedForSwatches)
        {
            var hasBase = asset.IsEyeBaseActive(eb);
            var cx = boxLeft + boxDim * 0.5f;
            var cy = boxTop + boxDim * 0.5f;

            if (!hasBase)
            {
                var imgDim = Math.Clamp((int)MathF.Round(boxDim), 32, 8192);
                var img = drawStem || needResolvedForSwatches ? resolveAssetImage(asset.Id, imgDim) : null;
                if (drawStem && img != null)
                {
                    var opt = img.Width == imgDim && img.Height == imgDim
                        ? SKSamplingOptions.Default
                        : SkiaBitmapCodec.GetSamplingOptions(img.Width, img.Height, boxDim, boxDim);
                    canvas.DrawImage(img, new SKRect(0, 0, img.Width, img.Height), new SKRect(boxLeft, boxTop, boxLeft + boxDim, boxTop + boxDim), opt, bmpPaint);
                }
                return img;
            }

            var baseMm = asset.EffectiveEyeBaseDiameterMm(eb);
            var stemMaxMm = Math.Max(0.5f, Math.Max(asset.TargetWidthMm, asset.TargetHeightMm));
            var outerMm = Math.Max(stemMaxMm, baseMm);
            var baseRadPx = boxDim * 0.5f * (baseMm / outerMm);
            var stemWPx = Math.Max(4f, boxDim * (asset.TargetWidthMm / outerMm));
            var stemHPx = Math.Max(4f, boxDim * (asset.TargetHeightMm / outerMm));
            var unitPxPerMm = boxDim / Math.Max(1f, outerMm);

            if (drawEyeBase)
                DrawConcentricEyeBase(canvas, cx, cy, baseRadPx, stemWPx * 0.5f, stemHPx * 0.5f, unitPxPerMm, eb, config.ColorMode);

            var stemDim = Math.Clamp((int)MathF.Round(Math.Max(stemWPx, stemHPx)), 32, 8192);
            var resolved = drawStem || needResolvedForSwatches ? resolveAssetImage(asset.Id, stemDim) : null;
            if (drawStem && resolved != null)
            {
                var opt = resolved.Width == stemDim && resolved.Height == stemDim
                    ? SKSamplingOptions.Default
                    : SkiaBitmapCodec.GetSamplingOptions(resolved.Width, resolved.Height, stemWPx, stemHPx);
                canvas.DrawImage(
                    resolved,
                    new SKRect(0, 0, resolved.Width, resolved.Height),
                    new SKRect(cx - stemWPx * 0.5f, cy - stemHPx * 0.5f, cx + stemWPx * 0.5f, cy + stemHPx * 0.5f),
                    opt,
                    bmpPaint);
            }
            return resolved;
        }

        foreach (var card in plan.Cards)
        {
            var left = padding + card.Col * (cardW + gap);
            var top = headerH + padding * 0.5f + card.Row * (cardH + gap);
            var cardRect = new SKRect(left, top, left + cardW, top + cardH);
            var rrect = new SKRoundRect(cardRect, cornerPx);
            if (drawBgCards)
            {
                if (shadowPaint != null)
                {
                    var sr = new SKRoundRect(new SKRect(left, top + w * 0.004f, left + cardW, top + cardH + w * 0.004f), cornerPx);
                    canvas.DrawRoundRect(sr, shadowPaint);
                }
                canvas.DrawRoundRect(rrect, cardPaint);
            }

            if (!assetsById.TryGetValue(card.AssetId, out var asset)) continue;

            if (sc.TemplateStyle == ShowcaseTemplateStyle.DETAIL_LONG)
            {
                var imgSize = cardH * 0.78f;
                var ix = (int)MathF.Round(left + cardW * 0.06f);
                var iy = (int)MathF.Round(top + (cardH - imgSize) * 0.5f);
                var imgDim = Math.Clamp((int)MathF.Round(imgSize), 32, 8192);
                DrawCardEyeSpecimen(ix, iy, imgDim, asset, needResolvedForSwatches: false);

                if (drawText)
                {
                    var tx = ix + imgDim + cardW * 0.06f;
                    var titleStr = sc.ShowItemCode ? $"{card.Code} · {card.Name}" : card.Name;
                    SkiaBitmapCodec.DrawAlignedText(canvas, titleStr, tx, top + cardH * 0.44f, labelFont, labelPaint);
                    if (sc.ShowSizeBadge)
                        SkiaBitmapCodec.DrawAlignedText(canvas, $"标准直径：{card.SizeLabel} · 虹膜比例 {(int)(asset.IrisRatio * 100)}%", tx, top + cardH * 0.66f, badgeFont, badgePaint);
                }
            }
            else if (sc.TemplateStyle == ShowcaseTemplateStyle.COLOR_CHART)
            {
                if (drawBgCards) canvas.DrawRoundRect(rrect, cardBorderPaint);

                var insetX = left + cardW * 0.075f;
                var innerW = cardW * 0.85f;
                var headerY = top + cardH * 0.052f;
                var pillH = cardH * 0.105f;
                var codeText = string.IsNullOrWhiteSpace(card.Code) ? $"#{card.Row * cols + card.Col + 1:D2}" : card.Code;
                if (drawText)
                {
                    if (sc.ShowItemCode)
                    {
                        var pillW = Math.Clamp(SkiaBitmapCodec.MeasureTextWidth(badgeFont, codeText) + cardW * 0.09f, cardW * 0.18f, innerW * 0.52f);
                        var pillRect = new SKRoundRect(new SKRect(insetX, headerY, insetX + pillW, headerY + pillH), pillH * 0.5f);
                        canvas.DrawRoundRect(pillRect, chartPillPaint);
                        SkiaBitmapCodec.DrawAlignedText(canvas, codeText, insetX + pillW * 0.5f, headerY + pillH * 0.68f, badgeFont, chartPillTextPaint, SKTextAlign.Center);
                    }
                    if (sc.ShowSizeBadge)
                    {
                        SkiaBitmapCodec.DrawAlignedText(canvas, $"{card.SizeLabel} · {(int)(asset.IrisRatio * 100)}%", insetX + innerW, headerY + pillH * 0.68f, badgeFont, badgePaint, SKTextAlign.Right);
                    }
                }

                // Framed inner specimen well
                var wellTop = top + cardH * 0.18f;
                var wellH = cardH * 0.47f;
                if (drawBgCards)
                {
                    var wellRect = new SKRoundRect(new SKRect(insetX, wellTop, insetX + innerW, wellTop + wellH), Math.Max(4f, cornerPx * 0.65f));
                    canvas.DrawRoundRect(wellRect, chartMatPaint);
                }

                var imgSize = Math.Min(innerW * 0.78f, wellH * 0.84f);
                var imgDim = Math.Clamp((int)MathF.Round(imgSize), 32, 8192);
                var ix = (int)MathF.Round(left + (cardW - imgDim) * 0.5f);
                var iy = (int)MathF.Round(wellTop + (wellH - imgDim) * 0.5f);
                var resolvedImg = DrawCardEyeSpecimen(ix, iy, imgDim, asset, needResolvedForSwatches: drawText);

                var divY = top + cardH * 0.685f;
                if (drawBgCards)
                    canvas.DrawLine(insetX, divY, insetX + innerW, divY, cardBorderPaint);

                if (drawText)
                {
                    SkiaBitmapCodec.DrawAlignedText(canvas, card.Name, insetX, top + cardH * 0.775f, labelFont, labelPaint, SKTextAlign.Left);

                    if (!paletteCache.TryGetValue(asset.Id, out var swatches))
                    {
                        swatches = ExtractIrisPaletteSwatches(resolvedImg, count: 4);
                        paletteCache[asset.Id] = swatches;
                    }

                    var chipTop = top + cardH * 0.818f;
                    var chipH = cardH * 0.088f;
                    var chipGap = cardW * 0.025f;
                    var swCount = swatches.Length;
                    var chipW = (innerW - chipGap * (swCount - 1)) / Math.Max(1, swCount);
                    var chipRadius = Math.Max(2.5f, chipH * 0.28f);
                    for (var sIdx = 0; sIdx < swCount; sIdx++)
                    {
                        var cx0 = insetX + sIdx * (chipW + chipGap);
                        var cr = new SKRoundRect(new SKRect(cx0, chipTop, cx0 + chipW, chipTop + chipH), chipRadius);
                        swatchPaint.Color = new SKColor(swatches[sIdx]);
                        canvas.DrawRoundRect(cr, swatchPaint);
                        canvas.DrawRoundRect(cr, swatchOutline);
                    }

                    var domHex = swatches.Length > 0 ? $"#{swatches[0] & 0xFFFFFF:X6}" : "#7C3AED";
                    SkiaBitmapCodec.DrawAlignedText(canvas, $"主色调 {domHex}", insetX, top + cardH * 0.962f, chartHexFont, badgePaint, SKTextAlign.Left);
                }
            }
            else
            {
                // 九宫格: 简洁居中大图展示卡
                var imgSize = cardW * 0.72f;
                var imgDim = Math.Clamp((int)MathF.Round(imgSize), 32, 8192);
                var ix = (int)MathF.Round(left + (cardW - imgDim) * 0.5f);
                var iy = (int)MathF.Round(top + cardH * 0.09f);
                DrawCardEyeSpecimen(ix, iy, imgDim, asset, needResolvedForSwatches: false);

                if (drawText)
                {
                    var titleStr = sc.ShowItemCode ? $"{card.Code} {card.Name}" : card.Name;
                    SkiaBitmapCodec.DrawAlignedText(canvas, titleStr, left + cardW * 0.5f, iy + imgDim + cardH * 0.13f, labelFont, labelPaint, SKTextAlign.Center);
                    if (sc.ShowSizeBadge)
                        SkiaBitmapCodec.DrawAlignedText(canvas, card.SizeLabel, left + cardW * 0.5f, iy + imgDim + cardH * 0.23f, badgeFont, badgePaint, SKTextAlign.Center);
                }
            }
        }

        if (drawText && sc.WatermarkEnabled)
            DrawWatermarkOverlay(canvas, w, h, sc, ContrastTextColor(bgArgb), watermarkLogo);
    }

    private static void DrawConcentricEyeBase(
        SKCanvas canvas,
        float cx,
        float cy,
        float baseRadius,
        float stemRadiusX,
        float stemRadiusY,
        float unitPerMm,
        EyeBaseConfig eyeBase,
        OutputColorMode colorMode)
    {
        var safeRad = Math.Max(0.5f, baseRadius);
        var baseColor = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(eyeBase.ColorArgb, colorMode));
        using (var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = baseColor })
            canvas.DrawCircle(cx, cy, safeRad, fillPaint);

        if (eyeBase.SoftRimShadowEnabled && eyeBase.SoftRimShadowStrength > 0.005f)
        {
            var shadowArgb = EyeBitmapProcessor.ProofArgbColor(eyeBase.SoftRimShadowColorArgb, colorMode);
            var sr = (byte)((shadowArgb >> 16) & 0xFF);
            var sg = (byte)((shadowArgb >> 8) & 0xFF);
            var sb = (byte)(shadowArgb & 0xFF);
            var strength = Math.Clamp(eyeBase.SoftRimShadowStrength, 0f, 0.85f);

            using (var shader = SKShader.CreateRadialGradient(
                new SKPoint(cx, cy),
                safeRad,
                [
                    new SKColor(sr, sg, sb, 0),
                    new SKColor(sr, sg, sb, (byte)Math.Round(strength * 115f)),
                    new SKColor(sr, sg, sb, (byte)Math.Round(strength * 255f))
                ],
                [0.66f, 0.88f, 1.0f],
                SKShaderTileMode.Clamp))
            using (var gradPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Shader = shader })
            {
                canvas.DrawCircle(cx, cy, safeRad, gradPaint);
            }

            using var rimPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(0.35f, 0.09f * unitPerMm),
                Color = new SKColor(sr, sg, sb, (byte)Math.Round(strength * 140f))
            };
            canvas.DrawCircle(cx, cy, safeRad, rimPaint);
        }

        if (eyeBase.StemGuideEnabled && stemRadiusX > 0.2f && stemRadiusY > 0.2f)
        {
            var guideColor = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(eyeBase.StemGuideColorArgb, colorMode));
            using var stemGuidePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                Color = guideColor,
                StrokeWidth = Math.Max(0.35f, 0.14f * unitPerMm)
            };
            if (eyeBase.StemGuideStyle == CutLineStyle.DASHED)
                stemGuidePaint.PathEffect = SKPathEffect.CreateDash([1.0f * unitPerMm, 0.9f * unitPerMm], 0);
            canvas.DrawOval(new SKRect(cx - stemRadiusX, cy - stemRadiusY, cx + stemRadiusX, cy + stemRadiusY), stemGuidePaint);
        }
    }

    private void DrawPrintPageOnSkiaCanvas(
        SKCanvas canvas, LayoutPage page, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config,
        float pxPerMm, bool includeIrisGuide, Dictionary<string, SKBitmap> processed, Dictionary<string, SKBitmap> resampled,
        PrintRenderPass pass = PrintRenderPass.All)
    {
        var drawBg = pass is PrintRenderPass.All or PrintRenderPass.BackgroundOnly;
        var drawEyeBase = pass is PrintRenderPass.All or PrintRenderPass.EyeBaseOnly;
        var drawStem = pass is PrintRenderPass.All or PrintRenderPass.StemArtworkOnly;
        var drawGuides = pass is PrintRenderPass.All or PrintRenderPass.GuidesAndOverlaysOnly;

        var guides = config.EffectiveGuides;
        var bleedMm = Math.Max(0f, guides.BleedMm);
        var bgArgb = EyeBitmapProcessor.ProofArgbColor(config.BackgroundColorArgb, config.ColorMode);
        if (!drawBg || ((bgArgb >> 24) & 0xFF) == 0) canvas.Clear(SKColors.Transparent);
        else canvas.Clear(new SKColor((uint)bgArgb));

        if (pass == PrintRenderPass.BackgroundOnly)
            return;

        var cutColor = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(guides.CutCircleColorArgb, config.ColorMode));
        var irisColor = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(guides.IrisGuideColorArgb, config.ColorMode));
        var labelColor = ((bgArgb >> 24) & 0xFF) == 0 ? new SKColor(0xFF40444C) : new SKColor((uint)ContrastTextColor(bgArgb));

        using var cutPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = cutColor, StrokeWidth = Math.Max(1.2f, guides.CutCircleStrokeMm * pxPerMm) };
        if (guides.CutCircleStyle == CutLineStyle.DASHED)
            cutPaint.PathEffect = SKPathEffect.CreateDash([1.6f * pxPerMm, 1.3f * pxPerMm], 0);

        using var irisPaint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, Color = irisColor, StrokeWidth = Math.Max(1f, 0.16f * pxPerMm),
            PathEffect = SKPathEffect.CreateDash([1.1f * pxPerMm, 1.1f * pxPerMm], 0)
        };
        using var crossPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = cutColor, StrokeWidth = Math.Max(1f, 0.14f * pxPerMm) };
        using var labelPaint = new SKPaint { IsAntialias = true, Color = labelColor };
        using var labelFont = SkiaBitmapCodec.MakeFont(guides.LabelFontSizePt * (pxPerMm * 25.4f / 72f), bold: false);
        using var imgPaint = new SKPaint { IsAntialias = true };

        foreach (var item in page.Items)
        {
            if (item.Deleted || !assetsById.TryGetValue(item.AssetId, out var asset)) continue;

            var cx = item.EffectiveCenterXMm * pxPerMm;
            var cy = item.EffectiveCenterYMm * pxPerMm;
            var wPx = item.PrintedWidthMm * pxPerMm;
            var hPx = item.PrintedHeightMm * pxPerMm;
            var bleedPx = bleedMm * pxPerMm;

            var hasBase = item.PrintedBaseDiameterMm > 0.01f;
            var stemWMm = item.EffectiveStemPrintedWidthMm;
            var stemHMm = item.EffectiveStemPrintedHeightMm;
            var wStemPx = stemWMm * pxPerMm;
            var hStemPx = stemHMm * pxPerMm;
            var baseCoversOuter = hasBase && item.PrintedBaseDiameterMm >= Math.Max(stemWMm, stemHMm) - 0.01f;
            var baseBleedPx = baseCoversOuter ? bleedPx : 0f;
            var stemBleedPx = baseCoversOuter ? 0f : bleedPx;

            if (drawEyeBase && hasBase)
            {
                DrawConcentricEyeBase(
                    canvas, cx, cy,
                    item.PrintedBaseDiameterMm * pxPerMm * 0.5f + baseBleedPx,
                    wStemPx * 0.5f, hStemPx * 0.5f,
                    pxPerMm, config.EffectiveEyeBase, config.ColorMode);
            }

            if (drawStem)
            {
                var useRight = item.IsRightEyeInPair && asset.IsPairedAsset;
                var cacheKey = useRight ? $"{asset.Id}_R" : $"{asset.Id}_L";
                if (!processed.TryGetValue(cacheKey, out var bmp))
                {
                    using var raw = SkiaBitmapCodec.DecodeFile(asset.BitmapPathFor(item.IsRightEyeInPair));
                    bmp = raw != null
                        ? EyeBitmapProcessor.ProcessAssetBitmap(raw, asset, config.ColorMode)
                        : SkiaBitmapCodec.CreateBlankBitmap(64, 64);
                    processed[cacheKey] = bmp;
                }

                var halfStemW = wStemPx * 0.5f + stemBleedPx;
                var halfStemH = hStemPx * 0.5f + stemBleedPx;
                var rot = MathF.Abs(item.RotationDeg) > 0.01f;

                if (!rot)
                {
                    var dstL = (int)MathF.Round(cx - halfStemW);
                    var dstT = (int)MathF.Round(cy - halfStemH);
                    var dstW = Math.Clamp((int)MathF.Round(halfStemW * 2f), 8, 8192);
                    var dstH = Math.Clamp((int)MathF.Round(halfStemH * 2f), 8, 8192);
                    var drawBmp = GetOrBuildResampled(bmp, $"{cacheKey}_{dstW}x{dstH}", dstW, dstH, resampled);
                    using var img = SKImage.FromBitmap(drawBmp);
                    if (item.MirrorHorizontal)
                    {
                        canvas.Save();
                        canvas.Translate(dstL + dstW, dstT);
                        canvas.Scale(-1f, 1f);
                        canvas.DrawImage(img, new SKRect(0, 0, dstW, dstH), new SKRect(0, 0, dstW, dstH), SKSamplingOptions.Default, imgPaint);
                        canvas.Restore();
                    }
                    else
                    {
                        canvas.DrawImage(img, new SKRect(0, 0, dstW, dstH), new SKRect(dstL, dstT, dstL + dstW, dstT + dstH), SKSamplingOptions.Default, imgPaint);
                    }
                }
                else
                {
                    var targetW = Math.Clamp((int)MathF.Round(halfStemW * 2f), 8, 8192);
                    var targetH = Math.Clamp((int)MathF.Round(halfStemH * 2f), 8, 8192);
                    var drawBmp = GetOrBuildResampled(bmp, $"{cacheKey}_{targetW}x{targetH}", targetW, targetH, resampled);

                    canvas.Save();
                    canvas.Translate(cx, cy);
                    canvas.RotateDegrees(item.RotationDeg);
                    if (item.MirrorHorizontal) canvas.Scale(-1f, 1f);
                    using (var img = SKImage.FromBitmap(drawBmp))
                        canvas.DrawImage(img, new SKRect(0, 0, drawBmp.Width, drawBmp.Height), new SKRect(-halfStemW, -halfStemH, halfStemW, halfStemH),
                            SkiaBitmapCodec.GetSamplingOptions(drawBmp.Width, drawBmp.Height, halfStemW * 2f, halfStemH * 2f, hasRotation: true), imgPaint);
                    canvas.Restore();
                }
            }

            if (drawGuides)
            {
                if (guides.CutCircleEnabled)
                    canvas.DrawOval(new SKRect(cx - wPx * 0.5f, cy - hPx * 0.5f, cx + wPx * 0.5f, cy + hPx * 0.5f), cutPaint);
                if (includeIrisGuide && guides.IrisGuideEnabled)
                {
                    var rw = wStemPx * 0.5f * item.IrisRatio;
                    var rh = hStemPx * 0.5f * item.IrisRatio;
                    canvas.DrawOval(new SKRect(cx - rw, cy - rh, cx + rw, cy + rh), irisPaint);
                }
                if (guides.CrosshairEnabled)
                {
                    var arm = Math.Min(wPx, hPx) * 0.14f;
                    canvas.DrawLine(cx - arm, cy, cx + arm, cy, crossPaint);
                    canvas.DrawLine(cx, cy - arm, cx, cy + arm, crossPaint);
                }
                if (guides.LabelEnabled && !string.IsNullOrWhiteSpace(item.Label))
                    SkiaBitmapCodec.DrawAlignedText(canvas, item.Label, cx, cy + hPx * 0.5f + bleedPx + 2.4f * pxPerMm, labelFont, labelPaint, SKTextAlign.Center);
            }
        }

        if (drawGuides)
        {
            if (config.EffectiveZoneLabel.Enabled && page.EffectiveZoneLabels.Count > 0)
                DrawZoneLabels(canvas, page, config, pxPerMm);
            if (guides.ColorCalibrationBarEnabled)
                DrawCalibrationBar(canvas, page.WidthMm * pxPerMm, page.HeightMm * pxPerMm, pxPerMm, config.ColorMode, config.EffectiveMargins.Bottom);
            if (guides.ApplyShowcaseWatermark)
                DrawWatermarkOverlay(canvas, page.WidthMm * pxPerMm, page.HeightMm * pxPerMm, config.EffectiveShowcaseConfig, ContrastTextColor(bgArgb));
        }
    }

    private static void DrawZoneLabels(SKCanvas canvas, LayoutPage page, LayoutConfig config, float unitPerMm)
    {
        var zoneCfg = config.EffectiveZoneLabel;
        var labels = page.EffectiveZoneLabels;
        if (!zoneCfg.Enabled || labels.Count == 0) return;

        var fontSizePx = Math.Clamp(zoneCfg.FontSizePt, 8f, 72f) * (unitPerMm * 25.4f / 72f);
        using var font = SkiaBitmapCodec.MakeFont(fontSizePx, bold: zoneCfg.Bold);
        var inkArgb = EyeBitmapProcessor.ProofArgbColor(zoneCfg.ColorArgb, config.ColorMode);
        using var textPaint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)inkArgb) };
        var metrics = font.Metrics;
        var baselineShift = -(metrics.Ascent + metrics.Descent) * 0.5f;

        if (zoneCfg.ShowDividerLine)
        {
            var divColor = new SKColor(
                (byte)((inkArgb >> 16) & 0xFF),
                (byte)((inkArgb >> 8) & 0xFF),
                (byte)(inkArgb & 0xFF),
                72);
            using var divPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                Color = divColor,
                StrokeWidth = Math.Max(0.4f, 0.18f * unitPerMm),
                PathEffect = SKPathEffect.CreateDash([1.6f * unitPerMm, 1.2f * unitPerMm], 0)
            };
            foreach (var lbl in labels)
            {
                if (lbl.BoxWidthMm <= 0.5f || lbl.BoxHeightMm <= 0.5f) continue;
                var r = new SKRect(
                    lbl.BoxLeftMm * unitPerMm,
                    lbl.BoxTopMm * unitPerMm,
                    (lbl.BoxLeftMm + lbl.BoxWidthMm) * unitPerMm,
                    (lbl.BoxTopMm + lbl.BoxHeightMm) * unitPerMm);
                canvas.DrawRect(r, divPaint);
            }
        }

        foreach (var lbl in labels)
        {
            if (string.IsNullOrWhiteSpace(lbl.Text)) continue;
            var cx = lbl.EffectiveCenterXMm * unitPerMm;
            var cy = lbl.EffectiveCenterYMm * unitPerMm;
            SkiaBitmapCodec.DrawAlignedText(canvas, lbl.Text, cx, cy + baselineShift, font, textPaint, SKTextAlign.Center);
        }
    }

    private static SKBitmap GetOrBuildResampled(SKBitmap src, string key, int w, int h, Dictionary<string, SKBitmap> cache)
    {
        if (cache.TryGetValue(key, out var hit)) return hit;
        var built = src.Width == w && src.Height == h ? SkiaBitmapCodec.CloneExact(src) : SkiaBitmapCodec.ScaleBitmap(src, w, h);
        cache[key] = built;
        return built;
    }

    private static void DrawWatermarkOverlay(SKCanvas canvas, float w, float h, ShowcaseConfig sc, int contrastInk, SKImage? preloadedLogo = null)
    {
        using var ownedBmp = preloadedLogo == null && !string.IsNullOrWhiteSpace(sc.WatermarkCustomImagePath)
            ? SkiaBitmapCodec.DecodeFile(sc.WatermarkCustomImagePath!, 1024)
            : null;
        using var ownedImg = ownedBmp != null ? SKImage.FromBitmap(ownedBmp) : null;
        var logoImg = preloadedLogo ?? ownedImg;
        var text = (sc.WatermarkText ?? "").Trim();
        if (string.IsNullOrEmpty(text) && logoImg == null) return;

        var alpha = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(sc.WatermarkOpacity, 0.05f, 0.92f) * 255f), 8, 255);
        var scale = Math.Clamp(sc.WatermarkScale, 0.5f, 2.5f);
        var fontSize = w * 0.026f * scale;
        using var font = SkiaBitmapCodec.MakeFont(fontSize, bold: true);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor((uint)((alpha << 24) | (contrastInk & 0x00FFFFFF))) };
        using var imgPaint = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, alpha) };

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var lineH = fontSize * 1.24f;
        var textW = lines.Length > 0 ? lines.Max(l => SkiaBitmapCodec.MeasureTextWidth(font, l)) : 0f;
        var textH = lines.Length * lineH;
        var logoH = logoImg != null ? w * 0.065f * scale : 0f;
        var logoW = logoImg != null ? logoH * ((float)Math.Max(1, logoImg.Width) / Math.Max(1, logoImg.Height)) : 0f;
        var stampW = Math.Max(w * 0.08f, Math.Max(textW, logoW));
        var stampH = logoH + (logoH > 0 && textH > 0 ? lineH * 0.2f : 0) + textH;

        void DrawStamp(float cx, float cy, SKTextAlign align)
        {
            var curTop = cy - stampH * 0.5f;
            if (logoImg != null)
            {
                var left = align == SKTextAlign.Right ? cx - logoW : align == SKTextAlign.Left ? cx : cx - logoW * 0.5f;
                canvas.DrawImage(logoImg, new SKRect(0, 0, logoImg.Width, logoImg.Height), new SKRect(left, curTop, left + logoW, curTop + logoH),
                    SkiaBitmapCodec.GetSamplingOptions(logoImg.Width, logoImg.Height, logoW, logoH), imgPaint);
                curTop += logoH + lineH * 0.2f;
            }
            var baseline = curTop + fontSize * 0.9f;
            foreach (var line in lines)
            {
                SkiaBitmapCodec.DrawAlignedText(canvas, line, cx, baseline, font, paint, align);
                baseline += lineH;
            }
        }

        var pad = w * 0.045f;
        switch (sc.WatermarkPosition)
        {
            case WatermarkPosition.BOTTOM_RIGHT: DrawStamp(w - pad, h - pad - stampH * 0.35f, SKTextAlign.Right); break;
            case WatermarkPosition.BOTTOM_CENTER: DrawStamp(w * 0.5f, h - pad - stampH * 0.35f, SKTextAlign.Center); break;
            case WatermarkPosition.TILED:
            {
                var density = Math.Clamp(sc.WatermarkDensity, 0.4f, 2.6f);
                var angle = Math.Clamp(sc.WatermarkAngleDeg, -65f, 65f);
                var stepX = Math.Max(stampW + w * 0.06f, (w * 0.38f) / density);
                var stepY = Math.Max(stampH + h * 0.05f, stepX * 0.72f);
                canvas.Save();
                canvas.RotateDegrees(angle, w * 0.5f, h * 0.5f);
                var bound = Math.Max(w, h) * 1.45f;
                var row = 0;
                for (var y = -bound * 0.4f; y <= bound; y += stepY)
                {
                    var xOff = (row % 2 == 1) ? stepX * 0.5f : 0f;
                    for (var x = -bound * 0.4f + xOff; x <= bound; x += stepX)
                        DrawStamp(x, y, SKTextAlign.Center);
                    row++;
                }
                canvas.Restore();
                break;
            }
        }
    }

    private static void DrawCalibrationBar(SKCanvas canvas, float pageW, float pageH, float unitPerMm, OutputColorMode mode, float bottomMarginMm)
    {
        uint[] raw = [0xFF00FFFF, 0xFFFF00FF, 0xFFFFFF00, 0xFF000000, 0xFFFF0000, 0xFF00FF00, 0xFF0000FF, 0xFFEBEBEB, 0xFFB4B4B4, 0xFF707070, 0xFF1E1E1E];
        var swW = 5.2f * unitPerMm;
        var bottomM = Math.Max(0f, bottomMarginMm);
        var swHMm = bottomM >= 5.5f ? 3.5f : Math.Clamp(bottomM * 0.52f, 1.1f, 3.2f);
        var swH = swHMm * unitPerMm;
        var gap = 1.1f * unitPerMm;
        var totalW = raw.Length * swW + (raw.Length - 1) * gap;
        var startX = (pageW - totalW) * 0.5f;
        var offsetFromBottomMm = bottomM >= 5.5f
            ? Math.Min(7.5f, bottomM * 0.5f + swHMm * 0.5f)
            : Math.Max(swHMm + 0.35f, bottomM * 0.5f + swHMm * 0.5f);
        var barY = pageH - offsetFromBottomMm * unitPerMm;
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < raw.Length; i++)
        {
            paint.Color = new SKColor((uint)EyeBitmapProcessor.ProofArgbColor(unchecked((int)raw[i]), mode));
            canvas.DrawRect(startX + i * (swW + gap), barY, swW, swH, paint);
        }
    }

    private static uint[] ExtractIrisPaletteSwatches(SKImage? img, int count = 4)
    {
        uint[] fallback = [0xFF5B4BDBu, 0xFF38BDF8u, 0xFFA78BFAu, 0xFF1E293Bu];
        if (img == null) return fallback;
        try
        {
            using var small = new SKBitmap(new SKImageInfo(24, 24, SKColorType.Bgra8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
            using (var c = new SKCanvas(small))
            {
                c.Clear(SKColors.Transparent);
                c.DrawImage(img, new SKRect(0, 0, img.Width, img.Height), new SKRect(0, 0, 24, 24));
            }
            var buckets = new Dictionary<int, (long Count, long SumR, long SumG, long SumB)>();
            for (var y = 3; y < 21; y++)
            for (var x = 3; x < 21; x++)
            {
                var px = small.GetPixel(x, y);
                if (px.Alpha < 120) continue;
                int r = px.Red, g = px.Green, b = px.Blue;
                var lum = 0.299f * r + 0.587f * g + 0.114f * b;
                if (lum > 246f) continue; // skip pure specular catchlights
                var qr = r >> 5;
                var qg = g >> 5;
                var qb = b >> 5;
                var key = (qr << 6) | (qg << 3) | qb;
                if (buckets.TryGetValue(key, out var cur))
                    buckets[key] = (cur.Count + 1, cur.SumR + r, cur.SumG + g, cur.SumB + b);
                else
                    buckets[key] = (1, r, g, b);
            }
            if (buckets.Count == 0) return fallback;
            var picked = buckets.Values
                .OrderByDescending(v => v.Count)
                .Take(count)
                .Select(v =>
                {
                    var r = (byte)Math.Clamp(v.SumR / v.Count, 0, 255);
                    var g = (byte)Math.Clamp(v.SumG / v.Count, 0, 255);
                    var b = (byte)Math.Clamp(v.SumB / v.Count, 0, 255);
                    return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
                })
                .ToList();
            while (picked.Count < count)
                picked.Add(picked[picked.Count % Math.Max(1, picked.Count - 1)]);
            return picked.Take(count).ToArray();
        }
        catch
        {
            return fallback;
        }
    }

    private static int ContrastTextColor(int bg)
    {
        if (((bg >> 24) & 0xFF) == 0) return unchecked((int)0xFF1A1C20);
        int r = (bg >> 16) & 0xFF, g = (bg >> 8) & 0xFF, b = bg & 0xFF;
        return (0.299f * r + 0.587f * g + 0.114f * b) > 140f ? unchecked((int)0xFF1A1C20) : unchecked((int)0xFFF5F6FA);
    }

    private static int AdjustAlpha(int color, float alpha)
    {
        var a = Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
        return (a << 24) | (color & 0x00FFFFFF);
    }
}
