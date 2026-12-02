using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.SalesReturns;

/// <summary>
/// Sale returns with the rules of the shop: the invoice must be at most 48 hours old (exact hours, checked here, not in the
/// screen); the return belongs to the open shift of the employee who takes it, and the original shift is only a reference that is
/// never reopened or changed; every refund goes back to the payment method it was paid with unless a supervisor approves another
/// one; cash is refunded only if the drawer holds it; only resellable goods return to the stock; and the same confirmation can
/// never return the goods twice. All of it happens in one transaction.
/// </summary>
public sealed class SaleReturnService
{
    private readonly IReturnManagementRepository _management;
    private readonly ISaleReturnRepository _returns;
    private readonly IStockRepository _stock;
    private readonly ICashShiftRepository _shifts;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;
    private readonly ISupervisorAuthorizer? _supervisors;

    private readonly UniversalPOS.Application.Batches.BatchInventoryService? _batches;

    public SaleReturnService(IReturnManagementRepository management, ISaleReturnRepository returns, IStockRepository stock,
        ICashShiftRepository shifts, IAuditLogRepository audit, IUnitOfWork unitOfWork, CurrentUserSession session,
        PermissionChecker permissions, TimeProvider? time = null, ISupervisorAuthorizer? supervisors = null,
        UniversalPOS.Application.Batches.BatchInventoryService? batches = null)
    {
        _supervisors = supervisors;
        _batches = batches;
        _management = management; _returns = returns; _stock = stock; _shifts = shifts; _audit = audit;
        _unitOfWork = unitOfWork; _session = session; _permissions = permissions; _time = time ?? TimeProvider.System;
    }

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    private int RequireUser() => _session.UserId ?? throw new UnauthorizedAccessException("Sign in first.");

    public bool CanCreate => _permissions.HasPermission(PermissionCodes.Returns.Create);

    private void RequireView()
    {
        RequireUser();
        if (!_permissions.HasPermission(PermissionCodes.Returns.View) && !_permissions.HasPermission(PermissionCodes.Returns.Create))
            throw new UnauthorizedAccessException("Permission denied: " + PermissionCodes.Returns.View);
    }

    // ------------------------------------------------------------------ the screen's data

    /// <summary>The employee, branch and open shift of the signed-in user (shown at the top of the return screen).</summary>
    public async Task<ReturnContext> GetContextAsync()
    {
        RequireView();
        int userId = _session.UserId!.Value;
        var info = await _management.GetUserBranchAsync(userId);
        int? shiftId = _session.CashShiftId;
        string? shiftNumber = shiftId is int id ? await _management.GetShiftNumberAsync(id) : null;
        return new ReturnContext(userId, info?.EmployeeCode ?? "-", info?.EmployeeName ?? _session.DisplayName ?? "-",
            info?.BranchId, info?.BranchName ?? string.Empty, shiftId, shiftNumber);
    }

    /// <summary>Finds an invoice and says how old it is and what each payment method can still give back.</summary>
    public async Task<ReturnLookupResult> FindSaleAsync(int saleId)
    {
        RequireView();
        var sale = await _management.GetSaleForReturnAsync(saleId)
            ?? throw new ReturnException(ReturnException.SaleNotFound, "The invoice was not found.");

        double hours = ReturnPolicy.HoursSince(sale.SoldAtUtc, UtcNow);
        return new ReturnLookupResult(sale, hours, hours <= ReturnPolicy.ReturnWindowHours, RefundableByMethod(sale));
    }

    private static IReadOnlyDictionary<PaymentMethod, decimal> RefundableByMethod(ReturnableSale sale) =>
        sale.PaidByMethod.ToDictionary(
            p => p.Key,
            p => Math.Max(0m, p.Value - (sale.RefundedByMethod.TryGetValue(p.Key, out var refunded) ? refunded : 0m)));

    // ------------------------------------------------------------------ the return

    public async Task<SaleReturnResult> ExecuteAsync(SaleReturnCommand command)
    {
        int userId = RequireUser();
        _permissions.DemandPermission(PermissionCodes.Returns.Create);
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.Reason))
            throw new ReturnException(ReturnException.ReasonRequired, "The return reason is required.");
        if (command.Lines is null || command.Lines.Count == 0)
            throw new ReturnException(ReturnException.NothingSelected, "Select at least one product.");
        if (command.OperationId == Guid.Empty)
            throw new ArgumentException("An operation id is required.", nameof(command));
        if (command.ExternalReference?.Length > 200)
            throw new ArgumentException("The reference cannot exceed 200 characters.", nameof(command));
        if (command.Lines.GroupBy(l => l.SaleItemId).Any(g => g.Count() > 1))
            throw new ReturnException(ReturnException.InvalidQuantity, "The same product line cannot be returned twice in one return.");
        if (command.Lines.Any(l => l.Quantity <= 0m || decimal.Round(l.Quantity, 3) != l.Quantity))
            throw new ReturnException(ReturnException.InvalidQuantity, "Return quantities must be positive with at most 3 decimals.");
        if (command.RefundMethod is PaymentMethod requested && !Enum.IsDefined(requested))
            throw new ArgumentException("Invalid refund method.", nameof(command));

        int shiftId = _session.CashShiftId
            ?? throw new ReturnException(ReturnException.NoOpenShift, "A return needs an open shift.");

        // A supervisor who stands next to the cashier can approve what the cashier may not do alone. His login is checked here, by the
        // server, before anything is written; it is used (and recorded) only when the return really needs an approval.
        bool hasApprove = _permissions.HasPermission(PermissionCodes.Returns.Approve);
        SupervisorIdentity? supervisor = null;
        if (command.Supervisor is not null && !hasApprove)
        {
            supervisor = _supervisors is null ? null
                : await _supervisors.AuthorizeAsync(command.Supervisor.UserName, command.Supervisor.Password, PermissionCodes.Returns.Approve, userId);
            if (supervisor is null)
                throw new ReturnException(ReturnException.SupervisorInvalid, "The supervisor's login is not valid, or he cannot approve returns.");
        }
        bool approvalUsed = false;
        var approvalReasons = new List<string>();

        SaleReturnResult? result = null;
        try
        {
            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                // the same confirmation again (double click, repeated request): answer with the first result, change nothing
                var existing = await _management.FindByOperationAsync(command.OperationId);
                if (existing is not null)
                {
                    result = existing with { AlreadyProcessed = true };
                    return;
                }

                var shift = await _returns.GetCashShiftAsync(shiftId);
                if (shift is null || shift.Status != CashShiftStatus.Open || shift.UserId != userId)
                    throw new ReturnException(ReturnException.ShiftNotOpen, "The current user's shift is not open.");

                var sale = await _management.GetSaleForReturnAsync(command.SaleId)
                    ?? throw new ReturnException(ReturnException.SaleNotFound, "The invoice was not found.");
                if (sale.Status != SaleReturnStatus.Completed)
                    throw new ReturnException(ReturnException.SaleNotCompleted, "Only completed invoices can be returned.");

                DateTime now = UtcNow;
                double hours = ReturnPolicy.HoursSince(sale.SoldAtUtc, now);
                if (hours > ReturnPolicy.ReturnWindowHours)
                    throw new ReturnException(ReturnException.WindowExpired, "The 48-hour return period has ended.", hours.ToString("0.#"));

                // an invoice of another branch needs a supervisor
                var userBranch = await _management.GetUserBranchAsync(userId);
                int? branchId = shift.BranchId ?? userBranch?.BranchId;
                if (branchId.HasValue && sale.BranchId.HasValue && branchId != sale.BranchId)
                {
                    if (!hasApprove && supervisor is null)
                        throw new ReturnException(ReturnException.CrossBranch, "This invoice belongs to another branch.");
                    if (!hasApprove) { approvalUsed = true; approvalReasons.Add("another branch"); }
                }

                var lines = sale.Lines.ToDictionary(l => l.SaleItemId);
                var saleReturn = new SaleReturn(command.SaleId, userId, command.Reason);
                foreach (var request in command.Lines)
                {
                    if (!lines.TryGetValue(request.SaleItemId, out var line))
                        throw new ReturnException(ReturnException.NothingSelected, $"Item {request.SaleItemId} does not belong to the invoice.");
                    if (request.Quantity > line.Remaining)
                        throw new ReturnException(ReturnException.QuantityExceeded, "The quantity is more than what can still be returned.", line.Name);

                    // always the price of the invoice, never today's price
                    saleReturn.AddItem(new SaleReturnItem(line.SaleItemId, line.ProductId, request.Quantity, line.UnitPrice, request.Condition));
                }

                decimal total = decimal.Round(saleReturn.TotalRefund, 2, MidpointRounding.AwayFromZero);
                if (total <= 0m)
                    throw new ReturnException(ReturnException.NothingSelected, "The refund amount must be greater than zero.");
                if (sale.RefundedByMethod.Values.Sum() + total > sale.PaidAmount)
                    throw new ReturnException(ReturnException.RefundExceedsPaid, "The refunds cannot exceed what was paid for the invoice.");

                var (refunds, differs) = ReturnPolicy.Allocate(total, RefundableByMethod(sale), command.RefundMethod);
                if (differs)
                {
                    if (!hasApprove && supervisor is null)
                        throw new ReturnException(ReturnException.MethodNeedsApproval, "Refunding with another payment method needs a supervisor.");
                    if (!hasApprove) { approvalUsed = true; approvalReasons.Add("different refund method"); }
                }

                // cash leaves today's drawer: it must be there
                decimal cash = refunds.Where(r => r.Method == PaymentMethod.Cash).Sum(r => r.Amount);
                if (cash > 0m)
                {
                    decimal drawer = shift.OpeningFloat + await _shifts.GetNetCashMovementsAsync(shiftId);
                    if (cash > drawer)
                        throw new ReturnException(ReturnException.DrawerTooLow, "The drawer does not hold enough cash for this refund.", drawer.ToString("0.00"));
                }

                int year = _time.GetLocalNow().Year;
                int sequence = await _management.NextSequenceAsync($"Return-{year}");
                string number = $"RET-{year}-{sequence:D6}";
                saleReturn.SetContext(number, branchId, shiftId, sale.OriginalCashShiftId, sale.CashierUserId, command.OperationId, differs);
                if (approvalUsed) saleReturn.SetApprover(supervisor!.UserId);

                await _returns.AddAsync(saleReturn);
                await _returns.SaveChangesAsync();

                // only resellable goods go back to the stock; damaged and expired ones do not
                foreach (var item in saleReturn.Items.Where(i => i.Condition == ReturnItemCondition.Resellable))
                {
                    var balance = await _stock.GetBalanceAsync(item.ProductId);
                    if (balance is null)
                    {
                        balance = new StockBalance(item.ProductId, 0m);
                        balance.Increase(item.Quantity);
                        await _stock.AddBalanceAsync(balance);
                    }
                    else
                    {
                        balance.Increase(item.Quantity);
                        await _stock.UpdateBalanceAsync(balance);
                    }

                    // a batch-stocked product goes back into the batches the sale took it from; one movement per batch
                    var parts = _batches is not null && await _batches.IsTrackedAsync(item.ProductId)
                        ? await _batches.RestoreForReturnAsync(item.SaleItemId, item.Quantity)
                        : new[] { new UniversalPOS.Application.Batches.StockPart(null, item.Quantity) };

                    foreach (var part in parts)
                    {
                        var returnMovement = new StockMovement(item.ProductId, StockMovementType.CustomerReturn, part.Quantity,
                            "SaleReturn", saleReturn.Id.ToString(), $"Customer return {number}", userId);
                        if (part.BatchId is int batchId)
                            returnMovement.LinkBatch(batchId);
                        await _stock.AddMovementAsync(returnMovement);
                    }
                }

                saleReturn.Complete();

                // one refund line per method, every one of them on the shift of the employee who took the return
                foreach (var refund in refunds)
                {
                    await _returns.AddPaymentAsync(new SaleReturnPayment(saleReturn.Id, userId, refund.Method, refund.Amount, shiftId,
                        originalPaymentId: null, externalReference: command.ExternalReference));

                    if (refund.Method == PaymentMethod.Cash)
                        await _returns.AddCashMovementAsync(new CashMovement(shiftId, CashMovementType.CashRefund, refund.Amount,
                            increasesDrawer: false, reason: $"Refund for return {number}", createdByUserId: userId));
                }

                await _returns.SaveChangesAsync();
                await _stock.SaveChangesAsync();

                await _audit.AddAsync(new AuditLog(userId, "SaleReturn.Create", nameof(SaleReturn), saleReturn.Id.ToString(),
                    $"number={number}; sale={command.SaleId}; total={total}; shift={shiftId}; originalShift={sale.OriginalCashShiftId}; originalCashier={sale.CashierUserId}; differs={differs}" +
                    (approvalUsed ? $"; approvedBy={supervisor!.UserId} ({string.Join(", ", approvalReasons)})" : string.Empty), null));

                result = new SaleReturnResult(saleReturn.Id, number, total, refunds.ToList(), differs, false, now, approvalUsed ? supervisor!.DisplayName : null);
            });
        }
        catch (Exception ex) when (ex.GetType().Name is "DbUpdateException" or "DbUpdateConcurrencyException")
        {
            // two identical confirmations reached the database together: the unique operation id let only one through
            var winner = await _management.FindByOperationAsync(command.OperationId);
            if (winner is null) throw;
            return winner with { AlreadyProcessed = true };
        }

        return result!;
    }
}
