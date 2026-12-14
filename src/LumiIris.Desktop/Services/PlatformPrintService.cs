using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Models;
#if WINDOWS_PRINT
using System.Drawing;
using System.Drawing.Printing;
#endif

namespace LumiIris.Desktop.Services;

public interface IPrintService
{
    Task<bool> PrintPlanAsync(LayoutPlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string jobName);
}

public static class PlatformPrintService
{
    public static IPrintService Create()
    {
#if WINDOWS_PRINT
        if (OperatingSystem.IsWindows())
            return new WindowsPrintService();
#endif
        return new PdfFallbackPrintService();
    }
}

#if WINDOWS_PRINT
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsPrintService : IPrintService
{
    private readonly SheetExporter _exporter = new();

    public Task<bool> PrintPlanAsync(LayoutPlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string jobName) =>
        Task.Run(() =>
        {
            var pages = plan.EffectivePages.ToList();
            if (pages.Count == 0) return false;

            using var doc = new PrintDocument();
            doc.DocumentName = jobName;
            doc.OriginAtMargins = false;

            var firstPage = pages[0];
            var hundredthsW = Math.Max(100, (int)MathF.Round(firstPage.WidthMm / 25.4f * 100f));
            var hundredthsH = Math.Max(100, (int)MathF.Round(firstPage.HeightMm / 25.4f * 100f));
            doc.DefaultPageSettings.PaperSize = new PaperSize("LumiIrisCustom", hundredthsW, hundredthsH);
            doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);

            var currentIdx = 0;
            doc.PrintPage += (_, e) =>
            {
                if (currentIdx >= pages.Count || e.Graphics == null)
                {
                    e.HasMorePages = false;
                    return;
                }

                var page = pages[currentIdx];
                // Render high-crisp print bitmap mapped to exact physical millimeters
                var printDpi = Math.Clamp(config.Dpi, 600, 1200);
                var pxPerMm = printDpi / 25.4f;
                using var skBmp = _exporter.RenderPrintPageToBitmap(page, assetsById, config, pxPerMm, includeIrisGuide: false);
                if (skBmp != null)
                {
                    var pngBytes = SkiaBitmapCodec.EncodePngBytes(skBmp);
                    using var ms = new MemoryStream(pngBytes);
                    using var gdiImg = Image.FromStream(ms);
                    e.Graphics.PageUnit = GraphicsUnit.Millimeter;
                    e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    e.Graphics.DrawImage(gdiImg, 0f, 0f, page.WidthMm, page.HeightMm);
                }

                currentIdx++;
                e.HasMorePages = currentIdx < pages.Count;
            };

            doc.Print();
            return true;
        });
}
#endif

public sealed class PdfFallbackPrintService : IPrintService
{
    private readonly SheetExporter _exporter = new();

    public async Task<bool> PrintPlanAsync(LayoutPlan plan, IReadOnlyDictionary<string, EyeAsset> assetsById, LayoutConfig config, string jobName)
    {
        var pdfPath = Path.Combine(DesktopStoragePaths.ExportsCacheDir, $"{jobName}_print.pdf");
        await _exporter.ExportPrintPdfAsync(plan, assetsById, config, pdfPath, includeIrisGuide: false);
        Process.Start(new ProcessStartInfo { FileName = pdfPath, UseShellExecute = true });
        return true;
    }
}
