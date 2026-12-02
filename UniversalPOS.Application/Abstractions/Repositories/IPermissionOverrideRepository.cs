using UniversalPOS.Application.Authentication;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IPermissionOverrideRepository
{
    /// <summary>The account with every active permission and where it comes from; null when the account does not exist or was deleted.</summary>
    Task<UserAccessDetails?> GetAccessAsync(int userId);

    /// <summary>Replaces the personal settings of the listed permissions (Inherit removes the setting).</summary>
    Task ApplyAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes, int actorUserId);
}
