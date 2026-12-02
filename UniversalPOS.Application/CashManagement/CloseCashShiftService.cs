using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.CashManagement;

public sealed record CloseShiftResult(
    int ShiftId,
    decimal OpeningFloat,
    decimal ExpectedCash,
    decimal CountedCash,
    decimal Difference,
    CashShiftStatus Status);

/// <summary>
/// Closes a cash shift. Expected cash = opening float + cash sales - cash refunds (+/- other drawer movements).
/// A non-zero difference leaves the shift PendingApproval until an authorized user approves it.
/// </summary>
public sealed class CloseCashShiftService
{
    private readonly ICashShiftRepository _shifts;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly IShiftManagementRepository? _management;

    public CloseCashShiftService(
        ICashShiftRepository shifts,
        IAuditLogRepository audit,
        IUnitOfWork unitOfWork,
        CurrentUserSession session,
        PermissionChecker permissions,
        IShiftManagementRepository? management = null)
    {
        _management = management;
        _shifts = shifts;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _session = session;
        _permissions = permissions;
    }

    /// <summary>Preview of the cash the drawer should contain right now.</summary>
    public async Task<decimal> GetExpectedCashAsync(int shiftId)
    {
        var shift = await _shifts.GetByIdAsync(shiftId)
            ?? throw new InvalidOperationException("Shift was not found.");
        await DemandAccessAsync(shift);
        return shift.OpeningFloat + await _shifts.GetNetCashMovementsAsync(shiftId);
    }

    public async Task<CloseShiftResult> ExecuteAsync(int shiftId, decimal countedCash, string? notes = null)
    {
        if (!_session.IsAuthenticated || _session.UserId is null)
            throw new InvalidOperationException("A signed-in user is required.");
        if (shiftId <= 0)
            throw new ArgumentOutOfRangeException(nameof(shiftId));
        if (countedCash < 0m || decimal.Round(countedCash, 2) != countedCash)
            throw new ArgumentOutOfRangeException(nameof(countedCash),
                "Counted cash must be zero or greater with at most 2 decimal places.");

        int actorId = _session.UserId.Value;
        CloseShiftResult? result = null;

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var shift = await _shifts.GetByIdAsync(shiftId)
                ?? throw new InvalidOperationException("Shift was not found.");

            await DemandAccessAsync(shift);

            if (shift.Status != CashShiftStatus.Open)
                throw ServiceErrors.Create(ServiceErrors.ShiftNotOpen, "Only open shifts can be closed.");

            // This screen counts cash only. A shift that also sold or refunded with another method has to be settled method by method
            // on the shift close screen, otherwise those amounts would leave the shift without ever being compared.
            if (_management is not null)
            {
                var sales = await _management.GetSalesByMethodAsync(shiftId);
                var refunds = await _management.GetRefundsByMethodAsync(shiftId);
                bool unsettled = Enum.GetValues<PaymentMethod>().Where(m => m != PaymentMethod.Cash)
                    .Any(m => sales.GetValueOrDefault(m) - refunds.GetValueOrDefault(m) != 0m);
                if (unsettled)
                    throw new InvalidOperationException("الوردية فيها مبيعات بغير النقدي. اقفلها من شاشة الورديات عشان كل طريقة دفع تتسوّى لوحدها.");
            }

            decimal expected = shift.OpeningFloat + await _shifts.GetNetCashMovementsAsync(shiftId);
            if (expected < 0m)
                throw new InvalidOperationException("Expected cash cannot be negative; review the shift movements.");

            shift.RequestClose(expected, countedCash, notes);

            await _audit.AddAsync(new AuditLog(
                actorId,
                "Shift.Close",
                nameof(CashShift),
                shift.Id.ToString(),
                $"owner={shift.UserId}; expected={expected}; counted={countedCash}; difference={shift.Difference}; status={shift.Status}",
                null));

            result = new CloseShiftResult(shift.Id, shift.OpeningFloat, expected, countedCash,
                shift.Difference ?? 0m, shift.Status);
        });

        // The owner's session no longer has a usable shift once it is closed or pending approval.
        if (result is not null && _session.CashShiftId == shiftId)
            _session.ClearActiveShift();

        return result!;
    }

    private async Task DemandAccessAsync(CashShift shift)
    {
        int actorId = _session.UserId ?? throw new InvalidOperationException("A signed-in user is required.");

        if (shift.UserId == actorId)
        {
            _permissions.DemandPermission(PermissionCodes.Shifts.Close);
            return;
        }

        // Closing or viewing another user's shift needs an explicit permission, and only within the user's branches.
        _permissions.DemandPermission(PermissionCodes.Shifts.Reconcile);
        await ShiftBranchGuard.EnsureAsync(_management, _permissions, actorId, shift.Id);
    }
}
