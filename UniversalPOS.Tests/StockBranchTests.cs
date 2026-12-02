using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>Stock is kept per branch: a balance or a movement belongs to one branch, and a branch without a row has nothing.</summary>
public sealed class StockBranchTests
{
    [Fact]
    public void NewBalance_HasNoBranchUntilItIsSaved() =>
        Assert.Equal(0, new StockBalance(1, 5m).BranchId);

    [Fact]
    public void Balance_AssignBranch_SetsItOnce()
    {
        var balance = new StockBalance(1, 5m);
        balance.AssignBranch(3);
        balance.AssignBranch(3);   // the same branch again changes nothing

        Assert.Equal(3, balance.BranchId);
        Assert.Equal(5m, balance.Quantity);
    }

    [Fact]
    public void Balance_CannotMoveToAnotherBranch()
    {
        var balance = new StockBalance(1, 5m);
        balance.AssignBranch(3);

        Assert.Throws<InvalidOperationException>(() => balance.AssignBranch(4));
        Assert.Equal(3, balance.BranchId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Balance_BranchMustBePositive(int branchId) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StockBalance(1, 5m).AssignBranch(branchId));

    private static StockMovement Movement() =>
        new(1, StockMovementType.Sale, -1m, "Sale", "10", "Stock deducted", 7);

    [Fact]
    public void Movement_AssignBranch_SetsItOnceAndCannotChange()
    {
        var movement = Movement();
        Assert.Equal(0, movement.BranchId);

        movement.AssignBranch(2);
        movement.AssignBranch(2);
        Assert.Equal(2, movement.BranchId);

        Assert.Throws<InvalidOperationException>(() => movement.AssignBranch(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => Movement().AssignBranch(0));
    }

    [Fact]
    public async Task Complete_InABranchThatNeverReceivedTheProduct_IsInsufficientStock_NotAnError()
    {
        var stock = new FakeStockRepository();
        stock.AddProduct(1);   // the product exists, but this branch has no balance row for it
        var sales = new FakeSaleRepository();
        var sale = new Sale();
        sale.AssignContextWithoutShift(1, Guid.NewGuid());
        sale.AddItem(new SaleItem(1, 100m, 1m));
        sale.AddPayment(new Payment(100m, PaymentMethod.Cash));
        await sales.AddAsync(sale);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new CompleteSaleService(sales, stock, new FakeUnitOfWork()).ExecuteAsync(sale.Id));

        Assert.Equal(ServiceErrors.InsufficientStock, ServiceErrors.GetCode(ex));
        Assert.Equal(SaleReturnStatus.Draft, sale.Status);
        Assert.Empty(stock.Movements);
    }
}
