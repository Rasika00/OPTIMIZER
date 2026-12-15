using System;
using System.IO;
using OPTIMIZER.Core.Logging;

namespace OPTIMIZER.App;

/// <summary>
/// Lightweight STAThread entry point for OPTIMIZER by HMR Priyanath.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                var path = Path.Combine(ChangeLogger.GetDefaultDataDirectory(), "crash.log");
                File.WriteAllText(path, $"[{DateTime.Now}] FATAL:\n{ex}");
            }
            catch { }
            return 1;
        }
    }
}
