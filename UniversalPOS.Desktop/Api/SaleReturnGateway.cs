using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.SalesReturns;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the sale-return screen needs, from the database or from the API.</summary>
public interface ISaleReturnGateway
{
    bool CanCreate { get; }
    Task<ReturnContext> GetContextAsync();
    Task<ReturnLookupResult> FindSaleAsync(int saleId);
    Task<SaleReturnResult> ExecuteAsync(SaleReturnCommand command);
}

public static class SaleReturnGateways
{
    private static readonly ApiSaleReturnGateway FromApi = new();

    public static ISaleReturnGateway Current =>
        ApiMode.IsEnabled ? FromApi : new DirectSaleReturnGateway(App.Services.GetRequiredService<SaleReturnService>());
}

public sealed class DirectSaleReturnGateway : ISaleReturnGateway
{
    private readonly SaleReturnService _service;
    public DirectSaleReturnGateway(SaleReturnService service) => _service = service;

    public bool CanCreate => _service.CanCreate;
    public Task<ReturnContext> GetContextAsync() => _service.GetContextAsync();
    public Task<ReturnLookupResult> FindSaleAsync(int saleId) => _service.FindSaleAsync(saleId);
    public Task<SaleReturnResult> ExecuteAsync(SaleReturnCommand command) => _service.ExecuteAsync(command);
}

/// <summary>
/// API mode. The server checks the return window, the quantities, the refund limits, the drawer cash and the supervisor, and it
/// remembers the OperationId, so a repeated request never returns the goods twice. Its failures come back as <see cref="ReturnException"/>.
/// </summary>
public sealed class ApiSaleReturnGateway : ISaleReturnGateway
{
    private static readonly HashSet<string> Codes = typeof(ReturnException)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet();

    public bool CanCreate => App.Services.GetRequiredService<UniversalPOS.Application.Security.PermissionChecker>()
        .HasPermission(UniversalPOS.Application.Security.PermissionCodes.Returns.Create);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (Codes.Contains(ex.Code)) { throw new ReturnException(ex.Code, ex.Message, ex.Detail); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    public async Task<ReturnContext> GetContextAsync() =>
        await Run(() => ApiMode.Client.GetAsync<ReturnContext>("api/returns/context")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The server returned no context.");

    public async Task<ReturnLookupResult> FindSaleAsync(int saleId) =>
        await Run(() => ApiMode.Client.GetAsync<ReturnLookupResult>($"api/returns/lookup/{saleId}")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The invoice was not found.");

    public async Task<SaleReturnResult> ExecuteAsync(SaleReturnCommand command) =>
        await Run(() => ApiMode.Client.PostAsync<SaleReturnResult>("api/returns", new
        {
            command.SaleId,
            command.Reason,
            Lines = command.Lines.Select(l => new { l.SaleItemId, l.Quantity, l.Condition }).ToList(),
            command.RefundMethod,
            command.ExternalReference,
            command.OperationId,
            SupervisorUserName = command.Supervisor?.UserName,
            SupervisorPassword = command.Supervisor?.Password
        })).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The server returned no result.");
}
