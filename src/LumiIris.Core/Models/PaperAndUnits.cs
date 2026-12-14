using System;
using System.Collections.Generic;
using System.Linq;

namespace LumiIris.Core.Models;

public enum UnitType
{
    MM,
    CM,
    INCH,
    PX
}

public static class UnitTypeExtensions
{
    public static string Suffix(this UnitType unit) => unit switch
    {
        UnitType.MM => "mm",
        UnitType.CM => "cm",
        UnitType.INCH => "in",
        UnitType.PX => "px",
        _ => "mm"
    };

    public static string DisplayName(this UnitType unit) => unit switch
    {
        UnitType.MM => "毫米 (mm)",
        UnitType.CM => "厘米 (cm)",
        UnitType.INCH => "英寸 (in)",
        UnitType.PX => "像素 (px)",
        _ => "毫米 (mm)"
    };
}

public static class UnitConverter
{
    private const float MmPerInch = 25.4f;

    public static float ToMm(float value, UnitType unit, int dpi) => unit switch
    {
        UnitType.MM => value,
        UnitType.CM => value * 10f,
        UnitType.INCH => value * MmPerInch,
        UnitType.PX => dpi <= 0 ? value : (value / dpi) * MmPerInch,
        _ => value
    };

    public static float FromMm(float mm, UnitType unit, int dpi) => unit switch
    {
        UnitType.MM => mm,
        UnitType.CM => mm / 10f,
        UnitType.INCH => mm / MmPerInch,
        UnitType.PX => (mm / MmPerInch) * dpi,
        _ => mm
    };

    public static int MmToPx(float mm, int dpi) => (int)MathF.Round((mm / MmPerInch) * dpi);

    public static float MmToPxFloat(float mm, int dpi) => (mm / MmPerInch) * dpi;

    /// <summary>
    /// Converts millimeters to PostScript points (1 inch = 72 pt) for 1:1 physical-scale PDF generation.
    /// </summary>
    public static float MmToPt(float mm) => (mm / MmPerInch) * 72f;

    public static string FormatValue(float mm, UnitType unit, int dpi)
    {
        var v = FromMm(mm, unit, dpi);
        return unit switch
        {
            UnitType.PX => $"{(int)MathF.Round(v)} {unit.Suffix()}",
            UnitType.MM => $"{v:F1} {unit.Suffix()}",
            UnitType.CM => $"{v:F2} {unit.Suffix()}",
            UnitType.INCH => $"{v:F2} {unit.Suffix()}",
            _ => $"{v:F1} mm"
        };
    }
}

public sealed record PaperPreset(
    string Id,
    string Name,
    float WidthMm,
    float HeightMm,
    string Category = "标准纸张"
);

public static class PaperPresets
{
    public static readonly PaperPreset A4 = new("a4", "A4 (210×297mm)", 210f, 297f, "国际标准");
    public static readonly PaperPreset A5 = new("a5", "A5 (148×210mm)", 148f, 210f, "国际标准");
    public static readonly PaperPreset A3 = new("a3", "A3 (297×420mm)", 297f, 420f, "国际标准");
    public static readonly PaperPreset B5 = new("b5", "B5 (176×250mm)", 176f, 250f, "国际标准");
    public static readonly PaperPreset Letter = new("letter", "Letter (215.9×279.4mm)", 215.9f, 279.4f, "北美标准");
    public static readonly PaperPreset Legal = new("legal", "Legal (215.9×355.6mm)", 215.9f, 355.6f, "北美标准");
    public static readonly PaperPreset Photo4R = new("4r", "6寸 / 4R 相纸 (102×152mm)", 102f, 152f, "相纸尺寸");
    public static readonly PaperPreset Photo3R = new("3r", "5寸 / 3R 相纸 (89×127mm)", 89f, 127f, "相纸尺寸");
    public static readonly PaperPreset Photo5R = new("5r", "7寸 / 5R 相纸 (127×178mm)", 127f, 178f, "相纸尺寸");
    public static readonly PaperPreset Photo8R = new("8r", "10寸 / 8R 相纸 (203×254mm)", 203f, 254f, "相纸尺寸");
    public static readonly PaperPreset Postcard = new("postcard", "明信片 / 硫酸纸小张 (100×148mm)", 100f, 148f, "手作小张");
    public static readonly PaperPreset Square200 = new("sq200", "方形贴纸 200×200mm", 200f, 200f, "手作小张");
    public static readonly PaperPreset CricutMat = new("cricut", "刻字机贴纸版 (215×279mm)", 215f, 279f, "手作小张");
    public static readonly PaperPreset Custom = new("custom", "自定义尺寸", 210f, 297f, "自定义");

    public static readonly IReadOnlyList<PaperPreset> All = new[]
    {
        A4, A5, A3, B5,
        Photo4R, Photo3R, Photo5R, Photo8R,
        Postcard, Square200, CricutMat,
        Letter, Legal, Custom
    };

    public static PaperPreset ById(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? A4;
}

public sealed record BjdEyeStandardPreset(
    float DiameterMm,
    string Label,
    string ScaleHint,
    float DefaultIrisRatio,
    float? BaseDiameterMm = null
);

public static class BjdEyePresets
{
    private static readonly IReadOnlyDictionary<int, int> AnimeStemToBaseDiameterMm = new Dictionary<int, int>
    {
        [5] = 8,
        [6] = 10,
        [7] = 12,
        [8] = 14,
        [9] = 16,
        [12] = 18,
        [13] = 20,
        [15] = 22
    };

    public static readonly IReadOnlyList<BjdEyeStandardPreset> All = Enumerable.Range(3, 16)
        .Select(mm =>
        {
            float? baseMm = AnimeStemToBaseDiameterMm.TryGetValue(mm, out var bd) ? bd : null;
            var label = baseMm.HasValue ? $"{mm}({(int)baseMm.Value})mm" : $"{mm}mm";
            var hint = baseMm.HasValue
                ? $"二次元参考：眼底直径 {(int)baseMm.Value}mm → 眼柄高度 {mm}mm（仅供参考）"
                : mm switch
                {
                    >= 3 and <= 4 => $"超微眼柄 {mm}mm（仅供参考）",
                    >= 10 and <= 11 => $"6分 / 4分常规眼柄 {mm}mm（仅供参考）",
                    _ => $"大尺寸眼柄 {mm}mm（仅供参考，快捷至 18mm）"
                };
            var iris = mm switch
            {
                <= 6 => 0.56f,
                <= 10 => 0.54f,
                <= 13 => 0.52f,
                _ => 0.50f
            };
            return new BjdEyeStandardPreset(mm, label, hint, iris, baseMm);
        })
        .ToList();
}
