using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Batches;

/// <summary>
/// The stock side of batches, used by the sale and return services (it checks no permission itself). A product stocked by batch
/// sells from the batch that expires first (FEFO); a batch that has expired is never sold; and a return goes back into the batches
/// the goods came from. Stock that has no batch (it was there before batches were switched on, or came in some other way) is sold
/// after the batches, because its expiry date is not known.
/// </summary>
public sealed class BatchInventoryService
{
    private readonly IBatchRepository _batches;
    private readonly IStockRepository _stock;
    private readonly TimeProvider _time;

    public BatchInventoryService(IBatchRepository batches, IStockRepository stock, TimeProvider? time = null)
    {
        _batches = batches;
        _stock = stock;
        _time = time ?? TimeProvider.System;
    }

    private DateTime Today => _time.GetLocalNow().Date;

    public async Task<bool> IsTrackedAsync(int productId) =>
        (await _batches.GetTrackedProductIdsAsync(new[] { productId })).Contains(productId);

    public Task<IReadOnlySet<int>> TrackedAmongAsync(IReadOnlyCollection<int> productIds) =>
        _batches.GetTrackedProductIdsAsync(productIds);

    /// <summary>
    /// Refuses a sale of <paramref name="quantity"/> when the stock that can be sold (batches that have not expired, plus stock with
    /// no batch) is not enough. Products that are not stocked by batch pass: the stock balance check covers them.
    /// </summary>
    public async Task EnsureSellableAsync(int productId, decimal quantity)
    {
        if (!await IsTrackedAsync(productId))
            return;

        var entries = await _batches.GetStocksAsync(productId);
        decimal onHand = (await _stock.GetBalanceAsync(productId))?.Quantity ?? 0m;
        decimal inBatches = entries.Sum(e => e.Stock.Quantity);
        decimal valid = entries.Where(e => !e.Batch.IsExpiredOn(Today)).Sum(e => e.Stock.Quantity);
        decimal sellable = valid + Math.Max(0m, onHand - inBatches);

        if (quantity > onHand)
            throw ServiceErrors.Create(ServiceErrors.InsufficientStock,
                $"Insufficient stock for product {productId}. Available: {onHand}, Required: {quantity}.");

        if (quantity > sellable)
            throw ServiceErrors.Create(ServiceErrors.StockExpired,
                $"The stock of product {productId} that has not expired is {sellable}; {quantity} was required.");
    }

    /// <summary>
    /// Takes a sale line's quantity out of the batches, earliest expiry first, and remembers which batches it came from.
    /// Call <see cref="EnsureSellableAsync"/> first; this does not look at the balance.
    /// </summary>
    public async Task<IReadOnlyList<StockPart>> AllocateForSaleAsync(SaleItem item)
    {
        var parts = new List<StockPart>();
        decimal remaining = item.Quantity;

        foreach (var entry in await _batches.GetStocksAsync(item.ProductId))
        {
            if (remaining <= 0m) break;
            if (entry.Batch.IsExpiredOn(Today)) continue;   // expired stock is never sold

            decimal take = Math.Min(remaining, entry.Stock.Quantity);
            if (take <= 0m) continue;

            entry.Stock.Decrease(take);
            await _batches.AddSaleItemBatchAsync(new SaleItemBatch(item.Id, entry.Batch.Id, take, entry.Batch.UnitCost));
            parts.Add(new StockPart(entry.Batch.Id, take));
            remaining -= take;
        }

        if (remaining > 0m)
        {
            // the rest comes from stock that has no batch (the balance holds it; the caller checked)
            await _batches.AddSaleItemBatchAsync(new SaleItemBatch(item.Id, null, remaining, item.UnitCost ?? 0m));
            parts.Add(new StockPart(null, remaining));
        }

        return parts;
    }

    /// <summary>
    /// Puts a returned quantity back into the batches the sale line was taken from, in the order they were taken, and returns where
    /// it went. What cannot be traced to a batch (the line was sold before batches were switched on) goes back as stock with no batch.
    /// </summary>
    public async Task<IReadOnlyList<StockPart>> RestoreForReturnAsync(int saleItemId, decimal quantity)
    {
        var parts = new List<StockPart>();
        decimal remaining = quantity;

        foreach (var row in await _batches.GetSaleItemBatchesAsync(saleItemId))
        {
            if (remaining <= 0m) break;

            decimal take = Math.Min(remaining, row.ReturnableQuantity);
            if (take <= 0m) continue;

            row.MarkReturned(take);

            if (row.BatchId is int batchId)
            {
                var stock = await _batches.GetStockAsync(batchId);
                if (stock is null)
                {
                    stock = new BatchStock(batchId, 0m);
                    await _batches.AddStockAsync(stock);
                }

                stock.Increase(take);   // an expired batch takes its goods back too: the batch keeps its own data
            }

            parts.Add(new StockPart(row.BatchId, take));
            remaining -= take;
        }

        if (remaining > 0m)
            parts.Add(new StockPart(null, remaining));

        return parts;
    }
}
