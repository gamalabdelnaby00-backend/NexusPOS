using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.DTOs.Sales;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the sale screen needs, from the database or from the API.</summary>
public interface ISalesGateway
{
    Task<IReadOnlyList<PosProduct>> GetProductsAsync();
    Task<IReadOnlyDictionary<int, decimal>> GetStockAsync();
    Task<IReadOnlyList<PosCategory>> GetCategoriesAsync();
    Task<int> CreateSaleAsync();
    Task AddProductAsync(int saleId, string barcode, decimal quantity);
    Task ChangeItemQuantityAsync(int saleId, int productId, decimal newQuantity);
    Task RemoveItemAsync(int saleId, int productId);
    Task ClearItemsAsync(int saleId);
    Task<SaleDetailsDto> GetDetailsAsync(int saleId);
    Task ApplyConfiguredTaxAsync(int saleId);
    Task RegisterPaymentAsync(int saleId, decimal amount, PaymentMethod method, string? walletProvider = null);
    Task RegisterSplitPaymentAsync(int saleId, decimal firstAmount, PaymentMethod firstMethod, decimal secondAmount, PaymentMethod secondMethod,
        string? firstWalletProvider = null, string? secondWalletProvider = null);
    Task CompleteAsync(int saleId);
    Task CancelAsync(int saleId);
}

public static class SalesGateways
{
    private static readonly ApiSalesGateway FromApi = new();
    public static ISalesGateway Current => ApiMode.IsEnabled ? FromApi : new DirectSalesGateway();
}

/// <summary>Direct mode: the Application services work on the database, one fresh scope per call as before.</summary>
public sealed class DirectSalesGateway : ISalesGateway
{
    private static T Svc<T>() where T : notnull => App.Services.GetRequiredService<T>();

    public async Task<IReadOnlyList<PosProduct>> GetProductsAsync() =>
        (await Svc<GetProductsService>().ExecuteAsync()).Where(p => p.IsActive)
            .Select(p => new PosProduct(p.Id, p.Code, p.Name, p.Barcode, p.Price, p.CategoryId, p.ImageKey, p.IsActive)).ToList();

    public async Task<IReadOnlyDictionary<int, decimal>> GetStockAsync()
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.StockBalances.AsNoTracking().ToDictionaryAsync(b => b.ProductId, b => b.Quantity);
    }

    public async Task<IReadOnlyList<PosCategory>> GetCategoriesAsync()
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Categories.AsNoTracking().OrderBy(c => c.Name).Select(c => new PosCategory(c.Id, c.Name)).ToListAsync();
    }

    public Task<int> CreateSaleAsync() => Svc<CreateSaleService>().ExecuteAsync();
    public Task AddProductAsync(int saleId, string barcode, decimal quantity) => Svc<AddProductToSaleService>().ExecuteAsync(saleId, barcode, quantity);
    public Task ChangeItemQuantityAsync(int saleId, int productId, decimal newQuantity) => Svc<SaleCartService>().ChangeItemQuantityAsync(saleId, productId, newQuantity);
    public Task RemoveItemAsync(int saleId, int productId) => Svc<SaleCartService>().RemoveItemAsync(saleId, productId);
    public Task ClearItemsAsync(int saleId) => Svc<SaleCartService>().ClearItemsAsync(saleId);
    public Task<SaleDetailsDto> GetDetailsAsync(int saleId) => Svc<GetSaleDetailsService>().ExecuteAsync(saleId);
    public Task ApplyConfiguredTaxAsync(int saleId) => Svc<SaleAdjustmentService>().ApplyConfiguredTaxAsync(saleId);
    public Task RegisterPaymentAsync(int saleId, decimal amount, PaymentMethod method, string? walletProvider = null) =>
        Svc<RegisterPaymentService>().ExecuteAsync(saleId, amount, method, walletProvider);
    public Task RegisterSplitPaymentAsync(int saleId, decimal firstAmount, PaymentMethod firstMethod, decimal secondAmount, PaymentMethod secondMethod,
        string? firstWalletProvider = null, string? secondWalletProvider = null) =>
        Svc<RegisterPaymentService>().ExecuteSplitPaymentAsync(saleId, firstAmount, firstMethod, secondAmount, secondMethod, firstWalletProvider, secondWalletProvider);
    public Task CompleteAsync(int saleId) => Svc<CompleteSaleService>().ExecuteAsync(saleId);
    public Task CancelAsync(int saleId) => Svc<CancelSaleService>().ExecuteAsync(saleId);
}

/// <summary>
/// API mode. The server checks the permissions, the open shift, the stock and the totals; the desktop only shows the result. A rule
/// failure comes back as the exception the service throws (<see cref="InvalidOperationException"/>), so the screen reacts as in direct mode.
/// </summary>
public sealed class ApiSalesGateway : ISalesGateway
{
    private sealed record Created(int SaleId);
    private sealed record StockRow(int Id, decimal Quantity);
    private sealed record CategoryRow(int Id, string Name);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    private static Task RunVoid(Func<Task> call) => Run<object?>(async () => { await call().ConfigureAwait(false); return null; });

    public async Task<IReadOnlyList<PosProduct>> GetProductsAsync() =>
        await Run(() => ApiMode.Client.GetAsync<List<PosProduct>>("api/sales/pos-products")).ConfigureAwait(false) ?? new List<PosProduct>();

    public async Task<IReadOnlyDictionary<int, decimal>> GetStockAsync() =>
        (await Run(() => ApiMode.Client.GetAsync<List<StockRow>>("api/inventory/balances")).ConfigureAwait(false) ?? new List<StockRow>())
            .ToDictionary(r => r.Id, r => r.Quantity);

    public async Task<IReadOnlyList<PosCategory>> GetCategoriesAsync() =>
        (await Run(() => ApiMode.Client.GetAsync<List<CategoryRow>>("api/categories")).ConfigureAwait(false) ?? new List<CategoryRow>())
            .OrderBy(c => c.Name).Select(c => new PosCategory(c.Id, c.Name)).ToList();

    public async Task<int> CreateSaleAsync() =>
        (await Run(() => ApiMode.Client.PostAsync<Created>("api/sales")).ConfigureAwait(false))?.SaleId
        ?? throw new InvalidOperationException("The server returned no invoice.");

    public Task AddProductAsync(int saleId, string barcode, decimal quantity) =>
        RunVoid(() => ApiMode.Client.PostAsync($"api/sales/{saleId}/items", new { barcode, quantity }));

    public Task ChangeItemQuantityAsync(int saleId, int productId, decimal newQuantity) =>
        RunVoid(() => ApiMode.Client.PutAsync($"api/sales/{saleId}/items/{productId}", new { quantity = newQuantity }));

    public Task RemoveItemAsync(int saleId, int productId) => RunVoid(() => ApiMode.Client.DeleteAsync($"api/sales/{saleId}/items/{productId}"));
    public Task ClearItemsAsync(int saleId) => RunVoid(() => ApiMode.Client.DeleteAsync($"api/sales/{saleId}/items"));

    public async Task<SaleDetailsDto> GetDetailsAsync(int saleId) =>
        await Run(() => ApiMode.Client.GetAsync<SaleDetailsDto>($"api/sales/{saleId}")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The invoice was not found.");

    public Task ApplyConfiguredTaxAsync(int saleId) => RunVoid(() => ApiMode.Client.PostAsync($"api/sales/{saleId}/tax"));

    public Task RegisterPaymentAsync(int saleId, decimal amount, PaymentMethod method, string? walletProvider = null) =>
        RunVoid(() => ApiMode.Client.PostAsync($"api/sales/{saleId}/payments", new { amount, method, walletProvider }));

    public Task RegisterSplitPaymentAsync(int saleId, decimal firstAmount, PaymentMethod firstMethod, decimal secondAmount, PaymentMethod secondMethod,
        string? firstWalletProvider = null, string? secondWalletProvider = null) =>
        RunVoid(() => ApiMode.Client.PostAsync($"api/sales/{saleId}/split-payment",
            new { firstAmount, firstMethod, secondAmount, secondMethod, firstWalletProvider, secondWalletProvider }));

    public Task CompleteAsync(int saleId) => RunVoid(() => ApiMode.Client.PostAsync($"api/sales/{saleId}/complete"));
    public Task CancelAsync(int saleId) => RunVoid(() => ApiMode.Client.PostAsync($"api/sales/{saleId}/cancel"));
}
