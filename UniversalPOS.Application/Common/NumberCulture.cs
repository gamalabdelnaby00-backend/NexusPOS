using System.Globalization;

namespace UniversalPOS.Application.Common;

/// <summary>
/// Arabic cultures format numbers with Arabic separators (and some systems with Arabic-Indic digits). The application shows
/// every number the English way: digits 0-9, "." for decimals and "," for thousands, whatever the interface language is.
/// </summary>
public static class NumberCulture
{
    private static readonly string[] AsciiDigits = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };

    /// <summary>A writable copy of the culture whose numbers use English digits and separators.</summary>
    public static CultureInfo WithEnglishDigits(CultureInfo source)
    {
        var culture = (CultureInfo)source.Clone();
        var numbers = culture.NumberFormat;
        numbers.NativeDigits = AsciiDigits;
        numbers.DigitSubstitution = DigitShapes.None;
        numbers.NumberDecimalSeparator = ".";
        numbers.NumberGroupSeparator = ",";
        numbers.CurrencyDecimalSeparator = ".";
        numbers.CurrencyGroupSeparator = ",";
        numbers.PercentDecimalSeparator = ".";
        numbers.PercentGroupSeparator = ",";
        numbers.NegativeSign = "-";
        numbers.PositiveSign = "+";
        return culture;
    }
}
