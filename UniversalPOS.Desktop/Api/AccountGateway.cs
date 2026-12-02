using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the login-accounts screens need, whether the data comes from the database or from the API.</summary>
public interface IAccountGateway
{
    Task<IReadOnlyList<AccountListRow>> ListAsync(string? query);
    Task<AccountEditDetails> GetDetailsAsync(int userId);
    Task<int> CreateAccountAsync(CreateAccountCommand command);
    Task UpdateAccountAsync(UpdateAccountCommand command);
    Task ResetPasswordAsync(int userId, string newPassword);
    Task DeleteAccountAsync(int userId);
    Task<IReadOnlyList<AccountRoleOption>> GetAssignableRolesAsync();
    Task<AccountEmployeeDetails> LookupEmployeeAsync(string employeeCode);
}

public static class AccountGateways
{
    private static readonly ApiAccountGateway FromApi = new();

    public static IAccountGateway Current =>
        ApiMode.IsEnabled ? FromApi : new DirectAccountGateway(App.Services.GetRequiredService<UserAccountManagementService>());
}

/// <summary>Direct mode: the Application service works on the database.</summary>
public sealed class DirectAccountGateway : IAccountGateway
{
    private readonly UserAccountManagementService _service;
    public DirectAccountGateway(UserAccountManagementService service) => _service = service;

    public Task<IReadOnlyList<AccountListRow>> ListAsync(string? query) => _service.ListAsync(query);
    public Task<AccountEditDetails> GetDetailsAsync(int userId) => _service.GetDetailsAsync(userId);
    public Task<int> CreateAccountAsync(CreateAccountCommand command) => _service.CreateAccountAsync(command);
    public Task UpdateAccountAsync(UpdateAccountCommand command) => _service.UpdateAccountAsync(command);
    public Task ResetPasswordAsync(int userId, string newPassword) => _service.ResetPasswordAsync(userId, newPassword);
    public Task DeleteAccountAsync(int userId) => _service.DeleteAccountAsync(userId);
    public Task<IReadOnlyList<AccountRoleOption>> GetAssignableRolesAsync() => _service.GetAssignableRolesAsync();
    public Task<AccountEmployeeDetails> LookupEmployeeAsync(string employeeCode) => _service.LookupEmployeeAsync(employeeCode);
}

/// <summary>
/// API mode. The server applies every rule (rank, own account, password strength, audit). Its answers are turned back into the same
/// exceptions the service throws, so the screens show exactly the messages they show in direct mode.
/// </summary>
public sealed class ApiAccountGateway : IAccountGateway
{
    private static readonly HashSet<string> AccountCodes = new()
    {
        AccountException.UserNameInvalid, AccountException.UserNameTaken, AccountException.WeakPassword, AccountException.PasswordMismatch,
        AccountException.EmployeeNotFound, AccountException.EmployeeInactive, AccountException.EmployeeHasAccount, AccountException.RoleRequired,
        AccountException.RoleNotAllowed, AccountException.RoleNotFound, AccountException.AccountNotFound, AccountException.CannotChangeOwnAccess,
        AccountException.CannotDeleteSelf, AccountException.HigherAccount, AccountException.PermissionNotFound, AccountException.CannotGrantPermission,
        AccountException.OverrideReasonRequired
    };

    private sealed record CreatedAccount(int Id);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (AccountCodes.Contains(ex.Code)) { throw new AccountException(ex.Code, ex.Message); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    private static Task RunVoid(Func<Task> call) => Run<object?>(async () => { await call().ConfigureAwait(false); return null; });

    public async Task<IReadOnlyList<AccountListRow>> ListAsync(string? query) =>
        await Run(() => ApiMode.Client.GetAsync<List<AccountListRow>>("api/accounts" + (string.IsNullOrWhiteSpace(query) ? "" : "?query=" + Uri.EscapeDataString(query.Trim()))))
            .ConfigureAwait(false) ?? new List<AccountListRow>();

    public async Task<AccountEditDetails> GetDetailsAsync(int userId) =>
        await Run(() => ApiMode.Client.GetAsync<AccountEditDetails>($"api/accounts/{userId}")).ConfigureAwait(false)
        ?? throw new AccountException(AccountException.AccountNotFound, "The account was not found.");

    public async Task<int> CreateAccountAsync(CreateAccountCommand command) =>
        (await Run(() => ApiMode.Client.PostAsync<CreatedAccount>("api/accounts", command)).ConfigureAwait(false))?.Id ?? 0;

    public Task UpdateAccountAsync(UpdateAccountCommand command) =>
        RunVoid(() => ApiMode.Client.PutAsync($"api/accounts/{command.UserId}", new { command.UserName, command.RoleName, command.IsActive }));

    public Task ResetPasswordAsync(int userId, string newPassword) =>
        RunVoid(() => ApiMode.Client.PostAsync($"api/accounts/{userId}/reset-password", new { newPassword }));

    public Task DeleteAccountAsync(int userId) => RunVoid(() => ApiMode.Client.DeleteAsync($"api/accounts/{userId}"));

    public async Task<IReadOnlyList<AccountRoleOption>> GetAssignableRolesAsync() =>
        await Run(() => ApiMode.Client.GetAsync<List<AccountRoleOption>>("api/accounts/assignable-roles")).ConfigureAwait(false) ?? new List<AccountRoleOption>();

    public async Task<AccountEmployeeDetails> LookupEmployeeAsync(string employeeCode) =>
        await Run(() => ApiMode.Client.GetAsync<AccountEmployeeDetails>($"api/accounts/employee/{Uri.EscapeDataString(employeeCode)}")).ConfigureAwait(false)
        ?? throw new AccountException(AccountException.EmployeeNotFound, "The employee was not found.");
}


