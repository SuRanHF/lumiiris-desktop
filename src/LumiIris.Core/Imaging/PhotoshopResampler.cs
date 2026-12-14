using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SkiaSharp;

namespace LumiIris.Core.Imaging;

/// <summary>
/// Separable 2-pass Photoshop-grade Bicubic / Bicubic Sharper resampler with
/// adaptive antialiasing support, alpha-weighted premultiplied filtering,
/// and local neighborhood min/max clamping (zero color overshoot, zero dark edge fringes).
/// </summary>
public static class PhotoshopResampler
{
    private readonly record struct Tap(int Index, float Weight);

    private static float KeysCubic(float x, float a)
    {
        x = MathF.Abs(x);
        if (x < 1f)
            return ((a + 2f) * x - (a + 3f)) * x * x + 1f;
        if (x < 2f)
            return (((a * x - 5f * a) * x + 8f * a) * x - 4f * a);
        return 0f;
    }

    private static Tap[][] BuildAxisContributors(int srcLen, int dstLen)
    {
        var table = new Tap[dstLen][];
        if (dstLen == srcLen)
        {
            for (var i = 0; i < dstLen; i++)
                table[i] = [new Tap(i, 1f)];
            return table;
        }

        var scale = (float)dstLen / srcLen;
        var isDownscale = dstLen < srcLen;
        var a = isDownscale ? -0.75f : -0.5f; // Bicubic Sharper on downscale, Bicubic on upscale
        var filterScale = isDownscale ? MathF.Max(scale, 1f / 16f) : 1f;
        var support = 2f / filterScale;

        var merged = new Dictionary<int, float>(16);
        var taps = new List<Tap>(16);

        for (var dstIdx = 0; dstIdx < dstLen; dstIdx++)
        {
            var center = (dstIdx + 0.5f) / scale - 0.5f;
            var start = (int)MathF.Floor(center - support);
            var end = (int)MathF.Ceiling(center + support);

            merged.Clear();
            taps.Clear();
            var weightSum = 0f;

            for (var rawSrc = start; rawSrc <= end; rawSrc++)
            {
                var w = KeysCubic((rawSrc - center) * filterScale, a);
                if (MathF.Abs(w) < 1e-7f) continue;
                var clamped = Math.Clamp(rawSrc, 0, srcLen - 1);
                if (merged.TryGetValue(clamped, out var existing))
                    merged[clamped] = existing + w;
                else
                    merged[clamped] = w;
                weightSum += w;
            }

            if (merged.Count == 0 || MathF.Abs(weightSum) < 1e-6f)
            {
                var nearest = Math.Clamp((int)MathF.Round(center), 0, srcLen - 1);
                table[dstIdx] = [new Tap(nearest, 1f)];
                continue;
            }

            var invSum = 1f / weightSum;
            foreach (var kv in merged)
            {
                var norm = kv.Value * invSum;
                if (MathF.Abs(norm) >= 1e-7f)
                    taps.Add(new Tap(kv.Key, norm));
            }

            if (taps.Count == 0)
            {
                var nearest = Math.Clamp((int)MathF.Round(center), 0, srcLen - 1);
                table[dstIdx] = [new Tap(nearest, 1f)];
            }
            else
            {
                taps.Sort((x, y) => x.Index.CompareTo(y.Index));
                table[dstIdx] = taps.ToArray();
            }
        }

        return table;
    }

    public static SKBitmap Resize(SKBitmap source, int targetW, int targetH)
    {
        var srcW = Math.Max(1, source.Width);
        var srcH = Math.Max(1, source.Height);
        var dstW = Math.Max(1, targetW);
        var dstH = Math.Max(1, targetH);

        if (srcW == dstW && srcH == dstH)
            return SkiaBitmapCodec.CloneExact(source);

        var srcPixels = SkiaBitmapCodec.ReadArgbPixels(source);
        var dstPixels = ResizeArgb(srcPixels, srcW, srcH, dstW, dstH);
        return SkiaBitmapCodec.CreateBitmapFromArgb(dstPixels, dstW, dstH);
    }

    public static int[] ResizeArgb(int[] srcPixels, int srcW, int srcH, int dstW, int dstH)
    {
        srcW = Math.Max(1, srcW);
        srcH = Math.Max(1, srcH);
        dstW = Math.Max(1, dstW);
        dstH = Math.Max(1, dstH);

        if (srcW == dstW && srcH == dstH)
        {
            var copy = new int[srcW * srcH];
            Array.Copy(srcPixels, copy, Math.Min(srcPixels.Length, copy.Length));
            return copy;
        }

        var xContrib = BuildAxisContributors(srcW, dstW);
        var yContrib = BuildAxisContributors(srcH, dstH);

        // Pass 1: Horizontal srcW -> dstW (float[4] A,R,G,B per pixel avoids 8-bit intermediate rounding)
        var tmp = new float[dstW * srcH * 4];
        var parallelPass1 = (long)dstW * srcH >= 16_384;

        void ProcessPass1Row(int y)
        {
            var srcRowOff = y * srcW;
            var tmpRowOff = y * dstW * 4;
            for (var x = 0; x < dstW; x++)
            {
                var rowTaps = xContrib[x];
                float minA = 255f, maxA = 0f;
                float totalSumA = 0f;
                float validSumA = 0f, sumPR = 0f, sumPG = 0f, sumPB = 0f;
                float posA = 0f, posPR = 0f, posPG = 0f, posPB = 0f;
                float minR = 255f, maxR = 0f;
                float minG = 255f, maxG = 0f;
                float minB = 255f, maxB = 0f;
                var hasValidRgb = false;

                for (var t = 0; t < rowTaps.Length; t++)
                {
                    var tap = rowTaps[t];
                    var px = srcPixels[srcRowOff + tap.Index];
                    var a = (float)((px >> 24) & 0xFF);
                    var w = tap.Weight;
                    if (a < minA) minA = a;
                    if (a > maxA) maxA = a;
                    totalSumA += w * a;

                    if (a > 0.5f)
                    {
                        hasValidRgb = true;
                        var r = (float)((px >> 16) & 0xFF);
                        var g = (float)((px >> 8) & 0xFF);
                        var b = (float)(px & 0xFF);

                        if (r < minR) minR = r; if (r > maxR) maxR = r;
                        if (g < minG) minG = g; if (g > maxG) maxG = g;
                        if (b < minB) minB = b; if (b > maxB) maxB = b;

                        var wa = w * a;
                        validSumA += wa;
                        sumPR += wa * r;
                        sumPG += wa * g;
                        sumPB += wa * b;

                        if (w > 0f)
                        {
                            var pwa = w * a;
                            posA += pwa;
                            posPR += pwa * r;
                            posPG += pwa * g;
                            posPB += pwa * b;
                        }
                    }
                }

                var outIdx = tmpRowOff + x * 4;
                var outA = Math.Clamp(totalSumA, minA, maxA);
                if (outA <= 0.5f || !hasValidRgb)
                {
                    tmp[outIdx] = 0f;
                    tmp[outIdx + 1] = 0f;
                    tmp[outIdx + 2] = 0f;
                    tmp[outIdx + 3] = 0f;
                    continue;
                }

                float rawR, rawG, rawB;
                if (validSumA > 1f)
                {
                    var inv = 1f / validSumA;
                    rawR = sumPR * inv;
                    rawG = sumPG * inv;
                    rawB = sumPB * inv;
                }
                else if (posA > 1e-4f)
                {
                    var inv = 1f / posA;
                    rawR = posPR * inv;
                    rawG = posPG * inv;
                    rawB = posPB * inv;
                }
                else
                {
                    rawR = minR;
                    rawG = minG;
                    rawB = minB;
                }

                tmp[outIdx] = outA;
                tmp[outIdx + 1] = Math.Clamp(rawR, minR, maxR);
                tmp[outIdx + 2] = Math.Clamp(rawG, minG, maxG);
                tmp[outIdx + 3] = Math.Clamp(rawB, minB, maxB);
            }
        }

        if (parallelPass1)
            Parallel.For(0, srcH, ProcessPass1Row);
        else
            for (var y = 0; y < srcH; y++) ProcessPass1Row(y);

        // Pass 2: Vertical srcH -> dstH
        var dstPixels = new int[dstW * dstH];
        var parallelPass2 = (long)dstW * dstH >= 16_384;

        void ProcessPass2Row(int y)
        {
            var colTaps = yContrib[y];
            var dstRowOff = y * dstW;
            for (var x = 0; x < dstW; x++)
            {
                float minA = 255f, maxA = 0f;
                float totalSumA = 0f;
                float validSumA = 0f, sumPR = 0f, sumPG = 0f, sumPB = 0f;
                float posA = 0f, posPR = 0f, posPG = 0f, posPB = 0f;
                float minR = 255f, maxR = 0f;
                float minG = 255f, maxG = 0f;
                float minB = 255f, maxB = 0f;
                var hasValidRgb = false;

                for (var t = 0; t < colTaps.Length; t++)
                {
                    var tap = colTaps[t];
                    var idx = (tap.Index * dstW + x) * 4;
                    var a = tmp[idx];
                    var w = tap.Weight;
                    if (a < minA) minA = a;
                    if (a > maxA) maxA = a;
                    totalSumA += w * a;

                    if (a > 0.5f)
                    {
                        hasValidRgb = true;
                        var r = tmp[idx + 1];
                        var g = tmp[idx + 2];
                        var b = tmp[idx + 3];

                        if (r < minR) minR = r; if (r > maxR) maxR = r;
                        if (g < minG) minG = g; if (g > maxG) maxG = g;
                        if (b < minB) minB = b; if (b > maxB) maxB = b;

                        var wa = w * a;
                        validSumA += wa;
                        sumPR += wa * r;
                        sumPG += wa * g;
                        sumPB += wa * b;

                        if (w > 0f)
                        {
                            var pwa = w * a;
                            posA += pwa;
                            posPR += pwa * r;
                            posPG += pwa * g;
                            posPB += pwa * b;
                        }
                    }
                }

                var outA = Math.Clamp(totalSumA, minA, maxA);
                if (outA <= 0.5f || !hasValidRgb)
                {
                    dstPixels[dstRowOff + x] = 0;
                    continue;
                }

                float rawR, rawG, rawB;
                if (validSumA > 1f)
                {
                    var inv = 1f / validSumA;
                    rawR = sumPR * inv;
                    rawG = sumPG * inv;
                    rawB = sumPB * inv;
                }
                else if (posA > 1e-4f)
                {
                    var inv = 1f / posA;
                    rawR = posPR * inv;
                    rawG = posPG * inv;
                    rawB = posPB * inv;
                }
                else
                {
                    rawR = minR;
                    rawG = minG;
                    rawB = minB;
                }

                var ia = Math.Clamp((int)MathF.Round(outA), 0, 255);
                if (ia == 0)
                {
                    dstPixels[dstRowOff + x] = 0;
                    continue;
                }
                var ir = Math.Clamp((int)MathF.Round(Math.Clamp(rawR, minR, maxR)), 0, 255);
                var ig = Math.Clamp((int)MathF.Round(Math.Clamp(rawG, minG, maxG)), 0, 255);
                var ib = Math.Clamp((int)MathF.Round(Math.Clamp(rawB, minB, maxB)), 0, 255);
                dstPixels[dstRowOff + x] = (ia << 24) | (ir << 16) | (ig << 8) | ib;
            }
        }

        if (parallelPass2)
            Parallel.For(0, dstH, ProcessPass2Row);
        else
            for (var y = 0; y < dstH; y++) ProcessPass2Row(y);

        return dstPixels;
    }
}

/// <summary>
/// Reads and injects standard PNG physical pixel dimension (pHYs) chunks so exported
/// PNGs preserve exact print PPI & physical millimeter scale in Photoshop and layout tools.
/// </summary>
public static class PngMetadataHelper
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly byte[] PhysTypeBytes = "pHYs"u8.ToArray();
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (var n = 0u; n < 256u; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1u) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in chunkType)
            c = CrcTable[(c ^ b) & 0xFFu] ^ (c >> 8);
        foreach (var b in data)
            c = CrcTable[(c ^ b) & 0xFFu] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    public static byte[] InjectPhysDpiChunk(byte[] pngBytes, int dpi)
    {
        if (dpi <= 0 || pngBytes.Length < 33 || !pngBytes.AsSpan(0, 8).SequenceEqual(PngSignature))
            return pngBytes;

        var firstLen = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(8, 4));
        var firstType = pngBytes.AsSpan(12, 4);
        if (!firstType.SequenceEqual("IHDR"u8) || 8L + 12L + firstLen > pngBytes.Length)
            return pngBytes;

        var ppm = Math.Max(1u, (uint)Math.Round(dpi / 0.0254));
        Span<byte> physPayload = stackalloc byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(physPayload[..4], ppm);
        BinaryPrimitives.WriteUInt32BigEndian(physPayload[4..8], ppm);
        physPayload[8] = 1; // unit = meters

        var crc = ComputeCrc32(PhysTypeBytes, physPayload);
        Span<byte> physHeader = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(physHeader[..4], 9u);
        PhysTypeBytes.CopyTo(physHeader[4..8]);
        Span<byte> physCrc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(physCrc, crc);

        using var ms = new MemoryStream(pngBytes.Length + 21);
        ms.Write(PngSignature);

        var offset = 8;
        var injected = false;
        while (offset + 12 <= pngBytes.Length)
        {
            var chunkLenU = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(offset, 4));
            if (chunkLenU > int.MaxValue || offset + 12L + chunkLenU > pngBytes.Length)
                return pngBytes;

            var chunkLen = (int)chunkLenU;
            var totalChunkBytes = 12 + chunkLen;
            var typeSpan = pngBytes.AsSpan(offset + 4, 4);

            if (!typeSpan.SequenceEqual(PhysTypeBytes))
            {
                ms.Write(pngBytes, offset, totalChunkBytes);
                if (!injected && typeSpan.SequenceEqual("IHDR"u8))
                {
                    ms.Write(physHeader);
                    ms.Write(physPayload);
                    ms.Write(physCrc);
                    injected = true;
                }
            }

            offset += totalChunkBytes;
            if (typeSpan.SequenceEqual("IEND"u8))
                break;
        }

        return injected ? ms.ToArray() : pngBytes;
    }

    public static int? TryReadPhysDpi(ReadOnlySpan<byte> pngBytes)
    {
        if (pngBytes.Length < 33 || !pngBytes[..8].SequenceEqual(PngSignature))
            return null;

        var offset = 8;
        while (offset + 12 <= pngBytes.Length)
        {
            var chunkLenU = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.Slice(offset, 4));
            if (chunkLenU > int.MaxValue || offset + 12L + chunkLenU > pngBytes.Length)
                return null;

            var chunkLen = (int)chunkLenU;
            var typeSpan = pngBytes.Slice(offset + 4, 4);
            if (typeSpan.SequenceEqual(PhysTypeBytes) && chunkLen == 9)
            {
                var payload = pngBytes.Slice(offset + 8, 9);
                if (payload[8] != 1) return null;
                var ppmX = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                var ppmY = BinaryPrimitives.ReadUInt32BigEndian(payload[4..8]);
                var avgPpm = ppmX > 0 && ppmY > 0 ? (ppmX + ppmY) * 0.5 : Math.Max(ppmX, ppmY);
                return avgPpm > 0 ? (int)Math.Round(avgPpm * 0.0254) : null;
            }

            offset += 12 + chunkLen;
            if (typeSpan.SequenceEqual("IEND"u8))
                break;
        }
        return null;
    }

    public readonly record struct PhysicalImageResolution(double PpiX, double PpiY, bool HasExplicitMetadata);

    public static PhysicalImageResolution ReadImagePhysicalResolution(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new PhysicalImageResolution(300.0, 300.0, false);
        try
        {
            var len = new FileInfo(filePath).Length;
            var toRead = (int)Math.Min(len, 2L * 1024L * 1024L);
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[toRead];
            var read = 0;
            while (read < toRead)
            {
                var n = fs.Read(buf, read, toRead - read);
                if (n <= 0) break;
                read += n;
            }
            return ReadImagePhysicalResolution(buf.AsSpan(0, read));
        }
        catch
        {
            return new PhysicalImageResolution(300.0, 300.0, false);
        }
    }

    public static PhysicalImageResolution ReadImagePhysicalResolution(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 33 && bytes[..8].SequenceEqual(PngSignature))
        {
            if (TryReadPngResolution(bytes) is { } pngRes)
                return pngRes;
        }
        else if (bytes.Length >= 16 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            if (TryReadJpegResolution(bytes) is { } jpgRes)
                return jpgRes;
        }
        else if (bytes.Length >= 54 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            var xPpm = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(38, 4));
            var yPpm = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(42, 4));
            if (xPpm > 100 || yPpm > 100)
            {
                var px = (xPpm > 100 ? xPpm : yPpm) * 0.0254;
                var py = (yPpm > 100 ? yPpm : xPpm) * 0.0254;
                if (px is >= 18.0 and <= 9600.0 && py is >= 18.0 and <= 9600.0)
                    return new PhysicalImageResolution(px, py, true);
            }
        }
        return new PhysicalImageResolution(300.0, 300.0, false);
    }

    private static PhysicalImageResolution? TryReadPngResolution(ReadOnlySpan<byte> png)
    {
        PhysicalImageResolution? exifRes = null;
        PhysicalImageResolution? xmpRes = null;
        var offset = 8;
        while (offset + 12 <= png.Length)
        {
            var chunkLenU = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(offset, 4));
            if (chunkLenU > int.MaxValue || offset + 12L + chunkLenU > png.Length)
                break;

            var chunkLen = (int)chunkLenU;
            var typeSpan = png.Slice(offset + 4, 4);
            var payload = png.Slice(offset + 8, chunkLen);

            if (typeSpan.SequenceEqual(PhysTypeBytes) && chunkLen == 9 && payload[8] == 1)
            {
                var ppmX = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                var ppmY = BinaryPrimitives.ReadUInt32BigEndian(payload[4..8]);
                if (ppmX > 0 || ppmY > 0)
                {
                    var ppiX = (ppmX > 0 ? ppmX : ppmY) * 0.0254;
                    var ppiY = (ppmY > 0 ? ppmY : ppmX) * 0.0254;
                    if (ppiX is >= 18.0 and <= 9600.0 && ppiY is >= 18.0 and <= 9600.0)
                        return new PhysicalImageResolution(ppiX, ppiY, true);
                }
            }
            else if (typeSpan.SequenceEqual("eXIf"u8))
            {
                exifRes ??= TryParseTiffResolution(payload);
            }
            else if ((typeSpan.SequenceEqual("iTXt"u8) || typeSpan.SequenceEqual("tEXt"u8)) &&
                     chunkLen is >= 24 and <= 256 * 1024)
            {
                xmpRes ??= TryParseXmpResolution(payload);
            }

            offset += 12 + chunkLen;
            if (typeSpan.SequenceEqual("IEND"u8) || typeSpan.SequenceEqual("IDAT"u8))
                break;
        }
        return exifRes ?? xmpRes;
    }

    private static PhysicalImageResolution? TryReadJpegResolution(ReadOnlySpan<byte> jpg)
    {
        PhysicalImageResolution? jfifRes = null;
        var pos = 2;
        while (pos + 4 <= jpg.Length)
        {
            if (jpg[pos] != 0xFF) break;
            while (pos < jpg.Length && jpg[pos] == 0xFF) pos++;
            if (pos >= jpg.Length) break;
            var marker = jpg[pos++];
            if (marker is 0xD8 or 0xD9 or 0x00 || marker is >= 0xD0 and <= 0xD7) continue;
            if (marker == 0xDA) break; // SOS: image scan starts
            if (pos + 2 > jpg.Length) break;

            var segLen = BinaryPrimitives.ReadUInt16BigEndian(jpg.Slice(pos, 2));
            if (segLen < 2 || pos + segLen > jpg.Length) break;
            var payload = jpg.Slice(pos + 2, segLen - 2);

            if (marker == 0xE1 && payload.Length >= 14 && payload[..6].SequenceEqual("Exif\0\0"u8))
            {
                if (TryParseTiffResolution(payload[6..]) is { } exifRes)
                    return exifRes;
            }
            else if (marker == 0xE0 && payload.Length >= 14 && payload[..5].SequenceEqual("JFIF\0"u8))
            {
                var units = payload[7];
                var xDen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(8, 2));
                var yDen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(10, 2));
                if (units is 1 or 2 && (xDen > 0 || yDen > 0))
                {
                    var factor = units == 2 ? 2.54 : 1.0;
                    var px = (xDen > 0 ? xDen : yDen) * factor;
                    var py = (yDen > 0 ? yDen : xDen) * factor;
                    if (px is >= 18.0 and <= 9600.0 && py is >= 18.0 and <= 9600.0)
                        jfifRes ??= new PhysicalImageResolution(px, py, true);
                }
            }

            pos += segLen;
        }
        return jfifRes;
    }

    private static PhysicalImageResolution? TryParseTiffResolution(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 10) return null;
        bool little;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I' && tiff[2] == 42 && tiff[3] == 0) little = true;
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M' && tiff[2] == 0 && tiff[3] == 42) little = false;
        else return null;

        static ushort U16(ReadOnlySpan<byte> data, int off, bool isLe) => isLe
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(off, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(off, 2));
        static uint U32(ReadOnlySpan<byte> data, int off, bool isLe) => isLe
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.Slice(off, 4));

        var ifdOffset = (int)Math.Min(tiff.Length, U32(tiff, 4, little));
        if (ifdOffset + 2 > tiff.Length) return null;
        var count = U16(tiff, ifdOffset, little);
        double xRes = 0, yRes = 0;
        var unit = 2; // default inch in TIFF

        for (var i = 0; i < count; i++)
        {
            var entry = ifdOffset + 2 + i * 12;
            if (entry + 12 > tiff.Length) break;
            var tag = U16(tiff, entry, little);
            var type = U16(tiff, entry + 2, little);
            var cnt = U32(tiff, entry + 4, little);
            if (tag is 0x011A or 0x011B && type == 5 && cnt >= 1)
            {
                var valOff = (int)Math.Min(tiff.Length, U32(tiff, entry + 8, little));
                if (valOff + 8 <= tiff.Length)
                {
                    var num = U32(tiff, valOff, little);
                    var den = U32(tiff, valOff + 4, little);
                    if (den > 0)
                    {
                        var val = num / (double)den;
                        if (tag == 0x011A) xRes = val;
                        else yRes = val;
                    }
                }
            }
            else if (tag == 0x0128 && type == 3 && cnt >= 1)
            {
                unit = U16(tiff, entry + 8, little);
            }
        }

        if ((xRes > 0 || yRes > 0) && unit is 2 or 3)
        {
            var factor = unit == 3 ? 2.54 : 1.0;
            var px = (xRes > 0 ? xRes : yRes) * factor;
            var py = (yRes > 0 ? yRes : xRes) * factor;
            if (px is >= 18.0 and <= 9600.0 && py is >= 18.0 and <= 9600.0)
                return new PhysicalImageResolution(px, py, true);
        }
        return null;
    }

    private static PhysicalImageResolution? TryParseXmpResolution(ReadOnlySpan<byte> payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        if (!text.Contains("XResolution", StringComparison.Ordinal)) return null;
        var mx = Regex.Match(text, @"tiff:XResolution[=>\s""]+(\d+)(?:/(\d+))?");
        if (!mx.Success || !double.TryParse(mx.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var nx))
            return null;
        if (mx.Groups[2].Success && double.TryParse(mx.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dx) && dx > 0)
            nx /= dx;

        var ny = nx;
        var my = Regex.Match(text, @"tiff:YResolution[=>\s""]+(\d+)(?:/(\d+))?");
        if (my.Success && double.TryParse(my.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var nyp))
        {
            if (my.Groups[2].Success && double.TryParse(my.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dy) && dy > 0)
                nyp /= dy;
            ny = nyp;
        }

        var mu = Regex.Match(text, @"tiff:ResolutionUnit[=>\s""]+(\d+)");
        var factor = mu.Success && mu.Groups[1].Value == "3" ? 2.54 : 1.0;
        var px = nx * factor;
        var py = ny * factor;
        return px is >= 18.0 and <= 9600.0 && py is >= 18.0 and <= 9600.0
            ? new PhysicalImageResolution(px, py, true)
            : null;
    }
}
