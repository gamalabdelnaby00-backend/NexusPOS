namespace UniversalPOS.Domain.Entities;

/// <summary>How much of a batch one branch holds. The batches of a product add up to the product's stock balance in the branch.</summary>
public sealed class BatchStock
{
    private BatchStock() { } // EF Core

    public BatchStock(int batchId, decimal openingQuantity = 0m)
    {
        if (batchId <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchId));
        if (openingQuantity < 0m)
            throw new ArgumentOutOfRangeException(nameof(openingQuantity), "Opening quantity cannot be negative.");
        if (decimal.Round(openingQuantity, 3) != openingQuantity)
            throw new ArgumentOutOfRangeException(nameof(openingQuantity), "Quantity cannot have more than 3 decimal places.");

        BatchId = batchId;
        Quantity = openingQuantity;
    }

    public BatchStock(int branchId, int batchId, decimal openingQuantity) : this(batchId, openingQuantity) => AssignBranch(branchId);

    public int BranchId { get; private set; }
    public int BatchId { get; private set; }
    public decimal Quantity { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    /// <summary>Gives the stock its branch (done when it is saved, from the branch the user works in). It never changes after.</summary>
    public void AssignBranch(int branchId)
    {
        if (branchId <= 0)
            throw new ArgumentOutOfRangeException(nameof(branchId));
        if (BranchId != 0 && BranchId != branchId)
            throw new InvalidOperationException("A batch stock belongs to one branch and cannot move to another.");

        BranchId = branchId;
    }

    public void Increase(decimal quantity)
    {
        Validate(quantity);
        Quantity += quantity;
    }

    public void Decrease(decimal quantity)
    {
        Validate(quantity);
        if (quantity > Quantity)
            throw new InvalidOperationException("Insufficient batch stock.");
        Quantity -= quantity;
    }

    private static void Validate(decimal quantity)
    {
        if (quantity <= 0m)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be greater than zero.");
        if (decimal.Round(quantity, 3) != quantity)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity cannot have more than 3 decimal places.");
    }
}
