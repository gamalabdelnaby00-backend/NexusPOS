using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class StockCountRepository : IStockCountRepository
{
    private readonly AppDbContext _db;

    public StockCountRepository(AppDbContext db) => _db = db;

    public async Task<int> NextSequenceAsync(string sequenceName)
    {
        // Same atomic counter as the purchase orders: the row is created once, then advanced by one UPDATE ... OUTPUT inside
        // the caller's transaction, so two users never read the same value and a rolled-back count gives its number back.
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

    public async Task<StockCountContext?> GetContextAsync(int userId)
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

        return branchId is int id ? new StockCountContext(userId, user.DisplayName, id, branchName ?? "") : null;
    }

    public async Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync() =>
        await _db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Name)
            .Select(b => new StockBranchOption(b.Id, b.Name)).ToListAsync();

    public async Task<(int Id, string Number)?> FindOpenCountAsync(int branchId)
    {
        var row = await _db.StockAdjustments.AsNoTracking()
            .Where(a => a.BranchId == branchId && a.Status == StockAdjustmentStatus.Draft && a.CountNumber != null)
            .Select(a => new { a.Id, a.CountNumber }).FirstOrDefaultAsync();
        if (row is null) return null;
        return (row.Id, row.CountNumber!);
    }

    public Task<StockAdjustment?> GetByIdAsync(int id) =>
        _db.StockAdjustments.Include(a => a.Items).FirstOrDefaultAsync(a => a.Id == id);

    public async Task AddAsync(StockAdjustment count) => await _db.StockAdjustments.AddAsync(count);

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

    public async Task<IReadOnlyList<StockSnapshotSource>> GetSnapshotSourcesAsync()
    {
        // Active products, plus inactive ones that still hold stock (they have to be counted too).
        var rows = await (from p in _db.Products.AsNoTracking()
                          select new
                          {
                              p.Id,
                              p.IsActive,
                              Quantity = _db.StockBalances.Where(b => b.ProductId == p.Id).Select(b => (decimal?)b.Quantity).FirstOrDefault() ?? 0m
                          }).ToListAsync();
        return rows.Where(r => r.IsActive || r.Quantity > 0m).Select(r => new StockSnapshotSource(r.Id, r.Quantity)).ToList();
    }

    public async Task<IReadOnlyDictionary<int, StockCountProductInfo>> GetProductInfoAsync(IReadOnlyCollection<int> productIds)
    {
        if (productIds.Count == 0) return new Dictionary<int, StockCountProductInfo>();

        var products = await _db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Code, p.Barcode, p.Name, p.CategoryId, p.UnitOfMeasure }).ToListAsync();
        var categories = await _db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
        var units = await _db.ProductUnits.AsNoTracking().Where(u => productIds.Contains(u.ProductId)).ToListAsync();
        var unitsByProduct = units.GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => (IReadOnlyList<ProductUnit>)g.ToList());

        return products.ToDictionary(
            p => p.Id,
            p => new StockCountProductInfo(p.Id, p.Code, p.Barcode, p.Name,
                categories.TryGetValue(p.CategoryId, out var categoryName) ? categoryName : "", p.CategoryId, p.UnitOfMeasure,
                unitsByProduct.TryGetValue(p.Id, out var productUnits) ? productUnits : Array.Empty<ProductUnit>()));
    }

    public async Task<(string BranchName, string CountedByName, string? ApprovedByName)> GetNamesAsync(StockAdjustment count)
    {
        string branch = count.BranchId is int bid
            ? await _db.Branches.AsNoTracking().Where(b => b.Id == bid).Select(b => b.Name).FirstOrDefaultAsync() ?? ""
            : "";

        async Task<string?> NameOf(int? userId) => userId is int id
            ? await _db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.DisplayName).FirstOrDefaultAsync()
            : null;

        return (branch, await NameOf(count.CreatedByUserId) ?? "", await NameOf(count.ApprovedByUserId));
    }

    public async Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter filter)
    {
        var query = _db.StockAdjustments.AsNoTracking().AsQueryable();
        if (filter.BranchId is int branchId) query = query.Where(a => a.BranchId == branchId);
        if (filter.Status is StockAdjustmentStatus status) query = query.Where(a => a.Status == status);

        // Older adjustments (no count number) have no "counted" flag, so all their items count.
        var rows = await query.OrderByDescending(a => a.StartedAtUtc ?? a.CreatedAtUtc).Take(1000).Select(a => new
        {
            a.Id, a.CountNumber, a.BranchId, a.CreatedByUserId, a.ApprovedByUserId, a.ApprovedAtUtc, a.Status,
            Started = a.StartedAtUtc ?? a.CreatedAtUtc,
            ItemsCount = a.Items.Count(i => i.IsCounted || a.CountNumber == null),
            Shortage = a.Items.Where(i => (i.IsCounted || a.CountNumber == null) && i.CountedQuantity < i.SystemQuantity)
                .Sum(i => (decimal?)(i.SystemQuantity - i.CountedQuantity)) ?? 0m,
            Surplus = a.Items.Where(i => (i.IsCounted || a.CountNumber == null) && i.CountedQuantity > i.SystemQuantity)
                .Sum(i => (decimal?)(i.CountedQuantity - i.SystemQuantity)) ?? 0m
        }).ToListAsync();

        var branches = await _db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name);
        var userIds = rows.SelectMany(r => new int?[] { r.CreatedByUserId, r.ApprovedByUserId }).Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName);

        return rows.Select(r => new StockCountRow(
            r.Id,
            r.CountNumber ?? $"ADJ-{r.Id:D4}",
            r.BranchId is int b && branches.TryGetValue(b, out var branchName) ? branchName : "",
            users.TryGetValue(r.CreatedByUserId, out var createdBy) ? createdBy : "",
            r.Started, r.ApprovedAtUtc,
            r.ApprovedByUserId is int a && users.TryGetValue(a, out var approvedBy) ? approvedBy : null,
            r.Status, r.ItemsCount, r.Shortage, r.Surplus)).ToList();
    }
}
