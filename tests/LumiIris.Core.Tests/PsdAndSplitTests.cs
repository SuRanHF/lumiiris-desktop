using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LumiIris.Core.Imaging;
using LumiIris.Core.Psd;
using Xunit;

namespace LumiIris.Core.Tests;

public sealed class PsdAndSplitTests
{
    private readonly EyeAutoSplitAnalyzer _splitAnalyzer = new();

    [Fact]
    public void BinaryParser_DecodesUnicodeLuniAndFolders()
    {
        var bytes = BuildSyntheticPsd(8, 6, "虹膜主层_中文");
        var parser = new PsdBinaryParser();
        var doc = parser.ParseMetadata(bytes);

        Assert.Equal(8, doc.Header.Width);
        Assert.Equal(6, doc.Header.Height);
        Assert.Equal(PsdColorMode.Rgb, doc.Header.ColorMode);

        var layer = Assert.Single(doc.LayersTopToBottom);
        Assert.Equal("虹膜主层_中文", layer.Node.Name);

        var decoded = parser.DecodeLayerRaster(bytes, doc, layer, 64);
        Assert.NotNull(decoded);
        Assert.Equal(8, decoded!.Width);
        Assert.Equal(6, decoded.Height);
        var px = decoded.ArgbPixels[0];
        Assert.Equal(255, (px >> 24) & 0xFF);
        Assert.Equal(45, (px >> 16) & 0xFF);
        Assert.Equal(160, (px >> 8) & 0xFF);
        Assert.Equal(235, px & 0xFF);
    }

    [Fact]
    public void ColorVariantAnalyzer_DetectsDistinctColorLayersExcludingStructural()
    {
        var psdBytes = BuildMultiColorEyePsd();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"color_test_{Guid.NewGuid():N}.psd");
        File.WriteAllBytes(tmpFile, psdBytes);
        try
        {
            var parser = new PsdBinaryParser();
            var doc = parser.ParseMetadata(tmpFile);
            var analysis = new PsdColorVariantAnalyzer(parser).Analyze(tmpFile, doc);
            var names = analysis.Variants.Select(v => v.Name).ToHashSet();
            Assert.Contains("绯红", names);
            Assert.Contains("深海蓝", names);
            Assert.Contains("翡翠绿", names);
            Assert.DoesNotContain("高光", names);
            Assert.DoesNotContain("背景", names);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ColorVariantAnalyzer_IgnoresHiddenOverlappingDraftsOnTiledMultiEyeSheet()
    {
        var psdBytes = BuildTiledMultiEyePsdWithHiddenOverlap();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"tiled_hidden_overlap_{Guid.NewGuid():N}.psd");
        File.WriteAllBytes(tmpFile, psdBytes);
        try
        {
            var parser = new PsdBinaryParser();
            var doc = parser.ParseMetadata(tmpFile);
            var analysis = new PsdColorVariantAnalyzer(parser).Analyze(tmpFile, doc);
            Assert.Empty(analysis.Variants);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void AutoSplitAnalyzer_DetectsTwoPairsAndDedupsIdenticalPairs()
    {
        var px = new int[400 * 400];
        Array.Fill(px, unchecked((int)0xFFFFFFFF));
        DrawSyntheticEye(px, 400, 110f, 110f, 52f, unchecked((int)0xFF2B6CB0), highlightLeft: true);
        DrawSyntheticEye(px, 400, 290f, 110f, 52f, unchecked((int)0xFF2B6CB0), highlightLeft: true);
        DrawSyntheticEye(px, 400, 110f, 290f, 52f, unchecked((int)0xFF2B6CB0), highlightLeft: true);
        DrawSyntheticEye(px, 400, 290f, 290f, 52f, unchecked((int)0xFF2B6CB0), highlightLeft: true);

        var plan = _splitAnalyzer.Analyze(new DecodedRaster(400, 400, px));
        Assert.Equal(EyeSheetTopology.TWO_PAIRS_IDENTICAL, plan.Topology);
        Assert.Equal(4, plan.Regions.Count);
        Assert.Single(plan.DedupedPairGroups);
    }

    [Fact]
    public void AutoSplitAnalyzer_ValleySplitsJoinedPair()
    {
        var px = new int[280 * 160];
        Array.Fill(px, 0);
        DrawSyntheticEye(px, 280, 92f, 80f, 40f, unchecked((int)0xFF2B6CB0), highlightLeft: true);
        DrawSyntheticEye(px, 280, 186f, 80f, 40f, unchecked((int)0xFF2B6CB0), highlightLeft: true);
        for (var y = 76; y <= 84; y++)
        for (var x = 130; x <= 148; x++)
            px[y * 280 + x] = unchecked((int)0xFFD0D4DE);

        var plan = _splitAnalyzer.Analyze(new DecodedRaster(280, 160, px));
        Assert.Equal(2, plan.Regions.Count);
    }

    [Fact]
    public void AutoSplitAnalyzer_SplitsMultiPairWhiteBgWithShadowsAndKeepsDistinctColors()
    {
        const int w = 720, h = 240;
        var px = new int[w * h];
        Array.Fill(px, unchecked((int)0xFFFFFFFF));

        // 3 pairs (6 eyes) on white background with soft neutral shadow halos and distinct colors
        int[] colors =
        [
            unchecked((int)0xFF2B6CB0), // Pair 1: Deep Blue
            unchecked((int)0xFF63B3ED), // Pair 2: Soft Sky Blue (close color!)
            unchecked((int)0xFF8B5CF6)  // Pair 3: Violet
        ];
        float[] cxs = [85f, 185f, 305f, 405f, 525f, 625f];
        for (var i = 0; i < 6; i++)
        {
            DrawSoftShadow(px, w, cxs[i], 128f, 46f);
            DrawSyntheticEye(px, w, cxs[i], 128f, 38f, colors[i / 2], highlightLeft: i % 2 == 0);
        }

        // Thin top label/banner strip should be filtered out rather than counted as an eye
        for (var y = 16; y <= 24; y++)
        for (var x = 220; x <= 500; x++)
            px[y * w + x] = unchecked((int)0xFF334155);

        var plan = _splitAnalyzer.Analyze(new DecodedRaster(w, h, px));
        Assert.Equal(6, plan.Regions.Count);
        Assert.Equal(3, plan.PairGroups.Count);
        Assert.Equal(3, plan.DedupedPairGroups.Count);
    }

    [Fact]
    public void AutoSplitAnalyzer_SplitsMultiRowTransparentBgTwoStylesFourColors()
    {
        const int w = 640, h = 360;
        var px = new int[w * h];
        Array.Fill(px, 0);

        // 2x2 pairs = 8 eyes across 2 rows with 4 distinct iris colors & highlights
        int[] pairColors =
        [
            unchecked((int)0xFF2563EB),
            unchecked((int)0xFFEC4899),
            unchecked((int)0xFF10B981),
            unchecked((int)0xFFF59E0B)
        ];
        float[] xs = [90f, 190f, 430f, 530f];
        float[] ys = [95f, 260f];

        for (var r = 0; r < 2; r++)
        for (var p = 0; p < 2; p++)
        {
            var col = pairColors[r * 2 + p];
            DrawSyntheticEye(px, w, xs[p * 2], ys[r], 42f, col, highlightLeft: r == 0);
            DrawSyntheticEye(px, w, xs[p * 2 + 1], ys[r], 42f, col, highlightLeft: r == 0);
        }

        var plan = _splitAnalyzer.Analyze(new DecodedRaster(w, h, px));
        Assert.Equal(8, plan.Regions.Count);
        Assert.Equal(4, plan.PairGroups.Count);
        Assert.Equal(4, plan.DedupedPairGroups.Count);
        Assert.All(plan.Regions.Take(4), r => Assert.True(r.CenterY < 180f));
        Assert.All(plan.Regions.Skip(4), r => Assert.True(r.CenterY > 180f));
    }

    [Fact]
    public void AutoSplitAnalyzer_HandlesStaggeredDenseMegaCatalogSheet()
    {
        // Deterministic 3 staggered vertical blocks with dense 22px eyes (48 eyes = 24 pairs)
        const int w = 720, h = 420;
        var px = new int[w * h];
        Array.Fill(px, unchecked((int)0xFFFFFFFF));

        int idx = 0;
        // Block A (left): 4 rows x 2 pairs (offset Y = 28)
        for (var r = 0; r < 4; r++)
        for (var p = 0; p < 2; p++)
        {
            var col = unchecked((int)(0xFF203040 + ((idx * 37) % 180 << 16) + ((idx * 61) % 180 << 8) + ((idx * 89) % 180)));
            var y = 36f + r * 36f;
            var x0 = 32f + p * 72f;
            DrawSyntheticEye(px, w, x0, y, 12f, col, highlightLeft: true);
            DrawSyntheticEye(px, w, x0 + 30f, y, 12f, col, highlightLeft: false);
            idx++;
        }

        // Block B (middle, staggered vertically by +18px): 4 rows x 2 pairs
        for (var r = 0; r < 4; r++)
        for (var p = 0; p < 2; p++)
        {
            var col = unchecked((int)(0xFF203040 + ((idx * 53) % 180 << 16) + ((idx * 29) % 180 << 8) + ((idx * 71) % 180)));
            var y = 54f + r * 36f;
            var x0 = 250f + p * 72f;
            DrawSyntheticEye(px, w, x0, y, 12f, col, highlightLeft: true);
            DrawSyntheticEye(px, w, x0 + 30f, y, 12f, col, highlightLeft: false);
            idx++;
        }

        // Block C (right, staggered by +9px): 4 rows x 2 pairs
        for (var r = 0; r < 4; r++)
        for (var p = 0; p < 2; p++)
        {
            var col = unchecked((int)(0xFF203040 + ((idx * 41) % 180 << 16) + ((idx * 83) % 180 << 8) + ((idx * 47) % 180)));
            var y = 45f + r * 36f;
            var x0 = 470f + p * 72f;
            DrawSyntheticEye(px, w, x0, y, 12f, col, highlightLeft: true);
            DrawSyntheticEye(px, w, x0 + 30f, y, 12f, col, highlightLeft: false);
            idx++;
        }

        var synthPlan = _splitAnalyzer.Analyze(new DecodedRaster(w, h, px));
        Assert.Equal(48, synthPlan.Regions.Count);
        Assert.Equal(24, synthPlan.PairGroups.Count);
        Assert.Equal(24, synthPlan.DedupedPairGroups.Count);

        // Verify against an optional local high-density catalog sheet when configured via env var
        var userSheet = Environment.GetEnvironmentVariable("LUMIIRIS_REAL_SHEET_SAMPLE");
        if (!string.IsNullOrWhiteSpace(userSheet) && File.Exists(userSheet))
        {
            using var bmp = SkiaBitmapCodec.DecodeFile(userSheet);
            Assert.NotNull(bmp);
            var megaPlan = new PsdSkiaService().AnalyzeMultiEyeBitmap(bmp!);
            Assert.Equal(788, megaPlan.Regions.Count);
            Assert.Equal(394, megaPlan.PairGroups.Count);
            Assert.InRange(megaPlan.DedupedPairGroups.Count, 390, 394);
        }
    }

    [Fact]
    public void StripOuterSolidBackgroundAndTrim_RemovesWhiteCornersPreservesInnerHighlight()
    {
        const int size = 180;
        var px = new int[size * size];
        Array.Fill(px, unchecked((int)0xFFFFFFFF));
        DrawSyntheticEye(px, size, 90f, 90f, 64f, unchecked((int)0xFF6D28D9), highlightLeft: true);

        using var raw = SkiaBitmapCodec.CreateBitmapFromArgb(px, size, size);
        using var stripped = ImageImportHelper.StripOuterSolidBackgroundAndTrim(raw, stripSolidBackground: true);

        Assert.Equal(stripped.Width, stripped.Height);
        var outPx = SkiaBitmapCodec.ReadArgbPixels(stripped);
        // Outer corner must become transparent
        Assert.Equal(0, (outPx[0] >> 24) & 0xFF);
        // Inner specular white highlight inside eyeball must stay opaque
        var cx = stripped.Width / 2;
        var hx = Math.Clamp((int)(cx - stripped.Width * 0.16f), 0, stripped.Width - 1);
        var hy = Math.Clamp((int)(cx - stripped.Width * 0.16f), 0, stripped.Height - 1);
        Assert.Equal(255, (outPx[hy * stripped.Width + hx] >> 24) & 0xFF);

        // Rimless light-on-white safety check: center white pixel remains protected
        var rimlessPx = new int[140 * 140];
        Array.Fill(rimlessPx, unchecked((int)0xFFFFFFFF));
        using var rimlessBmp = SkiaBitmapCodec.CreateBitmapFromArgb(rimlessPx, 140, 140);
        using var rimlessOut = ImageImportHelper.StripOuterSolidBackgroundAndTrim(rimlessBmp, stripSolidBackground: true);
        var rPx = SkiaBitmapCodec.ReadArgbPixels(rimlessOut);
        Assert.Equal(0, (rPx[0] >> 24) & 0xFF);
        var rMid = rimlessOut.Width / 2;
        Assert.Equal(255, (rPx[rMid * rimlessOut.Width + rMid] >> 24) & 0xFF);
    }

    private static void DrawSoftShadow(int[] px, int w, float cx, float cy, float r)
    {
        var h = px.Length / w;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var d = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
            if (d <= r) px[y * w + x] = unchecked((int)0xFFEBEFF5);
        }
    }

    private static void DrawSyntheticEye(int[] px, int w, float cx, float cy, float r, int irisArgb, bool highlightLeft)
    {
        var h = px.Length / w;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var dx = x - cx;
            var dy = y - cy;
            var d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > r) continue;
            var col = unchecked((int)0xFFF4F6FA);
            if (d < r * 0.56f) col = irisArgb;
            if (d < r * 0.25f) col = unchecked((int)0xFF111318);
            px[y * w + x] = col;
        }
        var hx = highlightLeft ? cx - r * 0.22f : cx + r * 0.22f;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var d = MathF.Sqrt((x - hx) * (x - hx) + (y - (cy - r * 0.22f)) * (y - (cy - r * 0.22f)));
            if (d <= r * 0.14f) px[y * w + x] = unchecked((int)0xFFFFFFFF);
        }
    }

    private static byte[] BuildSyntheticPsd(int w, int h, string unicodeName)
    {
        using var ms = new MemoryStream();
        void WriteBe16(short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, v); ms.Write(b); }
        void WriteBe32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); ms.Write(b); }

        ms.Write(Encoding.ASCII.GetBytes("8BPS"));
        WriteBe16(1);
        ms.Write(new byte[6]);
        WriteBe16(4);
        WriteBe32(h);
        WriteBe32(w);
        WriteBe16(8);
        WriteBe16(3);
        WriteBe32(0); // color mode data
        WriteBe32(0); // image resources

        using var layerMs = new MemoryStream();
        WriteLayerRec(layerMs, 0, 0, h, w, w * h + 2, "fallback", unicodeName);
        WriteSolidChannels(layerMs, w, h, 45, 160, 235, 255);

        using var layerInfoMs = new MemoryStream();
        Span<byte> b2 = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b2, 1); layerInfoMs.Write(b2);
        layerInfoMs.Write(layerMs.ToArray());
        var layerInfoBytes = layerInfoMs.ToArray();

        WriteBe32(layerInfoBytes.Length + 4);
        WriteBe32(layerInfoBytes.Length);
        ms.Write(layerInfoBytes);
        ms.Write([0, 0]);
        return ms.ToArray();
    }

    private static byte[] BuildMultiColorEyePsd()
    {
        const int size = 32;
        using var ms = new MemoryStream();
        void WriteBe16(short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, v); ms.Write(b); }
        void WriteBe32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); ms.Write(b); }

        ms.Write(Encoding.ASCII.GetBytes("8BPS"));
        WriteBe16(1); ms.Write(new byte[6]); WriteBe16(4);
        WriteBe32(size); WriteBe32(size); WriteBe16(8); WriteBe16(3);
        WriteBe32(0); WriteBe32(0);

        (string Name, int R, int G, int B)[] specs =
        [
            ("背景", 255, 255, 255),
            ("绯红", 220, 40, 60),
            ("深海蓝", 35, 95, 230),
            ("翡翠绿", 35, 200, 95),
            ("高光", 255, 255, 255)
        ];

        using var recMs = new MemoryStream();
        Span<byte> lc = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(lc, (short)specs.Length); recMs.Write(lc);
        foreach (var sp in specs)
            WriteLayerRec(recMs, 0, 0, size, size, size * size + 2, sp.Name, sp.Name);
        foreach (var sp in specs)
            WriteSolidChannels(recMs, size, size, sp.R, sp.G, sp.B, 255);

        var layerBytes = recMs.ToArray();
        WriteBe32(layerBytes.Length + 4);
        WriteBe32(layerBytes.Length);
        ms.Write(layerBytes);
        ms.Write([0, 0]);
        return ms.ToArray();
    }

    private static byte[] BuildTiledMultiEyePsdWithHiddenOverlap()
    {
        const int canvasW = 240;
        const int canvasH = 160;
        const int tileW = 60;
        const int tileH = 60;
        using var ms = new MemoryStream();
        void WriteBe16(short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, v); ms.Write(b); }
        void WriteBe32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); ms.Write(b); }

        ms.Write(Encoding.ASCII.GetBytes("8BPS"));
        WriteBe16(1); ms.Write(new byte[6]); WriteBe16(4);
        WriteBe32(canvasH); WriteBe32(canvasW); WriteBe16(8); WriteBe16(3);
        WriteBe32(0); WriteBe32(0);

        // 6 visible non-overlapping colored eye tiles + 2 hidden overlapping drafts at one position
        (string Name, int Left, int Top, int R, int G, int B, bool Visible)[] specs =
        [
            ("tile_1", 10, 10, 220, 40, 60, true),
            ("tile_2", 90, 10, 35, 95, 230, true),
            ("tile_3", 170, 10, 35, 200, 95, true),
            ("tile_4", 10, 90, 230, 150, 40, true),
            ("tile_5", 90, 90, 160, 60, 220, true),
            ("tile_6", 170, 90, 40, 190, 200, true),
            ("draft_a", 90, 90, 210, 60, 120, false),
            ("draft_b", 92, 92, 60, 130, 220, false)
        ];

        using var recMs = new MemoryStream();
        Span<byte> lc = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(lc, (short)specs.Length); recMs.Write(lc);
        foreach (var sp in specs)
            WriteLayerRec(recMs, sp.Top, sp.Left, sp.Top + tileH, sp.Left + tileW, tileW * tileH + 2, sp.Name, sp.Name, sp.Visible);
        foreach (var sp in specs)
            WriteSolidChannels(recMs, tileW, tileH, sp.R, sp.G, sp.B, 255);

        var layerBytes = recMs.ToArray();
        WriteBe32(layerBytes.Length + 4);
        WriteBe32(layerBytes.Length);
        ms.Write(layerBytes);
        ms.Write([0, 0]);
        return ms.ToArray();
    }

    private static void WriteLayerRec(Stream s, int t, int l, int b, int r, int chBytesLen, string pascalName, string luniName, bool visible = true)
    {
        void Be16(short v) { Span<byte> buf = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(buf, v); s.Write(buf); }
        void Be32(int v) { Span<byte> buf = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(buf, v); s.Write(buf); }

        Be32(t); Be32(l); Be32(b); Be32(r); Be16(4);
        foreach (short cid in new short[] { -1, 0, 1, 2 }) { Be16(cid); Be32(chBytesLen); }
        s.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
        s.Write([255, 0, visible ? (byte)0 : (byte)2, 0]);

        using var ex = new MemoryStream();
        Span<byte> z4 = stackalloc byte[4];
        ex.Write(z4); ex.Write(z4);
        var pb = Encoding.ASCII.GetBytes(pascalName);
        ex.WriteByte((byte)pb.Length);
        ex.Write(pb);
        var pad = (4 - ((1 + pb.Length) % 4)) % 4;
        for (var i = 0; i < pad; i++) ex.WriteByte(0);

        ex.Write(Encoding.ASCII.GetBytes("8BIMluni"));
        var utf16 = Encoding.BigEndianUnicode.GetBytes(luniName);
        var blockLen = 4 + utf16.Length;
        Span<byte> blk = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(blk, blockLen); ex.Write(blk);
        BinaryPrimitives.WriteInt32BigEndian(blk, luniName.Length); ex.Write(blk);
        ex.Write(utf16);
        if (blockLen % 2 != 0) ex.WriteByte(0);

        var exBytes = ex.ToArray();
        Be32(exBytes.Length);
        s.Write(exBytes);
    }

    private static void WriteSolidChannels(Stream s, int w, int h, int r, int g, int b, int a)
    {
        foreach (byte val in new byte[] { (byte)a, (byte)r, (byte)g, (byte)b })
        {
            s.Write([0, 0]); // compression = 0 (raw)
            var row = new byte[w * h];
            Array.Fill(row, val);
            s.Write(row);
        }
    }
}
