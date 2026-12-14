using OPTIMIZER.Core.Journal;
using OPTIMIZER.Core.System;
using OPTIMIZER.Watchdog;
using Serilog;
using Serilog.Events;

// ── CLI dispatch ──────────────────────────────────────────────────────────────
// Run from an elevated command prompt:
//   OPTIMIZER.Watchdog.exe --install        sc create + description
//   OPTIMIZER.Watchdog.exe --uninstall      sc stop + sc delete
//   OPTIMIZER.Watchdog.exe --boot-recovery  run once: revert journal + update check
//   OPTIMIZER.Watchdog.exe                  run as Windows Service (normal mode)

if (args.Length > 0)
{
    switch (args[0].ToLowerInvariant())
    {
        case "--install":
            InstallService();
            return;
        case "--uninstall":
            UninstallService();
            return;
        case "--boot-recovery":
            RunBootRecovery();
            return;
    }
}

// ── Logging ───────────────────────────────────────────────────────────────────

var logDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "OPTIMIZER");
Directory.CreateDirectory(logDir);
var logPath = Path.Combine(logDir, "watchdog.log");

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .WriteTo.File(
        logPath,
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 7,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

// ── Host ──────────────────────────────────────────────────────────────────────

try
{
    Log.Information("OPTIMIZER Watchdog starting (PID {Pid})", Environment.ProcessId);

    var host = Host.CreateDefaultBuilder(args)
        .UseWindowsService(options =>
        {
            options.ServiceName = "OPTIMIZERWatchdog";
        })
        .UseSerilog()
        .ConfigureServices(services =>
        {
            services.AddHostedService<WatchdogWorker>();
        })
        .Build();

    await host.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "OPTIMIZER Watchdog host terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

// ── Boot recovery ─────────────────────────────────────────────────────────────

/// <summary>
/// Runs the boot-recovery sequence:
///   1. Configures Serilog → %ProgramData%\OPTIMIZER\watchdog.log (same sink as the service)
///   2. Delegates to BootRecoveryHandler.Run() which handles crash recovery + update detection
///   3. Exits when done (no long-running host required)
/// </summary>
static void RunBootRecovery()
{
    var logDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "OPTIMIZER");
    Directory.CreateDirectory(logDir);

    Log.Logger = new LoggerConfiguration()
        .MinimumLevel.Information()
        .WriteTo.File(
            Path.Combine(logDir, "watchdog.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 7,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
        .CreateLogger();

    try
    {
        Log.Information("OPTIMIZER.Watchdog --boot-recovery started (PID {Pid})", Environment.ProcessId);
        BootRecoveryHandler.Run(Log.Logger);
    }
    finally
    {
        Log.CloseAndFlush();
    }
}

// ── sc.exe helpers ────────────────────────────────────────────────────────────

/// <summary>
/// Installs the watchdog as a Windows Service using sc.exe.
///
/// Equivalent manual commands (run elevated):
///   sc create OPTIMIZERWatchdog binPath= "C:\path\to\OPTIMIZER.Watchdog.exe" start= auto
///   sc description OPTIMIZERWatchdog "Monitors OPTIMIZER and reverts optimizations if it crashes"
///   sc start OPTIMIZERWatchdog
/// </summary>
static void InstallService()
{
    var exePath = Environment.ProcessPath
        ?? throw new InvalidOperationException("Cannot determine process executable path");

    Console.WriteLine("Installing OPTIMIZERWatchdog service...");
    Console.WriteLine($"  Executable: {exePath}");

    RunSc($"create OPTIMIZERWatchdog binPath= \"{exePath}\" start= auto DisplayName= \"OPTIMIZER Watchdog\"");
    RunSc("description OPTIMIZERWatchdog \"Monitors OPTIMIZER and reverts optimizations if it crashes\"");

    Console.WriteLine();
    Console.WriteLine("Service installed successfully.");
    Console.WriteLine("Start it now:  sc start OPTIMIZERWatchdog");
    Console.WriteLine("Check status:  sc query OPTIMIZERWatchdog");
}

/// <summary>
/// Removes the watchdog Windows Service.
///
/// Equivalent manual commands (run elevated):
///   sc stop OPTIMIZERWatchdog
///   sc delete OPTIMIZERWatchdog
/// </summary>
static void UninstallService()
{
    Console.WriteLine("Uninstalling OPTIMIZERWatchdog service...");

    RunSc("stop OPTIMIZERWatchdog");
    RunSc("delete OPTIMIZERWatchdog");

    Console.WriteLine();
    Console.WriteLine("Service removed.");
}

static void RunSc(string arguments)
{
    Console.WriteLine($"  sc {arguments}");
    var result = ProcessRunner.Run(NativeInterop.SystemExePath("sc.exe"), arguments, 30_000);
    if (!result.Exited && !result.TimedOut) { Console.WriteLine("  (failed to start sc.exe)"); return; }

    var stdout = result.StdOut.Trim();
    var stderr = result.StdErr.Trim();
    if (!string.IsNullOrEmpty(stdout)) Console.WriteLine($"  {stdout}");
    if (!string.IsNullOrEmpty(stderr)) Console.WriteLine($"  ERROR: {stderr}");
}
