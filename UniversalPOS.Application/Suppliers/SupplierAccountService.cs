using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Suppliers;

/// <summary>
/// Supplier accounts. What the pharmacy owes a supplier is worked out from the documents themselves, never kept as a number that
/// could drift: received orders, minus approved returns, minus payments, plus money the supplier paid back. Payments (full or
/// partial) never exceed what is owed, are recorded once however many times the button is pressed, and a cash payment comes out of
/// the drawer of the user's open shift.
/// </summary>
public sealed class SupplierAccountService
{
    private readonly ISupplierAccountRepository _accounts;
    private readonly ICashShiftRepository _shifts;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly ICurrentBranch _branch;
    private readonly TimeProvider _time;

    public SupplierAccountService(ISupplierAccountRepository accounts, ICashShiftRepository shifts, IAuditLogRepository audit,
        IUnitOfWork unitOfWork, CurrentUserSession session, PermissionChecker permissions, ICurrentBranch branch, TimeProvider? time = null)
    {
        _accounts = accounts; _shifts = shifts; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions; _branch = branch; _time = time ?? TimeProvider.System;
    }

    public bool CanRegisterPayment => _permissions.HasPermission(PermissionCodes.SupplierPayments.Register);
    public bool CanRegisterRefund => _permissions.HasPermission(PermissionCodes.SupplierPayments.Refund);

    // ------------------------------------------------------------------ balances and statements

    public async Task<IReadOnlyList<SupplierBalanceRow>> GetBalancesAsync(string? term = null)
    {
        _permissions.DemandPermission(PermissionCodes.SupplierBalances.View);

        var suppliers = await _accounts.ListSuppliersAsync(term);
        var purchases = (await _accounts.GetReceivedPurchasesAsync(null)).ToLookup(p => p.SupplierId);
        var returns = (await _accounts.GetApprovedReturnsAsync(null)).ToLookup(r => r.SupplierId);
        var payments = (await _accounts.GetPaymentsAsync(null)).ToLookup(p => p.SupplierId);

        return suppliers.Select(s =>
        {
            decimal bought = purchases[s.Id].Sum(p => p.TotalAmount);
            decimal sentBack = returns[s.Id].Sum(r => r.TotalAmount);
            decimal paid = payments[s.Id].Where(p => p.Direction == SupplierPaymentDirection.Paid).Sum(p => p.Amount);
            decimal refunded = payments[s.Id].Where(p => p.Direction == SupplierPaymentDirection.Refunded).Sum(p => p.Amount);
            return new SupplierBalanceRow(s.Id, s.Name, s.Code, s.IsActive, bought, sentBack, paid, refunded, bought - sentBack - paid + refunded);
        }).ToList();
    }

    /// <summary>The supplier's received orders with what is still to pay on each, oldest first.</summary>
    public async Task<IReadOnlyList<OpenPurchase>> GetOpenPurchasesAsync(int supplierId)
    {
        _permissions.DemandPermission(PermissionCodes.SupplierBalances.View);
        return (await LoadAsync(supplierId)).Open();
    }

    public async Task<SupplierStatement> GetStatementAsync(int supplierId, DateTime? from = null, DateTime? to = null)
    {
        _permissions.DemandPermission(PermissionCodes.SupplierBalances.View);

        var supplier = await _accounts.GetSupplierAsync(supplierId) ?? throw new InvalidOperationException("Supplier not found.");
        var all = (await LoadAsync(supplierId)).Entries();

        DateTime? fromUtc = from?.Date;
        DateTime? toUtc = to?.Date.AddDays(1);   // the whole of the last day

        decimal opening = fromUtc is null ? 0m : all.Where(e => e.Date < fromUtc).Sum(e => e.Increase - e.Decrease);
        var inRange = all.Where(e => (fromUtc is null || e.Date >= fromUtc) && (toUtc is null || e.Date < toUtc)).ToList();

        decimal running = opening;
        var entries = new List<StatementEntry>();
        foreach (var e in inRange)
        {
            running += e.Increase - e.Decrease;
            entries.Add(new StatementEntry(e.Date, e.Type, e.Reference, e.Note, e.Increase, e.Decrease, running));
        }

        return new SupplierStatement(supplier.Id, supplier.Name, from, to, opening, entries,
            inRange.Where(e => e.Type == StatementEntryType.Purchase).Sum(e => e.Increase),
            inRange.Where(e => e.Type == StatementEntryType.Return).Sum(e => e.Decrease),
            inRange.Where(e => e.Type == StatementEntryType.Payment).Sum(e => e.Decrease),
            inRange.Where(e => e.Type == StatementEntryType.Refund).Sum(e => e.Increase),
            running);
    }

    // ------------------------------------------------------------------ payments

    /// <summary>Pays the supplier (the whole of what is owed, or part of it), on an order or on the account.</summary>
    public Task RegisterPaymentAsync(RegisterSupplierPaymentCommand command) =>
        RegisterAsync(command, SupplierPaymentDirection.Paid, PermissionCodes.SupplierPayments.Register);

    /// <summary>Records money the supplier paid back, which is only possible while the supplier owes the pharmacy.</summary>
    public Task RegisterRefundAsync(RegisterSupplierPaymentCommand command) =>
        RegisterAsync(command, SupplierPaymentDirection.Refunded, PermissionCodes.SupplierPayments.Refund);

    private async Task RegisterAsync(RegisterSupplierPaymentCommand c, SupplierPaymentDirection direction, string permission)
    {
        ArgumentNullException.ThrowIfNull(c);
        _permissions.DemandPermission(permission);
        if (!_session.IsAuthenticated || _session.UserId is null)
            throw new UnauthorizedAccessException("Sign in first.");
        int userId = _session.UserId.Value;

        if (c.OperationId == Guid.Empty)
            throw new InvalidOperationException("رقم العملية مطلوب.");
        if (c.Amount <= 0m || decimal.Round(c.Amount, 2) != c.Amount)
            throw new InvalidOperationException("المبلغ لازم يكون أكبر من صفر وحتى منزلتين عشريتين.");

        int branchId = _branch.BranchId ?? throw new InvalidOperationException("تعذر تحديد الفرع الحالي.");

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            // The same entry sent twice (a double click, a retry) is recorded once; the second call changes nothing.
            if (await _accounts.OperationExistsAsync(c.OperationId))
                return;

            var supplier = await _accounts.GetSupplierAsync(c.SupplierId) ?? throw new InvalidOperationException("Supplier not found.");
            var account = await LoadAsync(c.SupplierId);

            decimal remaining;
            if (c.PurchaseId is int purchaseId)
            {
                var open = account.AllPurchases().FirstOrDefault(p => p.PurchaseId == purchaseId)
                    ?? throw new InvalidOperationException("الطلب ده مش من الطلبات المستلمة للمورد.");
                remaining = open.Remaining;
            }
            else
            {
                remaining = account.Remaining();
            }

            // Paying: no more than is owed. Taking money back: no more than the supplier owes us.
            decimal limit = direction == SupplierPaymentDirection.Paid ? Math.Max(0m, remaining) : Math.Max(0m, -remaining);
            if (c.Amount > limit)
                throw new InvalidOperationException(direction == SupplierPaymentDirection.Paid
                    ? $"المبلغ أكبر من المتبقي للمورد ({limit:0.##})."
                    : $"المبلغ أكبر من المستحق على المورد للصيدلية ({limit:0.##}).");

            // Cash moves the drawer of the shift the user is working in; other methods do not.
            int? shiftId = null;
            if (c.Method == PaymentMethod.Cash)
            {
                var shift = await RequireOpenShiftAsync(userId);
                shiftId = shift.Id;

                // Cash cannot be paid out of a drawer that does not hold it: the shift could then never close (its expected cash
                // would be negative). The same rule as a cash refund to a customer.
                if (direction == SupplierPaymentDirection.Paid)
                {
                    decimal drawer = shift.OpeningFloat + await _shifts.GetNetCashMovementsAsync(shift.Id);
                    if (c.Amount > drawer)
                        throw new InvalidOperationException($"الدرج مفيهوش مبلغ كافي لدفعة نقدية (الموجود {drawer:0.##}).");
                }
            }

            var payment = new SupplierPayment(c.OperationId, supplier.Id, c.PurchaseId, direction, c.Amount, c.Method, branchId, userId,
                _time.GetUtcNow().UtcDateTime, shiftId, c.Notes);
            await _accounts.AddPaymentAsync(payment);

            if (shiftId is int sid)
            {
                bool paidOut = direction == SupplierPaymentDirection.Paid;
                await _shifts.AddCashMovementAsync(new CashMovement(sid, paidOut ? CashMovementType.CashOut : CashMovementType.CashIn, c.Amount,
                    increasesDrawer: !paidOut,
                    reason: (paidOut ? "دفعة لمورد: " : "استرداد من مورد: ") + supplier.Name,
                    createdByUserId: userId));
            }

            await _audit.AddAsync(new AuditLog(userId, paidOutAction(direction), nameof(SupplierPayment), c.OperationId.ToString(),
                $"supplier={supplier.Id}; purchase={c.PurchaseId}; amount={c.Amount}; method={c.Method}", null));

            await _accounts.SaveChangesAsync();
        });

        static string paidOutAction(SupplierPaymentDirection d) => d == SupplierPaymentDirection.Paid ? "Supplier.Payment" : "Supplier.Refund";
    }

    private async Task<CashShift> RequireOpenShiftAsync(int userId)
    {
        if (_session.CashShiftId is not int shiftId)
            throw new InvalidOperationException("افتح وردية الأول عشان تسجل دفعة نقدية.");

        var shift = await _shifts.GetByIdAsync(shiftId);
        if (shift is null || shift.Status != CashShiftStatus.Open)
            throw new InvalidOperationException("الوردية مقفولة. افتح وردية الأول عشان تسجل دفعة نقدية.");
        if (shift.UserId != userId)
            throw new InvalidOperationException("الوردية دي تخص مستخدم تاني.");

        return shift;
    }

    // ------------------------------------------------------------------ the account of one supplier, from its documents

    private async Task<Account> LoadAsync(int supplierId) => new(
        await _accounts.GetReceivedPurchasesAsync(supplierId),
        await _accounts.GetApprovedReturnsAsync(supplierId),
        await _accounts.GetPaymentsAsync(supplierId));

    private sealed record Line(DateTime Date, StatementEntryType Type, string Reference, string? Note, decimal Increase, decimal Decrease);

    private sealed class Account
    {
        private readonly IReadOnlyList<Purchase> _purchases;
        private readonly IReadOnlyList<PurchaseReturn> _returns;
        private readonly IReadOnlyList<SupplierPayment> _payments;

        public Account(IReadOnlyList<Purchase> purchases, IReadOnlyList<PurchaseReturn> returns, IReadOnlyList<SupplierPayment> payments)
        {
            _purchases = purchases; _returns = returns; _payments = payments;
        }

        public decimal Remaining() =>
            _purchases.Sum(p => p.TotalAmount) - _returns.Sum(r => r.TotalAmount)
            - _payments.Where(p => p.Direction == SupplierPaymentDirection.Paid).Sum(p => p.Amount)
            + _payments.Where(p => p.Direction == SupplierPaymentDirection.Refunded).Sum(p => p.Amount);

        /// <summary>Every received order with what is left on it (payments and returns of that order only).</summary>
        public IReadOnlyList<OpenPurchase> AllPurchases() => _purchases
            .OrderBy(p => p.ReceivedAtUtc ?? p.PurchaseDateUtc).ThenBy(p => p.Id)
            .Select(p =>
            {
                decimal returned = _returns.Where(r => r.PurchaseId == p.Id).Sum(r => r.TotalAmount);
                decimal paid = _payments.Where(x => x.PurchaseId == p.Id && x.Direction == SupplierPaymentDirection.Paid).Sum(x => x.Amount);
                decimal refunded = _payments.Where(x => x.PurchaseId == p.Id && x.Direction == SupplierPaymentDirection.Refunded).Sum(x => x.Amount);
                return new OpenPurchase(p.Id, p.OrderNumber ?? $"PO-{p.Id:D4}", p.ReceivedAtUtc ?? p.PurchaseDateUtc, p.TotalAmount, returned, paid - refunded,
                    p.TotalAmount - returned - paid + refunded);
            }).ToList();

        /// <summary>The orders that still have something to pay.</summary>
        public IReadOnlyList<OpenPurchase> Open() => AllPurchases().Where(p => p.Remaining > 0m).ToList();

        public List<Line> Entries()
        {
            var lines = new List<Line>();
            lines.AddRange(_purchases.Select(p => new Line(p.ReceivedAtUtc ?? p.PurchaseDateUtc, StatementEntryType.Purchase,
                p.OrderNumber ?? $"PO-{p.Id:D4}", p.SupplierInvoiceNumber, p.TotalAmount, 0m)));
            lines.AddRange(_returns.Select(r => new Line(r.ApprovedAtUtc ?? r.CreatedAtUtc, StatementEntryType.Return, r.ReturnNumber, r.Reason, 0m, r.TotalAmount)));
            lines.AddRange(_payments.Select(p => p.Direction == SupplierPaymentDirection.Paid
                ? new Line(p.PaidAtUtc, StatementEntryType.Payment, p.Method.ToString(), p.Notes, 0m, p.Amount)
                : new Line(p.PaidAtUtc, StatementEntryType.Refund, p.Method.ToString(), p.Notes, p.Amount, 0m)));
            return lines.OrderBy(l => l.Date).ToList();
        }
    }
}
