namespace UniversalPOS.Domain.Entities;

public class StockAdjustmentItem
{
    public int Id { get; private set; }
    public int StockAdjustmentId { get; private set; }
    public int ProductId { get; private set; }
    public decimal SystemQuantity { get; private set; }
    public decimal CountedQuantity { get; private set; }
    public decimal Difference => CountedQuantity - SystemQuantity;

    // ---- stock count columns. For a count, SystemQuantity is the balance frozen when the count started and
    // CountedQuantity is the counted amount converted to the base unit; both are always in the base unit.
    /// <summary>False until somebody enters a quantity; uncounted items never create a stock movement.</summary>
    public bool IsCounted { get; private set; }
    /// <summary>The quantity as typed, in <see cref="CountUnitCode"/> (for example 3 boxes).</summary>
    public decimal EnteredQuantity { get; private set; }
    public string? CountUnitCode { get; private set; }
    public decimal CountUnitFactor { get; private set; } = 1m;
    private StockAdjustmentItem() { }
    public StockAdjustmentItem(int productId, decimal systemQuantity, decimal countedQuantity)
    {
        if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (systemQuantity < 0) throw new ArgumentOutOfRangeException(nameof(systemQuantity));
        if (countedQuantity < 0) throw new ArgumentOutOfRangeException(nameof(countedQuantity));
        ProductId = productId; SystemQuantity = systemQuantity; CountedQuantity = countedQuantity;
    }

    /// <summary>An item of a new count: the balance is frozen and nothing has been counted yet.</summary>
    public static StockAdjustmentItem Snapshot(int productId, decimal systemQuantity) => new(productId, systemQuantity, systemQuantity);

    /// <summary>Records the counted quantity in the chosen unit and converts it to the base unit.</summary>
    public void RecordCount(decimal enteredQuantity, string unitCode, decimal conversionFactor)
    {
        if (enteredQuantity < 0) throw new ArgumentOutOfRangeException(nameof(enteredQuantity));
        if (string.IsNullOrWhiteSpace(unitCode)) throw new ArgumentException("Unit is required.", nameof(unitCode));
        if (conversionFactor <= 0) throw new ArgumentOutOfRangeException(nameof(conversionFactor));
        EnteredQuantity = enteredQuantity;
        CountUnitCode = unitCode.Trim();
        CountUnitFactor = conversionFactor;
        CountedQuantity = decimal.Round(enteredQuantity * conversionFactor, 3, MidpointRounding.AwayFromZero);
        IsCounted = true;
    }

    /// <summary>Takes the product out of the count again (no difference, no movement).</summary>
    public void ClearCount()
    {
        EnteredQuantity = 0m; CountUnitCode = null; CountUnitFactor = 1m;
        CountedQuantity = SystemQuantity; IsCounted = false;
    }
}
