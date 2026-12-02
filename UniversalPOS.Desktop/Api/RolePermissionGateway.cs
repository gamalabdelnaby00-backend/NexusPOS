using UniversalPOS.Infrastructure.Data;
using UniversalPOS.Infrastructure.Security;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the roles screen needs, whether the data comes from the database or from the API.</summary>
public interface IRolePermissionGateway
{
    Task<IReadOnlyList<ManageableRoleOption>> GetManageableRolesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RolePermissionGroup>> GetRolePermissionsAsync(int roleId, CancellationToken cancellationToken = default);
    Task SetPermissionAsync(int roleId, int permissionId, bool granted, CancellationToken cancellationToken = default);
}

/// <summary>Direct mode: the service that enforces the operator's authority works on the database.</summary>
public sealed class DirectRolePermissionGateway : IRolePermissionGateway
{
    private readonly RolePermissionManagementService _service;
    public DirectRolePermissionGateway(RolePermissionManagementService service) => _service = service;

    public Task<IReadOnlyList<ManageableRoleOption>> GetManageableRolesAsync(CancellationToken cancellationToken = default) => _service.GetManageableRolesAsync(cancellationToken);
    public Task<IReadOnlyList<RolePermissionGroup>> GetRolePermissionsAsync(int roleId, CancellationToken cancellationToken = default) => _service.GetRolePermissionsAsync(roleId, cancellationToken);
    public Task SetPermissionAsync(int roleId, int permissionId, bool granted, CancellationToken cancellationToken = default) => _service.SetPermissionAsync(roleId, permissionId, granted, cancellationToken);
}

/// <summary>API mode: the server applies the same authority rules (who may manage which role, which permission may be granted).</summary>
public sealed class ApiRolePermissionGateway : IRolePermissionGateway
{
    public async Task<IReadOnlyList<ManageableRoleOption>> GetManageableRolesAsync(CancellationToken cancellationToken = default) =>
        await ApiMode.Client.GetAsync<List<ManageableRoleOption>>("api/roles", cancellationToken).ConfigureAwait(false) ?? new List<ManageableRoleOption>();

    public async Task<IReadOnlyList<RolePermissionGroup>> GetRolePermissionsAsync(int roleId, CancellationToken cancellationToken = default) =>
        await ApiMode.Client.GetAsync<List<RolePermissionGroup>>($"api/roles/{roleId}/permissions", cancellationToken).ConfigureAwait(false) ?? new List<RolePermissionGroup>();

    public Task SetPermissionAsync(int roleId, int permissionId, bool granted, CancellationToken cancellationToken = default) =>
        ApiMode.Client.PutAsync($"api/roles/{roleId}/permissions/{permissionId}", new { granted }, cancellationToken);
}
