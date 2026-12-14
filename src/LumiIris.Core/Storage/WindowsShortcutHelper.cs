using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using LumiIris.Core.Models;

namespace LumiIris.Core.Storage;

public sealed record ShortcutInstallResult(
    bool Attempted,
    bool DesktopCreated,
    bool StartMenuCreated,
    bool CopiedToLocalPrograms,
    string TargetExePath,
    string Message
);

/// <summary>
/// Creates Windows Explorer Desktop &amp; Start Menu (.lnk) shortcuts using native Shell COM
/// without spawning external PowerShell/WScript child processes.
/// </summary>
public static class WindowsShortcutHelper
{
    public const string ShortcutFileName = "璃瞳 · LumiIris.lnk";
    public const string AppDescription = "璃瞳 · LumiIris Studio — BJD 眼珠高精度物理排版与展示色卡工作台";

    public static string DesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutFileName);

    public static string StartMenuShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutFileName);

    public static string InstalledProgramsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LumiIrisStudio");

    public static string InstalledProgramExePath =>
        Path.Combine(InstalledProgramsDir, "LumiIrisStudio.exe");

    public static bool IsSingleFileExecutable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
        if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        var dir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir)) return false;
        return !File.Exists(Path.Combine(dir, "LumiIrisStudio.dll"));
    }

    public static bool IsDevHostExecutable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return true;
        var file = Path.GetFileNameWithoutExtension(exePath);
        if (string.IsNullOrWhiteSpace(file)) return true;
        return file.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
               file.Equals("testhost", StringComparison.OrdinalIgnoreCase) ||
               file.Equals("diag_ui", StringComparison.OrdinalIgnoreCase) ||
               file.StartsWith("ReSharperTestRunner", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRunningFromDesktop(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var dir = Path.GetDirectoryName(exePath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(dir)) return false;

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return dir.Equals(desktop, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrEmpty(commonDesktop) && dir.Equals(commonDesktop, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsTransientLocation(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var full = Path.GetFullPath(exePath);
        var tempDir = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        var updatesDir = Path.GetFullPath(DesktopStoragePaths.UpdateDownloadsDir).TrimEnd(Path.DirectorySeparatorChar);

        if (full.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(updatesDir, StringComparison.OrdinalIgnoreCase))
            return true;

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (full.StartsWith(downloads, StringComparison.OrdinalIgnoreCase))
            return true;

        return full.Contains(@"\WeChat", StringComparison.OrdinalIgnoreCase) ||
               full.Contains(@"\xwechat", StringComparison.OrdinalIgnoreCase) ||
               full.Contains(@"\Tencent\", StringComparison.OrdinalIgnoreCase) ||
               full.Contains(@"\INetCache\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRunningFromInstalledDir(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var target = Path.GetFullPath(InstalledProgramExePath);
        return Path.GetFullPath(exePath).Equals(target, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryCreateShortcut(
        string shortcutPath,
        string targetExePath,
        string? workingDir = null,
        string? iconPath = null,
        int iconIndex = 0,
        string? description = null)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (string.IsNullOrWhiteSpace(shortcutPath) || string.IsNullOrWhiteSpace(targetExePath)) return false;

        try
        {
            var dir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var shellLink = (IShellLinkW)new ShellLinkCoClass();
            shellLink.SetPath(targetExePath);
            var work = string.IsNullOrWhiteSpace(workingDir) ? Path.GetDirectoryName(targetExePath) : workingDir;
            if (!string.IsNullOrEmpty(work))
                shellLink.SetWorkingDirectory(work);
            shellLink.SetIconLocation(string.IsNullOrWhiteSpace(iconPath) ? targetExePath : iconPath, iconIndex);
            if (!string.IsNullOrWhiteSpace(description))
                shellLink.SetDescription(description);

            var persistFile = (IPersistFile)shellLink;
            persistFile.Save(shortcutPath, true);
            Marshal.FinalReleaseComObject(shellLink);
            return File.Exists(shortcutPath);
        }
        catch
        {
            return false;
        }
    }

    public static ShortcutInstallResult EnsureFirstRunShortcuts(
        PreferencesStore prefs,
        string? processPath,
        bool skipForDiagnostic = false)
    {
        if (!DesktopStoragePaths.IsWindows ||
            skipForDiagnostic ||
            prefs.Current.DesktopShortcutInitialized ||
            IsDevHostExecutable(processPath) ||
            string.IsNullOrWhiteSpace(processPath) ||
            !File.Exists(processPath))
        {
            return new ShortcutInstallResult(false, false, false, false, processPath ?? "", "");
        }

        // Only auto-copy single-file builds launched out of Downloads / WeChat / QQ / Temp / Updates so shortcuts never go stale.
        var copyToLocal = IsSingleFileExecutable(processPath) &&
                          !IsRunningFromInstalledDir(processPath) &&
                          IsTransientLocation(processPath);

        var res = CreateShortcutsInternal(processPath, installSingleFileToLocalPrograms: copyToLocal, forceDesktopShortcut: false);
        prefs.MarkDesktopShortcutInitialized();
        return res;
    }

    public static ShortcutInstallResult CreateShortcutsNow(
        string? processPath,
        bool installSingleFileToLocalPrograms)
    {
        if (!DesktopStoragePaths.IsWindows || string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
            return new ShortcutInstallResult(false, false, false, false, processPath ?? "", "仅 Windows 桌面运行环境支持创建快捷方式");

        return CreateShortcutsInternal(processPath, installSingleFileToLocalPrograms, forceDesktopShortcut: true);
    }

    private static ShortcutInstallResult CreateShortcutsInternal(
        string processPath,
        bool installSingleFileToLocalPrograms,
        bool forceDesktopShortcut)
    {
        var targetExe = processPath;
        var copied = false;

        if (installSingleFileToLocalPrograms && IsSingleFileExecutable(processPath))
        {
            try
            {
                if (!IsRunningFromInstalledDir(processPath))
                {
                    Directory.CreateDirectory(InstalledProgramsDir);
                    File.Copy(processPath, InstalledProgramExePath, overwrite: true);
                }
                if (File.Exists(InstalledProgramExePath))
                {
                    targetExe = InstalledProgramExePath;
                    copied = true;
                }
            }
            catch
            {
                targetExe = processPath;
                copied = false;
            }
        }

        var skipDupDesktop = !forceDesktopShortcut && IsRunningFromDesktop(targetExe);
        var desktopOk = !skipDupDesktop && TryCreateShortcut(
            DesktopShortcutPath,
            targetExe,
            Path.GetDirectoryName(targetExe),
            targetExe,
            0,
            AppDescription);

        var startMenuOk = TryCreateShortcut(
            StartMenuShortcutPath,
            targetExe,
            Path.GetDirectoryName(targetExe),
            targetExe,
            0,
            AppDescription);

        var msg = (copied, desktopOk, startMenuOk) switch
        {
            (true, true, _) => $"已固定程序到 {InstalledProgramExePath} 并创建桌面快捷方式",
            (false, true, _) => $"已创建桌面快捷方式 ({DesktopShortcutPath})",
            (false, false, true) when skipDupDesktop => "程序已位于桌面，已为您补充开始菜单快捷方式",
            (_, _, true) => "已创建开始菜单快捷方式",
            _ => "未能在当前系统创建快捷方式（可能受目录权限限制）"
        };

        return new ShortcutInstallResult(true, desktopOk, startMenuOk, copied, targetExe, msg);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([In, MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([In, MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [In, MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([In, MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([Out, MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
