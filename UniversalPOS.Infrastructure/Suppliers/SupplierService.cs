using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Catalog;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Suppliers;

/// <summary>
/// Creates, changes, deactivates and deletes suppliers. Each operation checks the permission itself and writes an audit entry.
/// A supplier that purchase orders or products refer to is never deleted (its history is kept); it can only be deactivated.
/// Every await uses ConfigureAwait(false) so a UI caller can never deadlock.
/// </summary>
public sealed class SupplierService
{
    private readonly AppDbContext _db;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;

    public SupplierService(AppDbContext db, CurrentUserSession session, PermissionChecker permissions)
    {
        _db = db;
        _session = session;
        _permissions = permissions;
    }

    private int RequireUser() => _session.UserId ?? throw new UnauthorizedAccessException("A user must be signed in.");

    private void Audit(int userId, string action, Supplier supplier) =>
        _db.AuditLogs.Add(new AuditLog(userId, action, nameof(Supplier), supplier.Id.ToString(), $"name={supplier.Name}; code={supplier.Code}", null));

    public async Task<Supplier> AddSupplierAsync(Supplier supplier, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Suppliers.Create);
        int userId = RequireUser();
        ArgumentNullException.ThrowIfNull(supplier);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _db.Suppliers.Add(supplier);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);   // gives the supplier its Id
            if (string.IsNullOrWhiteSpace(supplier.Code))
                supplier.SetCode($"SUP-{supplier.Id:00000}");
            Audit(userId, "Supplier.Create", supplier);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return supplier;
        }
        catch
        {
            if (_db.Entry(supplier).State != EntityState.Detached) _db.Entry(supplier).State = EntityState.Detached;
            throw;
        }
    }

    /// <summary>Saves a supplier the caller changed in place (the editor edits the tracked entity).</summary>
    public async Task SaveSupplierChangesAsync(int supplierId, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Suppliers.Edit);
        int userId = RequireUser();
        var supplier = _db.Suppliers.Local.FirstOrDefault(s => s.Id == supplierId)
            ?? throw new CatalogException("SupplierNotFound", "The supplier to save was not loaded for editing.");
        Audit(userId, "Supplier.Edit", supplier);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the details of a supplier by its Id (used by the API; the desktop editor uses SaveSupplierChangesAsync).</summary>
    public async Task<Supplier> UpdateSupplierAsync(int supplierId, string name, string? phone, string? taxNumber, string? address,
        CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Suppliers.Edit);
        int userId = RequireUser();
        var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("SupplierNotFound", "The supplier was not found.");

        supplier.UpdateDetails(name, phone, taxNumber, address);
        Audit(userId, "Supplier.Edit", supplier);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return supplier;
    }

    public async Task SetSupplierActiveAsync(int supplierId, bool active, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Suppliers.Deactivate);
        int userId = RequireUser();
        var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("SupplierNotFound", "The supplier was not found.");
        if (supplier.IsActive == active) return;

        if (active) supplier.Activate(); else supplier.Deactivate();
        Audit(userId, active ? "Supplier.Activate" : "Supplier.Deactivate", supplier);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>There is no separate "delete" permission, so deleting needs the strongest supplier permission (Deactivate).</summary>
    public async Task DeleteSupplierAsync(int supplierId, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Suppliers.Deactivate);
        int userId = RequireUser();
        var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("SupplierNotFound", "The supplier was not found.");

        bool inUse = await _db.Purchases.AsNoTracking().AnyAsync(p => p.SupplierId == supplierId, cancellationToken).ConfigureAwait(false)
                  || await _db.Products.AsNoTracking().AnyAsync(p => p.PreferredSupplierId == supplierId, cancellationToken).ConfigureAwait(false);
        if (inUse)
            throw new CatalogException("SupplierInUse", "Purchase orders or products refer to this supplier; it can only be deactivated.");

        Audit(userId, "Supplier.Delete", supplier);
        _db.Suppliers.Remove(supplier);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
