using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.SalesReturns;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class ReturnManagementRepository : IReturnManagementRepository
{
    private readonly AppDbContext _db;

    public ReturnManagementRepository(AppDbContext db) => _db = db;

    public async Task<int> NextSequenceAsync(string sequenceName)
    {
        // atomic counter of the numbered documents: one UPDATE ... OUTPUT inside the caller's transaction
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

    public async Task<ReturnableSale?> GetSaleForReturnAsync(int saleId)
    {
        var sale = await _db.Sales.AsNoTracking().Include(s => s.Items).Include(s => s.Payments).FirstOrDefaultAsync(s => s.Id == saleId);
        if (sale is null) return null;

        // who sold it and in which branch (the shift knows its branch; older shifts fall back to the cashier's employee)
        var user = sale.UserId is int userId
            ? await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.DisplayName, u.EmployeeId }).FirstOrDefaultAsync()
            : null;
        var employee = user?.EmployeeId is int employeeId
            ? await _db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => new { e.Code, e.FullName, e.BranchId }).FirstOrDefaultAsync()
            : null;
        int? shiftBranch = sale.CashShiftId is int shiftId
            ? await _db.CashShifts.AsNoTracking().Where(s => s.Id == shiftId).Select(s => s.BranchId).FirstOrDefaultAsync()
            : null;
        int? branchId = shiftBranch ?? employee?.BranchId;
        string branchName = branchId is int bid
            ? await _db.Branches.AsNoTracking().Where(b => b.Id == bid).Select(b => b.Name).FirstOrDefaultAsync() ?? string.Empty
            : string.Empty;

        var productIds = sale.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Code, p.Name, p.UnitOfMeasure }).ToDictionaryAsync(p => p.Id);

        // only completed returns count as "already returned" / "already refunded"
        var itemIds = sale.Items.Select(i => i.Id).ToList();
        var returned = await (from r in _db.SaleReturns.AsNoTracking()
                              where r.SaleId == saleId && r.Status == SaleReturnStatus.Completed
                              from i in r.Items
                              where itemIds.Contains(i.SaleItemId)
                              group i by i.SaleItemId into g
                              select new { SaleItemId = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.SaleItemId, x => x.Quantity);

        var refunded = await (from p in _db.SaleReturnPayments.AsNoTracking()
                              join r in _db.SaleReturns.AsNoTracking() on p.SaleReturnId equals r.Id
                              where r.SaleId == saleId && r.Status == SaleReturnStatus.Completed
                              group p by p.Method into g
                              select new { Method = g.Key, Amount = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Method, x => x.Amount);

        var lines = sale.Items.Select(i =>
        {
            products.TryGetValue(i.ProductId, out var product);
            return new ReturnableLine(i.Id, i.ProductId, product?.Code ?? string.Empty, product?.Name ?? $"#{i.ProductId}",
                product?.UnitOfMeasure ?? UnitOfMeasure.Piece, i.Quantity, returned.TryGetValue(i.Id, out var q) ? q : 0m, i.UnitPrice);
        }).ToList();

        var paid = sale.Payments.GroupBy(p => p.Method).ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));

        return new ReturnableSale(sale.Id, sale.CompletedAtUtc ?? sale.SaleDate.ToUniversalTime(), sale.UserId,
            employee?.FullName ?? user?.DisplayName ?? "-", employee?.Code, sale.CustomerPhone, branchId, branchName,
            sale.CashShiftId, sale.TotalAmount, sale.PaidAmount, sale.Status, lines, paid, refunded);
    }

    public async Task<SaleReturnResult?> FindByOperationAsync(Guid operationId)
    {
        var header = await _db.SaleReturns.AsNoTracking().Where(r => r.OperationId == operationId)
            .Select(r => new { r.Id, r.ReturnNumber, r.CreatedAtUtc, r.RefundMethodDiffersFromOriginal }).FirstOrDefaultAsync();
        if (header is null) return null;

        decimal total = decimal.Round(await _db.SaleReturns.AsNoTracking().Where(r => r.Id == header.Id)
            .SelectMany(r => r.Items).SumAsync(i => i.Quantity * i.UnitRefund), 2, MidpointRounding.AwayFromZero);
        var refunds = await _db.SaleReturnPayments.AsNoTracking().Where(p => p.SaleReturnId == header.Id)
            .Select(p => new RefundLine(p.Method, p.Amount)).ToListAsync();

        return new SaleReturnResult(header.Id, header.ReturnNumber ?? $"#{header.Id}", total, refunds,
            header.RefundMethodDiffersFromOriginal, false, header.CreatedAtUtc);
    }

    public async Task<ReturnUserBranch?> GetUserBranchAsync(int userId)
    {
        var user = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.DisplayName, u.EmployeeId }).FirstOrDefaultAsync();
        if (user is null) return null;
        if (user.EmployeeId is not int employeeId) return new ReturnUserBranch(null, string.Empty, "-", user.DisplayName);

        var row = await (from e in _db.Employees.AsNoTracking()
                         join b in _db.Branches.AsNoTracking() on e.BranchId equals b.Id
                         where e.Id == employeeId
                         select new { e.Code, e.FullName, e.BranchId, BranchName = b.Name }).FirstOrDefaultAsync();
        return row is null
            ? new ReturnUserBranch(null, string.Empty, "-", user.DisplayName)
            : new ReturnUserBranch(row.BranchId, row.BranchName, row.Code, row.FullName);
    }

    public async Task<string?> GetShiftNumberAsync(int shiftId)
    {
        var shift = await _db.CashShifts.AsNoTracking().Where(s => s.Id == shiftId).Select(s => new { s.Id, s.ShiftNumber }).FirstOrDefaultAsync();
        return shift is null ? null : shift.ShiftNumber ?? $"#{shift.Id}";
    }
}
