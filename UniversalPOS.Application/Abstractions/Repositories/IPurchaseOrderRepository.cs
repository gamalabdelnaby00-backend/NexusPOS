using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IPurchaseOrderRepository
{
    Task<int> NextSequenceAsync(string sequenceName);

    Task<Purchase?> GetByIdAsync(int id);
    Task AddAsync(Purchase purchase);
    Task SaveChangesAsync();

    Task<PurchaseProductData?> FindProductAsync(string codeOrBarcode);
    Task<PurchaseProductData?> GetProductAsync(int productId);
    Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term, int take);
    Task<bool> SupplierIsActiveAsync(int supplierId);
    Task<PurchaseUserContext?> GetUserContextAsync(int userId);

    Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter filter);
    Task<PurchaseOrderNames> GetNamesAsync(Purchase purchase);

    Task<IReadOnlyDictionary<int, PurchaseProductSnapshot>> GetProductSnapshotsAsync(IReadOnlyCollection<int> productIds);
    Task<IReadOnlyDictionary<int, decimal>> GetSoldQuantitiesAsync(IReadOnlyCollection<int> productIds, DateTime fromLocal);
}
