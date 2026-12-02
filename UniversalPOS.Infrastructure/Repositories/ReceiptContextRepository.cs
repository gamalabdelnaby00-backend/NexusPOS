using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class ReceiptContextRepository : IReceiptContextRepository
{
    private readonly AppDbContext _db;

    public ReceiptContextRepository(AppDbContext db) => _db = db;

    public async Task<ReceiptContext?> GetAsync(int saleId)
    {
        var sale = await _db.Sales.AsNoTracking().Where(s => s.Id == saleId)
            .Select(s => new { s.UserId, s.CashShiftId }).FirstOrDefaultAsync();
        if (sale is null) return null;

        string? cashier = null;
        int? employeeId = null;
        if (sale.UserId is int userId)
        {
            var user = await _db.Users.AsNoTracking().Where(u => u.Id == userId)
                .Select(u => new { u.DisplayName, u.EmployeeId }).FirstOrDefaultAsync();
            cashier = user?.DisplayName;
            employeeId = user?.EmployeeId;
        }

        // The branch the system was running in: the branch of the shift the sale belongs to; without a shift (the built-in
        // administrator) the branch of the user's employee record; otherwise the first active branch.
        int? branchId = null;
        if (sale.CashShiftId is int shiftId)
            branchId = await _db.CashShifts.AsNoTracking().Where(c => c.Id == shiftId).Select(c => c.BranchId).FirstOrDefaultAsync();

        if (branchId is null && employeeId is int empId)
            branchId = await _db.Employees.AsNoTracking().Where(e => e.Id == empId).Select(e => e.BranchId).FirstOrDefaultAsync();

        string? branchName = null;
        if (branchId is int id)
            branchName = await _db.Branches.AsNoTracking().Where(b => b.Id == id).Select(b => b.Name).FirstOrDefaultAsync();

        if (branchName is null)
            branchName = await _db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Id).Select(b => b.Name).FirstOrDefaultAsync();

        int branchCount = await _db.Branches.AsNoTracking().CountAsync(b => b.IsActive);
        return new ReceiptContext(cashier, branchName, branchCount);
    }
}
