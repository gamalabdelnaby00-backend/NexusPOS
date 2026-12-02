using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.Batches;

/// <summary>
/// Which medicines have expired or are about to: quantity and value per period and per branch, searchable by product, batch,
/// expiry date and branch. The alert periods come from the settings (30, 60 and 90 days unless changed). Costs and values are only
/// shown to users who may see cost, and other branches only to users who may see inventory reports.
/// </summary>
public sealed class ExpiryReportService
{
    private readonly IExpiryReportRepository _repository;
    private readonly ISystemSettingsRepository _settings;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;

    public ExpiryReportService(IExpiryReportRepository repository, ISystemSettingsRepository settings, PermissionChecker permissions,
        TimeProvider? time = null)
    {
        _repository = repository; _settings = settings; _permissions = permissions; _time = time ?? TimeProvider.System;
    }

    public bool CanSeeCost => _permissions.HasPermission(PermissionCodes.Inventory.ViewCost);
    public bool CanSeeAllBranches => _permissions.HasPermission(PermissionCodes.Reports.Inventory);

    public async Task<ExpiryReport> GetAsync(ExpiryFilter? filter = null)
    {
        filter ??= new ExpiryFilter();
        _permissions.DemandPermission(PermissionCodes.Inventory.ViewBalances);
        if (filter.AllBranches)
            _permissions.DemandPermission(PermissionCodes.Reports.Inventory);

        var alertDays = (await _settings.GetAsync()).GetExpiryAlertDays();
        var raw = await _repository.ListAsync(new ExpiryQuery(filter.ProductTerm, filter.BatchNumber, filter.ExpiresFrom, filter.ExpiresTo, filter.AllBranches));

        DateTime today = _time.GetLocalNow().Date;
        bool cost = CanSeeCost;

        var rows = raw.Select(r => new ExpiryRow(
            r.BranchId, r.BranchName, r.ProductId, r.ProductCode, r.ProductName, r.BatchId, r.BatchNumber, r.ProductionDate, r.ExpiryDate,
            r.ExpiryDate is null ? null : (int)(r.ExpiryDate.Value.Date - today).TotalDays,
            BatchExpiry.StatusOf(r.ExpiryDate, today),
            r.Quantity, cost ? r.UnitCost : 0m, cost ? r.Quantity * r.UnitCost : 0m)).ToList();

        // The totals describe everything the text and date filters matched, whatever status the list is narrowed to.
        var expired = rows.Where(r => r.Status == BatchStatus.Expired).ToList();
        var upcoming = rows.Where(r => r.Status != BatchStatus.Expired && r.DaysToExpiry is not null).ToList();
        int farthest = alertDays.Max();

        var buckets = alertDays
            .Select(d => new ExpiryBucket(d, Totals(upcoming.Where(r => r.DaysToExpiry <= d))))
            .ToList();

        var branches = rows
            .GroupBy(r => (r.BranchId, r.BranchName))
            .OrderBy(g => g.Key.BranchName)
            .Select(g => new ExpiryBranchTotals(g.Key.BranchId, g.Key.BranchName,
                Totals(g.Where(r => r.Status == BatchStatus.Expired)),
                Totals(g.Where(r => r.Status != BatchStatus.Expired && r.DaysToExpiry <= farthest))))
            .ToList();

        IEnumerable<ExpiryRow> listed = filter.Status switch
        {
            ExpiryStatusFilter.Expired => rows.Where(r => r.Status == BatchStatus.Expired),
            ExpiryStatusFilter.ExpiringSoon => rows.Where(r => r.Status != BatchStatus.Expired && r.DaysToExpiry <= (filter.WithinDays ?? farthest)),
            ExpiryStatusFilter.Valid => rows.Where(r => r.Status == BatchStatus.Valid),
            _ => rows
        };

        return new ExpiryReport(listed.ToList(), Totals(expired), buckets, branches, alertDays, cost);
    }

    private static ExpiryTotals Totals(IEnumerable<ExpiryRow> rows)
    {
        var list = rows.ToList();
        return new ExpiryTotals(list.Count, list.Sum(r => r.Quantity), list.Sum(r => r.Value));
    }
}
