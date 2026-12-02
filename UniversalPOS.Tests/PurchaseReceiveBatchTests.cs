using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Stock;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>Receiving a purchase order: lines of batch-stocked products arrive batch by batch, everything else as before.</summary>
public sealed class PurchaseReceiveBatchTests
{
    private static readonly DateTime Today = new(2026, 12, 1);
    private static readonly DateTime Approved = new(2026, 11, 5, 9, 0, 0, DateTimeKind.Utc);

    private sealed class FakePurchaseOrders : UniversalPOS.Application.Abstractions.Repositories.IPurchaseOrderRepository
    {
        public Purchase? Order { get; set; }
        public Task<Purchase?> GetByIdAsync(int id) => Task.FromResult(Order);
        public Task SaveChangesAsync() => Task.CompletedTask;
        public Task<PurchaseOrderNames> GetNamesAsync(Purchase purchase) =>
            Task.FromResult(new PurchaseOrderNames("Supplier", null, null, "Branch", "Creator", null, null, null));

        public Task<int> NextSequenceAsync(string sequenceName) => throw new NotSupportedException();
        public Task AddAsync(Purchase purchase) => throw new NotSupportedException();
        public Task<PurchaseProductData?> FindProductAsync(string codeOrBarcode) => throw new NotSupportedException();
        public Task<PurchaseProductData?> GetProductAsync(int productId) => throw new NotSupportedException();
        public Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term, int take) => throw new NotSupportedException();
        public Task<bool> SupplierIsActiveAsync(int supplierId) => throw new NotSupportedException();
        public Task<PurchaseUserContext?> GetUserContextAsync(int userId) => throw new NotSupportedException();
        public Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter filter) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, PurchaseProductSnapshot>> GetProductSnapshotsAsync(IReadOnlyCollection<int> productIds) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, decimal>> GetSoldQuantitiesAsync(IReadOnlyCollection<int> productIds, DateTime fromLocal) => throw new NotSupportedException();
    }

    private sealed class Rig
    {
        public FakeProductRepository Products { get; } = new();
        public FakeStockRepository Stock { get; } = new();
        public FakeBatchRepository Batches { get; }
        public FakePurchaseOrders Orders { get; } = new();
        public Product Tracked { get; }
        public Product Plain { get; }
        public Purchase Order { get; }
        public PurchaseItem TrackedItem { get; }
        public PurchaseItem PlainItem { get; }
        public PurchaseOrderService Service { get; }

        public Rig(bool configured = true)
        {
            Batches = new FakeBatchRepository(Products);
            Tracked = new Product("Panadol", 30m, "PAN001", 1, costPrice: 20m);
            Plain = new Product("Soap", 10m, "SOAP1", 1);
            Products.Add(Tracked);
            Products.Add(Plain);
            Tracked.SetBatchTracking(true);
            Stock.AddProduct(Tracked.Id);
            Stock.AddProduct(Plain.Id);

            // a box of 30 base units at 90 per box: the base unit costs 3
            TrackedItem = Item(Tracked, 1);
            PlainItem = Item(Plain, 2);
            Order = Purchase.CreateOrder(supplierId: 1, branchId: 1, createdByUserId: 7, orderNumber: "PO-2026-000001", createdAtUtc: Approved);
            Order.AddItem(TrackedItem);
            Order.AddItem(PlainItem);
            Order.Approve(3, Approved);
            Orders.Order = Order;

            var session = new CurrentUserSession();
            session.SignIn(7, "user", "User", new[] { "Manager" }, new[] { PermissionCodes.Purchases.Receive, PermissionCodes.Purchases.View, PermissionCodes.Inventory.ReceiveStock });
            var permissions = new PermissionChecker(session);
            var audit = new FakeAuditLogRepository();
            var uow = new FakeUnitOfWork();
            var clock = new BatchTestClock(Today);

            BatchInventoryService? inventory = configured ? new BatchInventoryService(Batches, Stock, clock) : null;
            BatchReceiptService? receipts = configured ? new BatchReceiptService(Batches, Stock, audit, uow, session, permissions, clock) : null;
            Service = new PurchaseOrderService(Orders, new StockService(Stock), audit, uow, session, permissions, clock, inventory, receipts);
        }

        private static PurchaseItem Item(Product product, int id)
        {
            var item = new PurchaseItem(product.Id, "P" + product.Id, product.Name, "Box", "علبة", "Box", 30m, 90m, 2m);
            typeof(PurchaseItem).GetProperty(nameof(PurchaseItem.Id))!.SetValue(item, id);
            return item;
        }

        public ReceivedBatchLine Batch(string number, decimal quantity, int expiresInDays = 365) =>
            new(TrackedItem.Id, number, Today.AddDays(expiresInDays), null, quantity);

        public decimal Balance(Product product) => Stock.GetBalanceAsync(product.Id).Result?.Quantity ?? 0m;
    }

    [Fact]
    public async Task Receive_BatchStockedLine_BecomesItsBatchesWithTheBaseUnitCost()
    {
        var rig = new Rig();

        await rig.Service.ReceiveAsync(1, new[] { rig.Batch("LOT-A", 40m, 200), rig.Batch("LOT-B", 20m, 400) });

        Assert.Equal(PurchaseStatus.Received, rig.Order.Status);
        Assert.Equal(2, rig.Batches.Batches.Count);
        Assert.All(rig.Batches.Batches, b => Assert.Equal(3m, b.UnitCost));   // 90 per box / 30 units
        Assert.Equal(40m, rig.Batches.Stocks.Single(s => rig.Batches.Batches.Single(b => b.Id == s.BatchId).BatchNumber == "LOT-A").Quantity);
        Assert.Equal(60m, rig.Balance(rig.Tracked));
        var movements = rig.Stock.Movements.Where(m => m.ProductId == rig.Tracked.Id).ToList();
        Assert.Equal(2, movements.Count);
        Assert.All(movements, m => Assert.NotNull(m.BatchId));
        Assert.All(movements, m => Assert.Equal(StockMovementType.PurchaseReceipt, m.Type));
    }

    [Fact]
    public async Task Receive_PlainLines_StillJustIncreaseTheStock()
    {
        var rig = new Rig();

        await rig.Service.ReceiveAsync(1, new[] { rig.Batch("LOT-A", 60m) });

        Assert.Equal(60m, rig.Balance(rig.Plain));   // 2 boxes x 30 units
        var movement = Assert.Single(rig.Stock.Movements, m => m.ProductId == rig.Plain.Id);
        Assert.Null(movement.BatchId);
    }

    [Fact]
    public async Task Receive_WithoutTheBatchesOfABatchStockedLine_IsRefusedAndNothingChanges()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ReceiveAsync(1));

        Assert.Equal(PurchaseStatus.Approved, rig.Order.Status);
        Assert.Empty(rig.Batches.Batches);
        Assert.Empty(rig.Stock.Movements);
        Assert.Equal(0m, rig.Balance(rig.Plain));
    }

    [Fact]
    public async Task Receive_BatchesThatDoNotAddUpToTheLine_AreRefused()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ReceiveAsync(1, new[] { rig.Batch("LOT-A", 59m) }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ReceiveAsync(1, new[] { rig.Batch("LOT-A", 61m) }));

        Assert.Equal(PurchaseStatus.Approved, rig.Order.Status);
        Assert.Empty(rig.Batches.Batches);
    }

    [Fact]
    public async Task Receive_BatchDataForALineThatIsNotBatchStocked_IsRefused()
    {
        var rig = new Rig();
        var stray = new ReceivedBatchLine(rig.PlainItem.Id, "LOT-X", Today.AddDays(100), null, 60m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ReceiveAsync(1, new[] { rig.Batch("LOT-A", 60m), stray }));

        Assert.Equal(PurchaseStatus.Approved, rig.Order.Status);
    }

    [Fact]
    public async Task Receive_ABatchWithAnExpiredDate_IsRefused()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ReceiveAsync(1, new[] { rig.Batch("LOT-A", 60m, expiresInDays: -1) }));
    }

    [Fact]
    public async Task Receive_WithoutBatchServices_KeepsTheOldBehaviour()
    {
        var rig = new Rig(configured: false);

        await rig.Service.ReceiveAsync(1);

        Assert.Equal(PurchaseStatus.Received, rig.Order.Status);
        Assert.Equal(60m, rig.Balance(rig.Tracked));
        Assert.Empty(rig.Batches.Batches);
    }

    [Fact]
    public async Task Details_MarkWhichLinesAreBatchStocked()
    {
        var rig = new Rig();

        var details = await rig.Service.GetDetailsAsync(1);

        Assert.True(details.Lines.Single(l => l.ProductId == rig.Tracked.Id).TracksBatches);
        Assert.False(details.Lines.Single(l => l.ProductId == rig.Plain.Id).TracksBatches);
    }
}
