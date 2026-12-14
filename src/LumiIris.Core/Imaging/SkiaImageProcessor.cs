using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using SkiaSharp;

namespace LumiIris.Core.Imaging;

public static class SkiaBitmapCodec
{
    private static readonly string[] PreferredFonts =
    [
        "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Hiragino Sans GB",
        "Noto Sans CJK SC", "Source Han Sans SC", "WenQuanYi Micro Hei", "SimHei", "Segoe UI", "Arial"
    ];

    private static readonly Lazy<SKTypeface> RegularTypeface = new(() => MatchTypeface(SKFontStyleWeight.Normal));
    private static readonly Lazy<SKTypeface> BoldTypeface = new(() => MatchTypeface(SKFontStyleWeight.Bold));

    private static SKTypeface MatchTypeface(SKFontStyleWeight weight)
    {
        var mgr = SKFontManager.Default;
        var style = new SKFontStyle(weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        foreach (var fam in PreferredFonts)
        {
            var tf = mgr.MatchFamily(fam, style);
            if (tf != null) return tf;
        }
        return SKTypeface.Default;
    }

    public static SKFont MakeFont(float sizePx, bool bold = false) =>
        new(bold ? BoldTypeface.Value : RegularTypeface.Value, Math.Max(1f, sizePx))
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias
        };

    public static float MeasureTextWidth(SKFont font, string text) =>
        string.IsNullOrEmpty(text) ? 0f : font.MeasureText(text);

    public static void DrawAlignedText(
        SKCanvas canvas, string text, float x, float baselineY, SKFont font, SKPaint paint, SKTextAlign align = SKTextAlign.Left)
    {
        if (string.IsNullOrEmpty(text)) return;
        canvas.DrawText(text, x, baselineY, align, font, paint);
    }

    public static SKBitmap CreateBlankBitmap(int width, int height)
    {
        var info = new SKImageInfo(
            Math.Max(1, width),
            Math.Max(1, height),
            SKColorType.Bgra8888,
            SKAlphaType.Premul,
            SKColorSpace.CreateSrgb());
        var bmp = new SKBitmap(info);
        bmp.Erase(SKColors.Transparent);
        return bmp;
    }

    public static SKBitmap CreateUnpremulBitmap(int width, int height)
    {
        var info = new SKImageInfo(
            Math.Max(1, width),
            Math.Max(1, height),
            SKColorType.Bgra8888,
            SKAlphaType.Unpremul,
            SKColorSpace.CreateSrgb());
        var bmp = new SKBitmap(info);
        bmp.Erase(SKColors.Transparent);
        return bmp;
    }

    public static SKSamplingOptions GetSamplingOptions(float srcW, float srcH, float dstW, float dstH, bool hasRotation = false)
    {
        if (!hasRotation && MathF.Abs(srcW - dstW) < 0.01f && MathF.Abs(srcH - dstH) < 0.01f)
            return SKSamplingOptions.Default;
        return new SKSamplingOptions(SKCubicResampler.Mitchell);
    }

    public static unsafe SKBitmap CloneExact(SKBitmap source)
    {
        if (source.ColorType == SKColorType.Bgra8888 &&
            source.AlphaType == SKAlphaType.Unpremul &&
            (source.ColorSpace == null || source.ColorSpace.IsSrgb))
        {
            var dst = new SKBitmap(new SKImageInfo(
                Math.Max(1, source.Width),
                Math.Max(1, source.Height),
                SKColorType.Bgra8888,
                SKAlphaType.Unpremul,
                SKColorSpace.CreateSrgb()));
            using var srcPix = source.PeekPixels();
            using var dstPix = dst.PeekPixels();
            if (srcPix != null && dstPix != null)
            {
                var rowBytes = (long)source.Width * 4;
                var sBase = (byte*)srcPix.GetPixels();
                var dBase = (byte*)dstPix.GetPixels();
                for (var y = 0; y < source.Height; y++)
                    Buffer.MemoryCopy(sBase + (long)y * srcPix.RowBytes, dBase + (long)y * dstPix.RowBytes, dstPix.RowBytes, rowBytes);
                return dst;
            }
            dst.Dispose();
        }
        return CopyBitmap(source);
    }

    public static SKBitmap CopyBitmap(SKBitmap source)
    {
        var copy = CreateBlankBitmap(source.Width, source.Height);
        using var canvas = new SKCanvas(copy);
        using var img = SKImage.FromBitmap(source);
        canvas.DrawImage(img, 0, 0);
        return copy;
    }

    public static unsafe int[] ReadArgbPixels(SKBitmap bitmap)
    {
        var w = Math.Max(1, bitmap.Width);
        var h = Math.Max(1, bitmap.Height);
        var outPx = new int[w * h];
        using var pix = bitmap.PeekPixels();
        if (pix == null) return outPx;

        if (bitmap.ColorType == SKColorType.Bgra8888 && bitmap.AlphaType == SKAlphaType.Unpremul)
        {
            var rowBytes = (long)w * 4;
            var srcBase = (byte*)pix.GetPixels();
            fixed (int* dstPtr = outPx)
            {
                var dstBase = (byte*)dstPtr;
                for (var y = 0; y < h; y++)
                    Buffer.MemoryCopy(srcBase + (long)y * pix.RowBytes, dstBase + (long)y * rowBytes, rowBytes, rowBytes);
            }
            return outPx;
        }

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul, SKColorSpace.CreateSrgb());
        fixed (int* ptr = outPx)
        {
            if (!pix.ReadPixels(info, (IntPtr)ptr, w * 4, 0, 0))
            {
                var untagged = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                pix.ReadPixels(untagged, (IntPtr)ptr, w * 4, 0, 0);
            }
        }
        return outPx;
    }

    public static unsafe SKBitmap CreateBitmapFromArgb(int[] argbPixels, int width, int height)
    {
        var w = Math.Max(1, width);
        var h = Math.Max(1, height);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul, SKColorSpace.CreateSrgb());
        var dst = new SKBitmap(info);
        using var dstPix = dst.PeekPixels();
        if (dstPix != null)
        {
            var copyCount = Math.Min(argbPixels.Length, w * h);
            var totalBytes = (long)copyCount * 4;
            fixed (int* srcPtr = argbPixels)
            {
                if (dstPix.RowBytes == w * 4)
                {
                    Buffer.MemoryCopy(srcPtr, (void*)dstPix.GetPixels(), (long)h * dstPix.RowBytes, totalBytes);
                }
                else
                {
                    var srcBase = (byte*)srcPtr;
                    var dstBase = (byte*)dstPix.GetPixels();
                    var rowBytes = (long)w * 4;
                    var fullRows = Math.Min(h, copyCount / w);
                    for (var y = 0; y < fullRows; y++)
                        Buffer.MemoryCopy(srcBase + (long)y * rowBytes, dstBase + (long)y * dstPix.RowBytes, dstPix.RowBytes, rowBytes);
                }
            }
        }
        return dst;
    }

    private static unsafe SKBitmap ReinterpretUnpremulAsSrgb(SKBitmap source)
    {
        var w = Math.Max(1, source.Width);
        var h = Math.Max(1, source.Height);
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul, SKColorSpace.CreateSrgb()));
        using var srcPix = source.PeekPixels();
        using var dstPix = dst.PeekPixels();
        if (srcPix != null && dstPix != null && source.ColorType == SKColorType.Bgra8888 && source.AlphaType == SKAlphaType.Unpremul)
        {
            var rowBytes = (long)w * 4;
            var sBase = (byte*)srcPix.GetPixels();
            var dBase = (byte*)dstPix.GetPixels();
            for (var y = 0; y < h; y++)
                Buffer.MemoryCopy(sBase + (long)y * srcPix.RowBytes, dBase + (long)y * dstPix.RowBytes, dstPix.RowBytes, rowBytes);
        }
        source.Dispose();
        return dst;
    }

    public static SKBitmap? DecodeFile(string filePath, int maxDimension = 0)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        try
        {
            using var data = SKData.Create(filePath);
            if (data == null) return null;

            using var codec = SKCodec.Create(data);
            var srgb = SKColorSpace.CreateSrgb();
            if (codec != null && codec.Info.Width > 0 && codec.Info.Height > 0 && codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
            {
                var srcW = codec.Info.Width;
                var srcH = codec.Info.Height;
                var longest = Math.Max(srcW, srcH);

                var srgbInfo = new SKImageInfo(srcW, srcH, SKColorType.Bgra8888, SKAlphaType.Unpremul, srgb);
                var fullBmp = new SKBitmap(srgbInfo);
                var res = codec.GetPixels(srgbInfo, fullBmp.GetPixels());
                if (res is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                {
                    fullBmp.Dispose();
                    var untaggedInfo = new SKImageInfo(srcW, srcH, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                    var rawBmp = new SKBitmap(untaggedInfo);
                    res = codec.GetPixels(untaggedInfo, rawBmp.GetPixels());
                    if (res is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                    {
                        fullBmp = ReinterpretUnpremulAsSrgb(rawBmp);
                    }
                    else
                    {
                        rawBmp.Dispose();
                        fullBmp = null!;
                    }
                }

                if (fullBmp != null)
                {
                    if (maxDimension <= 0 || longest <= maxDimension)
                        return fullBmp;

                    var ratio = (float)maxDimension / longest;
                    var tw = Math.Max(1, (int)(srcW * ratio));
                    var th = Math.Max(1, (int)(srcH * ratio));
                    var scaled = ScaleBitmap(fullBmp, tw, th);
                    fullBmp.Dispose();
                    return scaled;
                }
            }

            // Fallback for EXIF-rotated photos or codecs where SKImage handles orientation
            using var img = SKImage.FromEncodedData(data);
            if (img == null || img.Width <= 0 || img.Height <= 0) return null;

            var imgLongest = Math.Max(img.Width, img.Height);
            if (maxDimension <= 0 || imgLongest <= maxDimension)
            {
                var bmp = CreateBlankBitmap(img.Width, img.Height);
                using var canvas = new SKCanvas(bmp);
                canvas.DrawImage(img, 0, 0);
                return bmp;
            }

            var imgRatio = (float)maxDimension / imgLongest;
            var imgTw = Math.Max(1, (int)(img.Width * imgRatio));
            var imgTh = Math.Max(1, (int)(img.Height * imgRatio));
            var imgScaled = CreateBlankBitmap(imgTw, imgTh);
            using (var canvas = new SKCanvas(imgScaled))
            using (var paint = new SKPaint { IsAntialias = true })
            {
                canvas.DrawImage(img, new SKRect(0, 0, img.Width, img.Height), new SKRect(0, 0, imgTw, imgTh),
                    GetSamplingOptions(img.Width, img.Height, imgTw, imgTh), paint);
            }
            return imgScaled;
        }
        catch
        {
            return null;
        }
    }

    public static SKBitmap ScaleBitmap(SKBitmap source, int targetW, int targetH) =>
        PhotoshopResampler.Resize(source, targetW, targetH);

    public static SKBitmap ScaleNearest(SKBitmap source, int targetW, int targetH)
    {
        var w = Math.Max(1, targetW);
        var h = Math.Max(1, targetH);
        var outBmp = CreateBlankBitmap(w, h);
        using var canvas = new SKCanvas(outBmp);
        using var img = SKImage.FromBitmap(source);
        using var paint = new SKPaint { IsAntialias = false };
        canvas.DrawImage(img, new SKRect(0, 0, source.Width, source.Height), new SKRect(0, 0, w, h),
            new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None), paint);
        return outBmp;
    }

    public static unsafe SKBitmap CropBitmap(SKBitmap source, int left, int top, int width, int height)
    {
        var l = Math.Clamp(left, 0, Math.Max(0, source.Width - 1));
        var t = Math.Clamp(top, 0, Math.Max(0, source.Height - 1));
        var w = Math.Clamp(width, 1, Math.Max(1, source.Width - l));
        var h = Math.Clamp(height, 1, Math.Max(1, source.Height - t));

        if (source.ColorType == SKColorType.Bgra8888 && source.AlphaType == SKAlphaType.Unpremul)
        {
            var dst = new SKBitmap(new SKImageInfo(
                w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul, source.ColorSpace ?? SKColorSpace.CreateSrgb()));
            using var srcPix = source.PeekPixels();
            using var dstPix = dst.PeekPixels();
            if (srcPix != null && dstPix != null)
            {
                var sBase = (byte*)srcPix.GetPixels();
                var dBase = (byte*)dstPix.GetPixels();
                var rowBytes = (long)w * 4;
                var xOffBytes = (long)l * 4;
                for (var y = 0; y < h; y++)
                    Buffer.MemoryCopy(sBase + (long)(t + y) * srcPix.RowBytes + xOffBytes, dBase + (long)y * dstPix.RowBytes, dstPix.RowBytes, rowBytes);
                return dst;
            }
            dst.Dispose();
        }

        var outBmp = CreateBlankBitmap(w, h);
        using var canvas = new SKCanvas(outBmp);
        using var img = SKImage.FromBitmap(source);
        canvas.DrawImage(img, new SKRect(l, t, l + w, t + h), new SKRect(0, 0, w, h), SKSamplingOptions.Default);
        return outBmp;
    }

    public static byte[] EncodePngBytes(SKBitmap bitmap, int dpi = 0)
    {
        byte[] rawBytes;
        using var pix = bitmap.PeekPixels();
        if (pix != null)
        {
            using var pData = pix.Encode(SKEncodedImageFormat.Png, 100);
            if (pData != null)
            {
                rawBytes = pData.ToArray();
                return dpi > 0 ? PngMetadataHelper.InjectPhysDpiChunk(rawBytes, dpi) : rawBytes;
            }
        }
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        rawBytes = data.ToArray();
        return dpi > 0 ? PngMetadataHelper.InjectPhysDpiChunk(rawBytes, dpi) : rawBytes;
    }

    public static string SaveBitmapAsPng(SKBitmap bitmap, string destPath, int dpi = 0)
    {
        var parent = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (dpi > 0)
        {
            var bytes = EncodePngBytes(bitmap, dpi);
            using var dpiFs = File.Create(destPath);
            dpiFs.Write(bytes);
            return destPath;
        }
        using var pix = bitmap.PeekPixels();
        if (pix != null)
        {
            using var pData = pix.Encode(SKEncodedImageFormat.Png, 100);
            if (pData != null)
            {
                using var pFs = File.Create(destPath);
                pData.SaveTo(pFs);
                return destPath;
            }
        }
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(destPath);
        data.SaveTo(fs);
        return destPath;
    }
}

public sealed record HighlightOverlayDescriptor(
    string Id,
    string Name,
    bool IsBuiltIn,
    string? RemotePngPath = null
);

public static class HighlightOverlayProvider
{
    public static readonly IReadOnlyList<HighlightOverlayDescriptor> BuiltIns =
    [
        new("star_dual", "星星双高光", true),
        new("crescent_water", "月牙水润光", true),
        new("diamond_sparkle", "日系碎钻点光", true),
        new("soft_window", "柔雾窗影高光", true),
        new("limbal_dark", "深色美瞳锁边环", true),
        new("glass_dome", "立体玻璃球光泽", true)
    ];

    public static IReadOnlyList<HighlightOverlayDescriptor> ListAll()
    {
        var dir = DesktopStoragePaths.RemoteOverlaysDir;
        var remote = Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.png")
                .Select(f => new HighlightOverlayDescriptor($"remote_{Path.GetFileNameWithoutExtension(f)}", Path.GetFileNameWithoutExtension(f), false, f))
                .ToList()
            : new List<HighlightOverlayDescriptor>();
        return BuiltIns.Concat(remote).ToList();
    }

    public static void DrawOverlay(SKCanvas canvas, string overlayId, float opacity, float cx, float cy, float radius)
    {
        var alpha = (byte)Math.Clamp((int)(Math.Clamp(opacity, 0f, 1f) * 255f), 0, 255);
        if (overlayId.StartsWith("remote_", StringComparison.Ordinal))
        {
            var file = Path.Combine(DesktopStoragePaths.RemoteOverlaysDir, $"{overlayId["remote_".Length..]}.png");
            using var bmp = SkiaBitmapCodec.DecodeFile(file);
            if (bmp != null)
            {
                using var p = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, alpha) };
                using var img = SKImage.FromBitmap(bmp);
                canvas.DrawImage(img, new SKRect(0, 0, bmp.Width, bmp.Height),
                    new SKRect(cx - radius, cy - radius, cx + radius, cy + radius),
                    SkiaBitmapCodec.GetSamplingOptions(bmp.Width, bmp.Height, radius * 2f, radius * 2f), p);
                return;
            }
        }

        using var paint = new SKPaint { IsAntialias = true };
        switch (overlayId)
        {
            case "star_dual":
                paint.Color = new SKColor(255, 255, 255, alpha);
                canvas.DrawCircle(cx - radius * 0.28f, cy - radius * 0.28f, radius * 0.13f, paint);
                canvas.DrawCircle(cx + radius * 0.24f, cy + radius * 0.26f, radius * 0.06f, paint);
                var sx = cx - radius * 0.12f;
                var sy = cy - radius * 0.36f;
                var sr = radius * 0.09f;
                using (var path = new SKPath())
                {
                    path.MoveTo(sx, sy - sr);
                    path.LineTo(sx + sr * 0.25f, sy - sr * 0.25f);
                    path.LineTo(sx + sr, sy);
                    path.LineTo(sx + sr * 0.25f, sy + sr * 0.25f);
                    path.LineTo(sx, sy + sr);
                    path.LineTo(sx - sr * 0.25f, sy + sr * 0.25f);
                    path.LineTo(sx - sr, sy);
                    path.LineTo(sx - sr * 0.25f, sy - sr * 0.25f);
                    path.Close();
                    canvas.DrawPath(path, paint);
                }
                break;

            case "crescent_water":
                using (var shader = SKShader.CreateLinearGradient(
                    new SKPoint(cx, cy + radius * 0.1f), new SKPoint(cx, cy + radius * 0.9f),
                    [new SKColor(255, 255, 255, 0), new SKColor(255, 255, 255, (byte)(alpha * 0.65f))],
                    SKShaderTileMode.Clamp))
                {
                    paint.Shader = shader;
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = radius * 0.12f;
                    paint.StrokeCap = SKStrokeCap.Round;
                    using var arcPath = new SKPath();
                    arcPath.AddArc(new SKRect(cx - radius * 0.68f, cy - radius * 0.45f, cx + radius * 0.68f, cy + radius * 0.85f), 25f, 130f);
                    canvas.DrawPath(arcPath, paint);
                }
                paint.Shader = null;
                paint.Style = SKPaintStyle.Fill;
                paint.Color = new SKColor(255, 255, 255, alpha);
                canvas.DrawOval(new SKRect(cx - radius * 0.36f, cy - radius * 0.42f, cx - radius * 0.14f, cy - radius * 0.22f), paint);
                break;

            case "diamond_sparkle":
                paint.Color = new SKColor(255, 255, 255, alpha);
                foreach (var (dx, dy, r) in new[] { (-0.25f, -0.32f, 0.10f), (-0.38f, -0.15f, 0.05f), (0.28f, -0.22f, 0.045f), (0.20f, 0.32f, 0.055f), (-0.18f, 0.28f, 0.035f) })
                    canvas.DrawCircle(cx + radius * dx, cy + radius * dy, radius * r, paint);
                break;

            case "soft_window":
                using (var shader = SKShader.CreateRadialGradient(
                    new SKPoint(cx - radius * 0.24f, cy - radius * 0.26f), Math.Max(1f, radius * 0.42f),
                    [new SKColor(255, 255, 255, (byte)(alpha * 0.85f)), new SKColor(255, 255, 255, 0)],
                    SKShaderTileMode.Clamp))
                {
                    paint.Shader = shader;
                    canvas.DrawCircle(cx - radius * 0.24f, cy - radius * 0.26f, radius * 0.42f, paint);
                }
                break;

            case "limbal_dark":
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = radius * 0.11f;
                paint.Color = new SKColor(18, 22, 32, (byte)(alpha * 0.55f));
                canvas.DrawCircle(cx, cy, radius * 0.50f, paint);
                break;

            case "glass_dome":
                using (var shader = SKShader.CreateLinearGradient(
                    new SKPoint(cx - radius, cy - radius), new SKPoint(cx + radius, cy + radius),
                    [new SKColor(255, 255, 255, (byte)(alpha * 0.5f)), new SKColor(255, 255, 255, 0), new SKColor(220, 235, 255, (byte)(alpha * 0.25f))],
                    [0f, 0.55f, 1f], SKShaderTileMode.Clamp))
                {
                    paint.Shader = shader;
                    canvas.DrawCircle(cx, cy, radius * 0.96f, paint);
                }
                break;
        }
    }
}

public static class EyeBitmapProcessor
{
    public static bool IsIdentityProcessing(EyeAsset asset, OutputColorMode colorMode = OutputColorMode.RGB)
    {
        var wb = asset.EffectiveWhiteBgRemoval;
        var adj = asset.EffectiveColorAdjustment;
        var ov = asset.EffectiveOverlay;
        return !wb.Enabled &&
               !asset.CircularCrop &&
               adj.IsIdentity &&
               string.IsNullOrWhiteSpace(ov.OverlayId) &&
               colorMode == OutputColorMode.RGB;
    }

    public static SKBitmap ProcessAssetBitmap(SKBitmap source, EyeAsset asset, OutputColorMode colorMode = OutputColorMode.RGB)
    {
        if (IsIdentityProcessing(asset, colorMode))
            return SkiaBitmapCodec.CloneExact(source);

        var wb = asset.EffectiveWhiteBgRemoval;
        using var working = wb.Enabled ? RemoveWhiteBackground(source, wb) : SkiaBitmapCodec.CopyBitmap(source);
        var w = Math.Max(1, working.Width);
        var h = Math.Max(1, working.Height);
        var output = SkiaBitmapCodec.CreateBlankBitmap(w, h);

        using (var canvas = new SKCanvas(output))
        {
            if (asset.CircularCrop)
            {
                using var clip = new SKPath();
                clip.AddOval(new SKRect(0, 0, w, h));
                canvas.ClipPath(clip, antialias: true);
            }

            using var paint = new SKPaint { IsAntialias = true };
            var adj = asset.EffectiveColorAdjustment;
            if (!adj.IsIdentity)
            {
                using var filter = SKColorFilter.CreateColorMatrix(BuildColorMatrixArray(adj));
                paint.ColorFilter = filter;
            }
            using (var img = SKImage.FromBitmap(working))
                canvas.DrawImage(img, 0, 0, paint);

            var ov = asset.EffectiveOverlay;
            if (!string.IsNullOrWhiteSpace(ov.OverlayId))
                HighlightOverlayProvider.DrawOverlay(canvas, ov.OverlayId, ov.Opacity, w * 0.5f, h * 0.5f, Math.Min(w, h) * 0.5f);
        }

        if (colorMode == OutputColorMode.CMYK)
        {
            var proofed = ApplyCmykSoftProofCopy(output);
            output.Dispose();
            return proofed;
        }
        return output;
    }

    public static int ProofArgbColor(int argb, OutputColorMode colorMode)
    {
        if (colorMode != OutputColorMode.CMYK) return argb;
        var a = (argb >> 24) & 0xFF;
        if (a == 0) return argb;
        return (a << 24) | (ProofRgbIntToCmykPreview(argb) & 0x00FFFFFF);
    }

    public static SKBitmap ApplyCmykSoftProofCopy(SKBitmap bitmap)
    {
        var pixels = SkiaBitmapCodec.ReadArgbPixels(bitmap);
        for (var i = 0; i < pixels.Length; i++)
        {
            var px = pixels[i];
            var a = (px >> 24) & 0xFF;
            if (a == 0) continue;
            pixels[i] = (a << 24) | (ProofRgbIntToCmykPreview(px) & 0x00FFFFFF);
        }
        return SkiaBitmapCodec.CreateBitmapFromArgb(pixels, bitmap.Width, bitmap.Height);
    }

    private static int ProofRgbIntToCmykPreview(int argb)
    {
        var r = ((argb >> 16) & 0xFF) / 255f;
        var g = ((argb >> 8) & 0xFF) / 255f;
        var b = (argb & 0xFF) / 255f;
        var maxC = Math.Max(r, Math.Max(g, b));
        var minC = Math.Min(r, Math.Min(g, b));
        var kRaw = 1f - maxC;
        if (kRaw >= 0.999f) return unchecked((int)0xFF121114);

        var inv = 1f / (1f - kRaw);
        var c = Math.Clamp((1f - r - kRaw) * inv, 0f, 1f);
        var m = Math.Clamp((1f - g - kRaw) * inv, 0f, 1f);
        var y = Math.Clamp((1f - b - kRaw) * inv, 0f, 1f);
        if (c + m + y + kRaw > 2.95f)
        {
            var scale = Math.Max(0f, 2.95f - kRaw) / Math.Max(0.001f, c + m + y);
            c *= scale; m *= scale; y *= scale;
        }

        var cEff = Math.Clamp(c * 0.92f + m * 0.05f, 0f, 1f);
        var mEff = Math.Clamp(m * 0.91f + c * 0.08f + y * 0.03f, 0f, 1f);
        var yEff = Math.Clamp(y * 0.95f + m * 0.04f, 0f, 1f);
        var kEff = Math.Clamp(kRaw * 0.94f, 0f, 0.94f);
        var chroma = maxC - minC;
        var soften = Math.Clamp(1f - 0.08f * chroma * chroma, 0.88f, 1f);

        var outR = Math.Clamp((1f - cEff) * (1f - kEff) * soften + r * (1f - soften), 0f, 1f);
        var outG = Math.Clamp((1f - mEff) * (1f - kEff) * soften + g * (1f - soften), 0f, 1f);
        var outB = Math.Clamp((1f - yEff) * (1f - kEff) * soften + b * (1f - soften), 0f, 1f);
        return unchecked((int)0xFF000000) |
               (Math.Clamp((int)MathF.Round(outR * 255f), 0, 255) << 16) |
               (Math.Clamp((int)MathF.Round(outG * 255f), 0, 255) << 8) |
               Math.Clamp((int)MathF.Round(outB * 255f), 0, 255);
    }

    public static async Task<IReadOnlyList<EyeAsset>> GenerateColorVariantsAsync(
        EyeAsset baseAsset, string outputDir, bool useCuratedPalette, int customCount = 6) =>
        await Task.Run(() =>
        {
            using var baseBmp = SkiaBitmapCodec.DecodeFile(baseAsset.LocalBitmapPath);
            if (baseBmp == null) return (IReadOnlyList<EyeAsset>)Array.Empty<EyeAsset>();
            using var rightBmp = !string.IsNullOrWhiteSpace(baseAsset.PairedRightBitmapPath)
                ? SkiaBitmapCodec.DecodeFile(baseAsset.PairedRightBitmapPath!)
                : null;

            var specs = useCuratedPalette
                ? CuratedBjdColorVariants.Presets.Take(Math.Clamp(customCount, 1, CuratedBjdColorVariants.Presets.Count)).ToList()
                : Enumerable.Range(0, Math.Clamp(customCount, 2, 12)).Select(idx =>
                {
                    var hue = (360f / Math.Clamp(customCount, 2, 12)) * idx;
                    if (hue > 180f) hue -= 360f;
                    return new ColorVariantPreset($"色号 {idx + 1}", hue, 1.05f, 0f);
                }).ToList();

            Directory.CreateDirectory(outputDir);
            var results = new List<EyeAsset>();
            for (var idx = 0; idx < specs.Count; idx++)
            {
                var preset = specs[idx];
                var adj = new ColorAdjustment(preset.HueShiftDeg, preset.Saturation, preset.Brightness, baseAsset.EffectiveColorAdjustment.Contrast);
                var variant = baseAsset with
                {
                    Id = $"var_{Guid.NewGuid().ToString("N")[..8]}",
                    Name = $"{baseAsset.Name} · {preset.Name}",
                    Code = $"#V{idx + 1}",
                    SourceType = EyeSourceType.DERIVED_COLOR_VARIANT,
                    PsdGroupId = baseAsset.PsdGroupId ?? baseAsset.Id,
                    ColorAdjustment = adj
                };

                var outFile = Path.Combine(outputDir, $"{variant.Id}.png");
                using (var rendered = ProcessAssetBitmap(baseBmp, variant))
                    SkiaBitmapCodec.SaveBitmapAsPng(rendered, outFile);

                string? rightPath = null;
                if (rightBmp != null)
                {
                    rightPath = Path.Combine(outputDir, $"{variant.Id}_r.png");
                    using var renderedR = ProcessAssetBitmap(rightBmp, variant);
                    SkiaBitmapCodec.SaveBitmapAsPng(renderedR, rightPath);
                }

                results.Add(variant with
                {
                    LocalBitmapPath = outFile,
                    PairedRightBitmapPath = rightPath,
                    ColorAdjustment = new ColorAdjustment()
                });
            }
            return (IReadOnlyList<EyeAsset>)results;
        });

    public static SKBitmap RemoveWhiteBackground(SKBitmap source, WhiteBgRemovalConfig config)
    {
        var pixels = SkiaBitmapCodec.ReadArgbPixels(source);
        var thresh = Math.Clamp(config.Threshold, 0.5f, 0.99f) * 255f;
        var feather = Math.Max(8f, Math.Clamp(config.Feather, 0.01f, 0.35f) * 255f);

        for (var i = 0; i < pixels.Length; i++)
        {
            var px = pixels[i];
            var a = (px >> 24) & 0xFF;
            if (a == 0) continue;
            int r = (px >> 16) & 0xFF, g = (px >> 8) & 0xFF, b = px & 0xFF;
            var luma = 0.299f * r + 0.587f * g + 0.114f * b;
            float chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            var whiteness = luma - chroma * 1.15f;
            if (whiteness >= thresh)
                pixels[i] = px & 0x00FFFFFF;
            else if (whiteness >= thresh - feather)
            {
                var factor = Math.Clamp((thresh - whiteness) / feather, 0f, 1f);
                pixels[i] = ((int)(a * factor) << 24) | (px & 0x00FFFFFF);
            }
        }
        return SkiaBitmapCodec.CreateBitmapFromArgb(pixels, source.Width, source.Height);
    }

    public static float[] BuildColorMatrixArray(ColorAdjustment adj)
    {
        float[] mat =
        [
            1, 0, 0, 0, 0,
            0, 1, 0, 0, 0,
            0, 0, 1, 0, 0,
            0, 0, 0, 1, 0
        ];

        if (adj.HueShiftDeg != 0f)
        {
            var rad = adj.HueShiftDeg * Math.PI / 180.0;
            var cosVal = (float)Math.Cos(rad);
            var sinVal = (float)Math.Sin(rad);
            const float lumR = 0.213f, lumG = 0.715f, lumB = 0.072f;
            float[] hue =
            [
                lumR + cosVal * (1 - lumR) - sinVal * lumR, lumG - cosVal * lumG - sinVal * lumG, lumB - cosVal * lumB + sinVal * (1 - lumB), 0, 0,
                lumR - cosVal * lumR + sinVal * 0.143f, lumG + cosVal * (1 - lumG) + sinVal * 0.140f, lumB - cosVal * lumB - sinVal * 0.283f, 0, 0,
                lumR - cosVal * lumR - sinVal * (1 - lumR), lumG - cosVal * lumG + sinVal * lumG, lumB + cosVal * (1 - lumB) + sinVal * lumB, 0, 0,
                0, 0, 0, 1, 0
            ];
            mat = PostConcat4x5(mat, hue);
        }

        if (MathF.Abs(adj.Saturation - 1f) > 0.0001f)
        {
            var s = Math.Clamp(adj.Saturation, 0f, 2.5f);
            var inv = 1f - s;
            float r = 0.213f * inv, g = 0.715f * inv, b = 0.072f * inv;
            float[] sat =
            [
                r + s, g, b, 0, 0,
                r, g + s, b, 0, 0,
                r, g, b + s, 0, 0,
                0, 0, 0, 1, 0
            ];
            mat = PostConcat4x5(mat, sat);
        }

        var c = Math.Clamp(adj.Contrast, 0.2f, 2.5f);
        var bOff = Math.Clamp(adj.Brightness, -1f, 1f) + 0.5f * (1f - c);
        if (MathF.Abs(c - 1f) > 0.0001f || adj.Brightness != 0f)
        {
            float[] bc =
            [
                c, 0, 0, 0, bOff,
                0, c, 0, 0, bOff,
                0, 0, c, 0, bOff,
                0, 0, 0, 1, 0
            ];
            mat = PostConcat4x5(mat, bc);
        }

        return mat;
    }

    private static float[] PostConcat4x5(float[] a, float[] b)
    {
        var outMat = new float[20];
        for (var row = 0; row < 4; row++)
        {
            var rOff = row * 5;
            for (var col = 0; col < 4; col++)
            {
                float sum = 0;
                for (var k = 0; k < 4; k++) sum += b[rOff + k] * a[k * 5 + col];
                outMat[rOff + col] = sum;
            }
            var tSum = b[rOff + 4];
            for (var k = 0; k < 4; k++) tSum += b[rOff + k] * a[k * 5 + 4];
            outMat[rOff + 4] = tSum;
        }
        return outMat;
    }
}

public sealed record MeasuredArtworkBitmap(
    SKBitmap Bitmap, int WidthPx, int HeightPx, float VerticalContentRatio, bool ShouldDispose);

public sealed record ExistingArtworkMeasurement(int WidthPx, int HeightPx, float VerticalContentRatio);

public static class ImageImportHelper
{
    public static Task<SKBitmap> DecodeFileAsync(string path, int maxDimension = 0) => Task.Run(() =>
        SkiaBitmapCodec.DecodeFile(path, maxDimension)
        ?? throw new InvalidDataException($"无法解码图像文件: {Path.GetFileName(path)}"));

    public static MeasuredArtworkBitmap MeasureAndTrimArtwork(SKBitmap source, bool trimTransparent = true)
    {
        var w = Math.Max(1, source.Width);
        var h = Math.Max(1, source.Height);
        if (w <= 2 || h <= 2) return new(source, w, h, 1f, false);

        var pixels = SkiaBitmapCodec.ReadArgbPixels(source);
        int transparentCount = 0, tMinX = w, tMaxX = -1, tMinY = h, tMaxY = -1;
        for (var y = 0; y < h; y++)
        {
            var off = y * w;
            for (var x = 0; x < w; x++)
            {
                var a = (pixels[off + x] >> 24) & 0xFF;
                if (a <= 4) transparentCount++;
                else
                {
                    if (x < tMinX) tMinX = x; if (x > tMaxX) tMaxX = x;
                    if (y < tMinY) tMinY = y; if (y > tMaxY) tMaxY = y;
                }
            }
        }

        if (transparentCount >= w * h * 0.02f && tMaxX >= tMinX && tMaxY >= tMinY)
        {
            if (trimTransparent)
            {
                var artW = Math.Max(1, tMaxX - tMinX + 1);
                var artH = Math.Max(1, tMaxY - tMinY + 1);
                if (artW == w && artH == h) return new(source, w, h, 1f, false);
                var trimmed = SkiaBitmapCodec.CropBitmap(source, tMinX, tMinY, artW, artH);
                return new(trimmed, artW, artH, 1f, true);
            }
            var rawArtH = Math.Max(1, tMaxY - tMinY + 1);
            return new(source, w, h, Math.Clamp((float)rawArtH / h, 0.25f, 1f), false);
        }

        int[] anchors = [pixels[0], pixels[w - 1], pixels[(h - 1) * w], pixels[h * w - 1], pixels[w / 2], pixels[(h - 1) * w + w / 2], pixels[(h / 2) * w], pixels[(h / 2) * w + w - 1]];
        var rs = anchors.Select(p => (p >> 16) & 0xFF).Order().ToArray();
        var gs = anchors.Select(p => (p >> 8) & 0xFF).Order().ToArray();
        var bs = anchors.Select(p => p & 0xFF).Order().ToArray();
        int bgR = rs[4], bgG = gs[4], bgB = bs[4];

        int oMinY = h, oMaxY = -1;
        for (var y = 0; y < h; y++)
        {
            var off = y * w;
            for (var x = 0; x < w; x++)
            {
                var px = pixels[off + x];
                if (((px >> 24) & 0xFF) <= 4) continue;
                int r = (px >> 16) & 0xFF, g = (px >> 8) & 0xFF, b = px & 0xFF;
                if (Math.Max(Math.Abs(r - bgR), Math.Max(Math.Abs(g - bgG), Math.Abs(b - bgB))) > 14)
                {
                    if (y < oMinY) oMinY = y;
                    if (y > oMaxY) oMaxY = y;
                }
            }
        }
        var ratio = oMaxY > oMinY ? Math.Clamp((float)(oMaxY - oMinY + 1) / h, 0.25f, 1f) : 1f;
        return new(source, w, h, ratio, false);
    }

    public static SKBitmap StripOuterSolidBackgroundAndTrim(SKBitmap source, bool stripSolidBackground = true)
    {
        var w = Math.Max(1, source.Width);
        var h = Math.Max(1, source.Height);
        if (w <= 2 || h <= 2) return SkiaBitmapCodec.CopyBitmap(source);

        var pixels = SkiaBitmapCodec.ReadArgbPixels(source);
        var transCount = pixels.Count(px => ((px >> 24) & 0xFF) <= 12);

        if (stripSolidBackground && transCount < w * h * 0.05f)
        {
            var perim = new List<int>(w * 2 + h * 2);
            for (var x = 0; x < w; x++)
            {
                perim.Add(x);
                if (h > 1) perim.Add((h - 1) * w + x);
            }
            for (var y = 1; y < h - 1; y++)
            {
                perim.Add(y * w);
                if (w > 1) perim.Add(y * w + w - 1);
            }

            var rs = perim.Select(i => (pixels[i] >> 16) & 0xFF).Order().ToArray();
            var gs = perim.Select(i => (pixels[i] >> 8) & 0xFF).Order().ToArray();
            var bs = perim.Select(i => pixels[i] & 0xFF).Order().ToArray();
            int mid = perim.Count / 2;
            int bgR = rs[mid], bgG = gs[mid], bgB = bs[mid];

            static bool IsSolidBgPixel(int argb, int r0, int g0, int b0)
            {
                if (((argb >> 24) & 0xFF) <= 16) return true;
                int r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
                int diff = Math.Max(Math.Abs(r - r0), Math.Max(Math.Abs(g - g0), Math.Abs(b - b0)));
                if (diff <= 30) return true;
                if (diff > 44) return false;
                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                float sat = maxC > 0 ? (maxC - minC) / (float)maxC : 0f;
                return sat <= 0.16f;
            }

            var uniformBorder = perim.Count(i => IsSolidBgPixel(pixels[i], bgR, bgG, bgB));
            if (uniformBorder >= perim.Count * 0.45f)
            {
                float cx = w * 0.5f, cy = h * 0.5f;
                float minSide = Math.Min(w, h);
                float protectRadiusSq = (minSide * 0.36f) * (minSide * 0.36f);

                var visited = new bool[w * h];
                var queue = new int[w * h];
                int head = 0, tail = 0;

                foreach (var idx in perim)
                {
                    if (!visited[idx] && IsSolidBgPixel(pixels[idx], bgR, bgG, bgB))
                    {
                        visited[idx] = true;
                        queue[tail++] = idx;
                    }
                }

                while (head < tail)
                {
                    var cur = queue[head++];
                    int x = cur % w, y = cur / w;
                    float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                    if (dx * dx + dy * dy < protectRadiusSq)
                    {
                        visited[cur] = false;
                        continue;
                    }
                    pixels[cur] &= 0x00FFFFFF;

                    void TryEnqueue(int n)
                    {
                        if (visited[n]) return;
                        if (!IsSolidBgPixel(pixels[n], bgR, bgG, bgB)) return;
                        int nx = n % w, ny = n / w;
                        float ndx = nx + 0.5f - cx, ndy = ny + 0.5f - cy;
                        if (ndx * ndx + ndy * ndy < protectRadiusSq) return;
                        visited[n] = true;
                        queue[tail++] = n;
                    }

                    if (x > 0) TryEnqueue(cur - 1);
                    if (x + 1 < w) TryEnqueue(cur + 1);
                    if (y > 0) TryEnqueue(cur - w);
                    if (y + 1 < h) TryEnqueue(cur + w);
                }

                // Softly feather 1-pixel rim next to stripped background for smooth circular cut
                for (var y = 1; y < h - 1; y++)
                {
                    var row = y * w;
                    for (var x = 1; x < w - 1; x++)
                    {
                        var idx = row + x;
                        var a = (pixels[idx] >> 24) & 0xFF;
                        if (a == 0) continue;
                        if (visited[idx - 1] || visited[idx + 1] || visited[idx - w] || visited[idx + w])
                        {
                            int r = (pixels[idx] >> 16) & 0xFF, g = (pixels[idx] >> 8) & 0xFF, b = pixels[idx] & 0xFF;
                            int diff = Math.Max(Math.Abs(r - bgR), Math.Max(Math.Abs(g - bgG), Math.Abs(b - bgB)));
                            if (diff <= 56)
                                pixels[idx] = ((int)MathF.Round(a * 0.5f) << 24) | (pixels[idx] & 0x00FFFFFF);
                        }
                    }
                }
            }
        }

        // Measure tight non-transparent artwork bounds and center in 1:1 square with 2% breathing pad (pure Unpremul copy)
        int minX = w, maxX = -1, minY = h, maxY = -1;
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                if (((pixels[row + x] >> 24) & 0xFF) > 8)
                {
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
            return SkiaBitmapCodec.CreateBitmapFromArgb(pixels, w, h);

        int artW = maxX - minX + 1;
        int artH = maxY - minY + 1;
        int pad = Math.Max(2, (int)MathF.Round(Math.Max(artW, artH) * 0.02f));
        int side = Math.Max(1, Math.Max(artW, artH) + pad * 2);
        int dstX = (side - artW) / 2;
        int dstY = (side - artH) / 2;
        var outPixels = new int[side * side];
        for (var y = 0; y < artH; y++)
            Array.Copy(pixels, (minY + y) * w + minX, outPixels, (dstY + y) * side + dstX, artW);
        return SkiaBitmapCodec.CreateBitmapFromArgb(outPixels, side, side);
    }

    public static (SKBitmap Bitmap, bool ShouldDispose) CropSingleRegionIfSparseCanvas(
        SKBitmap source, Psd.EyeAutoSplitPlan plan)
    {
        if (plan.Regions.Count != 1)
            return (source, false);

        var reg = plan.Regions[0];
        var regionArea = (long)reg.EffectiveCropWidth * reg.EffectiveCropHeight;
        var canvasArea = (long)Math.Max(1, source.Width) * Math.Max(1, source.Height);
        if (regionArea <= 0 || regionArea >= canvasArea * 0.55)
            return (source, false);

        var cropped = SkiaBitmapCodec.CropBitmap(
            source, reg.CropLeft, reg.CropTop, reg.EffectiveCropWidth, reg.EffectiveCropHeight);
        return (cropped, true);
    }

    public static Task<ExistingArtworkMeasurement?> MeasureExistingFileAsync(string path) => Task.Run(() =>
    {
        using var bmp = SkiaBitmapCodec.DecodeFile(path);
        if (bmp == null) return (ExistingArtworkMeasurement?)null;
        var m = MeasureAndTrimArtwork(bmp, trimTransparent: false);
        var res = new ExistingArtworkMeasurement(Math.Max(1, bmp.Width), Math.Max(1, bmp.Height), m.VerticalContentRatio);
        if (m.ShouldDispose && !ReferenceEquals(m.Bitmap, bmp)) m.Bitmap.Dispose();
        return (ExistingArtworkMeasurement?)res;
    });
}
