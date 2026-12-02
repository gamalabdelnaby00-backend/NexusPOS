namespace UniversalPOS.Domain.Entities;

public class PurchaseItem
{
    public int Id { get; private set; }
    public int ProductId { get; private set; }

    /// <summary>Price of ONE purchase unit, frozen when the order was created (never follows later product price changes).</summary>
    public decimal UnitCost { get; private set; }

    /// <summary>Quantity in the chosen purchase unit (boxes, strips, ...).</summary>
    public decimal Quantity { get; private set; }

    // ---- snapshots, so an old order prints exactly as it was even if the product is renamed or its units change
    public string? ProductCode { get; private set; }
    public string? ProductName { get; private set; }
    public string? UnitCode { get; private set; }
    public string? UnitNameAr { get; private set; }
    public string? UnitNameEn { get; private set; }

    /// <summary>How many base (stock) units one purchase unit contains; 1 for the base unit and for legacy rows.</summary>
    public decimal ConversionFactor { get; private set; } = 1m;

    public decimal LineTotal => decimal.Round(UnitCost * Quantity, 2, MidpointRounding.AwayFromZero);

    /// <summary>Quantity in the product's base stock unit; this is what stock receives.</summary>
    public decimal BaseQuantity => Quantity * ConversionFactor;

    private PurchaseItem() { }

    /// <summary>Original constructor (base unit, no snapshots) used by the old purchase screen.</summary>
    public PurchaseItem(int productId, decimal unitCost, decimal quantity)
    {
        if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (unitCost < 0) throw new ArgumentOutOfRangeException(nameof(unitCost));
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        ProductId = productId;
        UnitCost = unitCost;
        Quantity = quantity;
    }

    public PurchaseItem(int productId, string productCode, string productName, string unitCode, string unitNameAr,
        string unitNameEn, decimal conversionFactor, decimal unitCost, decimal quantity)
        : this(productId, unitCost, quantity)
    {
        if (string.IsNullOrWhiteSpace(unitCode)) throw new ArgumentException("Unit code is required.", nameof(unitCode));
        if (conversionFactor <= 0) throw new ArgumentOutOfRangeException(nameof(conversionFactor));
        ProductCode = productCode;
        ProductName = productName;
        UnitCode = unitCode.Trim();
        UnitNameAr = unitNameAr;
        UnitNameEn = unitNameEn;
        ConversionFactor = conversionFactor;
    }

    public void ChangeQuantity(decimal quantity)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        Quantity = quantity;
    }
}
