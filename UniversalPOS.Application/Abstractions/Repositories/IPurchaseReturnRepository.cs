using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IPurchaseReturnRepository
{
    Task AddAsync(PurchaseReturn purchaseReturn);

    /// <summary>The return with its lines, tracked.</summary>
    Task<PurchaseReturn?> GetByIdAsync(int id);

    /// <summary>
    /// How much of each line of the order is already in pending or approved returns, in base units (line id -> quantity);
    /// cancelled returns do not count.
    /// </summary>
    Task<IReadOnlyDictionary<int, decimal>> GetReturnedQuantitiesAsync(int purchaseId);

    Task<IReadOnlyList<PurchaseReturnRow>> ListAsync(int? supplierId, PurchaseReturnStatus? status);

    /// <summary>Received orders of a supplier, newest first.</summary>
    Task<IReadOnlyList<ReceivedPurchaseOption>> ListReceivedPurchasesAsync(int supplierId);

    Task SaveChangesAsync();
}
