namespace UniversalPOS.Domain.Entities;

/// <summary>
/// One batch (lot) of a product: its own number, production and expiry dates and purchase cost. How much of it each branch holds
/// is <see cref="BatchStock"/>. A product with stock from before batches were switched on has one "opening" batch with no expiry.
/// </summary>
public sealed class ProductBatch
{
    public const string OpeningBatchNumber = "OPENING";
    public const int MaxBatchNumberLength = 50;

    private ProductBatch() { } // EF Core

    public ProductBatch(int productId, string batchNumber, DateTime? expiryDate, DateTime? productionDate, decimal unitCost, bool isOpening = false)
    {
        if (productId <= 0)
            throw new ArgumentOutOfRangeException(nameof(productId));

        string number = (batchNumber ?? string.Empty).Trim();
        if (number.Length == 0)
            throw new ArgumentException("Batch number is required.", nameof(batchNumber));
        if (number.Length > MaxBatchNumberLength)
            throw new ArgumentException($"Batch number cannot be longer than {MaxBatchNumberLength} characters.", nameof(batchNumber));
        if (unitCost < 0m)
            throw new ArgumentOutOfRangeException(nameof(unitCost), "Unit cost cannot be negative.");
        if (productionDate is not null && expiryDate is not null && productionDate.Value.Date > expiryDate.Value.Date)
            throw new ArgumentException("The production date cannot be after the expiry date.", nameof(productionDate));

        ProductId = productId;
        BatchNumber = number;
        ExpiryDate = expiryDate?.Date;
        ProductionDate = productionDate?.Date;
        UnitCost = unitCost;
        IsOpening = isOpening;
    }

    public int Id { get; private set; }
    public int ProductId { get; private set; }
    public string BatchNumber { get; private set; } = string.Empty;
    public DateTime? ProductionDate { get; private set; }
    /// <summary>The last day the batch may be sold; null when it has no expiry date (an opening batch).</summary>
    public DateTime? ExpiryDate { get; private set; }
    public decimal UnitCost { get; private set; }
    public bool IsOpening { get; private set; }
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;

    public void ChangeCost(decimal unitCost)
    {
        if (unitCost < 0m)
            throw new ArgumentOutOfRangeException(nameof(unitCost), "Unit cost cannot be negative.");
        UnitCost = unitCost;
    }

    /// <summary>Expired from the day after the expiry date: on the expiry date itself it can still be sold.</summary>
    public bool IsExpiredOn(DateTime day) => ExpiryDate is not null && ExpiryDate.Value.Date < day.Date;

    /// <summary>Days left until the expiry date (negative once expired); null without an expiry date.</summary>
    public int? DaysToExpiry(DateTime today) => ExpiryDate is null ? null : (int)(ExpiryDate.Value.Date - today.Date).TotalDays;
}
