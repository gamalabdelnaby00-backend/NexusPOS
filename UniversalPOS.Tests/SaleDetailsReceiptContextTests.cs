using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>The invoice needs the payments, the cashier and (only for a multi-branch store) the branch of the sale.</summary>
public sealed class SaleDetailsReceiptContextTests
{
    private sealed class FakeReceiptContext : IReceiptContextRepository
    {
        private readonly ReceiptContext? _context;
        public FakeReceiptContext(ReceiptContext? context) => _context = context;
        public Task<ReceiptContext?> GetAsync(int saleId) => Task.FromResult(_context);
    }

    private static async Task<UniversalPOS.Application.DTOs.Sales.SaleDetailsDto> Details(ReceiptContext? context)
    {
        var sales = new FakeSaleRepository();
        var products = new FakeProductRepository();
        var product = new Product("Keyboard", 100m, "KB001", 1);
        products.Add(product);

        var sale = new Sale();
        sale.AddProduct(product, 2);
        sale.AddPayment(new Payment(150m, PaymentMethod.Cash));
        sale.AddPayment(new Payment(50m, PaymentMethod.Card));
        await sales.AddAsync(sale);

        return await new GetSaleDetailsService(sales, products, new FakeReceiptContext(context)).ExecuteAsync(sale.Id);
    }

    [Fact]
    public async Task Details_CarryThePaymentsAndTheCashier()
    {
        var result = await Details(new ReceiptContext("Ahmed", "Main", 1));

        Assert.Equal("Ahmed", result.CashierName);
        Assert.Equal(2, result.Payments.Count);
        Assert.Contains(result.Payments, p => p.Method == PaymentMethod.Cash && p.Amount == 150m);
        Assert.Contains(result.Payments, p => p.Method == PaymentMethod.Card && p.Amount == 50m);
    }

    [Fact]
    public async Task Details_OneBranchStore_HasNoBranchName() =>
        Assert.Null((await Details(new ReceiptContext("Ahmed", "Main", 1))).BranchName);

    [Fact]
    public async Task Details_MultiBranchStore_HasTheBranchOfTheSale() =>
        Assert.Equal("Maadi", (await Details(new ReceiptContext("Ahmed", "Maadi", 3))).BranchName);

    [Fact]
    public async Task Details_WithoutContext_StillWorks()
    {
        var result = await Details(null);
        Assert.Null(result.CashierName);
        Assert.Null(result.BranchName);
        Assert.Equal(2, result.Payments.Count);
    }
}
