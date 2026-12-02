namespace UniversalPOS.Domain.Entities;

public enum PurchaseReturnStatus
{
    PendingApproval = 0,
    Approved = 1,
    Cancelled = 2
}

/// <summary>One line of a purchase return: goods of one purchase-order line sent back to the supplier, in base units.</summary>
public sealed class PurchaseReturnItem
{
    private PurchaseReturnItem() { } // EF Core

    public PurchaseReturnItem(int purchaseItemId, int productId, string productName, decimal quantity, decimal unitCost, int? batchId)
    {
        if (purchaseItemId <= 0) throw new ArgumentOutOfRangeException(nameof(purchaseItemId));
        if (productId <= 0) throw new ArgumentOutOfRangeException(nameof(productId));
        if (quantity <= 0m || decimal.Round(quantity, 3) != quantity)
            throw new ArgumentOutOfRangeException(nameof(quantity), "The quantity must be greater than zero, with at most 3 decimal places.");
        if (unitCost < 0m) throw new ArgumentOutOfRangeException(nameof(unitCost));
        if (batchId is <= 0) throw new ArgumentOutOfRangeException(nameof(batchId));

        PurchaseItemId = purchaseItemId;
        ProductId = productId;
        ProductName = (productName ?? string.Empty).Trim();
        Quantity = quantity;
        UnitCost = unitCost;
        BatchId = batchId;
    }

    public int Id { get; private set; }
    public int PurchaseItemId { get; private set; }
    public int ProductId { get; private set; }
    public string ProductName { get; private set; } = string.Empty;
    /// <summary>In the product's base stock unit.</summary>
    public decimal Quantity { get; private set; }
    /// <summary>The price per base unit on the purchase order (the supplier credits this).</summary>
    public decimal UnitCost { get; private set; }
    /// <summary>The batch the goods leave from, for products stocked by batch.</summary>
    public int? BatchId { get; private set; }

    public decimal LineTotal => decimal.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Goods sent back to a supplier. It is created pending, and when it is approved the stock goes out and the supplier's account is
/// credited with its total, together. Approved and cancelled returns never change again.
/// </summary>
public sealed class PurchaseReturn
{
    private readonly List<PurchaseReturnItem> _items = new();

    private PurchaseReturn() { } // EF Core

    public PurchaseReturn(int purchaseId, int supplierId, int branchId, string returnNumber, string reason, int createdByUserId, DateTime createdAtUtc)
    {
        if (purchaseId <= 0) throw new ArgumentOutOfRangeException(nameof(purchaseId));
        if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));
        if (branchId <= 0) throw new ArgumentOutOfRangeException(nameof(branchId));
        if (createdByUserId <= 0) throw new ArgumentOutOfRangeException(nameof(createdByUserId));
        if (string.IsNullOrWhiteSpace(returnNumber)) throw new ArgumentException("A return number is required.", nameof(returnNumber));

        string why = (reason ?? string.Empty).Trim();
        if (why.Length == 0) throw new ArgumentException("The reason is required.", nameof(reason));
        if (why.Length > 500) throw new ArgumentException("The reason is too long.", nameof(reason));

        PurchaseId = purchaseId;
        SupplierId = supplierId;
        BranchId = branchId;
        ReturnNumber = returnNumber.Trim();
        Reason = why;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
    }

    public int Id { get; private set; }
    public string ReturnNumber { get; private set; } = string.Empty;
    public int PurchaseId { get; private set; }
    public int SupplierId { get; private set; }
    /// <summary>The branch whose stock the goods leave; the return can only be approved in this branch.</summary>
    public int BranchId { get; private set; }
    public PurchaseReturnStatus Status { get; private set; } = PurchaseReturnStatus.PendingApproval;
    public string Reason { get; private set; } = string.Empty;
    public int CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public int? ApprovedByUserId { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public int? CancelledByUserId { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<PurchaseReturnItem> Items => _items.AsReadOnly();
    public decimal TotalAmount => decimal.Round(_items.Sum(i => i.LineTotal), 2, MidpointRounding.AwayFromZero);

    public void AddItem(PurchaseReturnItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Status != PurchaseReturnStatus.PendingApproval)
            throw new InvalidOperationException("Only a pending return can be changed.");
        if (_items.Any(i => i.PurchaseItemId == item.PurchaseItemId))
            throw new InvalidOperationException("The same order line cannot be returned twice in one return.");

        _items.Add(item);
    }

    public void Approve(int userId, DateTime utcNow)
    {
        if (userId <= 0) throw new ArgumentOutOfRangeException(nameof(userId));
        if (Status != PurchaseReturnStatus.PendingApproval)
            throw new InvalidOperationException("Only a pending return can be approved.");
        if (_items.Count == 0)
            throw new InvalidOperationException("A return with no lines cannot be approved.");

        Status = PurchaseReturnStatus.Approved;
        ApprovedByUserId = userId;
        ApprovedAtUtc = utcNow;
    }

    public void Cancel(int userId, DateTime utcNow)
    {
        if (userId <= 0) throw new ArgumentOutOfRangeException(nameof(userId));
        if (Status != PurchaseReturnStatus.PendingApproval)
            throw new InvalidOperationException("Only a pending return can be cancelled.");

        Status = PurchaseReturnStatus.Cancelled;
        CancelledByUserId = userId;
        CancelledAtUtc = utcNow;
    }
}
