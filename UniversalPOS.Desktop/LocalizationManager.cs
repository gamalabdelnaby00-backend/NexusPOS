using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Windows;

namespace UniversalPOS.Desktop;

/// <summary>Runtime localization for WPF UI resources. Use resource keys in bindings, never hard-coded UI text.</summary>
public sealed class LocalizationManager : INotifyPropertyChanged
{
    private readonly ResourceManager _resources = new("UniversalPOS.Desktop.Resources.Strings", typeof(LocalizationManager).Assembly);

    public static LocalizationManager Current { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar-EG");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");

    public string this[string key] => _resources.GetString(key, CultureInfo.CurrentUICulture) ?? $"!{key}!";

    /// <summary>
    /// The text of a resource key in the language the application is set to (not in the culture of whatever thread asks, so a
    /// background thread gets the same language as the screen). A missing key shows as !key! so it cannot go unnoticed.
    /// </summary>
    public string GetString(string key, bool arabic) =>
        _resources.GetString(key, arabic ? ArabicCulture : EnglishCulture) ?? $"!{key}!";
    public System.Windows.FlowDirection FlowDirection => CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
    public string LanguageCode => CultureInfo.CurrentUICulture.Name;

    public void SetLanguage(string languageCode)
    {
        var culture = languageCode switch
        {
            "ar" or "ar-EG" => CultureInfo.GetCultureInfo("ar-EG"),
            "en" or "en-US" => CultureInfo.GetCultureInfo("en-US"),
            _ => throw new ArgumentException("Supported UI languages are ar-EG and en-US.", nameof(languageCode))
        };

        // The UI culture picks the texts (Strings.resx / Strings.ar.resx); the formatting culture keeps the same language
        // but writes every number with English digits and separators (1,234.50).
        var formatting = UniversalPOS.Application.Common.NumberCulture.WithEnglishDigits(culture);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.CurrentCulture = formatting;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = formatting;
        OnPropertyChanged(string.Empty); // Refresh all resource-key indexer bindings.
        OnPropertyChanged(nameof(FlowDirection));
        OnPropertyChanged(nameof(LanguageCode));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
