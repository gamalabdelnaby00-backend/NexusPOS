using System.Text;
using System.Text.RegularExpressions;

namespace UniversalPOS.Application.Suppliers;

public enum SupplierField { Name, Phone, TaxNumber, Address }

/// <summary>One validation failure. <see cref="Code"/> lets the screen show the message in the user's language.</summary>
public sealed record SupplierValidationError(SupplierField Field, string Code);

/// <summary>
/// Validation of the supplier form, shared by the screen and the tests. Lengths match the database columns
/// (name 200, phone 50, tax number 100, address 300); the formats are deliberately lenient so real-world numbers pass.
/// </summary>
public static class SupplierValidator
{
    public const string NameRequired = "NameRequired";
    public const string NameTooShort = "NameTooShort";
    public const string NameTooLong = "NameTooLong";
    public const string PhoneInvalid = "PhoneInvalid";
    public const string TaxInvalid = "TaxInvalid";
    public const string AddressTooLong = "AddressTooLong";

    private static readonly Regex PhoneChars = new(@"^\+?[0-9\s\-()]+$", RegexOptions.Compiled);
    private static readonly Regex TaxChars = new(@"^[A-Za-z0-9\-/]{4,30}$", RegexOptions.Compiled);

    /// <summary>Arabic-Indic and Persian digits become ASCII digits, so "٠١٢٣" and "0123" are the same number.</summary>
    public static string NormalizeDigits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            result.Append(c switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
                _ => c
            });
        }
        return result.ToString();
    }

    public static IReadOnlyList<SupplierValidationError> Validate(string? name, string? phone, string? taxNumber, string? address)
    {
        var errors = new List<SupplierValidationError>();

        string trimmedName = (name ?? string.Empty).Trim();
        if (trimmedName.Length == 0) errors.Add(new(SupplierField.Name, NameRequired));
        else if (trimmedName.Length < 2) errors.Add(new(SupplierField.Name, NameTooShort));
        else if (trimmedName.Length > 200) errors.Add(new(SupplierField.Name, NameTooLong));

        string trimmedPhone = NormalizeDigits(phone).Trim();
        if (trimmedPhone.Length > 0)
        {
            int digits = trimmedPhone.Count(char.IsDigit);
            if (!PhoneChars.IsMatch(trimmedPhone) || digits < 6 || digits > 15 || trimmedPhone.Length > 25)
                errors.Add(new(SupplierField.Phone, PhoneInvalid));
        }

        string trimmedTax = NormalizeDigits(taxNumber).Trim();
        if (trimmedTax.Length > 0 && !TaxChars.IsMatch(trimmedTax))
            errors.Add(new(SupplierField.TaxNumber, TaxInvalid));

        if ((address ?? string.Empty).Trim().Length > 300)
            errors.Add(new(SupplierField.Address, AddressTooLong));

        return errors;
    }
}
