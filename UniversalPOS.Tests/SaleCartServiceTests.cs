using System;
using System.Threading.Tasks;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Security;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>The invoice-line edits refuse a caller without Sales.ChangeQuantity, and an unknown invoice is reported, not ignored.</summary>
public sealed class SaleCartServiceTests
{
    private static SaleCartService Service(params string[] permissions)
    {
        var session = new CurrentUserSession();
        session.SignIn(3, "cashier", "Cashier", new[] { "Cashier" }, permissions);
        return new SaleCartService(new FakeSaleRepository(), new PermissionChecker(session));
    }

    [Fact]
    public Task ChangeQuantity_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Sales.AddItems").ChangeItemQuantityAsync(1, 1, 2m));

    [Fact]
    public Task Remove_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Sales.AddItems").RemoveItemAsync(1, 1));

    [Fact]
    public Task Clear_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Sales.AddItems").ClearItemsAsync(1));

    [Fact]
    public Task ChangeQuantity_UnknownInvoice_IsReported() =>
        Assert.ThrowsAsync<InvalidOperationException>(() => Service("Sales.ChangeQuantity").ChangeItemQuantityAsync(999, 1, 2m));

    [Fact]
    public async Task BuiltWithoutAChecker_KeepsThePreviousBehaviour()
    {
        var service = new SaleCartService(new FakeSaleRepository());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ClearItemsAsync(999));
    }
}
