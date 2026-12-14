using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LumiIris.Core.Models;
using LumiIris.Desktop.WebHost;

namespace LumiIris.Desktop;

internal static class Program
{
    public static void LogStartup(string message, Exception? ex = null)
    {
        try
        {
            var file = Path.Combine(DesktopStoragePaths.CacheDir, "desktop_startup.log");
            var dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var text = $"[{DateTimeOffset.Now:O}] {message}\n";
            if (ex != null) text += $"{ex}\n";
            File.AppendAllText(file, text);
        }
        catch
        {
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        LogStartup($"Starting LumiIris Studio (.NET {Environment.Version}, OS={Environment.OSVersion})");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogStartup("Unhandled domain exception", e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        var isDiagnostic = args.Any(a => string.Equals(a, "--diagnostic", StringComparison.OrdinalIgnoreCase));
        string? captureDir = null;
        string? startupProjectFile = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--capture-themes", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                captureDir = args[i + 1];
                isDiagnostic = true;
                i++;
                continue;
            }
            if (!args[i].StartsWith("--", StringComparison.Ordinal) &&
                (args[i].EndsWith(".lumi", StringComparison.OrdinalIgnoreCase) ||
                 args[i].EndsWith(".lumiiris", StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(args[i]))
            {
                startupProjectFile = Path.GetFullPath(args[i]);
            }
        }
        Application.Run(new MainForm(isDiagnostic, captureDir, startupProjectFile));
    }
}
