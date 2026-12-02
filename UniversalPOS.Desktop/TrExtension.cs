using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace UniversalPOS.Desktop;

/// <summary>
/// XAML markup extension for translated text: <c>Text="{loc:Tr Ui_Name}"</c>. The text comes from Strings.resx (English)
/// or Strings.ar.resx (Arabic) and changes at once when the language is switched, so XAML never holds fixed text.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = LocalizationManager.Current, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
