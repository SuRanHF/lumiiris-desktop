using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace LumiIris.Core.Psd;

public sealed record PsdLayerMaskMeta(
    int Top,
    int Left,
    int Bottom,
    int Right,
    int DefaultColor,
    bool RelativeToLayer,
    bool Disabled,
    bool Inverted,
    bool HasParams = false,
    int Density = 255,
    double FeatherPx = 0.0,
    int? RealTop = null,
    int? RealLeft = null,
    int? RealBottom = null,
    int? RealRight = null,
    int? RealDefaultColor = null,
    int? RealFlags = null
);

public sealed record GradientColorStop(
    float Location,
    float Midpoint,
    int ColorSrgb
);

public sealed record GradientOpacityStop(
    float Location,
    float Midpoint,
    float Opacity
);

public sealed record PsdGradientSpec(
    IReadOnlyList<GradientColorStop> ColorStops,
    IReadOnlyList<GradientOpacityStop> TransparencyStops,
    string Name = "Gradient",
    string Style = "Lnr ",
    double AngleDeg = 90.0,
    double ScalePct = 100.0,
    bool Reverse = false,
    bool AlignWithLayer = true,
    double OffsetXPct = 0.0,
    double OffsetYPct = 0.0
)
{
    public int Evaluate(float rawT)
    {
        var t = Math.Clamp(rawT, 0f, 1f);
        if (Reverse) t = 1f - t;

        var rgb = EvaluateColor(t);
        var alpha = Math.Clamp(PsdMath.RoundToInt(EvaluateOpacity(t) * 255f), 0, 255);
        return (alpha << 24) | (rgb & 0x00FFFFFF);
    }

    private int EvaluateColor(float t)
    {
        if (ColorStops.Count == 0) return 0x000000;
        if (ColorStops.Count == 1 || t <= ColorStops[0].Location) return ColorStops[0].ColorSrgb;
        if (t >= ColorStops[^1].Location) return ColorStops[^1].ColorSrgb;

        for (var i = 0; i < ColorStops.Count - 1; i++)
        {
            var a = ColorStops[i];
            var b = ColorStops[i + 1];
            if (t <= b.Location)
            {
                var span = MathF.Max(1e-6f, b.Location - a.Location);
                var local = Math.Clamp((t - a.Location) / span, 0f, 1f);
                var eased = ApplyMidpoint(local, a.Midpoint);
                var ar = (a.ColorSrgb >> 16) & 0xFF;
                var ag = (a.ColorSrgb >> 8) & 0xFF;
                var ab = a.ColorSrgb & 0xFF;
                var br = (b.ColorSrgb >> 16) & 0xFF;
                var bg = (b.ColorSrgb >> 8) & 0xFF;
                var bb = b.ColorSrgb & 0xFF;
                var r = Math.Clamp(PsdMath.RoundToInt(ar + (br - ar) * eased), 0, 255);
                var g = Math.Clamp(PsdMath.RoundToInt(ag + (bg - ag) * eased), 0, 255);
                var bl = Math.Clamp(PsdMath.RoundToInt(ab + (bb - ab) * eased), 0, 255);
                return (r << 16) | (g << 8) | bl;
            }
        }
        return ColorStops[^1].ColorSrgb;
    }

    private float EvaluateOpacity(float t)
    {
        if (TransparencyStops.Count == 0) return 1f;
        if (TransparencyStops.Count == 1 || t <= TransparencyStops[0].Location)
            return TransparencyStops[0].Opacity;
        if (t >= TransparencyStops[^1].Location)
            return TransparencyStops[^1].Opacity;

        for (var i = 0; i < TransparencyStops.Count - 1; i++)
        {
            var a = TransparencyStops[i];
            var b = TransparencyStops[i + 1];
            if (t <= b.Location)
            {
                var span = MathF.Max(1e-6f, b.Location - a.Location);
                var local = Math.Clamp((t - a.Location) / span, 0f, 1f);
                var eased = ApplyMidpoint(local, a.Midpoint);
                return Math.Clamp(a.Opacity + (b.Opacity - a.Opacity) * eased, 0f, 1f);
            }
        }
        return TransparencyStops[^1].Opacity;
    }

    private static float ApplyMidpoint(float t, float midpoint)
    {
        var m = Math.Clamp(midpoint, 0.05f, 0.95f);
        return t <= m
            ? 0.5f * (t / m)
            : 0.5f + 0.5f * ((t - m) / (1f - m));
    }

    public float ComputeParameterAt(
        float px, float py, float boxLeft, float boxTop, float boxWidth, float boxHeight)
    {
        var w = MathF.Max(1f, boxWidth);
        var h = MathF.Max(1f, boxHeight);
        var cx = boxLeft + w * 0.5f + (float)(OffsetXPct / 100.0) * w;
        var cy = boxTop + h * 0.5f + (float)(OffsetYPct / 100.0) * h;
        var scale = MathF.Max(0.05f, (float)(ScalePct / 100.0));

        var rad = (float)(-AngleDeg * Math.PI / 180.0);
        var dx = MathF.Cos(rad);
        var dy = MathF.Sin(rad);
        var rx = px - cx;
        var ry = py - cy;

        switch (Style)
        {
            case "Rdl ":
            {
                var radius = MathF.Max(w, h) * 0.5f * scale;
                return Math.Clamp(MathF.Sqrt(rx * rx + ry * ry) / radius, 0f, 1f);
            }
            case "Angl":
            {
                var a = MathF.Atan2(ry, rx) - rad;
                var twoPi = 2f * MathF.PI;
                return ((a / twoPi) % 1f + 1f) % 1f;
            }
            case "Rflc":
            {
                var halfExtent = (MathF.Abs(dx) * w + MathF.Abs(dy) * h) * 0.5f * scale;
                var proj = MathF.Abs(rx * dx + ry * dy);
                return Math.Clamp(proj / MathF.Max(1f, halfExtent), 0f, 1f);
            }
            case "Dmnd":
            {
                var radius = MathF.Max(w, h) * 0.5f * scale;
                var ux = MathF.Abs(rx * dx + ry * dy);
                var uy = MathF.Abs(-rx * dy + ry * dx);
                return Math.Clamp((ux + uy) / radius, 0f, 1f);
            }
            default:
            {
                var halfExtent = (MathF.Abs(dx) * w + MathF.Abs(dy) * h) * 0.5f * scale;
                var proj = rx * dx + ry * dy;
                return Math.Clamp(0.5f + proj / (2f * MathF.Max(1f, halfExtent)), 0f, 1f);
            }
        }
    }
}

public sealed record SolidOverlayEffect(string BlendKey, float Opacity, int ColorSrgb);

public sealed record GradientOverlayEffect(string BlendKey, float Opacity, PsdGradientSpec Gradient);

public sealed record ShadowGlowEffect(
    string BlendKey,
    float Opacity,
    int ColorSrgb,
    double AngleDeg,
    bool UseGlobalAngle,
    float DistancePx,
    float ChokeOrSpreadPct,
    float SizePx,
    bool LayerKnocksOut = true,
    bool InnerGlowFromCenter = false
);

public sealed record StrokeEffect(
    string BlendKey,
    float Opacity,
    int ColorSrgb,
    PsdGradientSpec? Gradient,
    float SizePx,
    string Position = "OutF"
);

public sealed record PsdLayerEffects(
    bool MasterEnabled = true,
    float Scale = 1f,
    double GlobalAngleDeg = 120.0,
    SolidOverlayEffect? SolidFill = null,
    GradientOverlayEffect? GradientFill = null,
    ShadowGlowEffect? DropShadow = null,
    ShadowGlowEffect? InnerShadow = null,
    ShadowGlowEffect? OuterGlow = null,
    ShadowGlowEffect? InnerGlow = null,
    StrokeEffect? Stroke = null
);

public sealed record LevelsChannelRecord(
    int InFloor,
    int InCeil,
    int OutFloor,
    int OutCeil,
    int GammaTimes100)
{
    public int[] BuildLut()
    {
        var lut = new int[256];
        var inSpan = (float)Math.Max(1, InCeil - InFloor);
        var outSpan = (float)(OutCeil - OutFloor);
        var gamma = Math.Clamp(GammaTimes100 / 100f, 0.1f, 9.99f);
        var invGamma = 1f / gamma;
        for (var i = 0; i <= 255; i++)
        {
            var norm = Math.Clamp((i - InFloor) / inSpan, 0f, 1f);
            var corrected = GammaTimes100 == 100 ? norm : MathF.Pow(norm, invGamma);
            lut[i] = Math.Clamp(PsdMath.RoundToInt(OutFloor + corrected * outSpan), 0, 255);
        }
        return lut;
    }
}

public sealed record HslTriplet(int Hue, int Saturation, int Lightness);

public sealed record HslRange(int FalloffLeft, int CoreLeft, int CoreRight, int FalloffRight, HslTriplet Adjustment);

public sealed record SelectiveColorPlate(int CyanDelta, int MagentaDelta, int YellowDelta, int BlackDelta);

public abstract record PsdAdjustmentSpec
{
    public sealed record SolidColorFill(int ColorSrgb) : PsdAdjustmentSpec;
    public sealed record GradientFill(PsdGradientSpec Gradient) : PsdAdjustmentSpec;
    public sealed record Invert : PsdAdjustmentSpec { public static readonly Invert Instance = new(); }
    public sealed record Posterize(int LevelCount) : PsdAdjustmentSpec;
    public sealed record Threshold(int Level) : PsdAdjustmentSpec;

    public sealed record BrightnessContrast : PsdAdjustmentSpec
    {
        public int Brightness { get; }
        public int Contrast { get; }
        public bool UseLegacy { get; }
        public int MeanValue { get; }
        public int[] Lut { get; }

        public BrightnessContrast(int brightness, int contrast, bool useLegacy, int meanValue = 128)
        {
            Brightness = brightness;
            Contrast = contrast;
            UseLegacy = useLegacy;
            MeanValue = meanValue;
            Lut = BuildLut();
        }

        private int[] BuildLut()
        {
            var outLut = new int[256];
            if (UseLegacy)
            {
                var c = Math.Clamp(Contrast, -100, 100);
                var slope = c >= 0
                    ? 255.0 / Math.Max(1.0, 255.0 - c * 2.55)
                    : (255.0 + c * 2.55) / 255.0;
                var bShift = Brightness * 1.275;
                for (var i = 0; i <= 255; i++)
                {
                    var v = (i - MeanValue) * slope + MeanValue + bShift;
                    outLut[i] = Math.Clamp(PsdMath.RoundToInt(v), 0, 255);
                }
            }
            else
            {
                var bNorm = (Math.Clamp(Brightness, -150, 150) / 150.0) * 0.45;
                var cNorm = Math.Clamp(Contrast, -50, 100) / 100.0;
                for (var i = 0; i <= 255; i++)
                {
                    var x = i / 255.0;
                    if (bNorm >= 0.0)
                        x += bNorm * (1.0 - x) * Math.Min(1.0, x + 0.35);
                    else
                        x += bNorm * x * Math.Min(1.0, (1.0 - x) + 0.35);
                    x = Math.Clamp(x, 0.0, 1.0);
                    if (cNorm >= 0.0)
                    {
                        var p = Math.Clamp(x, 0.0, 1.0);
                        var sCurve = p * p * (3.0 - 2.0 * p);
                        x = p + (sCurve - p) * (cNorm * 0.92);
                    }
                    else
                    {
                        x = 0.5 + (x - 0.5) * (1.0 + cNorm * 0.5);
                    }
                    outLut[i] = Math.Clamp(PsdMath.RoundToInt(x * 255.0), 0, 255);
                }
            }
            return outLut;
        }
    }

    public sealed record Levels : PsdAdjustmentSpec
    {
        public IReadOnlyList<LevelsChannelRecord> Records { get; }
        public int[] MasterLut { get; }
        public int[] Ch1Lut { get; }
        public int[] Ch2Lut { get; }
        public int[] Ch3Lut { get; }

        public Levels(IReadOnlyList<LevelsChannelRecord> records)
        {
            Records = records;
            MasterLut = records.Count > 0 ? records[0].BuildLut() : IdentityLut();
            Ch1Lut = records.Count > 1 ? records[1].BuildLut() : IdentityLut();
            Ch2Lut = records.Count > 2 ? records[2].BuildLut() : IdentityLut();
            Ch3Lut = records.Count > 3 ? records[3].BuildLut() : IdentityLut();
        }
    }

    public sealed record Curves : PsdAdjustmentSpec
    {
        public IReadOnlyDictionary<int, int[]> ChannelLuts { get; }
        public int[] MasterLut { get; }
        public int[] Ch1Lut { get; }
        public int[] Ch2Lut { get; }
        public int[] Ch3Lut { get; }

        public Curves(IReadOnlyDictionary<int, int[]> channelLuts)
        {
            ChannelLuts = channelLuts;
            MasterLut = channelLuts.TryGetValue(0, out var l0) ? l0 : IdentityLut();
            Ch1Lut = channelLuts.TryGetValue(1, out var l1) ? l1 : IdentityLut();
            Ch2Lut = channelLuts.TryGetValue(2, out var l2) ? l2 : IdentityLut();
            Ch3Lut = channelLuts.TryGetValue(3, out var l3) ? l3 : IdentityLut();
        }
    }

    public sealed record HueSaturation(
        bool IsColorize,
        int ColorizeHue,
        int ColorizeSat,
        int ColorizeLight,
        HslTriplet Master,
        IReadOnlyList<HslRange> Ranges
    ) : PsdAdjustmentSpec;

    public sealed record ColorBalance(
        int[] Shadows,
        int[] Midtones,
        int[] Highlights,
        bool PreserveLuminosity
    ) : PsdAdjustmentSpec;

    public sealed record SelectiveColor(
        bool IsAbsolute,
        IReadOnlyList<SelectiveColorPlate> Plates
    ) : PsdAdjustmentSpec;

    public sealed record Vibrance(int VibranceAmt, int Saturation) : PsdAdjustmentSpec;

    public sealed record Exposure : PsdAdjustmentSpec
    {
        public float ExposureVal { get; }
        public float Offset { get; }
        public float Gamma { get; }
        public int[] Lut { get; }

        public Exposure(float exposure, float offset, float gamma)
        {
            ExposureVal = exposure;
            Offset = offset;
            Gamma = gamma;
            Lut = BuildLut();
        }

        private int[] BuildLut()
        {
            var outLut = new int[256];
            var expMult = Math.Pow(2.0, ExposureVal);
            var invGamma = 1.0 / Math.Clamp(Gamma, 0.01f, 9.99f);
            for (var i = 0; i <= 255; i++)
            {
                var lin = (double)PsdColorConverter.SrgbByteToLinear(i);
                var adjusted = lin * expMult + Offset;
                if (adjusted < 0.0) adjusted = 0.0;
                if (Math.Abs(invGamma - 1.0) > 1e-12 && adjusted > 0.0)
                    adjusted = Math.Pow(adjusted, invGamma);
                outLut[i] = PsdColorConverter.LinearToSrgbByte((float)adjusted);
            }
            return outLut;
        }
    }

    public sealed record PhotoFilter(int ColorSrgb, float Density, bool PreserveLuminosity) : PsdAdjustmentSpec;

    public sealed record BlackAndWhite(
        int Reds, int Yellows, int Greens, int Cyans, int Blues, int Magentas,
        bool UseTint, int TintColorSrgb
    ) : PsdAdjustmentSpec;

    public sealed record GradientMap(PsdGradientSpec Gradient, bool Reverse) : PsdAdjustmentSpec;

    private static int[] IdentityLut()
    {
        var a = new int[256];
        for (var i = 0; i < 256; i++) a[i] = i;
        return a;
    }
}

public sealed record PsdLayerExtras(
    bool Clipping = false,
    float FillOpacity = 1f,
    bool BlendClippedAsGroup = true,
    bool BlendInteriorEffects = false,
    string? SectionDividerBlendKey = null,
    PsdLayerMaskMeta? MaskMeta = null,
    PsdAdjustmentSpec? Adjustment = null,
    PsdLayerEffects? Effects = null
);

internal static class PsdAdjustmentParser
{
    public static PsdGradientSpec? ParseGradientFromDescriptor(
        PsdDescriptorValue.ObjectValue? gradObj,
        PsdDescriptorValue.ObjectValue? parentObj,
        PsdColorConverter? colorConverter)
    {
        if (gradObj == null) return null;
        var name = gradObj.GetString("Nm  ") ?? "Gradient";
        var rawColorStops = gradObj.GetList("Clrs") ?? Array.Empty<PsdDescriptorValue>();
        var colorStops = new List<GradientColorStop>(rawColorStops.Count);
        foreach (var item in rawColorStops)
        {
            if (item is not PsdDescriptorValue.ObjectValue obj) continue;
            var loc = Math.Clamp((obj.GetInt("Lctn") ?? 0) / 4096f, 0f, 1f);
            var mid = Math.Clamp((obj.GetInt("Mdpn") ?? 50) / 100f, 0.05f, 0.95f);
            var type = obj.GetEnum("Type")?.Value;
            var srgb = type switch
            {
                "BckC" => 0xFFFFFF,
                "FrgC" => 0x000000,
                _ => PsdDescriptorParser.ResolveColorToSrgbInt(obj.GetObject("Clr "), colorConverter) ?? 0x000000
            };
            colorStops.Add(new GradientColorStop(loc, mid, srgb));
        }
        colorStops.Sort((a, b) => a.Location.CompareTo(b.Location));

        var rawAlphaStops = gradObj.GetList("Trns") ?? Array.Empty<PsdDescriptorValue>();
        var alphaStops = new List<GradientOpacityStop>(rawAlphaStops.Count);
        foreach (var item in rawAlphaStops)
        {
            if (item is not PsdDescriptorValue.ObjectValue obj) continue;
            var loc = Math.Clamp((obj.GetInt("Lctn") ?? 0) / 4096f, 0f, 1f);
            var mid = Math.Clamp((obj.GetInt("Mdpn") ?? 50) / 100f, 0.05f, 0.95f);
            var op = Math.Clamp((float)((obj.GetDouble("Opct") ?? 100.0) / 100.0), 0f, 1f);
            alphaStops.Add(new GradientOpacityStop(loc, mid, op));
        }
        alphaStops.Sort((a, b) => a.Location.CompareTo(b.Location));

        var style = parentObj?.GetEnum("Type")?.Value ?? "Lnr ";
        var angle = parentObj?.GetDouble("Angl") ?? 90.0;
        var scale = parentObj?.GetDouble("Scl ") ?? 100.0;
        var reverse = parentObj?.GetBoolean("Rvrs") ?? false;
        var align = parentObj?.GetBoolean("Algn") ?? true;
        var offset = parentObj?.GetObject("Ofst");
        var offX = offset?.GetDouble("Hrzn") ?? 0.0;
        var offY = offset?.GetDouble("Vrtc") ?? 0.0;

        if (colorStops.Count == 0)
        {
            colorStops.Add(new GradientColorStop(0f, 0.5f, 0x000000));
            colorStops.Add(new GradientColorStop(1f, 0.5f, 0xFFFFFF));
        }
        if (alphaStops.Count == 0)
        {
            alphaStops.Add(new GradientOpacityStop(0f, 0.5f, 1f));
            alphaStops.Add(new GradientOpacityStop(1f, 0.5f, 1f));
        }

        return new PsdGradientSpec(colorStops, alphaStops, name, style, angle, scale, reverse, align, offX, offY);
    }

    public static PsdLayerEffects? ParseLayerEffects(
        string key,
        byte[] bytes,
        PsdColorConverter? colorConverter)
    {
        if (bytes.Length < 16) return null;
        var descOffset = 4;
        if (bytes.Length >= 8)
        {
            var v0 = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(0, 4));
            var v1 = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4, 4));
            descOffset = v0 is >= 0 and <= 4 && v1 is >= 1 and <= 64 ? 8 : 4;
        }
        var root = PsdDescriptorParser.ParseDescriptor(bytes, descOffset);
        if (root == null) return null;
        var masterEnabled = root.GetBoolean("masterFXSwitch") ?? true;
        var scale = Math.Clamp((float)((root.GetDouble("Scl ") ?? 100.0) / 100.0), 0.05f, 10f);
        var globalAngle = root.GetDouble("gagl") ?? 120.0;

        static bool IsFxEnabled(PsdDescriptorValue.ObjectValue? fx)
        {
            if (fx == null) return false;
            var present = fx.GetBoolean("present") ?? true;
            var enabled = fx.GetBoolean("enab") ?? true;
            return present && enabled;
        }

        static string ExtractBlend(PsdDescriptorValue.ObjectValue fx) =>
            NormalizeDescriptorBlendEnum(fx.GetEnum("Md  ")?.Value ?? "norm");

        var soFiObj = root.GetObject("SoFi");
        SolidOverlayEffect? solidFill = null;
        if (IsFxEnabled(soFiObj))
        {
            var clr = PsdDescriptorParser.ResolveColorToSrgbInt(soFiObj!.GetObject("Clr "), colorConverter) ?? 0x000000;
            var op = Math.Clamp((float)((soFiObj.GetDouble("Opct") ?? 100.0) / 100.0), 0f, 1f);
            solidFill = new SolidOverlayEffect(ExtractBlend(soFiObj), op, clr);
        }

        var grFlObj = root.GetObject("GrFl");
        GradientOverlayEffect? gradFill = null;
        if (IsFxEnabled(grFlObj))
        {
            var grad = ParseGradientFromDescriptor(grFlObj!.GetObject("Grad"), grFlObj, colorConverter);
            if (grad != null)
            {
                var op = Math.Clamp((float)((grFlObj.GetDouble("Opct") ?? 100.0) / 100.0), 0f, 1f);
                gradFill = new GradientOverlayEffect(ExtractBlend(grFlObj), op, grad);
            }
        }

        ShadowGlowEffect? ParseShadow(PsdDescriptorValue.ObjectValue? obj, string defaultBlend, int defaultColor)
        {
            if (!IsFxEnabled(obj)) return null;
            var clr = PsdDescriptorParser.ResolveColorToSrgbInt(obj!.GetObject("Clr "), colorConverter) ?? defaultColor;
            var op = Math.Clamp((float)((obj.GetDouble("Opct") ?? 75.0) / 100.0), 0f, 1f);
            var useGlobal = obj.GetBoolean("uglg") ?? true;
            var angle = useGlobal ? globalAngle : (obj.GetDouble("lagl") ?? globalAngle);
            var dist = MathF.Max(0f, (float)(obj.GetDouble("Dstn") ?? 0.0)) * scale;
            var spread = Math.Clamp((float)(obj.GetDouble("Ckmt") ?? 0.0), 0f, 100f);
            var size = MathF.Max(0f, (float)(obj.GetDouble("blur") ?? 5.0)) * scale;
            var knocksOut = obj.GetBoolean("layerConceals") ?? true;
            var fromCenter = obj.GetEnum("glwS")?.Value == "SrcC";
            var mdRaw = obj.GetEnum("Md  ")?.Value;
            var blend = mdRaw != null ? NormalizeDescriptorBlendEnum(mdRaw) : defaultBlend;
            return new ShadowGlowEffect(blend, op, clr, angle, useGlobal, dist, spread, size, knocksOut, fromCenter);
        }

        var dropShadow = ParseShadow(root.GetObject("DrSh"), "mul ", 0x000000);
        var innerShadow = ParseShadow(root.GetObject("IrSh"), "mul ", 0x000000);
        var outerGlow = ParseShadow(root.GetObject("OrGl"), "scrn", 0xFFFFBE);
        var innerGlow = ParseShadow(root.GetObject("IrGl"), "scrn", 0xFFFFBE);

        var frFxObj = root.GetObject("FrFX");
        StrokeEffect? stroke = null;
        if (IsFxEnabled(frFxObj))
        {
            var op = Math.Clamp((float)((frFxObj!.GetDouble("Opct") ?? 100.0) / 100.0), 0f, 1f);
            var sz = MathF.Max(0f, (float)(frFxObj.GetDouble("Sz  ") ?? 1.0) * scale);
            var pos = frFxObj.GetEnum("Styl")?.Value ?? "OutF";
            var clr = PsdDescriptorParser.ResolveColorToSrgbInt(frFxObj.GetObject("Clr "), colorConverter) ?? 0x000000;
            var grad = ParseGradientFromDescriptor(frFxObj.GetObject("Grad"), frFxObj, colorConverter);
            stroke = new StrokeEffect(ExtractBlend(frFxObj), op, clr, grad, sz, pos);
        }

        if (solidFill == null && gradFill == null && dropShadow == null &&
            innerShadow == null && outerGlow == null && innerGlow == null && stroke == null)
        {
            return null;
        }

        return new PsdLayerEffects(
            masterEnabled, scale, globalAngle,
            solidFill, gradFill, dropShadow, innerShadow, outerGlow, innerGlow, stroke);
    }

    public static string NormalizeDescriptorBlendEnum(string enumVal) => enumVal switch
    {
        "Nrml" => "norm",
        "Dslv" => "diss",
        "Drkn" => "dark",
        "Mltp" => "mul ",
        "CBrn" => "idiv",
        "linearBurn" => "lbrn",
        "darkerColor" => "dkCl",
        "Lghn" => "lite",
        "Scrn" => "scrn",
        "CDdg" => "div ",
        "linearDodge" => "lddg",
        "lighterColor" => "lgCl",
        "Ovrl" => "over",
        "SftL" => "sLit",
        "HrdL" => "hLit",
        "vividLight" => "vLit",
        "linearLight" => "lLit",
        "pinLight" => "pLit",
        "hardMix" => "hMix",
        "Dfrn" => "diff",
        "Xcls" => "smud",
        "blendSubtraction" => "fsub",
        "blendDivide" => "fdiv",
        "H   " => "hue ",
        "Strt" => "sat ",
        "Clr " => "colr",
        "Lmns" => "lum ",
        _ => enumVal.Length >= 4 ? enumVal[..4] : enumVal.PadRight(4, ' ')
    };

    public static PsdAdjustmentSpec? ParseAdjustmentBlock(
        string key,
        byte[] bytes,
        PsdColorConverter? colorConverter)
    {
        switch (key)
        {
            case "SoCo":
            {
                var desc = PsdDescriptorParser.ParseVersionedDescriptor(bytes);
                if (desc == null) return null;
                var clr = PsdDescriptorParser.ResolveColorToSrgbInt(desc.GetObject("Clr "), colorConverter) ?? 0x000000;
                return new PsdAdjustmentSpec.SolidColorFill(clr);
            }
            case "GdFl":
            {
                var desc = PsdDescriptorParser.ParseVersionedDescriptor(bytes);
                if (desc == null) return null;
                var grad = ParseGradientFromDescriptor(desc.GetObject("Grad"), desc, colorConverter);
                return grad != null ? new PsdAdjustmentSpec.GradientFill(grad) : null;
            }
            case "nvrt":
                return PsdAdjustmentSpec.Invert.Instance;
            case "post":
            {
                var levels = bytes.Length >= 2 ? Math.Clamp(ReadInt16(bytes, 0), 2, 255) : 4;
                return new PsdAdjustmentSpec.Posterize(levels);
            }
            case "thrs":
            {
                var level = bytes.Length >= 2 ? Math.Clamp(ReadInt16(bytes, 0), 0, 255) : 128;
                return new PsdAdjustmentSpec.Threshold(level);
            }
            case "brit":
            {
                if (bytes.Length < 4) return null;
                var brightness = ReadInt16(bytes, 0);
                var contrast = ReadInt16(bytes, 2);
                var mean = bytes.Length >= 6 ? ReadInt16(bytes, 4) : 128;
                return new PsdAdjustmentSpec.BrightnessContrast(brightness, contrast, useLegacy: true, meanValue: mean);
            }
            case "CgEd":
            {
                var desc = PsdDescriptorParser.ParseVersionedDescriptor(bytes);
                if (desc == null) return null;
                var b = desc.GetInt("Brgh") ?? 0;
                var c = desc.GetInt("Cntr") ?? 0;
                var legacy = desc.GetBoolean("useLegacy") ?? false;
                return new PsdAdjustmentSpec.BrightnessContrast(b, c, useLegacy: legacy);
            }
            case "levl":
                return ParseLevels(bytes);
            case "curv":
                return ParseCurves(bytes);
            case "hue2":
                return ParseHue2(bytes);
            case "hue ":
                return ParseHueLegacy(bytes);
            case "blnc":
                return ParseColorBalance(bytes);
            case "selc":
                return ParseSelectiveColor(bytes);
            case "vibA":
            {
                var desc = PsdDescriptorParser.ParseVersionedDescriptor(bytes);
                if (desc == null) return null;
                return new PsdAdjustmentSpec.Vibrance(desc.GetInt("vibrance") ?? 0, desc.GetInt("Strt") ?? 0);
            }
            case "expA":
            {
                if (bytes.Length < 14) return null;
                var exp = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(2, 4));
                var off = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(6, 4));
                var gam = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(10, 4));
                return new PsdAdjustmentSpec.Exposure(exp, off, gam);
            }
            case "phfl":
                return ParsePhotoFilter(bytes, colorConverter);
            case "blwh":
            {
                var desc = PsdDescriptorParser.ParseVersionedDescriptor(bytes);
                if (desc == null) return null;
                var useTint = desc.GetBoolean("useTint") ?? false;
                var tint = PsdDescriptorParser.ResolveColorToSrgbInt(desc.GetObject("tintColor"), colorConverter) ?? 0xE1D2B8;
                return new PsdAdjustmentSpec.BlackAndWhite(
                    Reds: desc.GetInt("Rd  ") ?? 40,
                    Yellows: desc.GetInt("Yllw") ?? 60,
                    Greens: desc.GetInt("Grn ") ?? 40,
                    Cyans: desc.GetInt("Cyn ") ?? 60,
                    Blues: desc.GetInt("Bl  ") ?? 20,
                    Magentas: desc.GetInt("Mgnt") ?? 80,
                    UseTint: useTint,
                    TintColorSrgb: tint);
            }
            case "grdm":
                return ParseGradientMap(bytes, colorConverter);
            default:
                return null;
        }
    }

    private static PsdAdjustmentSpec.Levels? ParseLevels(byte[] bytes)
    {
        if (bytes.Length < 2 + 5 * 10) return null;
        var pos = 0;
        var version = ReadUInt16(bytes, pos); pos += 2;
        if (version < 1) return null;
        var records = new List<LevelsChannelRecord>(5);
        for (var i = 0; i < 5 && pos + 10 <= bytes.Length; i++)
        {
            var inFloor = ReadUInt16(bytes, pos);
            var inCeil = ReadUInt16(bytes, pos + 2);
            var outFloor = ReadUInt16(bytes, pos + 4);
            var outCeil = ReadUInt16(bytes, pos + 6);
            var gamma = Math.Clamp(ReadUInt16(bytes, pos + 8), 10, 999);
            pos += 10;
            records.Add(new LevelsChannelRecord(inFloor, inCeil, outFloor, outCeil, gamma));
        }
        return records.Count > 0 ? new PsdAdjustmentSpec.Levels(records) : null;
    }

    private static PsdAdjustmentSpec.Curves? ParseCurves(byte[] bytes)
    {
        if (bytes.Length < 7) return null;
        var isMap = (bytes[0] & 0xFF) != 0;
        var version = ReadUInt16(bytes, 1);
        var countOrMask = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(3, 4));
        var pos = 7;
        var luts = new Dictionary<int, int[]>();

        if (version == 4)
        {
            var count = Math.Clamp(countOrMask, 0, 32);
            for (var i = 0; i < count; i++)
            {
                if (pos + 2 > bytes.Length) break;
                var chIndex = ReadUInt16(bytes, pos);
                pos += 2;
                if (isMap)
                {
                    if (pos + 256 > bytes.Length) break;
                    var lut = new int[256];
                    for (var k = 0; k < 256; k++) lut[k] = bytes[pos + k] & 0xFF;
                    luts[chIndex] = lut;
                    pos += 256;
                }
                else
                {
                    if (pos + 2 > bytes.Length) break;
                    var ptCount = Math.Clamp(ReadUInt16(bytes, pos), 0, 64);
                    pos += 2;
                    var pts = new List<(int InV, int OutV)>(ptCount);
                    for (var p = 0; p < ptCount; p++)
                    {
                        if (pos + 4 > bytes.Length) break;
                        var outV = Math.Clamp(ReadUInt16(bytes, pos), 0, 255);
                        var inV = Math.Clamp(ReadUInt16(bytes, pos + 2), 0, 255);
                        pos += 4;
                        pts.Add((inV, outV));
                    }
                    luts[chIndex] = BuildCurveSplineLut(pts);
                }
            }
        }
        else
        {
            for (var chIndex = 0; chIndex < 32; chIndex++)
            {
                if ((countOrMask & (1 << chIndex)) == 0) continue;
                if (isMap)
                {
                    if (pos + 256 > bytes.Length) break;
                    var lut = new int[256];
                    for (var k = 0; k < 256; k++) lut[k] = bytes[pos + k] & 0xFF;
                    luts[chIndex] = lut;
                    pos += 256;
                }
                else
                {
                    if (pos + 2 > bytes.Length) break;
                    var ptCount = Math.Clamp(ReadUInt16(bytes, pos), 0, 64);
                    pos += 2;
                    var pts = new List<(int InV, int OutV)>(ptCount);
                    for (var p = 0; p < ptCount; p++)
                    {
                        if (pos + 4 > bytes.Length) break;
                        var outV = Math.Clamp(ReadUInt16(bytes, pos), 0, 255);
                        var inV = Math.Clamp(ReadUInt16(bytes, pos + 2), 0, 255);
                        pos += 4;
                        pts.Add((inV, outV));
                    }
                    luts[chIndex] = BuildCurveSplineLut(pts);
                }
            }

            if (pos + 10 <= bytes.Length &&
                bytes[pos] == (byte)'C' &&
                bytes[pos + 1] == (byte)'r' &&
                bytes[pos + 2] == (byte)'v' &&
                bytes[pos + 3] == (byte)' ')
            {
                pos += 4;
                var extraVer = ReadUInt16(bytes, pos);
                pos += 2;
                if (extraVer == 4 && pos + 4 <= bytes.Length)
                {
                    var count = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)), 0, 32);
                    pos += 4;
                    for (var i = 0; i < count; i++)
                    {
                        if (pos + 4 > bytes.Length) break;
                        var chIndex = ReadUInt16(bytes, pos);
                        var ptCount = Math.Clamp(ReadUInt16(bytes, pos + 2), 0, 64);
                        pos += 4;
                        var pts = new List<(int InV, int OutV)>(ptCount);
                        for (var p = 0; p < ptCount; p++)
                        {
                            if (pos + 4 > bytes.Length) break;
                            var outV = Math.Clamp(ReadUInt16(bytes, pos), 0, 255);
                            var inV = Math.Clamp(ReadUInt16(bytes, pos + 2), 0, 255);
                            pos += 4;
                            pts.Add((inV, outV));
                        }
                        if (pts.Count >= 2)
                            luts[chIndex] = BuildCurveSplineLut(pts);
                    }
                }
            }
        }
        return luts.Count > 0 ? new PsdAdjustmentSpec.Curves(luts) : null;
    }

    internal static int[] BuildCurveSplineLut(IReadOnlyList<(int InV, int OutV)> rawPoints)
    {
        var sorted = rawPoints.OrderBy(p => p.InV).ToList();
        var pts = new List<(double X, double Y)>(sorted.Count);
        foreach (var p in sorted)
        {
            if (pts.Count == 0 || p.InV > pts[^1].X)
                pts.Add((p.InV, p.OutV));
            else
                pts[^1] = (p.InV, p.OutV);
        }
        if (pts.Count == 0)
        {
            var id = new int[256];
            for (var i = 0; i < 256; i++) id[i] = i;
            return id;
        }
        if (pts.Count == 1)
        {
            var c = Math.Clamp(PsdMath.RoundToInt(pts[0].Y), 0, 255);
            var flat = new int[256];
            Array.Fill(flat, c);
            return flat;
        }

        var n = pts.Count;
        var dx = new double[n - 1];
        var dy = new double[n - 1];
        var m = new double[n - 1];
        for (var i = 0; i < n - 1; i++)
        {
            dx[i] = Math.Max(1e-6, pts[i + 1].X - pts[i].X);
            dy[i] = pts[i + 1].Y - pts[i].Y;
            m[i] = dy[i] / dx[i];
        }

        var c1 = new double[n];
        c1[0] = m[0];
        c1[n - 1] = m[n - 2];
        for (var i = 1; i < n - 1; i++)
        {
            if (m[i - 1] * m[i] <= 0.0)
                c1[i] = 0.0;
            else
            {
                var w1 = 2.0 * dx[i] + dx[i - 1];
                var w2 = dx[i] + 2.0 * dx[i - 1];
                c1[i] = (w1 + w2) / (w1 / m[i - 1] + w2 / m[i]);
            }
        }

        var lut = new int[256];
        var seg = 0;
        for (var xInt = 0; xInt <= 255; xInt++)
        {
            var x = (double)xInt;
            double y;
            if (x <= pts[0].X)
                y = pts[0].Y;
            else if (x >= pts[n - 1].X)
                y = pts[n - 1].Y;
            else
            {
                while (seg < n - 2 && x > pts[seg + 1].X) seg++;
                var h = dx[seg];
                var t = Math.Clamp((x - pts[seg].X) / h, 0.0, 1.0);
                var t2 = t * t;
                var t3 = t2 * t;
                var h00 = 2 * t3 - 3 * t2 + 1;
                var h10 = t3 - 2 * t2 + t;
                var h01 = -2 * t3 + 3 * t2;
                var h11 = t3 - t2;
                y = h00 * pts[seg].Y + h10 * h * c1[seg] + h01 * pts[seg + 1].Y + h11 * h * c1[seg + 1];
            }
            lut[xInt] = Math.Clamp(PsdMath.RoundToInt(y), 0, 255);
        }
        return lut;
    }

    private static PsdAdjustmentSpec.HueSaturation? ParseHue2(byte[] bytes)
    {
        if (bytes.Length < 16) return null;
        var pos = 0;
        var version = ReadUInt16(bytes, pos); pos += 2;
        if (version < 2) return null;
        var colorize = (bytes[pos++] & 0xFF) != 0;
        pos++; // pad
        var cH = ReadInt16(bytes, pos); pos += 2;
        var cS = ReadInt16(bytes, pos); pos += 2;
        var cL = ReadInt16(bytes, pos); pos += 2;
        var mH = ReadInt16(bytes, pos); pos += 2;
        var mS = ReadInt16(bytes, pos); pos += 2;
        var mL = ReadInt16(bytes, pos); pos += 2;

        var ranges = new List<HslRange>(6);
        for (var i = 0; i < 6 && pos + 14 <= bytes.Length; i++)
        {
            var r0 = ReadInt16(bytes, pos);
            var r1 = ReadInt16(bytes, pos + 2);
            var r2 = ReadInt16(bytes, pos + 4);
            var r3 = ReadInt16(bytes, pos + 6);
            var h = ReadInt16(bytes, pos + 8);
            var s = ReadInt16(bytes, pos + 10);
            var l = ReadInt16(bytes, pos + 12);
            pos += 14;
            ranges.Add(new HslRange(r0, r1, r2, r3, new HslTriplet(h, s, l)));
        }
        return new PsdAdjustmentSpec.HueSaturation(colorize, cH, cS, cL, new HslTriplet(mH, mS, mL), ranges);
    }

    private static PsdAdjustmentSpec.HueSaturation? ParseHueLegacy(byte[] bytes)
    {
        if (bytes.Length < 10) return null;
        var pos = 0;
        var version = ReadUInt16(bytes, pos); pos += 2;
        if (version < 1) return null;
        var colorize = (bytes[pos++] & 0xFF) != 0;
        pos++; // pad
        var cH = ReadInt16(bytes, pos); pos += 2;
        var cS = ReadInt16(bytes, pos); pos += 2;
        var cL = ReadInt16(bytes, pos); pos += 2;
        var mH = pos + 2 <= bytes.Length ? ReadInt16(bytes, pos) : 0; pos += 2;
        var mS = pos + 2 <= bytes.Length ? ReadInt16(bytes, pos) : 0; pos += 2;
        var mL = pos + 2 <= bytes.Length ? ReadInt16(bytes, pos) : 0; pos += 2;
        var ranges = new List<HslRange>(6);
        int[] centers = [0, 60, 120, 180, 240, 300];
        for (var i = 0; i < 6 && pos + 6 <= bytes.Length; i++)
        {
            var h = ReadInt16(bytes, pos);
            var s = ReadInt16(bytes, pos + 2);
            var l = ReadInt16(bytes, pos + 4);
            pos += 6;
            var c = centers[i];
            ranges.Add(new HslRange((c + 315) % 360, (c + 345) % 360, (c + 15) % 360, (c + 45) % 360, new HslTriplet(h, s, l)));
        }
        return new PsdAdjustmentSpec.HueSaturation(colorize, cH, cS, cL, new HslTriplet(mH, mS, mL), ranges);
    }

    private static PsdAdjustmentSpec.ColorBalance? ParseColorBalance(byte[] bytes)
    {
        if (bytes.Length < 20) return null;
        var pos = 0;
        var shadows = new int[3];
        var midtones = new int[3];
        var highlights = new int[3];
        for (var i = 0; i < 3; i++) { shadows[i] = ReadInt16(bytes, pos); pos += 2; }
        for (var i = 0; i < 3; i++) { midtones[i] = ReadInt16(bytes, pos); pos += 2; }
        for (var i = 0; i < 3; i++) { highlights[i] = ReadInt16(bytes, pos); pos += 2; }
        var preserveLum = ReadInt16(bytes, pos) != 0;
        return new PsdAdjustmentSpec.ColorBalance(shadows, midtones, highlights, preserveLum);
    }

    private static PsdAdjustmentSpec.SelectiveColor? ParseSelectiveColor(byte[] bytes)
    {
        if (bytes.Length < 4 + 80) return null;
        var pos = 2; // skip version
        var method = ReadInt16(bytes, pos); pos += 2;
        var plates = new List<SelectiveColorPlate>(9);
        for (var i = 0; i < 10 && pos + 8 <= bytes.Length; i++)
        {
            var c = ReadInt16(bytes, pos);
            var m = ReadInt16(bytes, pos + 2);
            var y = ReadInt16(bytes, pos + 4);
            var k = ReadInt16(bytes, pos + 6);
            pos += 8;
            if (i >= 1) plates.Add(new SelectiveColorPlate(c, m, y, k));
        }
        return new PsdAdjustmentSpec.SelectiveColor(IsAbsolute: method == 1, plates);
    }

    private static PsdAdjustmentSpec.PhotoFilter? ParsePhotoFilter(byte[] bytes, PsdColorConverter? colorConverter)
    {
        if (bytes.Length < 14) return null;
        var pos = 0;
        var version = ReadUInt16(bytes, pos); pos += 2;
        int colorSrgb;
        if (version == 3 && bytes.Length >= 19)
        {
            var l = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)) / 100.0f; pos += 4;
            var a = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)) / 100.0f; pos += 4;
            var b = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)) / 100.0f; pos += 4;
            colorSrgb = PsdColorConverter.CieLabD50ToSrgbInt(l, a, b);
        }
        else if (version == 2 && bytes.Length >= 17)
        {
            var cs = ReadUInt16(bytes, pos); pos += 2;
            var c0 = ReadUInt16(bytes, pos); pos += 2;
            var c1 = ReadUInt16(bytes, pos); pos += 2;
            var c2 = ReadUInt16(bytes, pos); pos += 2;
            var c3 = ReadUInt16(bytes, pos); pos += 2;
            colorSrgb = cs switch
            {
                7 => PsdColorConverter.CieLabD50ToSrgbInt(c0 / 100.0f, (c1 - 12800) / 100.0f, (c2 - 12800) / 100.0f),
                2 => colorConverter?.ConvertInkFractionsToSrgbInt(c0 / 65535f, c1 / 65535f, c2 / 65535f, c3 / 65535f)
                     ?? PsdColorConverter.FallbackCoatedCmykInkToSrgbInt(c0 / 65535f, c1 / 65535f, c2 / 65535f, c3 / 65535f),
                _ => (((c0 >> 8) & 0xFF) << 16) | (((c1 >> 8) & 0xFF) << 8) | ((c2 >> 8) & 0xFF)
            };
        }
        else
        {
            return null;
        }
        if (pos + 5 > bytes.Length) return null;
        var density = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)) / 100.0f, 0f, 1f);
        pos += 4;
        var preserveLum = bytes[pos] != 0;
        return new PsdAdjustmentSpec.PhotoFilter(colorSrgb, density, preserveLum);
    }

    private static PsdAdjustmentSpec.GradientMap? ParseGradientMap(byte[] bytes, PsdColorConverter? colorConverter)
    {
        if (bytes.Length < 16) return null;
        var pos = 0;
        var version = ReadUInt16(bytes, pos); pos += 2;
        if (version != 1 && version != 3) return null;
        var reversed = (bytes[pos++] & 0xFF) != 0;
        pos++; // dithered
        if (pos + 4 > bytes.Length) return null;
        var nameChars = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)), 0, 1024);
        pos += 4;
        var nameBytes = nameChars * 2;
        if (pos + nameBytes + 2 > bytes.Length) return null;
        pos += nameBytes;
        var stopCount = Math.Clamp((int)ReadInt16(bytes, pos), 0, 64); pos += 2;
        var colorStops = new List<GradientColorStop>(stopCount);
        for (var i = 0; i < stopCount && pos + 20 <= bytes.Length; i++)
        {
            var loc = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)) / 4096f, 0f, 1f);
            var mid = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos + 4, 4)) / 100f, 0.05f, 0.95f);
            var colorSpace = ReadUInt16(bytes, pos + 8);
            var c0 = ReadUInt16(bytes, pos + 10);
            var c1 = ReadUInt16(bytes, pos + 12);
            var c2 = ReadUInt16(bytes, pos + 14);
            var c3 = ReadUInt16(bytes, pos + 16);
            var colorType = ReadUInt16(bytes, pos + 18);
            pos += 20;

            int srgb;
            if (colorType == 1) srgb = 0x000000;
            else if (colorType == 2) srgb = 0xFFFFFF;
            else if (colorSpace == 2)
            {
                srgb = colorConverter?.ConvertInkFractionsToSrgbInt(c0 / 65535f, c1 / 65535f, c2 / 65535f, c3 / 65535f)
                    ?? PsdColorConverter.FallbackCoatedCmykInkToSrgbInt(c0 / 65535f, c1 / 65535f, c2 / 65535f, c3 / 65535f);
            }
            else
            {
                srgb = (Math.Clamp((c0 * 255 + 32768) / 65535, 0, 255) << 16) |
                       (Math.Clamp((c1 * 255 + 32768) / 65535, 0, 255) << 8) |
                       Math.Clamp((c2 * 255 + 32768) / 65535, 0, 255);
            }
            colorStops.Add(new GradientColorStop(loc, mid, srgb));
        }
        colorStops.Sort((a, b) => a.Location.CompareTo(b.Location));

        var tStops = new List<GradientOpacityStop>();
        if (pos + 2 <= bytes.Length)
        {
            var tCount = Math.Clamp((int)ReadInt16(bytes, pos), 0, 64);
            pos += 2;
            for (var i = 0; i < tCount && pos + 10 <= bytes.Length; i++)
            {
                var loc = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)) / 4096f, 0f, 1f);
                var mid = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos + 4, 4)) / 100f, 0.05f, 0.95f);
                var op = Math.Clamp(ReadUInt16(bytes, pos + 8) / 255f, 0f, 1f);
                pos += 10;
                tStops.Add(new GradientOpacityStop(loc, mid, op));
            }
        }
        tStops.Sort((a, b) => a.Location.CompareTo(b.Location));

        if (colorStops.Count == 0)
        {
            colorStops.Add(new GradientColorStop(0f, 0.5f, 0x000000));
            colorStops.Add(new GradientColorStop(1f, 0.5f, 0xFFFFFF));
        }
        if (tStops.Count == 0)
        {
            tStops.Add(new GradientOpacityStop(0f, 0.5f, 1f));
            tStops.Add(new GradientOpacityStop(1f, 0.5f, 1f));
        }

        var spec = new PsdGradientSpec(colorStops, tStops);
        return new PsdAdjustmentSpec.GradientMap(spec, reversed);
    }

    private static int ReadInt16(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(offset, 2));

    private static int ReadUInt16(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2));
}

internal static class PsdAdjustmentEngine
{
    public static int ApplyAdjustment(PsdAdjustmentSpec spec, int r, int g, int b) => spec switch
    {
        PsdAdjustmentSpec.Invert => ((255 - r) << 16) | ((255 - g) << 8) | (255 - b),
        PsdAdjustmentSpec.Posterize p => ApplyPosterize(p, r, g, b),
        PsdAdjustmentSpec.Threshold t => ((r * 77 + g * 150 + b * 29) >> 8) >= t.Level ? 0xFFFFFF : 0x000000,
        PsdAdjustmentSpec.BrightnessContrast bc => (bc.Lut[r] << 16) | (bc.Lut[g] << 8) | bc.Lut[b],
        PsdAdjustmentSpec.Levels lv => (lv.MasterLut[lv.Ch1Lut[r]] << 16) | (lv.MasterLut[lv.Ch2Lut[g]] << 8) | lv.MasterLut[lv.Ch3Lut[b]],
        PsdAdjustmentSpec.Curves cv => (cv.MasterLut[cv.Ch1Lut[r]] << 16) | (cv.MasterLut[cv.Ch2Lut[g]] << 8) | cv.MasterLut[cv.Ch3Lut[b]],
        PsdAdjustmentSpec.Exposure ex => (ex.Lut[r] << 16) | (ex.Lut[g] << 8) | ex.Lut[b],
        PsdAdjustmentSpec.HueSaturation hs => ApplyHueSaturation(hs, r, g, b),
        PsdAdjustmentSpec.ColorBalance cb => ApplyColorBalance(cb, r, g, b),
        PsdAdjustmentSpec.SelectiveColor sc => ApplySelectiveColor(sc, r, g, b),
        PsdAdjustmentSpec.Vibrance vb => ApplyVibrance(vb, r, g, b),
        PsdAdjustmentSpec.PhotoFilter pf => ApplyPhotoFilter(pf, r, g, b),
        PsdAdjustmentSpec.BlackAndWhite bw => ApplyBlackAndWhite(bw, r, g, b),
        PsdAdjustmentSpec.GradientMap gm => ApplyGradientMap(gm, r, g, b),
        PsdAdjustmentSpec.SolidColorFill sf => sf.ColorSrgb & 0x00FFFFFF,
        _ => (r << 16) | (g << 8) | b
    };

    private static int ApplyPosterize(PsdAdjustmentSpec.Posterize p, int r, int g, int b)
    {
        var n = Math.Clamp(p.LevelCount, 2, 255);
        var nr = Math.Clamp((r * n / 256) * 255 / (n - 1), 0, 255);
        var ng = Math.Clamp((g * n / 256) * 255 / (n - 1), 0, 255);
        var nb = Math.Clamp((b * n / 256) * 255 / (n - 1), 0, 255);
        return (nr << 16) | (ng << 8) | nb;
    }

    private static int ApplyGradientMap(PsdAdjustmentSpec.GradientMap gm, int r, int g, int b)
    {
        var lum = Math.Clamp((0.299f * r + 0.587f * g + 0.114f * b) / 255f, 0f, 1f);
        var t = gm.Reverse ? 1f - lum : lum;
        return gm.Gradient.Evaluate(t) & 0x00FFFFFF;
    }

    private static int ApplyHueSaturation(PsdAdjustmentSpec.HueSaturation spec, int r, int g, int b)
    {
        var rf = r / 255f;
        var gf = g / 255f;
        var bf = b / 255f;
        var (hDeg, s, l) = RgbToHsl(rf, gf, bf);

        if (spec.IsColorize)
        {
            var targetH = ((spec.ColorizeHue % 360) + 360) % 360;
            var targetS = Math.Clamp(spec.ColorizeSat / 100f, 0f, 1f);
            var outL = l;
            var lShift = spec.ColorizeLight / 100f;
            outL = lShift >= 0f ? outL + (1f - outL) * lShift : outL * (1f + lShift);
            return HslToSrgbInt(targetH, targetS, Math.Clamp(outL, 0f, 1f));
        }

        var dH = (float)spec.Master.Hue;
        var dS = spec.Master.Saturation / 100f;
        var dL = spec.Master.Lightness / 100f;

        if (s > 1e-4f)
        {
            foreach (var range in spec.Ranges)
            {
                var adj = range.Adjustment;
                if (adj.Hue == 0 && adj.Saturation == 0 && adj.Lightness == 0) continue;
                var w = ComputeHueRangeWeight(hDeg, range.FalloffLeft, range.CoreLeft, range.CoreRight, range.FalloffRight);
                if (w > 0f)
                {
                    dH += adj.Hue * w;
                    dS += (adj.Saturation / 100f) * w;
                    dL += (adj.Lightness / 100f) * w;
                }
            }
        }

        var outH = ((hDeg + dH) % 360f + 360f) % 360f;
        var outS = dS >= 0f
            ? (dS >= 0.999f ? (s > 0f ? 1f : 0f) : Math.Clamp(s / (1f - dS * 0.85f), 0f, 1f))
            : Math.Clamp(s * (1f + dS), 0f, 1f);

        var (nr, ng, nb) = HslToRgbFloat(outH, outS, l);
        var lClamped = Math.Clamp(dL, -1f, 1f);
        if (lClamped > 0f)
        {
            nr += (1f - nr) * lClamped;
            ng += (1f - ng) * lClamped;
            nb += (1f - nb) * lClamped;
        }
        else if (lClamped < 0f)
        {
            var scale = 1f + lClamped;
            nr *= scale;
            ng *= scale;
            nb *= scale;
        }
        return (Math.Clamp(PsdMath.RoundToInt(nr * 255f), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(ng * 255f), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(nb * 255f), 0, 255);
    }

    private static float ComputeHueRangeWeight(float h, float fLeft, float cLeft, float cRight, float fRight)
    {
        static bool InInterval(float x, float a, float b)
        {
            var span = ((b - a) % 360f + 360f) % 360f;
            var dist = ((x - a) % 360f + 360f) % 360f;
            return dist <= span;
        }
        if (InInterval(h, cLeft, cRight)) return 1f;
        if (InInterval(h, fLeft, cLeft))
        {
            var span = ((cLeft - fLeft) % 360f + 360f) % 360f;
            var dist = ((h - fLeft) % 360f + 360f) % 360f;
            return span <= 1e-4f ? 1f : Math.Clamp(dist / span, 0f, 1f);
        }
        if (InInterval(h, cRight, fRight))
        {
            var span = ((fRight - cRight) % 360f + 360f) % 360f;
            var dist = ((h - cRight) % 360f + 360f) % 360f;
            return span <= 1e-4f ? 1f : Math.Clamp(1f - dist / span, 0f, 1f);
        }
        return 0f;
    }

    private static int ApplyColorBalance(PsdAdjustmentSpec.ColorBalance spec, int r, int g, int b)
    {
        var rf = r / 255f;
        var gf = g / 255f;
        var bf = b / 255f;
        var lum = (MathF.Max(rf, MathF.Max(gf, bf)) + MathF.Min(rf, MathF.Min(gf, bf))) * 0.5f;

        const float a = 0.25f;
        const float bW = 0.333f;
        const float scale = 0.7f;
        var wShadows = Math.Clamp((lum - bW) / -a + 0.5f, 0f, 1f) * scale;
        var wMidtones = Math.Clamp((lum - bW) / a + 0.5f, 0f, 1f) * Math.Clamp((lum + bW - 1f) / -a + 0.5f, 0f, 1f) * scale;
        var wHighlights = Math.Clamp((lum + bW - 1f) / a + 0.5f, 0f, 1f) * scale;

        float Shift(float v, int chIdx)
        {
            var d = (spec.Shadows[chIdx] * wShadows + spec.Midtones[chIdx] * wMidtones + spec.Highlights[chIdx] * wHighlights) / 100f;
            return Math.Clamp(v + d * 0.45f, 0f, 1f);
        }

        var nr = Shift(rf, 0);
        var ng = Shift(gf, 1);
        var nb = Shift(bf, 2);

        if (spec.PreserveLuminosity)
        {
            var targetL = 0.299f * rf + 0.587f * gf + 0.114f * bf;
            (nr, ng, nb) = SetLumClip(nr, ng, nb, targetL);
        }
        return (Math.Clamp(PsdMath.RoundToInt(nr * 255f), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(ng * 255f), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(nb * 255f), 0, 255);
    }

    private static int ApplySelectiveColor(PsdAdjustmentSpec.SelectiveColor spec, int r, int g, int b)
    {
        var rf = r / 255f;
        var gf = g / 255f;
        var bf = b / 255f;
        var maxC = MathF.Max(rf, MathF.Max(gf, bf));
        var minC = MathF.Min(rf, MathF.Min(gf, bf));
        var midC = rf + gf + bf - maxC - minC;

        var w = new float[9];
        var primary = maxC - midC;
        var secondary = midC - minC;

        if (primary > 0f)
        {
            if (maxC == rf) w[0] = primary;
            else if (maxC == gf) w[2] = primary;
            else w[4] = primary;
        }
        if (secondary > 0f)
        {
            if (minC == bf) w[1] = secondary;
            else if (minC == rf) w[3] = secondary;
            else w[5] = secondary;
        }
        w[6] = Math.Clamp((minC - 0.5f) * 2f, 0f, 1f);
        w[8] = Math.Clamp((0.5f - maxC) * 2f, 0f, 1f);
        w[7] = Math.Clamp(1f - MathF.Abs(maxC - 0.5f) - MathF.Abs(minC - 0.5f), 0f, 1f);

        float dR = 0f, dG = 0f, dB = 0f;
        var cOld = 1f - rf;
        var mOld = 1f - gf;
        var yOld = 1f - bf;
        var kOld = 1f - maxC;

        var count = Math.Min(9, spec.Plates.Count);
        for (var i = 0; i < count; i++)
        {
            var weight = w[i];
            if (weight <= 1e-5f) continue;
            var p = spec.Plates[i];
            if (p.CyanDelta == 0 && p.MagentaDelta == 0 && p.YellowDelta == 0 && p.BlackDelta == 0) continue;

            var dc = p.CyanDelta / 100f;
            var dm = p.MagentaDelta / 100f;
            var dy = p.YellowDelta / 100f;
            var dk = p.BlackDelta / 100f;

            if (spec.IsAbsolute)
            {
                dR -= (dc + dk * (1f - cOld)) * weight;
                dG -= (dm + dk * (1f - mOld)) * weight;
                dB -= (dy + dk * (1f - yOld)) * weight;
            }
            else
            {
                var rc = dc * cOld;
                var rm = dm * mOld;
                var ry = dy * yOld;
                var rk = dk * kOld;
                dR -= (rc + rk) * weight;
                dG -= (rm + rk) * weight;
                dB -= (ry + rk) * weight;
            }
        }

        var nr = Math.Clamp(PsdMath.RoundToInt(Math.Clamp(rf + dR, 0f, 1f) * 255f), 0, 255);
        var ng = Math.Clamp(PsdMath.RoundToInt(Math.Clamp(gf + dG, 0f, 1f) * 255f), 0, 255);
        var nb = Math.Clamp(PsdMath.RoundToInt(Math.Clamp(bf + dB, 0f, 1f) * 255f), 0, 255);
        return (nr << 16) | (ng << 8) | nb;
    }

    private static int ApplyVibrance(PsdAdjustmentSpec.Vibrance spec, int r, int g, int b)
    {
        var rf = r / 255f;
        var gf = g / 255f;
        var bf = b / 255f;
        var maxC = MathF.Max(rf, MathF.Max(gf, bf));
        var minC = MathF.Min(rf, MathF.Min(gf, bf));

        if (spec.VibranceAmt != 0)
        {
            var satSpan = maxC - minC;
            var amt = (spec.VibranceAmt / 100f) * (1f - satSpan);
            var skinFactor = rf > gf && gf > bf ? 0.65f : 1f;
            var lum = 0.299f * rf + 0.587f * gf + 0.114f * bf;
            var vGain = MathF.Max(0f, 1f + amt * skinFactor * 0.85f);
            rf = Math.Clamp(lum + (rf - lum) * vGain, 0f, 1f);
            gf = Math.Clamp(lum + (gf - lum) * vGain, 0f, 1f);
            bf = Math.Clamp(lum + (bf - lum) * vGain, 0f, 1f);
        }

        if (spec.Saturation != 0)
        {
            var (h, s, l) = RgbToHsl(rf, gf, bf);
            var dS = spec.Saturation / 100f;
            var newS = dS >= 0f
                ? Math.Clamp(s / MathF.Max(0.05f, 1f - dS * 0.8f), 0f, 1f)
                : Math.Clamp(s * (1f + dS), 0f, 1f);
            (rf, gf, bf) = HslToRgbFloat(h, newS, l);
        }

        return (Math.Clamp(PsdMath.RoundToInt(rf * 255f), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(gf * 255f), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(bf * 255f), 0, 255);
    }

    private static int ApplyPhotoFilter(PsdAdjustmentSpec.PhotoFilter spec, int r, int g, int b)
    {
        var rf = r / 255f;
        var gf = g / 255f;
        var bf = b / 255f;
        var fr = ((spec.ColorSrgb >> 16) & 0xFF) / 255f;
        var fg = ((spec.ColorSrgb >> 8) & 0xFF) / 255f;
        var fb = (spec.ColorSrgb & 0xFF) / 255f;
        var d = Math.Clamp(spec.Density, 0f, 1f);

        var nr = rf * (1f - d + d * fr);
        var ng = gf * (1f - d + d * fg);
        var nb = bf * (1f - d + d * fb);

        if (spec.PreserveLuminosity)
        {
            var targetL = 0.299f * rf + 0.587f * gf + 0.114f * bf;
            (nr, ng, nb) = SetLumClip(nr, ng, nb, targetL);
        }
        return (Math.Clamp(PsdMath.RoundToInt(nr * 255f), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(ng * 255f), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(nb * 255f), 0, 255);
    }

    private static int ApplyBlackAndWhite(PsdAdjustmentSpec.BlackAndWhite spec, int r, int g, int b)
    {
        var rf = r / 255f;
        var gf = g / 255f;
        var bf = b / 255f;
        var maxC = MathF.Max(rf, MathF.Max(gf, bf));
        var minC = MathF.Min(rf, MathF.Min(gf, bf));
        var midC = rf + gf + bf - maxC - minC;

        var wPrimary = maxC == rf ? spec.Reds / 100f : maxC == gf ? spec.Greens / 100f : spec.Blues / 100f;
        var wSecondary = minC == bf ? spec.Yellows / 100f : minC == rf ? spec.Cyans / 100f : spec.Magentas / 100f;
        var gray = Math.Clamp(minC + (midC - minC) * wSecondary + (maxC - midC) * wPrimary, 0f, 1f);

        if (!spec.UseTint)
        {
            var v = Math.Clamp(PsdMath.RoundToInt(gray * 255f), 0, 255);
            return (v << 16) | (v << 8) | v;
        }

        var tr = ((spec.TintColorSrgb >> 16) & 0xFF) / 255f;
        var tg = ((spec.TintColorSrgb >> 8) & 0xFF) / 255f;
        var tb = (spec.TintColorSrgb & 0xFF) / 255f;
        var (pr, pg, pb) = SetLumClip(tr, tg, tb, gray);
        return (Math.Clamp(PsdMath.RoundToInt(pr * 255f), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(pg * 255f), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(pb * 255f), 0, 255);
    }

    internal static (float H, float S, float L) RgbToHsl(float r, float g, float b)
    {
        var maxC = MathF.Max(r, MathF.Max(g, b));
        var minC = MathF.Min(r, MathF.Min(g, b));
        var l = (maxC + minC) * 0.5f;
        var d = maxC - minC;
        if (d < 1e-6f) return (0f, 0f, l);
        var s = l > 0.5f ? d / (2f - maxC - minC) : d / (maxC + minC);
        float h;
        if (maxC == r) h = (g - b) / d + (g < b ? 6f : 0f);
        else if (maxC == g) h = (b - r) / d + 2f;
        else h = (r - g) / d + 4f;
        h *= 60f;
        return (h, Math.Clamp(s, 0f, 1f), Math.Clamp(l, 0f, 1f));
    }

    internal static (float R, float G, float B) HslToRgbFloat(float hDeg, float s, float l)
    {
        if (s <= 1e-5f) return (l, l, l);
        var h = ((hDeg % 360f) + 360f) % 360f / 360f;
        var q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        var p = 2f * l - q;
        float HueToChannel(float tRaw)
        {
            var t = tRaw;
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 0.5f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }
        return (HueToChannel(h + 1f / 3f), HueToChannel(h), HueToChannel(h - 1f / 3f));
    }

    private static int HslToSrgbInt(float hDeg, float s, float l)
    {
        var (r, g, b) = HslToRgbFloat(hDeg, s, l);
        return (Math.Clamp(PsdMath.RoundToInt(r * 255f), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(g * 255f), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(b * 255f), 0, 255);
    }

    /// <summary>Adobe PDF/PSD SetLum + ClipColor (BT.601 luminosity coefficients 0.3, 0.59, 0.11).</summary>
    internal static (float R, float G, float B) SetLumClip(float r, float g, float b, float targetL)
    {
        var curL = 0.3f * r + 0.59f * g + 0.11f * b;
        var d = targetL - curL;
        var nr = r + d;
        var ng = g + d;
        var nb = b + d;
        var l = 0.3f * nr + 0.59f * ng + 0.11f * nb;
        var n = MathF.Min(nr, MathF.Min(ng, nb));
        var x = MathF.Max(nr, MathF.Max(ng, nb));
        if (n < 0f && (l - n) > 1e-6f)
        {
            nr = l + (nr - l) * l / (l - n);
            ng = l + (ng - l) * l / (l - n);
            nb = l + (nb - l) * l / (l - n);
        }
        if (x > 1f && (x - l) > 1e-6f)
        {
            nr = l + (nr - l) * (1f - l) / (x - l);
            ng = l + (ng - l) * (1f - l) / (x - l);
            nb = l + (nb - l) * (1f - l) / (x - l);
        }
        return (Math.Clamp(nr, 0f, 1f), Math.Clamp(ng, 0f, 1f), Math.Clamp(nb, 0f, 1f));
    }
}
