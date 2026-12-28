using System;
using System.Linq;
using System.Windows;

namespace OPTIMIZER.App.Themes;

public static class ThemeManager
{
    public const string HydraHud = "HydraHud";
    public const string ModernDark = "ModernDark";

    public static string CurrentTheme { get; private set; } = HydraHud;

    public static void ApplyTheme(string? themeName)
    {
        string normalized = string.Equals(themeName, ModernDark, StringComparison.OrdinalIgnoreCase)
            ? ModernDark
            : HydraHud;

        string sourceUri = normalized == ModernDark
            ? "pack://application:,,,/OPTIMIZER;component/Themes/ModernDarkTheme.xaml"
            : "pack://application:,,,/OPTIMIZER;component/Themes/HydraHudTheme.xaml";

        var app = Application.Current;
        if (app == null)
        {
            CurrentTheme = normalized;
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(d =>
            d.Source != null &&
            (d.Source.OriginalString.Contains("HydraHudTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("ModernDarkTheme.xaml", StringComparison.OrdinalIgnoreCase)));

        var newDict = new ResourceDictionary { Source = new Uri(sourceUri, UriKind.Absolute) };

        if (existing != null)
        {
            int idx = merged.IndexOf(existing);
            merged[idx] = newDict;
        }
        else
        {
            merged.Add(newDict);
        }

        CurrentTheme = normalized;

        foreach (Window win in app.Windows)
        {
            win.InvalidateMeasure();
            win.UpdateLayout();
        }
    }
}
