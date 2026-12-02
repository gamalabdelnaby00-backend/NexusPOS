using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>Supplier accounts: what is owed comes from the documents, payments never exceed it, and one entry is recorded once.</summary>
public sealed class SupplierAccountTests
{
    private static readonly DateTime Today = new(2026, 12, 1);
    private static int _itemIds = 1000;

    internal static Purchase Received(int id, int supplierId, string number, DateTime receivedUtc, decimal unitCost, decimal quantity,
        int productId = 1, decimal factor = 1m, int itemId = 0)
    {
        var order = Purchase.CreateOrder(supplierId, 1, 7, number, receivedUtc.AddDays(-2));
        typeof(Purchase).GetProperty(nameof(Purchase.Id))!.SetValue(order, id);
        var item = new PurchaseItem(productId, "P" + productId, "Drug " + productId, "Box", "علبة", "Box", factor, unitCost, quantity);
        typeof(PurchaseItem).GetProperty(nameof(PurchaseItem.Id))!.SetValue(item, itemId != 0 ? itemId : ++_itemIds);
        order.AddItem(item);
        order.Approve(3, receivedUtc.AddDays(-1));
        order.MarkReceived(4, receivedUtc);
        return order;
    }

    internal static PurchaseReturn ApprovedReturn(int id, Purchase purchase, decimal quantity, decimal unitCost, DateTime approvedUtc)
    {
        var item = purchase.Items.First();
        var r = new PurchaseReturn(purchase.Id, purchase.SupplierId, 1, $"PR-{id}", "Damaged", 7, approvedUtc.AddHours(-1));
        typeof(PurchaseReturn).GetProperty(nameof(PurchaseReturn.Id))!.SetValue(r, id);
        r.AddItem(new PurchaseReturnItem(item.Id, item.ProductId, "Drug", quantity, unitCost, null));
        r.Approve(7, approvedUtc);
        return r;
    }

    private sealed class Rig
    {
        public FakeOrderStore Orders { get; } = new();
        public FakePurchaseReturnRepository Returns { get; }
        public List<Purchase> Purchases { get; } = new();
        public FakeSupplierAccountRepository Accounts { get; }
        public FakeCashShiftRepository Shifts { get; } = new();
        public FakeAuditLogRepository Audit { get; } = new();
        public CurrentUserSession Session { get; } = new();
        public FixedBranch Branch { get; } = new();
        public CashShift Shift { get; }
        public SupplierAccountService Service { get; }

        public Rig(params string[] permissions)
        {
            Returns = new FakePurchaseReturnRepository(Orders);
            Accounts = new FakeSupplierAccountRepository(Returns, Purchases);
            Accounts.AddSupplier(1, "Al Nour");
            Accounts.AddSupplier(2, "Other supplier");
            Shift = Shifts.Seed(new CashShift(7, 1, 100m));

            Session.SignIn(7, "user", "User", new[] { "Manager" }, permissions.Length > 0 ? permissions
                : new[] { PermissionCodes.SupplierBalances.View, PermissionCodes.SupplierPayments.Register, PermissionCodes.SupplierPayments.Refund });
            Session.SetActiveShift(Shift.Id, 1);

            Service = new SupplierAccountService(Accounts, Shifts, Audit, new FakeUnitOfWork(), Session, new PermissionChecker(Session), Branch, new BatchTestClock(Today));
        }

        public Purchase AddPurchase(int id, int supplierId, decimal unitCost, decimal quantity, DateTime? receivedUtc = null)
        {
            var p = Received(id, supplierId, "PO-" + id, receivedUtc ?? new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), unitCost, quantity);
            Purchases.Add(p);
            Orders.Add(p);
            return p;
        }

        public Task Pay(decimal amount, int? purchaseId = null, PaymentMethod method = PaymentMethod.BankTransfer, Guid? operation = null, int supplierId = 1) =>
            Service.RegisterPaymentAsync(new RegisterSupplierPaymentCommand(operation ?? Guid.NewGuid(), supplierId, purchaseId, amount, method, null));

        public Task Refund(decimal amount, PaymentMethod method = PaymentMethod.BankTransfer) =>
            Service.RegisterRefundAsync(new RegisterSupplierPaymentCommand(Guid.NewGuid(), 1, null, amount, method, null));
    }

    // ------------------------------------------------------------ balances

    [Fact]
    public async Task Balance_IsPurchasesMinusReturnsMinusPaymentsPlusRefunds()
    {
        var rig = new Rig();
        var a = rig.AddPurchase(1, 1, unitCost: 50m, quantity: 2m);   // 100
        rig.AddPurchase(2, 1, unitCost: 30m, quantity: 1m);           // 30
        rig.Returns.Returns.Add(ApprovedReturn(1, a, quantity: 2m, unitCost: 10m, new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc)));   // 20
        await rig.Pay(50m);

        var row = (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 1);

        Assert.Equal(130m, row.Purchases);
        Assert.Equal(20m, row.Returns);
        Assert.Equal(50m, row.Paid);
        Assert.Equal(60m, row.Remaining);
        Assert.Equal(0m, (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 2).Remaining);
    }

    [Fact]
    public async Task Balance_IgnoresOrdersNotReceivedAndReturnsNotApproved()
    {
        var rig = new Rig();
        var a = rig.AddPurchase(1, 1, 50m, 2m);
        var pending = new PurchaseReturn(a.Id, 1, 1, "PR-9", "x", 7, Today);
        pending.AddItem(new PurchaseReturnItem(a.Items.First().Id, 1, "Drug", 1m, 10m, null));
        rig.Returns.Returns.Add(pending);
        var notReceived = Purchase.CreateOrder(1, 1, 7, "PO-X", Today);
        notReceived.AddItem(new PurchaseItem(1, 99m, 1m));
        rig.Purchases.Add(notReceived);

        var row = (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 1);

        Assert.Equal(100m, row.Purchases);
        Assert.Equal(0m, row.Returns);
        Assert.Equal(100m, row.Remaining);
    }

    // ------------------------------------------------------------ statement

    [Fact]
    public async Task Statement_ListsEverythingInDateOrderWithARunningBalance()
    {
        var rig = new Rig();
        var a = rig.AddPurchase(1, 1, 50m, 2m, new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));    // +100
        rig.AddPurchase(2, 1, 30m, 1m, new DateTime(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc));           // +30
        rig.Accounts.Payments.Add(new SupplierPayment(Guid.NewGuid(), 1, null, SupplierPaymentDirection.Paid, 40m, PaymentMethod.BankTransfer, 1, 7,
            new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc), null, "transfer"));                    // -40
        rig.Returns.Returns.Add(ApprovedReturn(1, a, 2m, 10m, new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc)));   // -20

        var statement = await rig.Service.GetStatementAsync(1);

        Assert.Equal(new[] { StatementEntryType.Purchase, StatementEntryType.Purchase, StatementEntryType.Payment, StatementEntryType.Return },
            statement.Entries.Select(e => e.Type).ToArray());
        Assert.Equal(new[] { 100m, 130m, 90m, 70m }, statement.Entries.Select(e => e.Balance).ToArray());
        Assert.Equal(70m, statement.ClosingBalance);
        Assert.Equal(130m, statement.TotalPurchases);
        Assert.Equal(20m, statement.TotalReturns);
        Assert.Equal(40m, statement.TotalPaid);
    }

    [Fact]
    public async Task Statement_ForAPeriod_StartsFromTheBalanceBeforeIt()
    {
        var rig = new Rig();
        var a = rig.AddPurchase(1, 1, 50m, 2m, new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));
        rig.AddPurchase(2, 1, 30m, 1m, new DateTime(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc));
        rig.Accounts.Payments.Add(new SupplierPayment(Guid.NewGuid(), 1, null, SupplierPaymentDirection.Paid, 40m, PaymentMethod.BankTransfer, 1, 7,
            new DateTime(2026, 11, 12, 23, 30, 0, DateTimeKind.Utc), null, null));
        rig.Returns.Returns.Add(ApprovedReturn(1, a, 2m, 10m, new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc)));

        var statement = await rig.Service.GetStatementAsync(1, new DateTime(2026, 11, 11), new DateTime(2026, 11, 12));

        Assert.Equal(130m, statement.OpeningBalance);
        var entry = Assert.Single(statement.Entries);   // the payment, late on the last day, is still inside the period
        Assert.Equal(StatementEntryType.Payment, entry.Type);
        Assert.Equal(90m, statement.ClosingBalance);
    }

    // ------------------------------------------------------------ payments

    [Fact]
    public async Task Payment_PartialThenTheRest_SettlesTheAccount()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);

        await rig.Pay(30m);
        await rig.Pay(70m);

        Assert.Equal(0m, (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 1).Remaining);
        Assert.Equal(2, rig.Accounts.Payments.Count);
    }

    [Fact]
    public async Task Payment_MoreThanIsOwed_IsRefused_EvenAcrossTwoPayments()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        await rig.Pay(60m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(40.01m));

        Assert.Single(rig.Accounts.Payments);
        await rig.Pay(40m);   // exactly the rest is fine
    }

    [Fact]
    public async Task Payment_ForAnOrder_IsLimitedToWhatIsLeftOnThatOrder()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);    // 100
        rig.AddPurchase(2, 1, 30m, 1m);    // 30

        await rig.Pay(30m, purchaseId: 2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(0.01m, purchaseId: 2));   // order 2 is settled although the supplier is still owed
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(10m, purchaseId: 99));    // not an order of this supplier

        var open = await rig.Service.GetOpenPurchasesAsync(1);
        Assert.Equal(1, Assert.Single(open).PurchaseId);
        Assert.Equal(100m, open[0].Remaining);
    }

    [Fact]
    public async Task Payment_TheSameEntryTwice_IsRecordedOnce_AndTakesCashOutOnce()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        var operation = Guid.NewGuid();

        await rig.Pay(40m, method: PaymentMethod.Cash, operation: operation);
        await rig.Pay(40m, method: PaymentMethod.Cash, operation: operation);   // the double click

        Assert.Single(rig.Accounts.Payments);
        Assert.Single(rig.Shifts.Movements);
        Assert.Equal(60m, (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 1).Remaining);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.001)]
    public async Task Payment_InvalidAmount_IsRefused(double amount)
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay((decimal)amount));

        Assert.Empty(rig.Accounts.Payments);
    }

    [Fact]
    public async Task Payment_ToAnUnknownSupplier_IsRefused()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(10m, supplierId: 99));
    }

    // ------------------------------------------------------------ cash and the shift

    [Fact]
    public async Task CashPayment_TakesMoneyOutOfTheOpenShiftsDrawer()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);

        await rig.Pay(25m, method: PaymentMethod.Cash);

        var movement = Assert.Single(rig.Shifts.Movements);
        Assert.Equal(rig.Shift.Id, movement.CashShiftId);
        Assert.Equal(CashMovementType.CashOut, movement.Type);
        Assert.False(movement.IncreasesDrawer);
        Assert.Equal(25m, movement.Amount);
        Assert.Equal(rig.Shift.Id, rig.Accounts.Payments.Single().CashShiftId);
        Assert.Equal(7, rig.Accounts.Payments.Single().CreatedByUserId);
        Assert.Equal(1, rig.Accounts.Payments.Single().BranchId);
    }

    [Fact]
    public async Task NonCashPayment_DoesNotNeedAShift_AndMovesNoDrawer()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        rig.Session.ClearActiveShift();

        await rig.Pay(25m, method: PaymentMethod.BankTransfer);

        Assert.Empty(rig.Shifts.Movements);
        Assert.Null(rig.Accounts.Payments.Single().CashShiftId);
    }

    [Fact]
    public async Task CashPayment_WithoutAnOpenShift_IsRefused()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        rig.Session.ClearActiveShift();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(25m, method: PaymentMethod.Cash));

        Assert.Empty(rig.Accounts.Payments);
        Assert.Empty(rig.Shifts.Movements);
    }

    [Fact]
    public async Task CashPayment_OnAClosedShift_IsRefused()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        rig.Shift.RequestClose(100m, 100m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(25m, method: PaymentMethod.Cash));

        Assert.Empty(rig.Accounts.Payments);
    }

    [Fact]
    public async Task CashPayment_OnAnotherUsersShift_IsRefused()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        var other = rig.Shifts.Seed(new CashShift(8, 2, 50m));
        rig.Session.SetActiveShift(other.Id, 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(25m, method: PaymentMethod.Cash));

        Assert.Empty(rig.Accounts.Payments);
    }

    [Fact]
    public async Task Payment_WhenTheBranchIsUnknown_IsRefused()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);
        rig.Branch.BranchId = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Pay(10m, method: PaymentMethod.BankTransfer));
    }

    // ------------------------------------------------------------ refunds

    [Fact]
    public async Task Refund_IsOnlyPossibleWhileTheSupplierOwesUs()
    {
        var rig = new Rig();
        var a = rig.AddPurchase(1, 1, 50m, 2m);   // 100, paid in full, then 30 goes back
        await rig.Pay(100m);
        rig.Returns.Returns.Add(ApprovedReturn(1, a, 3m, 10m, new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc)));

        Assert.Equal(-30m, (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 1).Remaining);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Refund(30.01m));
        await rig.Refund(30m);

        Assert.Equal(0m, (await rig.Service.GetBalancesAsync()).Single(r => r.SupplierId == 1).Remaining);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Refund(1m));   // nothing is owed to us any more
    }

    [Fact]
    public async Task Refund_WhenNothingIsOwedToUs_IsRefused()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Refund(10m));
    }

    [Fact]
    public async Task CashRefund_PutsMoneyIntoTheDrawer()
    {
        var rig = new Rig();
        var a = rig.AddPurchase(1, 1, 50m, 2m);
        await rig.Pay(100m);
        rig.Returns.Returns.Add(ApprovedReturn(1, a, 3m, 10m, new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc)));

        await rig.Refund(30m, PaymentMethod.Cash);

        var movement = Assert.Single(rig.Shifts.Movements);
        Assert.Equal(CashMovementType.CashIn, movement.Type);
        Assert.True(movement.IncreasesDrawer);
    }

    // ------------------------------------------------------------ permissions and audit

    [Fact]
    public async Task EachOperationNeedsItsOwnPermission()
    {
        var viewer = new Rig(PermissionCodes.SupplierBalances.View);
        viewer.AddPurchase(1, 1, 50m, 2m);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => viewer.Pay(10m));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => viewer.Refund(10m));

        var payer = new Rig(PermissionCodes.SupplierPayments.Register);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => payer.Service.GetBalancesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => payer.Service.GetStatementAsync(1));
    }

    [Fact]
    public async Task Payment_IsAudited()
    {
        var rig = new Rig();
        rig.AddPurchase(1, 1, 50m, 2m);

        await rig.Pay(10m);

        Assert.Single(rig.Audit.Entries, e => e.Action == "Supplier.Payment");
    }

    // ------------------------------------------------------------ the entities

    [Fact]
    public void SupplierPayment_RejectsBadValues()
    {
        Guid op = Guid.NewGuid();
        var now = DateTime.UtcNow;

        Assert.Throws<ArgumentException>(() => new SupplierPayment(Guid.Empty, 1, null, SupplierPaymentDirection.Paid, 5m, PaymentMethod.Cash, 1, 7, now, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupplierPayment(op, 1, null, SupplierPaymentDirection.Paid, 0m, PaymentMethod.Cash, 1, 7, now, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupplierPayment(op, 1, null, SupplierPaymentDirection.Paid, 5.001m, PaymentMethod.Cash, 1, 7, now, 1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupplierPayment(op, 0, null, SupplierPaymentDirection.Paid, 5m, PaymentMethod.Cash, 1, 7, now, 1, null));
        Assert.Throws<ArgumentException>(() => new SupplierPayment(op, 1, null, SupplierPaymentDirection.Paid, 5m, PaymentMethod.Cash, 1, 7, now, 1, new string('x', 301)));
    }
}

/// <summary>Cash paid to a supplier cannot leave more than the drawer holds.</summary>
public sealed class SupplierCashDrawerTests
{
    private static readonly DateTime Today = new(2026, 12, 1);

    private static (SupplierAccountService Service, FakeCashShiftRepository Shifts, FakeSupplierAccountRepository Accounts) Build()
    {
        var orders = new FakeOrderStore();
        var returns = new FakePurchaseReturnRepository(orders);
        var purchases = new List<Purchase>();
        var accounts = new FakeSupplierAccountRepository(returns, purchases);
        accounts.AddSupplier(1, "Al Nour");
        var purchase = SupplierAccountTests.Received(1, 1, "PO-1", new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), unitCost: 500m, quantity: 2m);   // 1000 owed
        purchases.Add(purchase);

        var shifts = new FakeCashShiftRepository();
        var shift = shifts.Seed(new CashShift(7, 1, 100m));   // 100 in the drawer
        var session = new CurrentUserSession();
        session.SignIn(7, "user", "User", new[] { "Manager" }, new[] { PermissionCodes.SupplierBalances.View, PermissionCodes.SupplierPayments.Register, PermissionCodes.SupplierPayments.Refund });
        session.SetActiveShift(shift.Id, 1);

        var service = new SupplierAccountService(accounts, shifts, new FakeAuditLogRepository(), new FakeUnitOfWork(), session,
            new PermissionChecker(session), new FixedBranch(), new BatchTestClock(Today));
        return (service, shifts, accounts);
    }

    private static RegisterSupplierPaymentCommand Cash(decimal amount) =>
        new(Guid.NewGuid(), 1, null, amount, PaymentMethod.Cash, null);

    [Fact]
    public async Task CashPayment_MoreThanTheDrawerHolds_IsRefused_AndNothingIsRecorded()
    {
        var (service, shifts, accounts) = Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterPaymentAsync(Cash(100.01m)));

        Assert.Empty(accounts.Payments);
        Assert.Empty(shifts.Movements);
    }

    [Fact]
    public async Task CashPayment_UpToTheDrawer_IsFine_AndTheNextOneSeesWhatIsLeft()
    {
        var (service, shifts, _) = Build();

        await service.RegisterPaymentAsync(Cash(60m));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterPaymentAsync(Cash(40.01m)));   // only 40 left in the drawer
        await service.RegisterPaymentAsync(Cash(40m));

        Assert.Equal(2, shifts.Movements.Count);
    }

    [Fact]
    public async Task NonCashPayment_IsNotLimitedByTheDrawer()
    {
        var (service, shifts, accounts) = Build();

        await service.RegisterPaymentAsync(new RegisterSupplierPaymentCommand(Guid.NewGuid(), 1, null, 900m, PaymentMethod.BankTransfer, null));

        Assert.Single(accounts.Payments);
        Assert.Empty(shifts.Movements);
    }
}
