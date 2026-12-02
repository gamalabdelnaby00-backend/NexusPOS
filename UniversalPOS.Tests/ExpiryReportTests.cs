using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Settings;
using UniversalPOS.Domain.Entities.Settings;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>Expired and soon-to-expire stock: periods, totals per period and per branch, filters, and who sees cost and other branches.</summary>
public sealed class ExpiryReportTests
{
    private static readonly DateTime Today = new(2026, 12, 1);

    private sealed class FakeExpiryRepository : IExpiryReportRepository
    {
        public List<ExpiryStockRow> Rows { get; } = new();
        public ExpiryQuery? LastQuery { get; private set; }

        public Task<IReadOnlyList<ExpiryStockRow>> ListAsync(ExpiryQuery q)
        {
            LastQuery = q;
            // the database filters text and dates; the fake does the same so the service is tested end to end
            IEnumerable<ExpiryStockRow> rows = Rows;
            if (!string.IsNullOrWhiteSpace(q.ProductTerm)) rows = rows.Where(r => r.ProductName.Contains(q.ProductTerm, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(q.BatchNumber)) rows = rows.Where(r => r.BatchNumber.Contains(q.BatchNumber, StringComparison.OrdinalIgnoreCase));
            if (q.ExpiresFrom is DateTime from) rows = rows.Where(r => r.ExpiryDate >= from.Date);
            if (q.ExpiresTo is DateTime to) rows = rows.Where(r => r.ExpiryDate <= to.Date);
            return Task.FromResult<IReadOnlyList<ExpiryStockRow>>(rows.OrderBy(r => r.ExpiryDate == null).ThenBy(r => r.ExpiryDate).ToList());
        }
    }

    private sealed class Rig
    {
        public FakeExpiryRepository Repository { get; } = new();
        public FakeSystemSettingsRepository Settings { get; } = new();
        public ExpiryReportService Service { get; }

        public Rig(params string[] permissions)
        {
            var session = new CurrentUserSession();
            session.SignIn(7, "user", "User", new[] { "Manager" },
                permissions.Length > 0 ? permissions : new[] { PermissionCodes.Inventory.ViewBalances, PermissionCodes.Inventory.ViewCost });
            Service = new ExpiryReportService(Repository, Settings, new PermissionChecker(session), new BatchTestClock(Today));
        }

        public void Add(string product, string batch, int? expiresInDays, decimal quantity, decimal cost = 10m, int branchId = 1, string branch = "Main")
        {
            int id = Repository.Rows.Count + 1;
            Repository.Rows.Add(new ExpiryStockRow(branchId, branch, id, "P" + id, product, id, batch, null,
                expiresInDays is null ? null : Today.AddDays(expiresInDays.Value), quantity, cost));
        }
    }

    // ------------------------------------------------------------ statuses and periods

    [Fact]
    public async Task Rows_GetTheirDaysLeftAndStatus()
    {
        var rig = new Rig();
        rig.Add("Expired drug", "E1", -5, 4m);
        rig.Add("Today drug", "T1", 0, 2m);
        rig.Add("Soon drug", "S1", 20, 6m);
        rig.Add("Opening", "OPENING", null, 9m);

        var report = await rig.Service.GetAsync();

        Assert.Equal(new int?[] { -5, 0, 20, null }, report.Rows.Select(r => r.DaysToExpiry).ToArray());
        Assert.Equal(new[] { BatchStatus.Expired, BatchStatus.Valid, BatchStatus.Valid, BatchStatus.NoExpiry }, report.Rows.Select(r => r.Status).ToArray());
    }

    [Fact]
    public async Task Buckets_AreCumulative_AndTheDefaultPeriodsAre30_60_90()
    {
        var rig = new Rig();
        rig.Add("A", "A1", 10, 5m, cost: 2m);     // within 30, 60 and 90
        rig.Add("B", "B1", 45, 3m, cost: 4m);     // within 60 and 90
        rig.Add("C", "C1", 80, 2m, cost: 5m);     // within 90 only
        rig.Add("D", "D1", 200, 7m);              // beyond every period
        rig.Add("E", "E1", -1, 4m, cost: 1m);     // already expired: not in any period

        var report = await rig.Service.GetAsync();

        Assert.Equal(new[] { 30, 60, 90 }, report.AlertDays.ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, report.Buckets.Select(b => b.Totals.Batches).ToArray());
        Assert.Equal(new[] { 5m, 8m, 10m }, report.Buckets.Select(b => b.Totals.Quantity).ToArray());
        Assert.Equal(new[] { 10m, 22m, 32m }, report.Buckets.Select(b => b.Totals.Value).ToArray());   // 5x2, +3x4, +2x5
        Assert.Equal(new ExpiryTotals(1, 4m, 4m), report.Expired);
    }

    [Fact]
    public async Task AChangedSetOfPeriods_IsUsed()
    {
        var rig = new Rig();
        rig.Settings.Settings.ConfigureExpiryAlerts(new[] { 14, 7 }, 1);
        rig.Add("A", "A1", 5, 1m);
        rig.Add("B", "B1", 10, 1m);

        var report = await rig.Service.GetAsync();

        Assert.Equal(new[] { 7, 14 }, report.AlertDays.ToArray());
        Assert.Equal(new[] { 1, 2 }, report.Buckets.Select(b => b.Totals.Batches).ToArray());
    }

    // ------------------------------------------------------------ the status filter

    [Fact]
    public async Task StatusFilter_Expired_ExpiringSoon_AndValid()
    {
        var rig = new Rig();
        rig.Add("Expired", "E1", -2, 1m);
        rig.Add("Soon", "S1", 25, 1m);
        rig.Add("Later", "L1", 70, 1m);
        rig.Add("Far", "F1", 400, 1m);
        rig.Add("Opening", "OPENING", null, 1m);

        Assert.Equal(new[] { "E1" }, (await rig.Service.GetAsync(new ExpiryFilter(Status: ExpiryStatusFilter.Expired))).Rows.Select(r => r.BatchNumber).ToArray());
        Assert.Equal(new[] { "S1", "L1" }, (await rig.Service.GetAsync(new ExpiryFilter(Status: ExpiryStatusFilter.ExpiringSoon))).Rows.Select(r => r.BatchNumber).ToArray());   // up to the longest period (90)
        Assert.Equal(new[] { "S1" }, (await rig.Service.GetAsync(new ExpiryFilter(Status: ExpiryStatusFilter.ExpiringSoon, WithinDays: 30))).Rows.Select(r => r.BatchNumber).ToArray());
        Assert.Equal(new[] { "S1", "L1", "F1" }, (await rig.Service.GetAsync(new ExpiryFilter(Status: ExpiryStatusFilter.Valid))).Rows.Select(r => r.BatchNumber).ToArray());
        Assert.Equal(5, (await rig.Service.GetAsync(new ExpiryFilter(Status: ExpiryStatusFilter.All))).Rows.Count);
    }

    [Fact]
    public async Task TheTotalsDoNotChangeWithTheStatusFilter()
    {
        var rig = new Rig();
        rig.Add("Expired", "E1", -2, 3m);
        rig.Add("Soon", "S1", 25, 1m);

        var all = await rig.Service.GetAsync();
        var onlyExpired = await rig.Service.GetAsync(new ExpiryFilter(Status: ExpiryStatusFilter.Expired));

        Assert.Equal(all.Buckets, onlyExpired.Buckets);
        Assert.Equal(all.Expired, onlyExpired.Expired);
        Assert.Single(onlyExpired.Rows);
    }

    // ------------------------------------------------------------ search

    [Fact]
    public async Task Search_ByProduct_Batch_AndExpiryDates()
    {
        var rig = new Rig();
        rig.Add("Panadol", "LOT-1", 10, 1m);
        rig.Add("Panadol", "LOT-2", 100, 1m);
        rig.Add("Augmentin", "LOT-3", 50, 1m);

        Assert.Equal(2, (await rig.Service.GetAsync(new ExpiryFilter(ProductTerm: "pana"))).Rows.Count);
        Assert.Equal(new[] { "LOT-3" }, (await rig.Service.GetAsync(new ExpiryFilter(BatchNumber: "lot-3"))).Rows.Select(r => r.BatchNumber).ToArray());
        Assert.Equal(new[] { "LOT-3" }, (await rig.Service.GetAsync(new ExpiryFilter(ExpiresFrom: Today.AddDays(40), ExpiresTo: Today.AddDays(60)))).Rows.Select(r => r.BatchNumber).ToArray());
    }

    // ------------------------------------------------------------ cost and branches

    [Fact]
    public async Task WithoutTheCostPermission_NoCostOrValueIsSent()
    {
        var rig = new Rig(PermissionCodes.Inventory.ViewBalances);
        rig.Add("A", "A1", 10, 5m, cost: 9m);

        var report = await rig.Service.GetAsync();

        Assert.False(report.CostVisible);
        Assert.Equal(0m, report.Rows.Single().UnitCost);
        Assert.Equal(0m, report.Rows.Single().Value);
        Assert.Equal(0m, report.Buckets.Last().Totals.Value);
        Assert.Equal(5m, report.Buckets.Last().Totals.Quantity);   // quantities still show
    }

    [Fact]
    public async Task OtherBranches_NeedTheInventoryReportPermission()
    {
        var plain = new Rig();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => plain.Service.GetAsync(new ExpiryFilter(AllBranches: true)));
        Assert.Null(plain.Repository.LastQuery);   // nothing was read

        var manager = new Rig(PermissionCodes.Inventory.ViewBalances, PermissionCodes.Reports.Inventory);
        await manager.Service.GetAsync(new ExpiryFilter(AllBranches: true));
        Assert.True(manager.Repository.LastQuery!.AllBranches);
    }

    [Fact]
    public async Task TotalsAreGivenPerBranch()
    {
        var rig = new Rig(PermissionCodes.Inventory.ViewBalances, PermissionCodes.Inventory.ViewCost, PermissionCodes.Reports.Inventory);
        rig.Add("A", "A1", -3, 2m, cost: 5m, branchId: 1, branch: "Main");
        rig.Add("B", "B1", 20, 4m, cost: 5m, branchId: 1, branch: "Main");
        rig.Add("C", "C1", -1, 1m, cost: 5m, branchId: 2, branch: "Maadi");
        rig.Add("D", "D1", 500, 9m, cost: 5m, branchId: 2, branch: "Maadi");

        var report = await rig.Service.GetAsync(new ExpiryFilter(AllBranches: true));

        var main = report.Branches.Single(b => b.BranchName == "Main");
        var maadi = report.Branches.Single(b => b.BranchName == "Maadi");
        Assert.Equal(new ExpiryTotals(1, 2m, 10m), main.Expired);
        Assert.Equal(new ExpiryTotals(1, 4m, 20m), main.Expiring);
        Assert.Equal(new ExpiryTotals(1, 1m, 5m), maadi.Expired);
        Assert.Equal(0, maadi.Expiring.Batches);   // 500 days away is beyond the longest period
    }

    [Fact]
    public async Task TheReport_NeedsTheInventoryViewPermission()
    {
        var rig = new Rig(PermissionCodes.Reports.Inventory);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Service.GetAsync());
    }

    // ------------------------------------------------------------ the alert settings

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0,-5,9999")]
    public void Settings_WithoutUsablePeriods_FallBackToTheDefaults(string saved)
    {
        var setting = SystemSetting.CreateDefault();
        typeof(SystemSetting).GetProperty(nameof(SystemSetting.ExpiryAlertDays))!.SetValue(setting, saved);

        Assert.Equal(new[] { 30, 60, 90 }, setting.GetExpiryAlertDays().ToArray());
    }

    [Fact]
    public void Settings_PeriodsAreSortedDistinctAndLimited()
    {
        var setting = SystemSetting.CreateDefault();

        setting.ConfigureExpiryAlerts(new[] { 90, 30, 30, 7 }, 1);

        Assert.Equal("7,30,90", setting.ExpiryAlertDays);
        Assert.Throws<ArgumentException>(() => setting.ConfigureExpiryAlerts(Array.Empty<int>(), 1));
        Assert.Throws<ArgumentException>(() => setting.ConfigureExpiryAlerts(new[] { 1, 2, 3, 4, 5, 6 }, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => setting.ConfigureExpiryAlerts(new[] { 0 }, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => setting.ConfigureExpiryAlerts(new[] { 731 }, 1));
        Assert.Equal("7,30,90", setting.ExpiryAlertDays);   // refused changes leave it as it was
    }

    [Fact]
    public async Task SettingsService_ChangesThePeriodsWithPermissionAndAudit()
    {
        var settings = new FakeSystemSettingsRepository();
        var audit = new FakeAuditLogRepository();
        var session = new CurrentUserSession();
        session.SignIn(7, "user", "User", new[] { "Manager" }, new[] { PermissionCodes.Settings.Manage });
        var service = new SettingsService(settings, audit, new FakeUnitOfWork(), session, new PermissionChecker(session));

        await service.ConfigureExpiryAlertsAsync(new[] { 45, 15 });

        Assert.Equal(new[] { 15, 45 }, (await service.GetExpiryAlertDaysAsync()).ToArray());
        Assert.Single(audit.Entries, e => e.Action == "Settings.ExpiryAlerts");

        var viewer = new CurrentUserSession();
        viewer.SignIn(8, "viewer", "Viewer", new[] { "Cashier" }, new[] { PermissionCodes.Settings.View });
        var denied = new SettingsService(settings, audit, new FakeUnitOfWork(), viewer, new PermissionChecker(viewer));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied.ConfigureExpiryAlertsAsync(new[] { 5 }));
        Assert.Equal("15,45", settings.Settings.ExpiryAlertDays);
    }
}
