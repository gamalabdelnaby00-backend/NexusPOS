using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Batches;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Tests;

/// <summary>In-memory batches for the services' tests: products come from a <see cref="FakeProductRepository"/>, balances are seeded.</summary>
public sealed class FakeBatchRepository : IBatchRepository
{
    private readonly FakeProductRepository _products;
    private int _nextBatchId = 1;

    public FakeBatchRepository(FakeProductRepository products) => _products = products;

    public List<ProductBatch> Batches { get; } = new();
    public List<BatchStock> Stocks { get; } = new();
    public List<SaleItemBatch> SaleItemBatches { get; } = new();
    /// <summary>The stock balance of each product in each branch.</summary>
    public List<(int ProductId, int BranchId, decimal Quantity)> Balances { get; } = new();
    public int SaveCount { get; private set; }

    public Task<Product?> GetProductAsync(int productId) => _products.GetByIdAsync(productId);

    public Task<ProductBatch?> FindBatchAsync(int productId, string batchNumber) =>
        Task.FromResult(Batches.FirstOrDefault(b => b.ProductId == productId && b.BatchNumber == batchNumber));

    public Task<ProductBatch?> FindBatchByIdAsync(int batchId) => Task.FromResult(Batches.FirstOrDefault(b => b.Id == batchId));

    public Task AddBatchAsync(ProductBatch batch)
    {
        // Simulate the database-generated id.
        typeof(ProductBatch).GetProperty(nameof(ProductBatch.Id))!.SetValue(batch, _nextBatchId++);
        Batches.Add(batch);
        return Task.CompletedTask;
    }

    public Task<BatchStock?> GetBatchStockAsync(int branchId, int batchId) =>
        Task.FromResult(Stocks.FirstOrDefault(s => s.BranchId == branchId && s.BatchId == batchId));

    public Task AddStockAsync(BatchStock stock)
    {
        if (Stocks.Any(s => s.BranchId == stock.BranchId && s.BatchId == stock.BatchId))
            throw new InvalidOperationException("Duplicate batch stock.");
        Stocks.Add(stock);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BranchQuantity>> GetBalancesAllBranchesAsync(int productId) =>
        Task.FromResult<IReadOnlyList<BranchQuantity>>(
            Balances.Where(b => b.ProductId == productId).Select(b => new BranchQuantity(b.BranchId, b.Quantity)).ToList());

    public Task<decimal> GetBatchedQuantityAllBranchesAsync(int productId) =>
        Task.FromResult(Stocks.Where(s => Batches.Any(b => b.Id == s.BatchId && b.ProductId == productId)).Sum(s => s.Quantity));

    public Task<IReadOnlyList<BatchProductRow>> ListProductsAsync(string? term) =>
        Task.FromResult<IReadOnlyList<BatchProductRow>>(new List<BatchProductRow>());

    public Task<IReadOnlyList<BatchRow>> ListBatchesAsync(int productId) =>
        Task.FromResult<IReadOnlyList<BatchRow>>(new List<BatchRow>());

    public async Task<IReadOnlySet<int>> GetTrackedProductIdsAsync(IReadOnlyCollection<int> productIds)
    {
        var tracked = new HashSet<int>();
        foreach (int id in productIds)
        {
            var product = await _products.GetByIdAsync(id);
            if (product is { TracksBatches: true })
                tracked.Add(id);
        }
        return tracked;
    }

    public Task<IReadOnlyList<BatchStockEntry>> GetStocksAsync(int productId) =>
        Task.FromResult<IReadOnlyList<BatchStockEntry>>(Stocks
            .Where(s => s.Quantity > 0m)
            .Join(Batches.Where(b => b.ProductId == productId), s => s.BatchId, b => b.Id, (s, b) => new BatchStockEntry(s, b))
            .OrderBy(e => e.Batch.ExpiryDate == null).ThenBy(e => e.Batch.ExpiryDate).ThenBy(e => e.Batch.Id)
            .ToList());

    public Task<BatchStock?> GetStockAsync(int batchId) =>
        Task.FromResult(Stocks.FirstOrDefault(s => s.BatchId == batchId));

    public Task<decimal> GetBatchQuantityAllBranchesAsync(int batchId) =>
        Task.FromResult(Stocks.Where(s => s.BatchId == batchId).Sum(s => s.Quantity));

    public Task AddSaleItemBatchAsync(SaleItemBatch row)
    {
        SaleItemBatches.Add(row);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SaleItemBatch>> GetSaleItemBatchesAsync(int saleItemId) =>
        Task.FromResult<IReadOnlyList<SaleItemBatch>>(SaleItemBatches.Where(r => r.SaleItemId == saleItemId).ToList());

    public Task SaveChangesAsync()
    {
        SaveCount++;
        return Task.CompletedTask;
    }
}
