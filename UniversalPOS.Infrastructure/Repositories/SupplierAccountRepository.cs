using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class SupplierAccountRepository : ISupplierAccountRepository
{
    private readonly AppDbContext _db;

    public SupplierAccountRepository(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<Supplier>> ListSuppliersAsync(string? term)
    {
        var query = _db.Suppliers.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(term))
        {
            string t = term.Trim();
            query = query.Where(s => s.Name.Contains(t) || (s.Code != null && s.Code.Contains(t)) || (s.Phone != null && s.Phone.Contains(t)));
        }

        return await query.OrderBy(s => s.Name).ToListAsync();
    }

    public Task<Supplier?> GetSupplierAsync(int supplierId) =>
        _db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId);

    public async Task<IReadOnlyList<Purchase>> GetReceivedPurchasesAsync(int? supplierId) =>
        await _db.Purchases.AsNoTracking().Include(p => p.Items)
            .Where(p => p.Status == PurchaseStatus.Received && (supplierId == null || p.SupplierId == supplierId))
            .ToListAsync();

    public async Task<IReadOnlyList<PurchaseReturn>> GetApprovedReturnsAsync(int? supplierId) =>
        await _db.PurchaseReturns.AsNoTracking().Include(r => r.Items)
            .Where(r => r.Status == PurchaseReturnStatus.Approved && (supplierId == null || r.SupplierId == supplierId))
            .ToListAsync();

    public async Task<IReadOnlyList<SupplierPayment>> GetPaymentsAsync(int? supplierId) =>
        await _db.SupplierPayments.AsNoTracking()
            .Where(p => supplierId == null || p.SupplierId == supplierId)
            .ToListAsync();

    public Task<bool> OperationExistsAsync(Guid operationId) =>
        _db.SupplierPayments.AnyAsync(p => p.OperationId == operationId);

    public async Task AddPaymentAsync(SupplierPayment payment) => await _db.SupplierPayments.AddAsync(payment);

    public Task SaveChangesAsync() => _db.SaveChangesAsync();
}
