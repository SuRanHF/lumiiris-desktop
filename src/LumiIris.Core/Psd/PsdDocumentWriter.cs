using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Models;
using SkiaSharp;

namespace LumiIris.Core.Psd;

public sealed record EncodedPsdLayer(
    string Name,
    int Width,
    int Height,
    byte[][] Ch0,
    byte[][] Ch1,
    byte[][] Ch2,
    byte[][]? Ch3,
    byte[][] Alpha,
    bool HasTransparency,
    bool[]? RowHasAlpha = null);

/// <summary>
/// Writes Adobe Photoshop 8BPS (PSD v1 / PSB v2) single-layer or multi-layer print documents
/// preserving exact 16.16 fixed-point physical PPI resolution (<c>0x03ED</c>),
/// embedded ICC color profile (<c>0x040F</c>),
/// UTF-16BE Unicode layer names (<c>luni</c>), PackBits RLE channel compression,
/// Section 5 Maximize-Compatibility merged image data, and true <c>RGB/8</c> or <c>CMYK/8</c> color mode.
/// </summary>
public static class PsdDocumentWriter
{
    public static EncodedPsdLayer EncodeLayer(
        SKBitmap bitmap,
        string layerName,
        OutputColorMode colorMode = OutputColorMode.RGB,
        PsdCmykSeparator? cmykSeparator = null)
    {
        if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            throw new ArgumentException("无效的位图尺寸，无法编码 PSD 图层。", nameof(bitmap));

        var w = bitmap.Width;
        var h = bitmap.Height;
        var isCmyk = colorMode == OutputColorMode.CMYK;
        var effectiveSeparator = isCmyk ? cmykSeparator : null;

        var layerCh0 = new byte[h][];
        var layerCh1 = new byte[h][];
        var layerCh2 = new byte[h][];
        var layerCh3 = isCmyk ? new byte[h][] : null;
        var layerA = new byte[h][];
        var rowHasAlpha = new bool[h];

        using var pix = bitmap.PeekPixels();
        var useDirectBgra = pix != null && pix.ColorType == SKColorType.Bgra8888;
        int[]? fallbackArgb = useDirectBgra ? null : SkiaBitmapCodec.ReadArgbPixels(bitmap);
        var srcBase = useDirectBgra ? pix!.GetPixels() : IntPtr.Zero;
        var srcRowBytes = useDirectBgra ? pix!.RowBytes : 0;
        var isPremul = useDirectBgra && pix!.AlphaType == SKAlphaType.Premul;

        Parallel.For(0, h, y =>
        {
            var c0Row = ArrayPool<byte>.Shared.Rent(w);
            var c1Row = ArrayPool<byte>.Shared.Rent(w);
            var c2Row = ArrayPool<byte>.Shared.Rent(w);
            var c3Row = isCmyk ? ArrayPool<byte>.Shared.Rent(w) : null;
            var aRow = ArrayPool<byte>.Shared.Rent(w);
            try
            {
                var anyTrans = useDirectBgra
                    ? FillStraightChannelsFromBgraRow(srcBase, srcRowBytes, y, w, isPremul, isCmyk, effectiveSeparator, c0Row, c1Row, c2Row, c3Row, aRow)
                    : FillStraightChannelsFromArgbRow(fallbackArgb!, y, w, isCmyk, effectiveSeparator, c0Row, c1Row, c2Row, c3Row, aRow);
                rowHasAlpha[y] = anyTrans;
                layerCh0[y] = EncodePackBitsRow(c0Row.AsSpan(0, w));
                layerCh1[y] = EncodePackBitsRow(c1Row.AsSpan(0, w));
                layerCh2[y] = EncodePackBitsRow(c2Row.AsSpan(0, w));
                if (isCmyk)
                    layerCh3![y] = EncodePackBitsRow(c3Row.AsSpan(0, w));
                layerA[y] = EncodePackBitsRow(aRow.AsSpan(0, w));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(c0Row);
                ArrayPool<byte>.Shared.Return(c1Row);
                ArrayPool<byte>.Shared.Return(c2Row);
                if (c3Row != null) ArrayPool<byte>.Shared.Return(c3Row);
                ArrayPool<byte>.Shared.Return(aRow);
            }
        });

        var hasTransparency = false;
        for (var y = 0; y < h; y++)
        {
            if (rowHasAlpha[y])
            {
                hasTransparency = true;
                break;
            }
        }

        return new EncodedPsdLayer(
            layerName, w, h,
            layerCh0, layerCh1, layerCh2, layerCh3, layerA,
            hasTransparency, rowHasAlpha);
    }

    public static void WriteSingleLayerPsd(
        SKBitmap bitmap,
        string outputFilePath,
        double dpi = 300.0,
        string layerName = "璃瞳 1:1 印刷排版",
        OutputColorMode colorMode = OutputColorMode.RGB,
        PsdCmykSeparator? cmykSeparator = null)
    {
        if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            throw new ArgumentException("无效的位图尺寸，无法导出 PSD。", nameof(bitmap));

        var encoded = EncodeLayer(bitmap, layerName, colorMode, cmykSeparator);
        WriteMultiLayerPsd(bitmap, new[] { encoded }, outputFilePath, dpi, colorMode, cmykSeparator);
    }

    public static void WriteMultiLayerPsd(
        SKBitmap mergedCompositeBitmap,
        IReadOnlyList<EncodedPsdLayer> layersBottomToTop,
        string outputFilePath,
        double dpi = 300.0,
        OutputColorMode colorMode = OutputColorMode.RGB,
        PsdCmykSeparator? cmykSeparator = null)
    {
        if (mergedCompositeBitmap == null || mergedCompositeBitmap.Width <= 0 || mergedCompositeBitmap.Height <= 0)
            throw new ArgumentException("无效的合并位图尺寸，无法导出 PSD。", nameof(mergedCompositeBitmap));
        if (layersBottomToTop == null || layersBottomToTop.Count == 0)
            throw new ArgumentException("至少需要一个 PSD 图层。", nameof(layersBottomToTop));

        var w = mergedCompositeBitmap.Width;
        var h = mergedCompositeBitmap.Height;
        foreach (var layer in layersBottomToTop)
        {
            if (layer.Width != w || layer.Height != h)
                throw new ArgumentException($"图层「{layer.Name}」尺寸 ({layer.Width}x{layer.Height}) 与画布 ({w}x{h}) 不一致。", nameof(layersBottomToTop));
        }

        var dir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var isPsb = w > 30000 || h > 30000;
        var isCmyk = colorMode == OutputColorMode.CMYK;
        var effectiveSeparator = isCmyk ? cmykSeparator : null;
        var effectiveDpi = Math.Clamp(dpi > 1.0 ? dpi : 300.0, 36.0, 4800.0);

        byte[][] merged0, merged1, merged2;
        byte[][]? merged3 = null;
        byte[][]? mergedA = null;
        bool hasTransparency;

        if (layersBottomToTop.Count == 1 && !layersBottomToTop[0].HasTransparency)
        {
            var single = layersBottomToTop[0];
            hasTransparency = false;
            merged0 = single.Ch0;
            merged1 = single.Ch1;
            merged2 = single.Ch2;
            merged3 = single.Ch3;
        }
        else
        {
            using var pix = mergedCompositeBitmap.PeekPixels();
            var useDirectBgra = pix != null && pix.ColorType == SKColorType.Bgra8888;
            int[]? fallbackArgb = useDirectBgra ? null : SkiaBitmapCodec.ReadArgbPixels(mergedCompositeBitmap);
            var srcBase = useDirectBgra ? pix!.GetPixels() : IntPtr.Zero;
            var srcRowBytes = useDirectBgra ? pix!.RowBytes : 0;
            var isPremul = useDirectBgra && pix!.AlphaType == SKAlphaType.Premul;

            var singleLayer = layersBottomToTop.Count == 1 ? layersBottomToTop[0] : null;
            bool[] mergedRowHasAlpha;
            if (singleLayer?.RowHasAlpha is { Length: > 0 } cachedRowFlags && cachedRowFlags.Length == h)
            {
                mergedRowHasAlpha = cachedRowFlags;
                hasTransparency = singleLayer.HasTransparency;
                mergedA = singleLayer.Alpha;
            }
            else
            {
                mergedRowHasAlpha = new bool[h];
                Parallel.For(0, h, y =>
                {
                    mergedRowHasAlpha[y] = useDirectBgra
                        ? RowHasTransparencyBgra(srcBase, srcRowBytes, y, w)
                        : RowHasTransparencyArgb(fallbackArgb!, y, w);
                });
                hasTransparency = false;
                for (var y = 0; y < h; y++)
                {
                    if (mergedRowHasAlpha[y])
                    {
                        hasTransparency = true;
                        break;
                    }
                }
            }

            merged0 = new byte[h][];
            merged1 = new byte[h][];
            merged2 = new byte[h][];
            if (isCmyk) merged3 = new byte[h][];
            if (hasTransparency && mergedA == null) mergedA = new byte[h][];

            Parallel.For(0, h, y =>
            {
                if (!mergedRowHasAlpha[y] && singleLayer != null)
                {
                    merged0[y] = singleLayer.Ch0[y];
                    merged1[y] = singleLayer.Ch1[y];
                    merged2[y] = singleLayer.Ch2[y];
                    if (isCmyk) merged3![y] = singleLayer.Ch3![y];
                    return;
                }

                var c0Row = ArrayPool<byte>.Shared.Rent(w);
                var c1Row = ArrayPool<byte>.Shared.Rent(w);
                var c2Row = ArrayPool<byte>.Shared.Rent(w);
                var c3Row = isCmyk ? ArrayPool<byte>.Shared.Rent(w) : null;
                var needAlpha = hasTransparency && singleLayer == null;
                var aRow = needAlpha ? ArrayPool<byte>.Shared.Rent(w) : null;
                try
                {
                    if (useDirectBgra)
                        FillWhiteMattedChannelsFromBgraRow(srcBase, srcRowBytes, y, w, isPremul, isCmyk, effectiveSeparator, c0Row, c1Row, c2Row, c3Row, aRow);
                    else
                        FillWhiteMattedChannelsFromArgbRow(fallbackArgb!, y, w, isCmyk, effectiveSeparator, c0Row, c1Row, c2Row, c3Row, aRow);

                    merged0[y] = EncodePackBitsRow(c0Row.AsSpan(0, w));
                    merged1[y] = EncodePackBitsRow(c1Row.AsSpan(0, w));
                    merged2[y] = EncodePackBitsRow(c2Row.AsSpan(0, w));
                    if (isCmyk)
                        merged3![y] = EncodePackBitsRow(c3Row.AsSpan(0, w));
                    if (needAlpha && aRow != null)
                        mergedA![y] = EncodePackBitsRow(aRow.AsSpan(0, w));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(c0Row);
                    ArrayPool<byte>.Shared.Return(c1Row);
                    ArrayPool<byte>.Shared.Return(c2Row);
                    if (c3Row != null) ArrayPool<byte>.Shared.Return(c3Row);
                    if (aRow != null) ArrayPool<byte>.Shared.Return(aRow);
                }
            });
        }

        using var fs = new FileStream(outputFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);

        // ------------------------------------------------------------
        // Section 1: File Header (26 bytes)
        // ------------------------------------------------------------
        WriteAscii(fs, "8BPS");
        WriteUInt16BE(fs, (ushort)(isPsb ? 2 : 1));
        Span<byte> reserved = stackalloc byte[6];
        reserved.Clear();
        fs.Write(reserved);
        var docChannels = (ushort)((isCmyk ? 4 : 3) + (hasTransparency ? 1 : 0));
        WriteUInt16BE(fs, docChannels);
        WriteUInt32BE(fs, (uint)h);
        WriteUInt32BE(fs, (uint)w);
        WriteUInt16BE(fs, 8); // 8 bits per channel
        WriteUInt16BE(fs, (ushort)(isCmyk ? 4 : 3)); // 4 = CMYK, 3 = RGB

        // ------------------------------------------------------------
        // Section 2: Color Mode Data (empty for RGB & CMYK)
        // ------------------------------------------------------------
        WriteUInt32BE(fs, 0u);

        // ------------------------------------------------------------
        // Section 3: Image Resources (0x03ED ResolutionInfo + optional 0x040F ICC Profile)
        // ------------------------------------------------------------
        var resourcesBytes = BuildImageResourcesSection(effectiveDpi, effectiveSeparator?.IccProfileBytes);
        WriteUInt32BE(fs, (uint)resourcesBytes.Length);
        fs.Write(resourcesBytes);

        // ------------------------------------------------------------
        // Section 4: Layer & Mask Information
        // ------------------------------------------------------------
        var layerCount = layersBottomToTop.Count;
        var extraBytesPerLayer = new byte[layerCount][];
        var layerChannelsList = new (short ChannelId, byte[][] Rows)[layerCount][];
        var channelLengthsPerLayer = new long[layerCount][];

        var rowLenFieldBytes = isPsb ? 4L : 2L;
        long ComputeChannelDataByteLen(byte[][] rows)
        {
            long sum = 2L + h * rowLenFieldBytes;
            for (var y = 0; y < h; y++)
                sum += rows[y].Length;
            return sum;
        }

        long rawLayerInfoLen = 2L; // int16 layer count
        for (var li = 0; li < layerCount; li++)
        {
            var layer = layersBottomToTop[li];
            extraBytesPerLayer[li] = BuildLayerExtraData(layer.Name, asciiFallback: $"LumiIris Layer {li + 1}");

            var includeAlpha = layerCount > 1 || layer.HasTransparency;
            var chList = new List<(short ChannelId, byte[][] Rows)>(5);
            if (includeAlpha) chList.Add((-1, layer.Alpha));
            chList.Add((0, layer.Ch0));
            chList.Add((1, layer.Ch1));
            chList.Add((2, layer.Ch2));
            if (isCmyk && layer.Ch3 != null) chList.Add((3, layer.Ch3));
            var chArr = chList.ToArray();
            layerChannelsList[li] = chArr;

            var chLens = new long[chArr.Length];
            long layerPayload = 0;
            for (var ci = 0; ci < chArr.Length; ci++)
            {
                chLens[ci] = ComputeChannelDataByteLen(chArr[ci].Rows);
                layerPayload += chLens[ci];
            }
            channelLengthsPerLayer[li] = chLens;

            var recordHeaderLen = 16L + 2L + chArr.Length * (2L + (isPsb ? 8L : 4L)) + 12L + 4L + extraBytesPerLayer[li].Length;
            rawLayerInfoLen += recordHeaderLen + layerPayload;
        }

        var layerInfoPadding = (rawLayerInfoLen & 1L) != 0 ? 1L : 0L;
        var paddedLayerInfoLen = rawLayerInfoLen + layerInfoPadding;

        var layerInfoLenFieldSize = isPsb ? 8L : 4L;
        var layerMaskTotalLen = layerInfoLenFieldSize + paddedLayerInfoLen + 4L; // +4 for Global Layer Mask length

        WritePsbLength(fs, isPsb, layerMaskTotalLen);
        WritePsbLength(fs, isPsb, paddedLayerInfoLen);

        // Raw layer count: negative signals Section 5 contains transparency alpha channel
        WriteInt16BE(fs, (short)(hasTransparency ? -layerCount : layerCount));

        // All layer records (bottom to top)
        for (var li = 0; li < layerCount; li++)
        {
            var chArr = layerChannelsList[li];
            var chLens = channelLengthsPerLayer[li];
            var extraBytes = extraBytesPerLayer[li];

            WriteInt32BE(fs, 0); // Top
            WriteInt32BE(fs, 0); // Left
            WriteInt32BE(fs, h); // Bottom
            WriteInt32BE(fs, w); // Right
            WriteUInt16BE(fs, (ushort)chArr.Length);
            for (var ci = 0; ci < chArr.Length; ci++)
            {
                WriteInt16BE(fs, chArr[ci].ChannelId);
                WritePsbLength(fs, isPsb, chLens[ci]);
            }

            WriteAscii(fs, "8BIM");
            WriteAscii(fs, "norm");
            fs.WriteByte(255); // Opacity
            fs.WriteByte(0);   // Clipping: base
            fs.WriteByte(0);   // Flags: visible
            fs.WriteByte(0);   // Filler
            WriteUInt32BE(fs, (uint)extraBytes.Length);
            fs.Write(extraBytes);
        }

        // All layers' channel image data (matching record order)
        for (var li = 0; li < layerCount; li++)
        {
            var chArr = layerChannelsList[li];
            for (var ci = 0; ci < chArr.Length; ci++)
            {
                var rows = chArr[ci].Rows;
                WriteUInt16BE(fs, 1); // PackBits RLE
                for (var y = 0; y < h; y++)
                {
                    if (isPsb) WriteUInt32BE(fs, (uint)rows[y].Length);
                    else WriteUInt16BE(fs, (ushort)rows[y].Length);
                }
                for (var y = 0; y < h; y++)
                    fs.Write(rows[y]);
            }
        }

        if (layerInfoPadding > 0)
            fs.WriteByte(0);

        // Global Layer Mask Info (empty)
        WriteUInt32BE(fs, 0u);

        // ------------------------------------------------------------
        // Section 5: Merged Composite Image Data (PackBits RLE)
        // ------------------------------------------------------------
        WriteUInt16BE(fs, 1); // PackBits RLE
        var mergedList = new List<byte[][]>(5) { merged0, merged1, merged2 };
        if (isCmyk && merged3 != null) mergedList.Add(merged3);
        if (hasTransparency && mergedA != null) mergedList.Add(mergedA);
        var mergedChannels = mergedList.ToArray();

        // All scanline byte counts first (channel-major, matching Adobe PSD spec)
        foreach (var chRows in mergedChannels)
        {
            for (var y = 0; y < h; y++)
            {
                if (isPsb) WriteUInt32BE(fs, (uint)chRows[y].Length);
                else WriteUInt16BE(fs, (ushort)chRows[y].Length);
            }
        }
        // Followed by all compressed scanlines
        foreach (var chRows in mergedChannels)
        {
            for (var y = 0; y < h; y++)
                fs.Write(chRows[y]);
        }
    }

    private static readonly float[] SrgbTonalTable = BuildSrgbTonalTable();

    private static float[] BuildSrgbTonalTable()
    {
        var lut = new float[256];
        for (var i = 0; i < 256; i++)
            lut[i] = MathF.Pow(i / 255f, 1.26f);
        return lut;
    }

    /// <summary>
    /// Analytical zero-ICC fallback that separates straight 8-bit sRGB into Adobe Photoshop inverted 8-bit
    /// Coated CMYK bytes (<c>255 = 0% ink / paper white</c>, <c>0 = 100% ink</c>).
    /// Compensates magenta/cyan secondary blue absorption and delays skeleton black (GCR) on saturated hues
    /// so purples, violets, and blues stay clean instead of turning muddy gray.
    /// </summary>
    public static void ConvertSrgbToPsdCmykBytes(
        byte r, byte g, byte b,
        out byte psdC, out byte psdM, out byte psdY, out byte psdK)
    {
        if (r == 255 && g == 255 && b == 255)
        {
            psdC = 255;
            psdM = 255;
            psdY = 255;
            psdK = 255;
            return;
        }

        var rf = SrgbTonalTable[r];
        var gf = SrgbTonalTable[g];
        var bf = SrgbTonalTable[b];

        var c0 = 1f - rf;
        var m0 = 1f - gf;
        var y0 = 1f - bf;

        var maxCmy = Math.Max(c0, Math.Max(m0, y0));
        var minCmy = Math.Min(c0, Math.Min(m0, y0));
        var chroma = maxCmy - minCmy;

        var blueOverlap = Math.Max(0f, Math.Min(c0, m0) - y0);
        var greenOverlap = Math.Max(0f, Math.Min(c0, y0) - m0);
        var magBlueExcess = Math.Max(0f, m0 - y0);
        var cyanBlueExcess = Math.Max(0f, c0 - y0);

        // Compensate Coated process ink secondary absorption:
        // Magenta ink naturally absorbs ~40-50% blue light and Cyan absorbs some green/blue,
        // so subtracting that excess avoids polluting purples/violets with unwanted Yellow and Black ink.
        var cP = Math.Clamp(c0 - 0.06f * greenOverlap, 0f, 1f);
        var mP = Math.Clamp(m0 - 0.22f * blueOverlap, 0f, 1f);
        var yP = Math.Clamp(y0 - 0.80f * magBlueExcess - 0.24f * cyanBlueExcess, 0f, 1f);

        // Chroma-aware Skeleton Black GCR: keep K = 0 in light/mid saturated violets & pastels,
        // while allowing neutral grays and deep shadows (pupils, rich blacks) full black density.
        var kRaw = Math.Min(cP, Math.Min(mP, yP));
        var kStart = Math.Clamp(0.10f + 0.40f * chroma, 0.10f, 0.50f);
        var k = kRaw <= kStart ? 0f : 0.96f * MathF.Pow((kRaw - kStart) / (1f - kStart), 1.12f);
        var uca = kRaw > 0.56f ? 0.48f * MathF.Pow((kRaw - 0.56f) / 0.44f, 1.30f) : 0f;
        var gcrRemove = Math.Max(0f, k * 0.80f - uca);

        var c = Math.Clamp(cP - gcrRemove * 0.90f, 0f, 1f);
        var m = Math.Clamp(mP - gcrRemove * 1.02f, 0f, 1f);
        var y = Math.Clamp(yP - gcrRemove * 1.04f, 0f, 1f);

        var cmySum = c + m + y;
        if (cmySum + k > 3.00f && cmySum > 0.001f)
        {
            var scale = (3.00f - k) / cmySum;
            c *= scale;
            m *= scale;
            y *= scale;
        }

        psdC = (byte)Math.Clamp((int)MathF.Round((1f - c) * 255f), 0, 255);
        psdM = (byte)Math.Clamp((int)MathF.Round((1f - m) * 255f), 0, 255);
        psdY = (byte)Math.Clamp((int)MathF.Round((1f - y) * 255f), 0, 255);
        psdK = (byte)Math.Clamp((int)MathF.Round((1f - k) * 255f), 0, 255);
    }

    private static unsafe bool FillStraightChannelsFromBgraRow(
        IntPtr basePtr, int rowBytes, int y, int w, bool isPremul, bool isCmyk, PsdCmykSeparator? cmykSeparator,
        byte[] c0Out, byte[] c1Out, byte[] c2Out, byte[]? c3Out, byte[] aOut)
    {
        var row = (byte*)basePtr + (long)y * rowBytes;
        var anyTrans = false;
        for (var x = 0; x < w; x++)
        {
            var off = x * 4;
            var b = row[off];
            var g = row[off + 1];
            var r = row[off + 2];
            var a = row[off + 3];
            if (a < 255) anyTrans = true;
            if (isPremul && a > 0 && a < 255)
            {
                var half = a >> 1;
                r = (byte)Math.Min(255, (r * 255 + half) / a);
                g = (byte)Math.Min(255, (g * 255 + half) / a);
                b = (byte)Math.Min(255, (b * 255 + half) / a);
            }
            else if (a == 0)
            {
                r = 0; g = 0; b = 0;
            }

            WriteLayerPixelChannels(x, r, g, b, a, isCmyk, cmykSeparator, c0Out, c1Out, c2Out, c3Out, aOut);
        }
        return anyTrans;
    }

    private static bool FillStraightChannelsFromArgbRow(
        int[] argb, int y, int w, bool isCmyk, PsdCmykSeparator? cmykSeparator,
        byte[] c0Out, byte[] c1Out, byte[] c2Out, byte[]? c3Out, byte[] aOut)
    {
        var off = y * w;
        var anyTrans = false;
        for (var x = 0; x < w; x++)
        {
            var px = argb[off + x];
            var a = (byte)((px >> 24) & 0xFF);
            if (a < 255) anyTrans = true;
            var r = a == 0 ? (byte)0 : (byte)((px >> 16) & 0xFF);
            var g = a == 0 ? (byte)0 : (byte)((px >> 8) & 0xFF);
            var b = a == 0 ? (byte)0 : (byte)(px & 0xFF);
            WriteLayerPixelChannels(x, r, g, b, a, isCmyk, cmykSeparator, c0Out, c1Out, c2Out, c3Out, aOut);
        }
        return anyTrans;
    }

    private static void WriteLayerPixelChannels(
        int x, byte r, byte g, byte b, byte a, bool isCmyk, PsdCmykSeparator? cmykSeparator,
        byte[] c0Out, byte[] c1Out, byte[] c2Out, byte[]? c3Out, byte[] aOut)
    {
        if (isCmyk)
        {
            if (a == 0)
            {
                c0Out[x] = 255;
                c1Out[x] = 255;
                c2Out[x] = 255;
                c3Out![x] = 255;
            }
            else if (cmykSeparator != null)
            {
                cmykSeparator.ConvertSrgbToPsdCmykBytes(r, g, b, out c0Out[x], out c1Out[x], out c2Out[x], out c3Out![x]);
            }
            else
            {
                ConvertSrgbToPsdCmykBytes(r, g, b, out c0Out[x], out c1Out[x], out c2Out[x], out c3Out![x]);
            }
        }
        else
        {
            c0Out[x] = r;
            c1Out[x] = g;
            c2Out[x] = b;
        }
        aOut[x] = a;
    }

    private static unsafe bool RowHasTransparencyBgra(IntPtr basePtr, int rowBytes, int y, int w)
    {
        var row = (byte*)basePtr + (long)y * rowBytes;
        for (var x = 0; x < w; x++)
        {
            if (row[x * 4 + 3] < 255) return true;
        }
        return false;
    }

    private static bool RowHasTransparencyArgb(int[] argb, int y, int w)
    {
        var off = y * w;
        for (var x = 0; x < w; x++)
        {
            if (((argb[off + x] >> 24) & 0xFF) < 255) return true;
        }
        return false;
    }

    private static unsafe void FillWhiteMattedChannelsFromBgraRow(
        IntPtr basePtr, int rowBytes, int y, int w, bool isPremul, bool isCmyk, PsdCmykSeparator? cmykSeparator,
        byte[] c0Out, byte[] c1Out, byte[] c2Out, byte[]? c3Out, byte[]? aOut = null)
    {
        var row = (byte*)basePtr + (long)y * rowBytes;
        for (var x = 0; x < w; x++)
        {
            var off = x * 4;
            var b = (int)row[off];
            var g = (int)row[off + 1];
            var r = (int)row[off + 2];
            var a = (int)row[off + 3];
            if (aOut != null) aOut[x] = (byte)a;
            if (a < 255)
            {
                var inv = 255 - a;
                if (isPremul)
                {
                    r = Math.Min(255, r + inv);
                    g = Math.Min(255, g + inv);
                    b = Math.Min(255, b + inv);
                }
                else
                {
                    r = (r * a + 255 * inv + 127) / 255;
                    g = (g * a + 255 * inv + 127) / 255;
                    b = (b * a + 255 * inv + 127) / 255;
                }
            }
            WriteMattedPixelChannels(x, (byte)r, (byte)g, (byte)b, isCmyk, cmykSeparator, c0Out, c1Out, c2Out, c3Out);
        }
    }

    private static void FillWhiteMattedChannelsFromArgbRow(
        int[] argb, int y, int w, bool isCmyk, PsdCmykSeparator? cmykSeparator,
        byte[] c0Out, byte[] c1Out, byte[] c2Out, byte[]? c3Out, byte[]? aOut = null)
    {
        var off = y * w;
        for (var x = 0; x < w; x++)
        {
            var px = argb[off + x];
            var a = (px >> 24) & 0xFF;
            if (aOut != null) aOut[x] = (byte)a;
            var r = (px >> 16) & 0xFF;
            var g = (px >> 8) & 0xFF;
            var b = px & 0xFF;
            if (a < 255)
            {
                var inv = 255 - a;
                r = (r * a + 255 * inv + 127) / 255;
                g = (g * a + 255 * inv + 127) / 255;
                b = (b * a + 255 * inv + 127) / 255;
            }
            WriteMattedPixelChannels(x, (byte)r, (byte)g, (byte)b, isCmyk, cmykSeparator, c0Out, c1Out, c2Out, c3Out);
        }
    }

    private static void WriteMattedPixelChannels(
        int x, byte r, byte g, byte b, bool isCmyk, PsdCmykSeparator? cmykSeparator,
        byte[] c0Out, byte[] c1Out, byte[] c2Out, byte[]? c3Out)
    {
        if (isCmyk)
        {
            if (cmykSeparator != null)
                cmykSeparator.ConvertSrgbToPsdCmykBytes(r, g, b, out c0Out[x], out c1Out[x], out c2Out[x], out c3Out![x]);
            else
                ConvertSrgbToPsdCmykBytes(r, g, b, out c0Out[x], out c1Out[x], out c2Out[x], out c3Out![x]);
        }
        else
        {
            c0Out[x] = r;
            c1Out[x] = g;
            c2Out[x] = b;
        }
    }

    private static byte[] BuildImageResourcesSection(double dpi, byte[]? iccProfileBytes)
    {
        var iccLen = iccProfileBytes is { Length: >= 132 } ? iccProfileBytes.Length : 0;
        using var ms = new MemoryStream(32 + (iccLen > 0 ? 12 + iccLen + 1 : 0));

        // 0x03ED: ResolutionInfo
        WriteAscii(ms, "8BIM");
        WriteUInt16BE(ms, 0x03ED);
        ms.WriteByte(0); // Empty Pascal name
        ms.WriteByte(0); // Pad name to 2 bytes
        WriteUInt32BE(ms, 16u);

        var fixedPpi = (uint)Math.Round(dpi * 65536.0);
        WriteUInt32BE(ms, fixedPpi); // hRes (16.16 fixed)
        WriteUInt16BE(ms, 1);        // hResUnit: pixels per inch
        WriteUInt16BE(ms, 2);        // widthUnit: cm
        WriteUInt32BE(ms, fixedPpi); // vRes (16.16 fixed)
        WriteUInt16BE(ms, 1);        // vResUnit: pixels per inch
        WriteUInt16BE(ms, 2);        // heightUnit: cm

        // 0x040F: Embedded ICC Profile (so Photoshop opens the CMYK document in the exact matching color space)
        if (iccLen > 0 && iccProfileBytes != null)
        {
            WriteAscii(ms, "8BIM");
            WriteUInt16BE(ms, 0x040F);
            ms.WriteByte(0); // Empty Pascal name
            ms.WriteByte(0); // Pad name to 2 bytes
            WriteUInt32BE(ms, (uint)iccLen);
            ms.Write(iccProfileBytes, 0, iccLen);
            if ((iccLen & 1) != 0)
                ms.WriteByte(0); // Image resource block data must be padded to even length
        }

        return ms.ToArray();
    }

    private static byte[] BuildLayerExtraData(string unicodeName, string asciiFallback)
    {
        using var ms = new MemoryStream(96);
        WriteUInt32BE(ms, 0u); // Layer mask data (none)
        WriteUInt32BE(ms, 0u); // Layer blending ranges (none)

        // Pascal string padded to 4-byte multiple
        var asciiBytes = Encoding.ASCII.GetBytes(asciiFallback.Length > 250 ? asciiFallback[..250] : asciiFallback);
        ms.WriteByte((byte)asciiBytes.Length);
        ms.Write(asciiBytes);
        var pascalTotal = 1 + asciiBytes.Length;
        var pascalPad = (4 - (pascalTotal % 4)) % 4;
        for (var i = 0; i < pascalPad; i++)
            ms.WriteByte(0);

        // Additional Layer Information: UTF-16BE Unicode Layer Name ('luni')
        var cleanName = string.IsNullOrWhiteSpace(unicodeName) ? asciiFallback : unicodeName;
        var utf16 = Encoding.BigEndianUnicode.GetBytes(cleanName);
        var rawLuniLen = 4 + utf16.Length;
        var luniPad = (4 - (rawLuniLen % 4)) % 4;
        WriteAscii(ms, "8BIM");
        WriteAscii(ms, "luni");
        WriteUInt32BE(ms, (uint)(rawLuniLen + luniPad));
        WriteUInt32BE(ms, (uint)cleanName.Length);
        ms.Write(utf16);
        for (var i = 0; i < luniPad; i++)
            ms.WriteByte(0);

        return ms.ToArray();
    }

    internal static byte[] EncodePackBitsRow(ReadOnlySpan<byte> row)
    {
        var len = row.Length;
        if (len == 0) return Array.Empty<byte>();
        var outBuf = new List<byte>(len + (len / 128) + 2);
        var i = 0;
        while (i < len)
        {
            var run = 1;
            while (i + run < len && run < 128 && row[i + run] == row[i])
                run++;
            if (run >= 3)
            {
                outBuf.Add(unchecked((byte)(-(run - 1))));
                outBuf.Add(row[i]);
                i += run;
                continue;
            }

            var litStart = i;
            while (i < len && (i - litStart) < 128)
            {
                if (i + 2 < len && row[i] == row[i + 1] && row[i] == row[i + 2])
                    break;
                i++;
            }
            var litLen = i - litStart;
            outBuf.Add((byte)(litLen - 1));
            for (var k = 0; k < litLen; k++)
                outBuf.Add(row[litStart + k]);
        }
        return outBuf.ToArray();
    }

    private static void WriteAscii(Stream s, string ascii)
    {
        Span<byte> buf = stackalloc byte[ascii.Length];
        for (var i = 0; i < ascii.Length; i++)
            buf[i] = (byte)ascii[i];
        s.Write(buf);
    }

    private static void WriteUInt16BE(Stream s, ushort val)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteInt16BE(Stream s, short val)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteUInt32BE(Stream s, uint val)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteInt32BE(Stream s, int val)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WritePsbLength(Stream s, bool isPsb, long val)
    {
        if (isPsb)
        {
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buf, (ulong)val);
            s.Write(buf);
        }
        else
        {
            WriteUInt32BE(s, (uint)val);
        }
    }
}
