using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LumiIris.Core.Psd;

internal static class PsdMath
{
    public static int RoundToInt(float v) => (int)MathF.Floor(v + 0.5f);
    public static int RoundToInt(double v) => (int)Math.Floor(v + 0.5);
}

/// <summary>
/// Pure C# ICC color profile &amp; pixel channel converter aligned with Adobe Photoshop's
/// internal D50/D65 color management math:
/// - Reads ICC profiles embedded in PSD Image Resource <c>0x040F</c> (<c>Display P3</c>, <c>Adobe RGB</c>,
///   <c>ProPhoto RGB</c>, <c>CMYK A2B0</c> <c>mft1</c>/<c>mft2</c>/<c>mAB </c>, <c>Grayscale kTRC</c>).
/// - Converts <c>RGB</c>, <c>CMYK</c>, <c>Grayscale</c>, <c>Indexed</c>, <c>Duotone</c>, and <c>CIE Lab</c> channels to sRGB.
/// - Un-premultiplies Photoshop Section 5 white-matte composite transparency when <c>rawLayerCount &lt; 0</c>.
/// </summary>
public sealed class PsdColorConverter
{
    public PsdColorMode ColorMode { get; }
    public string ProfileName { get; }
    public bool IsIdentitySrgb { get; }

    private readonly float[]? _rgbToSrgbMatrix;   // 9-element matrix transforming linearized profile RGB -> linear sRGB
    private readonly float[][]? _rgbTrcLuts;       // 3 x 256 linearized input LUTs
    private readonly float[]? _grayTrcLut;         // 256 luminance LUT for Grayscale ICC
    private readonly int[]? _cmykLut17;           // 17^4 cached 0x00RRGGBB lookup table for CMYK

    private PsdColorConverter(
        PsdColorMode colorMode,
        string profileName,
        bool isIdentitySrgb,
        float[]? rgbToSrgbMatrix,
        float[][]? rgbTrcLuts,
        float[]? grayTrcLut,
        int[]? cmykLut17)
    {
        ColorMode = colorMode;
        ProfileName = profileName;
        IsIdentitySrgb = isIdentitySrgb;
        _rgbToSrgbMatrix = rgbToSrgbMatrix;
        _rgbTrcLuts = rgbTrcLuts;
        _grayTrcLut = grayTrcLut;
        _cmykLut17 = cmykLut17;
    }

    public int ConvertRgbBytesToSrgbInt(int rByte, int gByte, int bByte)
    {
        if (IsIdentitySrgb || _rgbToSrgbMatrix == null || _rgbTrcLuts == null)
            return ((rByte & 0xFF) << 16) | ((gByte & 0xFF) << 8) | (bByte & 0xFF);

        var lr = _rgbTrcLuts[0][rByte & 0xFF];
        var lg = _rgbTrcLuts[1][gByte & 0xFF];
        var lb = _rgbTrcLuts[2][bByte & 0xFF];
        var sr = _rgbToSrgbMatrix[0] * lr + _rgbToSrgbMatrix[1] * lg + _rgbToSrgbMatrix[2] * lb;
        var sg = _rgbToSrgbMatrix[3] * lr + _rgbToSrgbMatrix[4] * lg + _rgbToSrgbMatrix[5] * lb;
        var sb = _rgbToSrgbMatrix[6] * lr + _rgbToSrgbMatrix[7] * lg + _rgbToSrgbMatrix[8] * lb;
        var rOut = LinearToSrgbByte(sr);
        var gOut = LinearToSrgbByte(sg);
        var bOut = LinearToSrgbByte(sb);
        return (rOut << 16) | (gOut << 8) | bOut;
    }

    public int ConvertGrayByteToSrgbInt(int grayByte)
    {
        var g = grayByte & 0xFF;
        if (_grayTrcLut == null) return (g << 16) | (g << 8) | g;
        var linY = _grayTrcLut[g];
        var v = LinearToSrgbByte(linY);
        return (v << 16) | (v << 8) | v;
    }

    /// <summary>
    /// Converts Photoshop inverted CMYK channel bytes (<c>255 = 0% ink</c>, <c>0 = 100% ink</c>) to 0x00RRGGBB sRGB.
    /// </summary>
    public int ConvertPsdCmykBytesToSrgbInt(int cByte, int mByte, int yByte, int kByte)
    {
        var cb = cByte & 0xFF;
        var mb = mByte & 0xFF;
        var yb = yByte & 0xFF;
        var kb = kByte & 0xFF;
        if (cb == 255 && mb == 255 && yb == 255 && kb == 255)
            return 0x00FFFFFF;
        var cInk = (255 - cb) / 255f;
        var mInk = (255 - mb) / 255f;
        var yInk = (255 - yb) / 255f;
        var kInk = (255 - kb) / 255f;
        return ConvertInkFractionsToSrgbInt(cInk, mInk, yInk, kInk);
    }

    /// <summary>
    /// Converts standard <c>[0..1]</c> CMYK ink coverage fractions (used in <c>SoCo</c>/<c>GdFl</c>/<c>lfx2</c> CMYC descriptors) to sRGB.
    /// </summary>
    public int ConvertInkFractionsToSrgbInt(float cInk, float mInk, float yInk, float kInk)
    {
        var cc = Math.Clamp(cInk, 0f, 1f);
        var mm = Math.Clamp(mInk, 0f, 1f);
        var yy = Math.Clamp(yInk, 0f, 1f);
        var kk = Math.Clamp(kInk, 0f, 1f);
        if (_cmykLut17 != null)
            return SampleCmykLut17(_cmykLut17, cc, mm, yy, kk);
        return FallbackCoatedCmykInkToSrgbInt(cc, mm, yy, kk);
    }

    private static readonly float[] D50ToSrgbMatrix =
    [
        3.1338561f, -1.6168667f, -0.4906146f,
        -0.9787684f, 1.9161415f, 0.0334540f,
        0.0719453f, -0.2289914f, 1.4052427f
    ];

    private static readonly int[] LinearToSrgbTable = BuildLinearToSrgbTable();

    private static int[] BuildLinearToSrgbTable()
    {
        var table = new int[4096];
        for (var i = 0; i < 4096; i++)
        {
            var lin = i / 4095.0;
            var s = lin <= 0.0031308 ? lin * 12.92 : 1.055 * Math.Pow(lin, 1.0 / 2.4) - 0.055;
            table[i] = Math.Clamp(PsdMath.RoundToInt(s * 255.0), 0, 255);
        }
        return table;
    }

    public static PsdColorConverter Identity(PsdColorMode colorMode) =>
        new(colorMode, "Default", isIdentitySrgb: true, null, null, null, null);

    public static int LinearToSrgbByte(float lin)
    {
        var c = Math.Clamp(lin, 0f, 1f);
        var idx = Math.Clamp((int)(c * 4095f + 0.5f), 0, 4095);
        return LinearToSrgbTable[idx];
    }

    public static float SrgbByteToLinear(int v)
    {
        var f = (v & 0xFF) / 255f;
        return f <= 0.04045f ? f / 12.92f : (float)Math.Pow((f + 0.055f) / 1.055f, 2.4);
    }

    public static PsdColorConverter FromIccProfile(PsdColorMode colorMode, byte[]? iccBytes)
    {
        if (iccBytes == null || iccBytes.Length < 132 || ReadAscii(iccBytes, 36, 4) != "acsp")
        {
            return colorMode == PsdColorMode.Cmyk
                ? new PsdColorConverter(colorMode, "Uncalibrated CMYK", false, null, null, null, null)
                : Identity(colorMode);
        }

        var profileSpace = ReadAscii(iccBytes, 16, 4);
        var pcsSpace = ReadAscii(iccBytes, 20, 4);
        var versionMajor = iccBytes[8] & 0xFF;
        var tags = ParseTagTable(iccBytes);
        var desc = tags.TryGetValue("desc", out var descTag)
            ? ParseProfileDesc(iccBytes, descTag.Offset, descTag.Size)
            : string.Empty;

        if (colorMode == PsdColorMode.Rgb && profileSpace == "RGB ")
        {
            if (desc.Contains("sRGB", StringComparison.OrdinalIgnoreCase) &&
                !desc.Contains("linear", StringComparison.OrdinalIgnoreCase))
            {
                var rXyzCheck = tags.TryGetValue("rXYZ", out var rt) ? ParseXyzTag(iccBytes, rt.Offset, rt.Size) : null;
                if (rXyzCheck == null || (MathF.Abs(rXyzCheck[0] - 0.43607f) < 0.015f && MathF.Abs(rXyzCheck[1] - 0.22249f) < 0.015f))
                    return new PsdColorConverter(colorMode, desc, isIdentitySrgb: true, null, null, null, null);
            }

            var rXyz = tags.TryGetValue("rXYZ", out var rt0) ? ParseXyzTag(iccBytes, rt0.Offset, rt0.Size) : null;
            var gXyz = tags.TryGetValue("gXYZ", out var gt0) ? ParseXyzTag(iccBytes, gt0.Offset, gt0.Size) : null;
            var bXyz = tags.TryGetValue("bXYZ", out var bt0) ? ParseXyzTag(iccBytes, bt0.Offset, bt0.Size) : null;
            var rTrc = tags.TryGetValue("rTRC", out var rtt) ? ParseTrcLut256(iccBytes, rtt.Offset, rtt.Size) : null;
            var gTrc = tags.TryGetValue("gTRC", out var gtt) ? ParseTrcLut256(iccBytes, gtt.Offset, gtt.Size) : null;
            var bTrc = tags.TryGetValue("bTRC", out var btt) ? ParseTrcLut256(iccBytes, btt.Offset, btt.Size) : null;

            if (rXyz != null && gXyz != null && bXyz != null && rTrc != null && gTrc != null && bTrc != null)
            {
                float[] mRgbToXyzD50 =
                [
                    rXyz[0], gXyz[0], bXyz[0],
                    rXyz[1], gXyz[1], bXyz[1],
                    rXyz[2], gXyz[2], bXyz[2]
                ];
                var combined = Mul3x3(D50ToSrgbMatrix, mRgbToXyzD50);
                var isNearIdentity =
                    MathF.Abs(combined[0] - 1f) < 0.025f && MathF.Abs(combined[4] - 1f) < 0.025f && MathF.Abs(combined[8] - 1f) < 0.025f &&
                    MathF.Abs(combined[1]) < 0.02f && MathF.Abs(combined[2]) < 0.02f &&
                    MathF.Abs(combined[3]) < 0.02f && MathF.Abs(combined[5]) < 0.02f &&
                    MathF.Abs(combined[6]) < 0.02f && MathF.Abs(combined[7]) < 0.02f &&
                    MathF.Abs(rTrc[128] - SrgbByteToLinear(128)) < 0.015f;

                if (isNearIdentity)
                    return new PsdColorConverter(colorMode, string.IsNullOrWhiteSpace(desc) ? "sRGB" : desc, isIdentitySrgb: true, null, null, null, null);

                return new PsdColorConverter(
                    colorMode,
                    string.IsNullOrWhiteSpace(desc) ? "ICC RGB" : desc,
                    isIdentitySrgb: false,
                    combined,
                    [rTrc, gTrc, bTrc],
                    null,
                    null);
            }
        }

        if (colorMode == PsdColorMode.Grayscale && profileSpace == "GRAY")
        {
            var kTrc = tags.TryGetValue("kTRC", out var kt) ? ParseTrcLut256(iccBytes, kt.Offset, kt.Size) : null;
            if (kTrc != null)
            {
                var matchesSrgb = Math.Abs(LinearToSrgbByte(kTrc[128]) - 128) <= 2 &&
                                  Math.Abs(LinearToSrgbByte(kTrc[64]) - 64) <= 2;
                return new PsdColorConverter(
                    colorMode,
                    string.IsNullOrWhiteSpace(desc) ? "ICC Gray" : desc,
                    isIdentitySrgb: matchesSrgb,
                    null,
                    null,
                    matchesSrgb ? null : kTrc,
                    null);
            }
        }

        if (colorMode == PsdColorMode.Cmyk && profileSpace == "CMYK")
        {
            // Prefer Relative Colorimetric (A2B1) + ISO 18619 Black Point Compensation (BPC)
            // to match Adobe Photoshop's default CMYK display & RGB<->CMYK conversion pipeline;
            // fall back to Perceptual (A2B0) when a profile omits A2B1.
            if (tags.TryGetValue("A2B1", out var a2b) || tags.TryGetValue("A2B0", out a2b))
            {
                var blackPointY = PsdCmykSeparator.ComputeDeviceBlackPointY(iccBytes, tags, pcsSpace, versionMajor);
                var lut17 = BuildCmykLut17FromIcc(iccBytes, a2b.Offset, a2b.Size, pcsSpace, versionMajor, blackPointY);
                if (lut17 != null)
                {
                    return new PsdColorConverter(
                        colorMode,
                        string.IsNullOrWhiteSpace(desc) ? "ICC CMYK" : desc,
                        isIdentitySrgb: false,
                        null,
                        null,
                        null,
                        lut17);
                }
            }
            return new PsdColorConverter(colorMode, string.IsNullOrWhiteSpace(desc) ? "CMYK" : desc, false, null, null, null, null);
        }

        return colorMode == PsdColorMode.Cmyk
            ? new PsdColorConverter(colorMode, "CMYK", false, null, null, null, null)
            : Identity(colorMode);
    }

    public static int LabToSrgbInt(int lByte, int aByte, int bByte)
    {
        var lStar = (lByte & 0xFF) * (100f / 255f);
        var aStar = (aByte & 0xFF) - 128f;
        var bStar = (bByte & 0xFF) - 128f;
        return CieLabD50ToSrgbInt(lStar, aStar, bStar);
    }

    public static int CieLabD50ToSrgbInt(float lStar, float aStar, float bStar)
    {
        var fy = (lStar + 16f) / 116f;
        var fx = fy + aStar / 500f;
        var fz = fy - bStar / 200f;
        const float delta = 6f / 29f;
        const float delta2 = delta * delta;
        static float InvF(float t) => t > delta ? t * t * t : 3f * delta2 * (t - 4f / 29f);
        var x = 0.96422f * InvF(fx);
        var y = 1.00000f * InvF(fy);
        var z = 0.82521f * InvF(fz);
        return XyzD50ToSrgbInt(x, y, z);
    }

    public static int XyzD50ToSrgbInt(float x, float y, float z)
    {
        var r = LinearToSrgbByte(D50ToSrgbMatrix[0] * x + D50ToSrgbMatrix[1] * y + D50ToSrgbMatrix[2] * z);
        var g = LinearToSrgbByte(D50ToSrgbMatrix[3] * x + D50ToSrgbMatrix[4] * y + D50ToSrgbMatrix[5] * z);
        var b = LinearToSrgbByte(D50ToSrgbMatrix[6] * x + D50ToSrgbMatrix[7] * y + D50ToSrgbMatrix[8] * z);
        return (r << 16) | (g << 8) | b;
    }

    /// <summary>
    /// Un-premultiplies an sRGB pixel that Photoshop pre-composited onto a solid white (255,255,255)
    /// matte in Section 5 merged image data when <c>rawLayerCount &lt; 0</c>.
    /// </summary>
    public static int UnpremultiplyWhiteMatte(int srgbInt, int alphaByte)
    {
        var aInt = alphaByte & 0xFF;
        if (aInt == 0) return 0;
        if (aInt >= 255) return unchecked((int)0xFF000000) | (srgbInt & 0x00FFFFFF);
        var a = aInt / 255f;
        var invMatte = 255f * (1f - a);
        var r = Math.Clamp(PsdMath.RoundToInt((((srgbInt >> 16) & 0xFF) - invMatte) / a), 0, 255);
        var g = Math.Clamp(PsdMath.RoundToInt((((srgbInt >> 8) & 0xFF) - invMatte) / a), 0, 255);
        var b = Math.Clamp(PsdMath.RoundToInt(((srgbInt & 0xFF) - invMatte) / a), 0, 255);
        return (aInt << 24) | (r << 16) | (g << 8) | b;
    }

    /// <summary>
    /// Empirical Coated-CMYK (FOGRA39/SWOP-like) analytical fallback when a CMYK PSD embeds no ICC profile.
    /// Uses Neugebauer-style ink primary chromaticities &amp; dot-gain curves rather than naive <c>C*K</c>.
    /// </summary>
    public static int FallbackCoatedCmykInkToSrgbInt(float c, float m, float y, float k)
    {
        static float Dg(float v) => v + 0.14f * v * (1f - v);
        var cc = Dg(c);
        var mm = Dg(m);
        var yy = Dg(y);
        var kk = Dg(k);
        var oneMinusC = 1f - cc;
        var oneMinusM = 1f - mm;
        var oneMinusY = 1f - yy;
        var oneMinusK = 1f - kk;

        var rLin = (oneMinusC * oneMinusM * oneMinusY * oneMinusK * 1.00f) +
                   (cc * oneMinusM * oneMinusY * oneMinusK * 0.02f) +
                   (oneMinusC * mm * oneMinusY * oneMinusK * 0.72f) +
                   (oneMinusC * oneMinusM * yy * oneMinusK * 0.96f) +
                   (oneMinusC * mm * yy * oneMinusK * 0.68f) +
                   (cc * oneMinusM * yy * oneMinusK * 0.01f) +
                   (cc * mm * oneMinusY * oneMinusK * 0.05f) +
                   (cc * mm * yy * oneMinusK * 0.04f);
        var gLin = (oneMinusC * oneMinusM * oneMinusY * oneMinusK * 1.00f) +
                   (cc * oneMinusM * oneMinusY * oneMinusK * 0.44f) +
                   (oneMinusC * mm * oneMinusY * oneMinusK * 0.04f) +
                   (oneMinusC * oneMinusM * yy * oneMinusK * 0.88f) +
                   (oneMinusC * mm * yy * oneMinusK * 0.03f) +
                   (cc * oneMinusM * yy * oneMinusK * 0.34f) +
                   (cc * mm * oneMinusY * oneMinusK * 0.04f) +
                   (cc * mm * yy * oneMinusK * 0.03f);
        var bLin = (oneMinusC * oneMinusM * oneMinusY * oneMinusK * 1.00f) +
                   (cc * oneMinusM * oneMinusY * oneMinusK * 0.82f) +
                   (oneMinusC * mm * oneMinusY * oneMinusK * 0.24f) +
                   (oneMinusC * oneMinusM * yy * oneMinusK * 0.02f) +
                   (oneMinusC * mm * yy * oneMinusK * 0.03f) +
                   (cc * oneMinusM * yy * oneMinusK * 0.06f) +
                   (cc * mm * oneMinusY * oneMinusK * 0.28f) +
                   (cc * mm * yy * oneMinusK * 0.03f);

        var r = LinearToSrgbByte(Math.Clamp(rLin, 0f, 1f));
        var g = LinearToSrgbByte(Math.Clamp(gLin, 0f, 1f));
        var b = LinearToSrgbByte(Math.Clamp(bLin, 0f, 1f));
        return (r << 16) | (g << 8) | b;
    }

    private static int SampleCmykLut17(int[] lut, float c, float m, float y, float k)
    {
        var fc = c * 16f;
        var fm = m * 16f;
        var fy = y * 16f;
        var fk = k * 16f;
        var c0 = Math.Clamp((int)fc, 0, 15); var tc = fc - c0;
        var m0 = Math.Clamp((int)fm, 0, 15); var tm = fm - m0;
        var y0 = Math.Clamp((int)fy, 0, 15); var ty = fy - y0;
        var k0 = Math.Clamp((int)fk, 0, 15); var tk = fk - k0;

        const int sC = 17 * 17 * 17;
        const int sM = 17 * 17;
        const int sY = 17;
        float accR = 0f, accG = 0f, accB = 0f;
        for (var dc = 0; dc <= 1; dc++)
        {
            var wc = dc == 0 ? 1f - tc : tc;
            var baseC = (c0 + dc) * sC;
            for (var dm = 0; dm <= 1; dm++)
            {
                var wcm = wc * (dm == 0 ? 1f - tm : tm);
                var baseCM = baseC + (m0 + dm) * sM;
                for (var dy = 0; dy <= 1; dy++)
                {
                    var wcmy = wcm * (dy == 0 ? 1f - ty : ty);
                    var baseCMY = baseCM + (y0 + dy) * sY;
                    var p0 = lut[baseCMY + k0];
                    var p1 = lut[baseCMY + k0 + 1];
                    var w0 = wcmy * (1f - tk);
                    var w1 = wcmy * tk;
                    accR += ((p0 >> 16) & 0xFF) * w0 + ((p1 >> 16) & 0xFF) * w1;
                    accG += ((p0 >> 8) & 0xFF) * w0 + ((p1 >> 8) & 0xFF) * w1;
                    accB += (p0 & 0xFF) * w0 + (p1 & 0xFF) * w1;
                }
            }
        }
        return (Math.Clamp(PsdMath.RoundToInt(accR), 0, 255) << 16) |
               (Math.Clamp(PsdMath.RoundToInt(accG), 0, 255) << 8) |
               Math.Clamp(PsdMath.RoundToInt(accB), 0, 255);
    }

    // ── ICC Binary Tag Parsing ────────────────────────────────────────────────

    internal readonly record struct IccTag(string Sig, int Offset, int Size);

    internal static Dictionary<string, IccTag> ParseTagTable(byte[] b)
    {
        var count = Math.Clamp(ReadInt32(b, 128), 0, 256);
        var map = new Dictionary<string, IccTag>(count, StringComparer.Ordinal);
        var pos = 132;
        for (var i = 0; i < count; i++)
        {
            if (pos + 12 > b.Length) break;
            var sig = ReadAscii(b, pos, 4);
            var off = ReadInt32(b, pos + 4);
            var sz = ReadInt32(b, pos + 8);
            if (off >= 128 && sz >= 8 && off + sz <= b.Length)
                map[sig] = new IccTag(sig, off, sz);
            pos += 12;
        }
        return map;
    }

    internal static string ParseProfileDesc(byte[] b, int off, int sz)
    {
        if (sz < 12 || off + sz > b.Length) return string.Empty;
        var type = ReadAscii(b, off, 4);
        switch (type)
        {
            case "desc":
            {
                var strLen = Math.Clamp(ReadInt32(b, off + 8), 0, Math.Max(0, sz - 12));
                return strLen <= 0 ? string.Empty : Encoding.ASCII.GetString(b, off + 12, strLen).Trim('\0', ' ');
            }
            case "mluc":
            {
                if (sz < 28) return string.Empty;
                var recLen = Math.Clamp(ReadInt32(b, off + 20), 0, sz);
                var recOff = ReadInt32(b, off + 24);
                if (recOff >= 16 && off + recOff + recLen <= b.Length && recLen >= 2)
                    return Encoding.BigEndianUnicode.GetString(b, off + recOff, recLen).Trim('\0', ' ');
                return string.Empty;
            }
            default:
                return string.Empty;
        }
    }

    private static float[]? ParseXyzTag(byte[] b, int off, int sz)
    {
        if (sz < 20 || off + 20 > b.Length) return null;
        if (ReadAscii(b, off, 4) != "XYZ ") return null;
        return
        [
            ReadS15Fixed16(b, off + 8),
            ReadS15Fixed16(b, off + 12),
            ReadS15Fixed16(b, off + 16)
        ];
    }

    private static float[]? ParseTrcLut256(byte[] b, int off, int sz)
    {
        if (sz < 12 || off + sz > b.Length) return null;
        var type = ReadAscii(b, off, 4);
        switch (type)
        {
            case "curv":
            {
                var n = Math.Max(0, ReadInt32(b, off + 8));
                if (n == 0)
                {
                    var lut = new float[256];
                    for (var i = 0; i < 256; i++) lut[i] = i / 255f;
                    return lut;
                }
                if (n == 1 && off + 14 <= b.Length)
                {
                    var gamma = ReadUInt16(b, off + 12) / 256.0;
                    var lut = new float[256];
                    for (var i = 0; i < 256; i++) lut[i] = (float)Math.Pow(i / 255.0, gamma);
                    return lut;
                }
                if (n > 1 && off + 12 + n * 2 <= b.Length)
                {
                    var lut = new float[256];
                    for (var idx = 0; idx < 256; idx++)
                    {
                        var pos = (idx / 255.0) * (n - 1);
                        var i0 = Math.Clamp((int)pos, 0, n - 1);
                        var i1 = Math.Min(i0 + 1, n - 1);
                        var f = (float)(pos - i0);
                        var y0 = ReadUInt16(b, off + 12 + i0 * 2) / 65535f;
                        var y1 = ReadUInt16(b, off + 12 + i1 * 2) / 65535f;
                        lut[idx] = Math.Clamp(y0 + (y1 - y0) * f, 0f, 1f);
                    }
                    return lut;
                }
                return null;
            }
            case "para":
            {
                if (off + 12 > b.Length) return null;
                var funcType = ReadUInt16(b, off + 8);
                var pCount = funcType switch
                {
                    0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => -1
                };
                if (pCount < 0 || off + 12 + pCount * 4 > b.Length) return null;
                var p = new float[pCount];
                for (var i = 0; i < pCount; i++) p[i] = ReadS15Fixed16(b, off + 12 + i * 4);
                var lut = new float[256];
                for (var idx = 0; idx < 256; idx++) lut[idx] = EvalParaCurve(funcType, p, idx / 255f);
                return lut;
            }
            default:
                return null;
        }
    }

    private static float EvalParaCurve(int funcType, float[] p, float x)
    {
        float v = funcType switch
        {
            0 => (float)Math.Pow(x, p[0]),
            1 => x >= (p[1] != 0f ? -p[2] / p[1] : 0f)
                ? (float)Math.Pow(Math.Max(0f, p[1] * x + p[2]), p[0])
                : 0f,
            2 => x >= (p[1] != 0f ? -p[2] / p[1] : 0f)
                ? (float)Math.Pow(Math.Max(0f, p[1] * x + p[2]), p[0]) + p[3]
                : p[3],
            3 => x >= p[4]
                ? (float)Math.Pow(Math.Max(0f, p[1] * x + p[2]), p[0])
                : p[3] * x,
            4 => x >= p[4]
                ? (float)Math.Pow(Math.Max(0f, p[1] * x + p[2]), p[0]) + p[5]
                : p[3] * x + p[6],
            _ => x
        };
        return Math.Clamp(v, 0f, 1f);
    }

    private static int[]? BuildCmykLut17FromIcc(byte[] b, int off, int sz, string pcsSpace, int versionMajor, float blackPointY = 0f)
    {
        if (off + 48 > b.Length || sz < 48) return null;
        var type = ReadAscii(b, off, 4);
        switch (type)
        {
            case "mft1":
            case "mft2":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                var grid = b[off + 10] & 0xFF;
                if (inCh != 4 || outCh != 3 || grid < 2 || grid > 33) return null;
                var is16 = type == "mft2";
                int inEntries, outEntries, tableStart;
                if (is16)
                {
                    if (off + 52 > b.Length) return null;
                    inEntries = Math.Clamp(ReadUInt16(b, off + 48), 2, 4096);
                    outEntries = Math.Clamp(ReadUInt16(b, off + 50), 2, 4096);
                    tableStart = off + 52;
                }
                else
                {
                    inEntries = 256;
                    outEntries = 256;
                    tableStart = off + 48;
                }
                var bps = is16 ? 2 : 1;
                var inTablesBytes = 4 * inEntries * bps;
                var clutPoints = grid * grid * grid * grid;
                var clutBytes = clutPoints * 3 * bps;
                var outTablesBytes = 3 * outEntries * bps;
                if (tableStart + inTablesBytes + clutBytes + outTablesBytes > off + sz) return null;

                var inTables = new float[4][];
                for (var ch = 0; ch < 4; ch++)
                {
                    var tOff = tableStart + ch * inEntries * bps;
                    inTables[ch] = new float[inEntries];
                    for (var idx = 0; idx < inEntries; idx++)
                        inTables[ch][idx] = is16 ? ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }
                var clutOff = tableStart + inTablesBytes;
                var outTableOff = clutOff + clutBytes;
                var outTables = new float[3][];
                for (var ch = 0; ch < 3; ch++)
                {
                    var tOff = outTableOff + ch * outEntries * bps;
                    outTables[ch] = new float[outEntries];
                    for (var idx = 0; idx < outEntries; idx++)
                        outTables[ch][idx] = is16 ? ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }

                var lut17 = new int[17 * 17 * 17 * 17];
                var outIdx = 0;
                var gMinus1 = (float)(grid - 1);
                for (var ic = 0; ic <= 16; ic++)
                {
                    var cIn = Sample1d(inTables[0], ic / 16f) * gMinus1;
                    for (var im = 0; im <= 16; im++)
                    {
                        var mIn = Sample1d(inTables[1], im / 16f) * gMinus1;
                        for (var iy = 0; iy <= 16; iy++)
                        {
                            var yIn = Sample1d(inTables[2], iy / 16f) * gMinus1;
                            for (var ik = 0; ik <= 16; ik++)
                            {
                                var kIn = Sample1d(inTables[3], ik / 16f) * gMinus1;
                                var (p0, p1, p2) = SampleClut4D(b, clutOff, grid, is16, cIn, mIn, yIn, kIn);
                                var o0 = Sample1d(outTables[0], p0);
                                var o1 = Sample1d(outTables[1], p1);
                                var o2 = Sample1d(outTables[2], p2);
                                lut17[outIdx++] = PcsToSrgbInt(pcsSpace, isIccV4Pcs: false, is16BitLut: is16, o0, o1, o2, blackPointY);
                            }
                        }
                    }
                }
                return lut17;
            }
            case "mAB ":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                if (inCh != 4 || outCh != 3) return null;
                var bOff = ReadInt32(b, off + 12);
                var matOff = ReadInt32(b, off + 16);
                var mOff = ReadInt32(b, off + 20);
                var clutOffRel = ReadInt32(b, off + 24);
                var aOff = ReadInt32(b, off + 28);
                if (clutOffRel <= 0 || off + clutOffRel + 20 > off + sz) return null;

                var aCurves = aOff > 0 ? ParseAlignedCurveSeries(b, off + aOff, 4, off + sz) : null;
                var mCurves = mOff > 0 ? ParseAlignedCurveSeries(b, off + mOff, 3, off + sz) : null;
                var bCurves = bOff > 0 ? ParseAlignedCurveSeries(b, off + bOff, 3, off + sz) : null;
                float[]? matrix3x4 = null;
                if (matOff > 0 && off + matOff + 48 <= off + sz)
                {
                    matrix3x4 = new float[12];
                    for (var i = 0; i < 12; i++) matrix3x4[i] = ReadS15Fixed16(b, off + matOff + i * 4);
                }

                var cHeader = off + clutOffRel;
                var grids = new int[4];
                for (var i = 0; i < 4; i++)
                {
                    grids[i] = b[cHeader + i] & 0xFF;
                    if (grids[i] < 2 || grids[i] > 33) return null;
                }
                var prec = b[cHeader + 16] & 0xFF;
                var is16 = prec == 2;
                var clutDataOff = cHeader + 20;
                var totalPts = grids[0] * grids[1] * grids[2] * grids[3] * 3 * (is16 ? 2 : 1);
                if (clutDataOff + totalPts > off + sz) return null;

                var lut17 = new int[17 * 17 * 17 * 17];
                var outIdx = 0;
                for (var ic = 0; ic <= 16; ic++)
                {
                    var cVal = (aCurves != null ? Sample1d(aCurves[0], ic / 16f) : ic / 16f) * (grids[0] - 1);
                    for (var im = 0; im <= 16; im++)
                    {
                        var mVal = (aCurves != null ? Sample1d(aCurves[1], im / 16f) : im / 16f) * (grids[1] - 1);
                        for (var iy = 0; iy <= 16; iy++)
                        {
                            var yVal = (aCurves != null ? Sample1d(aCurves[2], iy / 16f) : iy / 16f) * (grids[2] - 1);
                            for (var ik = 0; ik <= 16; ik++)
                            {
                                var kVal = (aCurves != null ? Sample1d(aCurves[3], ik / 16f) : ik / 16f) * (grids[3] - 1);
                                var (x0, x1, x2) = SampleClut4DVariable(b, clutDataOff, grids, is16, cVal, mVal, yVal, kVal);
                                if (mCurves != null)
                                {
                                    x0 = Sample1d(mCurves[0], x0);
                                    x1 = Sample1d(mCurves[1], x1);
                                    x2 = Sample1d(mCurves[2], x2);
                                }
                                if (matrix3x4 != null)
                                {
                                    var nx0 = matrix3x4[0] * x0 + matrix3x4[1] * x1 + matrix3x4[2] * x2 + matrix3x4[9];
                                    var nx1 = matrix3x4[3] * x0 + matrix3x4[4] * x1 + matrix3x4[5] * x2 + matrix3x4[10];
                                    var nx2 = matrix3x4[6] * x0 + matrix3x4[7] * x1 + matrix3x4[8] * x2 + matrix3x4[11];
                                    x0 = Math.Clamp(nx0, 0f, 1f);
                                    x1 = Math.Clamp(nx1, 0f, 1f);
                                    x2 = Math.Clamp(nx2, 0f, 1f);
                                }
                                if (bCurves != null)
                                {
                                    x0 = Sample1d(bCurves[0], x0);
                                    x1 = Sample1d(bCurves[1], x1);
                                    x2 = Sample1d(bCurves[2], x2);
                                }
                                lut17[outIdx++] = PcsToSrgbInt(pcsSpace, isIccV4Pcs: versionMajor >= 4, is16BitLut: is16, x0, x1, x2, blackPointY);
                            }
                        }
                    }
                }
                return lut17;
            }
            default:
                return null;
        }
    }

    internal static float[][]? ParseAlignedCurveSeries(byte[] b, int startOff, int count, int endLimit)
    {
        var outList = new float[count][];
        var pos = startOff;
        for (var i = 0; i < count; i++)
        {
            if (pos + 12 > endLimit) return null;
            var type = ReadAscii(b, pos, 4);
            int size;
            switch (type)
            {
                case "curv":
                    size = 12 + Math.Max(0, ReadInt32(b, pos + 8)) * 2;
                    break;
                case "para":
                {
                    var ft = ReadUInt16(b, pos + 8);
                    var pc = ft switch { 0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => -1 };
                    if (pc < 0) return null;
                    size = 12 + pc * 4;
                    break;
                }
                default:
                    return null;
            }
            var lut = ParseTrcLut256(b, pos, size);
            if (lut == null) return null;
            outList[i] = lut;
            pos += (size + 3) & -4;
        }
        return outList;
    }

    internal static (float X, float Y, float Z) PcsToXyzD50(string pcsSpace, bool isIccV4Pcs, bool is16BitLut, float c0, float c1, float c2)
    {
        if (pcsSpace == "Lab ")
        {
            float lStar, aStar, bStar;
            if (!isIccV4Pcs && is16BitLut)
            {
                lStar = (c0 * 65535f / 65280f) * 100f;
                aStar = (c1 * 65535f / 256f) - 128f;
                bStar = (c2 * 65535f / 256f) - 128f;
            }
            else
            {
                lStar = c0 * 100f;
                aStar = c1 * 255f - 128f;
                bStar = c2 * 255f - 128f;
            }
            var fy = (lStar + 16f) / 116f;
            var fx = fy + aStar / 500f;
            var fz = fy - bStar / 200f;
            const float delta = 6f / 29f;
            const float delta2 = delta * delta;
            static float InvF(float t) => t > delta ? t * t * t : 3f * delta2 * (t - 4f / 29f);
            return (0.96422f * InvF(fx), InvF(fy), 0.82521f * InvF(fz));
        }
        const float scale = 65535f / 32768f;
        return (c0 * scale, c1 * scale, c2 * scale);
    }

    private static int PcsToSrgbInt(string pcsSpace, bool isIccV4Pcs, bool is16BitLut, float c0, float c1, float c2, float blackPointY = 0f)
    {
        var (x, y, z) = PcsToXyzD50(pcsSpace, isIccV4Pcs, is16BitLut, c0, c1, c2);
        if (blackPointY > 0.0005f && blackPointY < 0.08f)
        {
            var invScale = 1f / (1f - blackPointY);
            x = Math.Max(0f, (x - 0.96422f * blackPointY) * invScale);
            y = Math.Max(0f, (y - blackPointY) * invScale);
            z = Math.Max(0f, (z - 0.82521f * blackPointY) * invScale);
        }
        return XyzD50ToSrgbInt(x, y, z);
    }

    internal static float Sample1d(float[] table, float x)
    {
        var f = Math.Clamp(x, 0f, 1f) * (table.Length - 1);
        var i0 = Math.Clamp((int)f, 0, table.Length - 1);
        var i1 = Math.Min(i0 + 1, table.Length - 1);
        var t = f - i0;
        return table[i0] + (table[i1] - table[i0]) * t;
    }

    internal static (float C0, float C1, float C2) SampleClut4D(
        byte[] b, int clutOff, int grid, bool is16, float c, float m, float y, float k) =>
        SampleClut4DVariable(b, clutOff, [grid, grid, grid, grid], is16, c, m, y, k);

    internal static (float C0, float C1, float C2) SampleClut4DVariable(
        byte[] b, int clutOff, int[] g, bool is16, float c, float m, float y, float k)
    {
        var c0 = Math.Clamp((int)c, 0, Math.Max(0, g[0] - 2)); var tc = Math.Clamp(c - c0, 0f, 1f);
        var m0 = Math.Clamp((int)m, 0, Math.Max(0, g[1] - 2)); var tm = Math.Clamp(m - m0, 0f, 1f);
        var y0 = Math.Clamp((int)y, 0, Math.Max(0, g[2] - 2)); var ty = Math.Clamp(y - y0, 0f, 1f);
        var k0 = Math.Clamp((int)k, 0, Math.Max(0, g[3] - 2)); var tk = Math.Clamp(k - k0, 0f, 1f);

        var sY = g[3];
        var sM = g[2] * sY;
        var sC = g[1] * sM;
        var bps = is16 ? 2 : 1;
        float a0 = 0f, a1 = 0f, a2 = 0f;

        for (var dc = 0; dc <= 1; dc++)
        {
            var wc = dc == 0 ? 1f - tc : tc;
            var oC = Math.Min(c0 + dc, g[0] - 1) * sC;
            for (var dm = 0; dm <= 1; dm++)
            {
                var wcm = wc * (dm == 0 ? 1f - tm : tm);
                var oCM = oC + Math.Min(m0 + dm, g[1] - 1) * sM;
                for (var dy = 0; dy <= 1; dy++)
                {
                    var wcmy = wcm * (dy == 0 ? 1f - ty : ty);
                    var oCMY = oCM + Math.Min(y0 + dy, g[2] - 1) * sY;
                    for (var dk = 0; dk <= 1; dk++)
                    {
                        var w = wcmy * (dk == 0 ? 1f - tk : tk);
                        var ptOff = clutOff + (oCMY + Math.Min(k0 + dk, g[3] - 1)) * 3 * bps;
                        var v0 = is16 ? ReadUInt16(b, ptOff) / 65535f : (b[ptOff] & 0xFF) / 255f;
                        var v1 = is16 ? ReadUInt16(b, ptOff + bps) / 65535f : (b[ptOff + 1] & 0xFF) / 255f;
                        var v2 = is16 ? ReadUInt16(b, ptOff + bps * 2) / 65535f : (b[ptOff + 2] & 0xFF) / 255f;
                        a0 += v0 * w;
                        a1 += v1 * w;
                        a2 += v2 * w;
                    }
                }
            }
        }
        return (Math.Clamp(a0, 0f, 1f), Math.Clamp(a1, 0f, 1f), Math.Clamp(a2, 0f, 1f));
    }

    private static float[] Mul3x3(float[] a, float[] b)
    {
        var res = new float[9];
        for (var idx = 0; idx < 9; idx++)
        {
            var r = idx / 3;
            var c = idx % 3;
            res[idx] = a[r * 3] * b[c] + a[r * 3 + 1] * b[3 + c] + a[r * 3 + 2] * b[6 + c];
        }
        return res;
    }

    internal static string ReadAscii(byte[] b, int off, int len) =>
        off < 0 || off + len > b.Length ? string.Empty : Encoding.ASCII.GetString(b, off, len);

    internal static int ReadUInt16(byte[] b, int off) =>
        ((b[off] & 0xFF) << 8) | (b[off + 1] & 0xFF);

    internal static int ReadInt32(byte[] b, int off) =>
        ((b[off] & 0xFF) << 24) |
        ((b[off + 1] & 0xFF) << 16) |
        ((b[off + 2] & 0xFF) << 8) |
        (b[off + 3] & 0xFF);

    internal static float ReadS15Fixed16(byte[] b, int off) => ReadInt32(b, off) / 65536f;
}

/// <summary>
/// ICC-profile-accurate sRGB to Photoshop inverted CMYK (<c>255 = 0% ink</c>, <c>0 = 100% ink</c>)
/// separator backed by the target CMYK profile's <c>B2A1</c> (Relative Colorimetric, Adobe Photoshop default)
/// or <c>B2A0</c> (Perceptual) 3D LUT (<c>mft1</c>, <c>mft2</c>, or ICC v4 <c>mBA </c>).
/// Precomputes a cache-resident <c>33x33x33</c> trilinear LUT keyed by ICC SHA-256 so repeated CMYK PSD
/// exports preserve original purples, blues, pinks, and neutrals with sub-2 DeltaE roundtrip accuracy.
/// </summary>
public sealed class PsdCmykSeparator
{
    private const int LutSize = 33;
    private const float LutScale = (LutSize - 1) / 255f;
    private static readonly ConcurrentDictionary<string, PsdCmykSeparator> SeparatorCache = new(StringComparer.Ordinal);
    private static readonly object SystemDefaultSync = new();
    private static bool _systemDefaultProbed;
    private static PsdCmykSeparator? _systemDefaultSeparator;

    public string ProfileName { get; }
    public byte[] IccProfileBytes { get; }
    private readonly uint[] _lut33; // 33^3 packed (psdC<<24 | psdM<<16 | psdY<<8 | psdK)

    private PsdCmykSeparator(string profileName, byte[] iccProfileBytes, uint[] lut33)
    {
        ProfileName = profileName;
        IccProfileBytes = iccProfileBytes;
        _lut33 = lut33;
    }

    public static bool IsValidCmykIccProfile(byte[]? iccBytes) =>
        iccBytes != null &&
        iccBytes.Length >= 132 &&
        PsdColorConverter.ReadAscii(iccBytes, 36, 4) == "acsp" &&
        PsdColorConverter.ReadAscii(iccBytes, 16, 4) == "CMYK";

    /// <summary>
    /// Builds (or retrieves from SHA-256 cache) a <see cref="PsdCmykSeparator"/> from a CMYK ICC profile.
    /// Returns <c>null</c> if the bytes are not a valid CMYK ICC profile with a readable <c>B2A1</c>/<c>B2A0</c> table.
    /// </summary>
    public static PsdCmykSeparator? TryFromIccProfile(byte[]? iccBytes)
    {
        if (!IsValidCmykIccProfile(iccBytes))
            return null;

        var hashKey = Convert.ToHexString(SHA256.HashData(iccBytes!));
        if (SeparatorCache.TryGetValue(hashKey, out var cached))
            return cached;

        var pcsSpace = PsdColorConverter.ReadAscii(iccBytes!, 20, 4);
        if (pcsSpace is not ("Lab " or "XYZ "))
            return null;

        var tags = PsdColorConverter.ParseTagTable(iccBytes!);
        if (!tags.TryGetValue("B2A1", out var b2a) && !tags.TryGetValue("B2A0", out b2a))
            return null;

        var versionMajor = iccBytes![8] & 0xFF;
        var blackPointY = ComputeDeviceBlackPointY(iccBytes, tags, pcsSpace, versionMajor);
        var lut33 = BuildSrgbToPsdCmykLut33(iccBytes, b2a.Offset, b2a.Size, pcsSpace, blackPointY);
        if (lut33 == null)
            return null;

        var desc = tags.TryGetValue("desc", out var descTag)
            ? PsdColorConverter.ParseProfileDesc(iccBytes!, descTag.Offset, descTag.Size)
            : string.Empty;
        var profileName = string.IsNullOrWhiteSpace(desc) ? "ICC CMYK" : desc;

        // Keep an immutable copy for safe embedding in PSD 0x040F
        var ownedBytes = new byte[iccBytes!.Length];
        Buffer.BlockCopy(iccBytes, 0, ownedBytes, 0, iccBytes.Length);

        var created = new PsdCmykSeparator(profileName, ownedBytes, lut33);
        SeparatorCache[hashKey] = created;
        return created;
    }

    public static PsdCmykSeparator? TryFromIccFile(string? iccFilePath)
    {
        if (string.IsNullOrWhiteSpace(iccFilePath) || !File.Exists(iccFilePath))
            return null;
        try
        {
            var bytes = File.ReadAllBytes(iccFilePath);
            return TryFromIccProfile(bytes);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Persists a valid CMYK ICC profile into <paramref name="targetDir"/> deduplicated by SHA-256 hash.
    /// Returns the stored file path, or <c>null</c> if <paramref name="iccBytes"/> is not a valid CMYK profile.
    /// </summary>
    public static string? PersistCmykIccProfile(byte[]? iccBytes, string targetDir)
    {
        if (!IsValidCmykIccProfile(iccBytes) || string.IsNullOrWhiteSpace(targetDir))
            return null;
        try
        {
            Directory.CreateDirectory(targetDir);
            var hashPrefix = Convert.ToHexString(SHA256.HashData(iccBytes!))[..16].ToLowerInvariant();
            var destPath = Path.Combine(targetDir, $"cmyk_{hashPrefix}.icc");
            if (File.Exists(destPath) && new FileInfo(destPath).Length == iccBytes!.Length)
                return destPath;
            var tmpPath = destPath + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmpPath, iccBytes!);
            File.Move(tmpPath, destPath, overwrite: true);
            return destPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Lightweight header + Image Resource (<c>0x040F</c>) reader that extracts the embedded CMYK ICC profile
    /// from a PSD/PSB file without decoding any layer or pixel data.
    /// </summary>
    public static byte[]? TryExtractCmykIccFromPsd(string? psdFilePath)
    {
        if (string.IsNullOrWhiteSpace(psdFilePath) || !File.Exists(psdFilePath))
            return null;
        try
        {
            using var fs = File.OpenRead(psdFilePath);
            if (fs.Length < 38) return null;

            Span<byte> hdr = stackalloc byte[26];
            fs.ReadExactly(hdr);
            if (hdr[0] != (byte)'8' || hdr[1] != (byte)'B' || hdr[2] != (byte)'P' || hdr[3] != (byte)'S')
                return null;
            var ver = BinaryPrimitives.ReadUInt16BigEndian(hdr.Slice(4, 2));
            if (ver is not (1 or 2)) return null;
            var mode = BinaryPrimitives.ReadUInt16BigEndian(hdr.Slice(24, 2));
            if (mode != 4) return null; // Only CMYK PSDs carry CMYK ICC profiles

            Span<byte> lenBuf = stackalloc byte[4];
            fs.ReadExactly(lenBuf);
            var colorModeLen = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
            if (colorModeLen > 0)
                fs.Seek(colorModeLen, SeekOrigin.Current);

            fs.ReadExactly(lenBuf);
            var resourcesLen = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
            var resourcesEnd = Math.Min(fs.Length, fs.Position + resourcesLen);

            Span<byte> resHdr = stackalloc byte[6];
            while (fs.Position + 12 <= resourcesEnd)
            {
                fs.ReadExactly(resHdr);
                if (resHdr[0] != (byte)'8' || resHdr[1] != (byte)'B' || resHdr[2] != (byte)'I' || resHdr[3] != (byte)'M')
                    break;
                var resId = BinaryPrimitives.ReadUInt16BigEndian(resHdr.Slice(4, 2));

                var nameLen = fs.ReadByte();
                if (nameLen < 0) break;
                // Pascal string padded to even total length (1 + nameLen)
                var nameSkip = nameLen + (((nameLen + 1) & 1) != 0 ? 1 : 0);
                if (nameSkip > 0)
                    fs.Seek(nameSkip, SeekOrigin.Current);

                if (fs.Position + 4 > resourcesEnd) break;
                fs.ReadExactly(lenBuf);
                var dataLen = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                var nextPos = fs.Position + dataLen + ((dataLen & 1u) != 0 ? 1L : 0L);
                if (resId == 0x040F && dataLen is >= 132u and <= 8u * 1024u * 1024u && fs.Position + dataLen <= resourcesEnd)
                {
                    var icc = new byte[dataLen];
                    fs.ReadExactly(icc);
                    return IsValidCmykIccProfile(icc) ? icc : null;
                }
                if (nextPos > resourcesEnd || nextPos <= fs.Position) break;
                fs.Seek(nextPos, SeekOrigin.Begin);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Attempts to load a standard Coated CMYK ICC profile installed on the host OS
    /// (Adobe <c>JapanColor2001Coated.icc</c> / <c>CoatedFOGRA39.icc</c> / <c>USWebCoatedSWOP.icc</c>,
    /// Windows built-in <c>RSWOP.icm</c>, or macOS Generic CMYK) as a fallback when exporting pure RGB assets as CMYK PSD.
    /// </summary>
    public static PsdCmykSeparator? TryLoadDefaultSystemCmyk()
    {
        if (_systemDefaultProbed)
            return _systemDefaultSeparator;

        lock (SystemDefaultSync)
        {
            if (_systemDefaultProbed)
                return _systemDefaultSeparator;

            string[] candidates =
            [
                @"C:\Program Files (x86)\Common Files\Adobe\Color\Profiles\Recommended\JapanColor2001Coated.icc",
                @"C:\Program Files\Common Files\Adobe\Color\Profiles\Recommended\JapanColor2001Coated.icc",
                @"C:\Windows\System32\spool\drivers\color\JapanColor2001Coated.icc",
                @"C:\Program Files (x86)\Common Files\Adobe\Color\Profiles\Recommended\CoatedFOGRA39.icc",
                @"C:\Program Files\Common Files\Adobe\Color\Profiles\Recommended\CoatedFOGRA39.icc",
                @"C:\Windows\System32\spool\drivers\color\CoatedFOGRA39.icc",
                @"C:\Program Files (x86)\Common Files\Adobe\Color\Profiles\Recommended\USWebCoatedSWOP.icc",
                @"C:\Program Files\Common Files\Adobe\Color\Profiles\Recommended\USWebCoatedSWOP.icc",
                @"C:\Windows\System32\spool\drivers\color\USWebCoatedSWOP.icc",
                @"C:\Windows\System32\spool\drivers\color\RSWOP.icm",
                "/Library/Application Support/Adobe/Color/Profiles/Recommended/JapanColor2001Coated.icc",
                "/System/Library/ColorSync/Profiles/Generic CMYK Profile.icc"
            ];

            foreach (var path in candidates)
            {
                var sep = TryFromIccFile(path);
                if (sep != null)
                {
                    _systemDefaultSeparator = sep;
                    break;
                }
            }

            _systemDefaultProbed = true;
            return _systemDefaultSeparator;
        }
    }

    /// <summary>
    /// Converts straight 8-bit sRGB to Adobe Photoshop inverted 8-bit CMYK channel bytes
    /// (<c>255 = 0% ink / paper white</c>, <c>0 = 100% ink</c>) via trilinear interpolation in the precomputed 33^3 ICC LUT.
    /// </summary>
    public void ConvertSrgbToPsdCmykBytes(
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

        var fr = r * LutScale;
        var fg = g * LutScale;
        var fb = b * LutScale;
        var r0 = (int)fr; if (r0 > LutSize - 2) r0 = LutSize - 2;
        var g0 = (int)fg; if (g0 > LutSize - 2) g0 = LutSize - 2;
        var b0 = (int)fb; if (b0 > LutSize - 2) b0 = LutSize - 2;
        var tr = fr - r0;
        var tg = fg - g0;
        var tb = fb - b0;
        var ir = 1f - tr;
        var ig = 1f - tg;
        var ib = 1f - tb;

        const int sG = LutSize;
        const int sR = LutSize * LutSize;
        var base00 = r0 * sR + g0 * sG + b0;
        var lut = _lut33;

        var p000 = lut[base00];
        var p001 = lut[base00 + 1];
        var p010 = lut[base00 + sG];
        var p011 = lut[base00 + sG + 1];
        var p100 = lut[base00 + sR];
        var p101 = lut[base00 + sR + 1];
        var p110 = lut[base00 + sR + sG];
        var p111 = lut[base00 + sR + sG + 1];

        var w00 = ir * ig;
        var w01 = ir * tg;
        var w10 = tr * ig;
        var w11 = tr * tg;

        var w000 = w00 * ib; var w001 = w00 * tb;
        var w010 = w01 * ib; var w011 = w01 * tb;
        var w100 = w10 * ib; var w101 = w10 * tb;
        var w110 = w11 * ib; var w111 = w11 * tb;

        var c = (p000 >> 24) * w000 + (p001 >> 24) * w001 + (p010 >> 24) * w010 + (p011 >> 24) * w011 +
                (p100 >> 24) * w100 + (p101 >> 24) * w101 + (p110 >> 24) * w110 + (p111 >> 24) * w111;
        var m = ((p000 >> 16) & 0xFF) * w000 + ((p001 >> 16) & 0xFF) * w001 + ((p010 >> 16) & 0xFF) * w010 + ((p011 >> 16) & 0xFF) * w011 +
                ((p100 >> 16) & 0xFF) * w100 + ((p101 >> 16) & 0xFF) * w101 + ((p110 >> 16) & 0xFF) * w110 + ((p111 >> 16) & 0xFF) * w111;
        var y = ((p000 >> 8) & 0xFF) * w000 + ((p001 >> 8) & 0xFF) * w001 + ((p010 >> 8) & 0xFF) * w010 + ((p011 >> 8) & 0xFF) * w011 +
                ((p100 >> 8) & 0xFF) * w100 + ((p101 >> 8) & 0xFF) * w101 + ((p110 >> 8) & 0xFF) * w110 + ((p111 >> 8) & 0xFF) * w111;
        var k = (p000 & 0xFF) * w000 + (p001 & 0xFF) * w001 + (p010 & 0xFF) * w010 + (p011 & 0xFF) * w011 +
                (p100 & 0xFF) * w100 + (p101 & 0xFF) * w101 + (p110 & 0xFF) * w110 + (p111 & 0xFF) * w111;

        psdC = (byte)Math.Clamp((int)(c + 0.5f), 0, 255);
        psdM = (byte)Math.Clamp((int)(m + 0.5f), 0, 255);
        psdY = (byte)Math.Clamp((int)(y + 0.5f), 0, 255);
        psdK = (byte)Math.Clamp((int)(k + 0.5f), 0, 255);
    }

    /// <summary>
    /// Computes the ICC CMYK profile's physical black point luminance <c>Y_bp</c> per ISO 18619
    /// (Adobe Black Point Compensation): maps PCS black <c>Lab(0,0,0)</c> through <c>B2A1</c>/<c>B2A0</c>
    /// to obtain the device's printable rich black ink combination, then evaluates <c>A2B1</c>/<c>A2B0</c>
    /// to obtain its real reflected luminance <c>Y_bp</c>. Returns <c>0</c> when B2A or A2B is absent.
    /// </summary>
    internal static float ComputeDeviceBlackPointY(
        byte[] iccBytes,
        Dictionary<string, PsdColorConverter.IccTag> tags,
        string pcsSpace,
        int versionMajor)
    {
        if (!tags.TryGetValue("A2B1", out var a2b) && !tags.TryGetValue("A2B0", out a2b))
            return 0f;
        if (!tags.TryGetValue("B2A1", out var b2a) && !tags.TryGetValue("B2A0", out b2a))
            return 0f;

        var richBlack = TryEvaluateB2APoint(iccBytes, b2a.Offset, b2a.Size, pcsSpace, r01: 0f, g01: 0f, b01: 0f);
        if (richBlack == null)
            return 0f;

        var xyz = TryEvaluateA2BPointXyz(
            iccBytes, a2b.Offset, a2b.Size, pcsSpace, versionMajor,
            richBlack.Value.C, richBlack.Value.M, richBlack.Value.Y, richBlack.Value.K);
        if (xyz == null)
            return 0f;

        var yBp = xyz.Value.Y;
        return yBp is > 0.0005f and < 0.06f ? yBp : 0f;
    }

    private static (float C, float M, float Y, float K)? TryEvaluateB2APoint(
        byte[] b, int off, int sz, string pcsSpace, float r01, float g01, float b01)
    {
        if (off + 48 > b.Length || sz < 48) return null;
        var type = PsdColorConverter.ReadAscii(b, off, 4);
        switch (type)
        {
            case "mft1":
            case "mft2":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                var grid = b[off + 10] & 0xFF;
                if (inCh != 3 || outCh != 4 || grid < 2 || grid > 65) return null;
                var is16 = type == "mft2";
                int inEntries = is16 ? Math.Clamp(PsdColorConverter.ReadUInt16(b, off + 48), 2, 4096) : 256;
                int outEntries = is16 ? Math.Clamp(PsdColorConverter.ReadUInt16(b, off + 50), 2, 4096) : 256;
                int tableStart = is16 ? off + 52 : off + 48;
                var bps = is16 ? 2 : 1;
                var inTablesBytes = 3 * inEntries * bps;
                var clutBytes = grid * grid * grid * 4 * bps;
                var outTablesBytes = 4 * outEntries * bps;
                if (tableStart + inTablesBytes + clutBytes + outTablesBytes > off + sz) return null;

                var inTables = new float[3][];
                for (var ch = 0; ch < 3; ch++)
                {
                    var tOff = tableStart + ch * inEntries * bps;
                    inTables[ch] = new float[inEntries];
                    for (var idx = 0; idx < inEntries; idx++)
                        inTables[ch][idx] = is16 ? PsdColorConverter.ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }
                var clutOff = tableStart + inTablesBytes;
                var outTableOff = clutOff + clutBytes;
                var outTables = new float[4][];
                for (var ch = 0; ch < 4; ch++)
                {
                    var tOff = outTableOff + ch * outEntries * bps;
                    outTables[ch] = new float[outEntries];
                    for (var idx = 0; idx < outEntries; idx++)
                        outTables[ch][idx] = is16 ? PsdColorConverter.ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }

                var (p0, p1, p2) = SrgbToPcsNormalized(r01, g01, b01, pcsSpace, isV2Lab16: is16, blackPointY: 0f);
                var gMinus1 = (float)(grid - 1);
                var (c0, m0, y0, k0) = SampleClut3DTo4(
                    b, clutOff, [grid, grid, grid], is16,
                    PsdColorConverter.Sample1d(inTables[0], p0) * gMinus1,
                    PsdColorConverter.Sample1d(inTables[1], p1) * gMinus1,
                    PsdColorConverter.Sample1d(inTables[2], p2) * gMinus1);
                return (
                    PsdColorConverter.Sample1d(outTables[0], c0),
                    PsdColorConverter.Sample1d(outTables[1], m0),
                    PsdColorConverter.Sample1d(outTables[2], y0),
                    PsdColorConverter.Sample1d(outTables[3], k0));
            }
            case "mBA ":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                if (inCh != 3 || outCh != 4) return null;
                var bOff = PsdColorConverter.ReadInt32(b, off + 12);
                var matOff = PsdColorConverter.ReadInt32(b, off + 16);
                var mOff = PsdColorConverter.ReadInt32(b, off + 20);
                var clutOffRel = PsdColorConverter.ReadInt32(b, off + 24);
                var aOff = PsdColorConverter.ReadInt32(b, off + 28);
                if (clutOffRel <= 0 || off + clutOffRel + 20 > off + sz) return null;

                var bCurves = bOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + bOff, 3, off + sz) : null;
                var mCurves = mOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + mOff, 3, off + sz) : null;
                var aCurves = aOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + aOff, 4, off + sz) : null;
                float[]? matrix3x4 = null;
                if (matOff > 0 && off + matOff + 48 <= off + sz)
                {
                    matrix3x4 = new float[12];
                    for (var i = 0; i < 12; i++) matrix3x4[i] = PsdColorConverter.ReadS15Fixed16(b, off + matOff + i * 4);
                }

                var cHeader = off + clutOffRel;
                var grids = new[] { b[cHeader] & 0xFF, b[cHeader + 1] & 0xFF, b[cHeader + 2] & 0xFF };
                if (grids[0] < 2 || grids[1] < 2 || grids[2] < 2 || grids[0] > 65 || grids[1] > 65 || grids[2] > 65) return null;
                var is16 = (b[cHeader + 16] & 0xFF) == 2;
                var clutDataOff = cHeader + 20;
                if (clutDataOff + grids[0] * grids[1] * grids[2] * 4 * (is16 ? 2 : 1) > off + sz) return null;

                var (p0, p1, p2) = SrgbToPcsNormalized(r01, g01, b01, pcsSpace, isV2Lab16: false, blackPointY: 0f);
                if (bCurves != null)
                {
                    p0 = PsdColorConverter.Sample1d(bCurves[0], p0);
                    p1 = PsdColorConverter.Sample1d(bCurves[1], p1);
                    p2 = PsdColorConverter.Sample1d(bCurves[2], p2);
                }
                if (matrix3x4 != null)
                {
                    var np0 = matrix3x4[0] * p0 + matrix3x4[1] * p1 + matrix3x4[2] * p2 + matrix3x4[9];
                    var np1 = matrix3x4[3] * p0 + matrix3x4[4] * p1 + matrix3x4[5] * p2 + matrix3x4[10];
                    var np2 = matrix3x4[6] * p0 + matrix3x4[7] * p1 + matrix3x4[8] * p2 + matrix3x4[11];
                    p0 = Math.Clamp(np0, 0f, 1f); p1 = Math.Clamp(np1, 0f, 1f); p2 = Math.Clamp(np2, 0f, 1f);
                }
                if (mCurves != null)
                {
                    p0 = PsdColorConverter.Sample1d(mCurves[0], p0);
                    p1 = PsdColorConverter.Sample1d(mCurves[1], p1);
                    p2 = PsdColorConverter.Sample1d(mCurves[2], p2);
                }
                var (c, m, y, k) = SampleClut3DTo4(b, clutDataOff, grids, is16, p0 * (grids[0] - 1), p1 * (grids[1] - 1), p2 * (grids[2] - 1));
                if (aCurves != null)
                {
                    c = PsdColorConverter.Sample1d(aCurves[0], c);
                    m = PsdColorConverter.Sample1d(aCurves[1], m);
                    y = PsdColorConverter.Sample1d(aCurves[2], y);
                    k = PsdColorConverter.Sample1d(aCurves[3], k);
                }
                return (c, m, y, k);
            }
            default:
                return null;
        }
    }

    private static (float X, float Y, float Z)? TryEvaluateA2BPointXyz(
        byte[] b, int off, int sz, string pcsSpace, int versionMajor, float c, float m, float y, float k)
    {
        if (off + 48 > b.Length || sz < 48) return null;
        var type = PsdColorConverter.ReadAscii(b, off, 4);
        switch (type)
        {
            case "mft1":
            case "mft2":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                var grid = b[off + 10] & 0xFF;
                if (inCh != 4 || outCh != 3 || grid < 2 || grid > 33) return null;
                var is16 = type == "mft2";
                int inEntries = is16 ? Math.Clamp(PsdColorConverter.ReadUInt16(b, off + 48), 2, 4096) : 256;
                int outEntries = is16 ? Math.Clamp(PsdColorConverter.ReadUInt16(b, off + 50), 2, 4096) : 256;
                int tableStart = is16 ? off + 52 : off + 48;
                var bps = is16 ? 2 : 1;
                var inTablesBytes = 4 * inEntries * bps;
                var clutBytes = grid * grid * grid * grid * 3 * bps;
                var outTablesBytes = 3 * outEntries * bps;
                if (tableStart + inTablesBytes + clutBytes + outTablesBytes > off + sz) return null;

                var inTables = new float[4][];
                for (var ch = 0; ch < 4; ch++)
                {
                    var tOff = tableStart + ch * inEntries * bps;
                    inTables[ch] = new float[inEntries];
                    for (var idx = 0; idx < inEntries; idx++)
                        inTables[ch][idx] = is16 ? PsdColorConverter.ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }
                var clutOff = tableStart + inTablesBytes;
                var outTableOff = clutOff + clutBytes;
                var outTables = new float[3][];
                for (var ch = 0; ch < 3; ch++)
                {
                    var tOff = outTableOff + ch * outEntries * bps;
                    outTables[ch] = new float[outEntries];
                    for (var idx = 0; idx < outEntries; idx++)
                        outTables[ch][idx] = is16 ? PsdColorConverter.ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }
                var gMinus1 = (float)(grid - 1);
                var (p0, p1, p2) = PsdColorConverter.SampleClut4D(
                    b, clutOff, grid, is16,
                    PsdColorConverter.Sample1d(inTables[0], c) * gMinus1,
                    PsdColorConverter.Sample1d(inTables[1], m) * gMinus1,
                    PsdColorConverter.Sample1d(inTables[2], y) * gMinus1,
                    PsdColorConverter.Sample1d(inTables[3], k) * gMinus1);
                return PsdColorConverter.PcsToXyzD50(
                    pcsSpace, isIccV4Pcs: false, is16BitLut: is16,
                    PsdColorConverter.Sample1d(outTables[0], p0),
                    PsdColorConverter.Sample1d(outTables[1], p1),
                    PsdColorConverter.Sample1d(outTables[2], p2));
            }
            case "mAB ":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                if (inCh != 4 || outCh != 3) return null;
                var bOff = PsdColorConverter.ReadInt32(b, off + 12);
                var matOff = PsdColorConverter.ReadInt32(b, off + 16);
                var mOff = PsdColorConverter.ReadInt32(b, off + 20);
                var clutOffRel = PsdColorConverter.ReadInt32(b, off + 24);
                var aOff = PsdColorConverter.ReadInt32(b, off + 28);
                if (clutOffRel <= 0 || off + clutOffRel + 20 > off + sz) return null;

                var aCurves = aOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + aOff, 4, off + sz) : null;
                var mCurves = mOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + mOff, 3, off + sz) : null;
                var bCurves = bOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + bOff, 3, off + sz) : null;
                float[]? matrix3x4 = null;
                if (matOff > 0 && off + matOff + 48 <= off + sz)
                {
                    matrix3x4 = new float[12];
                    for (var i = 0; i < 12; i++) matrix3x4[i] = PsdColorConverter.ReadS15Fixed16(b, off + matOff + i * 4);
                }

                var cHeader = off + clutOffRel;
                var grids = new[] { b[cHeader] & 0xFF, b[cHeader + 1] & 0xFF, b[cHeader + 2] & 0xFF, b[cHeader + 3] & 0xFF };
                if (grids[0] < 2 || grids[1] < 2 || grids[2] < 2 || grids[3] < 2 || grids[0] > 33 || grids[1] > 33 || grids[2] > 33 || grids[3] > 33) return null;
                var is16 = (b[cHeader + 16] & 0xFF) == 2;
                var clutDataOff = cHeader + 20;
                if (clutDataOff + grids[0] * grids[1] * grids[2] * grids[3] * 3 * (is16 ? 2 : 1) > off + sz) return null;

                var (x0, x1, x2) = PsdColorConverter.SampleClut4DVariable(
                    b, clutDataOff, grids, is16,
                    (aCurves != null ? PsdColorConverter.Sample1d(aCurves[0], c) : c) * (grids[0] - 1),
                    (aCurves != null ? PsdColorConverter.Sample1d(aCurves[1], m) : m) * (grids[1] - 1),
                    (aCurves != null ? PsdColorConverter.Sample1d(aCurves[2], y) : y) * (grids[2] - 1),
                    (aCurves != null ? PsdColorConverter.Sample1d(aCurves[3], k) : k) * (grids[3] - 1));
                if (mCurves != null)
                {
                    x0 = PsdColorConverter.Sample1d(mCurves[0], x0);
                    x1 = PsdColorConverter.Sample1d(mCurves[1], x1);
                    x2 = PsdColorConverter.Sample1d(mCurves[2], x2);
                }
                if (matrix3x4 != null)
                {
                    var nx0 = matrix3x4[0] * x0 + matrix3x4[1] * x1 + matrix3x4[2] * x2 + matrix3x4[9];
                    var nx1 = matrix3x4[3] * x0 + matrix3x4[4] * x1 + matrix3x4[5] * x2 + matrix3x4[10];
                    var nx2 = matrix3x4[6] * x0 + matrix3x4[7] * x1 + matrix3x4[8] * x2 + matrix3x4[11];
                    x0 = Math.Clamp(nx0, 0f, 1f); x1 = Math.Clamp(nx1, 0f, 1f); x2 = Math.Clamp(nx2, 0f, 1f);
                }
                if (bCurves != null)
                {
                    x0 = PsdColorConverter.Sample1d(bCurves[0], x0);
                    x1 = PsdColorConverter.Sample1d(bCurves[1], x1);
                    x2 = PsdColorConverter.Sample1d(bCurves[2], x2);
                }
                return PsdColorConverter.PcsToXyzD50(pcsSpace, isIccV4Pcs: versionMajor >= 4, is16BitLut: is16, x0, x1, x2);
            }
            default:
                return null;
        }
    }

    private static (float P0, float P1, float P2) SrgbToPcsNormalized(
        float r01, float g01, float b01, string pcsSpace, bool isV2Lab16, float blackPointY)
    {
        var lr = r01 <= 0.04045f ? r01 / 12.92f : MathF.Pow((r01 + 0.055f) / 1.055f, 2.4f);
        var lg = g01 <= 0.04045f ? g01 / 12.92f : MathF.Pow((g01 + 0.055f) / 1.055f, 2.4f);
        var lb = b01 <= 0.04045f ? b01 / 12.92f : MathF.Pow((b01 + 0.055f) / 1.055f, 2.4f);

        // Bradford-adapted linear sRGB (D65) -> ICC PCS XYZ (D50)
        var x = 0.4360747f * lr + 0.3850649f * lg + 0.1430804f * lb;
        var y = 0.2225045f * lr + 0.7168786f * lg + 0.0606169f * lb;
        var z = 0.0139322f * lr + 0.0971045f * lg + 0.7141733f * lb;

        // ISO 18619 inverse Black Point Compensation (exact inverse of A2B forward BPC)
        if (blackPointY > 0.0005f && blackPointY < 0.08f)
        {
            var scale = 1f - blackPointY;
            x = scale * x + 0.96422f * blackPointY;
            y = scale * y + blackPointY;
            z = scale * z + 0.82521f * blackPointY;
        }

        if (pcsSpace == "XYZ ")
        {
            const float invScale = 32768f / 65535f;
            return (Math.Clamp(x * invScale, 0f, 1f), Math.Clamp(y * invScale, 0f, 1f), Math.Clamp(z * invScale, 0f, 1f));
        }

        static float LabF(float t) => t > 0.0088564516f ? MathF.Cbrt(t) : 7.787037f * t + (16f / 116f);
        var fx = LabF(Math.Max(0f, x / 0.96422f));
        var fy = LabF(Math.Max(0f, y));
        var fz = LabF(Math.Max(0f, z / 0.82521f));
        var lStar = 116f * fy - 16f;
        var aStar = 500f * (fx - fy);
        var bStar = 200f * (fy - fz);

        if (isV2Lab16)
        {
            return (
                Math.Clamp((lStar / 100f) * (65280f / 65535f), 0f, 1f),
                Math.Clamp((aStar + 128f) * (256f / 65535f), 0f, 1f),
                Math.Clamp((bStar + 128f) * (256f / 65535f), 0f, 1f));
        }
        return (
            Math.Clamp(lStar / 100f, 0f, 1f),
            Math.Clamp((aStar + 128f) / 255f, 0f, 1f),
            Math.Clamp((bStar + 128f) / 255f, 0f, 1f));
    }

    private static uint PackPsdCmykInk(float cInk, float mInk, float yInk, float kInk)
    {
        var pc = (uint)Math.Clamp(PsdMath.RoundToInt((1f - Math.Clamp(cInk, 0f, 1f)) * 255f), 0, 255);
        var pm = (uint)Math.Clamp(PsdMath.RoundToInt((1f - Math.Clamp(mInk, 0f, 1f)) * 255f), 0, 255);
        var py = (uint)Math.Clamp(PsdMath.RoundToInt((1f - Math.Clamp(yInk, 0f, 1f)) * 255f), 0, 255);
        var pk = (uint)Math.Clamp(PsdMath.RoundToInt((1f - Math.Clamp(kInk, 0f, 1f)) * 255f), 0, 255);
        return (pc << 24) | (pm << 16) | (py << 8) | pk;
    }

    private static uint[]? BuildSrgbToPsdCmykLut33(byte[] b, int off, int sz, string pcsSpace, float blackPointY)
    {
        if (off + 48 > b.Length || sz < 48) return null;
        var type = PsdColorConverter.ReadAscii(b, off, 4);
        switch (type)
        {
            case "mft1":
            case "mft2":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                var grid = b[off + 10] & 0xFF;
                if (inCh != 3 || outCh != 4 || grid < 2 || grid > 65) return null;
                var is16 = type == "mft2";
                int inEntries, outEntries, tableStart;
                if (is16)
                {
                    if (off + 52 > b.Length) return null;
                    inEntries = Math.Clamp(PsdColorConverter.ReadUInt16(b, off + 48), 2, 4096);
                    outEntries = Math.Clamp(PsdColorConverter.ReadUInt16(b, off + 50), 2, 4096);
                    tableStart = off + 52;
                }
                else
                {
                    inEntries = 256;
                    outEntries = 256;
                    tableStart = off + 48;
                }

                float[]? mat3x3 = null;
                if (pcsSpace == "XYZ ")
                {
                    var m = new float[9];
                    var isId = true;
                    for (var i = 0; i < 9; i++)
                    {
                        m[i] = PsdColorConverter.ReadS15Fixed16(b, off + 12 + i * 4);
                        var exp = (i % 4 == 0) ? 1f : 0f;
                        if (MathF.Abs(m[i] - exp) > 0.0005f) isId = false;
                    }
                    if (!isId) mat3x3 = m;
                }

                var bps = is16 ? 2 : 1;
                var inTablesBytes = 3 * inEntries * bps;
                var clutPoints = grid * grid * grid;
                var clutBytes = clutPoints * 4 * bps;
                var outTablesBytes = 4 * outEntries * bps;
                if (tableStart + inTablesBytes + clutBytes + outTablesBytes > off + sz) return null;

                var inTables = new float[3][];
                for (var ch = 0; ch < 3; ch++)
                {
                    var tOff = tableStart + ch * inEntries * bps;
                    inTables[ch] = new float[inEntries];
                    for (var idx = 0; idx < inEntries; idx++)
                        inTables[ch][idx] = is16 ? PsdColorConverter.ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }
                var clutOff = tableStart + inTablesBytes;
                var outTableOff = clutOff + clutBytes;
                var outTables = new float[4][];
                for (var ch = 0; ch < 4; ch++)
                {
                    var tOff = outTableOff + ch * outEntries * bps;
                    outTables[ch] = new float[outEntries];
                    for (var idx = 0; idx < outEntries; idx++)
                        outTables[ch][idx] = is16 ? PsdColorConverter.ReadUInt16(b, tOff + idx * 2) / 65535f : (b[tOff + idx] & 0xFF) / 255f;
                }

                var lut = new uint[LutSize * LutSize * LutSize];
                var outIdx = 0;
                var gMinus1 = (float)(grid - 1);
                var grids = new[] { grid, grid, grid };

                for (var ir = 0; ir < LutSize; ir++)
                {
                    var r01 = ir / (float)(LutSize - 1);
                    for (var ig = 0; ig < LutSize; ig++)
                    {
                        var g01 = ig / (float)(LutSize - 1);
                        for (var ib = 0; ib < LutSize; ib++)
                        {
                            if (ir == LutSize - 1 && ig == LutSize - 1 && ib == LutSize - 1)
                            {
                                lut[outIdx++] = 0xFFFFFFFFu;
                                continue;
                            }
                            var b01 = ib / (float)(LutSize - 1);
                            var (p0, p1, p2) = SrgbToPcsNormalized(r01, g01, b01, pcsSpace, isV2Lab16: is16, blackPointY);
                            if (mat3x3 != null)
                            {
                                var np0 = mat3x3[0] * p0 + mat3x3[1] * p1 + mat3x3[2] * p2;
                                var np1 = mat3x3[3] * p0 + mat3x3[4] * p1 + mat3x3[5] * p2;
                                var np2 = mat3x3[6] * p0 + mat3x3[7] * p1 + mat3x3[8] * p2;
                                p0 = Math.Clamp(np0, 0f, 1f);
                                p1 = Math.Clamp(np1, 0f, 1f);
                                p2 = Math.Clamp(np2, 0f, 1f);
                            }
                            var v0 = PsdColorConverter.Sample1d(inTables[0], p0) * gMinus1;
                            var v1 = PsdColorConverter.Sample1d(inTables[1], p1) * gMinus1;
                            var v2 = PsdColorConverter.Sample1d(inTables[2], p2) * gMinus1;
                            var (c0, m0, y0, k0) = SampleClut3DTo4(b, clutOff, grids, is16, v0, v1, v2);
                            var c = PsdColorConverter.Sample1d(outTables[0], c0);
                            var m = PsdColorConverter.Sample1d(outTables[1], m0);
                            var y = PsdColorConverter.Sample1d(outTables[2], y0);
                            var k = PsdColorConverter.Sample1d(outTables[3], k0);
                            lut[outIdx++] = PackPsdCmykInk(c, m, y, k);
                        }
                    }
                }
                return lut;
            }
            case "mBA ":
            {
                var inCh = b[off + 8] & 0xFF;
                var outCh = b[off + 9] & 0xFF;
                if (inCh != 3 || outCh != 4) return null;
                var bOff = PsdColorConverter.ReadInt32(b, off + 12);
                var matOff = PsdColorConverter.ReadInt32(b, off + 16);
                var mOff = PsdColorConverter.ReadInt32(b, off + 20);
                var clutOffRel = PsdColorConverter.ReadInt32(b, off + 24);
                var aOff = PsdColorConverter.ReadInt32(b, off + 28);
                if (clutOffRel <= 0 || off + clutOffRel + 20 > off + sz) return null;

                var bCurves = bOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + bOff, 3, off + sz) : null;
                var mCurves = mOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + mOff, 3, off + sz) : null;
                var aCurves = aOff > 0 ? PsdColorConverter.ParseAlignedCurveSeries(b, off + aOff, 4, off + sz) : null;
                float[]? matrix3x4 = null;
                if (matOff > 0 && off + matOff + 48 <= off + sz)
                {
                    matrix3x4 = new float[12];
                    for (var i = 0; i < 12; i++) matrix3x4[i] = PsdColorConverter.ReadS15Fixed16(b, off + matOff + i * 4);
                }

                var cHeader = off + clutOffRel;
                var grids = new int[3];
                for (var i = 0; i < 3; i++)
                {
                    grids[i] = b[cHeader + i] & 0xFF;
                    if (grids[i] < 2 || grids[i] > 65) return null;
                }
                var prec = b[cHeader + 16] & 0xFF;
                var is16 = prec == 2;
                var clutDataOff = cHeader + 20;
                var totalBytes = grids[0] * grids[1] * grids[2] * 4 * (is16 ? 2 : 1);
                if (clutDataOff + totalBytes > off + sz) return null;

                var lut = new uint[LutSize * LutSize * LutSize];
                var outIdx = 0;
                for (var ir = 0; ir < LutSize; ir++)
                {
                    var r01 = ir / (float)(LutSize - 1);
                    for (var ig = 0; ig < LutSize; ig++)
                    {
                        var g01 = ig / (float)(LutSize - 1);
                        for (var ib = 0; ib < LutSize; ib++)
                        {
                            if (ir == LutSize - 1 && ig == LutSize - 1 && ib == LutSize - 1)
                            {
                                lut[outIdx++] = 0xFFFFFFFFu;
                                continue;
                            }
                            var b01 = ib / (float)(LutSize - 1);
                            // ICC v4 mBA always uses v4 Lab PCS encoding (0xFFFF = L* 100, a*/b* = 255 - 128)
                            var (p0, p1, p2) = SrgbToPcsNormalized(r01, g01, b01, pcsSpace, isV2Lab16: false, blackPointY);
                            if (bCurves != null)
                            {
                                p0 = PsdColorConverter.Sample1d(bCurves[0], p0);
                                p1 = PsdColorConverter.Sample1d(bCurves[1], p1);
                                p2 = PsdColorConverter.Sample1d(bCurves[2], p2);
                            }
                            if (matrix3x4 != null)
                            {
                                var np0 = matrix3x4[0] * p0 + matrix3x4[1] * p1 + matrix3x4[2] * p2 + matrix3x4[9];
                                var np1 = matrix3x4[3] * p0 + matrix3x4[4] * p1 + matrix3x4[5] * p2 + matrix3x4[10];
                                var np2 = matrix3x4[6] * p0 + matrix3x4[7] * p1 + matrix3x4[8] * p2 + matrix3x4[11];
                                p0 = Math.Clamp(np0, 0f, 1f);
                                p1 = Math.Clamp(np1, 0f, 1f);
                                p2 = Math.Clamp(np2, 0f, 1f);
                            }
                            if (mCurves != null)
                            {
                                p0 = PsdColorConverter.Sample1d(mCurves[0], p0);
                                p1 = PsdColorConverter.Sample1d(mCurves[1], p1);
                                p2 = PsdColorConverter.Sample1d(mCurves[2], p2);
                            }
                            var (c, m, y, k) = SampleClut3DTo4(
                                b, clutDataOff, grids, is16,
                                p0 * (grids[0] - 1), p1 * (grids[1] - 1), p2 * (grids[2] - 1));
                            if (aCurves != null)
                            {
                                c = PsdColorConverter.Sample1d(aCurves[0], c);
                                m = PsdColorConverter.Sample1d(aCurves[1], m);
                                y = PsdColorConverter.Sample1d(aCurves[2], y);
                                k = PsdColorConverter.Sample1d(aCurves[3], k);
                            }
                            lut[outIdx++] = PackPsdCmykInk(c, m, y, k);
                        }
                    }
                }
                return lut;
            }
            default:
                return null;
        }
    }

    private static (float C, float M, float Y, float K) SampleClut3DTo4(
        byte[] b, int clutOff, int[] g, bool is16, float v0, float v1, float v2)
    {
        var i0 = Math.Clamp((int)v0, 0, Math.Max(0, g[0] - 2)); var t0 = Math.Clamp(v0 - i0, 0f, 1f);
        var i1 = Math.Clamp((int)v1, 0, Math.Max(0, g[1] - 2)); var t1 = Math.Clamp(v1 - i1, 0f, 1f);
        var i2 = Math.Clamp((int)v2, 0, Math.Max(0, g[2] - 2)); var t2 = Math.Clamp(v2 - i2, 0f, 1f);

        var s1 = g[2];
        var s0 = g[1] * s1;
        var bps = is16 ? 2 : 1;
        float ac = 0f, am = 0f, ay = 0f, ak = 0f;

        for (var d0 = 0; d0 <= 1; d0++)
        {
            var w0 = d0 == 0 ? 1f - t0 : t0;
            var o0 = Math.Min(i0 + d0, g[0] - 1) * s0;
            for (var d1 = 0; d1 <= 1; d1++)
            {
                var w01 = w0 * (d1 == 0 ? 1f - t1 : t1);
                var o01 = o0 + Math.Min(i1 + d1, g[1] - 1) * s1;
                for (var d2 = 0; d2 <= 1; d2++)
                {
                    var w = w01 * (d2 == 0 ? 1f - t2 : t2);
                    var pt = clutOff + (o01 + Math.Min(i2 + d2, g[2] - 1)) * 4 * bps;
                    if (is16)
                    {
                        ac += PsdColorConverter.ReadUInt16(b, pt) / 65535f * w;
                        am += PsdColorConverter.ReadUInt16(b, pt + 2) / 65535f * w;
                        ay += PsdColorConverter.ReadUInt16(b, pt + 4) / 65535f * w;
                        ak += PsdColorConverter.ReadUInt16(b, pt + 6) / 65535f * w;
                    }
                    else
                    {
                        ac += (b[pt] & 0xFF) / 255f * w;
                        am += (b[pt + 1] & 0xFF) / 255f * w;
                        ay += (b[pt + 2] & 0xFF) / 255f * w;
                        ak += (b[pt + 3] & 0xFF) / 255f * w;
                    }
                }
            }
        }
        return (Math.Clamp(ac, 0f, 1f), Math.Clamp(am, 0f, 1f), Math.Clamp(ay, 0f, 1f), Math.Clamp(ak, 0f, 1f));
    }
}
