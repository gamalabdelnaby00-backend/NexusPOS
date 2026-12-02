using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using Xunit;

namespace UniversalPOS.Tests;

public sealed class BatchTrackingTests
{
    // ------------------------------------------------------------ the batch itself

    [Fact]
    public void Batch_RequiresANumberAndAProduct()
    {
        Assert.Throws<ArgumentException>(() => new ProductBatch(1, "  ", null, null, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProductBatch(0, "B1", null, null, 5m));
        Assert.Throws<ArgumentException>(() => new ProductBatch(1, new string('x', ProductBatch.MaxBatchNumberLength + 1), null, null, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProductBatch(1, "B1", null, null, -1m));
    }

    [Fact]
    public void Batch_ProductionCannotBeAfterExpiry() =>
        Assert.Throws<ArgumentException>(() => new ProductBatch(1, "B1", new DateTime(2027, 1, 1), new DateTime(2027, 2, 1), 5m));

    [Fact]
    public void Batch_KeepsDatesWithoutTimeAndTrimsTheNumber()
    {
        var batch = new ProductBatch(1, "  LOT-7 ", new DateTime(2027, 3, 31, 18, 30, 0), new DateTime(2025, 3, 1, 9, 0, 0), 12.5m);

        Assert.Equal("LOT-7", batch.BatchNumber);
        Assert.Equal(new DateTime(2027, 3, 31), batch.ExpiryDate);
        Assert.Equal(new DateTime(2025, 3, 1), batch.ProductionDate);
    }

    [Fact]
    public void Batch_IsStillSellableOnItsExpiryDate_AndExpiredTheDayAfter()
    {
        var batch = new ProductBatch(1, "B1", new DateTime(2026, 12, 31), null, 5m);

        Assert.False(batch.IsExpiredOn(new DateTime(2026, 12, 30)));
        Assert.False(batch.IsExpiredOn(new DateTime(2026, 12, 31, 23, 59, 0)));
        Assert.True(batch.IsExpiredOn(new DateTime(2027, 1, 1)));
        Assert.Equal(1, batch.DaysToExpiry(new DateTime(2026, 12, 30)));
        Assert.Equal(-1, batch.DaysToExpiry(new DateTime(2027, 1, 1)));
    }

    [Fact]
    public void Batch_WithoutAnExpiryDate_NeverExpires()
    {
        var batch = new ProductBatch(1, ProductBatch.OpeningBatchNumber, null, null, 5m, isOpening: true);

        Assert.False(batch.IsExpiredOn(new DateTime(2099, 1, 1)));
        Assert.Null(batch.DaysToExpiry(DateTime.Today));
        Assert.True(batch.IsOpening);
    }

    [Theory]
    [InlineData(null, BatchStatus.NoExpiry)]
    [InlineData("2026-12-31", BatchStatus.Valid)]
    [InlineData("2026-12-30", BatchStatus.Valid)]
    [InlineData("2026-12-29", BatchStatus.Expired)]
    public void Status_OfAnExpiryDate(string? expiry, BatchStatus expected) =>
        Assert.Equal(expected, BatchExpiry.StatusOf(expiry is null ? null : DateTime.Parse(expiry), new DateTime(2026, 12, 30)));

    // ------------------------------------------------------------ the quantity of a batch in a branch

    [Fact]
    public void BatchStock_BranchIsSetOnce()
    {
        var stock = new BatchStock(1, 5m);
        Assert.Equal(0, stock.BranchId);

        stock.AssignBranch(2);
        stock.AssignBranch(2);
        Assert.Equal(2, stock.BranchId);
        Assert.Throws<InvalidOperationException>(() => stock.AssignBranch(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BatchStock(1, 5m).AssignBranch(0));
    }

    [Fact]
    public void BatchStock_CannotGoBelowZero_OrTakeBadQuantities()
    {
        var stock = new BatchStock(2, 1, 5m);

        stock.Decrease(5m);
        Assert.Equal(0m, stock.Quantity);
        Assert.Throws<InvalidOperationException>(() => stock.Decrease(0.001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => stock.Increase(0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => stock.Increase(1.0001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BatchStock(1, -1m));
    }

    // ------------------------------------------------------------ turning tracking on and off

    private sealed record Rig(BatchTrackingService Service, FakeBatchRepository Batches, FakeProductRepository Products,
        FakeAuditLogRepository Audit, Product Product);

    private static Rig Build(string[]? permissions = null, bool signedIn = true)
    {
        var session = new CurrentUserSession();
        if (signedIn)
            session.SignIn(7, "user", "User", new[] { "Manager" }, permissions ?? new[] { PermissionCodes.Products.Edit, PermissionCodes.Inventory.ViewBalances });

        var products = new FakeProductRepository();
        var product = new Product("Panadol", 30m, "PAN001", 1, costPrice: 20m);
        products.Add(product);

        var batches = new FakeBatchRepository(products);
        var audit = new FakeAuditLogRepository();
        var service = new BatchTrackingService(batches, audit, new FakeUnitOfWork(), session, new PermissionChecker(session));
        return new Rig(service, batches, products, audit, product);
    }

    [Fact]
    public async Task TurnOn_GivesExistingStockAnOpeningBatchInEveryBranchThatHoldsSome()
    {
        var rig = Build();
        rig.Batches.Balances.Add((rig.Product.Id, 1, 12m));
        rig.Batches.Balances.Add((rig.Product.Id, 2, 5m));
        rig.Batches.Balances.Add((rig.Product.Id, 3, 0m));   // a branch with nothing gets nothing

        await rig.Service.SetTrackingAsync(rig.Product.Id, true);

        Assert.True(rig.Product.TracksBatches);
        var opening = Assert.Single(rig.Batches.Batches);
        Assert.Equal(ProductBatch.OpeningBatchNumber, opening.BatchNumber);
        Assert.True(opening.IsOpening);
        Assert.Null(opening.ExpiryDate);
        Assert.Equal(20m, opening.UnitCost);   // the product's cost, until a purchase says otherwise
        Assert.Equal(2, rig.Batches.Stocks.Count);
        Assert.Equal(12m, rig.Batches.Stocks.Single(s => s.BranchId == 1).Quantity);
        Assert.Equal(5m, rig.Batches.Stocks.Single(s => s.BranchId == 2).Quantity);
        Assert.Single(rig.Audit.Entries, e => e.Action == "Product.BatchTracking");
    }

    [Fact]
    public async Task TurnOn_WithNoStock_JustSwitchesTheFlag()
    {
        var rig = Build();

        await rig.Service.SetTrackingAsync(rig.Product.Id, true);

        Assert.True(rig.Product.TracksBatches);
        Assert.Empty(rig.Batches.Batches);
        Assert.Empty(rig.Batches.Stocks);
    }

    [Fact]
    public async Task TurnOn_Twice_ChangesNothingTheSecondTime()
    {
        var rig = Build();
        rig.Batches.Balances.Add((rig.Product.Id, 1, 4m));

        await rig.Service.SetTrackingAsync(rig.Product.Id, true);
        await rig.Service.SetTrackingAsync(rig.Product.Id, true);

        Assert.Single(rig.Batches.Batches);
        Assert.Single(rig.Batches.Stocks);
        Assert.Single(rig.Audit.Entries);
    }

    [Fact]
    public async Task TurnOff_IsRefusedWhileBatchesHoldStock()
    {
        var rig = Build();
        rig.Batches.Balances.Add((rig.Product.Id, 1, 4m));
        await rig.Service.SetTrackingAsync(rig.Product.Id, true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.SetTrackingAsync(rig.Product.Id, false));

        Assert.True(rig.Product.TracksBatches);
    }

    [Fact]
    public async Task TurnOff_WorksOnceTheBatchesAreEmpty_AndOnAgainReusesTheOpeningBatch()
    {
        var rig = Build();
        rig.Batches.Balances.Add((rig.Product.Id, 1, 4m));
        await rig.Service.SetTrackingAsync(rig.Product.Id, true);
        rig.Batches.Stocks.Single().Decrease(4m);   // everything was sold

        await rig.Service.SetTrackingAsync(rig.Product.Id, false);
        Assert.False(rig.Product.TracksBatches);

        // stock came in again while tracking was off, then tracking is switched on again
        rig.Batches.Balances.Clear();
        rig.Batches.Balances.Add((rig.Product.Id, 1, 9m));
        await rig.Service.SetTrackingAsync(rig.Product.Id, true);

        Assert.Single(rig.Batches.Batches);
        Assert.Equal(9m, Assert.Single(rig.Batches.Stocks).Quantity);
    }

    [Fact]
    public async Task SetTracking_NeedsThePermission_AndASignedInUser()
    {
        var viewer = Build(new[] { PermissionCodes.Inventory.ViewBalances });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => viewer.Service.SetTrackingAsync(viewer.Product.Id, true));
        Assert.False(viewer.Product.TracksBatches);

        var nobody = Build(signedIn: false);
        await Assert.ThrowsAnyAsync<Exception>(() => nobody.Service.SetTrackingAsync(nobody.Product.Id, true));
    }

    [Fact]
    public async Task SetTracking_UnknownProduct_IsRefused()
    {
        var rig = Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.SetTrackingAsync(999, true));
    }
}
