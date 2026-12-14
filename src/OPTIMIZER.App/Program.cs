using System;
using System.IO;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.System;
using OPTIMIZER.Core.SystemTweaks;

namespace OPTIMIZER.App;

/// <summary>
/// Explicit STAThread entry point for OPTIMIZER by HMR Priyanath.
/// Captures early startup/XAML exceptions cleanly into crash.log.
/// </summary>
public static class Program
{
    internal static LaunchOptions LaunchOptions { get; private set; } = LaunchOptions.None;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            LaunchOptions = LaunchOptions.Parse(args);
            if (LaunchOptions.IsHeadless)
                return RunHeadless();

            WriteDiag("OPTIMIZER Program.Main starting...");

            var app = new App();
            app.InitializeComponent();
            app.Run();

            WriteDiag("OPTIMIZER exited normally.");
            return 0;
        }
        catch (Exception ex)
        {
            WriteDiag($"UNHANDLED STARTUP ERROR: {ex}");
            WriteCrash("PROGRAM_MAIN", ex);
            return 1;
        }
    }

    private static int RunHeadless()
    {
        try
        {
            var code = HeadlessRestore.RunOnThisMachine(LaunchOptions);
            return code;
        }
        catch (Exception ex)
        {
            WriteCrash("HEADLESS", ex);
            return HeadlessExitCode.Error;
        }
    }

    private static void WriteDiag(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        Console.Error.WriteLine(line);
        try
        {
            if (SettingsManager.IsLogsFolderReady())
                File.AppendAllText(Path.Combine(SettingsManager.GetLogsPath(), "optimizer-diag.log"), line + Environment.NewLine);
        }
        catch { }
    }

    private static void WriteCrash(string type, Exception ex)
    {
        try
        {
            if (!SettingsManager.IsLogsFolderReady())
                return;
            File.WriteAllText(
                Path.Combine(SettingsManager.GetLogsPath(), "crash.log"),
                $"[{DateTime.Now}] {type} EXCEPTION:\n{ex}");
        }
        catch { }
    }
}
