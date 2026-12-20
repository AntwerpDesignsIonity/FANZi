using Avalonia;
using System;
using System.IO;
using System.Linq;

namespace Fanzi.Installer;

sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Support silent CLI installs (/VERYSILENT, /SILENT, --silent, /S) for Microsoft Store Win32 EXE & enterprise scripts
        bool silent = args.Any(a =>
            a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/S", StringComparison.OrdinalIgnoreCase));

        if (silent && OperatingSystem.IsWindows())
        {
            string dirArg = args.FirstOrDefault(a => a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase))?[5..]?.Trim('"') ?? "";
            string targetDir = !string.IsNullOrWhiteSpace(dirArg)
                ? dirArg
                : ExistingInstall.Find()?.Path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FANZI");

            if (!InstallerWindow.TryExtractEmbeddedFanzi(targetDir))
                return 2;
            InstallerWindow.RegisterWindowsApp(targetDir, desktopShortcut: false, startMenu: true, startup: false);
            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
