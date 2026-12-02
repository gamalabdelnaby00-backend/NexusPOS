using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Inventory;

/// <summary>A unit a product can be counted in. Factor says how many base stock units it holds.</summary>
public sealed record StockCountUnitOption(string Code, string NameAr, string NameEn, decimal Factor);

/// <summary>Who is counting and from which branch. Both come from the signed-in user, never from typing.</summary>
public sealed record StockCountContext(int UserId, string UserName, int BranchId, string BranchName);

public sealed record StockBranchOption(int Id, string Name);

/// <summary>Product data needed to show and count one product.</summary>
public sealed record StockCountProductInfo(
    int ProductId, string Code, string Barcode, string Name, string CategoryName, int CategoryId,
    UnitOfMeasure BaseUnit, IReadOnlyList<ProductUnit> Units);

/// <summary>An active product with its balance at this moment (the source of a new count's frozen snapshot).</summary>
public sealed record StockSnapshotSource(int ProductId, decimal Quantity);

public sealed record StockCountLine(
    int ItemId, int ProductId, string Code, string Barcode, string Name, string CategoryName, int CategoryId,
    decimal SystemQuantity, bool IsCounted, decimal EnteredQuantity, string UnitCode,
    IReadOnlyList<StockCountUnitOption> Units, decimal CountedQuantity)
{
    /// <summary>Counted minus the balance frozen at the start, in the base unit. Zero until the line is counted.</summary>
    public decimal Difference => IsCounted ? CountedQuantity - SystemQuantity : 0m;
}

public sealed record StockCountDetails
{
    public int Id { get; init; }
    public string CountNumber { get; init; } = "";
    public StockAdjustmentStatus Status { get; init; }
    public int BranchId { get; init; }
    public string BranchName { get; init; } = "";
    public string CountedByName { get; init; } = "";
    public DateTime StartedAtUtc { get; init; }
    public DateTime? ApprovedAtUtc { get; init; }
    public string? ApprovedByName { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<StockCountLine> Lines { get; init; } = Array.Empty<StockCountLine>();
}

public sealed record StockCountRow(
    int Id, string CountNumber, string BranchName, string CountedByName, DateTime StartedAtUtc, DateTime? ApprovedAtUtc,
    string? ApprovedByName, StockAdjustmentStatus Status, int ItemsCount, decimal ShortageTotal, decimal SurplusTotal);

public sealed record StockCountFilter(int? BranchId = null, StockAdjustmentStatus? Status = null);

/// <summary>One line the user typed. A null quantity means "not counted".</summary>
public sealed record StockCountEntry(int ItemId, decimal? Quantity, string? UnitCode);

public sealed record StartCountResult(bool Success, int CountId, string? CountNumber, string? Error, int? ExistingCountId = null);

/// <summary>Outcome of an approval, for the confirmation message.</summary>
public sealed record ApproveCountResult(int AdjustedProducts, decimal ShortageTotal, decimal SurplusTotal);
