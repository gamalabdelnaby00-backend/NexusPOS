using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface ISupplierAccountRepository
{
    Task<IReadOnlyList<Supplier>> ListSuppliersAsync(string? term);
    Task<Supplier?> GetSupplierAsync(int supplierId);

    /// <summary>Received orders with their lines (not tracked); of one supplier, or of all when null.</summary>
    Task<IReadOnlyList<Purchase>> GetReceivedPurchasesAsync(int? supplierId);

    /// <summary>Approved returns with their lines (not tracked); of one supplier, or of all when null.</summary>
    Task<IReadOnlyList<PurchaseReturn>> GetApprovedReturnsAsync(int? supplierId);

    Task<IReadOnlyList<SupplierPayment>> GetPaymentsAsync(int? supplierId);

    Task<bool> OperationExistsAsync(Guid operationId);
    Task AddPaymentAsync(SupplierPayment payment);
    Task SaveChangesAsync();
}
