using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class ShiftManagementRepository : IShiftManagementRepository
{
    private readonly AppDbContext _db;

    public ShiftManagementRepository(AppDbContext db) => _db = db;

    public async Task<int> NextSequenceAsync(string sequenceName)
    {
        // atomic counter shared with the other numbered documents (same table, one UPDATE ... OUTPUT inside the caller's transaction)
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

    public async Task<ShiftEmployeeInfo?> GetEmployeeByCodeAsync(string employeeCode)
    {
        string code = employeeCode.Trim().ToLower();
        var row = await (from e in _db.Employees.AsNoTracking()
                         join b in _db.Branches.AsNoTracking() on e.BranchId equals b.Id
                         where e.Code.ToLower() == code
                         select new { e.Id, e.Code, e.FullName, e.JobTitle, e.BranchId, BranchName = b.Name, e.IsActive }).FirstOrDefaultAsync();
        return row is null ? null : new ShiftEmployeeInfo(row.Id, row.Code, row.FullName, row.JobTitle, row.BranchId, row.BranchName, row.IsActive);
    }

    public Task<int?> GetLinkedEmployeeIdAsync(int userId) =>
        _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.EmployeeId).FirstOrDefaultAsync();

    public async Task<int?> GetBranchIdOfUserAsync(int userId)
    {
        int? employeeId = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.EmployeeId).FirstOrDefaultAsync();
        if (employeeId is not int id) return null;
        return await _db.Employees.AsNoTracking().Where(e => e.Id == id).Select(e => (int?)e.BranchId).FirstOrDefaultAsync();
    }

    public async Task<int?> PickFreeTerminalIdAsync()
    {
        var busy = _db.CashShifts.Where(s => s.Status == CashShiftStatus.Open).Select(s => s.TerminalId);
        return await _db.PosTerminals.AsNoTracking()
            .Where(t => t.IsActive && !busy.Contains(t.Id))
            .OrderBy(t => t.Code == ShiftService.DefaultTerminalCode ? 0 : 1).ThenBy(t => t.Id)
            .Select(t => (int?)t.Id).FirstOrDefaultAsync();
    }

    public async Task<ShiftHeader?> GetHeaderAsync(int shiftId)
    {
        var shift = await _db.CashShifts.AsNoTracking().Where(s => s.Id == shiftId)
            .Select(s => new { s.Id, s.ShiftNumber, s.UserId, s.BranchId, s.OpenedAtUtc, s.OpeningFloat, s.Status }).FirstOrDefaultAsync();
        if (shift is null) return null;

        var user = await _db.Users.AsNoTracking().Where(u => u.Id == shift.UserId).Select(u => new { u.DisplayName, u.EmployeeId }).FirstOrDefaultAsync();
        var employee = user?.EmployeeId is int employeeId
            ? await _db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => new { e.Code, e.FullName, e.JobTitle, e.BranchId }).FirstOrDefaultAsync()
            : null;

        int? branchId = shift.BranchId ?? employee?.BranchId;
        string branchName = branchId is int bid
            ? await _db.Branches.AsNoTracking().Where(b => b.Id == bid).Select(b => b.Name).FirstOrDefaultAsync() ?? string.Empty
            : string.Empty;

        return new ShiftHeader(shift.Id, shift.ShiftNumber, shift.UserId, employee?.Code ?? "-", employee?.FullName ?? user?.DisplayName ?? "-",
            employee?.JobTitle ?? string.Empty, branchId, branchName, shift.OpenedAtUtc, shift.OpeningFloat, shift.Status);
    }

    public async Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetSalesByMethodAsync(int shiftId)
    {
        // completed invoices of this shift only: never the employee's sales of other shifts
        var rows = await (from s in _db.Sales.AsNoTracking()
                          where s.CashShiftId == shiftId && s.Status == SaleReturnStatus.Completed
                          from p in s.Payments
                          group p by p.Method into g
                          select new { Method = g.Key, Amount = g.Sum(x => x.Amount) }).ToListAsync();
        return rows.ToDictionary(r => r.Method, r => r.Amount);
    }

    public async Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetRefundsByMethodAsync(int shiftId)
    {
        var rows = await _db.SaleReturnPayments.AsNoTracking().Where(p => p.CashShiftId == shiftId)
            .GroupBy(p => p.Method).Select(g => new { Method = g.Key, Amount = g.Sum(x => x.Amount) }).ToListAsync();
        return rows.ToDictionary(r => r.Method, r => r.Amount);
    }

    public async Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId) =>
        await _db.CashShiftSettlements.AsNoTracking().Where(x => x.CashShiftId == shiftId).OrderBy(x => x.Method)
            .Select(x => new ShiftSettlementLine(x.Method, x.ExpectedAmount, x.ActualAmount, x.Difference)).ToListAsync();

    public async Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync() =>
        await _db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => new ShiftBranchOption(b.Id, b.Name)).ToListAsync();

    public async Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter filter, int? onlyUserId)
    {
        var query = from s in _db.CashShifts.AsNoTracking()
                    join u in _db.Users.AsNoTracking() on s.UserId equals u.Id
                    join emp in _db.Employees.AsNoTracking() on u.EmployeeId equals (int?)emp.Id into employees
                    from e in employees.DefaultIfEmpty()
                    select new { Shift = s, UserName = u.DisplayName, EmployeeCode = e.Code, EmployeeName = e.FullName, EmployeeBranchId = (int?)e.BranchId };

        if (onlyUserId is int ownerId) query = query.Where(x => x.Shift.UserId == ownerId);
        if (!string.IsNullOrWhiteSpace(filter.EmployeeCode))
        {
            string code = filter.EmployeeCode.Trim().ToLower();
            query = query.Where(x => x.EmployeeCode != null && x.EmployeeCode.ToLower() == code);
        }
        if (filter.BranchId is int branchId) query = query.Where(x => (x.Shift.BranchId ?? x.EmployeeBranchId) == branchId);
        if (filter.Status is CashShiftStatus status) query = query.Where(x => x.Shift.Status == status);
        if (filter.FromDate is DateTime fromDate)
        {
            DateTime fromUtc = fromDate.Date.ToUniversalTime();
            query = query.Where(x => x.Shift.OpenedAtUtc >= fromUtc);
        }
        if (filter.ToDate is DateTime toDate)
        {
            DateTime toUtc = toDate.Date.AddDays(1).ToUniversalTime();
            query = query.Where(x => x.Shift.OpenedAtUtc < toUtc);
        }

        var shifts = await query.OrderByDescending(x => x.Shift.OpenedAtUtc).Take(1000).ToListAsync();
        if (shifts.Count == 0) return Array.Empty<ShiftRow>();

        var ids = shifts.Select(x => x.Shift.Id).ToList();

        var sales = await (from s in _db.Sales.AsNoTracking()
                           where s.CashShiftId != null && ids.Contains(s.CashShiftId.Value) && s.Status == SaleReturnStatus.Completed
                           from p in s.Payments
                           group p by new { ShiftId = s.CashShiftId.Value, p.Method } into g
                           select new { g.Key.ShiftId, g.Key.Method, Amount = g.Sum(x => x.Amount) }).ToListAsync();

        var refunds = await _db.SaleReturnPayments.AsNoTracking()
            .Where(p => p.CashShiftId != null && ids.Contains(p.CashShiftId.Value))
            .GroupBy(p => new { ShiftId = p.CashShiftId.Value, p.Method })
            .Select(g => new { g.Key.ShiftId, g.Key.Method, Amount = g.Sum(x => x.Amount) }).ToListAsync();

        var movements = await _db.CashMovements.AsNoTracking().Where(m => ids.Contains(m.CashShiftId))
            .GroupBy(m => m.CashShiftId).Select(g => new { ShiftId = g.Key, Net = g.Sum(m => m.IncreasesDrawer ? m.Amount : -m.Amount) }).ToListAsync();

        var differences = await _db.CashShiftSettlements.AsNoTracking().Where(x => ids.Contains(x.CashShiftId))
            .Select(x => new { x.CashShiftId, x.Difference }).ToListAsync();

        var branches = await _db.Branches.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Name);

        return shifts.Select(x =>
        {
            var shift = x.Shift;
            decimal cashSales = sales.Where(s => s.ShiftId == shift.Id && s.Method == PaymentMethod.Cash).Sum(s => s.Amount);
            decimal otherSales = sales.Where(s => s.ShiftId == shift.Id && s.Method != PaymentMethod.Cash).Sum(s => s.Amount);

            decimal? expected, actual, difference;
            decimal shortage, surplus;
            if (shift.Status == CashShiftStatus.Open)
            {
                // live figure for an open shift: the drawer, plus the other methods net of their refunds
                decimal net = movements.Where(m => m.ShiftId == shift.Id).Sum(m => m.Net);
                decimal otherNet = otherSales - refunds.Where(r => r.ShiftId == shift.Id && r.Method != PaymentMethod.Cash).Sum(r => r.Amount);
                expected = shift.OpeningFloat + net + otherNet;
                actual = null; difference = null; shortage = 0m; surplus = 0m;
            }
            else
            {
                expected = shift.ExpectedTotal ?? shift.ExpectedCash;
                actual = shift.ActualTotal ?? shift.CountedCash;
                difference = shift.TotalDifference ?? shift.Difference;
                var perMethod = differences.Where(d => d.CashShiftId == shift.Id).Select(d => d.Difference).ToList();
                if (perMethod.Count == 0 && shift.Difference is decimal legacy) perMethod.Add(legacy);   // older shifts: the cash difference only
                (shortage, surplus) = ShiftMath.Split(perMethod);
            }

            int? rowBranchId = shift.BranchId ?? x.EmployeeBranchId;
            return new ShiftRow(shift.Id, shift.ShiftNumber ?? $"#{shift.Id}", shift.UserId, x.EmployeeCode ?? "-", x.EmployeeName ?? x.UserName,
                rowBranchId is int rowBranch && branches.TryGetValue(rowBranch, out var rowBranchName) ? rowBranchName : string.Empty,
                shift.OpenedAtUtc, shift.OpeningFloat, cashSales, otherSales, expected, actual, difference, shortage, surplus, shift.Status, shift.ClosedAtUtc);
        }).ToList();
    }
}
