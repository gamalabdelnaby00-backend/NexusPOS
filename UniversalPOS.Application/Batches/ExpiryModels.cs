namespace UniversalPOS.Application.Batches;

public enum ExpiryStatusFilter { All, Expired, ExpiringSoon, Valid }

/// <summary>What the expiry screen asks for. <see cref="WithinDays"/> only matters for <see cref="ExpiryStatusFilter.ExpiringSoon"/>.</summary>
public sealed record ExpiryFilter(
    string? ProductTerm = null,
    string? BatchNumber = null,
    DateTime? ExpiresFrom = null,
    DateTime? ExpiresTo = null,
    ExpiryStatusFilter Status = ExpiryStatusFilter.All,
    int? WithinDays = null,
    bool AllBranches = false);

/// <summary>The part of the filter the database answers (text and dates, and which branches).</summary>
public sealed record ExpiryQuery(string? ProductTerm, string? BatchNumber, DateTime? ExpiresFrom, DateTime? ExpiresTo, bool AllBranches);

/// <summary>One batch held by one branch, straight from the database.</summary>
public sealed record ExpiryStockRow(int BranchId, string BranchName, int ProductId, string ProductCode, string ProductName,
    int BatchId, string BatchNumber, DateTime? ProductionDate, DateTime? ExpiryDate, decimal Quantity, decimal UnitCost);

public sealed record ExpiryRow(int BranchId, string BranchName, int ProductId, string ProductCode, string ProductName,
    int BatchId, string BatchNumber, DateTime? ProductionDate, DateTime? ExpiryDate, int? DaysToExpiry, BatchStatus Status,
    decimal Quantity, decimal UnitCost, decimal Value);

public sealed record ExpiryTotals(int Batches, decimal Quantity, decimal Value);

/// <summary>Batches that expire within <see cref="WithinDays"/> days from today (not expired yet), counting those of the shorter periods too.</summary>
public sealed record ExpiryBucket(int WithinDays, ExpiryTotals Totals);

public sealed record ExpiryBranchTotals(int BranchId, string BranchName, ExpiryTotals Expired, ExpiryTotals Expiring);

public sealed record ExpiryReport(
    IReadOnlyList<ExpiryRow> Rows,
    ExpiryTotals Expired,
    IReadOnlyList<ExpiryBucket> Buckets,
    IReadOnlyList<ExpiryBranchTotals> Branches,
    IReadOnlyList<int> AlertDays,
    bool CostVisible);
