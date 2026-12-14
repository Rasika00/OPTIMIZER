namespace OPTIMIZER.Core.Config;

/// <summary>
/// Application settings model for OPTIMIZER by HMR Priyanath.
/// Persisted to %AppData%\OPTIMIZER\settings.json via SettingsManager.
/// </summary>
public class AppSettings
{
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool EnableLogging { get; set; } = true;
    public string LogLevel { get; set; } = "Information";

    // Magpie FSR Upscaler sidecar settings
    public bool DefaultEnableMagpieUpscaling { get; set; } = false;
    public bool MagpieLaunchMinimized { get; set; } = true;
    public bool MagpieAutoCloseOnExit { get; set; } = true;

    // Convenience / Notification settings
    public bool ShowGameDetectedToast { get; set; } = true;
    public bool ShowSessionSummaryToast { get; set; } = true;
    public bool SuppressNotificationsDuringGaming { get; set; } = true;
    public string GlobalHotkeyBinding { get; set; } = "Ctrl+Shift+G";

    // Tracks dismissed one-time game tips
    public HashSet<string> DismissedTips { get; set; } = new();
}
