using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using LumiIris.Core.Models;

namespace LumiIris.Desktop.Services;

public sealed class DesktopShellService
{
    private Control? _hostControl;

    public void AttachHost(Control hostControl) => _hostControl = hostControl;

    private Task<T> RunOnUiThreadAsync<T>(Func<T> action)
    {
        var host = _hostControl;
        if (host == null || host.IsDisposed || !host.IsHandleCreated)
            return Task.FromResult(default(T)!);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void InvokeCore()
        {
            try
            {
                tcs.TrySetResult(action());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        if (host.InvokeRequired)
            host.BeginInvoke(InvokeCore);
        else
            InvokeCore();

        return tcs.Task;
    }

    public async Task<IReadOnlyList<string>> PickImportFilesAsync()
    {
        if (_hostControl == null) return Array.Empty<string>();
        var files = await RunOnUiThreadAsync<string[]>(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "导入眼珠图片 / PSD / 工程文件",
                Multiselect = true,
                Filter =
                    "全部支持格式 (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.psd;*.psb;*.lumi;*.json)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.psd;*.psb;*.lumi;*.json|" +
                    "图像文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|" +
                    "Photoshop PSD/PSB (*.psd;*.psb)|*.psd;*.psb|" +
                    "璃瞳工程文件 (*.lumi;*.json)|*.lumi;*.json"
            };
            return dlg.ShowDialog(_hostControl) == DialogResult.OK ? dlg.FileNames : Array.Empty<string>();
        });
        return files?.Where(f => !string.IsNullOrWhiteSpace(f)).ToList() ?? [];
    }

    public async Task<string?> PickSingleImageAsync(string title)
    {
        if (_hostControl == null) return null;
        return await RunOnUiThreadAsync<string?>(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = title,
                Multiselect = false,
                Filter = "图像文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
            };
            return dlg.ShowDialog(_hostControl) == DialogResult.OK ? dlg.FileName : null;
        });
    }

    public async Task<string?> PickOpenProjectFileAsync(string? defaultDir = null)
    {
        if (_hostControl == null) return null;
        return await RunOnUiThreadAsync<string?>(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "读取璃瞳工程文件 (.lumi)",
                Multiselect = false,
                InitialDirectory = !string.IsNullOrWhiteSpace(defaultDir) && Directory.Exists(defaultDir)
                    ? defaultDir
                    : DesktopStoragePaths.DefaultDesktopExportDir,
                Filter = "璃瞳工程文件 (*.lumi;*.json)|*.lumi;*.json|所有文件 (*.*)|*.*"
            };
            return dlg.ShowDialog(_hostControl) == DialogResult.OK ? dlg.FileName : null;
        });
    }

    public async Task<string?> PickFolderAsync(string title, string? initialDir = null)
    {
        if (_hostControl == null) return null;
        return await RunOnUiThreadAsync<string?>(() =>
        {
            var startDir = !string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir)
                ? initialDir
                : DesktopStoragePaths.DefaultDesktopExportDir;
            using var dlg = new FolderBrowserDialog
            {
                Description = title,
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true,
                InitialDirectory = startDir,
                SelectedPath = startDir
            };
            return dlg.ShowDialog(_hostControl) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath)
                ? dlg.SelectedPath
                : null;
        });
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension, string? defaultDir = null)
    {
        if (_hostControl == null) return null;
        return await RunOnUiThreadAsync<string?>(() =>
        {
            var ext = extension.TrimStart('.');
            using var dlg = new SaveFileDialog
            {
                Title = title,
                FileName = suggestedName,
                DefaultExt = ext,
                InitialDirectory = !string.IsNullOrWhiteSpace(defaultDir) && Directory.Exists(defaultDir)
                    ? defaultDir
                    : DesktopStoragePaths.DefaultDesktopExportDir,
                Filter = $"{ext.ToUpperInvariant()} 文件 (*.{ext})|*.{ext}"
            };
            return dlg.ShowDialog(_hostControl) == DialogResult.OK ? dlg.FileName : null;
        });
    }

    public void OpenWithSystemDefault(string pathOrUrl)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = pathOrUrl, UseShellExecute = true });
        }
        catch
        {
        }
    }

    public Task CopyTextAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        var clean = text.Trim();
        if (_hostControl == null) return Task.CompletedTask;

        return RunOnUiThreadAsync(() =>
        {
            try { Clipboard.SetText(clean); } catch { }
            return true;
        });
    }

    public void RevealInFileManager(string filePath)
    {
        try
        {
            if (DesktopStoragePaths.IsWindows && File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("open", $"-R \"{filePath}\""));
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir)) OpenWithSystemDefault(dir);
            }
        }
        catch
        {
        }
    }
}
