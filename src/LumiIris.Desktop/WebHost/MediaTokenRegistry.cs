using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LumiIris.Desktop.WebHost;

public sealed class MediaTokenRegistry
{
    private readonly ConcurrentDictionary<string, string> _tokenToPath = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _pathToToken = new(StringComparer.OrdinalIgnoreCase);

    public string? RegisterUrl(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        var full = Path.GetFullPath(filePath);
        var stamp = File.GetLastWriteTimeUtc(full).Ticks;
        var key = $"{full}|{stamp}";
        var token = _pathToToken.GetOrAdd(key, static k =>
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(k));
            return "tok_" + Convert.ToHexString(hash)[..20];
        });
        _tokenToPath[token] = full;
        return $"/api/file?token={token}";
    }

    public bool TryResolvePath(string token, out string fullPath)
    {
        if (!string.IsNullOrWhiteSpace(token) &&
            _tokenToPath.TryGetValue(token, out var path) &&
            File.Exists(path))
        {
            fullPath = path;
            return true;
        }
        fullPath = string.Empty;
        return false;
    }
}
