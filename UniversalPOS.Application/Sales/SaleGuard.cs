using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Sales;

/// <summary>
/// The checks every operation on an existing sale shares, so they are enforced in the services and not only on the screen:
/// the sale must be the signed-in user's own, made in the shift that is active now (which also fixes the terminal and the
/// branch), and that shift must still be open.
/// </summary>
internal static class SaleGuard
{
    /// <summary>
    /// A sale can only be handled by the user who made it. A sale made in a shift can only be handled from that same shift
    /// (<paramref name="requireActiveShift"/>), except for cleaning up one's own draft after the shift has gone.
    /// Without a session (the older call sites and unit tests) nothing is checked here.
    /// </summary>
    public static void EnsureOwner(Sale sale, CurrentUserSession? session, bool requireActiveShift = true)
    {
        if (session is null) return;

        if (!session.IsAuthenticated || session.UserId is null)
            throw ServiceErrors.Create(ServiceErrors.PermissionDenied, "A signed-in user is required.");

        if (sale.UserId != session.UserId)
            throw ServiceErrors.Create(ServiceErrors.ShiftNotOwned, "This sale belongs to another user.");

        if (requireActiveShift && sale.CashShiftId is not null && session.CashShiftId != sale.CashShiftId)
            throw ServiceErrors.Create(ServiceErrors.ShiftNotOwned, "This sale belongs to a different cash shift.");
    }

    /// <summary>A sale made in a shift can only be changed or paid while that shift is open and belongs to the seller.</summary>
    public static async Task EnsureShiftOpenAsync(Sale sale, ICashShiftRepository? shifts)
    {
        if (shifts is null || sale.CashShiftId is null) return;

        var shift = await shifts.GetByIdAsync(sale.CashShiftId.Value);

        if (shift is null || shift.Status != CashShiftStatus.Open)
            throw ServiceErrors.Create(ServiceErrors.ShiftNotOpen, "The cash shift is not open.");

        if (shift.UserId != sale.UserId)
            throw ServiceErrors.Create(ServiceErrors.ShiftNotOwned, "The cash shift belongs to a different user.");
    }

    /// <summary>Runs the work in one database transaction when a unit of work is available.</summary>
    public static Task RunAsync(IUnitOfWork? unitOfWork, Func<Task> work) =>
        unitOfWork is null ? work() : unitOfWork.ExecuteInTransactionAsync(work);

    /// <summary>The quantity that can still be sold: what the stock holds (nothing when the product has no stock record).</summary>
    public static async Task EnsureStockAsync(IStockRepository? stock, int productId, decimal requiredQuantity,
        BatchInventoryService? batches = null)
    {
        if (stock is null) return;

        var balance = await stock.GetBalanceAsync(productId);
        decimal available = balance?.Quantity ?? 0m;

        if (requiredQuantity > available)
            throw ServiceErrors.Create(ServiceErrors.InsufficientStock,
                $"Insufficient stock for product {productId}. Available: {available}, Required: {requiredQuantity}.");

        // A product stocked by batch can only sell what has not expired.
        if (batches is not null)
            await batches.EnsureSellableAsync(productId, requiredQuantity);
    }
}
