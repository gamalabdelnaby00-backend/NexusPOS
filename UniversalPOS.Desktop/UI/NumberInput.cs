using System.Globalization;

namespace UniversalPOS.Desktop.UI;

/// <summary>Reads a number the user typed: digits 0-9 or Arabic-Indic digits, with a dot, a comma or the Arabic decimal mark.</summary>
public static class NumberInput
{
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var chars = text.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + (chars[i] - '\u0660'));
            else if (chars[i] is '\u066B' or ',' or '\u060C') chars[i] = '.';
        }

        return decimal.TryParse(new string(chars), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }
}
