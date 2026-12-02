using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Reporting;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Api;

public sealed record OverviewTransaction(DateTime Date, bool IsSale, string Reference, decimal Amount);
public sealed record OverviewPoint(string? Label, double Value);
public sealed record ReportsOverview(decimal? SalesNow, decimal? SalesBefore, decimal? ProfitNow, decimal? ProfitBefore,
    decimal? PurchasesNow, decimal? PurchasesBefore, int ProductCount, int ActiveCount,
    List<OverviewTransaction> Recent, List<OverviewPoint> Categories, List<OverviewPoint> Last7);

/// <summary>
/// The dashboard figures. The server applies the report permissions itself: a figure the caller may not see is null, and the
/// lists that are sales data are empty without Reports.Sales. The rules are the same as the desktop dashboard's: completed sales
/// only, completed returns taken off the sales and the profit, cost as recorded on the invoice line.
/// </summary>
public sealed record AnalysisBranch(int Id, string Name);
public sealed record AnalysisData(List<SaleLineFact> Facts, List<ProductFact> Products);

public static class ReportsEndpoint
{
    public static async Task<IResult> AnalysisBranches(AppDbContext db, PermissionChecker permissions)
    {
        if (!permissions.HasPermission(PermissionCodes.Reports.Sales)) return Results.Forbid();
        return Results.Ok(await db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => new AnalysisBranch(b.Id, b.Name)).ToListAsync());
    }

    /// <summary>
    /// The sales lines (net of completed returns) and the products of a period, exactly as the desktop product analysis reads them; the
    /// ranking itself is done by the client with the shared ProductSalesAnalyzer. A sale carries no branch: it is the cashier's branch.
    /// </summary>
    public static async Task<IResult> ProductAnalysisData(AppDbContext db, PermissionChecker permissions, DateTime from, DateTime to, int? branchId)
    {
        if (!permissions.HasPermission(PermissionCodes.Reports.Sales)) return Results.Forbid();
        DateTime fromDate = from.Date, toDate = to.Date;
        if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);
        if ((toDate - fromDate).TotalDays > 366) return Results.BadRequest(new { code = "RangeTooLong", message = "The period cannot be longer than a year." });
        DateTime end = toDate.AddDays(1);

        int? firstBranch = await db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Id).Select(b => (int?)b.Id).FirstOrDefaultAsync();
        var employeeBranch = await db.Employees.AsNoTracking().Select(e => new { e.Id, e.BranchId }).ToDictionaryAsync(e => e.Id, e => e.BranchId);
        var userBranch = (await db.Users.AsNoTracking().Select(u => new { u.Id, u.EmployeeId }).ToListAsync())
            .ToDictionary(u => u.Id, u => u.EmployeeId is int employeeId && employeeBranch.TryGetValue(employeeId, out var branch) ? (int?)branch : firstBranch);
        int? BranchOf(int? userId) => userId is int id && userBranch.TryGetValue(id, out var found) ? found : firstBranch;

        var saleRows = await (from s in db.Sales.AsNoTracking()
                              where s.Status == SaleReturnStatus.Completed && s.SaleDate >= fromDate && s.SaleDate < end
                              from i in s.Items
                              select new { SaleId = s.Id, s.UserId, s.SaleDate, i.ProductId, i.Quantity, i.UnitPrice }).ToListAsync();
        var facts = saleRows
            .Where(r => branchId is null || BranchOf(r.UserId) == branchId)
            .Select(r => new SaleLineFact(r.SaleId, r.ProductId, r.SaleDate, r.Quantity, decimal.Round(r.UnitPrice * r.Quantity, 2, MidpointRounding.AwayFromZero)))
            .ToList();

        DateTime fromUtc = fromDate.ToUniversalTime(), endUtc = end.ToUniversalTime();
        var returnRows = await (from r in db.SaleReturns.AsNoTracking()
                                where r.Status == SaleReturnStatus.Completed && r.CreatedAtUtc >= fromUtc && r.CreatedAtUtc < endUtc
                                from i in r.Items
                                select new { r.SaleId, r.CreatedAtUtc, i.ProductId, i.Quantity, i.UnitRefund }).ToListAsync();
        var returnedSaleIds = returnRows.Select(r => r.SaleId).Distinct().ToList();
        var saleUsers = await db.Sales.AsNoTracking().Where(s => returnedSaleIds.Contains(s.Id)).Select(s => new { s.Id, s.UserId }).ToDictionaryAsync(s => s.Id, s => s.UserId);
        foreach (var r in returnRows)
        {
            saleUsers.TryGetValue(r.SaleId, out var userId);
            if (branchId is not null && BranchOf(userId) != branchId) continue;
            facts.Add(new SaleLineFact(r.SaleId, r.ProductId, r.CreatedAtUtc.ToLocalTime(), -r.Quantity,
                -decimal.Round(r.Quantity * r.UnitRefund, 2, MidpointRounding.AwayFromZero)));
        }

        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
        var productRows = await (from p in db.Products.AsNoTracking()
                                 select new
                                 {
                                     p.Id, p.Code, p.Name, p.CategoryId, p.IsActive,
                                     Stock = db.StockBalances.Where(b => b.ProductId == p.Id).Select(b => (decimal?)b.Quantity).FirstOrDefault() ?? 0m
                                 }).ToListAsync();
        var soldIds = facts.Select(f => f.ProductId).ToHashSet();
        var products = productRows
            .Where(p => p.IsActive || soldIds.Contains(p.Id))
            .Select(p => new ProductFact(p.Id, p.Code, p.Name, p.CategoryId, categories.TryGetValue(p.CategoryId, out var categoryName) ? categoryName : "", p.Stock))
            .ToList();

        return Results.Ok(new AnalysisData(facts, products));
    }

    public static async Task<IResult> Overview(AppDbContext db, PermissionChecker permissions, int? days)
    {
        bool canSales = permissions.HasPermission(PermissionCodes.Reports.Sales);
        bool canProfit = permissions.HasPermission(PermissionCodes.Reports.Profit);
        bool canPurchases = permissions.HasPermission(PermissionCodes.Reports.Purchases);
        if (!canSales && !canProfit && !canPurchases) return Results.Forbid();

        int period = Math.Clamp(days ?? 30, 1, 365);
        var today = DateTime.Today;
        var from = today.AddDays(-(period - 1));
        var previousFrom = today.AddDays(-(2 * period - 1));
        var previousFromUtc = previousFrom.ToUniversalTime();

        var sales = await db.Sales.AsNoTracking().Include(s => s.Items)
            .Where(s => s.Status == SaleReturnStatus.Completed && s.SaleDate >= previousFrom).ToListAsync();
        var products = await db.Products.AsNoTracking().Select(p => new { p.Id, p.CostPrice, p.CategoryId, p.IsActive }).ToListAsync();
        var productById = products.ToDictionary(p => p.Id);
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);

        var purchases = await (from p in db.Purchases.AsNoTracking()
                               where p.Status == PurchaseStatus.Received && p.PurchaseDateUtc >= previousFromUtc
                               select new
                               {
                                   p.Id, p.PurchaseDateUtc, p.SupplierInvoiceNumber,
                                   Total = db.PurchaseItems.Where(i => EF.Property<int>(i, "PurchaseId") == p.Id)
                                       .Select(i => (decimal?)(i.UnitCost * i.Quantity)).Sum() ?? 0m
                               }).ToListAsync();

        var returns = await db.SaleReturns.AsNoTracking().Include(r => r.Items)
            .Where(r => r.Status == SaleReturnStatus.Completed && r.CreatedAtUtc >= previousFromUtc).ToListAsync();
        var currentReturns = returns.Where(r => r.CreatedAtUtc.ToLocalTime() >= from).ToList();
        var earlierReturns = returns.Where(r => r.CreatedAtUtc.ToLocalTime() < from).ToList();

        var currentSales = sales.Where(s => s.SaleDate >= from).ToList();
        var earlierSales = sales.Where(s => s.SaleDate < from).ToList();
        decimal salesNow = currentSales.Sum(s => s.TotalAmount) - currentReturns.Sum(r => r.TotalRefund);
        decimal salesBefore = earlierSales.Sum(s => s.TotalAmount) - earlierReturns.Sum(r => r.TotalRefund);

        decimal Cost(IEnumerable<Sale> list) => list.SelectMany(s => s.Items)
            .Sum(i => (i.UnitCost ?? (productById.TryGetValue(i.ProductId, out var p) ? p.CostPrice : 0m)) * i.Quantity);
        var soldCostByItem = sales.SelectMany(s => s.Items).ToDictionary(i => i.Id, i => i.UnitCost);
        decimal ReturnedCost(IEnumerable<SaleReturn> list) => list.SelectMany(r => r.Items).Where(i => i.IsRestockable)
            .Sum(i => (soldCostByItem.TryGetValue(i.SaleItemId, out var sold) && sold.HasValue ? sold.Value
                       : productById.TryGetValue(i.ProductId, out var p) ? p.CostPrice : 0m) * i.Quantity);
        decimal profitNow = salesNow - (Cost(currentSales) - ReturnedCost(currentReturns));
        decimal profitBefore = salesBefore - (Cost(earlierSales) - ReturnedCost(earlierReturns));

        decimal purchasesNow = purchases.Where(p => p.PurchaseDateUtc.ToLocalTime() >= from).Sum(p => p.Total);
        decimal purchasesBefore = purchases.Where(p => p.PurchaseDateUtc.ToLocalTime() < from).Sum(p => p.Total);

        var recent = new List<OverviewTransaction>();
        var byCategory = new List<OverviewPoint>();
        var last7 = new List<OverviewPoint>();
        if (canSales)
        {
            recent = sales.Select(s => new OverviewTransaction(s.SaleDate, true, s.Id.ToString(), s.TotalAmount))
                .Concat(purchases.Select(p => new OverviewTransaction(p.PurchaseDateUtc.ToLocalTime(), false,
                    string.IsNullOrWhiteSpace(p.SupplierInvoiceNumber) ? $"PO-{p.Id:D4}" : p.SupplierInvoiceNumber!, p.Total)))
                .OrderByDescending(t => t.Date).Take(5).ToList();

            byCategory = currentSales.SelectMany(s => s.Items)
                .GroupBy(i => productById.TryGetValue(i.ProductId, out var p) && categories.TryGetValue(p.CategoryId, out var name) ? name : null)
                .Select(g => new OverviewPoint(g.Key, (double)g.Sum(i => i.TotalPrice))).OrderByDescending(x => x.Value).ToList();

            last7 = Enumerable.Range(0, 7).Select(i => today.AddDays(-(6 - i)))
                .Select(d => new OverviewPoint(d.ToString("dd/MM"),
                    (double)(sales.Where(s => s.SaleDate.Date == d).Sum(s => s.TotalAmount)
                             - returns.Where(r => r.CreatedAtUtc.ToLocalTime().Date == d).Sum(r => r.TotalRefund)))).ToList();
        }

        return Results.Ok(new ReportsOverview(
            canSales ? salesNow : null, canSales ? salesBefore : null, canProfit ? profitNow : null, canProfit ? profitBefore : null,
            canPurchases ? purchasesNow : null, canPurchases ? purchasesBefore : null, products.Count, products.Count(p => p.IsActive),
            recent, byCategory, last7));
    }
}
