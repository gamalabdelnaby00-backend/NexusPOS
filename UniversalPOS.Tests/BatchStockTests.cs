using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>A clock the tests can move, so expiry is exercised on exact days.</summary>
public sealed class BatchTestClock : TimeProvider
{
    private DateTimeOffset _now;

    public BatchTestClock(DateTime localDate) => Set(localDate);

    public void Set(DateTime localDate) => _now = new DateTimeOffset(DateTime.SpecifyKind(localDate.Date.AddHours(12), DateTimeKind.Utc));

    public override DateTimeOffset GetUtcNow() => _now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

/// <summary>FEFO selling, the expiry block, returns into the original batches, and receiving a batch.</summary>
public sealed class BatchStockTests
{
    private static readonly DateTime Today = new(2026, 12, 1);

    private sealed class Rig
    {
        public FakeProductRepository Products { get; } = new();
        public FakeStockRepository Stock { get; } = new();
        public FakeBatchRepository Batches { get; }
        public BatchTestClock Clock { get; } = new(Today);
        public BatchInventoryService Service { get; }
        public Product Product { get; }

        public Rig(bool tracked = true)
        {
            Batches = new FakeBatchRepository(Products);
            Product = new Product("Panadol", 30m, "PAN001", 1, costPrice: 20m);
            Products.Add(Product);
            Product.SetBatchTracking(tracked);
            Stock.AddProduct(Product.Id);
            Service = new BatchInventoryService(Batches, Stock, Clock);
        }

        /// <summary>Adds a batch holding <paramref name="quantity"/> in branch 1.</summary>
        public async Task<ProductBatch> BatchAsync(string number, DateTime? expiry, decimal quantity, decimal cost = 10m)
        {
            var batch = new ProductBatch(Product.Id, number, expiry, null, cost);
            await Batches.AddBatchAsync(batch);
            await Batches.AddStockAsync(new BatchStock(1, batch.Id, quantity));
            return batch;
        }

        public Task SetBalanceAsync(decimal quantity) => Stock.AddBalanceAsync(new StockBalance(Product.Id, quantity));

        public BatchStock StockOf(ProductBatch batch) => Batches.Stocks.Single(s => s.BatchId == batch.Id);
    }

    private static SaleItem Line(Rig rig, decimal quantity, int id = 0)
    {
        var item = new SaleItem(rig.Product.Id, 30m, quantity, 20m);
        typeof(SaleItem).GetProperty(nameof(SaleItem.Id))!.SetValue(item, id);
        return item;
    }

    // ------------------------------------------------------------ FEFO

    [Fact]
    public async Task Sale_TakesTheBatchThatExpiresFirst()
    {
        var rig = new Rig();
        var later = await rig.BatchAsync("A", Today.AddDays(30), 5m);
        var sooner = await rig.BatchAsync("B", Today.AddDays(10), 5m);
        var latest = await rig.BatchAsync("C", Today.AddDays(60), 5m);
        await rig.SetBalanceAsync(15m);

        var parts = await rig.Service.AllocateForSaleAsync(Line(rig, 7m));

        Assert.Equal(new[] { (sooner.Id, 5m), (later.Id, 2m) }, parts.Select(p => (p.BatchId!.Value, p.Quantity)).ToArray());
        Assert.Equal(0m, rig.StockOf(sooner).Quantity);
        Assert.Equal(3m, rig.StockOf(later).Quantity);
        Assert.Equal(5m, rig.StockOf(latest).Quantity);
        Assert.Equal(2, rig.Batches.SaleItemBatches.Count);
    }

    [Fact]
    public async Task Sale_RecordsTheBatchCostItSoldAt()
    {
        var rig = new Rig();
        var batch = await rig.BatchAsync("A", Today.AddDays(30), 5m, cost: 12.5m);
        await rig.SetBalanceAsync(5m);

        await rig.Service.AllocateForSaleAsync(Line(rig, 2m));

        var row = Assert.Single(rig.Batches.SaleItemBatches);
        Assert.Equal(batch.Id, row.BatchId);
        Assert.Equal(12.5m, row.UnitCost);
        Assert.Equal(2m, row.Quantity);
    }

    [Fact]
    public async Task Sale_StockWithNoBatchIsSoldAfterTheBatches()
    {
        var rig = new Rig();
        var batch = await rig.BatchAsync("A", Today.AddDays(30), 2m);
        await rig.SetBalanceAsync(6m);   // 2 in the batch, 4 that never had one

        var parts = await rig.Service.AllocateForSaleAsync(Line(rig, 5m));

        Assert.Equal(2, parts.Count);
        Assert.Equal(batch.Id, parts[0].BatchId);
        Assert.Equal(2m, parts[0].Quantity);
        Assert.Null(parts[1].BatchId);
        Assert.Equal(3m, parts[1].Quantity);
        Assert.Null(rig.Batches.SaleItemBatches.Last().BatchId);
    }

    [Fact]
    public async Task Sale_TwoLinesOfTheSameProduct_ShareTheBatchesInOrder()
    {
        var rig = new Rig();
        var sooner = await rig.BatchAsync("B", Today.AddDays(10), 5m);
        var later = await rig.BatchAsync("A", Today.AddDays(30), 5m);
        await rig.SetBalanceAsync(10m);

        await rig.Service.AllocateForSaleAsync(Line(rig, 4m, id: 1));
        var second = await rig.Service.AllocateForSaleAsync(Line(rig, 4m, id: 2));

        Assert.Equal(new[] { (sooner.Id, 1m), (later.Id, 3m) }, second.Select(p => (p.BatchId!.Value, p.Quantity)).ToArray());
        Assert.Equal(0m, rig.StockOf(sooner).Quantity);
        Assert.Equal(2m, rig.StockOf(later).Quantity);
    }

    // ------------------------------------------------------------ expiry

    [Fact]
    public async Task Sale_NeverTakesAnExpiredBatch()
    {
        var rig = new Rig();
        var expired = await rig.BatchAsync("OLD", Today.AddDays(-1), 5m);
        var valid = await rig.BatchAsync("NEW", Today.AddDays(30), 3m);
        await rig.SetBalanceAsync(8m);

        var parts = await rig.Service.AllocateForSaleAsync(Line(rig, 3m));

        Assert.Equal(valid.Id, Assert.Single(parts).BatchId);
        Assert.Equal(5m, rig.StockOf(expired).Quantity);
    }

    [Fact]
    public async Task EnsureSellable_WhenOnlyExpiredStockIsLeft_SaysSoAndNotInsufficient()
    {
        var rig = new Rig();
        await rig.BatchAsync("OLD", Today.AddDays(-1), 5m);
        await rig.BatchAsync("NEW", Today.AddDays(30), 3m);
        await rig.SetBalanceAsync(8m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.EnsureSellableAsync(rig.Product.Id, 4m));
        Assert.Equal(ServiceErrors.StockExpired, ServiceErrors.GetCode(ex));

        await rig.Service.EnsureSellableAsync(rig.Product.Id, 3m);   // exactly what has not expired is fine
    }

    [Fact]
    public async Task EnsureSellable_MoreThanIsOnHand_IsInsufficientStock()
    {
        var rig = new Rig();
        await rig.BatchAsync("NEW", Today.AddDays(30), 3m);
        await rig.SetBalanceAsync(3m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.EnsureSellableAsync(rig.Product.Id, 4m));

        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
    }

    [Fact]
    public async Task Batch_CanStillBeSoldOnItsExpiryDate_ButNotTheDayAfter()
    {
        var rig = new Rig();
        await rig.BatchAsync("A", Today, 5m);
        await rig.SetBalanceAsync(5m);

        await rig.Service.EnsureSellableAsync(rig.Product.Id, 5m);

        rig.Clock.Set(Today.AddDays(1));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.EnsureSellableAsync(rig.Product.Id, 1m));
        Assert.Equal(ServiceErrors.StockExpired, ServiceErrors.GetCode(ex));
    }

    [Fact]
    public async Task EnsureSellable_ProductNotStockedByBatch_IsLeftToTheBalanceCheck()
    {
        var rig = new Rig(tracked: false);
        await rig.BatchAsync("OLD", Today.AddDays(-10), 5m);   // even a stray expired batch does not matter for a plain product
        await rig.SetBalanceAsync(5m);

        await rig.Service.EnsureSellableAsync(rig.Product.Id, 5m);
    }

    // ------------------------------------------------------------ returns

    [Fact]
    public async Task Return_GoesBackIntoTheBatchesItCameFrom_InTheOrderTheyWereTaken()
    {
        var rig = new Rig();
        var sooner = await rig.BatchAsync("B", Today.AddDays(10), 5m);
        var later = await rig.BatchAsync("A", Today.AddDays(30), 5m);
        await rig.SetBalanceAsync(10m);
        await rig.Service.AllocateForSaleAsync(Line(rig, 7m, id: 9));   // 5 from B, 2 from A

        var first = await rig.Service.RestoreForReturnAsync(9, 6m);

        Assert.Equal(new[] { (sooner.Id, 5m), (later.Id, 1m) }, first.Select(p => (p.BatchId!.Value, p.Quantity)).ToArray());
        Assert.Equal(5m, rig.StockOf(sooner).Quantity);
        Assert.Equal(4m, rig.StockOf(later).Quantity);   // 3 left + 1 back

        var second = await rig.Service.RestoreForReturnAsync(9, 1m);
        Assert.Equal(later.Id, Assert.Single(second).BatchId);
        Assert.Equal(5m, rig.StockOf(later).Quantity);
    }

    [Fact]
    public async Task Return_MoreThanWasTakenFromBatches_PutsTheRestBackAsStockWithNoBatch()
    {
        var rig = new Rig();
        await rig.BatchAsync("A", Today.AddDays(30), 2m);
        await rig.SetBalanceAsync(2m);
        await rig.Service.AllocateForSaleAsync(Line(rig, 2m, id: 3));

        var parts = await rig.Service.RestoreForReturnAsync(3, 3m);

        Assert.Equal(2, parts.Count);
        Assert.Equal(2m, parts[0].Quantity);
        Assert.Null(parts[1].BatchId);
        Assert.Equal(1m, parts[1].Quantity);
    }

    [Fact]
    public async Task Return_OfALineSoldBeforeBatches_IsStockWithNoBatch()
    {
        var rig = new Rig();

        var parts = await rig.Service.RestoreForReturnAsync(77, 4m);

        Assert.Null(Assert.Single(parts).BatchId);
        Assert.Equal(4m, parts[0].Quantity);
    }

    [Fact]
    public async Task Return_IntoABatchThatHasSinceExpired_KeepsTheBatchData()
    {
        var rig = new Rig();
        var batch = await rig.BatchAsync("A", Today.AddDays(2), 5m);
        await rig.SetBalanceAsync(5m);
        await rig.Service.AllocateForSaleAsync(Line(rig, 5m, id: 4));

        rig.Clock.Set(Today.AddDays(10));   // the batch has expired by the time the customer comes back
        var parts = await rig.Service.RestoreForReturnAsync(4, 2m);

        Assert.Equal(batch.Id, Assert.Single(parts).BatchId);
        Assert.Equal(2m, rig.StockOf(batch).Quantity);
        Assert.True(batch.IsExpiredOn(rig.Clock.GetLocalNow().Date));   // it comes back as expired stock, not as sellable
    }

    [Fact]
    public void SaleItemBatch_CannotReturnMoreThanItHolds()
    {
        var row = new SaleItemBatch(1, 5, 3m, 10m);

        row.MarkReturned(2m);
        Assert.Equal(1m, row.ReturnableQuantity);
        Assert.Throws<ArgumentOutOfRangeException>(() => row.MarkReturned(1.5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => row.MarkReturned(0m));
    }

    // ------------------------------------------------------------ completing a sale

    private static async Task<(Sale Sale, FakeSaleRepository Sales)> DraftAsync(Rig rig, decimal quantity)
    {
        var sales = new FakeSaleRepository();
        var sale = new Sale();
        sale.AssignContextWithoutShift(1, Guid.NewGuid());
        sale.AddItem(new SaleItem(rig.Product.Id, 30m, quantity, 20m));
        sale.AddPayment(new Payment(sale.TotalAmount, PaymentMethod.Cash));
        await sales.AddAsync(sale);
        return (sale, sales);
    }

    [Fact]
    public async Task CompleteSale_TakesFromTheEarliestBatches_AndKeepsOneMovementPerBatch()
    {
        var rig = new Rig();
        var sooner = await rig.BatchAsync("B", Today.AddDays(10), 5m);
        var later = await rig.BatchAsync("A", Today.AddDays(30), 5m);
        await rig.SetBalanceAsync(10m);
        var (sale, sales) = await DraftAsync(rig, 7m);

        await new CompleteSaleService(sales, rig.Stock, new FakeUnitOfWork(), null, null, null, rig.Service).ExecuteAsync(sale.Id);

        Assert.Equal(SaleReturnStatus.Completed, sale.Status);
        Assert.Equal(3m, (await rig.Stock.GetBalanceAsync(rig.Product.Id))!.Quantity);
        Assert.Equal(0m, rig.StockOf(sooner).Quantity);
        Assert.Equal(3m, rig.StockOf(later).Quantity);
        Assert.Equal(new[] { (int?)sooner.Id, later.Id }, rig.Stock.Movements.Select(m => m.BatchId).ToArray());
        Assert.Equal(new[] { -5m, -2m }, rig.Stock.Movements.Select(m => m.QuantityChange).ToArray());
    }

    [Fact]
    public async Task CompleteSale_WithOnlyExpiredStock_IsRefusedAndNothingChanges()
    {
        var rig = new Rig();
        var expired = await rig.BatchAsync("OLD", Today.AddDays(-3), 5m);
        await rig.SetBalanceAsync(5m);
        var (sale, sales) = await DraftAsync(rig, 2m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new CompleteSaleService(sales, rig.Stock, new FakeUnitOfWork(), null, null, null, rig.Service).ExecuteAsync(sale.Id));

        Assert.Equal(ServiceErrors.StockExpired, ServiceErrors.GetCode(ex));
        Assert.Equal(SaleReturnStatus.Draft, sale.Status);
        Assert.Equal(5m, (await rig.Stock.GetBalanceAsync(rig.Product.Id))!.Quantity);
        Assert.Equal(5m, rig.StockOf(expired).Quantity);
        Assert.Empty(rig.Stock.Movements);
        Assert.Empty(rig.Batches.SaleItemBatches);
    }

    [Fact]
    public async Task CompleteSale_ProductNotStockedByBatch_KeepsTheSingleMovement()
    {
        var rig = new Rig(tracked: false);
        await rig.SetBalanceAsync(10m);
        var (sale, sales) = await DraftAsync(rig, 4m);

        await new CompleteSaleService(sales, rig.Stock, new FakeUnitOfWork(), null, null, null, rig.Service).ExecuteAsync(sale.Id);

        var movement = Assert.Single(rig.Stock.Movements);
        Assert.Null(movement.BatchId);
        Assert.Equal(-4m, movement.QuantityChange);
        Assert.Empty(rig.Batches.SaleItemBatches);
    }

    [Fact]
    public async Task AddProduct_WhenOnlyExpiredStockIsLeft_IsRefused()
    {
        var rig = new Rig();
        await rig.BatchAsync("OLD", Today.AddDays(-1), 5m);
        await rig.BatchAsync("NEW", Today.AddDays(30), 3m);
        await rig.SetBalanceAsync(8m);
        var sales = new FakeSaleRepository();
        var sale = new Sale();
        sale.AssignContextWithoutShift(1, Guid.NewGuid());
        await sales.AddAsync(sale);
        var add = new AddProductToSaleService(sales, rig.Products, null, rig.Stock, new FakeUnitOfWork(), null, null, rig.Service);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => add.ExecuteAsync(sale.Id, "PAN001", 4m));

        Assert.Equal(ServiceErrors.StockExpired, ServiceErrors.GetCode(ex));
        Assert.Empty(sale.Items);

        await add.ExecuteAsync(sale.Id, "PAN001", 3m);
        Assert.Equal(3m, Assert.Single(sale.Items).Quantity);
    }

    // ------------------------------------------------------------ receiving a batch

    private sealed record ReceiptRig(Rig Rig, BatchReceiptService Service, FakeAuditLogRepository Audit);

    private static ReceiptRig BuildReceipt(bool tracked = true, params string[] permissions)
    {
        var rig = new Rig(tracked);
        var session = new CurrentUserSession();
        session.SignIn(7, "user", "User", new[] { "Manager" }, permissions.Length > 0 ? permissions : new[] { PermissionCodes.Inventory.ReceiveStock });
        var audit = new FakeAuditLogRepository();
        var service = new BatchReceiptService(rig.Batches, rig.Stock, audit, new FakeUnitOfWork(), session, new PermissionChecker(session), rig.Clock);
        return new ReceiptRig(rig, service, audit);
    }

    private static ReceiveBatchCommand Command(Rig rig, string number = "LOT-1", int expiresInDays = 90, decimal quantity = 10m,
        decimal cost = 2m, DateTime? production = null) =>
        new(rig.Product.Id, number, Today.AddDays(expiresInDays), production, quantity, cost);

    [Fact]
    public async Task Receive_NewBatch_AddsTheBatchTheStockAndAMovementLinkedToIt()
    {
        var r = BuildReceipt();

        int id = await r.Service.ReceiveAsync(Command(r.Rig));

        var batch = Assert.Single(r.Rig.Batches.Batches);
        Assert.Equal(id, batch.Id);
        Assert.Equal("LOT-1", batch.BatchNumber);
        Assert.Equal(Today.AddDays(90), batch.ExpiryDate);
        Assert.Equal(2m, batch.UnitCost);
        Assert.Equal(10m, r.Rig.StockOf(batch).Quantity);
        Assert.Equal(10m, (await r.Rig.Stock.GetBalanceAsync(r.Rig.Product.Id))!.Quantity);
        var movement = Assert.Single(r.Rig.Stock.Movements);
        Assert.Equal(batch.Id, movement.BatchId);
        Assert.Equal(10m, movement.QuantityChange);
        Assert.Single(r.Audit.Entries, e => e.Action == "Batch.Receive");
    }

    [Fact]
    public async Task Receive_SameBatchAgain_AddsToItAndAveragesTheCost()
    {
        var r = BuildReceipt();
        await r.Service.ReceiveAsync(Command(r.Rig, quantity: 10m, cost: 2m));

        await r.Service.ReceiveAsync(Command(r.Rig, quantity: 10m, cost: 4m));

        var batch = Assert.Single(r.Rig.Batches.Batches);
        Assert.Equal(20m, r.Rig.StockOf(batch).Quantity);
        Assert.Equal(3m, batch.UnitCost);
        Assert.Equal(20m, (await r.Rig.Stock.GetBalanceAsync(r.Rig.Product.Id))!.Quantity);
    }

    [Fact]
    public async Task Receive_SameBatchWithAnotherExpiry_IsRefused()
    {
        var r = BuildReceipt();
        await r.Service.ReceiveAsync(Command(r.Rig, expiresInDays: 90));

        await Assert.ThrowsAsync<InvalidOperationException>(() => r.Service.ReceiveAsync(Command(r.Rig, expiresInDays: 120)));

        Assert.Equal(10m, r.Rig.StockOf(r.Rig.Batches.Batches.Single()).Quantity);
    }

    [Theory]
    [InlineData("  ", 90, 10, 2)]       // no batch number
    [InlineData("OPENING", 90, 10, 2)]  // reserved for the opening stock
    [InlineData("opening", 90, 10, 2)]
    [InlineData("LOT-1", -1, 10, 2)]    // already expired
    [InlineData("LOT-1", 90, 0, 2)]     // nothing received
    [InlineData("LOT-1", 90, -3, 2)]
    [InlineData("LOT-1", 90, 10, -1)]   // negative cost
    public async Task Receive_InvalidInput_IsRefused_AndNothingChanges(string number, int expiresInDays, decimal quantity, decimal cost)
    {
        var r = BuildReceipt();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => r.Service.ReceiveAsync(Command(r.Rig, number, expiresInDays, quantity, cost)));

        Assert.Empty(r.Rig.Batches.Batches);
        Assert.Empty(r.Rig.Batches.Stocks);
        Assert.Empty(r.Rig.Stock.Movements);
    }

    [Fact]
    public async Task Receive_QuantityWithTooManyDecimals_OrProductionAfterExpiry_IsRefused()
    {
        var r = BuildReceipt();

        await Assert.ThrowsAsync<InvalidOperationException>(() => r.Service.ReceiveAsync(Command(r.Rig, quantity: 1.0001m)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => r.Service.ReceiveAsync(Command(r.Rig, production: Today.AddDays(200))));
        Assert.Empty(r.Rig.Batches.Batches);
    }

    [Fact]
    public async Task Receive_ForAProductNotStockedByBatch_IsRefused()
    {
        var r = BuildReceipt(tracked: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => r.Service.ReceiveAsync(Command(r.Rig)));

        Assert.Empty(r.Rig.Batches.Batches);
    }

    [Fact]
    public async Task Receive_NeedsThePermission()
    {
        var r = BuildReceipt(true, PermissionCodes.Inventory.ViewBalances);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => r.Service.ReceiveAsync(Command(r.Rig)));

        Assert.Empty(r.Rig.Batches.Batches);
    }
}
