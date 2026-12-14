using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LumiIris.Core.Imaging;
using LumiIris.Core.Models;
using SkiaSharp;

namespace LumiIris.Desktop.Services;

/// <summary>
/// Thread-safe thumbnail & processed-eye PNG cache shared by headless ViewModels and the WebView2 resource server.
/// </summary>
public sealed class DesktopThumbnailService
{
    private const int MaxEntries = 800;
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _processedCache = new();
    private readonly LinkedList<string> _lru = new();
    private readonly string _diskCacheDir;

    public DesktopThumbnailService()
    {
        _diskCacheDir = Path.Combine(DesktopStoragePaths.CacheDir, "ui_thumbs");
        Directory.CreateDirectory(_diskCacheDir);
    }

    public async Task<string?> LoadThumbnailAsync(string filePath, int maxDim = 180)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        var full = Path.GetFullPath(filePath);
        var stamp = File.GetLastWriteTimeUtc(full).Ticks;
        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{full}|{maxDim}|{stamp}")))[..16];
        var outPath = Path.Combine(_diskCacheDir, $"{keyHash}.png");
        if (File.Exists(outPath)) return outPath;

        return await Task.Run(() =>
        {
            if (File.Exists(outPath)) return outPath;
            using var sk = SkiaBitmapCodec.DecodeFile(full, maxDim);
            if (sk == null) return full;
            SkiaBitmapCodec.SaveBitmapAsPng(sk, outPath);
            return outPath;
        });
    }

    public async Task<string?> SaveTempPreviewAsync(SKBitmap bmp, string prefix, int maxDim = 640)
    {
        var outPath = Path.Combine(_diskCacheDir, $"{prefix}_{Guid.NewGuid().ToString("N")[..10]}.png");
        return await Task.Run(() =>
        {
            var longest = Math.Max(bmp.Width, bmp.Height);
            if (maxDim > 0 && longest > maxDim)
            {
                var scale = (float)maxDim / longest;
                using var scaled = SkiaBitmapCodec.ScaleBitmap(
                    bmp,
                    Math.Max(1, (int)(bmp.Width * scale)),
                    Math.Max(1, (int)(bmp.Height * scale)));
                SkiaBitmapCodec.SaveBitmapAsPng(scaled, outPath);
            }
            else
            {
                SkiaBitmapCodec.SaveBitmapAsPng(bmp, outPath);
            }
            return outPath;
        });
    }

    public byte[]? GetOrRenderProcessedEyePng(
        EyeAsset asset,
        bool rightSide,
        OutputColorMode colorMode,
        int maxDim = 2048)
    {
        var path = asset.BitmapPathFor(rightSide);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var stamp = File.GetLastWriteTimeUtc(path).Ticks;
        var key = $"{asset.Id}|{(rightSide ? "R" : "L")}|{path}|{stamp}|{asset.EffectiveColorAdjustment}|{asset.EffectiveWhiteBgRemoval}|{asset.CircularCrop}|{asset.EffectiveOverlay}|{colorMode}|{maxDim}";

        lock (_lock)
        {
            if (_processedCache.TryGetValue(key, out var hit))
                return hit;
        }

        byte[] bytes;
        if (EyeBitmapProcessor.IsIdentityProcessing(asset, colorMode) &&
            string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            using var codec = SKCodec.Create(path);
            if (codec != null &&
                codec.EncodedOrigin == SKEncodedOrigin.TopLeft &&
                (maxDim <= 0 || Math.Max(codec.Info.Width, codec.Info.Height) <= Math.Max(maxDim, 4096)) &&
                (codec.Info.ColorSpace == null || codec.Info.ColorSpace.IsSrgb))
            {
                bytes = File.ReadAllBytes(path);
                lock (_lock)
                {
                    _processedCache[key] = bytes;
                    _lru.AddLast(key);
                    while (_processedCache.Count > MaxEntries && _lru.First is { } first)
                    {
                        _lru.RemoveFirst();
                        _processedCache.Remove(first.Value);
                    }
                }
                return bytes;
            }
        }

        using var raw = SkiaBitmapCodec.DecodeFile(path, maxDim);
        if (raw == null) return null;
        using var processed = EyeBitmapProcessor.ProcessAssetBitmap(raw, asset, colorMode);
        bytes = SkiaBitmapCodec.EncodePngBytes(processed);

        lock (_lock)
        {
            _processedCache[key] = bytes;
            _lru.AddLast(key);
            while (_processedCache.Count > MaxEntries && _lru.First is { } first)
            {
                _lru.RemoveFirst();
                _processedCache.Remove(first.Value);
            }
        }
        return bytes;
    }
}
