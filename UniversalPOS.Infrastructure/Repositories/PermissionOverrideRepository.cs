using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class PermissionOverrideRepository : IPermissionOverrideRepository
{
    private readonly AppDbContext _db;

    public PermissionOverrideRepository(AppDbContext db) => _db = db;

    public async Task<UserAccessDetails?> GetAccessAsync(int userId)
    {
        var user = await _db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsDeleted)
            .Select(u => new { u.Id, u.UserName, u.DisplayName }).FirstOrDefaultAsync();
        if (user is null) return null;

        var roles = await (from ur in _db.UserRoles.AsNoTracking()
                           join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                           where ur.UserId == userId && r.IsActive
                           select new { r.Id, r.Name }).ToListAsync();
        var roleIds = roles.Select(r => r.Id).ToList();

        var fromRoles = (await _db.RolePermissions.AsNoTracking().Where(rp => roleIds.Contains(rp.RoleId))
            .Select(rp => rp.PermissionId).ToListAsync()).ToHashSet();
        var overrides = await _db.UserPermissionOverrides.AsNoTracking().Where(o => o.UserId == userId).ToDictionaryAsync(o => o.PermissionId);
        var permissions = await _db.Permissions.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Module).ThenBy(p => p.Name).ToListAsync();

        var rows = permissions.Select(p =>
        {
            overrides.TryGetValue(p.Id, out var o);
            var mode = o is null ? PermissionOverrideMode.Inherit : o.IsGranted ? PermissionOverrideMode.Grant : PermissionOverrideMode.Deny;
            return new PermissionOverrideRow(p.Id, p.Code, p.Name, p.Module, fromRoles.Contains(p.Id), mode, o?.Reason);
        }).ToList();

        return new UserAccessDetails(user.Id, user.UserName, user.DisplayName, roles.Select(r => r.Name).OrderBy(n => n).ToList(), rows);
    }

    public async Task ApplyAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes, int actorUserId)
    {
        var ids = changes.Select(c => c.PermissionId).ToList();

        // the old setting is removed first and the new one added after, so its reason, who changed it and when are always right
        var existing = await _db.UserPermissionOverrides.Where(o => o.UserId == userId && ids.Contains(o.PermissionId)).ToListAsync();
        _db.UserPermissionOverrides.RemoveRange(existing);
        await _db.SaveChangesAsync();

        foreach (var change in changes.Where(c => c.Mode != PermissionOverrideMode.Inherit))
            _db.UserPermissionOverrides.Add(new UserPermissionOverride(userId, change.PermissionId, change.Mode == PermissionOverrideMode.Grant, change.Reason!, actorUserId));
        await _db.SaveChangesAsync();
    }
}
