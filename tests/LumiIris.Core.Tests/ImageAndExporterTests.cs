using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Layout;
using LumiIris.Core.Models;
using SkiaSharp;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class ImageAndExporterTests
{
    [Fact]
    public async Task ColorProcessingAndExports_ProduceValidPngPdfAndShowcase()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_img_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var eyePng = Path.Combine(tmpDir, "eye.png");
            using (var src = SkiaBitmapCodec.CreateBlankBitmap(256, 256))
            using (var canvas = new SKCanvas(src))
            {
                canvas.Clear(SKColors.White);
                using var p = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF1F6FEB) };
                canvas.DrawCircle(128, 128, 100, p);
                SkiaBitmapCodec.SaveBitmapAsPng(src, eyePng);
            }

            var asset = new EyeAsset(
                Id: "e1",
                Name: "冰海瞳",
                Code: "#01",
                LocalBitmapPath: eyePng,
                NominalDiameterMm: 14f,
                TargetWidthMm: 14f,
                TargetHeightMm: 14f,
                WhiteBgRemoval: new WhiteBgRemovalConfig(Enabled: true, Threshold: 0.90f),
                CircularCrop: true,
                Overlay: new OverlayConfig("star_dual", 0.9f));

            using (var decoded = SkiaBitmapCodec.DecodeFile(eyePng))
            {
                Assert.NotNull(decoded);
                using var processed = EyeBitmapProcessor.ProcessAssetBitmap(decoded!, asset);
                var cornerAlpha = (SkiaBitmapCodec.ReadArgbPixels(processed)[0] >> 24) & 0xFF;
                Assert.Equal(0, cornerAlpha);
            }

            var cfg = new LayoutConfig(Dpi: 300, ColorMode: OutputColorMode.RGB);
            var plan = new DefaultPrintLayoutEngine().GeneratePlan([asset], cfg);
            var assetsMap = new Dictionary<string, EyeAsset> { [asset.Id] = asset };
            var exporter = new SheetExporter();

            var printPng = Path.Combine(tmpDir, "sheet.png");
            await exporter.ExportPrintPngAsync(plan.EffectivePages[0], assetsMap, cfg, printPng);
            Assert.True(new FileInfo(printPng).Length > 10_000);

            var printPdf = Path.Combine(tmpDir, "sheet.pdf");
            await exporter.ExportPrintPdfAsync(plan, assetsMap, cfg, printPdf);
            var pdfBytes = File.ReadAllBytes(printPdf);
            Assert.True(pdfBytes.Length > 5_000);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdfBytes, 0, 8));

            var showcasePlan = new DefaultShowcaseLayoutEngine().GenerateShowcase([asset], cfg);
            var showcasePng = Path.Combine(tmpDir, "showcase.png");
            await exporter.ExportShowcasePngAsync(showcasePlan, assetsMap, cfg, showcasePng);
            Assert.True(new FileInfo(showcasePng).Length > 10_000);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task PrintPngExport_FollowsCanvasBackground_TransparentDefaultWhiteAndCustom()
    {
        Assert.Equal(0, new LayoutConfig().BackgroundColorArgb);

        var tmpDir = Path.Combine(Path.GetTempPath(), $"lumi_bg_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var eyePng = Path.Combine(tmpDir, "eye.png");
            using (var src = SkiaBitmapCodec.CreateBlankBitmap(200, 200))
            using (var canvas = new SKCanvas(src))
            {
                canvas.Clear(SKColors.Transparent);
                using var p = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF2563EB) };
                canvas.DrawCircle(100, 100, 86, p);
                SkiaBitmapCodec.SaveBitmapAsPng(src, eyePng);
            }

            var asset = new EyeAsset(
                Id: "e_bg",
                Name: "晴空瞳",
                Code: "#01",
                LocalBitmapPath: eyePng,
                NominalDiameterMm: 14f,
                TargetWidthMm: 14f,
                TargetHeightMm: 14f);
            var assetsMap = new Dictionary<string, EyeAsset> { [asset.Id] = asset };
            var exporter = new SheetExporter();
            var sharedPng = Path.Combine(tmpDir, "sheet_bg.png");

            // 1. Default config => transparent paper background
            var defaultCfg = new LayoutConfig(Dpi: 150);
            var defaultPlan = new DefaultPrintLayoutEngine().GeneratePlan([asset], defaultCfg);
            await exporter.ExportPrintPngAsync(defaultPlan.EffectivePages[0], assetsMap, defaultCfg, sharedPng);
            using (var bmpT = SkiaBitmapCodec.DecodeFile(sharedPng))
            {
                Assert.NotNull(bmpT);
                Assert.Equal(0, bmpT!.GetPixel(0, 0).Alpha);
                var firstItem = defaultPlan.EffectivePages[0].Items[0];
                var pxPerMm = 150f / 25.4f;
                var ix = Math.Clamp((int)MathF.Round(firstItem.EffectiveCenterXMm * pxPerMm), 0, bmpT.Width - 1);
                var iy = Math.Clamp((int)MathF.Round(firstItem.EffectiveCenterYMm * pxPerMm), 0, bmpT.Height - 1);
                Assert.True(bmpT.GetPixel(ix, iy).Alpha > 200);
            }

            // 2. White background => opaque white corner
            var whiteCfg = defaultCfg with { BackgroundColorArgb = unchecked((int)0xFFFFFFFF) };
            var whitePlan = new DefaultPrintLayoutEngine().GeneratePlan([asset], whiteCfg);
            await exporter.ExportPrintPngAsync(whitePlan.EffectivePages[0], assetsMap, whiteCfg, sharedPng);
            using (var bmpW = SkiaBitmapCodec.DecodeFile(sharedPng))
            {
                Assert.NotNull(bmpW);
                var corner = bmpW!.GetPixel(0, 0);
                Assert.Equal(255, corner.Alpha);
                Assert.Equal(255, corner.Red);
                Assert.Equal(255, corner.Green);
                Assert.Equal(255, corner.Blue);
            }

            // 3. Custom rose tint => opaque (253, 242, 248) corner
            var customCfg = defaultCfg with { BackgroundColorArgb = unchecked((int)0xFFFDF2F8) };
            var customPlan = new DefaultPrintLayoutEngine().GeneratePlan([asset], customCfg);
            await exporter.ExportPrintPngAsync(customPlan.EffectivePages[0], assetsMap, customCfg, sharedPng);
            using (var bmpC = SkiaBitmapCodec.DecodeFile(sharedPng))
            {
                Assert.NotNull(bmpC);
                var corner = bmpC!.GetPixel(0, 0);
                Assert.Equal(255, corner.Alpha);
                Assert.Equal(253, corner.Red);
                Assert.Equal(242, corner.Green);
                Assert.Equal(248, corner.Blue);
            }

            // 4. Overwrite the same file with a smaller transparent PNG (verifies File.Create truncation)
            await exporter.ExportPrintPngAsync(defaultPlan.EffectivePages[0], assetsMap, defaultCfg, sharedPng);
            using (var bmpOverwritten = SkiaBitmapCodec.DecodeFile(sharedPng))
            {
                Assert.NotNull(bmpOverwritten);
                Assert.Equal(0, bmpOverwritten!.GetPixel(0, 0).Alpha);
            }
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
