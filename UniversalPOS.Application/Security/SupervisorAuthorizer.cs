using UniversalPOS.Application.Abstractions.Repositories;

namespace UniversalPOS.Application.Security;

public sealed record SupervisorIdentity(int UserId, string UserName, string DisplayName);

/// <summary>
/// Checks, for one operation, the login of a supervisor who is standing next to the cashier: the cashier stays signed in, and the
/// supervisor's name and password are verified by the server each time. Whatever is wrong (unknown name, wrong password, an
/// inactive or deleted account, no permission, the cashier himself) the answer is the same: null.
/// </summary>
public interface ISupervisorAuthorizer
{
    Task<SupervisorIdentity?> AuthorizeAsync(string userName, string password, string permissionCode, int excludeUserId);
}

public sealed class SupervisorAuthorizer : ISupervisorAuthorizer
{
    private readonly IUserRepository _users;

    public SupervisorAuthorizer(IUserRepository users) => _users = users;

    public async Task<SupervisorIdentity?> AuthorizeAsync(string userName, string password, string permissionCode, int excludeUserId)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(permissionCode))
            return null;

        var user = await _users.GetByUserNameAsync(userName.Trim());
        if (user is null || !user.IsActive || user.IsDeleted || user.Id == excludeUserId)
            return null;

        // PBKDF2 is slow on purpose: keep it off the UI thread
        bool valid = await Task.Run(() => PasswordHashing.Verify(password, user.PasswordHash));
        if (!valid) return null;

        var (roles, permissions) = UserPermissionResolver.Resolve(user);
        bool allowed = roles.Contains("Admin", StringComparer.OrdinalIgnoreCase)
                       || permissions.Contains(permissionCode, StringComparer.OrdinalIgnoreCase);
        return allowed ? new SupervisorIdentity(user.Id, user.UserName, user.DisplayName) : null;
    }
}
