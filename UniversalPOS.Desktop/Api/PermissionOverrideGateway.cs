using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the personal-permissions screen needs, from the database or from the API.</summary>
public interface IPermissionOverrideGateway
{
    Task<UserAccessDetails> GetAsync(int userId);
    Task<int> SaveAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes);
}

public static class PermissionOverrideGateways
{
    private static readonly ApiPermissionOverrideGateway FromApi = new();

    public static IPermissionOverrideGateway Current =>
        ApiMode.IsEnabled ? FromApi : new DirectPermissionOverrideGateway(App.Services.GetRequiredService<PermissionOverrideService>());
}

public sealed class DirectPermissionOverrideGateway : IPermissionOverrideGateway
{
    private readonly PermissionOverrideService _service;
    public DirectPermissionOverrideGateway(PermissionOverrideService service) => _service = service;

    public Task<UserAccessDetails> GetAsync(int userId) => _service.GetAsync(userId);
    public Task<int> SaveAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes) => _service.SaveAsync(userId, changes);
}

/// <summary>API mode: the server decides who may change whose permissions (own level, held permissions, reasons) and writes the audit entry.</summary>
public sealed class ApiPermissionOverrideGateway : IPermissionOverrideGateway
{
    private static readonly HashSet<string> Codes = typeof(AccountException)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet();

    private sealed record SavedAnswer(int Saved);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (Codes.Contains(ex.Code)) { throw new AccountException(ex.Code, ex.Message); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    public async Task<UserAccessDetails> GetAsync(int userId) =>
        await Run(() => ApiMode.Client.GetAsync<UserAccessDetails>($"api/accounts/{userId}/access")).ConfigureAwait(false)
        ?? throw new AccountException(AccountException.AccountNotFound, "The account was not found.");

    public async Task<int> SaveAsync(int userId, IReadOnlyList<PermissionOverrideChange> changes) =>
        (await Run(() => ApiMode.Client.PutAsync<SavedAnswer>($"api/accounts/{userId}/access", new { changes })).ConfigureAwait(false))?.Saved ?? 0;
}
