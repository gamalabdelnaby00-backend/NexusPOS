using UniversalPOS.Application.Batches;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IBatchRepository
{
    /// <summary>The product, tracked, so a change to it is saved by <see cref="SaveChangesAsync"/>.</summary>
    Task<Product?> GetProductAsync(int productId);

    Task<ProductBatch?> FindBatchAsync(int productId, string batchNumber);
    Task<ProductBatch?> FindBatchByIdAsync(int batchId);
    Task AddBatchAsync(ProductBatch batch);

    /// <summary>The stock of a batch in one branch, whichever branch the user works in; null when there is none.</summary>
    Task<BatchStock?> GetBatchStockAsync(int branchId, int batchId);
    Task AddStockAsync(BatchStock stock);

    /// <summary>The product's stock balance in every branch (not only the current one).</summary>
    Task<IReadOnlyList<BranchQuantity>> GetBalancesAllBranchesAsync(int productId);

    /// <summary>What all the product's batches hold in every branch together.</summary>
    Task<decimal> GetBatchedQuantityAllBranchesAsync(int productId);

    /// <summary>Active products matching the term, with their stock split, for the current branch.</summary>
    Task<IReadOnlyList<BatchProductRow>> ListProductsAsync(string? term);

    /// <summary>The product's batches that hold stock in the current branch, earliest expiry first, no expiry last.</summary>
    Task<IReadOnlyList<BatchRow>> ListBatchesAsync(int productId);

    /// <summary>Which of these products are stocked by batch.</summary>
    Task<IReadOnlySet<int>> GetTrackedProductIdsAsync(IReadOnlyCollection<int> productIds);

    /// <summary>The product's batches that hold stock in the current branch, tracked, earliest expiry first and no expiry last.</summary>
    Task<IReadOnlyList<BatchStockEntry>> GetStocksAsync(int productId);

    /// <summary>The current branch's stock of one batch (tracked); null when the branch holds none.</summary>
    Task<BatchStock?> GetStockAsync(int batchId);

    /// <summary>What all branches together hold of one batch.</summary>
    Task<decimal> GetBatchQuantityAllBranchesAsync(int batchId);

    Task AddSaleItemBatchAsync(SaleItemBatch row);

    /// <summary>The batches a sale line was taken from, tracked, in the order they were taken.</summary>
    Task<IReadOnlyList<SaleItemBatch>> GetSaleItemBatchesAsync(int saleItemId);

    Task SaveChangesAsync();
}
