using System;
using System.Threading.Tasks;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>The sales services refuse a caller who lacks the permission, before reading or changing anything.</summary>
public sealed class SaleServicePermissionTests
{
    private static PermissionChecker Checker(params string[] permissions)
    {
        var session = new CurrentUserSession();
        session.SignIn(1, "cashier", "Cashier", new[] { "Cashier" }, permissions);
        return new PermissionChecker(session);
    }

    private static CompleteSaleService CompleteService(PermissionChecker checker) =>
        new(new FakeSaleRepository(), new FakeStockRepository(), new FakeUnitOfWork(), null, checker);

    [Fact]
    public async Task CompleteSale_WithoutPermission_IsDenied()
    {
        var service = CompleteService(Checker("Sales.View"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExecuteAsync(1));
    }

    [Fact]
    public async Task CompleteSale_WithPermission_GetsPastTheCheck()
    {
        // The sale does not exist, so the next failure is "not found": proof the permission check passed first.
        var service = CompleteService(Checker("Sales.Complete"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(1));
    }

    [Fact]
    public async Task CompleteSale_WithoutAnySession_IsDenied()
    {
        var service = CompleteService(new PermissionChecker(new CurrentUserSession()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExecuteAsync(1));
    }

    [Fact]
    public async Task CancelSale_WithoutPermission_IsDenied()
    {
        var service = new CancelSaleService(new FakeSaleRepository(), Checker("Sales.Create"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExecuteAsync(1));
    }

    [Fact]
    public async Task RegisterPayment_WithoutPermission_IsDenied()
    {
        var service = new RegisterPaymentService(new FakeSaleRepository(), Checker("Sales.Create"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExecuteAsync(1, 10m, PaymentMethod.Cash));
    }

    [Fact]
    public async Task RegisterSplitPayment_NeedsTheSplitPermission()
    {
        var service = new RegisterPaymentService(new FakeSaleRepository(), Checker("Sales.RegisterPayment"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ExecuteSplitPaymentAsync(1, 5m, PaymentMethod.Cash, 5m, PaymentMethod.Card));
    }

    [Fact]
    public async Task AddProductToSale_WithoutPermission_IsDenied()
    {
        var service = new AddProductToSaleService(new FakeSaleRepository(), new FakeProductRepository(), Checker("Sales.View"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExecuteAsync(1, "123", 1m));
    }

    [Fact]
    public async Task Services_BuiltWithoutAChecker_KeepTheirPreviousBehaviour()
    {
        var service = new CancelSaleService(new FakeSaleRepository());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(1));   // "Sale not found", not a permission error
    }
}
