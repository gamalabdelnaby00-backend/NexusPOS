using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Inventory;

/// <summary>
/// Physical stock count. Starting a count freezes the system balance of every active product (the snapshot); counted
/// quantities are typed in any unit of the product and converted to the base unit; approving creates stock movements
/// only for the differences, once. Approving the same count again does nothing and fails. The adjustment applied to the
/// live balance is (counted - frozen balance), so sales made while counting are never lost.
/// </summary>
public sealed class StockCountService
{
    private readonly IStockCountRepository _counts;
    private readonly IStockRepository _stock;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;

    public StockCountService(IStockCountRepository counts, IStockRepository stock, IAuditLogRepository audit,
        IUnitOfWork unitOfWork, CurrentUserSession session, PermissionChecker permissions, TimeProvider? time = null)
    {
        _counts = counts; _stock = stock; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions; _time = time ?? TimeProvider.System;
    }

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    private int RequireUser() => _session.UserId ?? throw new UnauthorizedAccessException("Sign in first.");

    private void Require(string permission)
    {
        if (!_permissions.HasPermission(permission))
            throw new UnauthorizedAccessException($"Permission denied: {permission}");
    }

    private void RequireView()
    {
        RequireUser();
        if (!_permissions.HasPermission(PermissionCodes.Inventory.CountStock) &&
            !_permissions.HasPermission(PermissionCodes.Inventory.ApproveCount) &&
            !_permissions.HasPermission(PermissionCodes.Inventory.ViewBalances))
            throw new UnauthorizedAccessException("Permission denied: " + PermissionCodes.Inventory.CountStock);
    }

    public bool CanCount => _permissions.HasPermission(PermissionCodes.Inventory.CountStock);
    public bool CanApprove => _permissions.HasPermission(PermissionCodes.Inventory.ApproveCount);

    // ------------------------------------------------------------------ units

    /// <summary>The units a product can be counted in: its base unit first, then every active unit.</summary>
    public static IReadOnlyList<StockCountUnitOption> BuildUnits(StockCountProductInfo product)
    {
        var active = product.Units.Where(u => u.IsActive).ToList();
        var options = new List<StockCountUnitOption>();

        // The system balance is in the base unit, so it must always be a choice even when only bigger units are defined.
        if (!active.Any(u => u.IsBase))
        {
            var names = PurchaseUnitResolver.BaseUnitNames(product.BaseUnit);
            options.Add(new StockCountUnitOption(product.BaseUnit.ToString(), names.Ar, names.En, 1m));
        }

        foreach (var unit in active.OrderBy(u => u.ConversionToBase))
            options.Add(new StockCountUnitOption(unit.Code, unit.NameAr, unit.NameEn, unit.ConversionToBase));

        return options;
    }

    public static string BaseUnitCode(IReadOnlyList<StockCountUnitOption> units) =>
        (units.FirstOrDefault(u => u.Factor == 1m) ?? units[0]).Code;

    // ------------------------------------------------------------------ context and lists

    /// <summary>Who is counting and from which branch (taken from the signed-in user, never typed).</summary>
    public async Task<StockCountContext> GetContextAsync()
    {
        int userId = RequireUser();
        RequireView();
        return await _counts.GetContextAsync(userId)
            ?? throw new StockCountException(StockCountException.NoBranch, "The signed-in user has no branch.");
    }

    public async Task<IReadOnlyList<StockBranchOption>> ListBranchesAsync()
    {
        RequireView();
        return await _counts.ListBranchesAsync();
    }

    public async Task<IReadOnlyList<StockCountRow>> ListAsync(StockCountFilter? filter = null)
    {
        RequireView();
        return await _counts.ListAsync(filter ?? new StockCountFilter());
    }

    // ------------------------------------------------------------------ start

    /// <summary>
    /// Starts a count for the user's branch and freezes the system balances. When the branch already has an open count,
    /// nothing is created and the open one is reported so the screen can continue it.
    /// </summary>
    public async Task<StartCountResult> StartAsync(string? notes = null)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Inventory.CountStock);

        var context = await _counts.GetContextAsync(userId)
            ?? throw new StockCountException(StockCountException.NoBranch, "The signed-in user has no branch.");

        var open = await _counts.FindOpenCountAsync(context.BranchId);
        if (open is { } existing)
            return new StartCountResult(false, 0, existing.Number, "OpenCountExists", existing.Id);

        StockAdjustment? count = null;
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            // Read inside the transaction so the frozen balances are the ones at the moment the count starts.
            var sources = await _counts.GetSnapshotSourcesAsync();
            if (sources.Count == 0)
                throw new StockCountException(StockCountException.NoProducts, "There are no active products to count.");

            DateTime now = UtcNow;
            int year = _time.GetLocalNow().Year;
            int sequence = await _counts.NextSequenceAsync($"StockCount-{year}");
            string number = $"CNT-{year}-{sequence:D6}";

            count = StockAdjustment.StartCount(number, context.BranchId, userId, now, notes);
            foreach (var source in sources)
                count.AddItem(StockAdjustmentItem.Snapshot(source.ProductId, source.Quantity));   // the frozen balance

            await _counts.AddAsync(count);
            await _counts.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "StockCount.Start", nameof(StockAdjustment), count.Id.ToString(),
                $"number={number}; branch={context.BranchId}; products={sources.Count}", null));
        });

        return new StartCountResult(true, count!.Id, count.CountNumber, null);
    }

    // ------------------------------------------------------------------ read

    public async Task<StockCountDetails> GetAsync(int countId)
    {
        RequireView();
        var count = await _counts.GetByIdAsync(countId)
            ?? throw new KeyNotFoundException($"Stock count {countId} was not found.");

        var products = await _counts.GetProductInfoAsync(count.Items.Select(i => i.ProductId).Distinct().ToList());
        var names = await _counts.GetNamesAsync(count);

        var lines = new List<StockCountLine>();
        foreach (var item in count.Items)
        {
            if (!products.TryGetValue(item.ProductId, out var product)) continue;

            var units = BuildUnits(product).ToList();
            // A unit that was edited or switched off after the quantity was typed must still show what was typed.
            if (item.IsCounted && item.CountUnitCode is { Length: > 0 } saved &&
                !units.Any(u => string.Equals(u.Code, saved, StringComparison.OrdinalIgnoreCase)))
                units.Add(new StockCountUnitOption(saved, saved, saved, item.CountUnitFactor));

            string unitCode = item.IsCounted && item.CountUnitCode is { Length: > 0 } code ? code : BaseUnitCode(units);
            lines.Add(new StockCountLine(item.Id, item.ProductId, product.Code, product.Barcode, product.Name, product.CategoryName,
                product.CategoryId, item.SystemQuantity, item.IsCounted, item.IsCounted ? item.EnteredQuantity : 0m, unitCode,
                units, item.CountedQuantity));
        }

        return new StockCountDetails
        {
            Id = count.Id,
            CountNumber = count.CountNumber ?? $"ADJ-{count.Id:D4}",
            Status = count.Status,
            BranchId = count.BranchId ?? 0,
            BranchName = names.BranchName,
            CountedByName = names.CountedByName,
            StartedAtUtc = count.StartedAtUtc ?? count.CreatedAtUtc,
            ApprovedAtUtc = count.ApprovedAtUtc,
            ApprovedByName = names.ApprovedByName,
            Notes = count.Reason,
            Lines = lines.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
        };
    }

    // ------------------------------------------------------------------ typing the counted quantities

    /// <summary>Saves the typed quantities of an open count (a draft the user can come back to).</summary>
    public async Task SaveEntriesAsync(int countId, IReadOnlyList<StockCountEntry> entries)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Inventory.CountStock);
        ArgumentNullException.ThrowIfNull(entries);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var count = await LoadOpenAsync(countId);
            await ApplyEntriesAsync(count, entries);
            await _audit.AddAsync(new AuditLog(userId, "StockCount.Save", nameof(StockAdjustment), count.Id.ToString(),
                $"number={count.CountNumber}; counted={count.Items.Count(i => i.IsCounted)}", null));
        });
    }

    private async Task<StockAdjustment> LoadOpenAsync(int countId)
    {
        var count = await _counts.GetByIdAsync(countId)
            ?? throw new KeyNotFoundException($"Stock count {countId} was not found.");
        if (count.Status != StockAdjustmentStatus.Draft)
            throw new StockCountException(StockCountException.NotOpen, "This count is already approved or cancelled.");
        return count;
    }

    private async Task ApplyEntriesAsync(StockAdjustment count, IReadOnlyList<StockCountEntry> entries)
    {
        if (entries.Count == 0) return;

        var itemsById = count.Items.ToDictionary(i => i.Id);
        var productIds = entries.Where(e => itemsById.ContainsKey(e.ItemId)).Select(e => itemsById[e.ItemId].ProductId).Distinct().ToList();
        var products = await _counts.GetProductInfoAsync(productIds);

        foreach (var entry in entries)
        {
            if (!itemsById.TryGetValue(entry.ItemId, out var item))
                throw new StockCountException(StockCountException.ItemNotFound, $"Item {entry.ItemId} is not part of this count.");

            if (entry.Quantity is null)
            {
                item.ClearCount();
                continue;
            }

            decimal quantity = entry.Quantity.Value;
            if (quantity < 0m || decimal.Round(quantity, 3) != quantity)
                throw new StockCountException(StockCountException.InvalidQuantity,
                    "Quantities must not be negative and can have at most 3 decimal places.", products.TryGetValue(item.ProductId, out var p0) ? p0.Name : null);

            if (!products.TryGetValue(item.ProductId, out var product))
                throw new StockCountException(StockCountException.ItemNotFound, $"Product {item.ProductId} was not found.");

            var units = BuildUnits(product).ToList();
            var unit = string.IsNullOrWhiteSpace(entry.UnitCode)
                ? units.First(u => u.Code == BaseUnitCode(units))
                : units.FirstOrDefault(u => string.Equals(u.Code, entry.UnitCode, StringComparison.OrdinalIgnoreCase));

            // Re-sending a unit that was only kept for display (see GetAsync) keeps its saved factor.
            if (unit is null && item.IsCounted && string.Equals(item.CountUnitCode, entry.UnitCode, StringComparison.OrdinalIgnoreCase))
                unit = new StockCountUnitOption(item.CountUnitCode!, item.CountUnitCode!, item.CountUnitCode!, item.CountUnitFactor);

            if (unit is null)
                throw new StockCountException(StockCountException.UnitNotAllowed,
                    $"The unit '{entry.UnitCode}' is not available for {product.Name}.", product.Name);

            if (decimal.Round(quantity * unit.Factor, 3, MidpointRounding.AwayFromZero) < 0m)
                throw new StockCountException(StockCountException.InvalidQuantity, "Invalid quantity.", product.Name);

            item.RecordCount(quantity, unit.Code, unit.Factor);
        }
    }

    // ------------------------------------------------------------------ approve / cancel

    /// <summary>
    /// Saves the typed quantities and approves the count in one transaction. Stock movements are created only for the
    /// products whose counted quantity differs from the frozen balance, and only the first time.
    /// </summary>
    public async Task<ApproveCountResult> ApproveAsync(int countId, IReadOnlyList<StockCountEntry>? entries = null)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Inventory.ApproveCount);

        int adjusted = 0;
        decimal shortage = 0m, surplus = 0m;

        try
        {
            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                var count = await LoadOpenAsync(countId);          // a second approval stops here: no second adjustment
                if (entries is { Count: > 0 }) await ApplyEntriesAsync(count, entries);

                if (!count.Items.Any(i => i.IsCounted))
                    throw new StockCountException(StockCountException.NothingCounted, "Count at least one product before approving.");

                DateTime now = UtcNow;
                count.ApproveCount(userId, now);
                string number = count.CountNumber ?? $"ADJ-{count.Id:D4}";

                var products = await _counts.GetProductInfoAsync(count.Items.Where(i => i.IsCounted).Select(i => i.ProductId).ToList());

                foreach (var item in count.Items.Where(i => i.IsCounted))
                {
                    decimal difference = item.CountedQuantity - item.SystemQuantity;   // against the frozen balance
                    if (difference == 0m) continue;

                    var balance = await _stock.GetBalanceAsync(item.ProductId);
                    if (balance is null)
                    {
                        if (difference < 0m)
                            throw new StockCountException(StockCountException.BalanceTooLow, "The stock balance is lower than the shortage.",
                                products.TryGetValue(item.ProductId, out var pn) ? pn.Name : item.ProductId.ToString());
                        balance = new StockBalance(item.ProductId);
                        await _stock.AddBalanceAsync(balance);
                    }

                    if (difference > 0m)
                    {
                        balance.Increase(difference);
                        surplus += difference;
                    }
                    else
                    {
                        if (-difference > balance.Quantity)
                            throw new StockCountException(StockCountException.BalanceTooLow, "The stock balance is lower than the shortage.",
                                products.TryGetValue(item.ProductId, out var pn) ? pn.Name : item.ProductId.ToString());
                        balance.Decrease(-difference);
                        shortage += -difference;
                    }

                    await _stock.UpdateBalanceAsync(balance);
                    await _stock.AddMovementAsync(new StockMovement(item.ProductId,
                        difference > 0m ? StockMovementType.AdjustmentIncrease : StockMovementType.AdjustmentDecrease,
                        difference, "StockCount", number, $"Stock count {number}", userId));
                    adjusted++;
                }

                await _audit.AddAsync(new AuditLog(userId, "StockCount.Approve", nameof(StockAdjustment), count.Id.ToString(),
                    $"number={number}; counted={count.Items.Count(i => i.IsCounted)}; adjusted={adjusted}; shortage={shortage:0.###}; surplus={surplus:0.###}", null));
            });
        }
        catch (Exception ex) when (ex.GetType().Name == "DbUpdateConcurrencyException")
        {
            // Somebody else approved (or changed) the count, or a balance moved, between our read and our write.
            throw new ConcurrencyConflictException(ex);
        }

        return new ApproveCountResult(adjusted, shortage, surplus);
    }

    public async Task CancelAsync(int countId)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Inventory.CountStock);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var count = await LoadOpenAsync(countId);
            count.Cancel();
            await _audit.AddAsync(new AuditLog(userId, "StockCount.Cancel", nameof(StockAdjustment), count.Id.ToString(),
                $"number={count.CountNumber}", null));
        });
    }
}
