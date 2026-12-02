using System;
using System.Windows;

namespace UniversalPOS.Desktop;

/// <summary>
/// Single place that answers "which language / reading direction is the application in right now?".
/// It reads the saved preference (the same value the thread culture is set from), so every window agrees.
/// </summary>
public static class AppLanguage
{
    public static bool IsArabic =>
        AppearanceManager.Current.Language.Equals("ar", StringComparison.OrdinalIgnoreCase);

    public static FlowDirection Direction => IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public static string T(string arabic, string english) => IsArabic ? arabic : english;

    /// <summary>The text of a resource key (Strings.resx for English, Strings.ar.resx for Arabic) in the current language.</summary>
    public static string R(string key) => LocalizationManager.Current.GetString(key, IsArabic);
}
