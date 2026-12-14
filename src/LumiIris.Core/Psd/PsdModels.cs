using System;
using System.Collections.Generic;
using LumiIris.Core.Models;

namespace LumiIris.Core.Psd;

public enum PsdColorMode
{
    Bitmap = 0,
    Grayscale = 1,
    Indexed = 2,
    Rgb = 3,
    Cmyk = 4,
    Multichannel = 7,
    Duotone = 8,
    Lab = 9,
    Unknown = -1
}

public static class PsdColorModeExtensions
{
    public static PsdColorMode FromCode(int code) => Enum.IsDefined(typeof(PsdColorMode), code)
        ? (PsdColorMode)code
        : PsdColorMode.Unknown;
}

public sealed record PsdHeader(
    bool IsPsb,
    int Channels,
    int Height,
    int Width,
    int Depth,
    PsdColorMode ColorMode,
    int ResolutionDpi = 300,
    double HorizontalPpi = 0,
    double VerticalPpi = 0
)
{
    public double EffectiveHorizontalPpi => HorizontalPpi > 1.0 ? HorizontalPpi : Math.Max(1, ResolutionDpi);
    public double EffectiveVerticalPpi => VerticalPpi > 1.0 ? VerticalPpi : EffectiveHorizontalPpi;
}

public sealed record ChannelFileSlice(
    int ChannelId,
    long FileOffset,
    long DataLength
);

public sealed record ParsedPsdLayer(
    PsdLayerNode Node,
    int SectionDividerType,
    IReadOnlyList<ChannelFileSlice> ChannelSlices,
    PsdLayerExtras? RawExtras = null
)
{
    private static readonly PsdLayerExtras DefaultExtras = new();
    public PsdLayerExtras Extras => RawExtras ?? DefaultExtras;
}

public sealed record ParsedPsdDocument(
    PsdHeader Header,
    byte[] PaletteBytes,
    IReadOnlyList<ParsedPsdLayer> LayersTopToBottom,
    long MergedImageFileOffset,
    bool HasMergedImage,
    bool HasMergedTransparency = false,
    byte[]? IccProfileBytes = null,
    int IndexedTransparentIndex = -1,
    PsdColorConverter? RawColorConverter = null
)
{
    public byte[] EffectiveIccProfileBytes => IccProfileBytes ?? Array.Empty<byte>();
    public PsdColorConverter ColorConverter => RawColorConverter ?? PsdColorConverter.Identity(Header.ColorMode);
}

public sealed record DecodedRaster(
    int Width,
    int Height,
    int[] ArgbPixels
);

public sealed record DetectedColorVariantLayer(
    string LayerId,
    string Name,
    int SwatchArgb,
    float AverageHueDeg,
    float ChromaScore
);

public sealed record PsdColorVariantsAnalysis(
    IReadOnlyList<DetectedColorVariantLayer> Variants,
    string? ParentGroupName = null
);

public enum EyeSheetTopology
{
    SINGLE_OR_EMPTY,
    ONE_PAIR_SYMMETRIC,
    ONE_PAIR_ASYMMETRIC,
    TWO_PAIRS_IDENTICAL,
    TWO_PAIRS_DISTINCT,
    MULTI_EYE_GRID
}

public sealed record DetectedEyeRegion(
    int Index,
    int BoundsLeft,
    int BoundsTop,
    int BoundsRight,
    int BoundsBottom,
    int CropLeft,
    int CropTop,
    int CropSize,
    float CenterX,
    float CenterY,
    int AreaPixels,
    int RowIndex,
    int ColIndex,
    int CropWidth = 0,
    int CropHeight = 0
)
{
    public int EffectiveCropWidth => CropWidth > 0 ? CropWidth : CropSize;
    public int EffectiveCropHeight => CropHeight > 0 ? CropHeight : CropSize;
}

public sealed record EyeAutoSplitPlan(
    int SourceWidth,
    int SourceHeight,
    EyeSheetTopology Topology,
    IReadOnlyList<DetectedEyeRegion> Regions,
    IReadOnlyList<int> RecommendedIndices,
    IReadOnlyList<int> PairRepresentativeIndices,
    IReadOnlyList<int> AllIndices,
    IReadOnlyList<(int Left, int Right)> PairGroups,
    IReadOnlyList<(int Left, int Right)> DedupedPairGroups,
    string SummaryTitle,
    string SummaryDetail,
    IReadOnlyList<int>? PairColorFamilyIndices = null,
    IReadOnlyList<int>? PairSwatchArgbs = null
);
