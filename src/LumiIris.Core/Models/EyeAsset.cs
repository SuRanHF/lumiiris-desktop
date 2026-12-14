using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LumiIris.Core.Models;

public enum EyeSourceType
{
    IMAGE,
    PSD_COMPOSITE,
    PSD_LAYER_COMPOSE,
    PSD_EXTRACTED_ITEM,
    DERIVED_COLOR_VARIANT
}

public sealed record PsdLayerNode(
    string Id,
    string Name,
    int Depth,
    bool IsGroup,
    bool Visible,
    float Opacity,
    string BlendKey,
    int BoundsLeft,
    int BoundsTop,
    int BoundsRight,
    int BoundsBottom,
    string? ParentGroupId = null
);

public sealed record ColorAdjustment(
    float HueShiftDeg = 0f,
    float Saturation = 1f,
    float Brightness = 0f,
    float Contrast = 1f
)
{
    [JsonIgnore]
    public bool IsIdentity =>
        HueShiftDeg == 0f && Saturation == 1f && Brightness == 0f && Contrast == 1f;
}

public sealed record WhiteBgRemovalConfig(
    bool Enabled = false,
    float Threshold = 0.90f,
    float Feather = 0.08f
);

public sealed record OverlayConfig(
    string? OverlayId = null,
    float Opacity = 0.85f
);

public sealed record EyeAsset(
    string Id,
    string Name,
    string Code = "#01",
    EyeSourceType SourceType = EyeSourceType.IMAGE,
    string LocalBitmapPath = "",
    string? PairedRightBitmapPath = null,
    string? PsdSourcePath = null,
    string? PsdGroupId = null,
    IReadOnlyList<PsdLayerNode>? PsdLayers = null,
    int OriginalWidthPx = 1000,
    int OriginalHeightPx = 1000,
    float NominalDiameterMm = 14.0f,
    float VerticalContentRatio = 1.0f,
    float TargetWidthMm = 14.0f,
    float TargetHeightMm = 14.0f,
    bool LockAspectRatio = true,
    float IrisRatio = 0.52f,
    float RotationDeg = 0f,
    bool MirrorHorizontal = false,
    int DesiredCount = 4,
    ColorAdjustment? ColorAdjustment = null,
    WhiteBgRemovalConfig? WhiteBgRemoval = null,
    bool CircularCrop = false,
    OverlayConfig? Overlay = null,
    float SourceDpi = 0f,
    string? ImportGroupId = null,
    string? ImportGroupName = null,
    bool Enabled = true,
    bool? EyeBaseEnabledOverride = null,
    float? EyeBaseDiameterMmOverride = null,
    int LayoutWeightDelta = 0,
    string? ColorFamilyId = null,
    string? ColorFamilyName = null,
    string? ColorFamilyHex = null,
    string? SourceIccProfilePath = null,
    int GroupLayoutWeightDelta = 0
)
{
    public const int MinLayoutWeightDelta = -4;
    public const int MaxLayoutWeightDelta = 10;

    [JsonIgnore] public bool HasColorFamily => !string.IsNullOrWhiteSpace(ColorFamilyId);

    [JsonIgnore] public IReadOnlyList<PsdLayerNode> EffectivePsdLayers => PsdLayers ?? Array.Empty<PsdLayerNode>();
    [JsonIgnore] public ColorAdjustment EffectiveColorAdjustment => ColorAdjustment ?? new ColorAdjustment();
    [JsonIgnore] public WhiteBgRemovalConfig EffectiveWhiteBgRemoval => WhiteBgRemoval ?? new WhiteBgRemovalConfig();
    [JsonIgnore] public OverlayConfig EffectiveOverlay => Overlay ?? new OverlayConfig();

    [JsonIgnore]
    public int ClampedLayoutWeightDelta => Math.Clamp(LayoutWeightDelta, MinLayoutWeightDelta, MaxLayoutWeightDelta);

    [JsonIgnore]
    public double EffectiveLayoutWeight => ClampedLayoutWeightDelta >= 0
        ? 1.0 + 0.25 * ClampedLayoutWeightDelta
        : 1.0 + 0.20 * ClampedLayoutWeightDelta;

    [JsonIgnore]
    public int ClampedGroupLayoutWeightDelta => Math.Clamp(GroupLayoutWeightDelta, MinLayoutWeightDelta, MaxLayoutWeightDelta);

    [JsonIgnore]
    public double EffectiveGroupLayoutWeight => ClampedGroupLayoutWeightDelta >= 0
        ? 1.0 + 0.25 * ClampedGroupLayoutWeightDelta
        : 1.0 + 0.20 * ClampedGroupLayoutWeightDelta;

    public bool IsEyeBaseActive(EyeBaseConfig globalBase) =>
        EyeBaseEnabledOverride ?? globalBase.Enabled;

    public float EffectiveEyeBaseDiameterMm(EyeBaseConfig globalBase) =>
        Math.Clamp(EyeBaseDiameterMmOverride ?? globalBase.DefaultDiameterMm, 2f, 200f);

    [JsonIgnore]
    public string EffectiveImportGroupId => !string.IsNullOrWhiteSpace(ImportGroupId)
        ? ImportGroupId!
        : (!string.IsNullOrWhiteSpace(PsdGroupId) ? $"psd_{PsdGroupId}" : "igrp_default");

    [JsonIgnore]
    public string EffectiveImportGroupName => !string.IsNullOrWhiteSpace(ImportGroupName)
        ? ImportGroupName!
        : "默认素材组";

    [JsonIgnore]
    public float OriginalPhysicalHeightMm => Math.Clamp(
        (float)(Math.Max(1, OriginalHeightPx) * 25.4 / (SourceDpi > 1f ? SourceDpi : 300f)) * Math.Clamp(VerticalContentRatio, 0.25f, 1.0f),
        1f, 200f);

    [JsonIgnore]
    public bool IsPairedAsset => !string.IsNullOrWhiteSpace(PairedRightBitmapPath);

    public string BitmapPathFor(bool isRightEyeInPair) =>
        isRightEyeInPair && !string.IsNullOrWhiteSpace(PairedRightBitmapPath)
            ? PairedRightBitmapPath!
            : LocalBitmapPath;
}

public static class EyeMetrics
{
    public static EyeAsset ApplyCalibratedVerticalDiameter(EyeAsset asset, float verticalHeightMm)
    {
        var safeMm = Math.Clamp(verticalHeightMm, 1f, 200f);
        var ratio = Math.Clamp(asset.VerticalContentRatio, 0.25f, 1.0f);
        var canvasH = Math.Clamp(safeMm / ratio, 1f, 400f);
        var aspect = asset.OriginalWidthPx > 0 && asset.OriginalHeightPx > 0
            ? (float)asset.OriginalWidthPx / asset.OriginalHeightPx
            : 1f;
        var canvasW = asset.LockAspectRatio
            ? Math.Clamp(canvasH * aspect, 1f, 400f)
            : asset.TargetWidthMm;
        return asset with
        {
            NominalDiameterMm = safeMm,
            TargetWidthMm = canvasW,
            TargetHeightMm = canvasH
        };
    }

    public static EyeAsset ApplyOriginalPhysicalSize(EyeAsset asset, double ppiX = 0, double ppiY = 0)
    {
        var effX = ppiX > 1.0 ? ppiX : (asset.SourceDpi > 1f ? asset.SourceDpi : 300.0);
        var effY = ppiY > 1.0 ? ppiY : effX;
        var canvasW = Math.Clamp((float)(Math.Max(1, asset.OriginalWidthPx) * 25.4 / effX), 1f, 300f);
        var canvasH = Math.Clamp((float)(Math.Max(1, asset.OriginalHeightPx) * 25.4 / effY), 1f, 300f);
        var ratio = Math.Clamp(asset.VerticalContentRatio, 0.25f, 1.0f);
        var nominalMm = Math.Clamp(canvasH * ratio, 1f, 200f);
        return asset with
        {
            SourceDpi = (float)Math.Round(effY, 2),
            NominalDiameterMm = nominalMm,
            TargetWidthMm = canvasW,
            TargetHeightMm = canvasH
        };
    }
}

public sealed record ColorVariantPreset(
    string Name,
    float HueShiftDeg,
    float Saturation = 1f,
    float Brightness = 0f
);

public static class CuratedBjdColorVariants
{
    public static readonly IReadOnlyList<ColorVariantPreset> Presets = new ColorVariantPreset[]
    {
        new("樱花粉", -45f, 1.1f, 0.04f),
        new("冰海蓝", 165f, 1.08f, 0.02f),
        new("琥珀金", 32f, 1.15f, 0.03f),
        new("紫罗兰", -110f, 1.05f, 0f),
        new("翡翠绿", 110f, 1.1f, -0.02f),
        new("薄荷青", 138f, 1.02f, 0.05f),
        new("酒红魅", -15f, 1.2f, -0.04f),
        new("冷烟灰", 0f, 0.25f, 0.04f)
    };
}
