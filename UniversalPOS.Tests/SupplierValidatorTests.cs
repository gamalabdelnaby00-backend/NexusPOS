using System.Linq;
using UniversalPOS.Application.Suppliers;
using Xunit;

namespace UniversalPOS.Tests;

public class SupplierValidatorTests
{
    [Fact]
    public void A_valid_supplier_has_no_errors()
    {
        Assert.Empty(SupplierValidator.Validate("Al Nour Pharma", "+20 100 123 4567", "123-456-789", "Alexandria"));
    }

    [Fact]
    public void Only_the_name_is_required()
    {
        Assert.Empty(SupplierValidator.Validate("Al Nour", null, null, null));
        var errors = SupplierValidator.Validate("  ", null, null, null);
        Assert.Equal(SupplierValidator.NameRequired, Assert.Single(errors).Code);
    }

    [Fact]
    public void A_one_letter_name_is_too_short()
    {
        Assert.Equal(SupplierValidator.NameTooShort, Assert.Single(SupplierValidator.Validate("A", null, null, null)).Code);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("123")]
    [InlineData("0100 123 4567 ext 5")]
    public void Bad_phone_numbers_are_rejected(string phone)
    {
        var error = Assert.Single(SupplierValidator.Validate("Supplier", phone, null, null));
        Assert.Equal(SupplierField.Phone, error.Field);
    }

    [Fact]
    public void Arabic_digits_are_accepted_in_phone_and_tax_number()
    {
        Assert.Empty(SupplierValidator.Validate("Supplier", "\u0660\u0661\u0660\u0660\u0661\u0662\u0663\u0664\u0665\u0666\u0667", "\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669", null));
        Assert.Equal("0100123", SupplierValidator.NormalizeDigits("\u0660\u0661\u0660\u0660\u0661\u0662\u0663"));
    }

    [Fact]
    public void A_tax_number_with_spaces_or_symbols_is_rejected()
    {
        var error = Assert.Single(SupplierValidator.Validate("Supplier", null, "12 34 #", null));
        Assert.Equal(SupplierField.TaxNumber, error.Field);
    }

    [Fact]
    public void Several_problems_are_reported_together()
    {
        var errors = SupplierValidator.Validate("", "x", "!", new string('a', 301));
        Assert.Equal(4, errors.Select(e => e.Field).Distinct().Count());
    }
}
