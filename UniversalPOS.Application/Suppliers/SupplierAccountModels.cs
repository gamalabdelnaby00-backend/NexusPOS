using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Suppliers;

/// <summary>
/// A supplier's account in one line: what was bought (received orders), what went back (approved returns), what was paid and what was
/// paid back, and what is still owed. <see cref="Remaining"/> is negative when the supplier owes the pharmacy.
/// </summary>
public sealed record SupplierBalanceRow(int SupplierId, string Name, string? Code, bool IsActive,
    decimal Purchases, decimal Returns, decimal Paid, decimal Refunded, decimal Remaining);

public enum StatementEntryType { Purchase, Return, Payment, Refund }

/// <summary><see cref="Increase"/> is what the pharmacy owes more; <see cref="Decrease"/> is what it owes less. <see cref="Balance"/> runs on.</summary>
public sealed record StatementEntry(DateTime DateUtc, StatementEntryType Type, string Reference, string? Note,
    decimal Increase, decimal Decrease, decimal Balance);

public sealed record SupplierStatement(int SupplierId, string SupplierName, DateTime? From, DateTime? To, decimal OpeningBalance,
    IReadOnlyList<StatementEntry> Entries, decimal TotalPurchases, decimal TotalReturns, decimal TotalPaid, decimal TotalRefunded,
    decimal ClosingBalance);

/// <summary>A received order with what is left to pay on it.</summary>
public sealed record OpenPurchase(int PurchaseId, string Number, DateTime ReceivedAtUtc, decimal Total, decimal Returned, decimal Paid, decimal Remaining);

public sealed record RegisterSupplierPaymentCommand(Guid OperationId, int SupplierId, int? PurchaseId, decimal Amount, PaymentMethod Method, string? Notes);

public sealed record ReturnableLine(int PurchaseItemId, int ProductId, string ProductName, bool TracksBatches,
    decimal ReceivedQuantity, decimal AlreadyReturned, decimal Returnable, decimal UnitCost);

public sealed record RequestedReturnLine(int PurchaseItemId, decimal Quantity, int? BatchId);

public sealed record CreatePurchaseReturnRequest(int PurchaseId, string Reason, IReadOnlyList<RequestedReturnLine> Lines);

public sealed record PurchaseReturnRow(int Id, string ReturnNumber, DateTime CreatedAtUtc, int SupplierId, string SupplierName,
    int PurchaseId, string PurchaseNumber, decimal Total, UniversalPOS.Domain.Entities.PurchaseReturnStatus Status, string Reason);

public sealed record ReceivedPurchaseOption(int PurchaseId, string Number, DateTime ReceivedAtUtc, decimal Total);
