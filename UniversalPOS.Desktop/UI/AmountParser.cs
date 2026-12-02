using System.Globalization;
using UniversalPOS.Application.Suppliers;

namespace UniversalPOS.Desktop.UI;

/// <summary>Reads an amount typed by a person: Arabic digits and separators are accepted, nothing is guessed.</summary>
public static class AmountParser
{
    /// <summary>Empty text is not an amount. More decimals than allowed is not accepted (2 for money, 3 for quantities).</summary>
    public static bool TryParse(string? text, out decimal amount, int decimals = 2)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string normalized = SupplierValidator.NormalizeDigits(text).Trim()
            .Replace('\u066B', '.')      // Arabic decimal separator
            .Replace('\u066C', ',')      // Arabic thousands separator
            .Replace('\u060C', ',');     // Arabic comma

        if (!decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out amount))
            return false;

        return decimal.Round(amount, decimals) == amount;
    }
}
