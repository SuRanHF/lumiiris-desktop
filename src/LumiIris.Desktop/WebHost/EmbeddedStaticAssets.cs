using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace LumiIris.Desktop.WebHost;

public static class EmbeddedStaticAssets
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> ResourceMap = new(BuildResourceMap);

    private static IReadOnlyDictionary<string, string> BuildResourceMap()
    {
        var asm = typeof(EmbeddedStaticAssets).Assembly;
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in asm.GetManifestResourceNames())
        {
            var normalized = raw.Replace('\\', '/');
            dict[normalized] = raw;
        }
        return dict;
    }

    public static Stream? OpenStream(string logicalPath)
    {
        var clean = (logicalPath ?? string.Empty).TrimStart('/').Replace('\\', '/');
        if (string.IsNullOrEmpty(clean)) clean = "wwwroot/index.html";
        if (!ResourceMap.Value.TryGetValue(clean, out var realName)) return null;

        using var raw = typeof(EmbeddedStaticAssets).Assembly.GetManifestResourceStream(realName);
        if (raw == null) return null;
        var ms = new MemoryStream();
        raw.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }

    public static string GetMimeType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" or ".mjs" => "application/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            ".woff" => "font/woff",
            _ => "application/octet-stream"
        };
}
