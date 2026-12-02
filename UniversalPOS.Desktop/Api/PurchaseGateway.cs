using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Purchasing;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the purchasing screens need (orders and the approval analysis), from the database or from the API.</summary>
public interface IPurchaseGateway
{
    Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term);
    Task<PurchaseUserContext> GetCreatorContextAsync();
    Task<PurchaseProductLookup> FindProductAsync(string codeOrBarcode);
    Task<PurchaseOrderResult> CreateAsync(CreatePurchaseOrderRequest request);
    Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter? filter = null);
    Task<PurchaseOrderDetails> GetDetailsAsync(int purchaseId);
    Task UpdateItemQuantityAsync(int purchaseId, int itemId, decimal quantity);
    Task RemoveItemAsync(int purchaseId, int itemId);
    Task ApproveAsync(int purchaseId);
    Task RejectAsync(int purchaseId, string? reason);
    Task CancelAsync(int purchaseId);
    Task ReceiveAsync(int purchaseId);
    /// <summary>Receives the order with the batches of its batch-stocked lines.</summary>
    Task ReceiveAsync(int purchaseId, IReadOnlyList<ReceivedBatchLine>? batches);
    Task<PurchaseAnalysis> AnalyzeAsync(int purchaseId, int periodDays = 90);
}

public static class PurchaseGateways
{
    private static readonly ApiPurchaseGateway FromApi = new();

    public static IPurchaseGateway Current => ApiMode.IsEnabled
        ? FromApi
        : new DirectPurchaseGateway(App.Services.GetRequiredService<PurchaseOrderService>(), App.Services.GetRequiredService<PurchaseAnalysisService>());
}

public sealed class DirectPurchaseGateway : IPurchaseGateway
{
    private readonly PurchaseOrderService _orders;
    private readonly PurchaseAnalysisService _analysis;
    public DirectPurchaseGateway(PurchaseOrderService orders, PurchaseAnalysisService analysis) { _orders = orders; _analysis = analysis; }

    public Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term) => _orders.SearchSuppliersAsync(term);
    public Task<PurchaseUserContext> GetCreatorContextAsync() => _orders.GetCreatorContextAsync();
    public Task<PurchaseProductLookup> FindProductAsync(string codeOrBarcode) => _orders.FindProductAsync(codeOrBarcode);
    public Task<PurchaseOrderResult> CreateAsync(CreatePurchaseOrderRequest request) => _orders.CreateAsync(request);
    public Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter? filter = null) => _orders.ListAsync(filter);
    public Task<PurchaseOrderDetails> GetDetailsAsync(int purchaseId) => _orders.GetDetailsAsync(purchaseId);
    public Task UpdateItemQuantityAsync(int purchaseId, int itemId, decimal quantity) => _orders.UpdateItemQuantityAsync(purchaseId, itemId, quantity);
    public Task RemoveItemAsync(int purchaseId, int itemId) => _orders.RemoveItemAsync(purchaseId, itemId);
    public Task ApproveAsync(int purchaseId) => _orders.ApproveAsync(purchaseId);
    public Task RejectAsync(int purchaseId, string? reason) => _orders.RejectAsync(purchaseId, reason);
    public Task CancelAsync(int purchaseId) => _orders.CancelAsync(purchaseId);
    public Task ReceiveAsync(int purchaseId) => _orders.ReceiveAsync(purchaseId);
    public Task ReceiveAsync(int purchaseId, IReadOnlyList<ReceivedBatchLine>? batches) => _orders.ReceiveAsync(purchaseId, batches);
    public Task<PurchaseAnalysis> AnalyzeAsync(int purchaseId, int periodDays = 90) => _analysis.AnalyzeAsync(purchaseId, periodDays);
}

/// <summary>
/// API mode. The server applies the permissions, the approval flow, the stock receipt and the audit. Its rule failures come back as
/// the exceptions the service throws (an edit clash as <see cref="ConcurrencyConflictException"/>), so the screens react exactly as in direct mode.
/// </summary>
public sealed class ApiPurchaseGateway : IPurchaseGateway
{
    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (ex.Code == "Concurrency") { throw new ConcurrencyConflictException(ex); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    private static Task RunVoid(Func<Task> call) => Run<object?>(async () => { await call().ConfigureAwait(false); return null; });

    public async Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term) =>
        await Run(() => ApiMode.Client.GetAsync<List<SupplierOption>>("api/purchases/suppliers" + (string.IsNullOrWhiteSpace(term) ? "" : "?term=" + Uri.EscapeDataString(term.Trim())))).ConfigureAwait(false)
        ?? new List<SupplierOption>();

    public async Task<PurchaseUserContext> GetCreatorContextAsync() =>
        await Run(() => ApiMode.Client.GetAsync<PurchaseUserContext>("api/purchases/creator-context")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The server returned no user.");

    public async Task<PurchaseProductLookup> FindProductAsync(string codeOrBarcode) =>
        await Run(() => ApiMode.Client.GetAsync<PurchaseProductLookup>("api/purchases/find-product?code=" + Uri.EscapeDataString(codeOrBarcode))).ConfigureAwait(false)
        ?? new PurchaseProductLookup(null, null);

    public async Task<PurchaseOrderResult> CreateAsync(CreatePurchaseOrderRequest request) =>
        await Run(() => ApiMode.Client.PostAsync<PurchaseOrderResult>("api/purchases", request)).ConfigureAwait(false)
        ?? new PurchaseOrderResult();

    public async Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter? filter = null)
    {
        var query = new List<string>();
        if (filter?.SupplierId is int supplier) query.Add($"supplierId={supplier}");
        if (filter?.BranchId is int branch) query.Add($"branchId={branch}");
        if (filter?.Status is { } status) query.Add($"status={status}");
        if (!string.IsNullOrWhiteSpace(filter?.Search)) query.Add("search=" + Uri.EscapeDataString(filter!.Search!.Trim()));
        if (filter?.CreatedByUserId is int by) query.Add($"createdByUserId={by}");
        string path = "api/purchases" + (query.Count == 0 ? "" : "?" + string.Join("&", query));
        return await Run(() => ApiMode.Client.GetAsync<List<PurchaseOrderRow>>(path)).ConfigureAwait(false) ?? new List<PurchaseOrderRow>();
    }

    public async Task<PurchaseOrderDetails> GetDetailsAsync(int purchaseId) =>
        await Run(() => ApiMode.Client.GetAsync<PurchaseOrderDetails>($"api/purchases/{purchaseId}")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The purchase order was not found.");

    public Task UpdateItemQuantityAsync(int purchaseId, int itemId, decimal quantity) =>
        RunVoid(() => ApiMode.Client.PutAsync($"api/purchases/{purchaseId}/items/{itemId}", new { quantity }));

    public Task RemoveItemAsync(int purchaseId, int itemId) => RunVoid(() => ApiMode.Client.DeleteAsync($"api/purchases/{purchaseId}/items/{itemId}"));
    public Task ApproveAsync(int purchaseId) => RunVoid(() => ApiMode.Client.PostAsync($"api/purchases/{purchaseId}/approve"));
    public Task RejectAsync(int purchaseId, string? reason) => RunVoid(() => ApiMode.Client.PostAsync($"api/purchases/{purchaseId}/reject", new { reason }));
    public Task CancelAsync(int purchaseId) => RunVoid(() => ApiMode.Client.PostAsync($"api/purchases/{purchaseId}/cancel"));
    public Task ReceiveAsync(int purchaseId) => RunVoid(() => ApiMode.Client.PostAsync($"api/purchases/{purchaseId}/receive"));
    public Task ReceiveAsync(int purchaseId, IReadOnlyList<ReceivedBatchLine>? batches) =>
        RunVoid(() => ApiMode.Client.PostAsync($"api/purchases/{purchaseId}/receive", new { batches }));

    public async Task<PurchaseAnalysis> AnalyzeAsync(int purchaseId, int periodDays = 90) =>
        await Run(() => ApiMode.Client.GetAsync<PurchaseAnalysis>($"api/purchases/{purchaseId}/analysis?days={periodDays}")).ConfigureAwait(false)
        ?? new PurchaseAnalysis();
}
