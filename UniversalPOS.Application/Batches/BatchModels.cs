namespace UniversalPOS.Application.Batches;

/// <summary>A product on the batches screen: whether it is stocked by batch, and how its stock splits (current branch).</summary>
public sealed record BatchProductRow(int ProductId, string Code, string Name, bool TracksBatches, decimal StockQuantity, decimal BatchedQuantity,
    decimal CostPrice = 0m);

/// <summary>One batch of a product with the quantity the current branch holds.</summary>
public sealed record BatchRow(int BatchId, int ProductId, string ProductName, string BatchNumber, DateTime? ProductionDate,
    DateTime? ExpiryDate, decimal UnitCost, decimal Quantity, bool IsOpening);

public sealed record BranchQuantity(int BranchId, decimal Quantity);

/// <summary>A batch together with what the current branch holds of it (tracked, so the quantity can be changed).</summary>
public sealed record BatchStockEntry(UniversalPOS.Domain.Entities.BatchStock Stock, UniversalPOS.Domain.Entities.ProductBatch Batch);

/// <summary>Part of a stock movement: how much, and from or into which batch (null = stock that has no batch).</summary>
public sealed record StockPart(int? BatchId, decimal Quantity);

public enum BatchStatus { NoExpiry, Valid, Expired }

public static class BatchExpiry
{
    /// <summary>Expired from the day after the expiry date; the expiry date itself is still sellable.</summary>
    public static BatchStatus StatusOf(DateTime? expiryDate, DateTime today) =>
        expiryDate is null ? BatchStatus.NoExpiry
        : expiryDate.Value.Date < today.Date ? BatchStatus.Expired
        : BatchStatus.Valid;
}
