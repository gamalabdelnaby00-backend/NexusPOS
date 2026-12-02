using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Domain.Entities;
public class CashShift 
{
    public int Id 
    {get; private set;} 
    public int UserId {get; private set;} 
    public int TerminalId {get; private set;} 
    public DateTime OpenedAtUtc {get; private set;} 
    public DateTime? ClosedAtUtc {get; private set;} 
    public decimal OpeningFloat {get; private set;} 
    public decimal? CountedCash {get; private set;} 
    public decimal? ExpectedCash {get; private set;} 
    public decimal? Difference {get; private set;} 
    public CashShiftStatus Status {get; private set;}=CashShiftStatus.Open; 
    // ---- shift number, branch and the settlement by payment method (older shifts have none of these)
    public string? ShiftNumber {get; private set;}
    public int? BranchId {get; private set;}
    public int? ClosedByUserId {get; private set;}
    public decimal? ExpectedTotal {get; private set;}
    public decimal? ActualTotal {get; private set;}
    public decimal? TotalDifference {get; private set;}
    /// <summary>Concurrency token: a shift cannot be closed twice at the same moment.</summary>
    public byte[] RowVersion {get; private set;} = Array.Empty<byte>();
    private readonly List<CashShiftSettlement> _settlements = new();
    public IReadOnlyCollection<CashShiftSettlement> Settlements => _settlements.AsReadOnly();
    public string? CloseNotes {get; private set;} public int? DifferenceApprovedByUserId {get; private set;} public DateTime? DifferenceApprovedAtUtc {get; private set;} private CashShift(){} 
    public CashShift(int userId,int terminalId,decimal openingFloat)
    {
        if(userId<=0||terminalId<=0)
            throw new ArgumentOutOfRangeException("User and terminal IDs must be positive.");
        if (openingFloat < 0m || decimal.Round(openingFloat, 2) != openingFloat)
            throw new ArgumentOutOfRangeException(nameof(openingFloat), "Opening float must be non-negative and have at most two decimal places.");

        UserId = userId;
        TerminalId = terminalId;
        OpeningFloat = openingFloat;
        OpenedAtUtc = DateTime.UtcNow;
        Status = CashShiftStatus.Open;
    } public void RequestClose(decimal expectedCash,decimal countedCash,string? notes=null)
    {
        if(Status!=CashShiftStatus.Open)
            throw new InvalidOperationException("Only open shifts can be closed.");
        if (expectedCash < 0m || countedCash < 0m ||
            decimal.Round(expectedCash, 2) != expectedCash ||
            decimal.Round(countedCash, 2) != countedCash)
            throw new ArgumentOutOfRangeException(nameof(countedCash), "Cash values must be non-negative and have at most two decimal places.");

        ExpectedCash = expectedCash;
        CountedCash = countedCash;
        Difference = countedCash - expectedCash;
        CloseNotes = notes?.Trim();
        ClosedAtUtc = DateTime.UtcNow;
        Status = Difference == 0m ? CashShiftStatus.Closed : CashShiftStatus.PendingApproval;
    }

    /// <summary>Opens a shift with its generated number and branch.</summary>
    public static CashShift Start(int userId, int terminalId, decimal openingFloat, int branchId, string shiftNumber, DateTime openedAtUtc)
    {
        if (branchId <= 0) throw new ArgumentOutOfRangeException(nameof(branchId));
        if (string.IsNullOrWhiteSpace(shiftNumber)) throw new ArgumentException("Shift number is required.", nameof(shiftNumber));
        var shift = new CashShift(userId, terminalId, openingFloat)
        {
            BranchId = branchId,
            ShiftNumber = shiftNumber.Trim()
        };
        shift.OpenedAtUtc = openedAtUtc;
        return shift;
    }

    /// <summary>
    /// Closes the shift with one settlement line per payment method. The cash line also fills the cash columns used by older
    /// screens. The shift is Closed when every method matches, otherwise PendingApproval until another user approves it.
    /// </summary>
    public void CloseWithSettlements(int closedByUserId, IReadOnlyCollection<CashShiftSettlement> lines, string? notes, DateTime closedAtUtc)
    {
        if (Status != CashShiftStatus.Open)
            throw new InvalidOperationException("Only open shifts can be closed.");
        if (closedByUserId <= 0) throw new ArgumentOutOfRangeException(nameof(closedByUserId));
        ArgumentNullException.ThrowIfNull(lines);
        var cash = lines.FirstOrDefault(l => l.Method == PaymentMethod.Cash)
            ?? throw new ArgumentException("The cash line is required.", nameof(lines));
        if (lines.GroupBy(l => l.Method).Any(g => g.Count() > 1))
            throw new ArgumentException("Each payment method can appear once.", nameof(lines));

        _settlements.AddRange(lines);
        ExpectedCash = cash.ExpectedAmount;
        CountedCash = cash.ActualAmount;
        Difference = cash.Difference;
        ExpectedTotal = lines.Sum(l => l.ExpectedAmount);
        ActualTotal = lines.Sum(l => l.ActualAmount);
        TotalDifference = ActualTotal - ExpectedTotal;
        ClosedByUserId = closedByUserId;
        ClosedAtUtc = closedAtUtc;
        CloseNotes = notes?.Trim();
        Status = lines.All(l => l.Difference == 0m) ? CashShiftStatus.Closed : CashShiftStatus.PendingApproval;
    }

    public void ApproveDifference(int approverUserId)
    {
        if(Status!=CashShiftStatus.PendingApproval)
            throw new InvalidOperationException("No discrepancy is awaiting approval.");
        if(approverUserId<=0)
            throw new ArgumentOutOfRangeException(nameof(approverUserId));
        if(approverUserId==UserId)
            throw new InvalidOperationException("A cashier cannot approve the discrepancy of their own shift.");
        DifferenceApprovedByUserId=approverUserId;DifferenceApprovedAtUtc=DateTime.UtcNow;Status=CashShiftStatus.Closed;
    } 
}
