using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Purchasing;

public sealed record SupplierOption(int Id, string Name, string? Code);

public sealed record PurchaseUserContext(int UserId, string DisplayName, int BranchId, string BranchName);

/// <summary>Raw product row from the database; <see cref="PurchaseOrderService"/> turns it into unit options.</summary>
public sealed record PurchaseProductData(
    int ProductId, string Code, string Name, string Barcode, string CategoryName, string? Manufacturer,
    string? PreferredSupplierName, UnitOfMeasure BaseUnit, decimal BaseCost, bool IsActive,
    IReadOnlyList<ProductUnit> Units);

public sealed record PurchaseUnitOption(string Code, string NameAr, string NameEn, decimal Factor, decimal UnitCost);

public sealed record PurchaseProductInfo(
    int ProductId, string Code, string Name, string Barcode, string CategoryName, string? Manufacturer,
    string? PreferredSupplierName, IReadOnlyList<PurchaseUnitOption> Units, string DefaultUnitCode);

public sealed record PurchaseOrderLineRequest(int ProductId, string? UnitCode, decimal Quantity);

public sealed record CreatePurchaseOrderRequest(int SupplierId, IReadOnlyList<PurchaseOrderLineRequest> Lines, string? Notes = null);

public sealed class PurchaseOrderResult
{
    public bool Success { get; init; }
    public int PurchaseId { get; init; }
    public string? OrderNumber { get; init; }
    /// <summary>Field (or "Lines[i]") to message key, localised by the screen.</summary>
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();
}

public sealed record PurchaseOrderFilter(int? SupplierId = null, int? BranchId = null, PurchaseStatus? Status = null,
    string? Search = null, int? CreatedByUserId = null);

public sealed record PurchaseProductLookup(PurchaseProductInfo? Product, string? ErrorKey);

public sealed record PurchaseOrderRow(
    int Id, string OrderNumber, string SupplierName, string BranchName, string CreatedByName, DateTime CreatedAtUtc,
    decimal TotalAmount, PurchaseStatus Status, DateTime? ApprovedAtUtc, string? ApprovedByName);

public sealed record PurchaseOrderNames(
    string SupplierName, string? SupplierPhone, string? SupplierTaxNumber, string BranchName, string CreatedByName,
    string? ApprovedByName, string? RejectedByName, string? ReceivedByName);

public sealed record PurchaseOrderLine(
    int ItemId, int ProductId, string Code, string Name, string UnitCode, string UnitNameAr, string UnitNameEn,
    decimal Factor, decimal Quantity, decimal UnitCost, decimal LineTotal, decimal BaseQuantity, bool TracksBatches = false);

/// <summary>
/// One batch of an order line arriving: its own number, expiry (and production) date and quantity in base units. The batches of a
/// line of a batch-stocked product must add up to the line's base quantity.
/// </summary>
public sealed record ReceivedBatchLine(int PurchaseItemId, string BatchNumber, DateTime ExpiryDate, DateTime? ProductionDate, decimal Quantity);

public sealed class PurchaseOrderDetails
{
    public int Id { get; init; }
    public string OrderNumber { get; init; } = "";
    public PurchaseStatus Status { get; init; }
    public int SupplierId { get; init; }
    public PurchaseOrderNames Names { get; init; } = null!;
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? ApprovedAtUtc { get; init; }
    public DateTime? RejectedAtUtc { get; init; }
    public string? RejectionReason { get; init; }
    public DateTime? ReceivedAtUtc { get; init; }
    public DateTime? LastModifiedAtUtc { get; init; }
    public string? Notes { get; init; }
    public decimal TotalAmount { get; init; }
    public IReadOnlyList<PurchaseOrderLine> Lines { get; init; } = Array.Empty<PurchaseOrderLine>();
}

public sealed record PurchaseProductSnapshot(int ProductId, string Code, string Name, decimal MinStock, decimal Stock);

/// <summary>One order line with the real figures a manager needs before approving.</summary>
public sealed record PurchaseAnalysisLine(
    int ItemId, int ProductId, string Code, string Name, decimal CurrentStock, decimal MinStock,
    bool BelowOrAtMinimum, decimal SoldInPeriod, decimal AverageDailySales, decimal? DaysOfCover,
    bool NearStockout, decimal RequestedBaseQuantity, decimal? SuggestedBaseQuantity, int SalesRank);

public sealed class PurchaseAnalysis
{
    public int PeriodDays { get; init; }
    public IReadOnlyList<PurchaseAnalysisLine> Lines { get; init; } = Array.Empty<PurchaseAnalysisLine>();
    public IReadOnlyList<PurchaseAnalysisLine> BestSellers { get; init; } = Array.Empty<PurchaseAnalysisLine>();
    public IReadOnlyList<PurchaseAnalysisLine> WorstSellers { get; init; } = Array.Empty<PurchaseAnalysisLine>();
}
