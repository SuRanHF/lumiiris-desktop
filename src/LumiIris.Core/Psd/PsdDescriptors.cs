using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace LumiIris.Core.Psd;

/// <summary>
/// Pure C# parser for Adobe Photoshop big-endian ActionDescriptor structures
/// (<c>Objc</c>, <c>VlLs</c>, <c>UntF</c>, <c>TEXT</c>, <c>doub</c>, <c>long</c>, <c>comp</c>, <c>bool</c>, <c>enum</c>, <c>tdta</c>, etc.).
/// Used by <c>'SoCo'</c>, <c>'GdFl'</c>, <c>'lfx2'</c>, <c>'lmfx'</c>, <c>'CgEd'</c>, <c>'vibA'</c>, <c>'expA'</c>, <c>'phfl'</c>, <c>'blwh'</c>, <c>'grdm'</c>.
/// </summary>
internal abstract record PsdDescriptorValue
{
    public sealed record ObjectValue(
        string Name,
        string ClassId,
        IReadOnlyDictionary<string, PsdDescriptorValue> Items
    ) : PsdDescriptorValue
    {
        public double? GetDouble(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (!Items.TryGetValue(k, out var v)) continue;
                switch (v)
                {
                    case DoubleValue d: return d.Value;
                    case UnitDoubleValue u: return u.Value;
                    case LongValue l: return l.Value;
                }
            }
            return null;
        }

        public UnitDoubleValue? GetUnitDouble(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is UnitDoubleValue u) return u;
            }
            return null;
        }

        public int? GetInt(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (!Items.TryGetValue(k, out var v)) continue;
                switch (v)
                {
                    case LongValue l: return l.Value;
                    case DoubleValue d: return PsdMath.RoundToInt(d.Value);
                    case UnitDoubleValue u: return PsdMath.RoundToInt(u.Value);
                }
            }
            return null;
        }

        public bool? GetBoolean(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is BoolValue b) return b.Value;
            }
            return null;
        }

        public string? GetString(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is TextValue t) return t.Text;
            }
            return null;
        }

        public EnumValue? GetEnum(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is EnumValue e) return e;
            }
            return null;
        }

        public ObjectValue? GetObject(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is ObjectValue o) return o;
            }
            return null;
        }

        public IReadOnlyList<PsdDescriptorValue>? GetList(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is ListValue l) return l.Items;
            }
            return null;
        }

        public byte[]? GetRawData(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (Items.TryGetValue(k, out var v) && v is RawDataValue r) return r.Bytes;
            }
            return null;
        }
    }

    public sealed record ListValue(IReadOnlyList<PsdDescriptorValue> Items) : PsdDescriptorValue;
    public sealed record DoubleValue(double Value) : PsdDescriptorValue;
    public sealed record UnitDoubleValue(string Unit, double Value) : PsdDescriptorValue;
    public sealed record TextValue(string Text) : PsdDescriptorValue;
    public sealed record EnumValue(string TypeId, string Value) : PsdDescriptorValue;
    public sealed record LongValue(int Value) : PsdDescriptorValue;
    public sealed record CompValue(long Value) : PsdDescriptorValue;
    public sealed record BoolValue(bool Value) : PsdDescriptorValue;
    public sealed record ClassValue(string Name, string ClassId) : PsdDescriptorValue;
    public sealed record RawDataValue(byte[] Bytes) : PsdDescriptorValue;
    public sealed record UnknownValue() : PsdDescriptorValue
    {
        public static readonly UnknownValue Instance = new();
    }
}

internal static class PsdDescriptorParser
{
    public static PsdDescriptorValue.ObjectValue? ParseVersionedDescriptor(byte[] bytes, int offset = 0)
    {
        if (offset + 4 > bytes.Length) return null;
        var reader = new ByteReader(bytes, offset);
        var version = reader.ReadInt32();
        if (version is < 1 or > 64)
        {
            var fallback = new ByteReader(bytes, offset);
            try { return ReadDescriptor(fallback); } catch { return null; }
        }
        try { return ReadDescriptor(reader); } catch { return null; }
    }

    public static PsdDescriptorValue.ObjectValue? ParseDescriptor(byte[] bytes, int offset = 0)
    {
        var reader = new ByteReader(bytes, offset);
        try { return ReadDescriptor(reader); } catch { return null; }
    }

    public static int? ResolveColorToSrgbInt(
        PsdDescriptorValue.ObjectValue? colorObj,
        PsdColorConverter? colorConverter)
    {
        if (colorObj == null) return null;
        var conv = colorConverter;
        switch (colorObj.ClassId)
        {
            case "RGBC":
            {
                var r = Math.Clamp(PsdMath.RoundToInt(colorObj.GetDouble("Rd  ", "red ") ?? 0.0), 0, 255);
                var g = Math.Clamp(PsdMath.RoundToInt(colorObj.GetDouble("Grn ", "green") ?? 0.0), 0, 255);
                var b = Math.Clamp(PsdMath.RoundToInt(colorObj.GetDouble("Bl  ", "blue") ?? 0.0), 0, 255);
                if (conv != null && conv.ColorMode == PsdColorMode.Rgb && !conv.IsIdentitySrgb)
                    return conv.ConvertRgbBytesToSrgbInt(r, g, b);
                return (r << 16) | (g << 8) | b;
            }
            case "CMYC":
            {
                var c = Math.Clamp((float)((colorObj.GetDouble("Cyn ") ?? 0.0) / 100.0), 0f, 1f);
                var m = Math.Clamp((float)((colorObj.GetDouble("Mgnt") ?? 0.0) / 100.0), 0f, 1f);
                var y = Math.Clamp((float)((colorObj.GetDouble("Ylw ") ?? 0.0) / 100.0), 0f, 1f);
                var k = Math.Clamp((float)((colorObj.GetDouble("Blck") ?? 0.0) / 100.0), 0f, 1f);
                if (conv != null && conv.ColorMode == PsdColorMode.Cmyk)
                    return conv.ConvertInkFractionsToSrgbInt(c, m, y, k);
                return PsdColorConverter.FallbackCoatedCmykInkToSrgbInt(c, m, y, k);
            }
            case "HSBC":
            {
                var h = (float)(((colorObj.GetDouble("H   ") ?? 0.0) % 360.0 + 360.0) % 360.0);
                var s = Math.Clamp((float)((colorObj.GetDouble("Strt") ?? 0.0) / 100.0), 0f, 1f);
                var v = Math.Clamp((float)((colorObj.GetDouble("Brgh") ?? 0.0) / 100.0), 0f, 1f);
                return HsbToSrgbInt(h, s, v);
            }
            case "Grsc":
            {
                var inkPct = Math.Clamp(colorObj.GetDouble("Gry ") ?? 0.0, 0.0, 100.0);
                var grayByte = Math.Clamp(PsdMath.RoundToInt((100.0 - inkPct) / 100.0 * 255.0), 0, 255);
                if (conv != null && conv.ColorMode == PsdColorMode.Grayscale)
                    return conv.ConvertGrayByteToSrgbInt(grayByte);
                return (grayByte << 16) | (grayByte << 8) | grayByte;
            }
            case "LbCl":
            {
                var l = (float)(colorObj.GetDouble("Lmnc") ?? 0.0);
                var a = (float)(colorObj.GetDouble("A   ") ?? 0.0);
                var b = (float)(colorObj.GetDouble("B   ") ?? 0.0);
                return PsdColorConverter.CieLabD50ToSrgbInt(l, a, b);
            }
            default:
            {
                var r = colorObj.GetDouble("Rd  ");
                var g = colorObj.GetDouble("Grn ");
                var b = colorObj.GetDouble("Bl  ");
                if (r != null && g != null && b != null)
                {
                    return (Math.Clamp(PsdMath.RoundToInt(r.Value), 0, 255) << 16) |
                           (Math.Clamp(PsdMath.RoundToInt(g.Value), 0, 255) << 8) |
                           Math.Clamp(PsdMath.RoundToInt(b.Value), 0, 255);
                }
                return null;
            }
        }
    }

    private static int HsbToSrgbInt(float hDeg, float s, float v)
    {
        var c = v * s;
        var x = c * (1f - MathF.Abs((hDeg / 60f) % 2f - 1f));
        var m = v - c;
        (float rf, float gf, float bf) =
            hDeg < 60f ? (c, x, 0f) :
            hDeg < 120f ? (x, c, 0f) :
            hDeg < 180f ? (0f, c, x) :
            hDeg < 240f ? (0f, x, c) :
            hDeg < 300f ? (x, 0f, c) :
            (c, 0f, x);
        var r = Math.Clamp(PsdMath.RoundToInt((rf + m) * 255f), 0, 255);
        var g = Math.Clamp(PsdMath.RoundToInt((gf + m) * 255f), 0, 255);
        var b = Math.Clamp(PsdMath.RoundToInt((bf + m) * 255f), 0, 255);
        return (r << 16) | (g << 8) | b;
    }

    private static PsdDescriptorValue.ObjectValue ReadDescriptor(ByteReader r)
    {
        var name = r.ReadUnicodeString();
        var classId = r.ReadIdString();
        var count = Math.Clamp(r.ReadInt32(), 0, 4096);
        var items = new Dictionary<string, PsdDescriptorValue>(count, StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            if (!r.HasRemaining(4)) break;
            var key = r.ReadIdString();
            var value = ReadTypedValue(r);
            items[key] = value;
        }
        return new PsdDescriptorValue.ObjectValue(name, classId, items);
    }

    private static PsdDescriptorValue ReadTypedValue(ByteReader r)
    {
        var type = r.ReadFourCc();
        switch (type)
        {
            case "obj ":
            {
                var count = Math.Clamp(r.ReadInt32(), 0, 512);
                for (var i = 0; i < count; i++)
                {
                    var refType = r.ReadFourCc();
                    SkipReference(r, refType);
                }
                return PsdDescriptorValue.UnknownValue.Instance;
            }
            case "Objc":
            case "GlbO":
                return ReadDescriptor(r);
            case "VlLs":
            {
                var count = Math.Clamp(r.ReadInt32(), 0, 8192);
                var list = new List<PsdDescriptorValue>(count);
                for (var i = 0; i < count; i++)
                {
                    if (!r.HasRemaining(4)) break;
                    list.Add(ReadTypedValue(r));
                }
                return new PsdDescriptorValue.ListValue(list);
            }
            case "doub":
                return new PsdDescriptorValue.DoubleValue(r.ReadDouble());
            case "UntF":
            {
                var unit = r.ReadFourCc();
                var value = r.ReadDouble();
                return new PsdDescriptorValue.UnitDoubleValue(unit, value);
            }
            case "TEXT":
                return new PsdDescriptorValue.TextValue(r.ReadUnicodeString());
            case "enum":
            {
                var typeId = r.ReadIdString();
                var enumVal = r.ReadIdString();
                return new PsdDescriptorValue.EnumValue(typeId, enumVal);
            }
            case "long":
                return new PsdDescriptorValue.LongValue(r.ReadInt32());
            case "comp":
                return new PsdDescriptorValue.CompValue(r.ReadInt64());
            case "bool":
                return new PsdDescriptorValue.BoolValue(r.ReadUByte() != 0);
            case "type":
            case "GlbC":
            {
                var name = r.ReadUnicodeString();
                var classId = r.ReadIdString();
                return new PsdDescriptorValue.ClassValue(name, classId);
            }
            case "alis":
            case "tdta":
            {
                var len = Math.Max(0, r.ReadInt32());
                return new PsdDescriptorValue.RawDataValue(r.ReadBytes(len));
            }
            case "ObAr":
            {
                r.ReadInt32(); // version
                r.ReadUnicodeString(); // name
                r.ReadIdString(); // classId
                var listCount = Math.Clamp(r.ReadInt32(), 0, 4096);
                for (var i = 0; i < listCount; i++)
                {
                    if (!r.HasRemaining(4)) break;
                    r.ReadIdString(); // key
                    var unitType = r.ReadFourCc();
                    if (unitType == "UnFl")
                    {
                        r.ReadFourCc();
                        var len = Math.Clamp(r.ReadInt32(), 0, 100000);
                        r.Skip(len * 8);
                    }
                    else
                    {
                        break;
                    }
                }
                return PsdDescriptorValue.UnknownValue.Instance;
            }
            default:
                throw new ArgumentException($"Unsupported descriptor OSType: '{type}'");
        }
    }

    private static void SkipReference(ByteReader r, string refType)
    {
        switch (refType)
        {
            case "prop":
                r.ReadUnicodeString();
                r.ReadIdString();
                r.ReadIdString();
                break;
            case "Clss":
                r.ReadUnicodeString();
                r.ReadIdString();
                break;
            case "Enmr":
                r.ReadUnicodeString();
                r.ReadIdString();
                r.ReadIdString();
                r.ReadIdString();
                break;
            case "rele":
                r.ReadUnicodeString();
                r.ReadIdString();
                r.ReadInt32();
                break;
            case "Idnt":
            case "indx":
                r.ReadInt32();
                break;
            case "name":
                r.ReadUnicodeString();
                r.ReadIdString();
                r.ReadUnicodeString();
                break;
            default:
                throw new ArgumentException($"Unsupported descriptor ref type: '{refType}'");
        }
    }

    private sealed class ByteReader(byte[] data, int start = 0)
    {
        private int _pos = start;

        public bool HasRemaining(int count) => _pos + count <= data.Length;

        public void Skip(int count) => _pos = Math.Min(data.Length, _pos + Math.Max(0, count));

        public int ReadUByte()
        {
            if (_pos >= data.Length) throw new IndexOutOfRangeException("EOF");
            return data[_pos++] & 0xFF;
        }

        public int ReadInt32()
        {
            if (_pos + 4 > data.Length) throw new IndexOutOfRangeException("EOF int32");
            var v = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(_pos, 4));
            _pos += 4;
            return v;
        }

        public long ReadInt64()
        {
            if (_pos + 8 > data.Length) throw new IndexOutOfRangeException("EOF int64");
            var v = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(_pos, 8));
            _pos += 8;
            return v;
        }

        public double ReadDouble()
        {
            if (_pos + 8 > data.Length) throw new IndexOutOfRangeException("EOF double");
            var v = BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(_pos, 8));
            _pos += 8;
            return v;
        }

        public string ReadFourCc()
        {
            if (_pos + 4 > data.Length) throw new IndexOutOfRangeException("EOF fourcc");
            var s = Encoding.Latin1.GetString(data, _pos, 4);
            _pos += 4;
            return s;
        }

        public byte[] ReadBytes(int len)
        {
            var safe = Math.Clamp(len, 0, data.Length - _pos);
            var outArr = new byte[safe];
            Buffer.BlockCopy(data, _pos, outArr, 0, safe);
            _pos += safe;
            return outArr;
        }

        public string ReadIdString()
        {
            var len = ReadInt32();
            var actual = len == 0 ? 4 : len;
            if (actual < 0 || _pos + actual > data.Length)
                throw new IndexOutOfRangeException($"EOF id string len={actual}");
            var s = Encoding.Latin1.GetString(data, _pos, actual);
            _pos += actual;
            return s;
        }

        public string ReadUnicodeString()
        {
            var charCount = Math.Clamp(ReadInt32(), 0, 65535);
            var byteLen = charCount * 2;
            if (_pos + byteLen > data.Length)
                throw new IndexOutOfRangeException($"EOF unicode string chars={charCount}");
            var raw = Encoding.BigEndianUnicode.GetString(data, _pos, byteLen);
            _pos += byteLen;
            return raw.TrimEnd('\0');
        }
    }
}
