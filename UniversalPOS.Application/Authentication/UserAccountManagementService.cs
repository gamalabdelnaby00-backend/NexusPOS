using System.Text.RegularExpressions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Authentication;

public sealed class UserAccountManagementService
{
    private static readonly Regex UserNamePattern = new("^[A-Za-z0-9._\\-]{3,50}$", RegexOptions.Compiled);
    private readonly IUserRepository _users;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogRepository _audit;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;

    public UserAccountManagementService(IUserRepository users, IUnitOfWork unitOfWork, IAuditLogRepository audit,CurrentUserSession session, PermissionChecker permissions, TimeProvider? time = null)
    { 
        _time = time ?? TimeProvider.System;
        _users = users; 
        _unitOfWork = unitOfWork; 
        _audit = audit; 
        _session = session; 
        _permissions = permissions; 
    }

    public async Task<IReadOnlyList<UserAccountRow>> SearchAsync(string? query)
    {
        _permissions.DemandPermission(PermissionCodes.Users.View);
        return await _users.SearchAccountsAsync(query);
    }

    public async Task<IReadOnlyList<AccountEmployeeOption>> GetAvailableEmployeesAsync()
    {
        _permissions.DemandPermission(PermissionCodes.Users.Create);
        return await _users.GetEmployeesWithoutAccountsAsync();
    }

    public async Task<IReadOnlyList<AccountRoleOption>> GetAssignableRolesAsync()
    {
        if (!_permissions.HasPermission(PermissionCodes.Users.Create) && !_permissions.HasPermission(PermissionCodes.Users.Edit))
            throw new UnauthorizedAccessException("لا تملك صلاحية إنشاء الحسابات أو تعديلها.");
        var all = await _users.GetActiveRolesAsync();
        return all.Where(r => RoleHierarchy.CanAssignRole(_session.Roles, r.Name)).ToList();
    }

    public async Task CreateAsync(string userName, string password, int employeeId, string roleName)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Create);
        if (!_session.IsAuthenticated || _session.UserId is not int actorId) throw new UnauthorizedAccessException();
        userName = (userName ?? string.Empty).Trim();
        if (!UserNamePattern.IsMatch(userName)) throw new ArgumentException("اسم المستخدم يجب أن يكون من 3 إلى 50 حرفًا إنجليزيًا أو رقمًا.");
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8) throw new ArgumentException("كلمة المرور يجب ألا تقل عن 8 أحرف.");
        if (employeeId <= 0 || await _users.EmployeeHasAccountAsync(employeeId)) throw new InvalidOperationException("الموظف غير صالح أو لديه حساب بالفعل.");
        var displayName = await _users.GetEmployeeDisplayNameAsync(employeeId) ?? throw new InvalidOperationException("الموظف غير موجود أو غير نشط.");
        if (await _users.UserNameExistsAsync(userName)) throw new InvalidOperationException("اسم المستخدم مستخدم بالفعل.");
        if (!RoleHierarchy.CanAssignRole(_session.Roles, roleName)) throw new UnauthorizedAccessException("لا يمكنك منح هذا الدور.");
        var roleId = await _users.GetActiveRoleIdAsync(roleName) ?? throw new InvalidOperationException("الدور غير موجود أو غير نشط.");
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var user = new User(userName, displayName, PasswordHashing.Hash(password));
            user.LinkEmployee(employeeId);
            await _users.AddAccountAsync(user);
            await _users.SaveChangesAsync();
            await _users.AddUserRoleAsync(new UserRole(user.Id, roleId, actorId));
            await _audit.AddAsync(new AuditLog(actorId, "UserAccount.Create", nameof(User), user.Id.ToString(), $"username={userName}; employeeId={employeeId}; role={roleName}", null));
        });
    }

    public async Task ChangeRoleAsync(int userId, string newRoleName)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Edit);
        if (!_session.IsAuthenticated || _session.UserId is not int actorId)
            throw new UnauthorizedAccessException();
        if (userId == actorId)
            throw new InvalidOperationException("لا يمكنك تغيير دور حسابك الحالي.");
        if (string.IsNullOrWhiteSpace(newRoleName))
            throw new ArgumentException("يجب اختيار دور صالح.", nameof(newRoleName));

        var target = await _users.GetByIdAsync(userId) ?? throw new InvalidOperationException("الحساب غير موجود.");
        var currentRoles = await _users.GetAssignedRolesAsync(userId);
        var currentRoleNames = currentRoles.Select(r => r.Name).ToArray();
        if (currentRoleNames.Length == 0)
            throw new InvalidOperationException("الحساب لا يحتوي على دور حالي.");
        if (!RoleHierarchy.CanManageAccount(_session.Roles, currentRoleNames))
            throw new UnauthorizedAccessException("لا يمكنك تغيير دور حساب أعلى منك أو مساويًا لك.");
        if (!RoleHierarchy.CanAssignRole(_session.Roles, newRoleName))
            throw new UnauthorizedAccessException("لا يمكنك منح هذا الدور.");

        var roleId = await _users.GetActiveRoleIdAsync(newRoleName) ?? throw new InvalidOperationException("الدور غير موجود أو غير نشط.");
        if (currentRoleNames.Any(r => string.Equals(r, newRoleName, StringComparison.OrdinalIgnoreCase)))
            return;

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            await _users.RemoveUserRolesAsync(userId);
            await _users.AddUserRoleAsync(new UserRole(target.Id, roleId, actorId));
            await _users.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(actorId, "UserAccount.ChangeRole", nameof(User), userId.ToString(),$"roles={string.Join(",", currentRoleNames)}; newRole={newRoleName.Trim()}", null));
        });
    }

    public async Task SetActiveAsync(int userId, bool active)
    {
        _permissions.DemandPermission(active ? PermissionCodes.Users.Edit : PermissionCodes.Users.Deactivate);
        if (!_session.IsAuthenticated || _session.UserId is not int actorId) throw new UnauthorizedAccessException();
        if (userId == actorId && !active) throw new InvalidOperationException("لا يمكنك تعطيل حسابك الحالي.");
        var target = await _users.GetByIdAsync(userId) ?? throw new InvalidOperationException("الحساب غير موجود.");
        var roles = (await _users.SearchAccountsAsync(null)).FirstOrDefault(x => x.Id == userId)?.Roles
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
        if (!RoleHierarchy.CanManageAccount(_session.Roles, roles)) throw new UnauthorizedAccessException("لا يمكنك تعديل حساب أعلى منك أو مساويًا لك.");
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            if (active) target.Activate(); else target.Deactivate();
            await _users.UpdateAsync(target);
            await _audit.AddAsync(new AuditLog(actorId, active ? "UserAccount.Activate" : "UserAccount.Deactivate", nameof(User), userId.ToString(), $"username={target.UserName}", null));
        });
    }

    public async Task ResetPasswordAsync(int userId, string newPassword)
    {
        _permissions.DemandPermission(PermissionCodes.Users.ResetPassword);
        if (!_session.IsAuthenticated || _session.UserId is not int actorId) throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8) throw new ArgumentException("كلمة المرور يجب ألا تقل عن 8 أحرف.");
        var target = await _users.GetByIdAsync(userId) ?? throw new InvalidOperationException("الحساب غير موجود.");
        var roles = (await _users.SearchAccountsAsync(null)).FirstOrDefault(x => x.Id == userId)?.Roles
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
        if (!RoleHierarchy.CanManageAccount(_session.Roles, roles)) throw new UnauthorizedAccessException("لا يمكنك تعديل حساب أعلى منك أو مساويًا لك.");
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            target.ChangePasswordHash(PasswordHashing.Hash(newPassword));
            await _users.UpdateAsync(target);
            await _audit.AddAsync(new AuditLog(actorId, "UserAccount.ResetPassword", nameof(User), userId.ToString(), $"username={target.UserName}", null));
        });
    }

    // ====================================================================== account management screens

    private int RequireActor() => _session.IsAuthenticated && _session.UserId is int id ? id : throw new UnauthorizedAccessException();

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    private static string CleanUserName(string? userName)
    {
        string value = (userName ?? string.Empty).Trim();
        if (!UserNamePattern.IsMatch(value))
            throw new AccountException(AccountException.UserNameInvalid, "The username must be 3 to 50 English letters, digits, dots, dashes or underscores.");
        return value;
    }

    /// <summary>The employee behind a code, with everything the create screen shows. Creating the account re-checks the employee.</summary>
    public async Task<AccountEmployeeDetails> LookupEmployeeAsync(string employeeCode)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Create);
        string code = SupplierValidator.NormalizeDigits(employeeCode).Trim();
        if (code.Length == 0)
            throw new AccountException(AccountException.EmployeeNotFound, "Enter the employee code.");
        return await _users.GetEmployeeByCodeAsync(code)
            ?? throw new AccountException(AccountException.EmployeeNotFound, "No employee has this code.");
    }

    public async Task<IReadOnlyList<AccountListRow>> ListAsync(string? query)
    {
        _permissions.DemandPermission(PermissionCodes.Users.View);
        return await _users.ListAccountsAsync(query);
    }

    public async Task<AccountEditDetails> GetDetailsAsync(int userId)
    {
        _permissions.DemandPermission(PermissionCodes.Users.View);
        return await _users.GetAccountDetailsAsync(userId)
            ?? throw new AccountException(AccountException.AccountNotFound, "The account does not exist.");
    }

    /// <summary>
    /// Creates the login account of an employee. The password is stored only as a hash, the role is checked against the creator's own
    /// rank (a job title never gives rights, and nobody can grant more than he holds), and who created the account and when is recorded.
    /// </summary>
    public async Task<int> CreateAccountAsync(CreateAccountCommand command)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Create);
        int actorId = RequireActor();
        ArgumentNullException.ThrowIfNull(command);

        string userName = CleanUserName(command.UserName);
        if (string.IsNullOrWhiteSpace(command.Password) || command.Password.Length < 8)
            throw new AccountException(AccountException.WeakPassword, "The password must be at least 8 characters.");
        if (!string.Equals(command.Password, command.ConfirmPassword, StringComparison.Ordinal))
            throw new AccountException(AccountException.PasswordMismatch, "The password and its confirmation are different.");
        string roleName = (command.RoleName ?? string.Empty).Trim();
        if (roleName.Length == 0)
            throw new AccountException(AccountException.RoleRequired, "Choose a role.");
        if (command.EmployeeId <= 0)
            throw new AccountException(AccountException.EmployeeNotFound, "Choose an employee.");

        string displayName = await _users.GetEmployeeDisplayNameAsync(command.EmployeeId)
            ?? throw new AccountException(AccountException.EmployeeNotFound, "The employee does not exist or is not active.");
        if (await _users.EmployeeHasAccountAsync(command.EmployeeId))
            throw new AccountException(AccountException.EmployeeHasAccount, "This employee already has an account.");
        if (await _users.UserNameExistsAsync(userName))
            throw new AccountException(AccountException.UserNameTaken, "The username is already taken.");
        if (!RoleHierarchy.CanAssignRole(_session.Roles, roleName))
            throw new AccountException(AccountException.RoleNotAllowed, "You cannot grant this role.");
        int roleId = await _users.GetActiveRoleIdAsync(roleName)
            ?? throw new AccountException(AccountException.RoleNotFound, "The role does not exist or is not active.");

        int createdId = 0;
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var user = new User(userName, displayName, PasswordHashing.Hash(command.Password));
            user.LinkEmployee(command.EmployeeId);
            user.SetCreatedBy(actorId);
            if (!command.IsActive) user.Deactivate();

            await _users.AddAccountAsync(user);
            await _users.SaveChangesAsync();
            await _users.AddUserRoleAsync(new UserRole(user.Id, roleId, actorId));
            await _users.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(actorId, "UserAccount.Create", nameof(User), user.Id.ToString(),
                $"username={userName}; employeeId={command.EmployeeId}; role={roleName}; active={command.IsActive}", null));
            createdId = user.Id;
        });
        return createdId;
    }

    /// <summary>
    /// Edits the username, the role and the status of an account (never the password: that is a separate reset). Who changed it and when
    /// is recorded, with what changed. Nobody can edit an account at or above his own rank, and nobody can change his own role or status.
    /// </summary>
    public async Task UpdateAccountAsync(UpdateAccountCommand command)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Edit);
        int actorId = RequireActor();
        ArgumentNullException.ThrowIfNull(command);

        var target = await _users.GetByIdAsync(command.UserId);
        if (target is null || target.IsDeleted)
            throw new AccountException(AccountException.AccountNotFound, "The account does not exist.");

        var currentRoles = (await _users.GetAssignedRolesAsync(target.Id)).Select(r => r.Name).ToArray();
        bool self = target.Id == actorId;
        if (!self && !RoleHierarchy.CanManageAccount(_session.Roles, currentRoles))
            throw new AccountException(AccountException.HigherAccount, "You cannot edit an account at or above your own level.");

        string userName = CleanUserName(command.UserName);
        string roleName = (command.RoleName ?? string.Empty).Trim();
        if (roleName.Length == 0)
            throw new AccountException(AccountException.RoleRequired, "Choose a role.");

        bool nameChanged = !string.Equals(userName, target.UserName, StringComparison.Ordinal);
        bool roleChanged = !currentRoles.Any(r => string.Equals(r, roleName, StringComparison.OrdinalIgnoreCase));
        bool statusChanged = command.IsActive != target.IsActive;

        if (self && (roleChanged || statusChanged))
            throw new AccountException(AccountException.CannotChangeOwnAccess, "You cannot change the role or the status of your own account.");
        if (statusChanged && !command.IsActive)
            _permissions.DemandPermission(PermissionCodes.Users.Deactivate);
        if (nameChanged && await _users.UserNameExistsAsync(userName, target.Id))
            throw new AccountException(AccountException.UserNameTaken, "The username is already taken.");

        int newRoleId = 0;
        if (roleChanged)
        {
            if (!RoleHierarchy.CanAssignRole(_session.Roles, roleName))
                throw new AccountException(AccountException.RoleNotAllowed, "You cannot grant this role.");
            newRoleId = await _users.GetActiveRoleIdAsync(roleName)
                ?? throw new AccountException(AccountException.RoleNotFound, "The role does not exist or is not active.");
        }

        if (!nameChanged && !roleChanged && !statusChanged) return;   // nothing to save

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var changes = new List<string>();
            if (nameChanged) { changes.Add($"username: {target.UserName} -> {userName}"); target.Rename(userName); }
            if (statusChanged) { changes.Add($"active: {target.IsActive} -> {command.IsActive}"); if (command.IsActive) target.Activate(); else target.Deactivate(); }
            if (roleChanged)
            {
                changes.Add($"role: {string.Join(",", currentRoles)} -> {roleName}");
                await _users.RemoveUserRolesAsync(target.Id);
                await _users.AddUserRoleAsync(new UserRole(target.Id, newRoleId, actorId));
            }

            target.MarkUpdated(actorId, UtcNow);
            await _users.UpdateAsync(target);
            await _users.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(actorId, "UserAccount.Update", nameof(User), target.Id.ToString(), string.Join("; ", changes), null));
        });
    }

    /// <summary>
    /// Deletes an account without erasing history: it is switched off and hidden (soft delete) so the invoices, shifts and stock movements
    /// it made keep their owner. The employee can later get a new account (with another username).
    /// </summary>
    public async Task DeleteAccountAsync(int userId)
    {
        _permissions.DemandPermission(PermissionCodes.Users.Deactivate);
        int actorId = RequireActor();
        if (userId == actorId)
            throw new AccountException(AccountException.CannotDeleteSelf, "You cannot delete your own account.");

        var target = await _users.GetByIdAsync(userId);
        if (target is null || target.IsDeleted)
            throw new AccountException(AccountException.AccountNotFound, "The account does not exist.");

        var roles = (await _users.GetAssignedRolesAsync(userId)).Select(r => r.Name).ToArray();
        if (!RoleHierarchy.CanManageAccount(_session.Roles, roles))
            throw new AccountException(AccountException.HigherAccount, "You cannot delete an account at or above your own level.");

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            target.MarkDeleted(actorId, UtcNow);
            await _users.UpdateAsync(target);
            await _users.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(actorId, "UserAccount.Delete", nameof(User), userId.ToString(), $"username={target.UserName}; roles={string.Join(",", roles)}", null));
        });
    }
}
