using System;
using System.Collections.Generic;
using System.Linq;
using UniversalPOS.Application.Reporting;
using Xunit;

namespace UniversalPOS.Tests;

public class ProductSalesAnalyzerTests
{
    private static readonly DateTime Day = new(2026, 11, 1);

    private static ProductFact Product(int id, decimal stock = 0m) => new(id, "P" + id, "Product " + id, 1, "Category", stock);
    private static SaleLineFact Line(int saleId, int productId, decimal quantity, decimal amount) => new(saleId, productId, Day, quantity, amount);

    [Fact]
    public void Quantities_amounts_and_invoice_counts_are_added_up_per_product()
    {
        var result = ProductSalesAnalyzer.Analyze(
            new[] { Line(1, 1, 2m, 20m), Line(2, 1, 3m, 30m), Line(2, 2, 1m, 5m) },
            new[] { Product(1), Product(2) }, days: 10);

        var first = result.Rows.Single(r => r.ProductId == 1);
        Assert.Equal(5m, first.QuantitySold);
        Assert.Equal(50m, first.SalesAmount);
        Assert.Equal(2, first.InvoiceCount);
        Assert.Equal(10m, first.AveragePrice);
        Assert.Equal(55m, result.Summary.TotalAmount);
        Assert.Equal(2, result.Summary.ProductsSold);
    }

    [Fact]
    public void Returns_reduce_what_was_sold()
    {
        var result = ProductSalesAnalyzer.Analyze(
            new[] { Line(1, 1, 5m, 50m), new SaleLineFact(1, 1, Day, -2m, -20m) },
            new[] { Product(1) }, days: 5);

        var row = result.Rows.Single();
        Assert.Equal(3m, row.QuantitySold);
        Assert.Equal(30m, row.SalesAmount);
    }

    [Fact]
    public void A_product_fully_returned_counts_as_not_sold()
    {
        var result = ProductSalesAnalyzer.Analyze(
            new[] { Line(1, 1, 2m, 20m), new SaleLineFact(1, 1, Day, -2m, -20m) },
            new[] { Product(1) }, days: 5);

        Assert.Equal(ProductPerformance.NoSales, result.Rows.Single().Performance);
        Assert.Equal(0, result.Summary.ProductsSold);
    }

    [Fact]
    public void Products_are_classified_by_their_share_of_the_sales_value()
    {
        // 80 + 15 + 5 = 100: the first makes 80% (top), the second reaches 95% (medium), the third is the tail (weak)
        var result = ProductSalesAnalyzer.Analyze(
            new[] { Line(1, 1, 1m, 80m), Line(2, 2, 1m, 15m), Line(3, 3, 1m, 5m) },
            new[] { Product(1), Product(2), Product(3), Product(4) }, days: 30);

        Assert.Equal(ProductPerformance.Top, result.Rows.Single(r => r.ProductId == 1).Performance);
        Assert.Equal(ProductPerformance.Medium, result.Rows.Single(r => r.ProductId == 2).Performance);
        Assert.Equal(ProductPerformance.Weak, result.Rows.Single(r => r.ProductId == 3).Performance);
        Assert.Equal(ProductPerformance.NoSales, result.Rows.Single(r => r.ProductId == 4).Performance);
        Assert.Equal(80m, result.Rows.Single(r => r.ProductId == 1).SharePercent);
    }

    [Fact]
    public void Average_daily_sales_and_days_of_cover_come_from_the_period_and_the_stock()
    {
        var result = ProductSalesAnalyzer.Analyze(new[] { Line(1, 1, 60m, 600m) }, new[] { Product(1, stock: 10m) }, days: 30);

        var row = result.Rows.Single();
        Assert.Equal(2m, row.AverageDailyQuantity);     // 60 over 30 days
        Assert.Equal(5m, row.DaysOfCover);              // 10 in stock at 2 a day
    }

    [Fact]
    public void A_product_without_sales_has_no_cover_estimate_and_is_still_listed()
    {
        var result = ProductSalesAnalyzer.Analyze(Array.Empty<SaleLineFact>(), new[] { Product(1, stock: 7m) }, days: 30);

        var row = result.Rows.Single();
        Assert.Null(row.DaysOfCover);
        Assert.Equal(7m, row.Stock);
        Assert.Equal(0m, result.Summary.AverageAmountPerSoldProduct);
    }

    [Fact]
    public void Average_per_product_only_counts_the_products_that_sold()
    {
        var result = ProductSalesAnalyzer.Analyze(
            new[] { Line(1, 1, 1m, 100m), Line(2, 2, 1m, 50m) },
            new[] { Product(1), Product(2), Product(3) }, days: 7);

        Assert.Equal(75m, result.Summary.AverageAmountPerSoldProduct);   // 150 / 2 sold, not / 3 listed
        Assert.Equal(3, result.Summary.ProductsTotal);
    }
}
