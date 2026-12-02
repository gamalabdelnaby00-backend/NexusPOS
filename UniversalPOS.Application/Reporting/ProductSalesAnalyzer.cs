namespace UniversalPOS.Application.Reporting;

/// <summary>How a product performed in the period, by its share of the sales value (ABC analysis).</summary>
public enum ProductPerformance
{
    /// <summary>Among the products that together make the first 80% of the sales value.</summary>
    Top = 0,
    /// <summary>The next 15%.</summary>
    Medium = 1,
    /// <summary>The last 5%: sold, but little.</summary>
    Weak = 2,
    /// <summary>Nothing (net of returns) was sold in the period.</summary>
    NoSales = 3
}

/// <summary>
/// One line of a completed sale. A completed return is a line with a negative quantity and amount, so the report shows
/// what was really sold (net of returns).
/// </summary>
public sealed record SaleLineFact(int SaleId, int ProductId, DateTime Date, decimal Quantity, decimal Amount);

public sealed record ProductFact(int ProductId, string Code, string Name, int CategoryId, string CategoryName, decimal Stock);

public sealed record ProductSalesRow(
    int ProductId, string Code, string Name, string CategoryName,
    decimal QuantitySold, decimal SalesAmount, int InvoiceCount,
    decimal AverageDailyQuantity, decimal AveragePrice,
    decimal Stock, decimal? DaysOfCover, decimal SharePercent, ProductPerformance Performance);

public sealed record ProductSalesSummary(
    decimal TotalAmount, decimal TotalQuantity, int ProductsSold, int ProductsTotal, decimal AverageAmountPerSoldProduct, int Days);

public sealed record ProductSalesAnalysis(IReadOnlyList<ProductSalesRow> Rows, ProductSalesSummary Summary);

/// <summary>
/// Pure calculation behind the product sales report (no database, easy to test). Everything is computed from the sales
/// lines and the stock balances it is given; nothing is estimated or made up.
/// </summary>
public static class ProductSalesAnalyzer
{
    public const decimal TopShare = 0.80m;
    public const decimal MediumShare = 0.95m;

    public static ProductSalesAnalysis Analyze(IEnumerable<SaleLineFact> lines, IEnumerable<ProductFact> products, int days)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(products);
        days = Math.Max(1, days);

        var productList = products.ToList();
        var totals = lines
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => (
                Quantity: g.Sum(l => l.Quantity),
                Amount: g.Sum(l => l.Amount),
                Invoices: g.Where(l => l.Quantity > 0m).Select(l => l.SaleId).Distinct().Count()));

        bool IsSold(int productId) => totals.TryGetValue(productId, out var t) && t.Quantity > 0m;

        // ABC ranking over the products that really sold, best value first.
        var ranked = productList.Where(p => IsSold(p.ProductId))
            .OrderByDescending(p => totals[p.ProductId].Amount)
            .ThenByDescending(p => totals[p.ProductId].Quantity)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        decimal totalAmount = ranked.Sum(p => totals[p.ProductId].Amount);
        var performance = new Dictionary<int, ProductPerformance>();
        decimal cumulative = 0m;
        foreach (var product in ranked)
        {
            decimal before = totalAmount > 0m ? cumulative / totalAmount : 0m;
            performance[product.ProductId] = before < TopShare ? ProductPerformance.Top
                : before < MediumShare ? ProductPerformance.Medium
                : ProductPerformance.Weak;
            cumulative += totals[product.ProductId].Amount;
        }

        var rows = new List<ProductSalesRow>();
        foreach (var product in productList)
        {
            if (!IsSold(product.ProductId))
            {
                rows.Add(new ProductSalesRow(product.ProductId, product.Code, product.Name, product.CategoryName,
                    0m, 0m, 0, 0m, 0m, product.Stock, null, 0m, ProductPerformance.NoSales));
                continue;
            }

            var t = totals[product.ProductId];
            decimal daily = decimal.Round(t.Quantity / days, 3, MidpointRounding.AwayFromZero);
            decimal? cover = t.Quantity > 0m ? decimal.Round(product.Stock * days / t.Quantity, 1, MidpointRounding.AwayFromZero) : null;
            rows.Add(new ProductSalesRow(product.ProductId, product.Code, product.Name, product.CategoryName,
                t.Quantity, t.Amount, t.Invoices, daily,
                decimal.Round(t.Amount / t.Quantity, 2, MidpointRounding.AwayFromZero),
                product.Stock, cover,
                totalAmount > 0m ? decimal.Round(t.Amount / totalAmount * 100m, 1, MidpointRounding.AwayFromZero) : 0m,
                performance[product.ProductId]));
        }

        int sold = ranked.Count;
        var summary = new ProductSalesSummary(
            totalAmount,
            ranked.Sum(p => totals[p.ProductId].Quantity),
            sold,
            productList.Count,
            sold > 0 ? decimal.Round(totalAmount / sold, 2, MidpointRounding.AwayFromZero) : 0m,
            days);

        return new ProductSalesAnalysis(rows, summary);
    }
}
