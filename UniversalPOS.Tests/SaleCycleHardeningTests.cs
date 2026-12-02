using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.DTOs.Sales;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>
/// The sale cycle is guarded in the services themselves: an invoice is only handled by the user who made it, from the shift
/// it was made in while that shift is open, never beyond the stock, and one step at a time.
/// </summary>
public sealed class SaleCycleHardeningTests
{
    private const int Cashier = 7;
    private const int OtherCashier = 8;
    private const int Terminal = 1;

    private sealed class Rig
    {
        public FakeSaleRepository Sales { get; } = new();
        public FakeProductRepository Products { get; } = new();
        public FakeStockRepository Stock { get; } = new();
        public FakeCashShiftRepository Shifts { get; } = new();
        public CashShift Shift { get; set; } = null!;
        public CurrentUserSession Session { get; set; } = null!;
    }

    private static CurrentUserSession SignedIn(int userId, params string[] permissions)
    {
        var session = new CurrentUserSession();
        session.SignIn(userId, $"user{userId}", $"User {userId}", new[] { "Cashier" }, permissions);
        return session;
    }

    /// <summary>A cashier with an open shift, and one product (id 1, code KB001, price 100) with 10 in stock.</summary>
    private static async Task<Rig> BuildAsync()
    {
        var rig = new Rig();
        rig.Shift = rig.Shifts.Seed(new CashShift(Cashier, Terminal, 100m));
        rig.Session = SignedIn(Cashier);
        rig.Session.SetActiveShift(rig.Shift.Id, Terminal);

        rig.Products.Add(new Product("Keyboard", 100m, "KB001", 1));
        rig.Stock.AddProduct(1);
        await rig.Stock.AddBalanceAsync(new StockBalance(1, 10m));
        return rig;
    }

    private static async Task<Sale> OwnDraftAsync(Rig rig, int userId = Cashier, int? shiftId = null)
    {
        var sale = new Sale();
        sale.AssignContext(userId, shiftId ?? rig.Shift.Id, Terminal, Guid.NewGuid());
        await rig.Sales.AddAsync(sale);
        return sale;
    }

    private static AddProductToSaleService Adder(Rig rig, CurrentUserSession? session = null) =>
        new(rig.Sales, rig.Products, null, rig.Stock, new FakeUnitOfWork(), session ?? rig.Session, rig.Shifts);

    private static RegisterPaymentService Payer(Rig rig, CurrentUserSession? session = null) =>
        new(rig.Sales, null, new FakeUnitOfWork(), session ?? rig.Session, rig.Shifts);

    private static CompleteSaleService Completer(Rig rig, CurrentUserSession? session = null) =>
        new(rig.Sales, rig.Stock, new FakeUnitOfWork(), rig.Shifts, null, session ?? rig.Session);

    private static async Task<Sale> PaidDraftAsync(Rig rig, decimal quantity = 2m, PaymentMethod method = PaymentMethod.Cash)
    {
        var sale = await OwnDraftAsync(rig);
        sale.AddItem(new SaleItem(1, 100m, quantity));
        sale.AddPayment(new Payment(sale.TotalAmount, method));
        return sale;
    }

    // ------------------------------------------------------------ adding products

    [Fact]
    public async Task AddProduct_ToOwnDraft_Works()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);

        await Adder(rig).ExecuteAsync(sale.Id, "KB001", 2m);

        Assert.Equal(2m, Assert.Single(sale.Items).Quantity);
    }

    [Fact]
    public async Task AddProduct_ToAnotherUsersSale_IsDenied()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig, userId: OtherCashier);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Adder(rig).ExecuteAsync(sale.Id, "KB001", 1m));

        Assert.Equal(ServiceErrors.ShiftNotOwned, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Items);
    }

    [Fact]
    public async Task AddProduct_ToASaleOfAnotherShift_IsDenied()
    {
        var rig = await BuildAsync();
        var oldShift = rig.Shifts.Seed(new CashShift(Cashier, 2, 100m));
        var sale = await OwnDraftAsync(rig, shiftId: oldShift.Id);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Adder(rig).ExecuteAsync(sale.Id, "KB001", 1m));

        Assert.Equal(ServiceErrors.ShiftNotOwned, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Items);
    }

    [Fact]
    public async Task AddProduct_WhenTheShiftWasClosed_IsDenied()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        rig.Shift.RequestClose(100m, 100m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Adder(rig).ExecuteAsync(sale.Id, "KB001", 1m));

        Assert.Equal(ServiceErrors.ShiftNotOpen, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Items);
    }

    [Fact]
    public async Task AddProduct_MoreThanTheStock_IsRefusedAndTheInvoiceIsUnchanged()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Adder(rig).ExecuteAsync(sale.Id, "KB001", 11m));

        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Items);
    }

    [Fact]
    public async Task AddProduct_CountsWhatIsAlreadyOnTheInvoice()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        await Adder(rig).ExecuteAsync(sale.Id, "KB001", 6m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Adder(rig).ExecuteAsync(sale.Id, "KB001", 5m));

        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Equal(6m, Assert.Single(sale.Items).Quantity);

        await Adder(rig).ExecuteAsync(sale.Id, "KB001", 4m);   // exactly the rest of the stock is fine
        Assert.Equal(10m, Assert.Single(sale.Items).Quantity);
    }

    [Fact]
    public async Task AddProduct_ToACompletedSale_IsRefused()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, quantity: 1m);
        await Completer(rig).ExecuteAsync(sale.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Adder(rig).ExecuteAsync(sale.Id, "KB001", 1m));

        Assert.Single(sale.Items);
    }

    // ------------------------------------------------------------ payments

    [Fact]
    public async Task RegisterPayment_OnAnotherUsersSale_IsDenied()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig, userId: OtherCashier);
        sale.AddItem(new SaleItem(1, 100m, 1m));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Payer(rig).ExecuteAsync(sale.Id, 100m, PaymentMethod.Cash));

        Assert.Equal(ServiceErrors.ShiftNotOwned, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Payments);
    }

    [Fact]
    public async Task RegisterPayment_WhenTheShiftWasClosed_IsDenied()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        sale.AddItem(new SaleItem(1, 100m, 1m));
        rig.Shift.RequestClose(100m, 100m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Payer(rig).ExecuteAsync(sale.Id, 100m, PaymentMethod.Cash));

        Assert.Equal(ServiceErrors.ShiftNotOpen, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Payments);
    }

    [Fact]
    public async Task RegisterPayment_TwiceForTheWholeAmount_SecondIsRefused()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        sale.AddItem(new SaleItem(1, 100m, 1m));

        await Payer(rig).ExecuteAsync(sale.Id, 100m, PaymentMethod.Cash);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Payer(rig).ExecuteAsync(sale.Id, 100m, PaymentMethod.Cash));

        Assert.Equal(100m, sale.PaidAmount);
    }

    [Fact]
    public async Task RegisterSplitPayment_SavesBothPayments()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        sale.AddItem(new SaleItem(1, 100m, 2m));

        await Payer(rig).ExecuteSplitPaymentAsync(sale.Id, 150m, PaymentMethod.Cash, 50m, PaymentMethod.Card);

        Assert.Equal(2, sale.Payments.Count);
        Assert.Equal(200m, sale.PaidAmount);
    }

    // ------------------------------------------------------------ cancelling

    [Fact]
    public async Task Cancel_AnotherUsersSale_IsDenied()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig, userId: OtherCashier);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new CancelSaleService(rig.Sales, null, new FakeUnitOfWork(), rig.Session).ExecuteAsync(sale.Id));

        Assert.Equal(ServiceErrors.ShiftNotOwned, ServiceErrors.GetCode(ex));
        Assert.Equal(SaleReturnStatus.Draft, sale.Status);
    }

    [Fact]
    public async Task Cancel_OwnDraft_StillWorksAfterTheShiftWasClosed()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        rig.Shift.RequestClose(100m, 100m);
        rig.Session.ClearActiveShift();

        await new CancelSaleService(rig.Sales, null, new FakeUnitOfWork(), rig.Session).ExecuteAsync(sale.Id);

        Assert.Equal(SaleReturnStatus.Cancelled, sale.Status);
    }

    [Fact]
    public async Task Cancelled_Sale_CannotBeCompletedOrPaid()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, quantity: 1m);
        await new CancelSaleService(rig.Sales, null, new FakeUnitOfWork(), rig.Session).ExecuteAsync(sale.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Completer(rig).ExecuteAsync(sale.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Payer(rig).ExecuteAsync(sale.Id, 1m, PaymentMethod.Cash));
        Assert.Equal(10m, (await rig.Stock.GetBalanceAsync(1))!.Quantity);
    }

    // ------------------------------------------------------------ completing

    [Fact]
    public async Task Complete_AnotherUsersSale_IsDeniedAndStockIsUntouched()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig, userId: OtherCashier);
        sale.AddItem(new SaleItem(1, 100m, 2m));
        sale.AddPayment(new Payment(200m, PaymentMethod.Cash));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Completer(rig).ExecuteAsync(sale.Id));

        Assert.Equal(ServiceErrors.ShiftNotOwned, ServiceErrors.GetCode(ex));
        Assert.Equal(SaleReturnStatus.Draft, sale.Status);
        Assert.Equal(10m, (await rig.Stock.GetBalanceAsync(1))!.Quantity);
    }

    [Fact]
    public async Task Complete_CardSale_WhenTheShiftWasClosed_IsRefused()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, method: PaymentMethod.Card);
        rig.Shift.RequestClose(100m, 100m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Completer(rig).ExecuteAsync(sale.Id));

        Assert.Equal(ServiceErrors.ShiftNotOpen, ServiceErrors.GetCode(ex));
        Assert.Equal(SaleReturnStatus.Draft, sale.Status);
        Assert.Equal(10m, (await rig.Stock.GetBalanceAsync(1))!.Quantity);
    }

    [Fact]
    public async Task Complete_Twice_DeductsTheStockOnlyOnce()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, quantity: 3m);

        await Completer(rig).ExecuteAsync(sale.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Completer(rig).ExecuteAsync(sale.Id));

        Assert.Equal(7m, (await rig.Stock.GetBalanceAsync(1))!.Quantity);
        Assert.Single(rig.Shifts.Movements);
    }

    [Fact]
    public async Task Complete_MoreThanTheStock_ChangesNothing()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, quantity: 11m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Completer(rig).ExecuteAsync(sale.Id));

        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Equal(SaleReturnStatus.Draft, sale.Status);
        Assert.Equal(10m, (await rig.Stock.GetBalanceAsync(1))!.Quantity);
        Assert.Empty(rig.Shifts.Movements);
    }

    // ------------------------------------------------------------ invoice details

    private static GetSaleDetailsService Viewer(Rig rig, CurrentUserSession session) =>
        new(rig.Sales, rig.Products, null, session, new PermissionChecker(session));

    [Fact]
    public async Task Details_OwnInvoice_IsAllowed()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, quantity: 1m);

        var details = await Viewer(rig, rig.Session).ExecuteAsync(sale.Id);

        Assert.Equal(sale.Id, details.Id);
    }

    [Fact]
    public async Task Details_AnotherUsersInvoice_NeedsThePermission()
    {
        var rig = await BuildAsync();
        var sale = await PaidDraftAsync(rig, quantity: 1m);

        var stranger = SignedIn(OtherCashier);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Viewer(rig, stranger).ExecuteAsync(sale.Id));
        Assert.Equal(ServiceErrors.PermissionDenied, ServiceErrors.GetCode(ex));

        var manager = SignedIn(OtherCashier, PermissionCodes.Sales.ViewDetails);
        Assert.Equal(sale.Id, (await Viewer(rig, manager).ExecuteAsync(sale.Id)).Id);
    }

    // ------------------------------------------------------------ cart

    [Fact]
    public async Task Cart_RaisingTheQuantityBeyondTheStock_IsRefused_ButLoweringIsAlwaysFine()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig);
        sale.AddItem(new SaleItem(1, 100m, 4m));
        var cart = new SaleCartService(rig.Sales, null, rig.Stock, new FakeUnitOfWork(), rig.Session, rig.Shifts);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => cart.ChangeItemQuantityAsync(sale.Id, 1, 11m));
        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Equal(4m, sale.Items.Single().Quantity);

        await cart.ChangeItemQuantityAsync(sale.Id, 1, 2m);
        Assert.Equal(2m, sale.Items.Single().Quantity);
    }

    [Fact]
    public async Task Cart_OnAnotherUsersSale_IsDenied()
    {
        var rig = await BuildAsync();
        var sale = await OwnDraftAsync(rig, userId: OtherCashier);
        sale.AddItem(new SaleItem(1, 100m, 1m));
        var cart = new SaleCartService(rig.Sales, null, rig.Stock, new FakeUnitOfWork(), rig.Session, rig.Shifts);

        await Assert.ThrowsAsync<InvalidOperationException>(() => cart.RemoveItemAsync(sale.Id, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cart.ClearItemsAsync(sale.Id));
        Assert.Single(sale.Items);
    }
}
