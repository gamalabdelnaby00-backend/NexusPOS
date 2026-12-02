namespace UniversalPOS.Application.Authentication;

public sealed record UserAccountRow(int Id, string UserName, string DisplayName, string EmployeeName, string Roles, bool IsActive, DateTime CreatedAtUtc, DateTime? LastLoginAtUtc);
public sealed record AccountEmployeeOption(int Id, string Code, string Name);
public sealed record AccountRoleOption(int Id, string Name);

// ---- the account management screens (list, create, edit)
public sealed record AccountEmployeeDetails(int Id, string Code, string FullName, string Email, string Phone, string JobTitle, string BranchName, bool IsActive, bool HasAccount);

public sealed record AccountListRow(
    int Id, string EmployeeCode, string EmployeeName, string UserName, string Email, string JobTitle, string BranchName,
    DateTime CreatedAtUtc, string CreatedByName, DateTime? LastLoginAtUtc, bool IsActive, DateTime? UpdatedAtUtc, string Roles);

public sealed record AccountEditDetails(
    int Id, string UserName, string EmployeeCode, string EmployeeName, string Email, string Phone, string JobTitle, string BranchName,
    string RoleName, bool IsActive, DateTime CreatedAtUtc, string CreatedByName, DateTime? UpdatedAtUtc, string UpdatedByName, DateTime? LastLoginAtUtc);

public sealed record CreateAccountCommand(string UserName, string Password, string ConfirmPassword, int EmployeeId, string RoleName, bool IsActive);

public sealed record UpdateAccountCommand(int UserId, string UserName, string RoleName, bool IsActive);

/// <summary>A rule of the account management was not met. <see cref="Code"/> lets the screen answer in the user's language.</summary>
public sealed class AccountException : InvalidOperationException
{
    public const string UserNameInvalid = "UserNameInvalid";
    public const string UserNameTaken = "UserNameTaken";
    public const string WeakPassword = "WeakPassword";
    public const string PasswordMismatch = "PasswordMismatch";
    public const string EmployeeNotFound = "EmployeeNotFound";
    public const string EmployeeInactive = "EmployeeInactive";
    public const string EmployeeHasAccount = "EmployeeHasAccount";
    public const string RoleRequired = "RoleRequired";
    public const string RoleNotAllowed = "RoleNotAllowed";
    public const string RoleNotFound = "RoleNotFound";
    public const string AccountNotFound = "AccountNotFound";
    public const string CannotChangeOwnAccess = "CannotChangeOwnAccess";
    public const string CannotDeleteSelf = "CannotDeleteSelf";
    public const string HigherAccount = "HigherAccount";
    public const string PermissionNotFound = "PermissionNotFound";
    public const string CannotGrantPermission = "CannotGrantPermission";
    public const string OverrideReasonRequired = "OverrideReasonRequired";

    public string Code { get; }

    public AccountException(string code, string message) : base(message) => Code = code;
}

/// <summary>
/// Proposes a role from a job title so the person creating the account does not start from nothing. It is only a suggestion:
/// the role that is really given is chosen by the creator and checked against his own rank, and Admin is never suggested.
/// </summary>
public static class AccountRoleSuggestion
{
    private static readonly (string Role, string[] Words)[] Map =
    {
        ("Cashier", new[] { "cashier", "كاشير", "أمين صندوق", "امين صندوق" }),
        ("Accountant", new[] { "accountant", "محاسب" }),
        ("Manager", new[] { "manager", "مدير" })
    };

    public static string? Suggest(string? jobTitle, IEnumerable<string> assignableRoles)
    {
        if (string.IsNullOrWhiteSpace(jobTitle)) return null;
        var available = assignableRoles.ToList();
        foreach (var (role, words) in Map)
        {
            if (!words.Any(w => jobTitle.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            var found = available.FirstOrDefault(r => string.Equals(r, role, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }
        return null;
    }
}
