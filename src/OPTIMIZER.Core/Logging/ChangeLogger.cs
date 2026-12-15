using System.Text;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.Logging;

/// <summary>
/// Writes a clear, human-readable audit log of every system tweak, config backup,
/// INI key modification, telemetry reading, and restore action to <c>changes.log</c>.
/// </summary>
public sealed class ChangeLogger
{
    private readonly object _lock = new();
    public string LogFilePath { get; }

    public ChangeLogger(string? logDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(logDirectory)
            ? GetDefaultDataDirectory()
            : logDirectory;
        Directory.CreateDirectory(dir);
        LogFilePath = Path.Combine(dir, "changes.log");
    }

    public static string GetDefaultDataDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "OPTIMIZER");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public void LogHeader(string title)
    {
        WriteLine($"==================== {title} ====================");
    }

    public void LogAction(string category, string message)
    {
        WriteLine($"[{category}] {message}");
    }

    public void LogConfigChanges(string gameName, IReadOnlyList<ConfigChangeRecord> changes)
    {
        if (changes.Count == 0)
        {
            WriteLine($"[CONFIG] {gameName}: No config key changes required (already matched target profile).");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [CONFIG] Applied {changes.Count} setting(s) for '{gameName}':");
        foreach (var c in changes)
        {
            var fileName = Path.GetFileName(c.FilePath);
            var oldText = c.OldValue ?? "<not set>";
            sb.AppendLine($"    {fileName} | [{c.Section}] {c.Key}: {oldText} -> {c.NewValue}");
        }

        lock (_lock)
        {
            File.AppendAllText(LogFilePath, sb.ToString(), Encoding.UTF8);
        }
    }

    public void LogTelemetry(TelemetrySummary summary, AutoAdjustRecommendation recommendation)
    {
        WriteLine(
            $"[TELEMETRY] {summary.GameName} ({summary.TelemetrySource}): " +
            $"Avg={summary.AverageFps:F1} FPS, 1% Low={summary.OnePercentLowFps:F1} FPS, " +
            $"Frames={summary.TotalFrames}, Duration={summary.Duration:mm\\:ss} | {recommendation.Reason}");
    }

    public string ReadRecent(int maxLines = 250)
    {
        lock (_lock)
        {
            if (!File.Exists(LogFilePath))
                return "No changes logged yet. Click 'Optimize & Launch' on a game to begin.";

            var lines = File.ReadAllLines(LogFilePath);
            if (lines.Length <= maxLines)
                return string.Join(Environment.NewLine, lines);

            return string.Join(Environment.NewLine, lines.Skip(lines.Length - maxLines));
        }
    }

    private void WriteLine(string text)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}";
        lock (_lock)
        {
            File.AppendAllText(LogFilePath, line, Encoding.UTF8);
        }
    }
}
