using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using LumiIris.Core.Models;

namespace LumiIris.Core.Psd;

internal interface IPsdPixelSession : IDisposable
{
    IPsdLayerPixelSource AsCompositorSource();
    DecodedRaster? DecodeMergedComposite(int maxOutputDimension = 1600);
}

/// <summary>
/// Streaming big-endian PSD &amp; PSB binary parser supporting UTF-16BE Unicode (<c>'luni'</c>) layer names,
/// nested folder hierarchies &amp; Pass-Through/Isolated group blend keys (<c>'lsct'</c>/<c>'lsdk'</c>),
/// fill opacity (<c>'iOpa'</c>), clipping masks, layer masks (<c>-2</c>/<c>-3</c>), adjustment/fill layers,
/// layer effects (<c>'lfx2'</c>/<c>'lmfx'</c>), ICC profiles (<c>0x040F</c>), Indexed transparency (<c>0x0417</c>),
/// <c>Lr16</c>/<c>Lr32</c> global layer blocks, and 8/16/32-bit Raw, PackBits RLE, ZIP, and ZIP+Horizontal-Prediction channels.
/// </summary>
public sealed class PsdBinaryParser
{
    private static readonly HashSet<string> LongPsbKeys = new(StringComparer.Ordinal)
    {
        "LMsk", "Lr16", "Lr32", "Layr", "Mt16", "Mt32", "Mtrn", "Alph", "FMsk", "lnk2", "FEid", "FXid", "PxSD"
    };

    private static readonly HashSet<string> AdjustmentKeys = new(StringComparer.Ordinal)
    {
        "SoCo", "GdFl", "nvrt", "post", "thrs", "brit", "CgEd",
        "levl", "curv", "hue2", "hue ", "blnc", "selc",
        "vibA", "expA", "phfl", "blwh", "grdm"
    };

    public ParsedPsdDocument ParseMetadata(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ParseMetadataFromSource(new StreamBinarySource(fs));
    }

    public ParsedPsdDocument ParseMetadata(byte[] bytes) =>
        ParseMetadataFromSource(new ByteArrayBinarySource(bytes));

    public ParsedPsdDocument ParseMetadata(Stream stream) =>
        ParseMetadataFromSource(new StreamBinarySource(stream));

    internal IPsdPixelSession OpenPixelSession(string filePath, ParsedPsdDocument doc)
    {
        var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new SourcePixelSession(doc, new StreamBinarySource(fs), fs);
    }

    internal IPsdPixelSession OpenPixelSession(byte[] bytes, ParsedPsdDocument doc) =>
        new SourcePixelSession(doc, new ByteArrayBinarySource(bytes), null);

    public DecodedRaster? DecodeMergedComposite(string filePath, ParsedPsdDocument doc, int maxOutputDimension = 1600)
    {
        if (!doc.HasMergedImage) return null;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var src = new StreamBinarySource(fs);
        src.Seek(doc.MergedImageFileOffset);
        return ReadMergedImageStreaming(src, doc, maxOutputDimension);
    }

    public DecodedRaster? DecodeMergedComposite(byte[] bytes, ParsedPsdDocument doc, int maxOutputDimension = 1600)
    {
        if (!doc.HasMergedImage) return null;
        var src = new ByteArrayBinarySource(bytes);
        src.Seek(doc.MergedImageFileOffset);
        return ReadMergedImageStreaming(src, doc, maxOutputDimension);
    }

    public DecodedRaster? DecodeLayerRaster(string filePath, ParsedPsdDocument doc, ParsedPsdLayer layer, int maxOutputDimension = 1400)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return DecodeLayerRasterFromSource(new StreamBinarySource(fs), doc, layer, maxOutputDimension);
    }

    public DecodedRaster? DecodeLayerRaster(Stream stream, ParsedPsdDocument doc, ParsedPsdLayer layer, int maxOutputDimension = 1400) =>
        DecodeLayerRasterFromSource(new StreamBinarySource(stream), doc, layer, maxOutputDimension);

    public DecodedRaster? DecodeLayerRaster(byte[] bytes, ParsedPsdDocument doc, ParsedPsdLayer layer, int maxOutputDimension = 1400) =>
        DecodeLayerRasterFromSource(new ByteArrayBinarySource(bytes), doc, layer, maxOutputDimension);

    private static ParsedPsdDocument ParseMetadataFromSource(IBinarySource src)
    {
        src.Seek(0);
        var sig = src.ReadAscii(4);
        if (sig != "8BPS") throw new InvalidDataException($"无效的 PSD 文件头标识: {sig}");
        var version = src.ReadUInt16();
        if (version != 1 && version != 2) throw new InvalidDataException($"不支持的 PSD 版本: {version}");
        var isPsb = version == 2;
        src.Skip(6);

        var channels = src.ReadUInt16();
        var height = (int)src.ReadUInt32();
        var width = (int)src.ReadUInt32();
        var depth = src.ReadUInt16();
        var colorMode = PsdColorModeExtensions.FromCode(src.ReadUInt16());

        if (width <= 0 || height <= 0) throw new InvalidDataException($"PSD 画布尺寸无效: {width}x{height}");
        if (depth is not (8 or 16 or 32)) throw new InvalidDataException($"暂仅支持 8-bit / 16-bit / 32-bit PSD（当前为 {depth}-bit）");

        var colorDataLen = src.ReadUInt32();
        byte[] paletteBytes;
        if (colorMode == PsdColorMode.Indexed && colorDataLen is >= 1 and <= 4096)
        {
            paletteBytes = src.ReadBytes((int)colorDataLen);
        }
        else
        {
            src.Skip(colorDataLen);
            paletteBytes = Array.Empty<byte>();
        }

        var resourcesLen = src.ReadUInt32();
        var resourcesEnd = Math.Min(src.Length, src.Position + resourcesLen);
        var dpi = 300;
        var horizontalPpi = 0.0;
        var verticalPpi = 0.0;
        var iccBytes = Array.Empty<byte>();
        var indexedTransIdx = -1;

        while (src.Position + 8 <= resourcesEnd)
        {
            var resSig = src.ReadAscii(4);
            if (resSig != "8BIM") break;
            var resId = src.ReadUInt16();
            var pascalLen = src.ReadUInt8();
            var namePad = ((1 + pascalLen) % 2 != 0) ? 1 : 0;
            src.Skip(pascalLen + namePad);
            if (src.Position + 4 > resourcesEnd) break;
            var blockSize = src.ReadUInt32();
            var blockStart = src.Position;
            var safeAvail = Math.Min(blockSize, Math.Max(0, resourcesEnd - blockStart));

            switch (resId)
            {
                case 0x03ED when safeAvail >= 16:
                {
                    var hResFixed = src.ReadUInt32();
                    src.Skip(4);
                    var vResFixed = src.ReadUInt32();
                    var hPpi = hResFixed / 65536.0;
                    var vPpi = vResFixed / 65536.0;
                    if (hPpi is >= 18.0 and <= 9600.0)
                    {
                        dpi = (int)Math.Round(hPpi);
                        horizontalPpi = hPpi;
                        verticalPpi = (vPpi is >= 18.0 and <= 9600.0) ? vPpi : hPpi;
                    }
                    break;
                }
                case 0x040F when safeAvail is >= 132 and <= 8L * 1024L * 1024L:
                {
                    iccBytes = src.ReadBytes((int)safeAvail);
                    break;
                }
                case 0x0417 when safeAvail >= 2:
                {
                    indexedTransIdx = src.ReadUInt16();
                    break;
                }
            }

            var paddedBlockSize = (blockSize % 2 != 0) ? blockSize + 1 : blockSize;
            src.Seek(Math.Min(resourcesEnd, blockStart + paddedBlockSize));
        }
        src.Seek(resourcesEnd);

        var header = new PsdHeader(isPsb, channels, height, width, depth, colorMode, dpi, horizontalPpi, verticalPpi);
        var colorConverter = PsdColorConverter.FromIccProfile(colorMode, iccBytes);

        // Section 4: Layer & Mask Information
        var layerMaskTotalLen = isPsb ? src.ReadUInt64() : src.ReadUInt32();
        var layerMaskEnd = Math.Min(src.Length, src.Position + layerMaskTotalLen);
        var parsedLayersBottomToTop = new List<ParsedPsdLayer>();
        var hasMergedTransparency = false;

        if (layerMaskTotalLen > 0 && src.Position < layerMaskEnd)
        {
            var layerInfoLen = isPsb ? src.ReadUInt64() : src.ReadUInt32();
            var layerInfoStart = src.Position;
            var layerInfoEnd = Math.Min(layerMaskEnd, layerInfoStart + layerInfoLen);
            if (layerInfoLen > 0 && src.Position + 2 <= layerInfoEnd)
            {
                var (rawCount, list) = ReadCountedLayerInfo(src, isPsb, layerInfoEnd, colorConverter);
                hasMergedTransparency = rawCount < 0;
                parsedLayersBottomToTop.AddRange(list);
            }
            src.Seek(layerInfoEnd);

            // Global Layer Mask Info
            if (src.Position + 4 <= layerMaskEnd)
            {
                var globalMaskLen = src.ReadUInt32();
                src.Skip(Math.Min(globalMaskLen, Math.Max(0, layerMaskEnd - src.Position)));
            }

            // Document-level Additional Layer Info (e.g., Lr16 / Lr32 / Layr for 16-bit & 32-bit PSDs)
            while (src.Position + 12 <= layerMaskEnd)
            {
                if (!src.PeekIsSignature()) break;
                var blkSig = src.ReadAscii(4);
                if (blkSig != "8BIM" && blkSig != "8B64") break;
                var key = src.ReadAscii(4);
                var isLong = isPsb && LongPsbKeys.Contains(key);
                var blockLen = isLong ? src.ReadUInt64() : src.ReadUInt32();
                var blockStart = src.Position;
                var blockSafeEnd = Math.Min(layerMaskEnd, blockStart + blockLen);

                if (key is "Lr16" or "Lr32" or "Layr" &&
                    parsedLayersBottomToTop.Count == 0 &&
                    blockStart + 2 <= blockSafeEnd)
                {
                    var (rawCount, list) = ReadCountedLayerInfo(src, isPsb, blockSafeEnd, colorConverter);
                    if (rawCount < 0) hasMergedTransparency = true;
                    parsedLayersBottomToTop.AddRange(list);
                }

                var paddedLen = isPsb && LongPsbKeys.Contains(key)
                    ? (blockLen + 3L) & -4L
                    : (blockLen % 2 != 0 ? blockLen + 1 : blockLen);
                var nextPos = Math.Min(layerMaskEnd, blockStart + Math.Max(0, paddedLen));
                if (nextPos <= blockStart) break;
                src.Seek(nextPos);
            }
        }
        src.Seek(layerMaskEnd);

        var mergedOffset = src.Position;
        var hasMerged = (src.Length - mergedOffset) >= 2;
        var hierarchical = BuildLayerHierarchy(parsedLayersBottomToTop);

        return new ParsedPsdDocument(
            header,
            paletteBytes,
            hierarchical,
            mergedOffset,
            hasMerged,
            hasMergedTransparency,
            iccBytes,
            indexedTransIdx,
            colorConverter);
    }

    private sealed record ChannelSpec(int Id, long Length);

    private sealed record RawLayerRecord(
        int Index, int Top, int Left, int Bottom, int Right,
        List<ChannelSpec> Channels,
        string BlendKey, float Opacity, bool Visible, string Name, int DividerType, PsdLayerExtras Extras);

    private static (int RawCount, List<ParsedPsdLayer> Layers) ReadCountedLayerInfo(
        IBinarySource src, bool isPsb, long blockEnd, PsdColorConverter colorConverter)
    {
        int rawLayerCount = src.ReadInt16();
        var layerCount = Math.Abs(rawLayerCount);
        var records = new List<RawLayerRecord>(layerCount);
        for (var i = 0; i < layerCount && src.Position < blockEnd; i++)
            records.Add(ReadLayerRecord(src, i, isPsb, blockEnd, colorConverter));

        var layers = new List<ParsedPsdLayer>(records.Count);
        foreach (var rec in records)
        {
            var slices = new List<ChannelFileSlice>(rec.Channels.Count);
            foreach (var ch in rec.Channels)
            {
                var chStart = src.Position;
                var chEnd = Math.Min(blockEnd, chStart + ch.Length);
                if (ch.Id is >= -3 and <= 3)
                    slices.Add(new ChannelFileSlice(ch.Id, chStart, chEnd - chStart));
                src.Seek(chEnd);
            }

            layers.Add(new ParsedPsdLayer(
                new PsdLayerNode(
                    Id: $"layer_{rec.Index}",
                    Name: rec.Name,
                    Depth: 0,
                    IsGroup: rec.DividerType is 1 or 2,
                    Visible: rec.Visible,
                    Opacity: rec.Opacity,
                    BlendKey: rec.BlendKey,
                    BoundsLeft: rec.Left,
                    BoundsTop: rec.Top,
                    BoundsRight: rec.Right,
                    BoundsBottom: rec.Bottom),
                rec.DividerType,
                slices,
                rec.Extras));
        }
        return (rawLayerCount, layers);
    }

    private static RawLayerRecord ReadLayerRecord(
        IBinarySource src, int index, bool isPsb, long sectionEnd, PsdColorConverter colorConverter)
    {
        var top = src.ReadInt32();
        var left = src.ReadInt32();
        var bottom = src.ReadInt32();
        var right = src.ReadInt32();
        var channelCount = src.ReadUInt16();
        var channels = new List<ChannelSpec>(channelCount);
        for (var c = 0; c < channelCount; c++)
        {
            var chId = src.ReadInt16();
            var chLen = isPsb ? src.ReadUInt64() : src.ReadUInt32();
            channels.Add(new ChannelSpec(chId, chLen));
        }

        var blendSig = src.ReadAscii(4);
        var blendKey = blendSig == "8BIM" ? src.ReadAscii(4) : "norm";
        var opacityByte = src.ReadUInt8();
        var clipping = src.ReadUInt8() != 0;
        var flags = src.ReadUInt8();
        src.ReadUInt8(); // filler
        var extraLen = src.ReadUInt32();
        var extraEnd = Math.Min(sectionEnd, src.Position + extraLen);

        var layerName = $"图层 {index + 1}";
        var dividerType = 0;
        string? dividerBlendKey = null;
        PsdLayerMaskMeta? maskMeta = null;
        var fillOpacity = 1f;
        var blendClippedAsGroup = true;
        var blendInteriorEffects = false;
        PsdAdjustmentSpec? adjustment = null;
        PsdLayerEffects? effects = null;

        // 1. Layer Mask / Adjustment Mask Data
        if (src.Position + 4 <= extraEnd)
        {
            var maskLen = src.ReadUInt32();
            var maskStart = src.Position;
            var maskEnd = Math.Min(extraEnd, maskStart + maskLen);
            if (maskLen >= 20 && maskStart + 18 <= maskEnd)
                maskMeta = ReadMaskMeta(src, maskEnd);
            src.Seek(maskEnd);
        }

        // 2. Layer Blending Ranges
        if (src.Position + 4 <= extraEnd)
        {
            var blendRangesLen = src.ReadUInt32();
            src.Skip(Math.Min(blendRangesLen, Math.Max(0, extraEnd - src.Position)));
        }

        // 3. Layer Name (Pascal string padded to 4 bytes)
        if (src.Position < extraEnd)
        {
            var pascalLen = src.ReadUInt8();
            var avail = (int)Math.Min(pascalLen, Math.Max(0, extraEnd - src.Position));
            var rawNameBytes = src.ReadBytes(avail);
            if (rawNameBytes.Length > 0)
            {
                var candidate = Encoding.UTF8.GetString(rawNameBytes).Trim();
                if (!string.IsNullOrEmpty(candidate)) layerName = candidate;
            }
            var total = 1 + pascalLen;
            var pad = (4 - (total % 4)) % 4;
            src.Skip(Math.Min(pad, Math.Max(0, extraEnd - src.Position)));
        }

        // 4. Additional Layer Information tagged blocks
        while (src.Position + 12 <= extraEnd)
        {
            var posBefore = src.Position;
            if (!src.PeekIsSignature())
            {
                var aligned = false;
                for (var skipTry = 1; skipTry <= 3 && src.Position + 12 <= extraEnd; skipTry++)
                {
                    src.Skip(1);
                    if (src.PeekIsSignature()) { aligned = true; break; }
                }
                if (!aligned) break;
            }

            var sig = src.ReadAscii(4);
            if (sig != "8BIM" && sig != "8B64") break;
            var key = src.ReadAscii(4);
            var isLongKey = isPsb && LongPsbKeys.Contains(key);
            var dataLen = isLongKey ? src.ReadUInt64() : src.ReadUInt32();
            if (dataLen < 0) break;
            var blockStart = src.Position;
            var safeEnd = Math.Min(extraEnd, blockStart + dataLen);
            var availLen = (int)Math.Min(2L * 1024L * 1024L, Math.Max(0, safeEnd - blockStart));

            switch (key)
            {
                case "luni" when blockStart + 4 <= safeEnd:
                {
                    var charCount = (int)src.ReadUInt32();
                    var byteCount = Math.Min(charCount * 2, (int)Math.Max(0, safeEnd - src.Position));
                    if (byteCount > 0)
                    {
                        var utf16 = src.ReadBytes(byteCount);
                        var decoded = Encoding.BigEndianUnicode.GetString(utf16).TrimEnd('\0');
                        if (!string.IsNullOrEmpty(decoded)) layerName = decoded;
                    }
                    break;
                }
                case "lsct" or "lsdk" when blockStart + 4 <= safeEnd:
                {
                    dividerType = src.ReadInt32();
                    if (safeEnd - blockStart >= 12)
                    {
                        var divSig = src.ReadAscii(4);
                        if (divSig == "8BIM")
                        {
                            var parsedDivBlend = src.ReadAscii(4);
                            dividerBlendKey = parsedDivBlend;
                            if (dividerType is 1 or 2)
                                blendKey = parsedDivBlend;
                        }
                    }
                    break;
                }
                case "iOpa" when availLen >= 1:
                {
                    fillOpacity = Math.Clamp(src.ReadUInt8() / 255f, 0f, 1f);
                    break;
                }
                case "clbl" when availLen >= 1:
                {
                    blendClippedAsGroup = src.ReadUInt8() != 0;
                    break;
                }
                case "infx" when availLen >= 1:
                {
                    blendInteriorEffects = src.ReadUInt8() != 0;
                    break;
                }
                case "lfx2" or "lmfx" when availLen >= 16:
                {
                    var payload = src.ReadBytes(availLen);
                    var parsedFx = PsdAdjustmentParser.ParseLayerEffects(key, payload, colorConverter);
                    if (parsedFx != null && (key == "lfx2" || effects == null))
                        effects = parsedFx;
                    break;
                }
                default:
                {
                    if (AdjustmentKeys.Contains(key))
                    {
                        var payload = availLen > 0 ? src.ReadBytes(availLen) : Array.Empty<byte>();
                        var parsedAdj = PsdAdjustmentParser.ParseAdjustmentBlock(key, payload, colorConverter);
                        if (parsedAdj != null && (adjustment == null || key != "brit"))
                            adjustment = parsedAdj;
                    }
                    break;
                }
            }

            var padded = (dataLen % 2 != 0) ? dataLen + 1 : dataLen;
            var nextPos = Math.Min(extraEnd, blockStart + padded);
            if (nextPos <= posBefore) break;
            src.Seek(nextPos);
        }

        src.Seek(extraEnd);
        return new RawLayerRecord(
            index,
            top,
            left,
            bottom,
            right,
            channels,
            blendKey,
            opacityByte / 255f,
            (flags & 0x02) == 0,
            layerName,
            dividerType,
            new PsdLayerExtras(
                Clipping: clipping,
                FillOpacity: fillOpacity,
                BlendClippedAsGroup: blendClippedAsGroup,
                BlendInteriorEffects: blendInteriorEffects,
                SectionDividerBlendKey: dividerBlendKey,
                MaskMeta: maskMeta,
                Adjustment: adjustment,
                Effects: effects));
    }

    private static PsdLayerMaskMeta ReadMaskMeta(IBinarySource src, long maskEnd)
    {
        var mTop = src.ReadInt32();
        var mLeft = src.ReadInt32();
        var mBottom = src.ReadInt32();
        var mRight = src.ReadInt32();
        var defColor = src.ReadUInt8();
        var mFlags = src.ReadUInt8();

        var rel = (mFlags & 0x01) != 0;
        var disabled = (mFlags & 0x02) != 0;
        var inverted = (mFlags & 0x04) != 0;
        var hasParams = (mFlags & 0x10) != 0;

        int? realFlags = null;
        int? realDef = null;
        int? realTop = null;
        int? realLeft = null;
        int? realBottom = null;
        int? realRight = null;
        var density = 255;
        var feather = 0.0;

        var remAfterBasic = maskEnd - src.Position;
        if (remAfterBasic >= 18 && !(hasParams && remAfterBasic < 18))
        {
            realFlags = src.ReadUInt8();
            realDef = src.ReadUInt8();
            realTop = src.ReadInt32();
            realLeft = src.ReadInt32();
            realBottom = src.ReadInt32();
            realRight = src.ReadInt32();
        }
        else if (!hasParams && remAfterBasic >= 2)
        {
            src.Skip(2);
        }

        if (hasParams && src.Position < maskEnd)
        {
            var paramFlags = src.ReadUInt8();
            if ((paramFlags & 0x01) != 0 && src.Position + 1 <= maskEnd)
                density = src.ReadUInt8();
            if ((paramFlags & 0x02) != 0 && src.Position + 8 <= maskEnd)
            {
                var db = src.ReadBytes(8);
                var val = BinaryPrimitives.ReadDoubleBigEndian(db);
                if (double.IsFinite(val) && val >= 0.0) feather = val;
            }
            if ((paramFlags & 0x04) != 0 && src.Position + 1 <= maskEnd)
            {
                var vecDensity = src.ReadUInt8();
                if ((paramFlags & 0x01) == 0) density = vecDensity;
            }
            if ((paramFlags & 0x08) != 0 && src.Position + 8 <= maskEnd)
            {
                var db = src.ReadBytes(8);
                var vecFeather = BinaryPrimitives.ReadDoubleBigEndian(db);
                if ((paramFlags & 0x02) == 0 && double.IsFinite(vecFeather) && vecFeather >= 0.0)
                    feather = vecFeather;
            }
        }

        return new PsdLayerMaskMeta(
            mTop, mLeft, mBottom, mRight,
            defColor, rel, disabled, inverted, hasParams,
            Math.Clamp(density, 0, 255), feather,
            realTop, realLeft, realBottom, realRight, realDef, realFlags);
    }

    private static List<ParsedPsdLayer> BuildLayerHierarchy(List<ParsedPsdLayer> bottomToTop)
    {
        var result = new List<ParsedPsdLayer>(bottomToTop.Count);
        var groupStack = new Stack<string>();

        for (var i = bottomToTop.Count - 1; i >= 0; i--)
        {
            var layer = bottomToTop[i];
            switch (layer.SectionDividerType)
            {
                case 1:
                case 2:
                {
                    var parentId = groupStack.Count > 0 ? groupStack.Peek() : null;
                    var node = layer.Node with { Depth = groupStack.Count, IsGroup = true, ParentGroupId = parentId };
                    result.Add(layer with { Node = node });
                    groupStack.Push(node.Id);
                    break;
                }
                case 3:
                {
                    if (groupStack.Count > 0) groupStack.Pop();
                    break;
                }
                default:
                {
                    var parentId = groupStack.Count > 0 ? groupStack.Peek() : null;
                    var node = layer.Node with { Depth = groupStack.Count, IsGroup = false, ParentGroupId = parentId };
                    result.Add(layer with { Node = node });
                    break;
                }
            }
        }
        return result;
    }

    private sealed class SourcePixelSession : IPsdPixelSession, IPsdLayerPixelSource
    {
        private readonly ParsedPsdDocument _doc;
        private readonly IBinarySource _src;
        private readonly IDisposable? _disposable;

        public SourcePixelSession(ParsedPsdDocument doc, IBinarySource src, IDisposable? disposable)
        {
            _doc = doc;
            _src = src;
            _disposable = disposable;
        }

        public IPsdLayerPixelSource AsCompositorSource() => this;

        public DecodedRaster? DecodeMergedComposite(int maxOutputDimension = 1600)
        {
            if (!_doc.HasMergedImage) return null;
            _src.Seek(_doc.MergedImageFileOffset);
            return ReadMergedImageStreaming(_src, _doc, maxOutputDimension);
        }

        public ScaledRasterBuffer? DecodeLayerRasterForRoi(
            ParsedPsdLayer layer,
            int roiLeft, int roiTop, int roiRight, int roiBottom,
            int outW, int outH, float scale)
        {
            var lLeft = layer.Node.BoundsLeft;
            var lTop = layer.Node.BoundsTop;
            var lRight = layer.Node.BoundsRight;
            var lBottom = layer.Node.BoundsBottom;
            var lW = Math.Max(0, lRight - lLeft);
            var lH = Math.Max(0, lBottom - lTop);
            if (lW <= 0 || lH <= 0 || layer.ChannelSlices.Count == 0) return null;

            var interL = Math.Max(lLeft, roiLeft);
            var interT = Math.Max(lTop, roiTop);
            var interR = Math.Min(lRight, roiRight);
            var interB = Math.Min(lBottom, roiBottom);
            if (interL >= interR || interT >= interB) return null;

            var outX0 = Math.Clamp((int)MathF.Floor((interL - roiLeft) * scale), 0, outW);
            var outX1 = Math.Clamp((int)MathF.Ceiling((interR - roiLeft) * scale), 0, outW);
            var outY0 = Math.Clamp((int)MathF.Floor((interT - roiTop) * scale), 0, outH);
            var outY1 = Math.Clamp((int)MathF.Ceiling((interB - roiTop) * scale), 0, outH);
            var bufW = outX1 - outX0;
            var bufH = outY1 - outY0;
            if (bufW <= 0 || bufH <= 0) return null;

            var invScale = 1f / scale;
            var srcYForRow = new int[bufH];
            for (var by = 0; by < bufH; by++)
            {
                var oy = outY0 + by;
                var psdY = Math.Clamp((int)MathF.Floor(roiTop + (oy + 0.5f) * invScale), interT, interB - 1);
                srcYForRow[by] = Math.Clamp(psdY - lTop, 0, lH - 1);
            }
            var srcXForCol = new int[bufW];
            for (var bx = 0; bx < bufW; bx++)
            {
                var ox = outX0 + bx;
                var psdX = Math.Clamp((int)MathF.Floor(roiLeft + (ox + 0.5f) * invScale), interL, interR - 1);
                srcXForCol[bx] = Math.Clamp(psdX - lLeft, 0, lW - 1);
            }

            var isRgbOrGray = _doc.Header.ColorMode is PsdColorMode.Rgb or PsdColorMode.Grayscale or PsdColorMode.Duotone;
            var channelBufs = new Dictionary<int, byte[]>();
            foreach (var slice in layer.ChannelSlices)
            {
                if (slice.ChannelId is < -1 or > 3 || slice.DataLength < 2) continue;
                _src.Seek(slice.FileOffset);
                var compression = _src.ReadUInt16();
                var endLimit = slice.FileOffset + slice.DataLength;
                var isLinearFloat = _doc.Header.Depth == 32 && slice.ChannelId >= 0 && isRgbOrGray;
                var chData = DecodeChannelMapped(
                    _src, compression, lW, lH, _doc.Header.Depth, _doc.Header.IsPsb,
                    srcYForRow, srcXForCol, bufW, bufH, endLimit, isLinearFloat);
                if (chData != null)
                    channelBufs[slice.ChannelId] = chData;
            }

            if (channelBufs.Count == 0) return null;
            channelBufs.TryGetValue(0, out var c0);
            channelBufs.TryGetValue(1, out var c1);
            channelBufs.TryGetValue(2, out var c2);
            channelBufs.TryGetValue(3, out var c3);
            channelBufs.TryGetValue(-1, out var alpha);

            var raster = AssembleArgbFromChannels(bufW, bufH, _doc, c0, c1, c2, c3, alpha, isSection5Merged: false);
            return new ScaledRasterBuffer(outX0, outY0, bufW, bufH, raster.ArgbPixels);
        }

        public byte[]? DecodeLayerMaskForRoi(
            ParsedPsdLayer layer, int roiLeft, int roiTop, int outW, int outH, float scale)
        {
            var meta = layer.Extras.MaskMeta;
            if (meta == null || meta.Disabled) return null;

            ChannelFileSlice? realSlice = null;
            ChannelFileSlice? userSlice = null;
            foreach (var s in layer.ChannelSlices)
            {
                if (s.ChannelId == -3) realSlice = s;
                else if (s.ChannelId == -2) userSlice = s;
            }

            var useReal = realSlice != null && meta.RealTop != null && meta.RealLeft != null &&
                          meta.RealBottom != null && meta.RealRight != null;

            var slice = useReal ? realSlice : userSlice;
            var mTop = useReal ? meta.RealTop!.Value : meta.Top;
            var mLeft = useReal ? meta.RealLeft!.Value : meta.Left;
            var mBottom = useReal ? meta.RealBottom!.Value : meta.Bottom;
            var mRight = useReal ? meta.RealRight!.Value : meta.Right;
            var defColor = Math.Clamp(useReal ? (meta.RealDefaultColor ?? meta.DefaultColor) : meta.DefaultColor, 0, 255);
            var mFlags = useReal ? (meta.RealFlags ?? 0) : 0;
            var inverted = useReal ? (mFlags & 0x04) != 0 : meta.Inverted;
            var disabled = useReal ? (mFlags & 0x02) != 0 : meta.Disabled;
            if (disabled) return null;

            var outMask = new byte[outW * outH];
            Array.Fill(outMask, (byte)defColor);
            var mW = Math.Max(0, mRight - mLeft);
            var mH = Math.Max(0, mBottom - mTop);

            var roiRight = roiLeft + (int)MathF.Ceiling(outW / scale);
            var roiBottom = roiTop + (int)MathF.Ceiling(outH / scale);
            var interL = Math.Max(mLeft, roiLeft);
            var interT = Math.Max(mTop, roiTop);
            var interR = Math.Min(mRight, roiRight);
            var interB = Math.Min(mBottom, roiBottom);

            if (slice != null && slice.DataLength >= 2 && mW > 0 && mH > 0 && interL < interR && interT < interB)
            {
                var outX0 = Math.Clamp((int)MathF.Floor((interL - roiLeft) * scale), 0, outW);
                var outX1 = Math.Clamp((int)MathF.Ceiling((interR - roiLeft) * scale), 0, outW);
                var outY0 = Math.Clamp((int)MathF.Floor((interT - roiTop) * scale), 0, outH);
                var outY1 = Math.Clamp((int)MathF.Ceiling((interB - roiTop) * scale), 0, outH);
                var bufW = outX1 - outX0;
                var bufH = outY1 - outY0;
                if (bufW > 0 && bufH > 0)
                {
                    var invScale = 1f / scale;
                    var srcYForRow = new int[bufH];
                    for (var by = 0; by < bufH; by++)
                    {
                        var oy = outY0 + by;
                        var psdY = Math.Clamp((int)MathF.Floor(roiTop + (oy + 0.5f) * invScale), interT, interB - 1);
                        srcYForRow[by] = Math.Clamp(psdY - mTop, 0, mH - 1);
                    }
                    var srcXForCol = new int[bufW];
                    for (var bx = 0; bx < bufW; bx++)
                    {
                        var ox = outX0 + bx;
                        var psdX = Math.Clamp((int)MathF.Floor(roiLeft + (ox + 0.5f) * invScale), interL, interR - 1);
                        srcXForCol[bx] = Math.Clamp(psdX - mLeft, 0, mW - 1);
                    }

                    _src.Seek(slice.FileOffset);
                    var compression = _src.ReadUInt16();
                    var decoded = DecodeChannelMapped(
                        _src, compression, mW, mH, _doc.Header.Depth, _doc.Header.IsPsb,
                        srcYForRow, srcXForCol, bufW, bufH, slice.FileOffset + slice.DataLength, isLinearFloat: false);
                    if (decoded != null)
                    {
                        for (var by = 0; by < bufH; by++)
                        {
                            var dstRow = (outY0 + by) * outW + outX0;
                            var srcRow = by * bufW;
                            Buffer.BlockCopy(decoded, srcRow, outMask, dstRow, bufW);
                        }
                    }
                }
            }

            if (inverted)
            {
                for (var i = 0; i < outMask.Length; i++)
                    outMask[i] = (byte)(255 - (outMask[i] & 0xFF));
            }

            if (meta.FeatherPx > 0.2)
            {
                var blurRadius = Math.Max(1, PsdMath.RoundToInt((float)(meta.FeatherPx * scale)));
                var fMask = new float[outMask.Length];
                for (var i = 0; i < outMask.Length; i++) fMask[i] = (outMask[i] & 0xFF) / 255f;
                var blurred = PsdBlendCompositor.GaussianBoxBlurFloat(fMask, outW, outH, blurRadius);
                for (var i = 0; i < outMask.Length; i++)
                    outMask[i] = (byte)Math.Clamp(PsdMath.RoundToInt(blurred[i] * 255f), 0, 255);
            }

            if (meta.Density < 255)
            {
                var dens = meta.Density;
                for (var i = 0; i < outMask.Length; i++)
                {
                    var v = outMask[i] & 0xFF;
                    var eff = 255 - ((255 - v) * dens + 127) / 255;
                    outMask[i] = (byte)Math.Clamp(eff, 0, 255);
                }
            }

            return outMask;
        }

        public void Dispose() => _disposable?.Dispose();
    }

    private static DecodedRaster? DecodeLayerRasterFromSource(
        IBinarySource src, ParsedPsdDocument doc, ParsedPsdLayer layer, int maxOutputDimension)
    {
        var w = Math.Max(0, layer.Node.BoundsRight - layer.Node.BoundsLeft);
        var h = Math.Max(0, layer.Node.BoundsBottom - layer.Node.BoundsTop);
        if (w <= 0 || h <= 0 || layer.ChannelSlices.Count == 0) return null;

        var step = ComputeDownsampleStep(w, h, maxOutputDimension);
        var outW = CeilDiv(w, step);
        var outH = CeilDiv(h, step);
        var channelDownsampled = new Dictionary<int, byte[]>();
        var isRgbOrGray = doc.Header.ColorMode is PsdColorMode.Rgb or PsdColorMode.Grayscale or PsdColorMode.Duotone;

        foreach (var slice in layer.ChannelSlices)
        {
            if (slice.ChannelId is < -1 or > 3 || slice.DataLength < 2) continue;
            src.Seek(slice.FileOffset);
            var compression = src.ReadUInt16();
            var endLimit = slice.FileOffset + slice.DataLength;
            var downsampled = DecodeChannelDownsampled(
                src, compression, w, h, doc.Header.Depth, doc.Header.IsPsb, step, outW, outH, endLimit,
                isLinearFloat: doc.Header.Depth == 32 && slice.ChannelId >= 0 && isRgbOrGray);
            if (downsampled != null)
                channelDownsampled[slice.ChannelId] = downsampled;
        }

        if (channelDownsampled.Count == 0) return null;
        channelDownsampled.TryGetValue(0, out var c0);
        channelDownsampled.TryGetValue(1, out var c1);
        channelDownsampled.TryGetValue(2, out var c2);
        channelDownsampled.TryGetValue(3, out var c3);
        channelDownsampled.TryGetValue(-1, out var alpha);

        return AssembleArgbFromChannels(outW, outH, doc, c0, c1, c2, c3, alpha, isSection5Merged: false);
    }

    private static DecodedRaster? ReadMergedImageStreaming(
        IBinarySource src, ParsedPsdDocument doc, int maxOutputDimension)
    {
        if (src.Length - src.Position < 2) return null;
        var header = doc.Header;
        var compression = src.ReadUInt16();
        var w = header.Width;
        var h = header.Height;
        var chCount = Math.Min(header.Channels, 5);
        var step = ComputeDownsampleStep(w, h, maxOutputDimension);
        var outW = CeilDiv(w, step);
        var outH = CeilDiv(h, step);
        var channels = new byte[chCount][];
        var bytesPerSample = header.Depth / 8;
        var srcRowBytes = w * bytesPerSample;
        var rowBuf = new byte[srcRowBytes];
        var isRgbOrGray = header.ColorMode is PsdColorMode.Rgb or PsdColorMode.Grayscale or PsdColorMode.Duotone;
        var alphaChannelIdx = header.ColorMode switch
        {
            PsdColorMode.Grayscale or PsdColorMode.Duotone => 1,
            PsdColorMode.Rgb or PsdColorMode.Lab => 3,
            PsdColorMode.Cmyk => 4,
            _ => 99
        };

        switch (compression)
        {
            case 0:
            {
                for (var c = 0; c < chCount; c++)
                {
                    var outCh = new byte[outW * outH];
                    var isLinFloat = header.Depth == 32 && c != alphaChannelIdx && isRgbOrGray;
                    var oy = 0;
                    for (var sy = 0; sy < h; sy++)
                    {
                        if (src.Length - src.Position < srcRowBytes) return null;
                        if (sy % step == 0 && oy < outH)
                        {
                            src.ReadFully(rowBuf);
                            SampleRowInto(rowBuf, bytesPerSample, isLinFloat, step, outW, outCh, oy * outW);
                            oy++;
                        }
                        else src.Skip(srcRowBytes);
                    }
                    channels[c] = outCh;
                }
                break;
            }
            case 1:
            {
                var tableChannels = Math.Max(chCount, header.Channels);
                var tableBytesPerLen = header.IsPsb ? 4L : 2L;
                if (src.Length - src.Position < (long)tableChannels * h * tableBytesPerLen) return null;
                var rowLengths = new int[chCount * h];
                for (var c = 0; c < tableChannels; c++)
                {
                    for (var sy = 0; sy < h; sy++)
                    {
                        var len = header.IsPsb ? (int)src.ReadUInt32() : src.ReadUInt16();
                        if (c < chCount) rowLengths[c * h + sy] = Math.Max(0, len);
                    }
                }

                for (var c = 0; c < chCount; c++)
                {
                    var outCh = new byte[outW * outH];
                    var isLinFloat = header.Depth == 32 && c != alphaChannelIdx && isRgbOrGray;
                    var oy = 0;
                    for (var sy = 0; sy < h; sy++)
                    {
                        var compLen = Math.Min(rowLengths[c * h + sy], (int)Math.Max(0, src.Length - src.Position));
                        if (sy % step == 0 && oy < outH)
                        {
                            var comp = src.ReadBytes(compLen);
                            Array.Clear(rowBuf);
                            DecodePackBitsRow(comp, rowBuf, srcRowBytes);
                            SampleRowInto(rowBuf, bytesPerSample, isLinFloat, step, outW, outCh, oy * outW);
                            oy++;
                        }
                        else src.Skip(compLen);
                    }
                    channels[c] = outCh;
                }
                break;
            }
            case 2:
            case 3:
            {
                var remaining = (int)Math.Max(0, src.Length - src.Position);
                var compressed = src.ReadBytes(remaining);
                var decompressed = DecompressZipChannels(compressed, useRawDeflate: false);
                if (decompressed == null) decompressed = DecompressZipChannels(compressed, useRawDeflate: true);
                if (decompressed == null) return null;

                var pos = 0;
                for (var c = 0; c < chCount; c++)
                {
                    var outCh = new byte[outW * outH];
                    var isLinFloat = header.Depth == 32 && c != alphaChannelIdx && isRgbOrGray;
                    var oy = 0;
                    for (var sy = 0; sy < h; sy++)
                    {
                        if (pos + srcRowBytes > decompressed.Length) break;
                        Buffer.BlockCopy(decompressed, pos, rowBuf, 0, srcRowBytes);
                        pos += srcRowBytes;
                        if (compression == 3)
                            ApplyHorizontalPredictionRow(rowBuf, w, bytesPerSample);
                        if (sy % step == 0 && oy < outH)
                        {
                            SampleRowInto(rowBuf, bytesPerSample, isLinFloat, step, outW, outCh, oy * outW);
                            oy++;
                        }
                    }
                    channels[c] = outCh;
                }
                break;
            }
            default:
                return null;
        }

        var useAlpha = doc.HasMergedTransparency || doc.LayersTopToBottom.Count == 0;
        var alpha = useAlpha && chCount > alphaChannelIdx ? channels[alphaChannelIdx] : null;

        return AssembleArgbFromChannels(
            outW,
            outH,
            doc,
            chCount > 0 ? channels[0] : null,
            chCount > 1 ? channels[1] : null,
            chCount > 2 ? channels[2] : null,
            chCount > 3 ? channels[3] : null,
            alpha,
            isSection5Merged: doc.HasMergedTransparency);
    }

    private static byte[]? DecodeChannelMapped(
        IBinarySource src,
        int compression,
        int srcW,
        int srcH,
        int depth,
        bool isPsb,
        int[] srcYForRow,
        int[] srcXForCol,
        int outW,
        int outH,
        long limitEnd,
        bool isLinearFloat)
    {
        if (outH <= 0 || outW <= 0) return null;
        var bytesPerSample = depth / 8;
        var srcRowBytes = srcW * bytesPerSample;
        var outCh = new byte[outW * outH];
        var rowBuf = new byte[srcRowBytes];
        var minY = srcYForRow[0];
        var maxY = srcYForRow[^1];
        var targetPtr = 0;

        void EmitCurrentRow(int sy)
        {
            var firstRowWrittenOffset = -1;
            while (targetPtr < outH && srcYForRow[targetPtr] == sy)
            {
                var dstOff = targetPtr * outW;
                if (firstRowWrittenOffset >= 0)
                {
                    Buffer.BlockCopy(outCh, firstRowWrittenOffset, outCh, dstOff, outW);
                }
                else
                {
                    SampleIndexedRowInto(rowBuf, bytesPerSample, isLinearFloat, srcXForCol, outW, outCh, dstOff);
                    firstRowWrittenOffset = dstOff;
                }
                targetPtr++;
            }
        }

        switch (compression)
        {
            case 0:
            {
                if (minY > 0)
                    src.Skip(Math.Min((long)minY * srcRowBytes, Math.Max(0L, limitEnd - src.Position)));
                for (var sy = minY; sy <= maxY; sy++)
                {
                    if (targetPtr >= outH) break;
                    var avail = Math.Max(0L, limitEnd - src.Position);
                    if (avail < srcRowBytes) break;
                    if (srcYForRow[targetPtr] == sy)
                    {
                        src.ReadFully(rowBuf);
                        EmitCurrentRow(sy);
                    }
                    else
                    {
                        src.Skip(srcRowBytes);
                    }
                }
                return outCh;
            }
            case 1:
            {
                var lenSize = isPsb ? 4L : 2L;
                if (limitEnd - src.Position < srcH * lenSize) return null;
                var rowLengths = new int[srcH];
                for (var r = 0; r < srcH; r++)
                    rowLengths[r] = isPsb ? (int)src.ReadUInt32() : src.ReadUInt16();

                if (minY > 0)
                {
                    var skipBytes = 0L;
                    for (var r = 0; r < minY; r++) skipBytes += rowLengths[r];
                    src.Skip(Math.Min(skipBytes, Math.Max(0L, limitEnd - src.Position)));
                }
                for (var sy = minY; sy <= maxY; sy++)
                {
                    if (targetPtr >= outH) break;
                    var avail = (int)Math.Max(0L, limitEnd - src.Position);
                    var compLen = Math.Min(rowLengths[sy], avail);
                    if (srcYForRow[targetPtr] == sy)
                    {
                        var comp = src.ReadBytes(compLen);
                        Array.Clear(rowBuf);
                        DecodePackBitsRow(comp, rowBuf, srcRowBytes);
                        EmitCurrentRow(sy);
                    }
                    else
                    {
                        src.Skip(compLen);
                    }
                }
                return outCh;
            }
            case 2:
            case 3:
            {
                var avail = (int)Math.Max(0L, limitEnd - src.Position);
                var compressed = src.ReadBytes(avail);
                var decompressed = DecompressZipChannels(compressed, useRawDeflate: false);
                if (decompressed == null) decompressed = DecompressZipChannels(compressed, useRawDeflate: true);
                if (decompressed == null) return null;

                var pos = 0;
                for (var sy = 0; sy <= maxY; sy++)
                {
                    if (targetPtr >= outH || pos + srcRowBytes > decompressed.Length) break;
                    Buffer.BlockCopy(decompressed, pos, rowBuf, 0, srcRowBytes);
                    pos += srcRowBytes;
                    if (compression == 3)
                        ApplyHorizontalPredictionRow(rowBuf, srcW, bytesPerSample);
                    if (sy >= minY && srcYForRow[targetPtr] == sy)
                        EmitCurrentRow(sy);
                }
                return outCh;
            }
            default:
                return null;
        }
    }

    private static byte[]? DecodeChannelDownsampled(
        IBinarySource src, int compression, int srcW, int srcH,
        int depth, bool isPsb, int step, int outW, int outH, long limitEnd, bool isLinearFloat)
    {
        var bytesPerSample = depth / 8;
        var srcRowBytes = srcW * bytesPerSample;
        var outCh = new byte[outW * outH];
        var rowBuf = new byte[srcRowBytes];

        switch (compression)
        {
            case 0:
            {
                var oy = 0;
                for (var sy = 0; sy < srcH; sy++)
                {
                    if (Math.Max(0L, limitEnd - src.Position) < srcRowBytes) break;
                    if (sy % step == 0 && oy < outH)
                    {
                        src.ReadFully(rowBuf);
                        SampleRowInto(rowBuf, bytesPerSample, isLinearFloat, step, outW, outCh, oy * outW);
                        oy++;
                    }
                    else src.Skip(srcRowBytes);
                }
                return outCh;
            }
            case 1:
            {
                var lenSize = isPsb ? 4L : 2L;
                if (limitEnd - src.Position < srcH * lenSize) return null;
                var rowLengths = new int[srcH];
                for (var r = 0; r < srcH; r++)
                    rowLengths[r] = isPsb ? (int)src.ReadUInt32() : src.ReadUInt16();

                var oy = 0;
                for (var sy = 0; sy < srcH; sy++)
                {
                    var avail = (int)Math.Max(0L, limitEnd - src.Position);
                    var compLen = Math.Min(rowLengths[sy], avail);
                    if (sy % step == 0 && oy < outH)
                    {
                        var comp = src.ReadBytes(compLen);
                        Array.Clear(rowBuf);
                        DecodePackBitsRow(comp, rowBuf, srcRowBytes);
                        SampleRowInto(rowBuf, bytesPerSample, isLinearFloat, step, outW, outCh, oy * outW);
                        oy++;
                    }
                    else src.Skip(compLen);
                }
                return outCh;
            }
            case 2:
            case 3:
            {
                var avail = (int)Math.Max(0L, limitEnd - src.Position);
                var compressed = src.ReadBytes(avail);
                var decompressed = DecompressZipChannels(compressed, useRawDeflate: false);
                if (decompressed == null) decompressed = DecompressZipChannels(compressed, useRawDeflate: true);
                if (decompressed == null) return null;

                var pos = 0;
                var oy = 0;
                for (var sy = 0; sy < srcH; sy++)
                {
                    if (pos + srcRowBytes > decompressed.Length) break;
                    Buffer.BlockCopy(decompressed, pos, rowBuf, 0, srcRowBytes);
                    pos += srcRowBytes;
                    if (compression == 3) ApplyHorizontalPredictionRow(rowBuf, srcW, bytesPerSample);
                    if (sy % step == 0 && oy < outH)
                    {
                        SampleRowInto(rowBuf, bytesPerSample, isLinearFloat, step, outW, outCh, oy * outW);
                        oy++;
                    }
                }
                return outCh;
            }
            default:
                return null;
        }
    }

    private static byte[]? DecompressZipChannels(byte[] compressed, bool useRawDeflate)
    {
        try
        {
            using var ms = new MemoryStream(compressed, writable: false);
            using Stream dec = useRawDeflate
                ? new DeflateStream(ms, CompressionMode.Decompress)
                : new ZLibStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            dec.CopyTo(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte ReadRowSampleByte(byte[] rowBuf, int sampleIndex, int bytesPerSample, bool isLinearFloat)
    {
        if (bytesPerSample == 1)
            return sampleIndex < rowBuf.Length ? rowBuf[sampleIndex] : (byte)0;

        if (bytesPerSample == 2)
        {
            var idx = sampleIndex * 2;
            if (idx + 1 >= rowBuf.Length) return 0;
            var u16 = (rowBuf[idx] << 8) | rowBuf[idx + 1];
            return (byte)Math.Clamp((u16 * 255 + 32768) / 65535, 0, 255);
        }

        var fIdx = sampleIndex * 4;
        if (fIdx + 3 >= rowBuf.Length) return 0;
        var bits = (rowBuf[fIdx] << 24) |
                   (rowBuf[fIdx + 1] << 16) |
                   (rowBuf[fIdx + 2] << 8) |
                   rowBuf[fIdx + 3];
        var f = BitConverter.Int32BitsToSingle(bits);
        var clamped = float.IsFinite(f) ? Math.Clamp(f, 0f, 1f) : 0f;
        var byteVal = isLinearFloat
            ? PsdColorConverter.LinearToSrgbByte(clamped)
            : Math.Clamp(PsdMath.RoundToInt(clamped * 255f), 0, 255);
        return (byte)byteVal;
    }

    private static void SampleRowInto(
        byte[] rowBuf, int bytesPerSample, bool isLinearFloat, int step, int outW, byte[] dst, int dstOffset)
    {
        var srcW = bytesPerSample > 0 ? rowBuf.Length / bytesPerSample : 0;
        if (step <= 1)
        {
            for (var ox = 0; ox < outW; ox++)
                dst[dstOffset + ox] = ox < srcW ? ReadRowSampleByte(rowBuf, ox, bytesPerSample, isLinearFloat) : (byte)0;
            return;
        }

        for (var ox = 0; ox < outW; ox++)
        {
            var x0 = ox * step;
            if (x0 >= srcW)
            {
                dst[dstOffset + ox] = 0;
                continue;
            }
            var x1 = Math.Min(srcW, x0 + step);
            var sum = 0;
            for (var sx = x0; sx < x1; sx++)
                sum += ReadRowSampleByte(rowBuf, sx, bytesPerSample, isLinearFloat);
            var cnt = x1 - x0;
            dst[dstOffset + ox] = (byte)((sum + (cnt >> 1)) / cnt);
        }
    }

    private static void SampleIndexedRowInto(
        byte[] rowBuf, int bytesPerSample, bool isLinearFloat, int[] srcXForCol, int outW, byte[] dst, int dstOffset)
    {
        var srcW = bytesPerSample > 0 ? rowBuf.Length / bytesPerSample : 0;
        for (var ox = 0; ox < outW; ox++)
        {
            var x0 = srcXForCol[ox];
            if ((uint)x0 >= (uint)srcW)
            {
                dst[dstOffset + ox] = 0;
                continue;
            }
            var spanEnd = ox + 1 < outW
                ? (srcXForCol[ox + 1] > x0 + 1 ? Math.Min(srcW, srcXForCol[ox + 1]) : x0 + 1)
                : (ox > 0 && x0 - srcXForCol[ox - 1] > 1 ? Math.Min(srcW, x0 + (x0 - srcXForCol[ox - 1])) : x0 + 1);
            if (spanEnd <= x0 + 1)
            {
                dst[dstOffset + ox] = ReadRowSampleByte(rowBuf, x0, bytesPerSample, isLinearFloat);
                continue;
            }
            var sum = 0;
            for (var sx = x0; sx < spanEnd; sx++)
                sum += ReadRowSampleByte(rowBuf, sx, bytesPerSample, isLinearFloat);
            var cnt = spanEnd - x0;
            dst[dstOffset + ox] = (byte)((sum + (cnt >> 1)) / cnt);
        }
    }

    private static void ApplyHorizontalPredictionRow(byte[] rowBuf, int width, int bytesPerSample)
    {
        switch (bytesPerSample)
        {
            case 1:
            {
                var acc = 0;
                var limit = Math.Min(width, rowBuf.Length);
                for (var c = 0; c < limit; c++)
                {
                    acc = (acc + rowBuf[c]) & 0xFF;
                    rowBuf[c] = (byte)acc;
                }
                break;
            }
            case 2:
            {
                var acc = 0;
                var sampleCount = Math.Min(width, rowBuf.Length / 2);
                for (var x = 0; x < sampleCount; x++)
                {
                    var off = x * 2;
                    var delta = (rowBuf[off] << 8) | rowBuf[off + 1];
                    acc = (acc + delta) & 0xFFFF;
                    rowBuf[off] = (byte)(acc >> 8);
                    rowBuf[off + 1] = (byte)acc;
                }
                break;
            }
            case 4:
            {
                var sampleCount = Math.Min(width, rowBuf.Length / 4);
                var totalBytes = sampleCount * 4;
                for (var i = 1; i < totalBytes; i++)
                    rowBuf[i] = (byte)((rowBuf[i - 1] + rowBuf[i]) & 0xFF);
                var tmp = new byte[totalBytes];
                Buffer.BlockCopy(rowBuf, 0, tmp, 0, totalBytes);
                for (var x = 0; x < sampleCount; x++)
                {
                    var dst = x * 4;
                    rowBuf[dst] = tmp[x];
                    rowBuf[dst + 1] = tmp[sampleCount + x];
                    rowBuf[dst + 2] = tmp[sampleCount * 2 + x];
                    rowBuf[dst + 3] = tmp[sampleCount * 3 + x];
                }
                break;
            }
        }
    }

    private static void DecodePackBitsRow(byte[] src, byte[] dst, int expectedRowBytes)
    {
        var s = 0;
        var d = 0;
        while (s < src.Length && d < expectedRowBytes)
        {
            var n = (sbyte)src[s++];
            if (n >= 0)
            {
                var count = Math.Min(n + 1, expectedRowBytes - d);
                var copyAvail = Math.Min(count, src.Length - s);
                Buffer.BlockCopy(src, s, dst, d, copyAvail);
                s += n + 1;
                d += count;
            }
            else if (n >= -127)
            {
                if (s >= src.Length) break;
                var repeat = src[s++];
                var count = Math.Min(1 - n, expectedRowBytes - d);
                for (var k = 0; k < count; k++) dst[d + k] = repeat;
                d += count;
            }
        }
    }

    private static DecodedRaster AssembleArgbFromChannels(
        int outW, int outH, ParsedPsdDocument doc,
        byte[]? ch0, byte[]? ch1, byte[]? ch2, byte[]? ch3, byte[]? alpha,
        bool isSection5Merged)
    {
        var colorMode = doc.Header.ColorMode;
        var paletteBytes = doc.PaletteBytes;
        var converter = doc.ColorConverter;
        var transIdx = doc.IndexedTransparentIndex;
        var total = outW * outH;
        var pixels = new int[total];

        for (var idx = 0; idx < total; idx++)
        {
            var a = alpha != null && idx < alpha.Length ? alpha[idx] & 0xFF : 255;
            int srgb;
            switch (colorMode)
            {
                case PsdColorMode.Grayscale:
                case PsdColorMode.Duotone:
                {
                    var v = ch0 != null && idx < ch0.Length ? ch0[idx] & 0xFF : 0;
                    srgb = converter.ConvertGrayByteToSrgbInt(v);
                    break;
                }
                case PsdColorMode.Indexed:
                {
                    var pIdx = ch0 != null && idx < ch0.Length ? ch0[idx] & 0xFF : 0;
                    if (alpha == null && pIdx == transIdx) a = 0;
                    if (paletteBytes.Length >= 768)
                    {
                        var pr = paletteBytes[pIdx] & 0xFF;
                        var pg = paletteBytes[256 + pIdx] & 0xFF;
                        var pb = paletteBytes[512 + pIdx] & 0xFF;
                        srgb = converter.ConvertRgbBytesToSrgbInt(pr, pg, pb);
                    }
                    else
                    {
                        srgb = (pIdx << 16) | (pIdx << 8) | pIdx;
                    }
                    break;
                }
                case PsdColorMode.Cmyk:
                {
                    var c = ch0 != null && idx < ch0.Length ? ch0[idx] & 0xFF : 255;
                    var m = ch1 != null && idx < ch1.Length ? ch1[idx] & 0xFF : 255;
                    var y = ch2 != null && idx < ch2.Length ? ch2[idx] & 0xFF : 255;
                    var k = ch3 != null && idx < ch3.Length ? ch3[idx] & 0xFF : 255;
                    srgb = converter.ConvertPsdCmykBytesToSrgbInt(c, m, y, k);
                    break;
                }
                case PsdColorMode.Lab:
                {
                    var l = ch0 != null && idx < ch0.Length ? ch0[idx] & 0xFF : 0;
                    var aCh = ch1 != null && idx < ch1.Length ? ch1[idx] & 0xFF : 128;
                    var bCh = ch2 != null && idx < ch2.Length ? ch2[idx] & 0xFF : 128;
                    srgb = PsdColorConverter.LabToSrgbInt(l, aCh, bCh);
                    break;
                }
                default:
                {
                    var rv = ch0 != null && idx < ch0.Length ? ch0[idx] & 0xFF : 0;
                    var gv = ch1 != null && idx < ch1.Length ? ch1[idx] & 0xFF : rv;
                    var bv = ch2 != null && idx < ch2.Length ? ch2[idx] & 0xFF : rv;
                    srgb = converter.ConvertRgbBytesToSrgbInt(rv, gv, bv);
                    break;
                }
            }

            pixels[idx] = isSection5Merged && alpha != null && a is >= 1 and <= 254
                ? PsdColorConverter.UnpremultiplyWhiteMatte(srgb, a)
                : (a << 24) | (srgb & 0x00FFFFFF);
        }
        return new DecodedRaster(outW, outH, pixels);
    }

    private static int ComputeDownsampleStep(int w, int h, int maxOutputDimension)
    {
        if (maxOutputDimension <= 0) return 1;
        var maxDim = Math.Max(w, h);
        return maxDim > maxOutputDimension ? CeilDiv(maxDim, maxOutputDimension) : 1;
    }

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

    private interface IBinarySource
    {
        long Position { get; }
        long Length { get; }
        void Seek(long pos);
        void Skip(long bytes);
        int ReadUInt8();
        short ReadInt16();
        int ReadUInt16();
        int ReadInt32();
        long ReadUInt32();
        long ReadUInt64();
        string ReadAscii(int len);
        byte[] ReadBytes(int count);
        void ReadFully(byte[] dst);
        bool PeekIsSignature();
    }

    private sealed class StreamBinarySource(Stream stream) : IBinarySource
    {
        private readonly byte[] _scratch = new byte[8];
        public long Position => stream.Position;
        public long Length => stream.Length;
        public void Seek(long pos) => stream.Seek(Math.Clamp(pos, 0, Length), SeekOrigin.Begin);
        public void Skip(long bytes) { if (bytes > 0) Seek(Position + bytes); }

        public int ReadUInt8()
        {
            var b = stream.ReadByte();
            return b < 0 ? 0 : b;
        }

        public short ReadInt16()
        {
            ReadExact(_scratch, 2);
            return BinaryPrimitives.ReadInt16BigEndian(_scratch.AsSpan(0, 2));
        }

        public int ReadUInt16()
        {
            ReadExact(_scratch, 2);
            return BinaryPrimitives.ReadUInt16BigEndian(_scratch.AsSpan(0, 2));
        }

        public int ReadInt32()
        {
            ReadExact(_scratch, 4);
            return BinaryPrimitives.ReadInt32BigEndian(_scratch.AsSpan(0, 4));
        }

        public long ReadUInt32()
        {
            ReadExact(_scratch, 4);
            return BinaryPrimitives.ReadUInt32BigEndian(_scratch.AsSpan(0, 4));
        }

        public long ReadUInt64()
        {
            ReadExact(_scratch, 8);
            return checked((long)BinaryPrimitives.ReadUInt64BigEndian(_scratch.AsSpan(0, 8)));
        }

        public string ReadAscii(int len) => Encoding.ASCII.GetString(ReadBytes(len));

        public byte[] ReadBytes(int count)
        {
            if (count <= 0) return Array.Empty<byte>();
            var safe = (int)Math.Min(count, Math.Max(0, Length - Position));
            var buf = new byte[safe];
            ReadFully(buf);
            return buf;
        }

        public void ReadFully(byte[] dst) => ReadExact(dst, dst.Length);

        public bool PeekIsSignature()
        {
            var saved = Position;
            if (saved + 4 > Length) return false;
            var s = ReadAscii(4);
            Seek(saved);
            return s == "8BIM" || s == "8B64";
        }

        private void ReadExact(byte[] buf, int count)
        {
            var off = 0;
            while (off < count)
            {
                var n = stream.Read(buf, off, count - off);
                if (n <= 0) { Array.Clear(buf, off, count - off); break; }
                off += n;
            }
        }
    }

    private sealed class ByteArrayBinarySource(byte[] data) : IBinarySource
    {
        private int _pos;
        public long Position => _pos;
        public long Length => data.Length;
        public void Seek(long pos) => _pos = (int)Math.Clamp(pos, 0, data.Length);
        public void Skip(long bytes) { if (bytes > 0) Seek(_pos + bytes); }

        public int ReadUInt8() => _pos < data.Length ? data[_pos++] & 0xFF : 0;

        public short ReadInt16()
        {
            if (_pos + 2 > data.Length) { _pos = data.Length; return 0; }
            var v = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(_pos, 2));
            _pos += 2;
            return v;
        }

        public int ReadUInt16()
        {
            if (_pos + 2 > data.Length) { _pos = data.Length; return 0; }
            var v = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(_pos, 2));
            _pos += 2;
            return v;
        }

        public int ReadInt32()
        {
            if (_pos + 4 > data.Length) { _pos = data.Length; return 0; }
            var v = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(_pos, 4));
            _pos += 4;
            return v;
        }

        public long ReadUInt32()
        {
            if (_pos + 4 > data.Length) { _pos = data.Length; return 0; }
            var v = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(_pos, 4));
            _pos += 4;
            return v;
        }

        public long ReadUInt64()
        {
            if (_pos + 8 > data.Length) { _pos = data.Length; return 0; }
            var v = checked((long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(_pos, 8)));
            _pos += 8;
            return v;
        }

        public string ReadAscii(int len) => Encoding.ASCII.GetString(ReadBytes(len));

        public byte[] ReadBytes(int count)
        {
            if (count <= 0) return Array.Empty<byte>();
            var safe = Math.Min(count, Math.Max(0, data.Length - _pos));
            var outArr = new byte[safe];
            Buffer.BlockCopy(data, _pos, outArr, 0, safe);
            _pos += safe;
            return outArr;
        }

        public void ReadFully(byte[] dst)
        {
            var copy = Math.Min(dst.Length, Math.Max(0, data.Length - _pos));
            if (copy > 0) Buffer.BlockCopy(data, _pos, dst, 0, copy);
            if (copy < dst.Length) Array.Clear(dst, copy, dst.Length - copy);
            _pos += copy;
        }

        public bool PeekIsSignature()
        {
            if (_pos + 4 > data.Length) return false;
            var s = Encoding.ASCII.GetString(data, _pos, 4);
            return s == "8BIM" || s == "8B64";
        }
    }
}
