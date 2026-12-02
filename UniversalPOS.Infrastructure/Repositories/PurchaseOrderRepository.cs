using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class PurchaseOrderRepository : IPurchaseOrderRepository
{
    private readonly AppDbContext _db;

    public PurchaseOrderRepository(AppDbContext db) => _db = db;

    public async Task<int> NextSequenceAsync(string sequenceName)
    {
        // The row is created once (the unique index on Name makes a concurrent insert harmless), then advanced by a single
        // UPDATE ... OUTPUT, which takes the row lock: two users can never read the same value. It runs inside the
        // caller's transaction, so a rolled-back order also gives its number back.
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"IF NOT EXISTS (SELECT 1 FROM DocumentSequences WITH (UPDLOCK, HOLDLOCK) WHERE Name = {sequenceName}) INSERT INTO DocumentSequences (Name, LastNumber) VALUES ({sequenceName}, 0)");

        var connection = _db.Database.GetDbConnection();
        bool opened = connection.State != ConnectionState.Open;
        if (opened) await _db.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "UPDATE DocumentSequences SET LastNumber = LastNumber + 1 OUTPUT INSERTED.LastNumber WHERE Name = @name";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@name";
            parameter.Value = sequenceName;
            command.Parameters.Add(parameter);
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }
        finally
        {
            if (opened) await _db.Database.CloseConnectionAsync();
        }
    }

    public Task<Purchase?> GetByIdAsync(int id) =>
        _db.Purchases.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id);

    public async Task AddAsync(Purchase purchase) => await _db.Purchases.AddAsync(purchase);

    public async Task SaveChangesAsync()
    {
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(ex);
        }
    }

    public async Task<PurchaseProductData?> FindProductAsync(string codeOrBarcode)
    {
        var product = await _db.Products.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Barcode == codeOrBarcode || p.Code == codeOrBarcode);
        return product is null ? null : await ToDataAsync(product);
    }

    public async Task<PurchaseProductData?> GetProductAsync(int productId)
    {
        var product = await _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
        return product is null ? null : await ToDataAsync(product);
    }

    private async Task<PurchaseProductData> ToDataAsync(Product product)
    {
        string category = await _db.Categories.AsNoTracking().Where(c => c.Id == product.CategoryId).Select(c => c.Name).FirstOrDefaultAsync() ?? "";
        string? supplier = product.PreferredSupplierId is int sid
            ? await _db.Suppliers.AsNoTracking().Where(s => s.Id == sid).Select(s => s.Name).FirstOrDefaultAsync()
            : null;
        var units = await _db.ProductUnits.AsNoTracking().Where(u => u.ProductId == product.Id).ToListAsync();

        return new PurchaseProductData(product.Id, product.Code, product.Name, product.Barcode, category, product.Manufacturer,
            supplier, product.UnitOfMeasure, product.CostPrice, product.IsActive, units);
    }

    public async Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term, int take)
    {
        var query = _db.Suppliers.AsNoTracking().Where(s => s.IsActive);
        if (!string.IsNullOrWhiteSpace(term))
        {
            string t = term.Trim();
            query = query.Where(s => s.Name.Contains(t) || (s.Code != null && s.Code.Contains(t)));
        }

        return await query.OrderBy(s => s.Name).Take(take).Select(s => new SupplierOption(s.Id, s.Name, s.Code)).ToListAsync();
    }

    public Task<bool> SupplierIsActiveAsync(int supplierId) =>
        _db.Suppliers.AsNoTracking().AnyAsync(s => s.Id == supplierId && s.IsActive);

    public async Task<PurchaseUserContext?> GetUserContextAsync(int userId)
    {
        var user = await _db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.DisplayName, u.EmployeeId }).FirstOrDefaultAsync();
        if (user is null) return null;

        int? branchId = null;
        string? branchName = null;
        if (user.EmployeeId is int employeeId)
        {
            var branch = await (from e in _db.Employees.AsNoTracking()
                                join b in _db.Branches.AsNoTracking() on e.BranchId equals b.Id
                                where e.Id == employeeId
                                select new { b.Id, b.Name }).FirstOrDefaultAsync();
            branchId = branch?.Id; branchName = branch?.Name;
        }

        if (branchId is null)
        {
            // Accounts that are not linked to an employee (such as the built-in administrator) use the first active branch.
            var fallback = await _db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Id)
                .Select(b => new { b.Id, b.Name }).FirstOrDefaultAsync();
            branchId = fallback?.Id; branchName = fallback?.Name;
        }

        return branchId is int id ? new PurchaseUserContext(userId, user.DisplayName, id, branchName ?? "") : null;
    }

    public async Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter filter)
    {
        var query = from p in _db.Purchases.AsNoTracking()
                    join s in _db.Suppliers.AsNoTracking() on p.SupplierId equals s.Id
                    select new { p, SupplierName = s.Name };

        if (filter.SupplierId is int supplierId) query = query.Where(x => x.p.SupplierId == supplierId);
        if (filter.BranchId is int branchId) query = query.Where(x => x.p.BranchId == branchId);
        if (filter.Status is PurchaseStatus status) query = query.Where(x => x.p.Status == status);
        if (filter.CreatedByUserId is int createdBy) query = query.Where(x => x.p.CreatedByUserId == createdBy);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            string t = filter.Search.Trim();
            query = query.Where(x => (x.p.OrderNumber != null && x.p.OrderNumber.Contains(t)) ||
                                     (x.p.SupplierInvoiceNumber != null && x.p.SupplierInvoiceNumber.Contains(t)) ||
                                     x.SupplierName.Contains(t));
        }

        var rows = await query.OrderByDescending(x => x.p.PurchaseDateUtc).Take(2000).Select(x => new
        {
            x.p.Id, x.p.OrderNumber, x.p.SupplierInvoiceNumber, x.SupplierName, x.p.BranchId, x.p.CreatedByUserId,
            x.p.PurchaseDateUtc, x.p.CreatedAtUtc, x.p.Status, x.p.ApprovedAtUtc, x.p.ApprovedByUserId,
            Total = _db.PurchaseItems.Where(i => EF.Property<int>(i, "PurchaseId") == x.p.Id)
                .Select(i => (decimal?)Math.Round(i.UnitCost * i.Quantity, 2)).Sum() ?? 0m
        }).ToListAsync();

        var branches = await _db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name);
        var userIds = rows.SelectMany(r => new[] { r.CreatedByUserId, r.ApprovedByUserId }).Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName);

        return rows.Select(r => new PurchaseOrderRow(
            r.Id,
            r.OrderNumber ?? (string.IsNullOrWhiteSpace(r.SupplierInvoiceNumber) ? $"PO-{r.Id:D4}" : r.SupplierInvoiceNumber!),
            r.SupplierName,
            r.BranchId is int b && branches.TryGetValue(b, out var bn) ? bn : "",
            r.CreatedByUserId is int c && users.TryGetValue(c, out var cn) ? cn : "",
            r.CreatedAtUtc ?? r.PurchaseDateUtc, r.Total, r.Status, r.ApprovedAtUtc,
            r.ApprovedByUserId is int a && users.TryGetValue(a, out var an) ? an : null)).ToList();
    }

    public async Task<PurchaseOrderNames> GetNamesAsync(Purchase purchase)
    {
        var supplier = await _db.Suppliers.AsNoTracking().Where(s => s.Id == purchase.SupplierId)
            .Select(s => new { s.Name, s.Phone, s.TaxNumber }).FirstOrDefaultAsync();
        string branch = purchase.BranchId is int bid
            ? await _db.Branches.AsNoTracking().Where(b => b.Id == bid).Select(b => b.Name).FirstOrDefaultAsync() ?? ""
            : "";

        async Task<string?> NameOf(int? userId) => userId is int id
            ? await _db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.DisplayName).FirstOrDefaultAsync()
            : null;

        return new PurchaseOrderNames(supplier?.Name ?? "", supplier?.Phone, supplier?.TaxNumber, branch,
            await NameOf(purchase.CreatedByUserId) ?? "", await NameOf(purchase.ApprovedByUserId),
            await NameOf(purchase.RejectedByUserId), await NameOf(purchase.ReceivedByUserId));
    }

    public async Task<IReadOnlyDictionary<int, PurchaseProductSnapshot>> GetProductSnapshotsAsync(IReadOnlyCollection<int> productIds)
    {
        var rows = await (from p in _db.Products.AsNoTracking()
                          where productIds.Contains(p.Id)
                          select new
                          {
                              p.Id, p.Code, p.Name, p.MinStock,
                              Stock = _db.StockBalances.Where(b => b.ProductId == p.Id).Select(b => (decimal?)b.Quantity).FirstOrDefault() ?? 0m
                          }).ToListAsync();
        return rows.ToDictionary(r => r.Id, r => new PurchaseProductSnapshot(r.Id, r.Code, r.Name, r.MinStock, r.Stock));
    }

    public async Task<IReadOnlyDictionary<int, decimal>> GetSoldQuantitiesAsync(IReadOnlyCollection<int> productIds, DateTime fromLocal)
    {
        // Completed sales only. Sales are not branch-scoped in the current schema, so the figure is company-wide.
        var rows = await (from s in _db.Sales.AsNoTracking()
                          where s.Status == SaleReturnStatus.Completed && s.SaleDate >= fromLocal
                          from i in s.Items
                          where productIds.Contains(i.ProductId)
                          group i by i.ProductId into g
                          select new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToListAsync();
        return rows.ToDictionary(r => r.ProductId, r => r.Quantity);
    }
}
