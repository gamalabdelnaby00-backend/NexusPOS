using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.SalesReturns;

public sealed record ReturnableLine(
    int SaleItemId, int ProductId, string Code, string Name, UnitOfMeasure Unit,
    decimal OriginalQuantity, decimal PreviouslyReturned, decimal UnitPrice)
{
    /// <summary>What can still be returned: sold minus everything already returned.</summary>
    public decimal Remaining => OriginalQuantity - PreviouslyReturned;
}

/// <summary>An invoice as the return screen needs it. Read from the database; nothing is typed by hand.</summary>
public sealed record ReturnableSale(
    int SaleId, DateTime SoldAtUtc, int? CashierUserId, string CashierName, string? CashierCode, string? CustomerPhone,
    int? BranchId, string BranchName, int? OriginalCashShiftId, decimal TotalAmount, decimal PaidAmount, SaleReturnStatus Status,
    IReadOnlyList<ReturnableLine> Lines,
    IReadOnlyDictionary<PaymentMethod, decimal> PaidByMethod,
    IReadOnlyDictionary<PaymentMethod, decimal> RefundedByMethod);

public sealed record ReturnLookupResult(
    ReturnableSale Sale, double HoursSinceSale, bool WithinReturnWindow,
    // RefundableByMethod: what each method can still give back (paid with it minus already refunded with it)
    IReadOnlyDictionary<PaymentMethod, decimal> RefundableByMethod);

/// <summary>Who is taking the return, in which branch and on which open shift. Taken from the signed-in user, never typed.</summary>
public sealed record ReturnContext(int UserId, string EmployeeCode, string EmployeeName, int? BranchId, string BranchName, int? ShiftId, string? ShiftNumber);

public sealed record ReturnUserBranch(int? BranchId, string BranchName, string EmployeeCode, string EmployeeName);

public sealed record ReturnLineCommand(int SaleItemId, decimal Quantity, ReturnItemCondition Condition);

/// <summary>
/// One confirmation of a return. <see cref="OperationId"/> is created when the screen opens the invoice and kept until the
/// return succeeds, so a double click or a repeated request never returns the goods twice.
/// RefundMethod null = back to the original payment method(s).
/// </summary>
public sealed record SaleReturnCommand(
    int SaleId, string Reason, IReadOnlyList<ReturnLineCommand> Lines, PaymentMethod? RefundMethod, string? ExternalReference, Guid OperationId,
    SupervisorCredentials? Supervisor = null);

/// <summary>The login of a supervisor, typed next to the cashier, who approves what the cashier may not do alone.</summary>
public sealed record SupervisorCredentials(string UserName, string Password);

public sealed record RefundLine(PaymentMethod Method, decimal Amount);

public sealed record SaleReturnResult(
    int ReturnId, string ReturnNumber, decimal TotalRefund, IReadOnlyList<RefundLine> Refunds, bool MethodDiffersFromOriginal,
    bool AlreadyProcessed, DateTime CreatedAtUtc, string? ApprovedBy = null);

public sealed class ReturnException : InvalidOperationException
{
    public const string NoOpenShift = "NoOpenShift";
    public const string SaleNotFound = "SaleNotFound";
    public const string SaleNotCompleted = "SaleNotCompleted";
    public const string WindowExpired = "WindowExpired";
    public const string CrossBranch = "CrossBranch";
    public const string QuantityExceeded = "QuantityExceeded";
    public const string InvalidQuantity = "InvalidQuantity";
    public const string NothingSelected = "NothingSelected";
    public const string ReasonRequired = "ReasonRequired";
    public const string DrawerTooLow = "DrawerTooLow";
    public const string RefundExceedsPaid = "RefundExceedsPaid";
    public const string MethodNeedsApproval = "MethodNeedsApproval";
    public const string ShiftNotOpen = "ShiftNotOpen";
    public const string SupervisorInvalid = "SupervisorInvalid";

    public string Code { get; }
    public string? Detail { get; }

    public ReturnException(string code, string message, string? detail = null) : base(message)
    {
        Code = code;
        Detail = detail;
    }
}
