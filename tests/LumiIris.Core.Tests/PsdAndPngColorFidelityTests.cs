using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;
using LumiIris.Core.Storage;
using SkiaSharp;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class PsdAndPngColorFidelityTests
{
    [Fact]
    public void IccDisplayP3TransformsWideGamutColorsTowardSrgb()
    {
        var icc = BuildTestDisplayP3IccProfile();
        var converter = PsdColorConverter.FromIccProfile(PsdColorMode.Rgb, icc);
        Assert.False(converter.IsIdentitySrgb);

        var converted = converter.ConvertRgbBytesToSrgbInt(200, 80, 80);
        var r = (converted >> 16) & 0xFF;
        var g = (converted >> 8) & 0xFF;
        var b = converted & 0xFF;

        Assert.True(r > 210, $"Expected Display P3 R boost (> 210), got {r}");
        Assert.True(g < 72, $"Expected Display P3 G desaturation shift (< 72), got {g}");
        Assert.True(b < 78, $"Expected Display P3 B shift (< 78), got {b}");
    }

    [Fact]
    public void CmykIccMft1AndFallbackAvoidElectricPrimaryArtifact()
    {
        var cmykIcc = BuildTestCmykMft1IccProfile();
        var iccConv = PsdColorConverter.FromIccProfile(PsdColorMode.Cmyk, cmykIcc);

        var whiteRgb = iccConv.ConvertPsdCmykBytesToSrgbInt(255, 255, 255, 255);
        Assert.True(((whiteRgb >> 16) & 0xFF) > 245);
        Assert.True(((whiteRgb >> 8) & 0xFF) > 245);

        var cyanInkRgb = iccConv.ConvertPsdCmykBytesToSrgbInt(0, 255, 255, 255);
        Assert.True(((cyanInkRgb >> 16) & 0xFF) < 60, $"CMYK Cyan ink R should be low, got {(cyanInkRgb >> 16) & 0xFF}");
        Assert.True((cyanInkRgb & 0xFF) > 150, $"CMYK Cyan ink B should be strong, got {cyanInkRgb & 0xFF}");

        var fallbackConv = PsdColorConverter.FromIccProfile(PsdColorMode.Cmyk, Array.Empty<byte>());
        var fbCyan = fallbackConv.ConvertPsdCmykBytesToSrgbInt(0, 255, 255, 255);
        var fg = (fbCyan >> 8) & 0xFF;
        var fb = fbCyan & 0xFF;
        Assert.InRange(fg, 130, 205);
        Assert.True(fb >= 210, $"Fallback Coated Cyan blue should remain vivid: got {fb}");
    }

    [Fact]
    public void LabColorModeConvertsD50LabToSrgbAccurately()
    {
        var neutral = PsdColorConverter.LabToSrgbInt(128, 128, 128);
        var nr = (neutral >> 16) & 0xFF;
        var ng = (neutral >> 8) & 0xFF;
        var nb = neutral & 0xFF;
        Assert.InRange(nr, 113, 126);
        Assert.True(Math.Abs(nr - ng) <= 2 && Math.Abs(ng - nb) <= 2);

        var warmRed = PsdColorConverter.LabToSrgbInt(140, 198, 183);
        Assert.True(((warmRed >> 16) & 0xFF) > 200);
        Assert.InRange((warmRed >> 8) & 0xFF, 40, 130);
        Assert.True((warmRed & 0xFF) < 60);
    }

    [Fact]
    public void Section5TransparencyUnpremultipliesWhiteMatteOnlyWhenLayerCountNegative()
    {
        var parser = new PsdBinaryParser();
        var transparentPsd = BuildMinimalSection5Psd(
            width: 2, height: 2, channels: 4, rawLayerCount: -1,
            r: 255, g: 128, b: 128, a: 128);
        var docTrans = parser.ParseMetadata(transparentPsd);
        Assert.True(docTrans.HasMergedTransparency);
        var decodedTrans = parser.DecodeMergedComposite(transparentPsd, docTrans, 64);
        Assert.NotNull(decodedTrans);
        var pTrans = decodedTrans!.ArgbPixels[0];
        Assert.Equal(128, (pTrans >> 24) & 0xFF);
        Assert.Equal(255, (pTrans >> 16) & 0xFF);
        Assert.True(((pTrans >> 8) & 0xFF) <= 5, $"Unpremultiplied G should be <= 5, got {(pTrans >> 8) & 0xFF}");

        var spotChannelPsd = BuildMinimalSection5Psd(
            width: 2, height: 2, channels: 4, rawLayerCount: +1,
            r: 40, g: 160, b: 220, a: 0);
        var docSpot = parser.ParseMetadata(spotChannelPsd);
        Assert.False(docSpot.HasMergedTransparency);
        var decodedSpot = parser.DecodeMergedComposite(spotChannelPsd, docSpot, 64);
        Assert.NotNull(decodedSpot);
        var pSpot = decodedSpot!.ArgbPixels[0];
        Assert.Equal(255, (pSpot >> 24) & 0xFF);
        Assert.Equal(40, (pSpot >> 16) & 0xFF);
        Assert.Equal(160, (pSpot >> 8) & 0xFF);
        Assert.Equal(220, pSpot & 0xFF);
    }

    [Fact]
    public void ZipPrediction16BitAnd32BitFloatDecodeExactBrightnessAndLr16()
    {
        var parser = new PsdBinaryParser();

        int[] rawU16 = [0, 16384, 32768, 65535];
        var psd16 = Build16BitZipPredictedPsd(width: 4, height: 1, grayU16: rawU16);
        var doc16 = parser.ParseMetadata(psd16);
        Assert.Equal(16, doc16.Header.Depth);
        var dec16 = parser.DecodeMergedComposite(psd16, doc16, 64);
        Assert.NotNull(dec16);
        Assert.Equal(0, dec16!.ArgbPixels[0] & 0xFF);
        Assert.True(Math.Abs((dec16.ArgbPixels[1] & 0xFF) - 64) <= 1);
        Assert.True(Math.Abs((dec16.ArgbPixels[2] & 0xFF) - 128) <= 1);
        Assert.Equal(255, dec16.ArgbPixels[3] & 0xFF);

        float[] floats = [0.0f, 0.214041f, 1.0f];
        var psd32 = Build32BitZipPredictedPsd(width: 3, height: 1, grayFloats: floats);
        var doc32 = parser.ParseMetadata(psd32);
        Assert.Equal(32, doc32.Header.Depth);
        var dec32 = parser.DecodeMergedComposite(psd32, doc32, 64);
        Assert.NotNull(dec32);
        Assert.Equal(0, dec32!.ArgbPixels[0] & 0xFF);
        var midSrgb = dec32.ArgbPixels[1] & 0xFF;
        Assert.True(Math.Abs(midSrgb - 127) <= 2, $"Linear 0.214 float must gamma-encode to sRGB ~127, got {midSrgb}");
        Assert.Equal(255, dec32.ArgbPixels[2] & 0xFF);

        // Verify Lr16 global layer block parsing for 16-bit layered PSDs
        var lr16Psd = Build16BitLr16LayerPsd(2, 2, 50000, 10000, 30000);
        var lr16Doc = parser.ParseMetadata(lr16Psd);
        var lr16Layer = Assert.Single(lr16Doc.LayersTopToBottom);
        var decLr16 = parser.DecodeLayerRaster(lr16Psd, lr16Doc, lr16Layer, 64);
        Assert.NotNull(decLr16);
        var p = decLr16!.ArgbPixels[0];
        Assert.True(Math.Abs(((p >> 16) & 0xFF) - 195) <= 2);
        Assert.True(Math.Abs(((p >> 8) & 0xFF) - 39) <= 2);
        Assert.True(Math.Abs((p & 0xFF) - 117) <= 2);
    }

    [Fact]
    public void BlendModesAndSpecial8FillOpacityMatchPhotoshopMath()
    {
        var (slDarkR, _, _) = PsdBlendCompositor.EvaluateBlendRgb(0.5f, 0.5f, 0.5f, 0.25f, 0.25f, 0.25f, "sLit", 1f);
        Assert.True(MathF.Abs(slDarkR - 0.375f) < 0.002f);

        var (slLightR, _, _) = PsdBlendCompositor.EvaluateBlendRgb(0.2f, 0.2f, 0.2f, 0.8f, 0.8f, 0.8f, "sLit", 1f);
        Assert.True(MathF.Abs(slLightR - 0.3488f) < 0.003f, $"Expected Soft Light cubic D ~0.3488, got {slLightR}");

        var (dodgeR, _, _) = PsdBlendCompositor.EvaluateBlendRgb(0.4f, 0.4f, 0.4f, 1.0f, 1.0f, 1.0f, "div ", 0.5f);
        Assert.True(MathF.Abs(dodgeR - 0.8f) < 0.002f, $"Expected Color Dodge Fill 50% = 0.8, got {dodgeR}");

        var (hmZeroR, _, _) = PsdBlendCompositor.EvaluateBlendRgb(0.35f, 0.35f, 0.35f, 0.9f, 0.9f, 0.9f, "hMix", 0f);
        Assert.True(MathF.Abs(hmZeroR - 0.35f) < 0.002f);

        var (cr, cg, cb) = PsdBlendCompositor.EvaluateBlendRgb(0.2f, 0.6f, 0.2f, 0.9f, 0.1f, 0.1f, "colr", 1f);
        var lumIn = 0.3f * 0.2f + 0.59f * 0.6f + 0.11f * 0.2f;
        var lumOut = 0.3f * cr + 0.59f * cg + 0.11f * cb;
        Assert.True(MathF.Abs(lumIn - lumOut) < 0.02f);
        Assert.True(cr > cg && cr > cb);
    }

    [Fact]
    public void CompositorHandlesPassThroughVsIsolatedGroupClippingMaskAndInvert()
    {
        var parser = new PsdBinaryParser();
        var psdBytes = BuildLayeredTestPsd("pass");
        var doc = parser.ParseMetadata(psdBytes);
        Assert.Equal(4, doc.LayersTopToBottom.Count);

        using var session = parser.OpenPixelSession(psdBytes, doc);
        var passPixels = PsdBlendCompositor.ComposeRegion(doc, null, session.AsCompositorSource(), 0, 0, 4, 4, 4, 4);
        Assert.Equal(0, (passPixels[0] >> 24) & 0xFF);
        var centerPass = passPixels[1 * 4 + 1];
        Assert.Equal(255, (centerPass >> 24) & 0xFF);
        Assert.True(((centerPass >> 16) & 0xFF) > 240 && ((centerPass >> 8) & 0xFF) < 15 && (centerPass & 0xFF) > 240,
            $"Inverted green should become magenta: {centerPass:X8}");

        var isolatedPsd = BuildLayeredTestPsd("norm");
        var isolatedDoc = parser.ParseMetadata(isolatedPsd);
        using var isoSession = parser.OpenPixelSession(isolatedPsd, isolatedDoc);
        var isoPixels = PsdBlendCompositor.ComposeRegion(isolatedDoc, null, isoSession.AsCompositorSource(), 0, 0, 4, 4, 4, 4);
        var centerIso = isoPixels[1 * 4 + 1];
        Assert.Equal(255, (centerIso >> 24) & 0xFF);
        Assert.True(((centerIso >> 8) & 0xFF) > 240 && ((centerIso >> 16) & 0xFF) < 15,
            $"Isolated group invert must leave green base un-inverted: {centerIso:X8}");
    }

    [Fact]
    public void AdjustmentParsersDecodeCurvesLevelsColorBalance()
    {
        using var curvMs = new MemoryStream();
        WriteByte(curvMs, 0);
        WriteBe16(curvMs, 4);
        WriteBe32(curvMs, 1);
        WriteBe16(curvMs, 0);
        WriteBe16(curvMs, 3);
        WriteBe16(curvMs, 0); WriteBe16(curvMs, 0);
        WriteBe16(curvMs, 200); WriteBe16(curvMs, 128);
        WriteBe16(curvMs, 255); WriteBe16(curvMs, 255);

        var curvSpec = PsdAdjustmentParser.ParseAdjustmentBlock("curv", curvMs.ToArray(), null);
        Assert.NotNull(curvSpec);
        var cAdj = PsdAdjustmentEngine.ApplyAdjustment(curvSpec!, 128, 128, 128);
        Assert.True(Math.Abs((cAdj & 0xFF) - 200) <= 2, $"Curve point (128->200) failed: {cAdj & 0xFF}");

        using var blncMs = new MemoryStream();
        WriteBe16(blncMs, 0); WriteBe16(blncMs, 0); WriteBe16(blncMs, 0);
        WriteBe16(blncMs, 60); WriteBe16(blncMs, 0); WriteBe16(blncMs, -40);
        WriteBe16(blncMs, 0); WriteBe16(blncMs, 0); WriteBe16(blncMs, 0);
        WriteBe16(blncMs, 0);
        var blncSpec = PsdAdjustmentParser.ParseAdjustmentBlock("blnc", blncMs.ToArray(), null);
        Assert.NotNull(blncSpec);
        var bAdj = PsdAdjustmentEngine.ApplyAdjustment(blncSpec!, 128, 128, 128);
        Assert.True(((bAdj >> 16) & 0xFF) > 150);
        Assert.True((bAdj & 0xFF) < 110);

        using var levlMs = new MemoryStream();
        WriteBe16(levlMs, 2);
        for (var idx = 0; idx < 5; idx++)
        {
            if (idx == 0)
            {
                WriteBe16(levlMs, 26); WriteBe16(levlMs, 255); WriteBe16(levlMs, 0); WriteBe16(levlMs, 255); WriteBe16(levlMs, 150);
            }
            else
            {
                WriteBe16(levlMs, 0); WriteBe16(levlMs, 255); WriteBe16(levlMs, 0); WriteBe16(levlMs, 255); WriteBe16(levlMs, 100);
            }
        }
        var levlSpec = PsdAdjustmentParser.ParseAdjustmentBlock("levl", levlMs.ToArray(), null);
        Assert.NotNull(levlSpec);
        var lAdj = PsdAdjustmentEngine.ApplyAdjustment(levlSpec!, 128, 128, 128);
        Assert.True((lAdj & 0xFF) > 140, $"Levels gamma 1.5 should lift midgray > 140, got {lAdj & 0xFF}");
    }

    [Fact]
    public async Task LayerMaskAndLfx2SolidFillAtZeroFillOpacity_EndToEndPsdServiceAndPngLossless()
    {
        var psdBytes = BuildMaskAndLfx2TestPsd();
        var parser = new PsdBinaryParser();
        var doc = parser.ParseMetadata(psdBytes);
        var layer = Assert.Single(doc.LayersTopToBottom);
        Assert.NotNull(layer.Extras.MaskMeta);
        Assert.Equal(0f, layer.Extras.FillOpacity, 0.01f);
        Assert.NotNull(layer.Extras.Effects?.SolidFill);

        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_psdfidelity_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var psdPath = Path.Combine(tmpDir, "mask_lfx2.psd");
            File.WriteAllBytes(psdPath, psdBytes);

            var svc = new PsdSkiaService();
            using var composed = await svc.ComposeLayersAsync(psdPath, doc, doc.LayersTopToBottom.Select(l => l.Node).ToList(), 64);
            var outPng = Path.Combine(tmpDir, "composed.png");
            SkiaBitmapCodec.SaveBitmapAsPng(composed, outPng);

            using var reloaded = SkiaBitmapCodec.DecodeFile(outPng);
            Assert.NotNull(reloaded);
            var px = SkiaBitmapCodec.ReadArgbPixels(reloaded!);
            Assert.Equal(0, (px[0] >> 24) & 0xFF);
            var pVisible = px[1];
            Assert.Equal(255, (pVisible >> 24) & 0xFF);
            Assert.True((pVisible & 0xFF) > 240 && ((pVisible >> 16) & 0xFF) < 10,
                $"SoFi overlay must stay blue at iOpa=0: {pVisible:X8}");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void SrgbPngPipeline_ZeroPostProcessingAndBitExactRoundtripIncludingSemiTransparentPixels()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_png_exact_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            const int w = 16;
            const int h = 16;
            var expected = new int[w * h];
            // Fill with varied opaque, saturated, catchlight, and non-premul semi-transparent pixels
            for (var i = 0; i < expected.Length; i++)
            {
                var a = i switch
                {
                    0 => 0,
                    1 => 1,
                    2 => 19,
                    3 => 137,
                    4 => 200,
                    _ => 255
                };
                var r = (i * 23 + 17) & 0xFF;
                var g = (i * 41 + 83) & 0xFF;
                var b = (i * 67 + 199) & 0xFF;
                if (i == 5) { a = 255; r = 255; g = 255; b = 255; }
                if (i == 6) { a = 255; r = 12; g = 14; b = 22; }
                if (i == 7) { a = 137; r = 240; g = 80; b = 160; }
                if (i == 1) { a = 1; r = 30; g = 180; b = 250; }
                expected[i] = a == 0 ? 0 : (a << 24) | (r << 16) | (g << 8) | b;
            }

            var srcPng = Path.Combine(tmpDir, "src.png");
            using (var initial = SkiaBitmapCodec.CreateBitmapFromArgb(expected, w, h))
                SkiaBitmapCodec.SaveBitmapAsPng(initial, srcPng);

            using var decoded = SkiaBitmapCodec.DecodeFile(srcPng, 3600);
            Assert.NotNull(decoded);

            var measured = ImageImportHelper.MeasureAndTrimArtwork(decoded!, trimTransparent: false);
            var identityAsset = new EyeAsset("id_1", "原色眼", LocalBitmapPath: srcPng);
            Assert.True(EyeBitmapProcessor.IsIdentityProcessing(identityAsset, OutputColorMode.RGB));

            using var processed = EyeBitmapProcessor.ProcessAssetBitmap(measured.Bitmap, identityAsset, OutputColorMode.RGB);
            if (measured.ShouldDispose && !ReferenceEquals(measured.Bitmap, decoded))
                measured.Bitmap.Dispose();

            var dstPng = Path.Combine(tmpDir, "dst.png");
            SkiaBitmapCodec.SaveBitmapAsPng(processed, dstPng);

            using var reloaded = SkiaBitmapCodec.DecodeFile(dstPng);
            Assert.NotNull(reloaded);
            var actual = SkiaBitmapCodec.ReadArgbPixels(reloaded!);

            var maxDelta = 0;
            for (var i = 0; i < expected.Length; i++)
            {
                var ea = (expected[i] >> 24) & 0xFF;
                var er = (expected[i] >> 16) & 0xFF;
                var eg = (expected[i] >> 8) & 0xFF;
                var eb = expected[i] & 0xFF;
                var aa = (actual[i] >> 24) & 0xFF;
                var ar = (actual[i] >> 16) & 0xFF;
                var ag = (actual[i] >> 8) & 0xFF;
                var ab = actual[i] & 0xFF;
                maxDelta = Math.Max(maxDelta, Math.Max(Math.Abs(ea - aa), Math.Max(Math.Abs(er - ar), Math.Max(Math.Abs(eg - ag), Math.Abs(eb - ab)))));
            }
            Assert.Equal(0, maxDelta);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void DisplayP3IccPng_IsConvertedAccuratelyToSrgbOnDecode()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_png_p3_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var p3Space = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3);
            var p3Info = new SKImageInfo(8, 8, SKColorType.Bgra8888, SKAlphaType.Unpremul, p3Space);
            using var p3Bmp = new SKBitmap(p3Info);
            // Display P3 (234, 51, 35) corresponds to saturated sRGB red (~255, ~0, ~0)
            var p3Pixels = new int[64];
            Array.Fill(p3Pixels, unchecked((int)0xFFEA3323));
            System.Runtime.InteropServices.Marshal.Copy(p3Pixels, 0, p3Bmp.GetPixels(), p3Pixels.Length);

            var p3Png = Path.Combine(tmpDir, "p3_red.png");
            using (var pix = p3Bmp.PeekPixels())
            using (var data = pix.Encode(SKEncodedImageFormat.Png, 100))
            using (var fs = File.Create(p3Png))
                data!.SaveTo(fs);

            using var decoded = SkiaBitmapCodec.DecodeFile(p3Png);
            Assert.NotNull(decoded);
            var outPx = SkiaBitmapCodec.ReadArgbPixels(decoded!);
            var px = outPx[0];
            var r = (px >> 16) & 0xFF;
            var g = (px >> 8) & 0xFF;
            var b = px & 0xFF;

            Assert.True(r >= 248, $"Display P3 red must convert into sRGB R >= 248, got R={r}, G={g}, B={b}");
            Assert.True(g <= 12, $"Display P3 red must convert into sRGB G <= 12, got G={g}");
            Assert.True(b <= 12, $"Display P3 red must convert into sRGB B <= 12, got B={b}");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public async Task ExtractMultiEyeCropsAsync_DefaultsToZeroPixelPostProcessing()
    {
        const int w = 260, h = 140;
        var px = new int[w * h];
        Array.Fill(px, unchecked((int)0xFFFCFCFD)); // Near-white neutral studio paper
        void DrawPaleRimEye(float cx, float cy)
        {
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (d <= 44f && d > 32f) px[y * w + x] = unchecked((int)0xFFF0F4FA); // pale sclera edge close to white
                else if (d <= 32f && d > 14f) px[y * w + x] = unchecked((int)0xFF38BDF8);
                else if (d <= 14f) px[y * w + x] = unchecked((int)0xFF0F172A);
            }
        }
        DrawPaleRimEye(70f, 70f);
        DrawPaleRimEye(190f, 70f);

        using var sheet = SkiaBitmapCodec.CreateBitmapFromArgb(px, w, h);
        var svc = new PsdSkiaService();
        var analysis = await svc.ExtractMultiEyeCropsAsync(sheet);
        Assert.Equal(2, analysis.Plan.Regions.Count);
        Assert.Equal(2, analysis.Crops.Count);

        for (var i = 0; i < analysis.Crops.Count; i++)
        {
            var reg = analysis.Plan.Regions[i];
            using var expectedCrop = SkiaBitmapCodec.CropBitmap(sheet, reg.CropLeft, reg.CropTop, reg.EffectiveCropWidth, reg.EffectiveCropHeight);
            var expPx = SkiaBitmapCodec.ReadArgbPixels(expectedCrop);
            var actPx = SkiaBitmapCodec.ReadArgbPixels(analysis.Crops[i]);
            Assert.Equal(expPx.Length, actPx.Length);
            for (var p = 0; p < expPx.Length; p++)
                Assert.Equal(expPx[p], actPx[p]);
            analysis.Crops[i].Dispose();
        }
    }

    [Fact]
    public async Task PsdLargeCanvas_Above3600Px_DecodesAtExactOneToOneNativeResolution()
    {
        const int w = 4200, h = 3200;
        var psdBytes = BuildLargeRlePsd4200x3200();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"lumi_4200_{Guid.NewGuid():N}.psd");
        File.WriteAllBytes(tmpFile, psdBytes);
        try
        {
            var svc = new PsdSkiaService();
            var doc = await svc.ParseMetadataAsync(tmpFile);
            using var composed = await svc.ComposeLayersAsync(
                tmpFile, doc, doc.LayersTopToBottom.Select(l => l.Node).ToList());
            Assert.Equal(w, composed.Width);
            Assert.Equal(h, composed.Height);

            var cPx = SkiaBitmapCodec.ReadArgbPixels(composed);
            var pEven = cPx[2001 * w + 100];
            var pOdd = cPx[2001 * w + 101];
            Assert.Equal(240, (pEven >> 16) & 0xFF);
            Assert.Equal(16, (pOdd >> 16) & 0xFF);

            using var merged = await svc.GetMergedPreviewBitmapAsync(tmpFile, doc, includeBackground: true);
            Assert.NotNull(merged);
            Assert.Equal(w, merged!.Width);
            Assert.Equal(h, merged.Height);

            var mPx = SkiaBitmapCodec.ReadArgbPixels(merged);
            Assert.Equal(240, (mPx[2001 * w + 100] >> 16) & 0xFF);
            Assert.Equal(16, (mPx[2001 * w + 101] >> 16) & 0xFF);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public void PhotoshopResampler_ProducesSharperEdgesThanLinearMipmap_WithZeroColorOvershoot()
    {
        const int srcSize = 1000, dstSize = 360;
        var srcPx = new int[srcSize * srcSize];
        for (var y = 0; y < srcSize; y++)
        for (var x = 0; x < srcSize; x++)
        {
            var dx = x - 500f;
            var dy = y - 500f;
            var r = MathF.Sqrt(dx * dx + dy * dy);
            if (x >= 460 && x <= 540 && y >= 460 && y <= 540)
            {
                srcPx[y * srcSize + x] = unchecked((int)0xFF50A0DC); // uniform solid block (80, 160, 220)
            }
            else if (r <= 290f && r >= 120f)
            {
                var ang = MathF.Atan2(dy, dx);
                var sector = (int)MathF.Floor((ang + MathF.PI) / (MathF.PI / 36f));
                srcPx[y * srcSize + x] = (sector % 2 == 0)
                    ? unchecked((int)0xFFDCEBF8)
                    : unchecked((int)0xFF1E40AF);
            }
            else if (r > 290f && r <= 420f)
            {
                srcPx[y * srcSize + x] = unchecked((int)0xFF2882F0); // solid blue outer ring (40, 130, 240)
            }
            else
            {
                srcPx[y * srcSize + x] = 0; // transparent background
            }
        }

        using var srcBmp = SkiaBitmapCodec.CreateBitmapFromArgb(srcPx, srcSize, srcSize);
        using var psOut = PhotoshopResampler.Resize(srcBmp, dstSize, dstSize);
        using var mipOut = SkiaBitmapCodec.CreateBlankBitmap(dstSize, dstSize);
        using (var canvas = new SKCanvas(mipOut))
        using (var img = SKImage.FromBitmap(srcBmp))
        using (var paint = new SKPaint { IsAntialias = true })
        {
            canvas.DrawImage(img, new SKRect(0, 0, srcSize, srcSize), new SKRect(0, 0, dstSize, dstSize),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        }

        var psPx = SkiaBitmapCodec.ReadArgbPixels(psOut);
        var mipPx = SkiaBitmapCodec.ReadArgbPixels(mipOut);

        // 1. Interior uniform block must remain exact (80, 160, 220)
        for (var y = 172; y <= 188; y++)
        for (var x = 172; x <= 188; x++)
            Assert.Equal(unchecked((int)0xFF50A0DC), psPx[y * dstSize + x]);

        // 2. All opaque/translucent pixels must stay inside global source channel bounds & zero dark edge fringe on outer ring
        foreach (var px in psPx)
        {
            var a = (px >> 24) & 0xFF;
            if (a == 0) continue;
            var r = (px >> 16) & 0xFF;
            var g = (px >> 8) & 0xFF;
            var b = px & 0xFF;
            Assert.InRange(r, 30, 220);
            Assert.InRange(g, 64, 235);
            Assert.InRange(b, 175, 248);
        }

        // 3. Radial fiber edge transition energy (L2 squared gradient) must be substantially sharper than Linear+MipmapLinear
        double psEnergy = 0, mipEnergy = 0;
        for (var y = 60; y < 300; y++)
        for (var x = 60; x < 300; x++)
        {
            var idx = y * dstSize + x;
            double pDx = (psPx[idx + 1] & 0xFF) - (psPx[idx] & 0xFF);
            double pDy = (psPx[idx + dstSize] & 0xFF) - (psPx[idx] & 0xFF);
            double mDx = (mipPx[idx + 1] & 0xFF) - (mipPx[idx] & 0xFF);
            double mDy = (mipPx[idx + dstSize] & 0xFF) - (mipPx[idx] & 0xFF);
            psEnergy += pDx * pDx + pDy * pDy;
            mipEnergy += mDx * mDx + mDy * mDy;
        }
        Assert.True(psEnergy > mipEnergy * 1.15, $"Expected PhotoshopResampler edge energy > Linear+MipmapLinear * 1.15 ({psEnergy:F0} vs {mipEnergy:F0})");
    }

    [Fact]
    public async Task PrintPngExport_900DpiA4_ExportsFullResolutionWithoutDowngrade_AndWritesPhysDpiChunk()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_900dpi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var pxPerMm900 = 900f / 25.4f;
            var exactEyePx = (int)MathF.Round(14f * pxPerMm900); // 496px at 14mm @ 900 DPI
            var eyePng = Path.Combine(tmpDir, "eye_496.png");
            using (var src = SkiaBitmapCodec.CreateUnpremulBitmap(exactEyePx, exactEyePx))
            using (var c = new SKCanvas(src))
            {
                c.Clear(new SKColor(64, 148, 224, 255));
                SkiaBitmapCodec.SaveBitmapAsPng(src, eyePng, 900);
            }
            Assert.Equal(900, PngMetadataHelper.TryReadPhysDpi(File.ReadAllBytes(eyePng)));

            var asset = new EyeAsset(
                Id: "e900",
                Name: "超清瞳",
                Code: "#01",
                LocalBitmapPath: eyePng,
                OriginalWidthPx: exactEyePx,
                OriginalHeightPx: exactEyePx,
                NominalDiameterMm: 14f,
                TargetWidthMm: 14f,
                TargetHeightMm: 14f);
            var cfg = new LayoutConfig(
                Dpi: 900,
                UnitMode: LayoutUnitMode.SINGLE,
                FillStrategy: FillStrategy.AUTO_FILL_SINGLE,
                Guides: new PrintGuidesConfig(
                    CutCircleEnabled: false,
                    IrisGuideEnabled: false,
                    LabelEnabled: false,
                    ColorCalibrationBarEnabled: false));
            var plan = new DefaultPrintLayoutEngine().GeneratePlan([asset], cfg);
            var exporter = new SheetExporter();
            var outPng = Path.Combine(tmpDir, "a4_900dpi.png");

            await exporter.ExportPrintPngAsync(plan.EffectivePages[0], new Dictionary<string, EyeAsset> { [asset.Id] = asset }, cfg, outPng);

            var outBytes = File.ReadAllBytes(outPng);
            Assert.Equal(900, PngMetadataHelper.TryReadPhysDpi(outBytes));
            using var codec = SKCodec.Create(outPng);
            Assert.NotNull(codec);
            Assert.Equal((int)MathF.Round(210f * pxPerMm900), codec!.Info.Width);
            Assert.Equal((int)MathF.Round(297f * pxPerMm900), codec.Info.Height);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task ColorVariantRoiCrops_RenderAtExactNativeDocumentResolution()
    {
        var psdBytes = BuildTwoVariantEyesPsd();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"lumi_var_roi_{Guid.NewGuid():N}.psd");
        File.WriteAllBytes(tmpFile, psdBytes);
        try
        {
            var svc = new PsdSkiaService();
            var doc = await svc.ParseMetadataAsync(tmpFile);
            var analysis = await svc.AnalyzeColorVariantsAsync(tmpFile, doc);
            var green = analysis.Variants.First(v => v.Name.Contains("绿"));
            var allIds = analysis.Variants.Select(v => v.LayerId).ToHashSet();

            using var fullGreen = await svc.RenderColorVariantPreviewAsync(tmpFile, doc, green.LayerId, allIds, includeBackground: false);
            var crops = await svc.RenderColorVariantCropsAsync(
                tmpFile, doc, green.LayerId, allIds, [(40, 20, 120, 120), (220, 20, 120, 120)], includeBackground: false);
            try
            {
                Assert.Equal(2, crops.Count);
                Assert.Equal(120, crops[0].Width);
                Assert.Equal(120, crops[0].Height);
                Assert.Equal(120, crops[1].Width);
                Assert.Equal(120, crops[1].Height);

                using var exp0 = SkiaBitmapCodec.CropBitmap(fullGreen, 40, 20, 120, 120);
                using var exp1 = SkiaBitmapCodec.CropBitmap(fullGreen, 220, 20, 120, 120);
                Assert.Equal(SkiaBitmapCodec.ReadArgbPixels(exp0), SkiaBitmapCodec.ReadArgbPixels(crops[0]));
                Assert.Equal(SkiaBitmapCodec.ReadArgbPixels(exp1), SkiaBitmapCodec.ReadArgbPixels(crops[1]));
            }
            finally
            {
                foreach (var c in crops) c.Dispose();
            }
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public void PsdCmykSeparator_SyntheticMft1AndMft2Icc_PreservesVibrantPurpleAndEmbeds0x040FInExportedPsd()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_cmyk_icc_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            foreach (var is16BitB2a in new[] { false, true })
            {
                var icc = BuildTestCmykIccWithB2A(
                    profileName: is16BitB2a ? "Test Coated CMYK MFT2" : "Test Coated CMYK MFT1",
                    b2aIsMft2: is16BitB2a,
                    oddByteLength: !is16BitB2a);
                var sep = PsdCmykSeparator.TryFromIccProfile(icc);
                Assert.NotNull(sep);
                Assert.Contains("Test Coated CMYK", sep!.ProfileName);

                // Vibrant purple should map to high C+M with near-zero Y and K
                sep.ConvertSrgbToPsdCmykBytes(158, 109, 171, out var pc, out var pm, out var py, out var pk);
                var cInk = 255 - pc;
                var mInk = 255 - pm;
                var yInk = 255 - py;
                var kInk = 255 - pk;
                Assert.True(cInk >= 60, $"Purple C ink should be substantial, got {cInk}");
                Assert.True(mInk >= 100, $"Purple M ink should be strong, got {mInk}");
                Assert.True(yInk <= 35, $"Purple Y ink should stay clean (<= 35), got {yInk}");
                Assert.True(kInk <= 20, $"Purple K ink should stay near zero (<= 20), got {kInk}");

                // White must stay exact 0% ink
                sep.ConvertSrgbToPsdCmykBytes(255, 255, 255, out var wc, out var wm, out var wy, out var wk);
                Assert.Equal((255, 255, 255, 255), (wc, wm, wy, wk));

                // Write CMYK PSD and verify 0x040F ICC profile round-trips byte-for-byte
                using var bmp = SkiaBitmapCodec.CreateUnpremulBitmap(16, 16);
                using (var canvas = new SKCanvas(bmp))
                    canvas.Clear(new SKColor(158, 109, 171, 255));
                var psdPath = Path.Combine(tmpDir, $"out_{(is16BitB2a ? "mft2" : "mft1")}.psd");
                PsdDocumentWriter.WriteSingleLayerPsd(bmp, psdPath, 300.0, "紫瞳测试", OutputColorMode.CMYK, sep);

                var parser = new PsdBinaryParser();
                var doc = parser.ParseMetadata(psdPath);
                Assert.Equal(PsdColorMode.Cmyk, doc.Header.ColorMode);
                Assert.Equal(icc, doc.EffectiveIccProfileBytes);
                Assert.Equal(sep.ProfileName, doc.ColorConverter.ProfileName);

                var quickExtracted = PsdCmykSeparator.TryExtractCmykIccFromPsd(psdPath);
                Assert.NotNull(quickExtracted);
                Assert.Equal(icc, quickExtracted);
            }
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void PsdDocumentWriter_FallbackZeroIccSeparation_KeepsPurpleCleanWithoutGrayBlackPollution()
    {
        // Mid purple & light lavender must not receive heavy K or Y ink even when no ICC profile exists
        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(158, 109, 171, out var pc, out var pm, out var py, out var pk);
        Assert.True(255 - pc >= 80, $"Fallback mid-purple C ink should be >= 80, got {255 - pc}");
        Assert.True(255 - pm >= 120, $"Fallback mid-purple M ink should be >= 120, got {255 - pm}");
        Assert.True(255 - py <= 45, $"Fallback mid-purple Y ink must stay low (<= 45), got {255 - py}");
        Assert.True(255 - pk <= 10, $"Fallback mid-purple K ink must stay near zero (<= 10), got {255 - pk}");

        PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(198, 166, 205, out var lc, out var lm, out var ly, out var lk);
        Assert.True(255 - ly <= 25, $"Fallback lavender Y ink must stay low (<= 25), got {255 - ly}");
        Assert.Equal(255, lk); // 0% K ink on lavender
    }

    [Fact]
    public async Task SheetExporter_CmykPsdExport_AutoExtractsSourcePsdIccAndPropagatesThroughEyeLibrary()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_cmyk_prop_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var customIcc = BuildTestCmykIccWithB2A("LumiIris Custom Coated CMYK", b2aIsMft2: false);
            var customSep = PsdCmykSeparator.TryFromIccProfile(customIcc)!;

            // Create a real CMYK source PSD embedding customIcc
            var srcPsdPath = Path.Combine(tmpDir, "source_cmyk.psd");
            var eyePngPath = Path.Combine(tmpDir, "eye_purple.png");
            using (var eyeBmp = SkiaBitmapCodec.CreateUnpremulBitmap(120, 120))
            {
                using (var c = new SKCanvas(eyeBmp))
                {
                    c.Clear(SKColors.Transparent);
                    using var p = new SKPaint { IsAntialias = true, Color = new SKColor(158, 109, 171, 255) };
                    c.DrawCircle(60, 60, 52, p);
                }
                SkiaBitmapCodec.SaveBitmapAsPng(eyeBmp, eyePngPath, dpi: 300);
                PsdDocumentWriter.WriteSingleLayerPsd(eyeBmp, srcPsdPath, 300.0, "原版CMYK", OutputColorMode.CMYK, customSep);
            }

            // Case A: Legacy project asset with PsdSourcePath only (SourceIccProfilePath = null)
            var legacyAsset = EyeMetrics.ApplyOriginalPhysicalSize(
                new EyeAsset("leg1", "老工程紫瞳", "#01", EyeSourceType.PSD_COMPOSITE,
                    LocalBitmapPath: eyePngPath, PsdSourcePath: srcPsdPath,
                    OriginalWidthPx: 120, OriginalHeightPx: 120, DesiredCount: 1),
                300, 300);
            var cfg = new LayoutConfig(
                PaperPresetId: "custom", PaperWidthMm: 40f, PaperHeightMm: 30f, Dpi: 300,
                BackgroundColorArgb: 0, ColorMode: OutputColorMode.CMYK,
                FillStrategy: FillStrategy.MIXED_BATCH, UnitMode: LayoutUnitMode.SINGLE,
                Guides: new PrintGuidesConfig(CutCircleEnabled: false, LabelEnabled: false, ColorCalibrationBarEnabled: false));
            var engine = new DefaultPrintLayoutEngine();
            var exporter = new SheetExporter();
            var parser = new PsdBinaryParser();

            var planA = engine.GeneratePlan([legacyAsset], cfg);
            var outPsdA = Path.Combine(tmpDir, "export_legacy.psd");
            await exporter.ExportPrintPsdAsync(planA.EffectivePages[0], new Dictionary<string, EyeAsset> { [legacyAsset.Id] = legacyAsset }, cfg, outPsdA);
            var docA = parser.ParseMetadata(outPsdA);
            Assert.Equal(PsdColorMode.Cmyk, docA.Header.ColorMode);
            Assert.Equal(customIcc, docA.EffectiveIccProfileBytes);
            Assert.Equal("LumiIris Custom Coated CMYK", docA.ColorConverter.ProfileName);

            // Case B: Save into EyeLibrary -> delete original source PSD -> re-import -> export must STILL embed customIcc!
            var libRepo = new EyeLibraryRepository(Path.Combine(tmpDir, "library"));
            var projRepo = new ProjectRepository(Path.Combine(tmpDir, "projects"));
            var savedEntries = libRepo.SaveAssets([legacyAsset], "紫瞳组");
            var libEntry = Assert.Single(savedEntries);
            Assert.False(string.IsNullOrWhiteSpace(libEntry.SourceIccProfilePath));
            Assert.True(File.Exists(libEntry.SourceIccProfilePath));

            File.Delete(srcPsdPath);
            var reimported = libRepo.CreateWorkspaceAssetFromEntry(libEntry, projRepo, "proj_test", "grp_1", "紫瞳组", 1);
            Assert.NotNull(reimported);
            Assert.Equal(libEntry.SourceIccProfilePath, reimported!.SourceIccProfilePath);

            var planB = engine.GeneratePlan([reimported], cfg);
            var outPsdB = Path.Combine(tmpDir, "export_from_library.psd");
            await exporter.ExportPrintPsdAsync(planB.EffectivePages[0], new Dictionary<string, EyeAsset> { [reimported.Id] = reimported }, cfg, outPsdB);
            var docB = parser.ParseMetadata(outPsdB);
            Assert.Equal(customIcc, docB.EffectiveIccProfileBytes);
            Assert.Equal("LumiIris Custom Coated CMYK", docB.ColorConverter.ProfileName);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void PsdCmykSeparator_SystemCmykIcc_RoundTripsPurplesAndDarkPupilWithLowColorShift()
    {
        var sep = PsdCmykSeparator.TryLoadDefaultSystemCmyk();
        if (sep == null) return; // Gracefully skip on headless OS with zero installed CMYK ICC profiles

        var conv = PsdColorConverter.FromIccProfile(PsdColorMode.Cmyk, sep.IccProfileBytes);
        (byte R, byte G, byte B)[] samples =
        [
            (158, 109, 171), // 纯紫
            (198, 166, 205), // 浅紫
            (110, 64, 133),  // 深紫
            (215, 142, 186), // 粉紫
            (84, 174, 226),  // 天蓝
            (20, 22, 28)     // 暗瞳孔
        ];

        foreach (var (r, g, b) in samples)
        {
            sep.ConvertSrgbToPsdCmykBytes(r, g, b, out var pc, out var pm, out var py, out var pk);
            var back = conv.ConvertPsdCmykBytesToSrgbInt(pc, pm, py, pk);
            var br = (back >> 16) & 0xFF;
            var bg = (back >> 8) & 0xFF;
            var bb = back & 0xFF;
            var maxDiff = Math.Max(Math.Abs(r - br), Math.Max(Math.Abs(g - bg), Math.Abs(b - bb)));
            Assert.True(maxDiff <= 18,
                $"[{sep.ProfileName}] sRGB({r},{g},{b}) -> CMYK({255 - pc},{255 - pm},{255 - py},{255 - pk}) -> RGB({br},{bg},{bb}) exceeded channel drift 18 (got {maxDiff})");
        }
    }

    // ── Synthetic PSD / ICC Test Builders ────────────────────────────────────────

    private static byte[] BuildTestCmykIccWithB2A(string profileName, bool b2aIsMft2, bool oddByteLength = false)
    {
        // Build A2B1 (mft1 4->3 grid=2) + B2A1 (mft1 or mft2 3->4 grid=5) + desc
        using var descMs = new MemoryStream();
        descMs.Write(Encoding.ASCII.GetBytes("desc"));
        WriteBe32(descMs, 0);
        var nameAscii = Encoding.ASCII.GetBytes(profileName + "\0");
        WriteBe32(descMs, nameAscii.Length);
        descMs.Write(nameAscii);
        descMs.Write(new byte[12]); // minimal trailing fields
        var descTag = descMs.ToArray();

        using var a2bMs = new MemoryStream();
        a2bMs.Write(Encoding.ASCII.GetBytes("mft1"));
        WriteBe32(a2bMs, 0);
        WriteByte(a2bMs, 4); WriteByte(a2bMs, 3); WriteByte(a2bMs, 2); WriteByte(a2bMs, 0);
        int[] idMat = [0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x10000];
        foreach (var v in idMat) WriteBe32(a2bMs, v);
        for (var ch = 0; ch < 4; ch++)
        for (var i = 0; i <= 255; i++) WriteByte(a2bMs, i);
        for (var c = 0; c <= 1; c++)
        for (var m = 0; m <= 1; m++)
        for (var y = 0; y <= 1; y++)
        for (var k = 0; k <= 1; k++)
        {
            var lStar = (int)(Math.Clamp(1f - 0.12f * c - 0.42f * m - 0.05f * y - 0.85f * k, 0.05f, 1f) * 255f);
            var aStar = Math.Clamp(128 - 55 * c + 65 * m, 0, 255);
            var bStar = Math.Clamp(128 - 45 * c + 70 * y, 0, 255);
            WriteByte(a2bMs, lStar); WriteByte(a2bMs, aStar); WriteByte(a2bMs, bStar);
        }
        for (var ch = 0; ch < 3; ch++)
        for (var i = 0; i <= 255; i++) WriteByte(a2bMs, i);
        var a2bTag = a2bMs.ToArray();

        using var b2aMs = new MemoryStream();
        const int grid = 17;
        b2aMs.Write(Encoding.ASCII.GetBytes(b2aIsMft2 ? "mft2" : "mft1"));
        WriteBe32(b2aMs, 0);
        WriteByte(b2aMs, 3); WriteByte(b2aMs, 4); WriteByte(b2aMs, grid); WriteByte(b2aMs, 0);
        foreach (var v in idMat) WriteBe32(b2aMs, v);
        if (b2aIsMft2)
        {
            WriteBe16(b2aMs, 2); // inEntries
            WriteBe16(b2aMs, 2); // outEntries
            for (var ch = 0; ch < 3; ch++) { WriteBe16(b2aMs, 0); WriteBe16(b2aMs, 0xFFFF); }
        }
        else
        {
            for (var ch = 0; ch < 3; ch++)
            for (var i = 0; i <= 255; i++) WriteByte(b2aMs, i);
        }

        // Populate 5x5x5 Lab -> CMYK CLUT using realistic clean purple separation (high C+M, zero Y/K for Lab a>0, b<0)
        for (var iL = 0; iL < grid; iL++)
        for (var iA = 0; iA < grid; iA++)
        for (var iB = 0; iB < grid; iB++)
        {
            var lFrac = iL / (float)(grid - 1);
            var aFrac = iA / (float)(grid - 1);
            var bFrac = iB / (float)(grid - 1);
            var lStar = b2aIsMft2 ? (lFrac * 65535f / 65280f) * 100f : lFrac * 100f;
            var aStar = b2aIsMft2 ? (aFrac * 65535f / 256f) - 128f : aFrac * 255f - 128f;
            var bStar = b2aIsMft2 ? (bFrac * 65535f / 256f) - 128f : bFrac * 255f - 128f;
            var rgb = PsdColorConverter.CieLabD50ToSrgbInt(lStar, aStar, bStar);
            PsdDocumentWriter.ConvertSrgbToPsdCmykBytes(
                (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF),
                out var pc, out var pm, out var py, out var pk);
            int cInk = 255 - pc, mInk = 255 - pm, yInk = 255 - py, kInk = 255 - pk;
            if (b2aIsMft2)
            {
                WriteBe16(b2aMs, cInk * 257);
                WriteBe16(b2aMs, mInk * 257);
                WriteBe16(b2aMs, yInk * 257);
                WriteBe16(b2aMs, kInk * 257);
            }
            else
            {
                WriteByte(b2aMs, cInk); WriteByte(b2aMs, mInk); WriteByte(b2aMs, yInk); WriteByte(b2aMs, kInk);
            }
        }

        if (b2aIsMft2)
        {
            for (var ch = 0; ch < 4; ch++) { WriteBe16(b2aMs, 0); WriteBe16(b2aMs, 0xFFFF); }
        }
        else
        {
            for (var ch = 0; ch < 4; ch++)
            for (var i = 0; i <= 255; i++) WriteByte(b2aMs, i);
        }
        var b2aTag = b2aMs.ToArray();

        (string Sig, byte[] Data)[] entries = [("desc", descTag), ("A2B1", a2bTag), ("B2A1", b2aTag)];
        const int headerSize = 128;
        var tableSize = 4 + entries.Length * 12;
        var pos = headerSize + tableSize;
        var offsets = new int[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            offsets[i] = pos;
            pos += (entries[i].Data.Length + 3) & -4;
        }

        var totalLen = oddByteLength && (pos & 1) == 0 ? pos + 1 : pos;
        var full = new byte[totalLen];
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(0, 4), full.Length);
        full[8] = 2; full[9] = 0x10;
        Encoding.ASCII.GetBytes("CMYK", full.AsSpan(16, 4));
        Encoding.ASCII.GetBytes("Lab ", full.AsSpan(20, 4));
        Encoding.ASCII.GetBytes("acsp", full.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(128, 4), entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var tOff = 132 + i * 12;
            Encoding.ASCII.GetBytes(entries[i].Sig, full.AsSpan(tOff, 4));
            BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(tOff + 4, 4), offsets[i]);
            BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(tOff + 8, 4), entries[i].Data.Length);
            Buffer.BlockCopy(entries[i].Data, 0, full, offsets[i], entries[i].Data.Length);
        }
        return full;
    }

    private static byte[] BuildTestDisplayP3IccProfile()
    {
        string[] tagSigs = ["rXYZ", "gXYZ", "bXYZ", "rTRC", "gTRC", "bTRC"];
        const int headerSize = 128;
        var tagTableSize = 4 + tagSigs.Length * 12;
        var dataStart = headerSize + tagTableSize;

        using var payload = new MemoryStream();
        void WriteXyz(double x, double y, double z)
        {
            payload.Write(Encoding.ASCII.GetBytes("XYZ "));
            WriteBe32(payload, 0);
            WriteBe32(payload, (int)(x * 65536.0));
            WriteBe32(payload, (int)(y * 65536.0));
            WriteBe32(payload, (int)(z * 65536.0));
        }
        void WriteParaSrgb()
        {
            payload.Write(Encoding.ASCII.GetBytes("para"));
            WriteBe32(payload, 0);
            WriteBe16(payload, 3);
            WriteBe16(payload, 0);
            WriteBe32(payload, (int)(2.4 * 65536.0));
            WriteBe32(payload, (int)((1.0 / 1.055) * 65536.0));
            WriteBe32(payload, (int)((0.055 / 1.055) * 65536.0));
            WriteBe32(payload, (int)((1.0 / 12.92) * 65536.0));
            WriteBe32(payload, (int)(0.04045 * 65536.0));
        }

        var offsets = new int[6];
        var sizes = new int[6];
        offsets[0] = dataStart + (int)payload.Length; WriteXyz(0.51512, 0.24120, -0.00105); sizes[0] = 20;
        offsets[1] = dataStart + (int)payload.Length; WriteXyz(0.29198, 0.69225, 0.04189); sizes[1] = 20;
        offsets[2] = dataStart + (int)payload.Length; WriteXyz(0.15710, 0.06657, 0.78407); sizes[2] = 20;
        offsets[3] = dataStart + (int)payload.Length; WriteParaSrgb(); sizes[3] = 32;
        offsets[4] = dataStart + (int)payload.Length; WriteParaSrgb(); sizes[4] = 32;
        offsets[5] = dataStart + (int)payload.Length; WriteParaSrgb(); sizes[5] = 32;

        var body = payload.ToArray();
        var full = new byte[dataStart + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(0, 4), full.Length);
        full[8] = 2; full[9] = 0x10;
        Encoding.ASCII.GetBytes("RGB ", full.AsSpan(16, 4));
        Encoding.ASCII.GetBytes("XYZ ", full.AsSpan(20, 4));
        Encoding.ASCII.GetBytes("acsp", full.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(128, 4), tagSigs.Length);
        for (var i = 0; i < tagSigs.Length; i++)
        {
            var tOff = 132 + i * 12;
            Encoding.ASCII.GetBytes(tagSigs[i], full.AsSpan(tOff, 4));
            BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(tOff + 4, 4), offsets[i]);
            BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(tOff + 8, 4), sizes[i]);
        }
        Buffer.BlockCopy(body, 0, full, dataStart, body.Length);
        return full;
    }

    private static byte[] BuildTestCmykMft1IccProfile()
    {
        using var body = new MemoryStream();
        body.Write(Encoding.ASCII.GetBytes("mft1"));
        WriteBe32(body, 0);
        WriteByte(body, 4);
        WriteByte(body, 3);
        WriteByte(body, 2);
        WriteByte(body, 0);
        int[] mat = [0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x10000];
        foreach (var v in mat) WriteBe32(body, v);
        for (var ch = 0; ch < 4; ch++)
        for (var i = 0; i <= 255; i++) WriteByte(body, i);
        for (var c = 0; c <= 1; c++)
        for (var m = 0; m <= 1; m++)
        for (var y = 0; y <= 1; y++)
        for (var k = 0; k <= 1; k++)
        {
            var lStar = (int)(Math.Clamp(1f - 0.1f * c - 0.4f * m - 0.05f * y - 0.85f * k, 0f, 1f) * 255f);
            var aStar = Math.Clamp(128 - 55 * c + 65 * m, 0, 255);
            var bStar = Math.Clamp(128 - 45 * c + 70 * y, 0, 255);
            WriteByte(body, lStar); WriteByte(body, aStar); WriteByte(body, bStar);
        }
        for (var ch = 0; ch < 3; ch++)
        for (var i = 0; i <= 255; i++) WriteByte(body, i);

        var tagBytes = body.ToArray();
        const int offset = 128 + 4 + 12;
        var full = new byte[offset + tagBytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(0, 4), full.Length);
        full[8] = 2; full[9] = 0x10;
        Encoding.ASCII.GetBytes("CMYK", full.AsSpan(16, 4));
        Encoding.ASCII.GetBytes("Lab ", full.AsSpan(20, 4));
        Encoding.ASCII.GetBytes("acsp", full.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(128, 4), 1);
        Encoding.ASCII.GetBytes("A2B0", full.AsSpan(132, 4));
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(136, 4), offset);
        BinaryPrimitives.WriteInt32BigEndian(full.AsSpan(140, 4), tagBytes.Length);
        Buffer.BlockCopy(tagBytes, 0, full, offset, tagBytes.Length);
        return full;
    }

    private static byte[] BuildMinimalSection5Psd(
        int width, int height, int channels, int rawLayerCount, int r, int g, int b, int a)
    {
        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS"));
        WriteBe16(d, 1);
        d.Write(new byte[6]);
        WriteBe16(d, channels);
        WriteBe32(d, height);
        WriteBe32(d, width);
        WriteBe16(d, 8);
        WriteBe16(d, 3);
        WriteBe32(d, 0);
        WriteBe32(d, 0);

        using var lInfo = new MemoryStream();
        WriteBe16(lInfo, rawLayerCount);
        WriteBe32(lInfo, 0); WriteBe32(lInfo, 0); WriteBe32(lInfo, 0); WriteBe32(lInfo, 0);
        WriteBe16(lInfo, 4);
        foreach (var chId in new[] { -1, 0, 1, 2 })
        {
            WriteBe16(lInfo, chId);
            WriteBe32(lInfo, 2);
        }
        lInfo.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
        WriteByte(lInfo, 255); WriteByte(lInfo, 0); WriteByte(lInfo, 0); WriteByte(lInfo, 0);
        WriteBe32(lInfo, 8); WriteBe32(lInfo, 0); WriteBe32(lInfo, 0);
        for (var ch = 0; ch < 4; ch++) WriteBe16(lInfo, 0);
        var liBytes = lInfo.ToArray();

        using var sec4 = new MemoryStream();
        WriteBe32(sec4, liBytes.Length);
        sec4.Write(liBytes);
        var sec4Bytes = sec4.ToArray();
        WriteBe32(d, sec4Bytes.Length);
        d.Write(sec4Bytes);

        WriteBe16(d, 0);
        var px = width * height;
        for (var i = 0; i < px; i++) WriteByte(d, r);
        for (var i = 0; i < px; i++) WriteByte(d, g);
        for (var i = 0; i < px; i++) WriteByte(d, b);
        if (channels >= 4)
            for (var i = 0; i < px; i++) WriteByte(d, a);
        return d.ToArray();
    }

    private static byte[] Build16BitZipPredictedPsd(int width, int height, int[] grayU16)
    {
        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 1); WriteBe32(d, height); WriteBe32(d, width); WriteBe16(d, 16); WriteBe16(d, 1);
        WriteBe32(d, 0); WriteBe32(d, 0); WriteBe32(d, 0);

        var row = new byte[width * 2];
        var prev = 0;
        for (var x = 0; x < width; x++)
        {
            var delta = (grayU16[x] - prev) & 0xFFFF;
            row[x * 2] = (byte)(delta >> 8);
            row[x * 2 + 1] = (byte)delta;
            prev = grayU16[x];
        }
        WriteBe16(d, 3);
        d.Write(ZlibCompressBytes(row));
        return d.ToArray();
    }

    private static byte[] Build32BitZipPredictedPsd(int width, int height, float[] grayFloats)
    {
        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 1); WriteBe32(d, height); WriteBe32(d, width); WriteBe16(d, 32); WriteBe16(d, 1);
        WriteBe32(d, 0); WriteBe32(d, 0); WriteBe32(d, 0);

        var shuffled = new byte[width * 4];
        for (var x = 0; x < width; x++)
        {
            var bits = BitConverter.SingleToInt32Bits(grayFloats[x]);
            shuffled[x] = (byte)((uint)bits >> 24);
            shuffled[width + x] = (byte)((uint)bits >> 16);
            shuffled[width * 2 + x] = (byte)((uint)bits >> 8);
            shuffled[width * 3 + x] = (byte)bits;
        }
        for (var i = shuffled.Length - 1; i >= 1; i--)
            shuffled[i] = (byte)((shuffled[i] - shuffled[i - 1]) & 0xFF);
        WriteBe16(d, 3);
        d.Write(ZlibCompressBytes(shuffled));
        return d.ToArray();
    }

    private static byte[] Build16BitLr16LayerPsd(int w, int h, int r16, int g16, int b16)
    {
        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 4); WriteBe32(d, h); WriteBe32(d, w); WriteBe16(d, 16); WriteBe16(d, 3);
        WriteBe32(d, 0); WriteBe32(d, 0);

        byte[] Ch16(int val)
        {
            var b = new byte[2 + w * h * 2];
            for (var i = 0; i < w * h; i++)
            {
                b[2 + i * 2] = (byte)(val >> 8);
                b[2 + i * 2 + 1] = (byte)val;
            }
            return b;
        }
        var chs = new[] { (-1, Ch16(65535)), (0, Ch16(r16)), (1, Ch16(g16)), (2, Ch16(b16)) };
        using var lr16 = new MemoryStream();
        WriteBe16(lr16, -1);
        WriteBe32(lr16, 0); WriteBe32(lr16, 0); WriteBe32(lr16, h); WriteBe32(lr16, w);
        WriteBe16(lr16, chs.Length);
        foreach (var (cid, buf) in chs) { WriteBe16(lr16, cid); WriteBe32(lr16, buf.Length); }
        lr16.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
        WriteByte(lr16, 255); WriteByte(lr16, 0); WriteByte(lr16, 0); WriteByte(lr16, 0);
        WriteBe32(lr16, 12); WriteBe32(lr16, 0); WriteBe32(lr16, 0); WriteByte(lr16, 1); lr16.Write(Encoding.ASCII.GetBytes("L")); WriteBe16(lr16, 0);
        foreach (var (_, buf) in chs) lr16.Write(buf);
        var lr16Bytes = lr16.ToArray();

        using var sec4 = new MemoryStream();
        WriteBe32(sec4, 0); // layerInfoLen = 0 (layers live in Lr16!)
        WriteBe32(sec4, 0); // globalMaskLen = 0
        sec4.Write(Encoding.ASCII.GetBytes("8BIMLr16"));
        WriteBe32(sec4, lr16Bytes.Length);
        sec4.Write(lr16Bytes);
        if (lr16Bytes.Length % 2 != 0) WriteByte(sec4, 0);
        var sec4Bytes = sec4.ToArray();

        WriteBe32(d, sec4Bytes.Length);
        d.Write(sec4Bytes);
        WriteBe16(d, 0);
        return d.ToArray();
    }

    private static byte[] BuildLayeredTestPsd(string groupBlendKey)
    {
        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 4); WriteBe32(d, 4); WriteBe32(d, 4); WriteBe16(d, 8); WriteBe16(d, 3);
        WriteBe32(d, 0); WriteBe32(d, 0);

        byte[] MakeChannelRaw(int w, int h, int val)
        {
            var b = new byte[2 + w * h];
            Array.Fill(b, (byte)val, 2, w * h);
            return b;
        }
        (int Id, byte[] Buf)[] rec0Ch = [(-1, MakeChannelRaw(2, 2, 255)), (0, MakeChannelRaw(2, 2, 255)), (1, MakeChannelRaw(2, 2, 0)), (2, MakeChannelRaw(2, 2, 0))];
        (int Id, byte[] Buf)[] rec1Ch = [(-1, MakeChannelRaw(4, 4, 255)), (0, MakeChannelRaw(4, 4, 0)), (1, MakeChannelRaw(4, 4, 255)), (2, MakeChannelRaw(4, 4, 0))];
        (int Id, byte[] Buf)[] recEmpty = [(-1, [0, 0]), (0, [0, 0]), (1, [0, 0]), (2, [0, 0])];

        using var li = new MemoryStream();
        WriteBe16(li, -5);

        void WriteRec(int top, int left, int bottom, int right, (int Id, byte[] Buf)[] channels, int clipping, int? lsctType, string? lsctBlend, bool nvrt)
        {
            WriteBe32(li, top); WriteBe32(li, left); WriteBe32(li, bottom); WriteBe32(li, right);
            WriteBe16(li, channels.Length);
            foreach (var (id, buf) in channels) { WriteBe16(li, id); WriteBe32(li, buf.Length); }
            li.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
            WriteByte(li, 255); WriteByte(li, clipping); WriteByte(li, 0); WriteByte(li, 0);
            using var e = new MemoryStream();
            WriteBe32(e, 0); WriteBe32(e, 0);
            WriteByte(e, 1); e.Write(Encoding.ASCII.GetBytes("a")); WriteBe16(e, 0);
            if (lsctType != null)
            {
                e.Write(Encoding.ASCII.GetBytes("8BIMlsct"));
                if (lsctBlend != null)
                {
                    WriteBe32(e, 12); WriteBe32(e, lsctType.Value);
                    e.Write(Encoding.ASCII.GetBytes("8BIM")); e.Write(Encoding.ASCII.GetBytes(lsctBlend));
                }
                else
                {
                    WriteBe32(e, 4); WriteBe32(e, lsctType.Value);
                }
            }
            if (nvrt)
            {
                e.Write(Encoding.ASCII.GetBytes("8BIMnvrt")); WriteBe32(e, 0);
            }
            var eb = e.ToArray();
            WriteBe32(li, eb.Length); li.Write(eb);
        }

        WriteRec(1, 1, 3, 3, rec0Ch, 0, null, null, false);
        WriteRec(0, 0, 4, 4, rec1Ch, 1, null, null, false);
        WriteRec(0, 0, 0, 0, recEmpty, 0, 3, null, false);
        WriteRec(0, 0, 0, 0, recEmpty, 0, null, null, true);
        WriteRec(0, 0, 0, 0, recEmpty, 0, 1, groupBlendKey, false);

        foreach (var chSet in new[] { rec0Ch, rec1Ch, recEmpty, recEmpty, recEmpty })
            foreach (var (_, buf) in chSet) li.Write(buf);

        var lib = li.ToArray();
        WriteBe32(d, 4 + lib.Length);
        WriteBe32(d, lib.Length);
        d.Write(lib);
        WriteBe16(d, 0);
        d.Write(new byte[4 * 4 * 4]);
        return d.ToArray();
    }

    private static byte[] BuildMaskAndLfx2TestPsd()
    {
        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 4); WriteBe32(d, 2); WriteBe32(d, 2); WriteBe16(d, 8); WriteBe16(d, 3);
        WriteBe32(d, 0); WriteBe32(d, 0);

        byte[] ChRaw(int[] vals)
        {
            var b = new byte[2 + vals.Length];
            for (var i = 0; i < vals.Length; i++) b[2 + i] = (byte)vals[i];
            return b;
        }
        (int Id, byte[] Buf)[] chs =
        [
            (-2, ChRaw([0, 255, 0, 255])),
            (-1, ChRaw([255, 255, 255, 255])),
            (0, ChRaw([255, 255, 255, 255])),
            (1, ChRaw([0, 0, 0, 0])),
            (2, ChRaw([0, 0, 0, 0]))
        ];

        using var li = new MemoryStream();
        WriteBe16(li, -1);
        WriteBe32(li, 0); WriteBe32(li, 0); WriteBe32(li, 2); WriteBe32(li, 2);
        WriteBe16(li, chs.Length);
        foreach (var (id, buf) in chs) { WriteBe16(li, id); WriteBe32(li, buf.Length); }
        li.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
        WriteByte(li, 255); WriteByte(li, 0); WriteByte(li, 0); WriteByte(li, 0);

        using var e = new MemoryStream();
        WriteBe32(e, 20);
        WriteBe32(e, 0); WriteBe32(e, 0); WriteBe32(e, 2); WriteBe32(e, 2);
        WriteByte(e, 0); WriteByte(e, 0); WriteBe16(e, 0);
        WriteBe32(e, 0);
        WriteByte(e, 1); e.Write(Encoding.ASCII.GetBytes("m")); WriteBe16(e, 0);
        e.Write(Encoding.ASCII.GetBytes("8BIMiOpa")); WriteBe32(e, 4); WriteByte(e, 0); WriteByte(e, 0); WriteBe16(e, 0);
        var lfx = BuildSoFiBlueLfx2Blob();
        e.Write(Encoding.ASCII.GetBytes("8BIMlfx2")); WriteBe32(e, lfx.Length); e.Write(lfx);
        if (lfx.Length % 2 != 0) WriteByte(e, 0);

        var eb = e.ToArray();
        WriteBe32(li, eb.Length); li.Write(eb);
        foreach (var (_, buf) in chs) li.Write(buf);

        var lib = li.ToArray();
        WriteBe32(d, 4 + lib.Length);
        WriteBe32(d, lib.Length);
        d.Write(lib);
        WriteBe16(d, 0);
        d.Write(new byte[2 * 2 * 4]);
        return d.ToArray();
    }

    private static byte[] BuildSoFiBlueLfx2Blob()
    {
        using var d = new MemoryStream();
        void WriteUni(string s)
        {
            WriteBe32(d, s.Length);
            d.Write(Encoding.BigEndianUnicode.GetBytes(s));
        }
        void WriteKey(string k)
        {
            WriteBe32(d, k.Length == 4 ? 0 : k.Length);
            d.Write(Encoding.ASCII.GetBytes(k));
        }
        WriteBe32(d, 0);
        WriteBe32(d, 16);
        WriteUni(""); WriteKey("null"); WriteBe32(d, 2);
        WriteKey("Scl "); d.Write(Encoding.ASCII.GetBytes("UntF#Prc")); WriteDoubleBe(d, 100.0);
        WriteKey("SoFi"); d.Write(Encoding.ASCII.GetBytes("Objc"));
        WriteUni(""); WriteKey("SoFi"); WriteBe32(d, 5);
        WriteKey("enab"); d.Write(Encoding.ASCII.GetBytes("bool")); WriteByte(d, 1);
        WriteKey("present"); d.Write(Encoding.ASCII.GetBytes("bool")); WriteByte(d, 1);
        WriteKey("Md  "); d.Write(Encoding.ASCII.GetBytes("enum")); WriteKey("BlnM"); WriteKey("Nrml");
        WriteKey("Opct"); d.Write(Encoding.ASCII.GetBytes("UntF#Prc")); WriteDoubleBe(d, 100.0);
        WriteKey("Clr "); d.Write(Encoding.ASCII.GetBytes("Objc"));
        WriteUni(""); WriteKey("RGBC"); WriteBe32(d, 3);
        WriteKey("Rd  "); d.Write(Encoding.ASCII.GetBytes("doub")); WriteDoubleBe(d, 0.0);
        WriteKey("Grn "); d.Write(Encoding.ASCII.GetBytes("doub")); WriteDoubleBe(d, 0.0);
        WriteKey("Bl  "); d.Write(Encoding.ASCII.GetBytes("doub")); WriteDoubleBe(d, 255.0);
        return d.ToArray();
    }

    private static byte[] BuildLargeRlePsd4200x3200()
    {
        const int w = 4200, h = 3200;
        static byte[] EncodeSolidRowRle(int width, byte value)
        {
            using var ms = new MemoryStream(64);
            var rem = width;
            while (rem > 0)
            {
                var run = Math.Min(128, rem);
                ms.WriteByte(unchecked((byte)(-(run - 1))));
                ms.WriteByte(value);
                rem -= run;
            }
            return ms.ToArray();
        }

        static byte[] EncodeAltStripeRowRle(int width, byte vEven, byte vOdd)
        {
            using var ms = new MemoryStream(width + 64);
            var pos = 0;
            while (pos < width)
            {
                var chunk = Math.Min(128, width - pos);
                ms.WriteByte((byte)(chunk - 1));
                for (var i = 0; i < chunk; i++)
                    ms.WriteByte(((pos + i) & 1) == 0 ? vEven : vOdd);
                pos += chunk;
            }
            return ms.ToArray();
        }

        byte[] BuildChannelRle(byte solidVal, byte stripeEven, byte stripeOdd)
        {
            var rowSolid = EncodeSolidRowRle(w, solidVal);
            var rowStripe = EncodeAltStripeRowRle(w, stripeEven, stripeOdd);
            using var ch = new MemoryStream();
            WriteBe16(ch, 1); // RLE
            for (var y = 0; y < h; y++)
                WriteBe16(ch, y == 2001 ? rowStripe.Length : rowSolid.Length);
            for (var y = 0; y < h; y++)
                ch.Write(y == 2001 ? rowStripe : rowSolid);
            return ch.ToArray();
        }

        var chA = BuildChannelRle(255, 255, 255);
        var chR = BuildChannelRle(120, 240, 16);
        var chG = BuildChannelRle(120, 120, 120);
        var chB = BuildChannelRle(200, 200, 200);
        (int Id, byte[] Buf)[] chs = [(-1, chA), (0, chR), (1, chG), (2, chB)];

        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 4); WriteBe32(d, h); WriteBe32(d, w); WriteBe16(d, 8); WriteBe16(d, 3);
        WriteBe32(d, 0); WriteBe32(d, 0);

        using var li = new MemoryStream();
        WriteBe16(li, -1);
        WriteBe32(li, 0); WriteBe32(li, 0); WriteBe32(li, h); WriteBe32(li, w);
        WriteBe16(li, chs.Length);
        foreach (var (cid, buf) in chs) { WriteBe16(li, cid); WriteBe32(li, buf.Length); }
        li.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
        WriteByte(li, 255); WriteByte(li, 0); WriteByte(li, 0); WriteByte(li, 0);
        WriteBe32(li, 12); WriteBe32(li, 0); WriteBe32(li, 0);
        WriteByte(li, 1); li.Write(Encoding.ASCII.GetBytes("L")); WriteBe16(li, 0);
        foreach (var (_, buf) in chs) li.Write(buf);
        var lib = li.ToArray();
        WriteBe32(d, 4 + lib.Length + 4);
        WriteBe32(d, lib.Length);
        d.Write(lib);
        WriteBe32(d, 0); // globalLayerMaskLen = 0

        // Merged Section 5 RLE (channels in order 0,1,2,-1)
        var rowSolid80 = EncodeSolidRowRle(w, 120);
        var rowSolidC8 = EncodeSolidRowRle(w, 200);
        var rowSolidFF = EncodeSolidRowRle(w, 255);
        var rowStripeR = EncodeAltStripeRowRle(w, 240, 16);
        WriteBe16(d, 1);
        for (var c = 0; c < 4; c++)
        for (var y = 0; y < h; y++)
        {
            var len = c switch
            {
                0 => y == 2001 ? rowStripeR.Length : rowSolid80.Length,
                1 => rowSolid80.Length,
                2 => rowSolidC8.Length,
                _ => rowSolidFF.Length
            };
            WriteBe16(d, len);
        }
        for (var c = 0; c < 4; c++)
        for (var y = 0; y < h; y++)
        {
            var row = c switch
            {
                0 => y == 2001 ? rowStripeR : rowSolid80,
                1 => rowSolid80,
                2 => rowSolidC8,
                _ => rowSolidFF
            };
            d.Write(row);
        }
        return d.ToArray();
    }

    private static byte[] BuildTwoVariantEyesPsd()
    {
        const int w = 400, h = 200;
        byte[] MakeDualEyeLayer(byte r, byte g, byte b)
        {
            using var ms = new MemoryStream();
            for (var ch = 0; ch < 4; ch++)
            {
                WriteBe16(ms, 0); // raw
                byte val = ch switch { 0 => r, 1 => g, 2 => b, _ => 0 };
                for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var inL = (x - 100) * (x - 100) + (y - 80) * (y - 80) <= 50 * 50;
                    var inR = (x - 280) * (x - 280) + (y - 80) * (y - 80) <= 50 * 50;
                    var inside = inL || inR;
                    if (ch == 3) ms.WriteByte(inside ? (byte)255 : (byte)0);
                    else ms.WriteByte(inside ? val : (byte)0);
                }
            }
            return ms.ToArray();
        }

        var chSize = 2 + w * h;
        var redAll = MakeDualEyeLayer(220, 40, 60);
        var greenAll = MakeDualEyeLayer(40, 200, 90);
        var specAll = MakeDualEyeLayer(255, 255, 255);

        using var d = new MemoryStream();
        d.Write(Encoding.ASCII.GetBytes("8BPS")); WriteBe16(d, 1); d.Write(new byte[6]);
        WriteBe16(d, 4); WriteBe32(d, h); WriteBe32(d, w); WriteBe16(d, 8); WriteBe16(d, 3);
        WriteBe32(d, 0); WriteBe32(d, 0);

        using var li = new MemoryStream();
        WriteBe16(li, -3);

        void WriteRec(string name, bool visible, byte opacity)
        {
            WriteBe32(li, 0); WriteBe32(li, 0); WriteBe32(li, h); WriteBe32(li, w);
            WriteBe16(li, 4);
            WriteBe16(li, -1); WriteBe32(li, chSize);
            WriteBe16(li, 0); WriteBe32(li, chSize);
            WriteBe16(li, 1); WriteBe32(li, chSize);
            WriteBe16(li, 2); WriteBe32(li, chSize);
            li.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
            WriteByte(li, opacity);
            WriteByte(li, 0);
            WriteByte(li, visible ? 0 : 0x02);
            WriteByte(li, 0);
            using var ex = new MemoryStream();
            WriteBe32(ex, 0); WriteBe32(ex, 0);
            var asc = Encoding.ASCII.GetBytes("L");
            var pad = 4 - ((1 + asc.Length) % 4);
            if (pad == 4) pad = 0;
            WriteByte(ex, asc.Length); ex.Write(asc);
            for (var p = 0; p < pad; p++) WriteByte(ex, 0);
            var uBytes = Encoding.BigEndianUnicode.GetBytes(name);
            var luniLen = 4 + uBytes.Length;
            ex.Write(Encoding.ASCII.GetBytes("8BIMluni"));
            WriteBe32(ex, luniLen);
            WriteBe32(ex, name.Length);
            ex.Write(uBytes);
            if (luniLen % 2 != 0) WriteByte(ex, 0);
            var exb = ex.ToArray();
            WriteBe32(li, exb.Length); li.Write(exb);
        }

        // Bottom-to-top: 红瞳, 绿瞳, 高光
        WriteRec("红瞳", true, 255);
        WriteRec("绿瞳", false, 255);
        WriteRec("高光", true, 70);

        // Channel data in same record order, ordered ch 3 (-1), 0, 1, 2
        void WriteOrdered(byte[] buf)
        {
            li.Write(buf, chSize * 3, chSize); // -1
            li.Write(buf, 0, chSize);          // 0
            li.Write(buf, chSize, chSize);     // 1
            li.Write(buf, chSize * 2, chSize); // 2
        }
        WriteOrdered(redAll);
        WriteOrdered(greenAll);
        WriteOrdered(specAll);

        var lib = li.ToArray();
        WriteBe32(d, 4 + lib.Length);
        WriteBe32(d, lib.Length);
        d.Write(lib);
        WriteBe16(d, 0);
        d.Write(new byte[w * h * 4]);
        return d.ToArray();
    }

    private static byte[] ZlibCompressBytes(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    private static void WriteByte(Stream s, int v) => s.WriteByte((byte)v);
    private static void WriteBe16(Stream s, int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, (short)v); s.Write(b); }
    private static void WriteBe32(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); s.Write(b); }
    private static void WriteDoubleBe(Stream s, double v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteDoubleBigEndian(b, v); s.Write(b); }
}
