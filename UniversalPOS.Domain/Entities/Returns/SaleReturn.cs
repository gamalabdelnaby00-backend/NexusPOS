
using System;
using System.Collections.Generic;
using System.Linq;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Domain.Entities;

public class SaleReturn
{
    private readonly List<SaleReturnItem> _items = new();

    public int Id { get; private set; }
    public int SaleId { get; private set; }
    public int ProcessedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;

    public SaleReturnStatus Status { get; private set; } = SaleReturnStatus.Draft;
    public string Reason { get; private set; } = string.Empty;

    public IReadOnlyCollection<SaleReturnItem> Items => _items.AsReadOnly();

    // ---- where and by whom the return was made (null for older returns)
    public string? ReturnNumber { get; private set; }
    public int? BranchId { get; private set; }
    /// <summary>The shift of the employee who took the return: the refund belongs to this shift's accounts.</summary>
    public int? CashShiftId { get; private set; }
    /// <summary>The shift of the original sale, kept only as a reference. It is never reopened or changed.</summary>
    public int? OriginalCashShiftId { get; private set; }
    public int? OriginalCashierUserId { get; private set; }
    /// <summary>One value per confirmation: sending the same confirmation twice cannot return the goods twice.</summary>
    public Guid? OperationId { get; private set; }
    public bool RefundMethodDiffersFromOriginal { get; private set; }
    /// <summary>The supervisor who approved what the cashier could not do alone (another branch, another refund method).</summary>
    public int? ApprovedByUserId { get; private set; }

    public decimal TotalRefund => _items.Sum(x => x.LineTotal);

    private SaleReturn()
    {
    }

    public SaleReturn(int saleId, int userId, string reason)
    {
        if (saleId <= 0)
            throw new ArgumentOutOfRangeException(nameof(saleId));

        if (userId <= 0)
            throw new ArgumentOutOfRangeException(nameof(userId));

        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException(
                "Return reason is required.", nameof(reason));

        SaleId = saleId;
        ProcessedByUserId = userId;
        Reason = reason.Trim();
    }

    public void SetContext(string returnNumber, int? branchId, int cashShiftId, int? originalCashShiftId, int? originalCashierUserId,
        Guid operationId, bool refundMethodDiffersFromOriginal)
    {
        if (Status != SaleReturnStatus.Draft)
            throw new InvalidOperationException("Only draft returns can be edited.");
        if (string.IsNullOrWhiteSpace(returnNumber)) throw new ArgumentException("Return number is required.", nameof(returnNumber));
        if (cashShiftId <= 0) throw new ArgumentOutOfRangeException(nameof(cashShiftId));
        if (operationId == Guid.Empty) throw new ArgumentException("Operation id is required.", nameof(operationId));

        ReturnNumber = returnNumber.Trim();
        BranchId = branchId;
        CashShiftId = cashShiftId;
        OriginalCashShiftId = originalCashShiftId;
        OriginalCashierUserId = originalCashierUserId;
        OperationId = operationId;
        RefundMethodDiffersFromOriginal = refundMethodDiffersFromOriginal;
    }

    public void SetApprover(int approverUserId)
    {
        if (approverUserId <= 0) throw new ArgumentOutOfRangeException(nameof(approverUserId));
        ApprovedByUserId = approverUserId;
    }

    public void AddItem(SaleReturnItem item)
    {
        if (Status != SaleReturnStatus.Draft)
            throw new InvalidOperationException(
                "Only draft returns can be edited.");

        ArgumentNullException.ThrowIfNull(item);

        if (_items.Any(x => x.SaleItemId == item.SaleItemId))
            throw new InvalidOperationException(
                "The same sale item cannot be added twice.");

        _items.Add(item);
    }

    public void Complete()
    {
        if (Status != SaleReturnStatus.Draft)
            throw new InvalidOperationException(
                "Only draft returns can be completed.");

        if (_items.Count == 0)
            throw new InvalidOperationException(
                "Return must contain items.");

        Status = SaleReturnStatus.Completed;
    }

    public void Cancel()
    {
        if (Status != SaleReturnStatus.Draft)
            throw new InvalidOperationException(
                "Only draft returns can be cancelled.");

        Status = SaleReturnStatus.Cancelled;
    }
}
