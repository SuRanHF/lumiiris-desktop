using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LumiIris.Core.Models;

public sealed record ExportNamingConfig(
    string Template = ExportFileNameBuilder.DefaultTemplate,
    string CustomBaseName = "",
    string ExportTag = ""
);

/// <summary>
/// Builds clean, deterministic, filesystem-safe export filenames from group names,
/// eye diameters, active preset/craft tags, and customizable templates.
/// Example: group "列" + 13mm -> "列-13"; with tag "水贴" -> "列-13-水贴".
/// </summary>
public static partial class ExportFileNameBuilder
{
    public const string DefaultTemplate = "{group}-{size}-{tag}";

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex TokenRegex();

    public static string BuildBaseName(
        ExportNamingConfig? naming,
        IReadOnlyList<EyeAsset> assets,
        LayoutConfig config,
        string projectName,
        string? activePresetName = null,
        int? pageIndexZeroBased = null,
        int totalPages = 1,
        bool isShowcase = false,
        DateTime? now = null)
    {
        var effNaming = naming ?? new ExportNamingConfig();
        var template = string.IsNullOrWhiteSpace(effNaming.Template)
            ? DefaultTemplate
            : effNaming.Template.Trim();

        var activeAssets = assets.Where(a => a.Enabled).ToList();
        if (activeAssets.Count == 0)
            activeAssets = assets.ToList();

        var groupToken = ResolveGroupToken(effNaming.CustomBaseName, activeAssets, projectName);
        var sizeToken = ResolveSizeToken(activeAssets);
        var baseToken = ResolveEyeBaseToken(activeAssets, config.EffectiveEyeBase);
        var tagToken = (effNaming.ExportTag ?? string.Empty).Trim();
        var presetToken = (activePresetName ?? string.Empty).Trim();
        var colorToken = config.ColorMode == OutputColorMode.CMYK ? "CMYK" : "RGB";
        var dpiToken = $"{Math.Max(72, config.Dpi)}dpi";
        var dateToken = (now ?? DateTime.Now).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        var replaced = TokenRegex().Replace(template, m =>
        {
            var key = m.Groups[1].Value.Trim().ToLowerInvariant();
            return key switch
            {
                "group" or "组名" or "name" => groupToken,
                "size" or "尺寸" or "mm" => sizeToken,
                "tag" or "标签" or "后缀" or "工艺" => tagToken,
                "preset" or "预设" or "预设名" => presetToken,
                "base" or "眼底" => baseToken,
                "color" or "色彩" => colorToken,
                "dpi" => dpiToken,
                "date" or "日期" => dateToken,
                _ => m.Value
            };
        });

        var cleaned = CleanupSeparators(replaced);
        if (isShowcase)
            cleaned = string.IsNullOrEmpty(cleaned) ? "LumiIris-色卡" : $"{cleaned}-色卡";
        if (!isShowcase && totalPages > 1 && pageIndexZeroBased is { } pIdx && pIdx >= 0)
            cleaned = string.IsNullOrEmpty(cleaned) ? $"LumiIris-P{pIdx + 1}" : $"{cleaned}-P{pIdx + 1}";

        return SanitizeFileName(cleaned, fallback: isShowcase ? "LumiIris-色卡" : "LumiIris");
    }

    public static string SanitizeFileName(string? raw, string fallback = "LumiIris")
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsControl(ch) || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || Array.IndexOf(invalid, ch) >= 0)
                sb.Append('-');
            else
                sb.Append(ch);
        }

        var cleaned = CleanupSeparators(sb.ToString()).Trim('.', ' ', '-', '_');
        if (cleaned.Length > 100)
            cleaned = cleaned[..100].Trim('.', ' ', '-', '_');
        if (string.IsNullOrWhiteSpace(cleaned))
            return fallback;
        if (WindowsReservedNames.Contains(cleaned))
            cleaned = $"{cleaned}_file";
        return cleaned;
    }

    private static string ResolveGroupToken(string? customBaseName, IReadOnlyList<EyeAsset> activeAssets, string projectName)
    {
        if (!string.IsNullOrWhiteSpace(customBaseName))
            return customBaseName.Trim();

        var distinctGroups = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in activeAssets)
        {
            var g = a.EffectiveImportGroupName.Trim();
            if (string.IsNullOrWhiteSpace(g)) continue;
            if (seen.Add(g))
                distinctGroups.Add(g);
        }

        if (distinctGroups.Count > 1)
            distinctGroups.RemoveAll(g => g == "默认素材组");

        if (distinctGroups.Count == 1)
        {
            var only = distinctGroups[0];
            if (only == "默认素材组" && !string.IsNullOrWhiteSpace(projectName) &&
                !projectName.StartsWith("新建排版工程", StringComparison.Ordinal))
                return projectName.Trim();
            return only;
        }
        if (distinctGroups.Count == 2)
            return $"{distinctGroups[0]}+{distinctGroups[1]}";
        if (distinctGroups.Count >= 3)
            return $"{distinctGroups[0]}+{distinctGroups[1]}等{distinctGroups.Count}组";

        return !string.IsNullOrWhiteSpace(projectName) ? projectName.Trim() : "LumiIris";
    }

    private static string ResolveSizeToken(IReadOnlyList<EyeAsset> activeAssets)
    {
        if (activeAssets.Count == 0) return string.Empty;
        var sizes = activeAssets
            .Select(a => Math.Round(a.NominalDiameterMm, 1))
            .Distinct()
            .OrderBy(v => v)
            .Select(v => v.ToString("0.#", CultureInfo.InvariantCulture))
            .ToList();

        if (sizes.Count == 0) return string.Empty;
        if (sizes.Count <= 3) return string.Join("_", sizes);
        return $"{sizes[0]}~{sizes[^1]}";
    }

    private static string ResolveEyeBaseToken(IReadOnlyList<EyeAsset> activeAssets, EyeBaseConfig globalEyeBase)
    {
        var baseSizes = activeAssets
            .Where(a => a.IsEyeBaseActive(globalEyeBase))
            .Select(a => Math.Round(a.EffectiveEyeBaseDiameterMm(globalEyeBase), 1))
            .Distinct()
            .OrderBy(v => v)
            .Select(v => v.ToString("0.#", CultureInfo.InvariantCulture))
            .ToList();

        if (baseSizes.Count == 0) return string.Empty;
        return baseSizes.Count <= 2
            ? $"底{string.Join("_", baseSizes)}"
            : $"底{baseSizes[0]}~{baseSizes[^1]}";
    }

    private static string CleanupSeparators(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        char prev = '\0';
        foreach (var ch in input.Trim())
        {
            var isDashSep = ch is '-' or '_';
            if (isDashSep && (prev is '-' or '_' or '\0'))
                continue;
            if (ch == ' ' && prev == ' ')
                continue;
            sb.Append(ch);
            prev = ch;
        }
        return sb.ToString().Trim('-', '_', ' ');
    }
}
