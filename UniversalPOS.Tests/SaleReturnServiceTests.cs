using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.SalesReturns;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

public class SaleReturnServiceTests
{
    private const int CashierUser = 7;
    private const int OtherCashierUser = 8;
    private const int ProductA = 5;
    private const int ProductB = 6;

    private sealed class SettableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeReturnManagement : IReturnManagementRepository
    {
        private readonly ReturnTestRepository _returns;
        private int _sequence;

        public ReturnableSale? Sale { get; set; }
        public ReturnUserBranch? UserBranch { get; set; } = new(1, "Main", "E70", "Cashier One");

        public FakeReturnManagement(ReturnTestRepository returns) => _returns = returns;

        public Task<int> NextSequenceAsync(string sequenceName) => Task.FromResult(++_sequence);
        public Task<ReturnableSale?> GetSaleForReturnAsync(int saleId) => Task.FromResult(Sale is not null && Sale.SaleId == saleId ? Sale : null);
        public Task<ReturnUserBranch?> GetUserBranchAsync(int userId) => Task.FromResult(UserBranch);
        public Task<string?> GetShiftNumberAsync(int shiftId) => Task.FromResult<string?>("SH-TEST");

        public Task<SaleReturnResult?> FindByOperationAsync(Guid operationId)
        {
            var made = _returns.Returns.FirstOrDefault(r => r.OperationId == operationId);
            if (made is null) return Task.FromResult<SaleReturnResult?>(null);
            var refunds = _returns.Payments.Where(p => p.SaleReturnId == made.Id).Select(p => new RefundLine(p.Method, p.Amount)).ToList();
            return Task.FromResult<SaleReturnResult?>(new SaleReturnResult(made.Id, made.ReturnNumber!, made.TotalRefund, refunds,
                made.RefundMethodDiffersFromOriginal, false, made.CreatedAtUtc));
        }
    }

    private sealed class FakeSupervisors : ISupervisorAuthorizer
    {
        public Dictionary<(string User, string Password), SupervisorIdentity> Known { get; } = new();
        public int Calls { get; private set; }

        public Task<SupervisorIdentity?> AuthorizeAsync(string userName, string password, string permissionCode, int excludeUserId)
        {
            Calls++;
            Known.TryGetValue((userName, password), out var found);
            bool ok = found is not null && found.UserId != excludeUserId && permissionCode == PermissionCodes.Returns.Approve;
            return Task.FromResult(ok ? found : null);
        }
    }

    private sealed class Setup
    {
        public required FakeSupervisors Supervisors { get; init; }
        public required SaleReturnService Service { get; init; }
        public required FakeReturnManagement Management { get; init; }
        public required ReturnTestRepository Returns { get; init; }
        public required FakeStockRepository Stock { get; init; }
        public required SettableTime Time { get; init; }
        public required CashShift Shift { get; init; }
        public required CurrentUserSession Session { get; init; }
    }

    private static ReturnableSale NewSale(DateTime soldAtUtc, int? branchId = 1, decimal cash = 100m, decimal card = 50m, decimal returnedOfA = 0m)
    {
        var paid = new Dictionary<PaymentMethod, decimal>();
        if (cash > 0m) paid[PaymentMethod.Cash] = cash;
        if (card > 0m) paid[PaymentMethod.Card] = card;

        return new ReturnableSale(10, soldAtUtc, OtherCashierUser, "Other Cashier", "E80", "01000000000", branchId, "Main", 99,
            150m, cash + card, SaleReturnStatus.Completed,
            new List<ReturnableLine>
            {
                new(1, ProductA, "PA", "Product A", UnitOfMeasure.Piece, 5m, returnedOfA, 10m),
                new(2, ProductB, "PB", "Product B", UnitOfMeasure.Piece, 2m, 0m, 50m)
            },
            paid, new Dictionary<PaymentMethod, decimal>());
    }

    private static Setup NewSetup(bool withShift = true, params string[] permissions)
    {
        var time = new SettableTime();
        var returns = new ReturnTestRepository();
        var management = new FakeReturnManagement(returns);
        var shifts = new FakeCashShiftRepository();
        var stock = new FakeStockRepository();
        stock.AddProduct(ProductA); stock.AddProduct(ProductB);

        var shift = shifts.Seed(CashShift.Start(CashierUser, 1, 100m, 1, "SH-TEST", time.Now.UtcDateTime.AddHours(-3)));
        returns.SetCashShift(shift.Id, shift);

        var session = new CurrentUserSession();
        session.SignIn(CashierUser, "cashier", "Cashier One", new[] { "Cashier" },
            permissions.Length == 0 ? new[] { PermissionCodes.Returns.View, PermissionCodes.Returns.Create } : permissions);
        if (withShift) session.SetActiveShift(shift.Id, 1);

        management.Sale = NewSale(time.Now.UtcDateTime.AddHours(-2));

        var supervisors = new FakeSupervisors();
        supervisors.Known[("boss", "Boss#1234")] = new SupervisorIdentity(50, "boss", "The Supervisor");
        supervisors.Known[("cashier", "Own#1234")] = new SupervisorIdentity(CashierUser, "cashier", "Cashier One");

        return new Setup
        {
            Supervisors = supervisors,
            Service = new SaleReturnService(management, returns, stock, shifts, new FakeAuditLogRepository(), new FakeUnitOfWork(), session, new PermissionChecker(session), time, supervisors),
            Management = management, Returns = returns, Stock = stock, Time = time, Shift = shift, Session = session
        };
    }

    private static SaleReturnCommand Command(IReadOnlyList<ReturnLineCommand> lines, PaymentMethod? method = null, Guid? operation = null, string reason = "Customer changed his mind") =>
        new(10, reason, lines, method, null, operation ?? Guid.NewGuid());

    private static ReturnLineCommand Line(int saleItemId, decimal quantity, ReturnItemCondition condition = ReturnItemCondition.Resellable) =>
        new(saleItemId, quantity, condition);

    // ------------------------------------------------------------------ the return itself

    [Fact]
    public async Task A_part_of_the_quantity_is_refunded_at_the_invoice_price_and_goes_back_to_the_stock()
    {
        var s = NewSetup();

        var result = await s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }));   // 1 of 5 pieces, 10.00 each

        Assert.Equal(10m, result.TotalRefund);
        Assert.StartsWith("RET-", result.ReturnNumber);
        var movement = Assert.Single(s.Stock.Movements);
        Assert.Equal(StockMovementType.CustomerReturn, movement.Type);
        Assert.Equal(1m, movement.QuantityChange);
        Assert.Equal(10m, result.Refunds.Sum(r => r.Amount));
    }

    [Fact]
    public async Task The_return_is_linked_to_the_invoice_to_the_current_shift_and_keeps_the_original_shift_and_cashier()
    {
        var s = NewSetup();

        await s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }));

        var made = Assert.Single(s.Returns.Returns);
        Assert.Equal(10, made.SaleId);
        Assert.Equal(CashierUser, made.ProcessedByUserId);        // who took the return
        Assert.Equal(OtherCashierUser, made.OriginalCashierUserId); // who made the sale
        Assert.Equal(s.Shift.Id, made.CashShiftId);               // today's shift
        Assert.Equal(99, made.OriginalCashShiftId);               // the old shift, only as a reference
        Assert.Equal(1, made.BranchId);
        Assert.Equal(SaleReturnStatus.Completed, made.Status);
        Assert.All(s.Returns.Payments, p => Assert.Equal(s.Shift.Id, p.CashShiftId));   // every refund line is on the current shift
    }

    [Fact]
    public async Task The_cash_part_of_a_refund_leaves_the_drawer_of_the_current_shift()
    {
        var s = NewSetup();

        var result = await s.Service.ExecuteAsync(Command(new[] { Line(2, 1m) }));   // 50.00: split like the payments (100 cash / 50 card)

        decimal cash = result.Refunds.Single(r => r.Method == PaymentMethod.Cash).Amount;
        var drawer = Assert.Single(s.Returns.CashMovements);
        Assert.Equal(CashMovementType.CashRefund, drawer.Type);
        Assert.Equal(cash, drawer.Amount);
        Assert.Equal(s.Shift.Id, drawer.CashShiftId);
        Assert.False(drawer.IncreasesDrawer);
        Assert.Equal(50m, result.Refunds.Sum(r => r.Amount));
    }

    [Fact]
    public async Task Damaged_or_expired_goods_are_refunded_but_not_put_back_in_the_stock()
    {
        var s = NewSetup();

        var result = await s.Service.ExecuteAsync(Command(new[] { Line(1, 2m, ReturnItemCondition.Damaged) }));

        Assert.Equal(20m, result.TotalRefund);
        Assert.Empty(s.Stock.Movements);
    }

    [Fact]
    public async Task Several_products_can_be_returned_together()
    {
        var s = NewSetup();

        var result = await s.Service.ExecuteAsync(Command(new[] { Line(1, 5m), Line(2, 2m) }));   // everything

        Assert.Equal(150m, result.TotalRefund);
        Assert.Equal(2, s.Stock.Movements.Count);
    }

    // ------------------------------------------------------------------ limits

    [Fact]
    public async Task More_than_the_remaining_quantity_cannot_be_returned()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), returnedOfA: 4m);   // 4 of 5 already returned

        var error = await Assert.ThrowsAsync<ReturnException>(() => s.Service.ExecuteAsync(Command(new[] { Line(1, 2m) })));

        Assert.Equal(ReturnException.QuantityExceeded, error.Code);
        Assert.Empty(s.Returns.Returns);
        Assert.Empty(s.Stock.Movements);
    }

    [Fact]
    public async Task After_forty_eight_hours_nothing_is_created()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-48).AddMinutes(-1));

        var error = await Assert.ThrowsAsync<ReturnException>(() => s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) })));

        Assert.Equal(ReturnException.WindowExpired, error.Code);
        Assert.Empty(s.Returns.Returns);
        Assert.Empty(s.Returns.Payments);
        Assert.Empty(s.Returns.CashMovements);
        Assert.Empty(s.Stock.Movements);
    }

    [Fact]
    public async Task Exactly_forty_eight_hours_is_still_accepted()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-48));

        var result = await s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }));

        Assert.Equal(10m, result.TotalRefund);
    }

    [Fact]
    public async Task The_window_is_counted_in_hours_not_in_calendar_days()
    {
        var s = NewSetup();
        // sold yesterday evening: another calendar day, but only 14 hours ago
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-14));

        var lookup = await s.Service.FindSaleAsync(10);

        Assert.True(lookup.WithinReturnWindow);
        Assert.Equal(14d, lookup.HoursSinceSale, 3);
    }

    [Fact]
    public async Task A_return_needs_a_reason_and_an_open_shift()
    {
        var s = NewSetup();
        var noReason = await Assert.ThrowsAsync<ReturnException>(() => s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }, reason: "  ")));

        var withoutShift = NewSetup(withShift: false);
        var noShift = await Assert.ThrowsAsync<ReturnException>(() => withoutShift.Service.ExecuteAsync(Command(new[] { Line(1, 1m) })));

        Assert.Equal(ReturnException.ReasonRequired, noReason.Code);
        Assert.Equal(ReturnException.NoOpenShift, noShift.Code);
    }

    // ------------------------------------------------------------------ the same confirmation twice

    [Fact]
    public async Task Sending_the_same_confirmation_twice_returns_the_goods_only_once()
    {
        var s = NewSetup();
        var command = Command(new[] { Line(1, 2m) });

        var first = await s.Service.ExecuteAsync(command);
        var second = await s.Service.ExecuteAsync(command);

        Assert.False(first.AlreadyProcessed);
        Assert.True(second.AlreadyProcessed);
        Assert.Equal(first.ReturnId, second.ReturnId);
        Assert.Single(s.Returns.Returns);
        Assert.Single(s.Stock.Movements);
    }

    // ------------------------------------------------------------------ refund method

    [Fact]
    public async Task A_refund_with_a_method_that_was_not_used_needs_a_supervisor()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), cash: 0m, card: 150m);   // paid by card only

        var error = await Assert.ThrowsAsync<ReturnException>(() => s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }, PaymentMethod.Cash)));

        Assert.Equal(ReturnException.MethodNeedsApproval, error.Code);
        Assert.Empty(s.Returns.Returns);
    }

    [Fact]
    public async Task A_supervisor_can_refund_with_another_method_and_it_is_recorded()
    {
        var s = NewSetup(permissions: new[] { PermissionCodes.Returns.View, PermissionCodes.Returns.Create, PermissionCodes.Returns.Approve });
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), cash: 0m, card: 150m);

        var result = await s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }, PaymentMethod.Cash));

        Assert.True(result.MethodDiffersFromOriginal);
        Assert.True(Assert.Single(s.Returns.Returns).RefundMethodDiffersFromOriginal);
        Assert.Equal(PaymentMethod.Cash, Assert.Single(result.Refunds).Method);
    }

    [Fact]
    public async Task Cash_is_not_refunded_when_the_drawer_does_not_hold_it()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), cash: 150m, card: 0m);   // everything was paid in cash

        // the shift opened with 100.00 and nothing else: 150.00 cannot come out of it
        var error = await Assert.ThrowsAsync<ReturnException>(() => s.Service.ExecuteAsync(Command(new[] { Line(1, 5m), Line(2, 2m) })));

        Assert.Equal(ReturnException.DrawerTooLow, error.Code);
        Assert.Empty(s.Returns.Returns);
        Assert.Empty(s.Stock.Movements);
    }

    // ------------------------------------------------------------------ branch

    [Fact]
    public async Task An_invoice_of_another_branch_needs_a_supervisor()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), branchId: 2);
        var denied = await Assert.ThrowsAsync<ReturnException>(() => s.Service.ExecuteAsync(Command(new[] { Line(1, 1m) })));

        var supervisor = NewSetup(permissions: new[] { PermissionCodes.Returns.View, PermissionCodes.Returns.Create, PermissionCodes.Returns.Approve });
        supervisor.Management.Sale = NewSale(supervisor.Time.Now.UtcDateTime.AddHours(-2), branchId: 2);
        var allowed = await supervisor.Service.ExecuteAsync(Command(new[] { Line(1, 1m) }));

        Assert.Equal(ReturnException.CrossBranch, denied.Code);
        Assert.Equal(10m, allowed.TotalRefund);
    }

    // ------------------------------------------------------------------ the pure policy

    [Fact]
    public void A_refund_is_shared_between_the_methods_in_proportion_to_what_they_can_give_back()
    {
        var (lines, differs) = ReturnPolicy.Allocate(30m,
            new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 60m, [PaymentMethod.Card] = 40m }, null);

        Assert.False(differs);
        Assert.Equal(18m, lines.Single(l => l.Method == PaymentMethod.Cash).Amount);
        Assert.Equal(12m, lines.Single(l => l.Method == PaymentMethod.Card).Amount);
    }

    [Fact]
    public void The_cents_always_add_up_to_the_total_and_never_exceed_what_a_method_can_give_back()
    {
        var refundable = new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 3.33m, [PaymentMethod.Card] = 3.33m, [PaymentMethod.InstaPay] = 3.34m };

        var (lines, differs) = ReturnPolicy.Allocate(10m, refundable, null);

        Assert.False(differs);
        Assert.Equal(10m, lines.Sum(l => l.Amount));
        Assert.All(lines, l => Assert.True(l.Amount <= refundable[l.Method]));
    }

    [Fact]
    public void A_method_that_cannot_cover_the_refund_is_a_different_method()
    {
        var (_, differs) = ReturnPolicy.Allocate(80m, new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m, [PaymentMethod.Card] = 50m }, PaymentMethod.Card);
        var (_, same) = ReturnPolicy.Allocate(40m, new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m, [PaymentMethod.Card] = 50m }, PaymentMethod.Card);

        Assert.True(differs);
        Assert.False(same);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(47.99, true)]
    [InlineData(48, true)]
    [InlineData(48.01, false)]
    [InlineData(200, false)]
    public void The_return_window_is_forty_eight_hours(double hours, bool allowed)
    {
        var now = new DateTime(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal(allowed, ReturnPolicy.IsWithinWindow(now.AddHours(-hours), now));
    }

    // ------------------------------------------------------------------ supervisor approval

    private static SaleReturnCommand WithSupervisor(SaleReturnCommand command, string user = "boss", string password = "Boss#1234") =>
        command with { Supervisor = new SupervisorCredentials(user, password) };

    [Fact]
    public async Task A_supervisor_next_to_the_cashier_can_approve_a_different_refund_method()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), cash: 0m, card: 150m);   // paid by card only

        var result = await s.Service.ExecuteAsync(WithSupervisor(Command(new[] { Line(1, 1m) }, PaymentMethod.Cash)));

        Assert.Equal(50, Assert.Single(s.Returns.Returns).ApprovedByUserId);
        Assert.Equal("The Supervisor", result.ApprovedBy);
        Assert.True(result.MethodDiffersFromOriginal);
        Assert.Equal(CashierUser, s.Returns.Returns.Single().ProcessedByUserId);   // the cashier is still the one who took the return
    }

    [Fact]
    public async Task A_wrong_supervisor_login_creates_nothing()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), cash: 0m, card: 150m);

        var error = await Assert.ThrowsAsync<ReturnException>(() =>
            s.Service.ExecuteAsync(WithSupervisor(Command(new[] { Line(1, 1m) }, PaymentMethod.Cash), password: "wrong")));

        Assert.Equal(ReturnException.SupervisorInvalid, error.Code);
        Assert.Empty(s.Returns.Returns);
        Assert.Empty(s.Stock.Movements);
    }

    [Fact]
    public async Task The_cashier_cannot_approve_his_own_return()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), cash: 0m, card: 150m);

        var error = await Assert.ThrowsAsync<ReturnException>(() =>
            s.Service.ExecuteAsync(WithSupervisor(Command(new[] { Line(1, 1m) }, PaymentMethod.Cash), "cashier", "Own#1234")));

        Assert.Equal(ReturnException.SupervisorInvalid, error.Code);
    }

    [Fact]
    public async Task A_supervisor_login_that_was_not_needed_is_not_recorded_as_an_approval()
    {
        var s = NewSetup();

        var result = await s.Service.ExecuteAsync(WithSupervisor(Command(new[] { Line(1, 1m) })));   // an ordinary refund

        Assert.Null(Assert.Single(s.Returns.Returns).ApprovedByUserId);
        Assert.Null(result.ApprovedBy);
    }

    [Fact]
    public async Task A_supervisor_can_approve_an_invoice_of_another_branch()
    {
        var s = NewSetup();
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), branchId: 2);

        var result = await s.Service.ExecuteAsync(WithSupervisor(Command(new[] { Line(1, 1m) })));

        Assert.Equal(10m, result.TotalRefund);
        Assert.Equal(50, Assert.Single(s.Returns.Returns).ApprovedByUserId);
    }

    [Fact]
    public async Task Whoever_already_may_approve_does_not_need_a_supervisor()
    {
        var s = NewSetup(permissions: new[] { PermissionCodes.Returns.View, PermissionCodes.Returns.Create, PermissionCodes.Returns.Approve });
        s.Management.Sale = NewSale(s.Time.Now.UtcDateTime.AddHours(-2), branchId: 2);

        await s.Service.ExecuteAsync(WithSupervisor(Command(new[] { Line(1, 1m) })));

        Assert.Equal(0, s.Supervisors.Calls);
        Assert.Null(Assert.Single(s.Returns.Returns).ApprovedByUserId);
    }
}
