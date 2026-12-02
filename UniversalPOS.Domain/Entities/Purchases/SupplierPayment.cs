using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Domain.Entities;

public enum SupplierPaymentDirection
{
    /// <summary>The pharmacy paid the supplier (reduces what is owed to the supplier).</summary>
    Paid = 0,
    /// <summary>The supplier paid money back (it settles a balance the supplier owes the pharmacy).</summary>
    Refunded = 1
}

/// <summary>
/// Money paid to a supplier, or paid back by one. It is never edited or deleted: a mistake is corrected by a payment the other way.
/// <see cref="OperationId"/> is generated once per entry on screen and is unique, so pressing the button twice cannot record it twice.
/// </summary>
public sealed class SupplierPayment
{
    private SupplierPayment() { } // EF Core

    public SupplierPayment(Guid operationId, int supplierId, int? purchaseId, SupplierPaymentDirection direction, decimal amount,
        PaymentMethod method, int branchId, int createdByUserId, DateTime paidAtUtc, int? cashShiftId, string? notes)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("An operation id is required.", nameof(operationId));
        if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));
        if (purchaseId is <= 0) throw new ArgumentOutOfRangeException(nameof(purchaseId));
        if (amount <= 0m || decimal.Round(amount, 2) != amount)
            throw new ArgumentOutOfRangeException(nameof(amount), "The amount must be greater than zero, with at most 2 decimal places.");
        if (branchId <= 0) throw new ArgumentOutOfRangeException(nameof(branchId));
        if (createdByUserId <= 0) throw new ArgumentOutOfRangeException(nameof(createdByUserId));
        if (cashShiftId is <= 0) throw new ArgumentOutOfRangeException(nameof(cashShiftId));

        string? note = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (note is { Length: > 300 }) throw new ArgumentException("The notes are too long.", nameof(notes));

        OperationId = operationId;
        SupplierId = supplierId;
        PurchaseId = purchaseId;
        Direction = direction;
        Amount = amount;
        Method = method;
        BranchId = branchId;
        CreatedByUserId = createdByUserId;
        PaidAtUtc = paidAtUtc;
        CashShiftId = cashShiftId;
        Notes = note;
    }

    public int Id { get; private set; }
    public Guid OperationId { get; private set; }
    public int SupplierId { get; private set; }
    /// <summary>The order this payment settles; null when it was paid on the supplier's account.</summary>
    public int? PurchaseId { get; private set; }
    public SupplierPaymentDirection Direction { get; private set; }
    public decimal Amount { get; private set; }
    public PaymentMethod Method { get; private set; }
    public int BranchId { get; private set; }
    public int CreatedByUserId { get; private set; }
    public DateTime PaidAtUtc { get; private set; }
    /// <summary>The cash shift whose drawer the money went out of (or into); set for cash only.</summary>
    public int? CashShiftId { get; private set; }
    public string? Notes { get; private set; }
}
