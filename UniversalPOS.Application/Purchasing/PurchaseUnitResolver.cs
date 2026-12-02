using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Purchasing;

/// <summary>
/// Works out which units a product can be bought in and what one unit costs. The product's cost price is per BASE unit;
/// the price of a bigger unit is that cost times the unit's conversion factor, so the price is never typed in by hand.
/// </summary>
public static class PurchaseUnitResolver
{
    public static (string Ar, string En) BaseUnitNames(UnitOfMeasure unit) => unit switch
    {
        UnitOfMeasure.Kilogram => ("كيلوجرام", "Kilogram"),
        UnitOfMeasure.Gram => ("جرام", "Gram"),
        UnitOfMeasure.Liter => ("لتر", "Liter"),
        UnitOfMeasure.Milliliter => ("مللي لتر", "Milliliter"),
        UnitOfMeasure.Meter => ("متر", "Meter"),
        _ => ("وحدة", "Unit")
    };

    public static IReadOnlyList<PurchaseUnitOption> Build(PurchaseProductData product)
    {
        var options = new List<PurchaseUnitOption>();
        var defined = product.Units.Where(u => u.IsActive).ToList();

        // A product with no unit rows is bought in its base unit. Once units are defined, only the ones flagged
        // "allow purchase" are offered (so a box-only product cannot be bought by the single unit).
        if (!defined.Any(u => u.IsBase))
        {
            var names = BaseUnitNames(product.BaseUnit);
            if (defined.Count == 0)
                options.Add(new PurchaseUnitOption(product.BaseUnit.ToString(), names.Ar, names.En, 1m, Money(product.BaseCost)));
        }

        foreach (var unit in defined.Where(u => u.AllowPurchase).OrderBy(u => u.ConversionToBase))
            options.Add(new PurchaseUnitOption(unit.Code, unit.NameAr, unit.NameEn, unit.ConversionToBase, Money(product.BaseCost * unit.ConversionToBase)));

        return options;
    }

    public static string DefaultUnitCode(IReadOnlyList<PurchaseUnitOption> options) =>
        options.OrderByDescending(o => o.Factor).First().Code;

    public static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
