using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Batches;

/// <summary>
/// Switches a product to batch stocking and shows its batches. Turning tracking on gives the stock the product already has an
/// "opening" batch with no expiry date in every branch that holds some, so the batches add up to the stock balance from the start.
/// </summary>
public sealed class BatchTrackingService
{
    private readonly IBatchRepository _batches;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;

    public BatchTrackingService(IBatchRepository batches, IAuditLogRepository audit, IUnitOfWork unitOfWork,
        CurrentUserSession session, PermissionChecker permissions)
    {
        _batches = batches; _audit = audit; _unitOfWork = unitOfWork; _session = session; _permissions = permissions;
    }

    public bool CanChangeTracking => _permissions.HasPermission(PermissionCodes.Products.Edit);

    public Task<IReadOnlyList<BatchProductRow>> ListProductsAsync(string? term)
    {
        _permissions.DemandPermission(PermissionCodes.Inventory.ViewBalances);
        return _batches.ListProductsAsync(term);
    }

    public Task<IReadOnlyList<BatchRow>> ListBatchesAsync(int productId)
    {
        _permissions.DemandPermission(PermissionCodes.Inventory.ViewBalances);
        return _batches.ListBatchesAsync(productId);
    }

    public async Task SetTrackingAsync(int productId, bool enabled)
    {
        _permissions.DemandPermission(PermissionCodes.Products.Edit);
        if (!_session.IsAuthenticated || _session.UserId is null)
            throw new UnauthorizedAccessException("Sign in first.");
        int userId = _session.UserId.Value;

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var product = await _batches.GetProductAsync(productId)
                ?? throw new InvalidOperationException("Product not found.");

            if (product.TracksBatches == enabled)
                return;

            if (enabled)
                await TurnOnAsync(product);
            else
            {
                // Batch stock that is left would stop adding up to the balance once sales ignore the batches.
                if (await _batches.GetBatchedQuantityAllBranchesAsync(productId) > 0m)
                    throw new InvalidOperationException("لا يمكن إيقاف نظام التشغيلات طالما التشغيلات لسه فيها كمية.");
                product.SetBatchTracking(false);
            }

            await _batches.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "Product.BatchTracking", nameof(Product), product.Id.ToString(),
                enabled ? "Batch tracking turned on" : "Batch tracking turned off", null));
        });
    }

    private async Task TurnOnAsync(Product product)
    {
        product.SetBatchTracking(true);

        var balances = (await _batches.GetBalancesAllBranchesAsync(product.Id)).Where(b => b.Quantity > 0m).ToList();
        if (balances.Count == 0)
            return;

        var opening = await _batches.FindBatchAsync(product.Id, ProductBatch.OpeningBatchNumber);
        if (opening is null)
        {
            opening = new ProductBatch(product.Id, ProductBatch.OpeningBatchNumber, null, null, product.CostPrice, isOpening: true);
            await _batches.AddBatchAsync(opening);
            await _batches.SaveChangesAsync();   // the stock rows need the batch's id
        }

        foreach (var balance in balances)
        {
            var existing = await _batches.GetBatchStockAsync(balance.BranchId, opening.Id);
            if (existing is null)
                await _batches.AddStockAsync(new BatchStock(balance.BranchId, opening.Id, balance.Quantity));
            else if (existing.Quantity == 0m)
                existing.Increase(balance.Quantity);   // tracking was on before and the opening batch ran out
            else
                throw new InvalidOperationException("The opening batch still holds stock; its quantity cannot be set again.");
        }
    }
}
