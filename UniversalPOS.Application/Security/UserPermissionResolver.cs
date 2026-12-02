using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Security;

/// <summary>
/// The roles and permissions a user really has: the permissions of his active roles, then his personal overrides (a granted override
/// adds a permission, a denied one removes it). Sign-in and the supervisor approval use this one rule.
/// </summary>
public static class UserPermissionResolver
{
    public static (string[] Roles, string[] Permissions) Resolve(User user)
    {
        var activeRoles = user.UserRoles
            .Where(ur => ur.Role is not null && ur.Role.IsActive)
            .Select(ur => ur.Role!)
            .ToArray();

        var roleNames = activeRoles
            .Select(role => role.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var activePermissions = activeRoles
            .SelectMany(role => role.RolePermissions)
            .Select(rp => rp.Permission)
            .Where(permission => permission is not null && permission.IsActive)
            .Select(permission => permission!)
            .GroupBy(permission => permission.Code, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToDictionary(permission => permission.Code, permission => true, StringComparer.OrdinalIgnoreCase);

        foreach (var permissionOverride in user.PermissionOverrides)
        {
            var permission = permissionOverride.Permission;
            if (permission is null || !permission.IsActive) continue;
            activePermissions[permission.Code] = permissionOverride.IsGranted;
        }

        var permissionCodes = activePermissions
            .Where(pair => pair.Value)
            .Select(pair => pair.Key)
            .ToArray();

        return (roleNames, permissionCodes);
    }
}
