namespace UniversalPOS.Application.Authentication;

/// <summary>A personal setting of one permission on one account: follow the roles, grant it on top of them, or deny it.</summary>
public enum PermissionOverrideMode
{
    Inherit = 0,
    Grant = 1,
    Deny = 2
}

public sealed record PermissionOverrideRow(
    int PermissionId, string Code, string Name, string Module, bool FromRoles, PermissionOverrideMode Mode, string? Reason)
{
    /// <summary>What the account really has: a personal setting wins over the roles.</summary>
    public bool Effective => Mode switch
    {
        PermissionOverrideMode.Grant => true,
        PermissionOverrideMode.Deny => false,
        _ => FromRoles
    };
}

public sealed record UserAccessDetails(int UserId, string UserName, string DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<PermissionOverrideRow> Rows);

public sealed record PermissionOverrideChange(int PermissionId, PermissionOverrideMode Mode, string? Reason);
