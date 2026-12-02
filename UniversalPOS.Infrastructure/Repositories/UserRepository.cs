using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class UserRepository : IUserRepository
{
    private readonly AppDbContext _context;
    public UserRepository(AppDbContext context) => _context = context;

    public Task<User?> GetByIdAsync(int userId) => _context.Users.FirstOrDefaultAsync(u => u.Id == userId);

    public Task<User?> GetByUserNameAsync(string userName) => _context.Users
        // Split the collection includes to avoid cartesian expansion for users with many permissions.
        .AsSplitQuery()
        .Include(u => u.UserRoles).ThenInclude(ur => ur.Role).ThenInclude(r => r!.RolePermissions).ThenInclude(rp => rp.Permission)
        .Include(u => u.PermissionOverrides).ThenInclude(o => o.Permission)
        .FirstOrDefaultAsync(u => u.UserName == userName);

    public async Task UpdateAsync(User user) { _context.Users.Update(user); await _context.SaveChangesAsync(); }

    public async Task<IReadOnlyList<UserAccountRow>> SearchAccountsAsync(string? query)
    {
        var users = await _context.Users.AsNoTracking().Where(u => !u.IsDeleted)
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .OrderBy(u => u.UserName).ToListAsync();
        var employees = await _context.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => new { e.Code, e.FullName });
        var rows = users.Select(u =>
        {
            var emp = u.EmployeeId is int id && employees.TryGetValue(id, out var found) ? found : null;
            var roles = string.Join(", ", u.UserRoles.Where(x => x.Role is { IsActive: true }).Select(x => x.Role!.Name).OrderBy(x => x));
            return new UserAccountRow(u.Id, u.UserName, u.DisplayName,
                emp is null ? "-" : $"{emp.Code} - {emp.FullName}", roles, u.IsActive, u.CreatedAtUtc, u.LastLoginAtUtc);
        }).ToList();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            rows = rows.Where(x => x.UserName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) || x.EmployeeName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Roles.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return rows;
    }

    public async Task<IReadOnlyList<AccountEmployeeOption>> GetEmployeesWithoutAccountsAsync() =>
        await _context.Employees.AsNoTracking().Where(e => e.IsActive && !_context.Users.Any(u => u.EmployeeId == e.Id && !u.IsDeleted))
            .OrderBy(e => e.Code).Select(e => new AccountEmployeeOption(e.Id, e.Code, e.FullName)).ToListAsync();

    public async Task<IReadOnlyList<AccountRoleOption>> GetActiveRolesAsync() =>
        await _context.Roles.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Name)
            .Select(r => new AccountRoleOption(r.Id, r.Name)).ToListAsync();

    public Task<bool> UserNameExistsAsync(string userName) => _context.Users.AnyAsync(u => u.UserName == userName);
    public Task<bool> EmployeeHasAccountAsync(int employeeId) => _context.Users.AnyAsync(u => u.EmployeeId == employeeId && !u.IsDeleted);
    public Task<string?> GetEmployeeDisplayNameAsync(int employeeId) => _context.Employees.AsNoTracking()
        .Where(e => e.Id == employeeId && e.IsActive).Select(e => (string?)e.FullName).FirstOrDefaultAsync();
    public Task<int?> GetActiveRoleIdAsync(string roleName) => _context.Roles.Where(r => r.IsActive && r.Name == roleName).Select(r => (int?)r.Id).FirstOrDefaultAsync();
    public async Task AddAccountAsync(User user) => await _context.Users.AddAsync(user);
    public async Task AddUserRoleAsync(UserRole userRole) => await _context.UserRoles.AddAsync(userRole);

    public async Task<IReadOnlyList<AccountRoleOption>> GetAssignedRolesAsync(int userId) =>
        await _context.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == userId)
            .Select(ur => new AccountRoleOption(ur.RoleId, ur.Role!.Name))
            .ToListAsync();

    public async Task RemoveUserRolesAsync(int userId)
    {
        var assignments = await _context.UserRoles.Where(ur => ur.UserId == userId).ToListAsync();
        _context.UserRoles.RemoveRange(assignments);
    }
    public Task SaveChangesAsync() => _context.SaveChangesAsync();

    // ------------------------------------------------------------------ account management screens

    public async Task<AccountEmployeeDetails?> GetEmployeeByCodeAsync(string employeeCode)
    {
        string code = employeeCode.Trim().ToLower();
        var row = await (from e in _context.Employees.AsNoTracking()
                         join b in _context.Branches.AsNoTracking() on e.BranchId equals b.Id
                         where e.Code.ToLower() == code
                         select new { e.Id, e.Code, e.FullName, e.Email, e.Phone, e.JobTitle, BranchName = b.Name, e.IsActive }).FirstOrDefaultAsync();
        if (row is null) return null;
        bool hasAccount = await _context.Users.AnyAsync(u => u.EmployeeId == row.Id && !u.IsDeleted);
        return new AccountEmployeeDetails(row.Id, row.Code, row.FullName, row.Email, row.Phone, row.JobTitle, row.BranchName, row.IsActive, hasAccount);
    }

    public async Task<IReadOnlyList<AccountListRow>> ListAccountsAsync(string? query)
    {
        var users = await _context.Users.AsNoTracking().Where(u => !u.IsDeleted)
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .OrderBy(u => u.UserName).ToListAsync();
        var employees = await (from e in _context.Employees.AsNoTracking()
                               join b in _context.Branches.AsNoTracking() on e.BranchId equals b.Id
                               select new { e.Id, e.Code, e.FullName, e.Email, e.JobTitle, BranchName = b.Name }).ToDictionaryAsync(e => e.Id);
        var names = await _context.Users.AsNoTracking().Select(u => new { u.Id, u.DisplayName }).ToDictionaryAsync(u => u.Id, u => u.DisplayName);

        var rows = users.Select(u =>
        {
            employees.TryGetValue(u.EmployeeId ?? 0, out var emp);
            string roles = string.Join(", ", u.UserRoles.Where(x => x.Role is { IsActive: true }).Select(x => x.Role!.Name).OrderBy(x => x));
            return new AccountListRow(u.Id, emp?.Code ?? "-", emp?.FullName ?? u.DisplayName, u.UserName, emp?.Email ?? string.Empty,
                emp?.JobTitle ?? string.Empty, emp?.BranchName ?? string.Empty, u.CreatedAtUtc,
                u.CreatedByUserId is int c && names.TryGetValue(c, out var creator) ? creator : "-",
                u.LastLoginAtUtc, u.IsActive, u.UpdatedAtUtc, roles);
        });

        if (!string.IsNullOrWhiteSpace(query))
        {
            string term = query.Trim();
            rows = rows.Where(r =>
                r.UserName.Contains(term, StringComparison.OrdinalIgnoreCase) || r.EmployeeCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.EmployeeName.Contains(term, StringComparison.OrdinalIgnoreCase) || r.Email.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        return rows.ToList();
    }

    public async Task<AccountEditDetails?> GetAccountDetailsAsync(int userId)
    {
        var user = await _context.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsDeleted)
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role).FirstOrDefaultAsync();
        if (user is null) return null;

        var emp = user.EmployeeId is int employeeId
            ? await (from e in _context.Employees.AsNoTracking()
                     join b in _context.Branches.AsNoTracking() on e.BranchId equals b.Id
                     where e.Id == employeeId
                     select new { e.Code, e.FullName, e.Email, e.Phone, e.JobTitle, BranchName = b.Name }).FirstOrDefaultAsync()
            : null;

        async Task<string> NameOf(int? id) => id is int value
            ? await _context.Users.AsNoTracking().Where(u => u.Id == value).Select(u => u.DisplayName).FirstOrDefaultAsync() ?? "-"
            : "-";

        string role = user.UserRoles.Where(x => x.Role is { IsActive: true }).Select(x => x.Role!.Name).OrderBy(x => x).FirstOrDefault() ?? string.Empty;
        return new AccountEditDetails(user.Id, user.UserName, emp?.Code ?? "-", emp?.FullName ?? user.DisplayName, emp?.Email ?? string.Empty, emp?.Phone ?? string.Empty,
            emp?.JobTitle ?? string.Empty, emp?.BranchName ?? string.Empty, role, user.IsActive, user.CreatedAtUtc, await NameOf(user.CreatedByUserId),
            user.UpdatedAtUtc, await NameOf(user.UpdatedByUserId), user.LastLoginAtUtc);
    }

    public Task<bool> UserNameExistsAsync(string userName, int exceptUserId) =>
        _context.Users.AnyAsync(u => u.UserName == userName && u.Id != exceptUserId);
}
