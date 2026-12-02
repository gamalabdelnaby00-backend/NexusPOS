using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IStockCountRepository
{
    /// <summary>Next value of a named counter. Atomic, so two users never get the same number.</summary>
    Task<int> NextSequenceAsync(string sequenceName);

    Task<StockCountContext?> GetContextAsync(int userId);
    Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync();

    /// <summary>The open (draft) count of a branch, if any.</summary>
    Task<(int Id, string Number)?> FindOpenCountAsync(int branchId);

    /// <summary>Tracked count with its items.</summary>
    Task<StockAdjustment?> GetByIdAsync(int id);
    Task AddAsync(StockAdjustment count);
    Task SaveChangesAsync();

    /// <summary>Every active product with its current balance (the balance is 0 when it has no balance row).</summary>
    Task<IReadOnlyList<StockSnapshotSource>> GetSnapshotSourcesAsync();
    Task<IReadOnlyDictionary<int, StockCountProductInfo>> GetProductInfoAsync(IReadOnlyCollection<int> productIds);
    Task<(string BranchName, string CountedByName, string? ApprovedByName)> GetNamesAsync(StockAdjustment count);

    Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter filter);
}
