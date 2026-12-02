using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

public class StockCountServiceTests
{
    private sealed class FakeStockCountRepository : IStockCountRepository
    {
        private readonly Dictionary<int, decimal> _balances;
        private readonly Dictionary<int, StockCountProductInfo> _products;
        private readonly List<StockAdjustment> _counts = new();
        private int _sequence;
        private int _nextItemId = 1;

        public FakeStockCountRepository(Dictionary<int, decimal> balances, Dictionary<int, StockCountProductInfo> products)
        {
            _balances = balances; _products = products;
        }

        public Task<int> NextSequenceAsync(string sequenceName) => Task.FromResult(++_sequence);
        public Task<StockCountContext?> GetContextAsync(int userId) => Task.FromResult<StockCountContext?>(new StockCountContext(userId, "User", 1, "Main"));
        public Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync() => Task.FromResult<IReadOnlyList<StockBranchOption>>(new List<StockBranchOption> { new(1, "Main") });

        public Task<(int Id, string Number)?> FindOpenCountAsync(int branchId)
        {
            var open = _counts.FirstOrDefault(c => c.BranchId == branchId && c.Status == StockAdjustmentStatus.Draft);
            (int Id, string Number)? result = open is null ? null : (open.Id, open.CountNumber!);
            return Task.FromResult(result);
        }

        public Task<StockAdjustment?> GetByIdAsync(int id) => Task.FromResult(_counts.FirstOrDefault(c => c.Id == id));
        public Task AddAsync(StockAdjustment count) { _counts.Add(count); return Task.CompletedTask; }

        public Task SaveChangesAsync()
        {
            // like the database: give new rows their identity values
            foreach (var count in _counts)
            {
                if (count.Id == 0) typeof(StockAdjustment).GetProperty("Id")!.SetValue(count, _counts.IndexOf(count) + 1);
                foreach (var item in count.Items.Where(i => i.Id == 0))
                    typeof(StockAdjustmentItem).GetProperty("Id")!.SetValue(item, _nextItemId++);
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<StockSnapshotSource>> GetSnapshotSourcesAsync() =>
            Task.FromResult<IReadOnlyList<StockSnapshotSource>>(_balances.Select(b => new StockSnapshotSource(b.Key, b.Value)).ToList());

        public Task<IReadOnlyDictionary<int, StockCountProductInfo>> GetProductInfoAsync(IReadOnlyCollection<int> productIds) =>
            Task.FromResult<IReadOnlyDictionary<int, StockCountProductInfo>>(_products.Where(p => productIds.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));

        public Task<(string BranchName, string CountedByName, string? ApprovedByName)> GetNamesAsync(StockAdjustment count) =>
            Task.FromResult(("Main", "User", (string?)null));

        public Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter filter) =>
            Task.FromResult<IReadOnlyList<StockCountRow>>(Array.Empty<StockCountRow>());
    }

    private sealed class Setup
    {
        public required StockCountService Service { get; init; }
        public required FakeStockRepository Stock { get; init; }
        public required FakeAuditLogRepository Audit { get; init; }
    }

    // One product (id 1) that is counted in pieces or in boxes of 30, with 100 pieces on the shelf.
    private static async Task<Setup> NewSetupAsync(decimal balance = 100m)
    {
        var info = new StockCountProductInfo(1, "P1", "B1", "Product 1", "Category", 1, UnitOfMeasure.Piece,
            new List<ProductUnit> { new(1, "Box", "علبة", "Box", 30m) });

        var stock = new FakeStockRepository();
        stock.AddProduct(1);
        await stock.AddBalanceAsync(new StockBalance(1, balance));

        var repository = new FakeStockCountRepository(new Dictionary<int, decimal> { [1] = balance }, new Dictionary<int, StockCountProductInfo> { [1] = info });
        var session = new CurrentUserSession();
        session.SignIn(7, "user", "User", new[] { "Admin" }, Array.Empty<string>());
        var audit = new FakeAuditLogRepository();

        return new Setup
        {
            Service = new StockCountService(repository, stock, audit, new FakeUnitOfWork(), session, new PermissionChecker(session)),
            Stock = stock,
            Audit = audit
        };
    }

    [Fact]
    public async Task Starting_a_count_freezes_the_balance_and_numbers_it()
    {
        var s = await NewSetupAsync(100m);

        var started = await s.Service.StartAsync();
        var details = await s.Service.GetAsync(started.CountId);

        Assert.True(started.Success);
        Assert.StartsWith("CNT-", started.CountNumber);
        Assert.EndsWith("-000001", started.CountNumber);
        Assert.Equal(100m, details.Lines.Single().SystemQuantity);
        Assert.False(details.Lines.Single().IsCounted);
        Assert.Empty(s.Stock.Movements);           // starting a count never touches stock
    }

    [Fact]
    public async Task A_branch_cannot_have_two_open_counts()
    {
        var s = await NewSetupAsync();
        var first = await s.Service.StartAsync();

        var second = await s.Service.StartAsync();

        Assert.False(second.Success);
        Assert.Equal(first.CountId, second.ExistingCountId);
    }

    [Fact]
    public async Task Counted_boxes_are_converted_to_the_base_unit_and_only_the_difference_is_adjusted()
    {
        var s = await NewSetupAsync(100m);
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        // 3 boxes x 30 = 90 pieces against 100 in the system -> 10 short
        var result = await s.Service.ApproveAsync(started.CountId, new[] { new StockCountEntry(item.ItemId, 3m, "Box") });

        var movement = Assert.Single(s.Stock.Movements);
        Assert.Equal(StockMovementType.AdjustmentDecrease, movement.Type);
        Assert.Equal(-10m, movement.QuantityChange);
        Assert.Equal(90m, (await s.Stock.GetBalanceAsync(1))!.Quantity);
        Assert.Equal(1, result.AdjustedProducts);
        Assert.Equal(10m, result.ShortageTotal);
    }

    [Fact]
    public async Task A_surplus_adds_stock()
    {
        var s = await NewSetupAsync(100m);
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        await s.Service.ApproveAsync(started.CountId, new[] { new StockCountEntry(item.ItemId, 104m, null) });   // null unit = base unit

        var movement = Assert.Single(s.Stock.Movements);
        Assert.Equal(StockMovementType.AdjustmentIncrease, movement.Type);
        Assert.Equal(4m, movement.QuantityChange);
        Assert.Equal(104m, (await s.Stock.GetBalanceAsync(1))!.Quantity);
    }

    [Fact]
    public async Task A_matching_count_creates_no_movement()
    {
        var s = await NewSetupAsync(100m);
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        var result = await s.Service.ApproveAsync(started.CountId, new[] { new StockCountEntry(item.ItemId, 100m, null) });

        Assert.Empty(s.Stock.Movements);
        Assert.Equal(0, result.AdjustedProducts);
    }

    [Fact]
    public async Task Approving_the_same_count_again_does_not_adjust_twice()
    {
        var s = await NewSetupAsync(100m);
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();
        var entries = new[] { new StockCountEntry(item.ItemId, 90m, null) };

        await s.Service.ApproveAsync(started.CountId, entries);
        var again = await Assert.ThrowsAsync<StockCountException>(() => s.Service.ApproveAsync(started.CountId, entries));

        Assert.Equal(StockCountException.NotOpen, again.Code);
        Assert.Single(s.Stock.Movements);
        Assert.Equal(90m, (await s.Stock.GetBalanceAsync(1))!.Quantity);
    }

    [Fact]
    public async Task Sales_made_while_counting_are_kept()
    {
        var s = await NewSetupAsync(100m);
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        // 5 pieces are sold after the count started: the live balance is 95, the frozen one stays 100
        (await s.Stock.GetBalanceAsync(1))!.Decrease(5m);

        await s.Service.ApproveAsync(started.CountId, new[] { new StockCountEntry(item.ItemId, 90m, null) });

        Assert.Equal(-10m, Assert.Single(s.Stock.Movements).QuantityChange);          // difference against the frozen balance
        Assert.Equal(85m, (await s.Stock.GetBalanceAsync(1))!.Quantity);             // 95 live - 10 short
    }

    [Fact]
    public async Task A_unit_the_product_does_not_have_is_rejected()
    {
        var s = await NewSetupAsync();
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        var error = await Assert.ThrowsAsync<StockCountException>(() =>
            s.Service.SaveEntriesAsync(started.CountId, new[] { new StockCountEntry(item.ItemId, 1m, "Pallet") }));

        Assert.Equal(StockCountException.UnitNotAllowed, error.Code);
    }

    [Fact]
    public async Task Approving_a_count_with_nothing_counted_is_rejected()
    {
        var s = await NewSetupAsync();
        var started = await s.Service.StartAsync();

        var error = await Assert.ThrowsAsync<StockCountException>(() => s.Service.ApproveAsync(started.CountId));

        Assert.Equal(StockCountException.NothingCounted, error.Code);
        Assert.Empty(s.Stock.Movements);
    }

    [Fact]
    public async Task Saving_a_draft_keeps_what_was_typed_without_touching_stock()
    {
        var s = await NewSetupAsync(100m);
        var started = await s.Service.StartAsync();
        var item = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        await s.Service.SaveEntriesAsync(started.CountId, new[] { new StockCountEntry(item.ItemId, 2m, "Box") });
        var line = (await s.Service.GetAsync(started.CountId)).Lines.Single();

        Assert.True(line.IsCounted);
        Assert.Equal(2m, line.EnteredQuantity);
        Assert.Equal("Box", line.UnitCode);
        Assert.Equal(60m, line.CountedQuantity);        // 2 boxes x 30
        Assert.Equal(-40m, line.Difference);
        Assert.Empty(s.Stock.Movements);
    }
}
