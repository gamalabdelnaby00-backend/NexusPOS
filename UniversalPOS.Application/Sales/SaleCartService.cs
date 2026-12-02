using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Sales;

/// <summary>A product as the sale screen lists it (what a cashier needs; no cost).</summary>
public sealed record PosProduct(int Id, string Code, string Name, string Barcode, decimal Price, int CategoryId, string? ImageKey, bool IsActive);

/// <summary>A category as the sale screen filters by.</summary>
public sealed record PosCategory(int Id, string Name);

/// <summary>
/// Changes the lines of a draft invoice: a new quantity, one line removed, all lines removed. These used to be done by the screen
/// directly on the invoice; they are here so the rule (draft only, permission) is the same for the desktop and the API.
/// Changing, removing and clearing all need Sales.ChangeQuantity (there is no separate remove permission).
/// </summary>
public sealed class SaleCartService
{
    private readonly ISaleRepository _sales;
    private readonly PermissionChecker? _permissions;
    private readonly IStockRepository? _stock;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly CurrentUserSession? _session;
    private readonly ICashShiftRepository? _shifts;
    private readonly BatchInventoryService? _batches;

    public SaleCartService(ISaleRepository sales, PermissionChecker? permissions = null, IStockRepository? stock = null,
        IUnitOfWork? unitOfWork = null, CurrentUserSession? session = null, ICashShiftRepository? shifts = null,
        BatchInventoryService? batches = null)
    {
        _sales = sales;
        _permissions = permissions;
        _stock = stock;
        _unitOfWork = unitOfWork;
        _session = session;
        _shifts = shifts;
        _batches = batches;
    }

    public async Task ChangeItemQuantityAsync(int saleId, int productId, decimal newQuantity)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.ChangeQuantity);
        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await LoadOwnDraftAsync(saleId);
            var item = sale.Items.FirstOrDefault(x => x.ProductId == productId) ?? throw new InvalidOperationException("The product is not on the invoice.");

            // Asking for more than before must still be covered by the stock; asking for less never needs a check.
            if (newQuantity > item.Quantity)
                await SaleGuard.EnsureStockAsync(_stock, productId, newQuantity, _batches);

            sale.ChangeItemQuantity(item, newQuantity);
            await _sales.UpdateAsync(sale);
        });
    }

    public async Task RemoveItemAsync(int saleId, int productId)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.ChangeQuantity);
        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await LoadOwnDraftAsync(saleId);
            var item = sale.Items.FirstOrDefault(x => x.ProductId == productId);
            if (item is null) return;
            sale.RemoveItem(item);
            await _sales.UpdateAsync(sale);
        });
    }

    public async Task ClearItemsAsync(int saleId)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.ChangeQuantity);
        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await LoadOwnDraftAsync(saleId);
            foreach (var item in sale.Items.ToList()) sale.RemoveItem(item);
            await _sales.UpdateAsync(sale);
        });
    }

    /// <summary>The invoice, only when it is the signed-in user's own draft from the open shift they are working in.</summary>
    private async Task<UniversalPOS.Domain.Entities.Sale> LoadOwnDraftAsync(int saleId)
    {
        var sale = await _sales.GetByIdAsync(saleId) ?? throw new InvalidOperationException("The invoice was not found.");
        SaleGuard.EnsureOwner(sale, _session);
        if (sale.Status != SaleReturnStatus.Draft)
            throw new InvalidOperationException("Cannot modify a sale that is not in Draft status.");
        await SaleGuard.EnsureShiftOpenAsync(sale, _shifts);
        return sale;
    }
}
