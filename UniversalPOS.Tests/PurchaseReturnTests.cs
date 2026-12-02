using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>Purchase returns: created pending, and approving one sends the goods out and credits the supplier in one step.</summary>
public sealed class PurchaseReturnTests
{
    private static readonly DateTime Today = new(2026, 12, 1);
    private static readonly DateTime ReceivedAt = new(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc);

    private sealed class Rig
    {
        public FakeProductRepository Products { get; } = new();
        public FakeStockRepository Stock { get; } = new();
        public FakeBatchRepository Batches { get; }
        public FakeOrderStore Orders { get; } = new();
        public FakePurchaseReturnRepository Returns { get; }
        public FakeSupplierAccountRepository Accounts { get; }
        public List<Purchase> Purchases { get; } = new();
        public FixedBranch Branch { get; } = new();
        public FakeAuditLogRepository Audit { get; } = new();
        public Product Tracked { get; }
        public Product Plain { get; }
        public Purchase Purchase { get; }
        public PurchaseItem TrackedItem { get; }
        public PurchaseItem PlainItem { get; }
        public ProductBatch Batch1 { get; private set; } = null!;
        public ProductBatch Batch2 { get; private set; } = null!;
        public PurchaseReturnService Service { get; }
        public SupplierAccountService Account { get; }

        public Rig(params string[] permissions)
        {
            Batches = new FakeBatchRepository(Products);
            Returns = new FakePurchaseReturnRepository(Orders);
            Accounts = new FakeSupplierAccountRepository(Returns, Purchases);
            Accounts.AddSupplier(1, "Al Nour");

            Tracked = new Product("Panadol", 30m, "PAN001", 1, costPrice: 20m);
            Plain = new Product("Soap", 10m, "SOAP1", 1);
            Products.Add(Tracked);
            Products.Add(Plain);
            Tracked.SetBatchTracking(true);
            Stock.AddProduct(Tracked.Id);
            Stock.AddProduct(Plain.Id);

            // two boxes of 30 units of each: Panadol at 90 per box (3 a unit), Soap at 60 per box (2 a unit)
            TrackedItem = Item(Tracked, 1, 90m);
            PlainItem = Item(Plain, 2, 60m);
            Purchase = global::UniversalPOS.Domain.Entities.Purchase.CreateOrder(1, 1, 7, "PO-2026-000001", ReceivedAt.AddDays(-2));
            typeof(Purchase).GetProperty(nameof(UniversalPOS.Domain.Entities.Purchase.Id))!.SetValue(Purchase, 1);
            Purchase.AddItem(TrackedItem);
            Purchase.AddItem(PlainItem);
            Purchase.Approve(3, ReceivedAt.AddDays(-1));
            Purchase.MarkReceived(4, ReceivedAt);
            Orders.Add(Purchase);
            Purchases.Add(Purchase);

            var session = new CurrentUserSession();
            session.SignIn(7, "user", "User", new[] { "Manager" }, permissions.Length > 0 ? permissions
                : new[] { PermissionCodes.Purchases.Return, PermissionCodes.Purchases.Approve, PermissionCodes.Purchases.View, PermissionCodes.SupplierBalances.View });
            var perms = new PermissionChecker(session);
            var clock = new BatchTestClock(Today);

            Service = new PurchaseReturnService(Returns, Orders, Stock, Batches, Audit, new FakeUnitOfWork(), session, perms, Branch, clock);
            Account = new SupplierAccountService(Accounts, new FakeCashShiftRepository(), Audit, new FakeUnitOfWork(), session, perms, Branch, clock);
        }

        public async Task SeedStockAsync()
        {
            await Stock.AddBalanceAsync(new StockBalance(Tracked.Id, 60m));
            await Stock.AddBalanceAsync(new StockBalance(Plain.Id, 60m));
            Batch1 = new ProductBatch(Tracked.Id, "B1", Today.AddDays(100), null, 3m);
            Batch2 = new ProductBatch(Tracked.Id, "B2", Today.AddDays(200), null, 3m);
            await Batches.AddBatchAsync(Batch1);
            await Batches.AddBatchAsync(Batch2);
            await Batches.AddStockAsync(new BatchStock(1, Batch1.Id, 40m));
            await Batches.AddStockAsync(new BatchStock(1, Batch2.Id, 20m));
        }

        private static PurchaseItem Item(Product product, int id, decimal boxPrice)
        {
            var item = new PurchaseItem(product.Id, "P" + product.Id, product.Name, "Box", "علبة", "Box", 30m, boxPrice, 2m);
            typeof(PurchaseItem).GetProperty(nameof(PurchaseItem.Id))!.SetValue(item, id);
            return item;
        }

        public decimal Balance(Product p) => Stock.GetBalanceAsync(p.Id).Result?.Quantity ?? 0m;
        public decimal InBatch(ProductBatch b) => Batches.Stocks.Single(s => s.BatchId == b.Id).Quantity;

        public CreatePurchaseReturnRequest Request(string reason = "Damaged", params RequestedReturnLine[] lines) =>
            new(Purchase.Id, reason, lines);

        public RequestedReturnLine PlainLine(decimal quantity) => new(PlainItem.Id, quantity, null);
        public RequestedReturnLine TrackedLine(decimal quantity, ProductBatch? batch = null) => new(TrackedItem.Id, quantity, (batch ?? Batch1).Id);
    }

    // ------------------------------------------------------------ creating

    [Fact]
    public async Task Create_IsPending_PricedPerBaseUnit_AndMovesNoStock()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();

        int id = await rig.Service.CreateAsync(rig.Request("Damaged", rig.PlainLine(10m), rig.TrackedLine(6m)));

        var created = rig.Returns.Returns.Single();
        Assert.Equal(id, created.Id);
        Assert.Equal(PurchaseReturnStatus.PendingApproval, created.Status);
        Assert.Equal("PR-2026-000001", created.ReturnNumber);
        Assert.Equal(1, created.BranchId);
        Assert.Equal(38m, created.TotalAmount);   // 10 x 2 + 6 x 3
        Assert.Equal(2m, created.Items.Single(i => i.ProductId == rig.Plain.Id).UnitCost);
        Assert.Equal(60m, rig.Balance(rig.Plain));
        Assert.Equal(60m, rig.Balance(rig.Tracked));
        Assert.Empty(rig.Stock.Movements);
        Assert.Single(rig.Audit.Entries, e => e.Action == "PurchaseReturn.Create");
    }

    [Fact]
    public async Task Create_NumbersGoUpOneByOne()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();

        await rig.Service.CreateAsync(rig.Request("a", rig.PlainLine(1m)));
        await rig.Service.CreateAsync(rig.Request("b", rig.PlainLine(1m)));

        Assert.Equal(new[] { "PR-2026-000001", "PR-2026-000002" }, rig.Returns.Returns.Select(r => r.ReturnNumber).ToArray());
    }

    [Fact]
    public async Task Create_MoreThanWasReceived_IsRefused()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", rig.PlainLine(60.001m))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", rig.PlainLine(61m))));

        Assert.Empty(rig.Returns.Returns);
    }

    [Fact]
    public async Task Create_PendingReturnsCountTowardsWhatCanStillGoBack_CancelledOnesDoNot()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        int first = await rig.Service.CreateAsync(rig.Request("a", rig.PlainLine(50m)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("b", rig.PlainLine(11m))));
        var lines = await rig.Service.GetReturnableLinesAsync(rig.Purchase.Id);
        Assert.Equal(10m, lines.Single(l => l.PurchaseItemId == rig.PlainItem.Id).Returnable);
        Assert.Equal(50m, lines.Single(l => l.PurchaseItemId == rig.PlainItem.Id).AlreadyReturned);

        await rig.Service.CancelAsync(first);

        await rig.Service.CreateAsync(rig.Request("b", rig.PlainLine(60m)));   // the cancelled return gave its quantity back
    }

    [Fact]
    public async Task Create_NeedsAReasonAndAtLeastOneLine()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("  ", rig.PlainLine(1m))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", new RequestedReturnLine(999, 1m, null))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", rig.PlainLine(0m))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", rig.PlainLine(1.0001m))));
    }

    [Fact]
    public async Task Create_ABatchStockedLineNeedsItsBatch_AndOnlyThatProductsBatch()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        var foreign = new ProductBatch(rig.Plain.Id, "X1", Today.AddDays(50), null, 1m);
        await rig.Batches.AddBatchAsync(foreign);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", new RequestedReturnLine(rig.TrackedItem.Id, 5m, null))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", new RequestedReturnLine(rig.TrackedItem.Id, 5m, foreign.Id))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", new RequestedReturnLine(rig.PlainItem.Id, 5m, rig.Batch1.Id))));
    }

    [Fact]
    public async Task Create_WhenTheBatchHoldsLessThanReturned_OrTheStockIsGone_IsRefused()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", rig.TrackedLine(21m, rig.Batch2))));   // B2 holds 20

        (await rig.Stock.GetBalanceAsync(rig.Plain.Id))!.Decrease(55m);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(rig.Request("x", rig.PlainLine(10m))));   // only 5 left
        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Empty(rig.Returns.Returns);
    }

    [Fact]
    public async Task Create_OnAnOrderThatWasNotReceived_IsRefused()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        var pending = Purchase.CreateOrder(1, 1, 7, "PO-2", Today);
        typeof(Purchase).GetProperty(nameof(Purchase.Id))!.SetValue(pending, 2);
        rig.Orders.Add(pending);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(new CreatePurchaseReturnRequest(2, "x", new[] { rig.PlainLine(1m) })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(new CreatePurchaseReturnRequest(77, "x", new[] { rig.PlainLine(1m) })));
    }

    // ------------------------------------------------------------ approving

    [Fact]
    public async Task Approve_TakesTheGoodsOutOfStockAndTheBatch_AndCreditsTheSupplier()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        int id = await rig.Service.CreateAsync(rig.Request("Damaged", rig.PlainLine(10m), rig.TrackedLine(15m, rig.Batch1)));
        decimal owedBefore = (await rig.Account.GetBalancesAsync()).Single().Remaining;   // 2 x 90 + 2 x 60 = 300

        await rig.Service.ApproveAsync(id);

        Assert.Equal(PurchaseReturnStatus.Approved, rig.Returns.Returns.Single().Status);
        Assert.Equal(50m, rig.Balance(rig.Plain));
        Assert.Equal(45m, rig.Balance(rig.Tracked));
        Assert.Equal(25m, rig.InBatch(rig.Batch1));
        Assert.Equal(20m, rig.InBatch(rig.Batch2));   // the other batch is untouched

        var plain = rig.Stock.Movements.Single(m => m.ProductId == rig.Plain.Id);
        Assert.Equal(StockMovementType.SupplierReturn, plain.Type);
        Assert.Equal(-10m, plain.QuantityChange);
        Assert.Null(plain.BatchId);
        var tracked = rig.Stock.Movements.Single(m => m.ProductId == rig.Tracked.Id);
        Assert.Equal(-15m, tracked.QuantityChange);
        Assert.Equal(rig.Batch1.Id, tracked.BatchId);

        Assert.Equal(300m, owedBefore);
        Assert.Equal(300m - 65m, (await rig.Account.GetBalancesAsync()).Single().Remaining);   // 10 x 2 + 15 x 3 credited
        Assert.Single(rig.Audit.Entries, e => e.Action == "PurchaseReturn.Approve");
    }

    [Fact]
    public async Task Approve_ABatchThatHasExpired_CanStillBeSentBack()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        var expired = new ProductBatch(rig.Tracked.Id, "OLD", Today.AddDays(-30), null, 3m);
        await rig.Batches.AddBatchAsync(expired);
        await rig.Batches.AddStockAsync(new BatchStock(1, expired.Id, 5m));
        (await rig.Stock.GetBalanceAsync(rig.Tracked.Id))!.Increase(5m);
        int id = await rig.Service.CreateAsync(rig.Request("Expired", rig.TrackedLine(5m, expired)));

        await rig.Service.ApproveAsync(id);

        Assert.Equal(0m, rig.InBatch(expired));
        Assert.Equal(60m, rig.Balance(rig.Tracked));
    }

    [Fact]
    public async Task Approve_WhenTheStockWasSoldInTheMeantime_IsRefusedAndNothingChanges()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        int id = await rig.Service.CreateAsync(rig.Request("Damaged", rig.PlainLine(10m)));
        (await rig.Stock.GetBalanceAsync(rig.Plain.Id))!.Decrease(55m);   // 5 left

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ApproveAsync(id));

        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Equal(PurchaseReturnStatus.PendingApproval, rig.Returns.Returns.Single().Status);
        Assert.Equal(5m, rig.Balance(rig.Plain));
        Assert.Empty(rig.Stock.Movements);
        Assert.Equal(0m, (await rig.Account.GetBalancesAsync()).Single().Returns);
    }

    [Fact]
    public async Task Approve_Twice_TakesTheGoodsOutOnlyOnce()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        int id = await rig.Service.CreateAsync(rig.Request("Damaged", rig.PlainLine(10m)));

        await rig.Service.ApproveAsync(id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ApproveAsync(id));

        Assert.Equal(50m, rig.Balance(rig.Plain));
        Assert.Single(rig.Stock.Movements);
    }

    [Fact]
    public async Task Approve_FromAnotherBranch_IsRefused()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        int id = await rig.Service.CreateAsync(rig.Request("Damaged", rig.PlainLine(10m)));
        rig.Branch.BranchId = 2;

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ApproveAsync(id));

        Assert.Equal(PurchaseReturnStatus.PendingApproval, rig.Returns.Returns.Single().Status);
        Assert.Equal(60m, rig.Balance(rig.Plain));
    }

    // ------------------------------------------------------------ cancelling and permissions

    [Fact]
    public async Task Cancel_OnlyAPendingReturn_AndNothingMoves()
    {
        var rig = new Rig();
        await rig.SeedStockAsync();
        int pending = await rig.Service.CreateAsync(rig.Request("a", rig.PlainLine(10m)));
        int approved = await rig.Service.CreateAsync(rig.Request("b", rig.PlainLine(5m)));
        await rig.Service.ApproveAsync(approved);

        await rig.Service.CancelAsync(pending);

        Assert.Equal(PurchaseReturnStatus.Cancelled, rig.Returns.Returns.Single(r => r.Id == pending).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CancelAsync(approved));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ApproveAsync(pending));
        Assert.Equal(55m, rig.Balance(rig.Plain));   // only the approved 5 left
    }

    [Fact]
    public async Task EachStepNeedsItsOwnPermission()
    {
        var creator = new Rig(PermissionCodes.Purchases.Return);
        await creator.SeedStockAsync();
        int id = await creator.Service.CreateAsync(creator.Request("x", creator.PlainLine(1m)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => creator.Service.ApproveAsync(id));

        var approver = new Rig(PermissionCodes.Purchases.Approve);
        await approver.SeedStockAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => approver.Service.CreateAsync(approver.Request("x", approver.PlainLine(1m))));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => approver.Service.CancelAsync(1));
    }

    // ------------------------------------------------------------ the entities

    [Fact]
    public void Return_RulesOfTheEntity()
    {
        var now = DateTime.UtcNow;
        Assert.Throws<ArgumentException>(() => new PurchaseReturn(1, 1, 1, "PR-1", "  ", 7, now));
        Assert.Throws<ArgumentException>(() => new PurchaseReturn(1, 1, 1, "", "reason", 7, now));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PurchaseReturn(1, 1, 0, "PR-1", "reason", 7, now));

        var r = new PurchaseReturn(1, 1, 1, "PR-1", "reason", 7, now);
        Assert.Throws<InvalidOperationException>(() => r.Approve(7, now));   // no lines

        r.AddItem(new PurchaseReturnItem(5, 1, "Drug", 2m, 1.5m, null));
        Assert.Throws<InvalidOperationException>(() => r.AddItem(new PurchaseReturnItem(5, 1, "Drug", 1m, 1.5m, null)));   // the same order line twice
        Assert.Equal(3m, r.TotalAmount);

        r.Approve(7, now);
        Assert.Throws<InvalidOperationException>(() => r.Approve(7, now));
        Assert.Throws<InvalidOperationException>(() => r.Cancel(7, now));
        Assert.Throws<InvalidOperationException>(() => r.AddItem(new PurchaseReturnItem(6, 1, "Drug", 1m, 1m, null)));
    }

    [Fact]
    public void ReturnItem_RejectsBadValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PurchaseReturnItem(1, 1, "Drug", 0m, 1m, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PurchaseReturnItem(1, 1, "Drug", 1.0001m, 1m, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PurchaseReturnItem(1, 1, "Drug", 1m, -1m, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PurchaseReturnItem(1, 1, "Drug", 1m, 1m, 0));
        Assert.Equal(3.33m, new PurchaseReturnItem(1, 1, "Drug", 1m, 3.3333m, null).LineTotal);
    }
}
