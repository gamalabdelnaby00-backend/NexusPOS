using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Tests;

public sealed class FixedBranch : ICurrentBranch
{
    public int? BranchId { get; set; } = 1;
}

/// <summary>The purchase orders of the supplier tests, by id; numbers come from a counter.</summary>
public sealed class FakeOrderStore : IPurchaseOrderRepository
{
    private readonly Dictionary<int, Purchase> _orders = new();
    private int _sequence;

    public void Add(Purchase purchase) => _orders[purchase.Id] = purchase;

    public Task<Purchase?> GetByIdAsync(int id) => Task.FromResult(_orders.GetValueOrDefault(id));
    public Task<int> NextSequenceAsync(string sequenceName) => Task.FromResult(++_sequence);
    public Task SaveChangesAsync() => Task.CompletedTask;
    public Task<PurchaseOrderNames> GetNamesAsync(Purchase purchase) =>
        Task.FromResult(new PurchaseOrderNames("Supplier", null, null, "Branch", "Creator", null, null, null));

    public Task AddAsync(Purchase purchase) => throw new NotSupportedException();
    public Task<PurchaseProductData?> FindProductAsync(string codeOrBarcode) => throw new NotSupportedException();
    public Task<PurchaseProductData?> GetProductAsync(int productId) => throw new NotSupportedException();
    public Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term, int take) => throw new NotSupportedException();
    public Task<bool> SupplierIsActiveAsync(int supplierId) => throw new NotSupportedException();
    public Task<PurchaseUserContext?> GetUserContextAsync(int userId) => throw new NotSupportedException();
    public Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter filter) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<int, PurchaseProductSnapshot>> GetProductSnapshotsAsync(IReadOnlyCollection<int> productIds) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<int, decimal>> GetSoldQuantitiesAsync(IReadOnlyCollection<int> productIds, DateTime fromLocal) => throw new NotSupportedException();
}

public sealed class FakePurchaseReturnRepository : IPurchaseReturnRepository
{
    private int _nextId = 1;

    public List<PurchaseReturn> Returns { get; } = new();
    public FakeOrderStore Orders { get; }

    public FakePurchaseReturnRepository(FakeOrderStore orders) => Orders = orders;

    public Task AddAsync(PurchaseReturn purchaseReturn)
    {
        typeof(PurchaseReturn).GetProperty(nameof(PurchaseReturn.Id))!.SetValue(purchaseReturn, _nextId++);
        Returns.Add(purchaseReturn);
        return Task.CompletedTask;
    }

    public Task<PurchaseReturn?> GetByIdAsync(int id) => Task.FromResult(Returns.FirstOrDefault(r => r.Id == id));

    public Task<IReadOnlyDictionary<int, decimal>> GetReturnedQuantitiesAsync(int purchaseId) =>
        Task.FromResult<IReadOnlyDictionary<int, decimal>>(Returns
            .Where(r => r.PurchaseId == purchaseId && r.Status != PurchaseReturnStatus.Cancelled)
            .SelectMany(r => r.Items)
            .GroupBy(i => i.PurchaseItemId)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity)));

    public Task<IReadOnlyList<PurchaseReturnRow>> ListAsync(int? supplierId, PurchaseReturnStatus? status) =>
        Task.FromResult<IReadOnlyList<PurchaseReturnRow>>(Returns
            .Where(r => (supplierId == null || r.SupplierId == supplierId) && (status == null || r.Status == status))
            .Select(r => new PurchaseReturnRow(r.Id, r.ReturnNumber, r.CreatedAtUtc, r.SupplierId, "Supplier", r.PurchaseId, "PO", r.TotalAmount, r.Status, r.Reason))
            .ToList());

    public Task<IReadOnlyList<ReceivedPurchaseOption>> ListReceivedPurchasesAsync(int supplierId) =>
        Task.FromResult<IReadOnlyList<ReceivedPurchaseOption>>(new List<ReceivedPurchaseOption>());

    public Task SaveChangesAsync() => Task.CompletedTask;
}

/// <summary>Supplier accounts over the same orders and returns the other fakes hold.</summary>
public sealed class FakeSupplierAccountRepository : ISupplierAccountRepository
{
    private readonly FakePurchaseReturnRepository _returns;
    private readonly List<Purchase> _purchases;

    public FakeSupplierAccountRepository(FakePurchaseReturnRepository returns, List<Purchase> purchases)
    {
        _returns = returns;
        _purchases = purchases;
    }

    public List<Supplier> Suppliers { get; } = new();
    public List<SupplierPayment> Payments { get; } = new();
    public int SaveCount { get; private set; }

    public Task<IReadOnlyList<Supplier>> ListSuppliersAsync(string? term) => Task.FromResult<IReadOnlyList<Supplier>>(Suppliers.ToList());
    public Task<Supplier?> GetSupplierAsync(int supplierId) => Task.FromResult(Suppliers.FirstOrDefault(s => SupplierId(s) == supplierId));

    public Task<IReadOnlyList<Purchase>> GetReceivedPurchasesAsync(int? supplierId) =>
        Task.FromResult<IReadOnlyList<Purchase>>(_purchases.Where(p => p.Status == PurchaseStatus.Received && (supplierId == null || p.SupplierId == supplierId)).ToList());

    public Task<IReadOnlyList<PurchaseReturn>> GetApprovedReturnsAsync(int? supplierId) =>
        Task.FromResult<IReadOnlyList<PurchaseReturn>>(_returns.Returns.Where(r => r.Status == PurchaseReturnStatus.Approved && (supplierId == null || r.SupplierId == supplierId)).ToList());

    public Task<IReadOnlyList<SupplierPayment>> GetPaymentsAsync(int? supplierId) =>
        Task.FromResult<IReadOnlyList<SupplierPayment>>(Payments.Where(p => supplierId == null || p.SupplierId == supplierId).ToList());

    public Task<bool> OperationExistsAsync(Guid operationId) => Task.FromResult(Payments.Any(p => p.OperationId == operationId));

    public Task AddPaymentAsync(SupplierPayment payment)
    {
        Payments.Add(payment);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync()
    {
        SaveCount++;
        return Task.CompletedTask;
    }

    public Supplier AddSupplier(int id, string name)
    {
        var supplier = new Supplier(name);
        typeof(Supplier).GetProperty(nameof(Supplier.Id))!.SetValue(supplier, id);
        Suppliers.Add(supplier);
        return supplier;
    }

    private static int SupplierId(Supplier s) => s.Id;
}
