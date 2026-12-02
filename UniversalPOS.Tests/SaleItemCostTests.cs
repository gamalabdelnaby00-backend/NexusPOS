using System;
using UniversalPOS.Domain.Entities;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>An invoice line remembers the product's cost at the moment of the sale.</summary>
public sealed class SaleItemCostTests
{
    private static Product Product(decimal price, decimal cost)
    {
        var product = new Product("Keyboard", price, "KB001", 1, costPrice: cost);
        typeof(Product).GetProperty("Id")!.SetValue(product, 1);   // a saved product has an Id; Sale.AddProduct requires one
        return product;
    }

    [Fact]
    public void AddProduct_RecordsTheCostPriceOfThatMoment()
    {
        var product = Product(price: 100m, cost: 60m);
        var sale = new Sale();
        sale.AddProduct(product, 2m);

        Assert.Equal(60m, Assert.Single(sale.Items).UnitCost);
    }

    [Fact]
    public void LaterCostChange_DoesNotChangeTheRecordedCost()
    {
        var product = Product(price: 100m, cost: 60m);
        var sale = new Sale();
        sale.AddProduct(product, 1m);

        product.ChangeCost(90m);   // the product is re-priced after the sale line was created

        Assert.Equal(60m, sale.Items.Single().UnitCost);
    }

    [Fact]
    public void LinesBuiltWithoutACost_HaveNoRecordedCost()
    {
        var item = new SaleItem(1, 100m, 2m);
        Assert.Null(item.UnitCost);
    }

    [Fact]
    public void NegativeCost_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SaleItem(1, 100m, 1m, -1m));
}
