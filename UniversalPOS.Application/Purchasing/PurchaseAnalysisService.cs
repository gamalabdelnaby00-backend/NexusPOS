using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.Purchasing;

/// <summary>
/// Real figures to help a manager decide on an order: current stock, minimum level, what actually sold recently and a
/// suggested quantity. Everything comes from stock balances and completed sales; nothing is estimated from thin air.
/// </summary>
public sealed class PurchaseAnalysisService
{
    private const int CoverageDays = 30;       // how many days of sales a suggested order should cover
    private const int NearStockoutDays = 7;    // "near stock-out" = less than a week of sales left

    private readonly IPurchaseOrderRepository _orders;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;

    public PurchaseAnalysisService(IPurchaseOrderRepository orders, CurrentUserSession session, PermissionChecker permissions, TimeProvider? time = null)
    {
        _orders = orders; _session = session; _permissions = permissions; _time = time ?? TimeProvider.System;
    }

    public async Task<PurchaseAnalysis> AnalyzeAsync(int purchaseId, int periodDays = 90)
    {
        if (_session.UserId is null) throw new UnauthorizedAccessException("Sign in first.");
        if (!_permissions.HasPermission(PermissionCodes.Purchases.Approve) && !_permissions.HasPermission(PermissionCodes.Purchases.EditPending))
            throw new UnauthorizedAccessException("Permission denied: " + PermissionCodes.Purchases.Approve);
        if (periodDays <= 0) throw new ArgumentOutOfRangeException(nameof(periodDays));

        var purchase = await _orders.GetByIdAsync(purchaseId) ?? throw new KeyNotFoundException($"Purchase {purchaseId} was not found.");
        var ids = purchase.Items.Select(i => i.ProductId).Distinct().ToList();

        var snapshots = await _orders.GetProductSnapshotsAsync(ids);
        var sold = await _orders.GetSoldQuantitiesAsync(ids, _time.GetLocalNow().DateTime.AddDays(-periodDays));

        var lines = new List<PurchaseAnalysisLine>();
        foreach (var item in purchase.Items)
        {
            snapshots.TryGetValue(item.ProductId, out var snap);
            decimal stock = snap?.Stock ?? 0m;
            decimal min = snap?.MinStock ?? 0m;
            sold.TryGetValue(item.ProductId, out decimal soldQty);

            decimal avgDaily = soldQty / periodDays;
            decimal? cover = avgDaily > 0m ? stock / avgDaily : null;
            // A suggestion is only offered when there are real sales to base it on.
            decimal? suggested = soldQty > 0m
                ? Math.Max(0m, Math.Ceiling(avgDaily * CoverageDays + min - stock))
                : null;

            lines.Add(new PurchaseAnalysisLine(
                item.Id, item.ProductId, snap?.Code ?? item.ProductCode ?? "", snap?.Name ?? item.ProductName ?? "",
                stock, min, stock <= min, soldQty, avgDaily, cover,
                NearStockout: stock <= min || (cover is decimal c && c <= NearStockoutDays),
                item.BaseQuantity, suggested, SalesRank: 0));
        }

        // rank 1 = best seller among the lines of this order
        var ranked = lines.OrderByDescending(l => l.SoldInPeriod).ThenBy(l => l.Name).ToList();
        var withRank = ranked.Select((l, index) => l with { SalesRank = index + 1 }).ToList();
        var byItem = withRank.ToDictionary(l => l.ItemId);
        var ordered = lines.Select(l => byItem[l.ItemId]).ToList();

        return new PurchaseAnalysis
        {
            PeriodDays = periodDays,
            Lines = ordered,
            BestSellers = withRank.Where(l => l.SoldInPeriod > 0m).Take(5).ToList(),
            WorstSellers = withRank.OrderBy(l => l.SoldInPeriod).ThenByDescending(l => l.SalesRank).Take(5).ToList()
        };
    }
}
