using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Authentication;

/// <summary>
/// Personal permissions of an account, on top of its role: a permission can be granted or denied for one account, always with a
/// reason. Nobody can change his own permissions or those of an account at or above his rank, and nobody can grant a permission he
/// does not hold himself. The change applies the next time the user signs in.
/// </summary>
public sealed class PermissionOverrideService
{
    private readonly IPermissionOverrideRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogRepository _audit;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;

    public PermissionOverrideService(IPermissionOverrideRepository repository, IUnitOfWork unitOfWork, IAuditLogRepository audit,
        CurrentUserSession session, PermissionChecker permissions)
    {
        _repository = repository; _unitOfWork = unitOfWork; _audit = audit; _session = session; _permissions = permissions;
    }

    public async Task<UserAccessDetails> GetAsync(int userId)
    {
        _permissions.DemandPermission(PermissionCodes.Users.View);
        return await _repository.GetAccessAsync(userId)
            ?? throw new AccountException(AccountException.AccountNotFound, "The account does not exist.");
    }

    /// <summary>Saves the changes that really differ from what is stored. Returns how many settings changed.</summary>
    public async Task<int> SaveAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Edit);
        if (!_session.IsAuthenticated || _session.UserId is not int actorId) throw new UnauthorizedAccessException();
        ArgumentNullException.ThrowIfNull(changes);

        if (userId == actorId)
            throw new AccountException(AccountException.CannotChangeOwnAccess, "You cannot change your own permissions.");

        var access = await _repository.GetAccessAsync(userId)
            ?? throw new AccountException(AccountException.AccountNotFound, "The account does not exist.");
        if (!RoleHierarchy.CanManageAccount(_session.Roles, access.Roles))
            throw new AccountException(AccountException.HigherAccount, "You cannot change an account at or above your own level.");

        var rows = access.Rows.ToDictionary(r => r.PermissionId);
        var real = new List<PermissionOverrideChange>();
        var details = new List<string>();

        foreach (var change in changes)
        {
            if (!rows.TryGetValue(change.PermissionId, out var row))
                throw new AccountException(AccountException.PermissionNotFound, "The permission does not exist.");

            string? reason = string.IsNullOrWhiteSpace(change.Reason) ? null : change.Reason.Trim();
            if (change.Mode == row.Mode && (change.Mode == PermissionOverrideMode.Inherit || reason == row.Reason)) continue;   // unchanged

            if (change.Mode != PermissionOverrideMode.Inherit)
            {
                if (reason is null || reason.Length > 300)
                    throw new AccountException(AccountException.OverrideReasonRequired, "A reason (up to 300 characters) is required.");
                if (change.Mode == PermissionOverrideMode.Grant && !_permissions.HasPermission(row.Code))
                    throw new AccountException(AccountException.CannotGrantPermission, row.Code);
            }

            real.Add(new PermissionOverrideChange(change.PermissionId, change.Mode, reason));
            details.Add($"{row.Code}: {row.Mode} -> {change.Mode}" + (reason is null ? string.Empty : $" ({reason})"));
        }

        if (real.Count == 0) return 0;

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            await _repository.ApplyAsync(userId, real, actorId);
            await _audit.AddAsync(new AuditLog(actorId, "UserAccess.Override", nameof(User), userId.ToString(), string.Join("; ", details), null));
        });
        return real.Count;
    }
}
