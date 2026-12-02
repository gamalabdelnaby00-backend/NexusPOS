using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Batches;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class BatchRepository : IBatchRepository
{
    private readonly AppDbContext _db;

    public BatchRepository(AppDbContext db) => _db = db;

    public Task<Product?> GetProductAsync(int productId) =>
        _db.Products.FirstOrDefaultAsync(p => p.Id == productId);

    public Task<ProductBatch?> FindBatchAsync(int productId, string batchNumber) =>
        _db.ProductBatches.FirstOrDefaultAsync(b => b.ProductId == productId && b.BatchNumber == batchNumber);

    public Task<ProductBatch?> FindBatchByIdAsync(int batchId) =>
        _db.ProductBatches.FirstOrDefaultAsync(b => b.Id == batchId);

    public async Task AddBatchAsync(ProductBatch batch) => await _db.ProductBatches.AddAsync(batch);

    public Task<BatchStock?> GetBatchStockAsync(int branchId, int batchId) =>
        _db.BatchStocks.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.BranchId == branchId && s.BatchId == batchId);

    public async Task AddStockAsync(BatchStock stock) => await _db.BatchStocks.AddAsync(stock);

    public async Task<IReadOnlyList<BranchQuantity>> GetBalancesAllBranchesAsync(int productId) =>
        await _db.StockBalances.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.ProductId == productId)
            .Select(b => new BranchQuantity(b.BranchId, b.Quantity))
            .ToListAsync();

    public async Task<decimal> GetBatchedQuantityAllBranchesAsync(int productId) =>
        await (from s in _db.BatchStocks.IgnoreQueryFilters().AsNoTracking()
               join b in _db.ProductBatches.AsNoTracking() on s.BatchId equals b.Id
               where b.ProductId == productId
               select (decimal?)s.Quantity).SumAsync() ?? 0m;

    public async Task<IReadOnlyList<BatchProductRow>> ListProductsAsync(string? term)
    {
        var query = _db.Products.AsNoTracking().Where(p => p.IsActive);

        if (!string.IsNullOrWhiteSpace(term))
        {
            string t = term.Trim();
            query = query.Where(p => p.Name.Contains(t) || p.Code.Contains(t) || p.Barcode.Contains(t));
        }

        // StockBalances and BatchStocks are scoped to the current branch by the context.
        return await query.OrderBy(p => p.Name).Take(500)
            .Select(p => new BatchProductRow(
                p.Id, p.Code, p.Name, p.TracksBatches,
                _db.StockBalances.Where(b => b.ProductId == p.Id).Select(b => (decimal?)b.Quantity).FirstOrDefault() ?? 0m,
                (from s in _db.BatchStocks
                 join b in _db.ProductBatches on s.BatchId equals b.Id
                 where b.ProductId == p.Id
                 select (decimal?)s.Quantity).Sum() ?? 0m,
                p.CostPrice))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<BatchRow>> ListBatchesAsync(int productId) =>
        await (from s in _db.BatchStocks.AsNoTracking()
               join b in _db.ProductBatches.AsNoTracking() on s.BatchId equals b.Id
               join p in _db.Products.AsNoTracking() on b.ProductId equals p.Id
               where b.ProductId == productId && s.Quantity > 0m
               orderby b.ExpiryDate == null, b.ExpiryDate, b.Id
               select new BatchRow(b.Id, b.ProductId, p.Name, b.BatchNumber, b.ProductionDate, b.ExpiryDate, b.UnitCost, s.Quantity, b.IsOpening))
            .ToListAsync();

    public async Task<IReadOnlySet<int>> GetTrackedProductIdsAsync(IReadOnlyCollection<int> productIds)
    {
        var ids = productIds.ToList();
        var found = await _db.Products.AsNoTracking().Where(p => ids.Contains(p.Id) && p.TracksBatches).Select(p => p.Id).ToListAsync();
        return found.ToHashSet();
    }

    public async Task<IReadOnlyList<BatchStockEntry>> GetStocksAsync(int productId)
    {
        // Tracked on purpose: the caller changes the quantities. The branch filter of the context keeps it to this branch.
        var rows = await (from s in _db.BatchStocks
                          join b in _db.ProductBatches on s.BatchId equals b.Id
                          where b.ProductId == productId && s.Quantity > 0m
                          orderby b.ExpiryDate == null, b.ExpiryDate, b.Id
                          select new { Stock = s, Batch = b }).ToListAsync();

        return rows.Select(r => new BatchStockEntry(r.Stock, r.Batch)).ToList();
    }

    public Task<BatchStock?> GetStockAsync(int batchId) =>
        _db.BatchStocks.FirstOrDefaultAsync(s => s.BatchId == batchId);

    public async Task<decimal> GetBatchQuantityAllBranchesAsync(int batchId) =>
        await _db.BatchStocks.IgnoreQueryFilters().AsNoTracking().Where(s => s.BatchId == batchId).SumAsync(s => (decimal?)s.Quantity) ?? 0m;

    public async Task AddSaleItemBatchAsync(SaleItemBatch row) => await _db.SaleItemBatches.AddAsync(row);

    public async Task<IReadOnlyList<SaleItemBatch>> GetSaleItemBatchesAsync(int saleItemId) =>
        await _db.SaleItemBatches.Where(r => r.SaleItemId == saleItemId).OrderBy(r => r.Id).ToListAsync();

    public Task SaveChangesAsync() => _db.SaveChangesAsync();
}
