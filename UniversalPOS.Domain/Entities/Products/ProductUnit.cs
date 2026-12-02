namespace UniversalPOS.Domain.Entities;

/// <summary>
/// A unit a product can be bought or sold in (box, strip, unit...). ConversionToBase says how many base stock units it
/// contains, so a box of 3 strips of 10 tablets has strip = 10 and box = 30 (base unit = tablet = 1).
/// Products without rows here simply use their base unit (Product.UnitOfMeasure) with factor 1.
/// </summary>
public class ProductUnit
{
    public int Id { get; private set; }
    public int ProductId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string NameAr { get; private set; } = string.Empty;
    public string NameEn { get; private set; } = string.Empty;
    public decimal ConversionToBase { get; private set; } = 1m;
    public bool IsBase { get; private set; }
    public bool AllowPurchase { get; private set; } = true;
    public bool AllowSale { get; private set; } = true;
    public bool IsActive { get; private set; } = true;

    private ProductUnit() { }

    public ProductUnit(int productId, string code, string nameAr, string nameEn, decimal conversionToBase,
        bool isBase = false, bool allowPurchase = true, bool allowSale = true)
    {
        if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("Unit code is required.", nameof(code));
        if (string.IsNullOrWhiteSpace(nameAr) || string.IsNullOrWhiteSpace(nameEn))
            throw new ArgumentException("The unit needs an Arabic and an English name.");
        if (conversionToBase <= 0) throw new ArgumentOutOfRangeException(nameof(conversionToBase));
        if (isBase && conversionToBase != 1m) throw new ArgumentException("The base unit always has a factor of 1.");

        ProductId = productId;
        Code = code.Trim();
        NameAr = nameAr.Trim();
        NameEn = nameEn.Trim();
        ConversionToBase = conversionToBase;
        IsBase = isBase;
        AllowPurchase = allowPurchase;
        AllowSale = allowSale;
    }

    public void Deactivate() => IsActive = false;
    public void Activate() => IsActive = true;
}
