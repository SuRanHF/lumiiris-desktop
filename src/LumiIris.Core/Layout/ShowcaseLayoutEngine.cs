using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LumiIris.Core.Models;

namespace LumiIris.Core.Layout;

public sealed class DefaultShowcaseLayoutEngine : IShowcaseLayoutEngine
{
    public ShowcasePlan GenerateShowcase(IReadOnlyList<EyeAsset> assets, LayoutConfig config)
    {
        assets = assets.Where(a => a.Enabled).ToList();
        var sc = config.EffectiveShowcaseConfig;
        var exportW = Math.Clamp(sc.ExportWidthPx, 1200, 6000);

        if (assets.Count == 0)
        {
            return new ShowcasePlan(
                WidthPx: exportW,
                HeightPx: (int)MathF.Round(exportW * 1.2f),
                Columns: Math.Max(1, sc.Columns),
                Rows: 1,
                Cards: Array.Empty<ShowcaseCardItem>());
        }

        var cols = sc.TemplateStyle switch
        {
            ShowcaseTemplateStyle.GRID_CARD => Math.Clamp(sc.Columns, 1, 6),
            ShowcaseTemplateStyle.COLOR_CHART => Math.Clamp(sc.Columns, 2, 5),
            ShowcaseTemplateStyle.DETAIL_LONG => 1,
            _ => 3
        };

        var eb = config.EffectiveEyeBase;
        var rows = Math.Max(1, (int)Math.Ceiling((double)assets.Count / cols));
        var cards = assets.Select((asset, index) =>
        {
            var dimMm = asset.NominalDiameterMm;
            var dimStr = FormatShortMm(dimMm);
            if (asset.IsEyeBaseActive(eb))
            {
                var baseMm = asset.EffectiveEyeBaseDiameterMm(eb);
                if (MathF.Abs(baseMm - dimMm) >= 0.05f)
                    dimStr = $"{dimStr} · 底{FormatShortMm(baseMm)}";
            }
            var code = string.IsNullOrWhiteSpace(asset.Code) ? $"#{index + 1}" : asset.Code;
            return new ShowcaseCardItem(asset.Id, asset.Name, code, dimStr, index % cols, index / cols);
        }).ToList();

        var headerPx = (int)MathF.Round(exportW * 0.14f);
        var footerPx = (int)MathF.Round(exportW * 0.08f);
        var paddingPx = (int)MathF.Round(exportW * 0.04f);
        var gapPx = (int)MathF.Round(exportW * (Math.Clamp(sc.ItemSpacingMm, 2f, 22f) / 320f));
        var cardW = Math.Max(120f, (exportW - paddingPx * 2 - gapPx * (cols - 1)) / (float)cols);
        var cardH = sc.TemplateStyle switch
        {
            ShowcaseTemplateStyle.DETAIL_LONG => cardW * 0.54f,
            ShowcaseTemplateStyle.COLOR_CHART => cardW * 1.44f,
            _ => cardW * 1.14f
        };
        var totalH = (int)MathF.Round(headerPx + footerPx + paddingPx * 2 + rows * cardH + (rows - 1) * gapPx);

        return new ShowcasePlan(exportW, Math.Max(600, totalH), cols, rows, cards);
    }

    private static string FormatShortMm(float mm)
    {
        var rounded = MathF.Round(mm);
        return MathF.Abs(mm - rounded) < 0.05f
            ? $"{(int)rounded}mm"
            : string.Create(CultureInfo.InvariantCulture, $"{mm:F1}mm");
    }
}
