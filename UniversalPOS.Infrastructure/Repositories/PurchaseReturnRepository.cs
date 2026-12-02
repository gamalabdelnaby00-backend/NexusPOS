using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class PurchaseReturnRepository : IPurchaseReturnRepository
{
    private readonly AppDbContext _db;

    public PurchaseReturnRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(PurchaseReturn purchaseReturn) => await _db.PurchaseReturns.AddAsync(purchaseReturn);

    public Task<PurchaseReturn?> GetByIdAsync(int id) =>
        _db.PurchaseReturns.Include(r => r.Items).FirstOrDefaultAsync(r => r.Id == id);

    public async Task<IReadOnlyDictionary<int, decimal>> GetReturnedQuantitiesAsync(int purchaseId)
    {
        var rows = await (from r in _db.PurchaseReturns.AsNoTracking()
                          where r.PurchaseId == purchaseId && r.Status != PurchaseReturnStatus.Cancelled
                          from i in r.Items
                          select new { i.PurchaseItemId, i.Quantity }).ToListAsync();

        return rows.GroupBy(x => x.PurchaseItemId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
    }

    public async Task<IReadOnlyList<PurchaseReturnRow>> ListAsync(int? supplierId, PurchaseReturnStatus? status)
    {
        // The total is the sum of rounded lines, as on the entity, so it is worked out here and not in SQL.
        var returns = await _db.PurchaseReturns.AsNoTracking().Include(r => r.Items)
            .Where(r => (supplierId == null || r.SupplierId == supplierId) && (status == null || r.Status == status))
            .OrderByDescending(r => r.Id).Take(500).ToListAsync();

        var supplierIds = returns.Select(r => r.SupplierId).Distinct().ToList();
        var purchaseIds = returns.Select(r => r.PurchaseId).Distinct().ToList();
        var suppliers = await _db.Suppliers.AsNoTracking().Where(s => supplierIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name);
        var numbers = await _db.Purchases.AsNoTracking().Where(p => purchaseIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.OrderNumber);

        return returns.Select(r => new PurchaseReturnRow(r.Id, r.ReturnNumber, r.CreatedAtUtc, r.SupplierId,
            suppliers.GetValueOrDefault(r.SupplierId) ?? string.Empty, r.PurchaseId,
            numbers.GetValueOrDefault(r.PurchaseId) ?? $"PO-{r.PurchaseId:D4}", r.TotalAmount, r.Status, r.Reason)).ToList();
    }

    public async Task<IReadOnlyList<ReceivedPurchaseOption>> ListReceivedPurchasesAsync(int supplierId)
    {
        var purchases = await _db.Purchases.AsNoTracking().Include(p => p.Items)
            .Where(p => p.SupplierId == supplierId && p.Status == PurchaseStatus.Received)
            .OrderByDescending(p => p.ReceivedAtUtc).ThenByDescending(p => p.Id).Take(200).ToListAsync();

        return purchases.Select(p => new ReceivedPurchaseOption(p.Id, p.OrderNumber ?? $"PO-{p.Id:D4}",
            p.ReceivedAtUtc ?? p.PurchaseDateUtc, p.TotalAmount)).ToList();
    }

    public Task SaveChangesAsync() => _db.SaveChangesAsync();
}
