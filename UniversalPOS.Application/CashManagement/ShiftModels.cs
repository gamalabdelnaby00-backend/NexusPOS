using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.CashManagement;

public sealed record ShiftEmployeeInfo(int EmployeeId, string Code, string FullName, string JobTitle, int BranchId, string BranchName, bool IsActive);

public sealed record ShiftBranchOption(int Id, string Name);

/// <summary>The branches whose shifts a user may see: all of them, or only <see cref="BranchId"/>.</summary>
public sealed record ShiftScope(bool AllBranches, int? BranchId);

/// <summary>Who owns a shift and where: the details shown on the close screen.</summary>
public sealed record ShiftHeader(
    int ShiftId, string? ShiftNumber, int UserId, string EmployeeCode, string EmployeeName, string JobTitle,
    int? BranchId, string BranchName, DateTime OpenedAtUtc, decimal OpeningFloat, CashShiftStatus Status);

/// <summary>One payment method of a shift: what was sold and refunded with it and what the shift should hold for it.</summary>
public sealed record ShiftMethodLine(PaymentMethod Method, decimal Sales, decimal Refunds, decimal Expected);

public sealed record ShiftClosePreview(ShiftHeader Header, decimal TotalSales, IReadOnlyList<ShiftMethodLine> Methods, bool ShowExpected);

public sealed record StartShiftResult(int ShiftId, int TerminalId, string ShiftNumber, int BranchId);

public sealed record ShiftSettlementLine(PaymentMethod Method, decimal Expected, decimal Actual, decimal Difference);

public sealed record ShiftCloseResult(
    int ShiftId, string ShiftNumber, decimal ExpectedTotal, decimal ActualTotal, decimal TotalDifference,
    CashShiftStatus Status, IReadOnlyList<ShiftSettlementLine> Lines);

public enum ShiftOutcome
{
    /// <summary>Not closed yet.</summary>
    Open = 0,
    /// <summary>Every payment method matches.</summary>
    Balanced = 1,
    /// <summary>Some money is missing.</summary>
    Shortage = 2,
    /// <summary>There is more than expected.</summary>
    Surplus = 3,
    /// <summary>A shortage in one method and a surplus in another.</summary>
    Mixed = 4
}

public sealed record ShiftListFilter(string? EmployeeCode = null, int? BranchId = null, DateTime? FromDate = null, DateTime? ToDate = null, CashShiftStatus? Status = null);

public sealed record ShiftRow(
    int ShiftId, string ShiftNumber, int UserId, string EmployeeCode, string EmployeeName, string BranchName,
    DateTime OpenedAtUtc, decimal OpeningFloat, decimal CashSales, decimal OtherSales,
    decimal? ExpectedTotal, decimal? ActualTotal, decimal? TotalDifference,
    decimal Shortage, decimal Surplus, CashShiftStatus Status, DateTime? ClosedAtUtc)
{
    public decimal TotalSales => CashSales + OtherSales;

    public ShiftOutcome Outcome => ShiftMath.Classify(Status, Shortage, Surplus);
}

/// <summary>The accounting of a shift, one payment method at a time. No database: easy to test.</summary>
public static class ShiftMath
{
    /// <summary>
    /// Cash expected = opening cash + the drawer movements of the shift (cash sales, cash refunds, deposits, withdrawals,
    /// expenses...). Any other method expected = its sales - its refunds. Methods are never mixed.
    /// </summary>
    public static IReadOnlyList<ShiftMethodLine> Calculate(
        decimal openingFloat, decimal netCashMovements,
        IReadOnlyDictionary<PaymentMethod, decimal> salesByMethod, IReadOnlyDictionary<PaymentMethod, decimal> refundsByMethod)
    {
        var lines = new List<ShiftMethodLine>();
        foreach (var method in Enum.GetValues<PaymentMethod>())
        {
            decimal sales = salesByMethod.TryGetValue(method, out var s) ? s : 0m;
            decimal refunds = refundsByMethod.TryGetValue(method, out var r) ? r : 0m;
            decimal expected = method == PaymentMethod.Cash ? openingFloat + netCashMovements : sales - refunds;
            lines.Add(new ShiftMethodLine(method, sales, refunds, expected));
        }
        return lines;
    }

    public static ShiftOutcome Classify(CashShiftStatus status, decimal shortage, decimal surplus)
    {
        if (status == CashShiftStatus.Open) return ShiftOutcome.Open;
        if (shortage > 0m && surplus > 0m) return ShiftOutcome.Mixed;
        if (shortage > 0m) return ShiftOutcome.Shortage;
        if (surplus > 0m) return ShiftOutcome.Surplus;
        return ShiftOutcome.Balanced;
    }

    /// <summary>The shortage and surplus of a set of differences (actual - expected), each reported as a positive amount.</summary>
    public static (decimal Shortage, decimal Surplus) Split(IEnumerable<decimal> differences)
    {
        decimal shortage = 0m, surplus = 0m;
        foreach (var difference in differences)
        {
            if (difference < 0m) shortage += -difference;
            else if (difference > 0m) surplus += difference;
        }
        return (shortage, surplus);
    }
}
