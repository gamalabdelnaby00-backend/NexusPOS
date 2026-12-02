using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Security;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the stock-count screens need, whether the data comes from the database or from the API.</summary>
public interface IStockCountGateway
{
    bool CanCount { get; }
    bool CanApprove { get; }
    Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync();
    Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter? filter = null);
    Task<StartCountResult> StartAsync(string? notes = null);
    Task<StockCountDetails> GetAsync(int countId);
    Task SaveEntriesAsync(int countId, IReadOnlyList<StockCountEntry> entries);
    Task<ApproveCountResult> ApproveAsync(int countId, IReadOnlyList<StockCountEntry>? entries = null);
    Task CancelAsync(int countId);
}

public static class StockCountGateways
{
    private static readonly ApiStockCountGateway FromApi = new();

    public static IStockCountGateway Current =>
        ApiMode.IsEnabled ? FromApi : new DirectStockCountGateway(App.Services.GetRequiredService<StockCountService>());
}

public sealed class DirectStockCountGateway : IStockCountGateway
{
    private readonly StockCountService _service;
    public DirectStockCountGateway(StockCountService service) => _service = service;

    public bool CanCount => _service.CanCount;
    public bool CanApprove => _service.CanApprove;
    public Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync() => _service.ListBranchesAsync();
    public Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter? filter = null) => _service.ListAsync(filter);
    public Task<StartCountResult> StartAsync(string? notes = null) => _service.StartAsync(notes);
    public Task<StockCountDetails> GetAsync(int countId) => _service.GetAsync(countId);
    public Task SaveEntriesAsync(int countId, IReadOnlyList<StockCountEntry> entries) => _service.SaveEntriesAsync(countId, entries);
    public Task<ApproveCountResult> ApproveAsync(int countId, IReadOnlyList<StockCountEntry>? entries = null) => _service.ApproveAsync(countId, entries);
    public Task CancelAsync(int countId) => _service.CancelAsync(countId);
}

/// <summary>API mode: the server enforces who may count and approve and writes the stock adjustment; its rule failures come back as the same exception.</summary>
public sealed class ApiStockCountGateway : IStockCountGateway
{
    private static readonly HashSet<string> Codes = new()
    {
        StockCountException.NotOpen, StockCountException.NothingCounted, StockCountException.InvalidQuantity, StockCountException.UnitNotAllowed,
        StockCountException.ItemNotFound, StockCountException.NoBranch, StockCountException.NoProducts, StockCountException.BalanceTooLow
    };

    // The buttons follow the signed-in user's permissions (the session was filled from the server); the server checks them again.
    private static bool Has(string code) => App.Services.GetRequiredService<PermissionChecker>().HasPermission(code);
    public bool CanCount => Has(PermissionCodes.Inventory.CountStock);
    public bool CanApprove => Has(PermissionCodes.Inventory.ApproveCount);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (Codes.Contains(ex.Code)) { throw new StockCountException(ex.Code, ex.Message, ex.Detail); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    private static Task RunVoid(Func<Task> call) => Run<object?>(async () => { await call().ConfigureAwait(false); return null; });

    public async Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync() =>
        await Run(() => ApiMode.Client.GetAsync<List<StockBranchOption>>("api/stock-counts/branches")).ConfigureAwait(false) ?? new List<StockBranchOption>();

    public async Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter? filter = null) =>
        await Run(() => ApiMode.Client.GetAsync<List<StockCountRow>>("api/stock-counts" + (filter?.BranchId is int b ? $"?branchId={b}" : ""))).ConfigureAwait(false)
        ?? new List<StockCountRow>();

    public async Task<StartCountResult> StartAsync(string? notes = null) =>
        await Run(() => ApiMode.Client.PostAsync<StartCountResult>("api/stock-counts", new { notes })).ConfigureAwait(false)
        ?? new StartCountResult(false, 0, null, "The server returned no answer.");

    public async Task<StockCountDetails> GetAsync(int countId) =>
        await Run(() => ApiMode.Client.GetAsync<StockCountDetails>($"api/stock-counts/{countId}")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The stock count was not found.");

    public Task SaveEntriesAsync(int countId, IReadOnlyList<StockCountEntry> entries) =>
        RunVoid(() => ApiMode.Client.PutAsync($"api/stock-counts/{countId}/entries", entries));

    public async Task<ApproveCountResult> ApproveAsync(int countId, IReadOnlyList<StockCountEntry>? entries = null) =>
        await Run(() => ApiMode.Client.PostAsync<ApproveCountResult>($"api/stock-counts/{countId}/approve", new { entries })).ConfigureAwait(false)
        ?? new ApproveCountResult(0, 0m, 0m);

    public Task CancelAsync(int countId) => RunVoid(() => ApiMode.Client.PostAsync($"api/stock-counts/{countId}/cancel"));
}
