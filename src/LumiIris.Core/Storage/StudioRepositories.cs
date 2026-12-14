using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using LumiIris.Core.Psd;

namespace LumiIris.Core.Storage;

public static class StudioJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed class ProjectRepository
{
    private readonly string _rootDir;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public ProjectRepository(string? rootDir = null)
    {
        _rootDir = rootDir ?? DesktopStoragePaths.AppDataDir;
        Directory.CreateDirectory(ProjectsDir);
        Directory.CreateDirectory(PresetsDir);
    }

    private string ProjectsDir => Path.Combine(_rootDir, "projects");
    private string PresetsDir => Path.Combine(_rootDir, "presets");

    public string RootDir => _rootDir;

    public string GetProjectAssetDir(string projectId)
    {
        var dir = Path.Combine(ProjectsDir, projectId, "assets");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string SaveProject(IrisProject project)
    {
        var dir = Path.Combine(ProjectsDir, project.Id);
        var file = Path.Combine(dir, "project.json");
        var updated = project with { UpdatedAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        var json = JsonSerializer.Serialize(updated, StudioJson.Options);

        _writeLock.Wait();
        try
        {
            Directory.CreateDirectory(dir);
            WriteTextAtomically(file, json);
            return file;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<string> SaveProjectAsync(IrisProject project)
    {
        var dir = Path.Combine(ProjectsDir, project.Id);
        var file = Path.Combine(dir, "project.json");
        var updated = project with { UpdatedAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        var json = JsonSerializer.Serialize(updated, StudioJson.Options);

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(dir);
            var tmp = file + $".{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(tmp, json).ConfigureAwait(false);
            MoveWithRetry(tmp, file);
            return file;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static void WriteTextAtomically(string targetFile, string content)
    {
        var tmp = targetFile + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, content);
        MoveWithRetry(tmp, targetFile);
    }

    private static void MoveWithRetry(string tmpFile, string targetFile)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.Move(tmpFile, targetFile, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
        }
        try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
    }

    public async Task<string> ExportProjectBundleFileAsync(IrisProject project, string targetPath)
    {
        var parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var tmpPath = targetPath + $".{Guid.NewGuid():N}.tmp";

        await Task.Run(() =>
        {
            var packed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            using (var fs = File.Create(tmpPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                string? PackAssetFile(string? srcPath, string entryStem)
                {
                    if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath))
                        return srcPath;
                    if (packed.TryGetValue(srcPath, out var existingRel))
                        return existingRel;

                    var ext = Path.GetExtension(srcPath);
                    if (string.IsNullOrEmpty(ext)) ext = ".png";
                    var relPath = $"assets/{entryStem}{ext}";
                    var entry = zip.CreateEntry(relPath, CompressionLevel.Fastest);
                    using (var entryStream = entry.Open())
                    using (var srcStream = File.OpenRead(srcPath))
                        srcStream.CopyTo(entryStream);
                    packed[srcPath] = relPath;
                    return relPath;
                }

                var assets = project.EffectiveAssets;
                var bundledAssets = new List<EyeAsset>(assets.Count);
                for (var i = 0; i < assets.Count; i++)
                {
                    var a = assets[i];
                    var packedL = PackAssetFile(a.LocalBitmapPath, $"eye_{i:D3}_L") ?? a.LocalBitmapPath;
                    var packedR = string.IsNullOrWhiteSpace(a.PairedRightBitmapPath)
                        ? null
                        : PackAssetFile(a.PairedRightBitmapPath, $"eye_{i:D3}_R");
                    var packedIcc = string.IsNullOrWhiteSpace(a.SourceIccProfilePath)
                        ? null
                        : PackAssetFile(a.SourceIccProfilePath, $"icc_{i:D3}");
                    bundledAssets.Add(a with
                    {
                        LocalBitmapPath = packedL,
                        PairedRightBitmapPath = packedR,
                        SourceIccProfilePath = packedIcc
                    });
                }

                var cfg = project.Config;
                if (cfg?.ShowcaseConfig?.WatermarkCustomImagePath is { } wmPath &&
                    !string.IsNullOrWhiteSpace(wmPath) &&
                    File.Exists(wmPath))
                {
                    var packedWm = PackAssetFile(wmPath, "watermark");
                    cfg = cfg with { ShowcaseConfig = cfg.ShowcaseConfig with { WatermarkCustomImagePath = packedWm } };
                }

                var updated = project with
                {
                    UpdatedAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Config = cfg,
                    Assets = bundledAssets
                };

                var projEntry = zip.CreateEntry("project.json", CompressionLevel.Fastest);
                using var ps = projEntry.Open();
                using var writer = new StreamWriter(ps, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(JsonSerializer.Serialize(updated, StudioJson.Options));
            }

            File.Move(tmpPath, targetPath, overwrite: true);
        }).ConfigureAwait(false);

        return targetPath;
    }

    public async Task<IrisProject> ImportProjectFromFileAsync(string sourcePath)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("找不到指定的工程文件", sourcePath);

        var isZip = await Task.Run(() =>
        {
            Span<byte> hdr = stackalloc byte[2];
            using var fs = File.OpenRead(sourcePath);
            var read = fs.Read(hdr);
            return read == 2 && hdr[0] == (byte)'P' && hdr[1] == (byte)'K';
        }).ConfigureAwait(false);

        var localId = $"proj_{Guid.NewGuid().ToString("N")[..8]}";
        var assetDir = GetProjectAssetDir(localId);

        if (isZip)
        {
            return await Task.Run(() =>
            {
                using var fs = File.OpenRead(sourcePath);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

                var projEntry = zip.GetEntry("project.json")
                    ?? throw new InvalidDataException("工程压缩包内缺少 project.json");

                IrisProject parsed;
                using (var ps = projEntry.Open())
                using (var reader = new StreamReader(ps, Encoding.UTF8))
                {
                    parsed = JsonSerializer.Deserialize<IrisProject>(reader.ReadToEnd(), StudioJson.Options)
                             ?? throw new InvalidDataException("无法解析工程文件内的 project.json");
                }

                var relToAbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in zip.Entries)
                {
                    var norm = entry.FullName.Replace('\\', '/');
                    if (norm.EndsWith("/", StringComparison.Ordinal) ||
                        !norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var safeName = Path.GetFileName(norm);
                    if (string.IsNullOrWhiteSpace(safeName)) continue;
                    var dest = Path.Combine(assetDir, safeName);
                    using (var es = entry.Open())
                    using (var outFs = File.Create(dest))
                        es.CopyTo(outFs);
                    relToAbs[norm] = dest;
                }

                string ResolvePath(string rawPath)
                {
                    if (string.IsNullOrWhiteSpace(rawPath)) return rawPath;
                    var norm = rawPath.Replace('\\', '/');
                    return relToAbs.TryGetValue(norm, out var abs) ? abs : rawPath;
                }

                var restoredAssets = parsed.EffectiveAssets.Select(a => a with
                {
                    LocalBitmapPath = ResolvePath(a.LocalBitmapPath),
                    PairedRightBitmapPath = string.IsNullOrWhiteSpace(a.PairedRightBitmapPath)
                        ? null
                        : ResolvePath(a.PairedRightBitmapPath!),
                    SourceIccProfilePath = string.IsNullOrWhiteSpace(a.SourceIccProfilePath)
                        ? null
                        : ResolvePath(a.SourceIccProfilePath!)
                }).ToList();

                var cfg = parsed.Config;
                if (cfg?.ShowcaseConfig?.WatermarkCustomImagePath is { } wmPath && !string.IsNullOrWhiteSpace(wmPath))
                {
                    cfg = cfg with
                    {
                        ShowcaseConfig = cfg.ShowcaseConfig with { WatermarkCustomImagePath = ResolvePath(wmPath) }
                    };
                }

                var imported = parsed with
                {
                    Id = localId,
                    UpdatedAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Config = cfg,
                    Assets = restoredAssets
                };
                SaveProject(imported);
                return imported;
            }).ConfigureAwait(false);
        }

        // Backward-compatible legacy plain JSON .lumi / .json project import
        var text = await File.ReadAllTextAsync(sourcePath).ConfigureAwait(false);
        var legacy = JsonSerializer.Deserialize<IrisProject>(text, StudioJson.Options)
                     ?? throw new InvalidDataException("无法解析工程文件 (.lumi/.json)");

        var copiedLegacy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string CopyLegacyIfOutside(string path, string stem)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return path;
            if (copiedLegacy.TryGetValue(path, out var cached)) return cached;
            var ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) ext = ".png";
            var dest = Path.Combine(assetDir, $"{stem}{ext}");
            File.Copy(path, dest, overwrite: true);
            copiedLegacy[path] = dest;
            return dest;
        }

        var legacyAssets = legacy.EffectiveAssets.Select((a, idx) => a with
        {
            LocalBitmapPath = CopyLegacyIfOutside(a.LocalBitmapPath, $"eye_{idx:D3}_L"),
            PairedRightBitmapPath = string.IsNullOrWhiteSpace(a.PairedRightBitmapPath)
                ? null
                : CopyLegacyIfOutside(a.PairedRightBitmapPath!, $"eye_{idx:D3}_R")
        }).ToList();

        var resolvedLegacy = legacy with
        {
            Id = localId,
            UpdatedAtEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Assets = legacyAssets
        };
        SaveProject(resolvedLegacy);
        return resolvedLegacy;
    }

    public async Task<IReadOnlyList<IrisProject>> ListProjectsAsync()
    {
        if (!Directory.Exists(ProjectsDir)) return Array.Empty<IrisProject>();
        var result = new List<IrisProject>();
        foreach (var dir in Directory.GetDirectories(ProjectsDir))
        {
            var f = Path.Combine(dir, "project.json");
            if (!File.Exists(f)) continue;
            try
            {
                var text = await File.ReadAllTextAsync(f);
                var proj = JsonSerializer.Deserialize<IrisProject>(text, StudioJson.Options);
                if (proj != null) result.Add(proj);
            }
            catch
            {
                // Skip corrupted project file rather than failing startup
            }
        }
        return result.OrderByDescending(p => p.UpdatedAtEpochMs).ToList();
    }

    public bool DeleteProject(string projectId)
    {
        var dir = Path.Combine(ProjectsDir, projectId);
        if (!Directory.Exists(dir)) return false;
        Directory.Delete(dir, recursive: true);
        return true;
    }

    public async Task<string> SavePresetAsync(LayoutPresetTemplate template)
    {
        Directory.CreateDirectory(PresetsDir);
        var file = Path.Combine(PresetsDir, $"{template.Id}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(template, StudioJson.Options));
        return file;
    }

    public async Task<IReadOnlyList<LayoutPresetTemplate>> ListPresetsAsync()
    {
        if (!Directory.Exists(PresetsDir)) return Array.Empty<LayoutPresetTemplate>();
        var list = new List<LayoutPresetTemplate>();
        foreach (var f in Directory.GetFiles(PresetsDir, "*.json"))
        {
            try
            {
                var text = await File.ReadAllTextAsync(f);
                var tpl = JsonSerializer.Deserialize<LayoutPresetTemplate>(text, StudioJson.Options);
                if (tpl != null) list.Add(tpl);
            }
            catch
            {
                // Ignore corrupted preset
            }
        }
        return list.OrderByDescending(p => p.CreatedAtEpochMs).ToList();
    }

    public bool DeletePreset(string templateId)
    {
        var file = Path.Combine(PresetsDir, $"{templateId}.json");
        if (!File.Exists(file)) return false;
        File.Delete(file);
        return true;
    }
}

public sealed class EyeLibraryRepository
{
    private readonly string _rootDir;
    private readonly object _sync = new();

    public EyeLibraryRepository(string? rootDir = null)
    {
        _rootDir = rootDir ?? Path.Combine(DesktopStoragePaths.AppDataDir, "library");
        Directory.CreateDirectory(_rootDir);
        Directory.CreateDirectory(AssetsDir);
    }

    public string RootDir => _rootDir;
    private string AssetsDir => Path.Combine(_rootDir, "assets");
    private string IccDir => Path.Combine(_rootDir, "icc_profiles");
    private string ManifestFile => Path.Combine(_rootDir, "library.json");

    public IReadOnlyList<EyeLibraryEntry> ListEntries()
    {
        lock (_sync)
        {
            return LoadManifestNoLock()
                .OrderByDescending(e => e.CreatedAtEpochMs > 0 ? e.CreatedAtEpochMs : e.UpdatedAtEpochMs)
                .ThenBy(e => e.Code, NaturalStringComparer.Instance)
                .ThenBy(e => e.Name, NaturalStringComparer.Instance)
                .ToList();
        }
    }

    public EyeLibraryEntry? SaveAsset(EyeAsset asset, string? groupNameOverride = null)
    {
        var list = SaveAssets(new[] { asset }, groupNameOverride);
        return list.Count > 0 ? list[0] : null;
    }

    public IReadOnlyList<EyeLibraryEntry> SaveAssets(IReadOnlyList<EyeAsset> assets, string? groupNameOverride = null)
    {
        if (assets.Count == 0) return Array.Empty<EyeLibraryEntry>();

        lock (_sync)
        {
            Directory.CreateDirectory(_rootDir);
            Directory.CreateDirectory(AssetsDir);
            var existing = LoadManifestNoLock();
            var added = new List<EyeLibraryEntry>();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            foreach (var asset in assets)
            {
                if (string.IsNullOrWhiteSpace(asset.LocalBitmapPath) || !File.Exists(asset.LocalBitmapPath))
                    continue;

                var id = $"lib_{Guid.NewGuid():N}"[..16];
                var leftDest = CopyAssetFileToDir(asset.LocalBitmapPath, AssetsDir, $"{id}_L");
                if (string.IsNullOrEmpty(leftDest)) continue;

                string? rightDest = null;
                if (!string.IsNullOrWhiteSpace(asset.PairedRightBitmapPath) && File.Exists(asset.PairedRightBitmapPath))
                    rightDest = CopyAssetFileToDir(asset.PairedRightBitmapPath, AssetsDir, $"{id}_R");

                var rawGroup = !string.IsNullOrWhiteSpace(groupNameOverride)
                    ? groupNameOverride.Trim()
                    : asset.EffectiveImportGroupName;
                if (string.IsNullOrWhiteSpace(rawGroup)) rawGroup = "默认眼珠库";
                if (rawGroup.Length > 32) rawGroup = rawGroup[..32];

                var persistedIccPath = !string.IsNullOrWhiteSpace(asset.SourceIccProfilePath) && File.Exists(asset.SourceIccProfilePath)
                    ? asset.SourceIccProfilePath
                    : (!string.IsNullOrWhiteSpace(asset.PsdSourcePath)
                        ? PsdCmykSeparator.PersistCmykIccProfile(
                            PsdCmykSeparator.TryExtractCmykIccFromPsd(asset.PsdSourcePath),
                            IccDir)
                        : null);

                var entry = new EyeLibraryEntry(
                    Id: id,
                    Name: string.IsNullOrWhiteSpace(asset.Name) ? "未命名眼珠" : asset.Name.Trim(),
                    Code: string.IsNullOrWhiteSpace(asset.Code) ? "#01" : asset.Code.Trim(),
                    GroupName: rawGroup,
                    SourceType: asset.SourceType,
                    LocalBitmapPath: leftDest,
                    PairedRightBitmapPath: rightDest,
                    OriginalWidthPx: asset.OriginalWidthPx,
                    OriginalHeightPx: asset.OriginalHeightPx,
                    NominalDiameterMm: asset.NominalDiameterMm,
                    VerticalContentRatio: asset.VerticalContentRatio,
                    TargetWidthMm: asset.TargetWidthMm,
                    TargetHeightMm: asset.TargetHeightMm,
                    LockAspectRatio: asset.LockAspectRatio,
                    IrisRatio: asset.IrisRatio,
                    SourceDpi: asset.SourceDpi,
                    CircularCrop: asset.CircularCrop,
                    ColorAdjustment: asset.ColorAdjustment,
                    WhiteBgRemoval: asset.WhiteBgRemoval,
                    Overlay: asset.Overlay,
                    EyeBaseEnabledOverride: asset.EyeBaseEnabledOverride,
                    EyeBaseDiameterMmOverride: asset.EyeBaseDiameterMmOverride,
                    CreatedAtEpochMs: now,
                    UpdatedAtEpochMs: now,
                    ColorFamilyId: asset.ColorFamilyId,
                    ColorFamilyName: asset.ColorFamilyName,
                    ColorFamilyHex: asset.ColorFamilyHex,
                    SourceIccProfilePath: persistedIccPath);
                added.Add(entry);
            }

            if (added.Count > 0)
            {
                existing.AddRange(added);
                SaveManifestNoLock(existing);
            }
            return added;
        }
    }

    public bool RenameEntry(string entryId, string newName)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return false;
        if (trimmed.Length > 32) trimmed = trimmed[..32];

        lock (_sync)
        {
            var entries = LoadManifestNoLock();
            var idx = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
            if (idx < 0) return false;

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            entries[idx] = entries[idx] with { Name = trimmed, UpdatedAtEpochMs = now };
            SaveManifestNoLock(entries);
            return true;
        }
    }

    public int RenameGroup(string oldGroupName, string newGroupName)
    {
        var oldTrimmed = string.IsNullOrWhiteSpace(oldGroupName) ? "默认眼珠库" : oldGroupName.Trim();
        var newTrimmed = (newGroupName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(newTrimmed)) return 0;
        if (newTrimmed.Length > 32) newTrimmed = newTrimmed[..32];

        lock (_sync)
        {
            var entries = LoadManifestNoLock();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var count = 0;
            for (var i = 0; i < entries.Count; i++)
            {
                if (!string.Equals(entries[i].EffectiveGroupName, oldTrimmed, StringComparison.Ordinal))
                    continue;
                entries[i] = entries[i] with { GroupName = newTrimmed, UpdatedAtEpochMs = now };
                count++;
            }
            if (count > 0) SaveManifestNoLock(entries);
            return count;
        }
    }

    public bool DeleteEntry(string entryId)
    {
        EyeLibraryEntry? removed = null;
        lock (_sync)
        {
            var entries = LoadManifestNoLock();
            var idx = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
            if (idx < 0) return false;

            removed = entries[idx];
            entries.RemoveAt(idx);
            SaveManifestNoLock(entries);
        }

        if (removed != null)
        {
            TryDeleteManagedFile(removed.LocalBitmapPath);
            TryDeleteManagedFile(removed.PairedRightBitmapPath);
        }
        return true;
    }

    public int DeleteEntries(IReadOnlyList<string> entryIds)
    {
        if (entryIds.Count == 0) return 0;
        var idSet = new HashSet<string>(entryIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
        if (idSet.Count == 0) return 0;

        List<EyeLibraryEntry> removed;
        lock (_sync)
        {
            var entries = LoadManifestNoLock();
            removed = entries.Where(e => idSet.Contains(e.Id)).ToList();
            if (removed.Count == 0) return 0;

            var kept = entries.Where(e => !idSet.Contains(e.Id)).ToList();
            SaveManifestNoLock(kept);
        }

        foreach (var e in removed)
        {
            TryDeleteManagedFile(e.LocalBitmapPath);
            TryDeleteManagedFile(e.PairedRightBitmapPath);
        }
        return removed.Count;
    }

    public int DeleteGroup(string groupName)
    {
        var target = string.IsNullOrWhiteSpace(groupName) ? "默认眼珠库" : groupName.Trim();
        List<EyeLibraryEntry> removed;
        lock (_sync)
        {
            var entries = LoadManifestNoLock();
            removed = entries.Where(e => string.Equals(e.EffectiveGroupName, target, StringComparison.Ordinal)).ToList();
            if (removed.Count == 0) return 0;

            var kept = entries.Where(e => !string.Equals(e.EffectiveGroupName, target, StringComparison.Ordinal)).ToList();
            SaveManifestNoLock(kept);
        }

        foreach (var e in removed)
        {
            TryDeleteManagedFile(e.LocalBitmapPath);
            TryDeleteManagedFile(e.PairedRightBitmapPath);
        }
        return removed.Count;
    }

    public EyeAsset? CreateWorkspaceAssetFromEntry(
        EyeLibraryEntry entry,
        ProjectRepository projectRepo,
        string projectId,
        string importGroupId,
        string importGroupName,
        int desiredCount = 4)
    {
        if (string.IsNullOrWhiteSpace(entry.LocalBitmapPath) || !File.Exists(entry.LocalBitmapPath))
            return null;

        var targetDir = projectRepo.GetProjectAssetDir(projectId);
        var assetId = $"eye_{Guid.NewGuid():N}"[..16];
        var leftDest = CopyAssetFileToDir(entry.LocalBitmapPath, targetDir, $"{assetId}_L");
        if (string.IsNullOrEmpty(leftDest)) return null;

        string? rightDest = null;
        if (!string.IsNullOrWhiteSpace(entry.PairedRightBitmapPath) && File.Exists(entry.PairedRightBitmapPath))
            rightDest = CopyAssetFileToDir(entry.PairedRightBitmapPath, targetDir, $"{assetId}_R");

        return new EyeAsset(
            Id: assetId,
            Name: entry.Name,
            Code: string.IsNullOrWhiteSpace(entry.Code) ? "#01" : entry.Code,
            SourceType: entry.SourceType,
            LocalBitmapPath: leftDest,
            PairedRightBitmapPath: rightDest,
            OriginalWidthPx: entry.OriginalWidthPx,
            OriginalHeightPx: entry.OriginalHeightPx,
            NominalDiameterMm: entry.NominalDiameterMm,
            VerticalContentRatio: entry.VerticalContentRatio,
            TargetWidthMm: entry.TargetWidthMm,
            TargetHeightMm: entry.TargetHeightMm,
            LockAspectRatio: entry.LockAspectRatio,
            IrisRatio: entry.IrisRatio,
            DesiredCount: Math.Clamp(desiredCount, 1, 99),
            ColorAdjustment: entry.ColorAdjustment,
            WhiteBgRemoval: entry.WhiteBgRemoval,
            CircularCrop: entry.CircularCrop,
            Overlay: entry.Overlay,
            SourceDpi: entry.SourceDpi,
            ImportGroupId: importGroupId,
            ImportGroupName: string.IsNullOrWhiteSpace(importGroupName) ? entry.EffectiveGroupName : importGroupName,
            Enabled: true,
            EyeBaseEnabledOverride: entry.EyeBaseEnabledOverride,
            EyeBaseDiameterMmOverride: entry.EyeBaseDiameterMmOverride,
            LayoutWeightDelta: 0,
            ColorFamilyId: !string.IsNullOrWhiteSpace(entry.ColorFamilyId)
                ? $"{importGroupId}_{entry.ColorFamilyId}"
                : null,
            ColorFamilyName: entry.ColorFamilyName,
            ColorFamilyHex: entry.ColorFamilyHex,
            SourceIccProfilePath: !string.IsNullOrWhiteSpace(entry.SourceIccProfilePath) && File.Exists(entry.SourceIccProfilePath)
                ? entry.SourceIccProfilePath
                : null);
    }

    private sealed class NaturalStringComparer : IComparer<string?>
    {
        public static readonly NaturalStringComparer Instance = new();

        public int Compare(string? a, string? b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a is null) return -1;
            if (b is null) return 1;

            int ia = 0, ib = 0;
            while (ia < a.Length && ib < b.Length)
            {
                var ca = a[ia];
                var cb = b[ib];
                if (char.IsDigit(ca) && char.IsDigit(cb))
                {
                    int sa = ia;
                    while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                    int sb = ib;
                    while (ib < b.Length && char.IsDigit(b[ib])) ib++;

                    var numA = a.AsSpan(sa, ia - sa).TrimStart('0');
                    var numB = b.AsSpan(sb, ib - sb).TrimStart('0');
                    if (numA.Length != numB.Length)
                        return numA.Length.CompareTo(numB.Length);
                    var cmpNum = numA.CompareTo(numB, StringComparison.Ordinal);
                    if (cmpNum != 0) return cmpNum;
                    var rawLenCmp = (ia - sa).CompareTo(ib - sb);
                    if (rawLenCmp != 0) return rawLenCmp;
                }
                else
                {
                    var cmp = ca.CompareTo(cb);
                    if (cmp != 0) return cmp;
                    ia++;
                    ib++;
                }
            }
            return (a.Length - ia).CompareTo(b.Length - ib);
        }
    }

    private List<EyeLibraryEntry> LoadManifestNoLock()
    {
        if (!File.Exists(ManifestFile)) return new List<EyeLibraryEntry>();
        try
        {
            var parsed = JsonSerializer.Deserialize<EyeLibraryManifest>(File.ReadAllText(ManifestFile), StudioJson.Options);
            if (parsed == null) return new List<EyeLibraryEntry>();
            return parsed.EffectiveEntries
                .Where(e => !string.IsNullOrWhiteSpace(e.LocalBitmapPath) && File.Exists(e.LocalBitmapPath))
                .Select(e => !string.IsNullOrWhiteSpace(e.PairedRightBitmapPath) && !File.Exists(e.PairedRightBitmapPath)
                    ? e with { PairedRightBitmapPath = null }
                    : e)
                .ToList();
        }
        catch
        {
            return new List<EyeLibraryEntry>();
        }
    }

    private void SaveManifestNoLock(IReadOnlyList<EyeLibraryEntry> entries)
    {
        Directory.CreateDirectory(_rootDir);
        var tmp = ManifestFile + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new EyeLibraryManifest(entries), StudioJson.Options));
        File.Move(tmp, ManifestFile, overwrite: true);
    }

    private static string? CopyAssetFileToDir(string srcPath, string destDir, string fileStem)
    {
        try
        {
            var ext = Path.GetExtension(srcPath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
            var destPath = Path.Combine(destDir, $"{fileStem}{ext}");
            File.Copy(srcPath, destPath, overwrite: true);
            return destPath;
        }
        catch
        {
            return null;
        }
    }

    private void TryDeleteManagedFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var fullAssets = Path.GetFullPath(AssetsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
            var fullTarget = Path.GetFullPath(path);
            if (!fullTarget.StartsWith(fullAssets, StringComparison.OrdinalIgnoreCase))
                return;
            if (File.Exists(fullTarget))
                File.Delete(fullTarget);
        }
        catch
        {
            // Ignore file-in-use or cleanup errors
        }
    }
}

public sealed class PreferencesStore
{
    private readonly object _sync = new();
    private readonly string _filePath;
    private AppPreferencesModel _current;

    public event Action<AppPreferencesModel>? Changed;

    public PreferencesStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(DesktopStoragePaths.AppDataDir, "preferences.json");
        _current = LoadInitial();
    }

    public AppPreferencesModel Current => _current;

    private AppPreferencesModel LoadInitial()
    {
        AppPreferencesModel? parsed = null;
        if (File.Exists(_filePath))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<AppPreferencesModel>(File.ReadAllText(_filePath), StudioJson.Options);
            }
            catch
            {
                parsed = null;
            }
        }

        var rawUrl = parsed?.ServerBaseUrl;
        var needsMigration = string.IsNullOrWhiteSpace(rawUrl) || DesktopReleaseDefaults.IsLegacyMobileRepoUrl(rawUrl);
        var resolvedUrl = needsMigration ? DesktopReleaseDefaults.GiteeRepoUrl : rawUrl!;
        var rawFallback = parsed?.FallbackDownloadUrl;
        var migrateFallback = string.IsNullOrWhiteSpace(rawFallback) || DesktopReleaseDefaults.IsLegacyCloud189Url(rawFallback);
        var resolvedFallback = migrateFallback
            ? DesktopReleaseDefaults.Cloud189ShareUrl
            : rawFallback!;

        var loaded = (parsed ?? new AppPreferencesModel()) with
        {
            ServerBaseUrl = resolvedUrl,
            FallbackDownloadUrl = resolvedFallback
        };
        if (needsMigration || migrateFallback)
            Persist(loaded);
        return loaded;
    }

    private void Persist(AppPreferencesModel model)
    {
        lock (_sync)
        {
            try
            {
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = _filePath + $".{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(model, StudioJson.Options));
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
                // Ignore transient write lock
            }
        }
    }

    public void Update(Func<AppPreferencesModel, AppPreferencesModel> transform)
    {
        var updated = transform(_current);
        _current = updated;
        Persist(updated);
        Changed?.Invoke(updated);
    }

    public void SetServerBaseUrl(string url)
    {
        var clean = (url ?? string.Empty).Trim().TrimEnd('/');
        var resolved = string.IsNullOrWhiteSpace(clean) || DesktopReleaseDefaults.IsLegacyMobileRepoUrl(clean)
            ? DesktopReleaseDefaults.GiteeRepoUrl
            : clean;
        Update(p => p with { ServerBaseUrl = resolved });
    }

    public void SetFallbackDownloadUrl(string url)
    {
        var clean = (url ?? string.Empty).Trim();
        var resolved = string.IsNullOrWhiteSpace(clean) || DesktopReleaseDefaults.IsLegacyCloud189Url(clean)
            ? DesktopReleaseDefaults.Cloud189ShareUrl
            : clean;
        Update(p => p with { FallbackDownloadUrl = resolved });
    }

    public void SaveShowcaseConfig(ShowcaseConfig showcaseConfig)
    {
        Update(p => p with { SavedShowcaseConfig = showcaseConfig });
    }

    public void MarkDesktopShortcutInitialized()
    {
        Update(p => p with { DesktopShortcutInitialized = true });
    }
}
