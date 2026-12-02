using System.Security.Cryptography;
namespace UniversalPOS.Domain.Entities;

public class User
{
    public int Id { get; private set; }
    public string UserName { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;
    public DateTime? LastLoginAtUtc { get; private set; }
    /// <summary>Consecutive wrong passwords since the last success or lockout.</summary>
    public int FailedLoginAttempts { get; private set; }
    /// <summary>While this moment is in the future the account cannot sign in, whatever password is typed.</summary>
    public DateTime? LockoutEndUtc { get; private set; }
    /// <summary>Optional link to the employee record that owns this login account.</summary>
    public int? EmployeeId { get; private set; }
    // ---- audit columns of the account itself (null for accounts created before they existed)
    public int? CreatedByUserId { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public int? UpdatedByUserId { get; private set; }
    /// <summary>A deleted account is hidden and can never sign in, but its row stays so the history that refers to it stays valid.</summary>
    public bool IsDeleted { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public int? DeletedByUserId { get; private set; }
    private readonly List<UserRole> _userRoles = new();
    public IReadOnlyCollection<UserRole> UserRoles => _userRoles.AsReadOnly();
    private readonly List<UserPermissionOverride> _permissionOverrides = new();
    public IReadOnlyCollection<UserPermissionOverride> PermissionOverrides => _permissionOverrides.AsReadOnly();
    private User() { }
    public User(string userName, string displayName, string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("Username is required.", nameof(userName));
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("Display name is required.", nameof(displayName));
        if (string.IsNullOrWhiteSpace(passwordHash)) throw new ArgumentException("Password hash is required.", nameof(passwordHash));
        UserName = userName.Trim(); DisplayName = displayName.Trim(); PasswordHash = passwordHash; IsActive = true;
    }
    public void ChangeDisplayName(string name) { if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Display name is required."); DisplayName = name.Trim(); }
    public void ChangePasswordHash(string hash) { if (string.IsNullOrWhiteSpace(hash)) throw new ArgumentException("Password hash is required."); PasswordHash = hash; ClearLockout(); }
    public void LinkEmployee(int employeeId) { if (employeeId <= 0) throw new ArgumentOutOfRangeException(nameof(employeeId)); EmployeeId = employeeId; }
    public void RecordSuccessfulLogin() { LastLoginAtUtc = DateTime.UtcNow; ClearLockout(); }

    public bool IsLockedOut(DateTime nowUtc) => LockoutEndUtc is not null && LockoutEndUtc > nowUtc;

    /// <summary>Counts a wrong password; the maxAttempts-th one in a row locks the account for lockoutDuration.</summary>
    public void RegisterFailedLogin(DateTime nowUtc, int maxAttempts, TimeSpan lockoutDuration)
    {
        if (maxAttempts <= 0) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        if (IsLockedOut(nowUtc)) return;
        FailedLoginAttempts++;
        if (FailedLoginAttempts >= maxAttempts) { LockoutEndUtc = nowUtc + lockoutDuration; FailedLoginAttempts = 0; }
    }

    public void ClearLockout() { FailedLoginAttempts = 0; LockoutEndUtc = null; }
    public void Activate() { IsActive = true; ClearLockout(); }
    public void Deactivate() => IsActive = false;

    public void SetCreatedBy(int actorUserId) { if (actorUserId <= 0) throw new ArgumentOutOfRangeException(nameof(actorUserId)); CreatedByUserId = actorUserId; }

    public void Rename(string userName)
    {
        if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("Username is required.", nameof(userName));
        UserName = userName.Trim();
    }

    public void MarkUpdated(int actorUserId, DateTime nowUtc) { UpdatedByUserId = actorUserId; UpdatedAtUtc = nowUtc; }

    /// <summary>Soft delete: the account is switched off and hidden; nothing it did in the past is removed.</summary>
    public void MarkDeleted(int actorUserId, DateTime nowUtc)
    {
        IsDeleted = true; IsActive = false; DeletedByUserId = actorUserId; DeletedAtUtc = nowUtc;
        MarkUpdated(actorUserId, nowUtc);
    }
}
