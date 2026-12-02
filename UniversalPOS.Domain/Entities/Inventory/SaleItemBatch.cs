namespace UniversalPOS.Domain.Entities;

/// <summary>
/// The batch a sold quantity was taken from. A sale line of a batch-stocked product has one row per batch it drew on, so a return
/// can put the goods back into the same batches. <see cref="BatchId"/> is null for the part that came from stock with no batch.
/// </summary>
public sealed class SaleItemBatch
{
    private SaleItemBatch() { } // EF Core

    public SaleItemBatch(int saleItemId, int? batchId, decimal quantity, decimal unitCost)
    {
        if (saleItemId < 0)
            throw new ArgumentOutOfRangeException(nameof(saleItemId));
        if (batchId is <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchId));
        if (quantity <= 0m)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be greater than zero.");
        if (unitCost < 0m)
            throw new ArgumentOutOfRangeException(nameof(unitCost));

        SaleItemId = saleItemId;
        BatchId = batchId;
        Quantity = quantity;
        UnitCost = unitCost;
    }

    public int Id { get; private set; }
    public int SaleItemId { get; private set; }
    public int? BatchId { get; private set; }
    public decimal Quantity { get; private set; }
    /// <summary>The batch's cost when it was sold (frozen, so profit does not change when the batch's cost does).</summary>
    public decimal UnitCost { get; private set; }
    public decimal ReturnedQuantity { get; private set; }

    public decimal ReturnableQuantity => Quantity - ReturnedQuantity;

    public void MarkReturned(decimal quantity)
    {
        if (quantity <= 0m || quantity > ReturnableQuantity)
            throw new ArgumentOutOfRangeException(nameof(quantity), "The returned quantity exceeds what was sold from this batch.");

        ReturnedQuantity += quantity;
    }
}
