namespace UniversalPOS.Domain.Entities;

/// <summary>
/// Draft / Received / Cancelled are the original values and keep their numbers (they are stored as integers).
/// A purchase ORDER goes PendingApproval -> Approved -> Received, or PendingApproval -> Rejected / Cancelled.
/// Approval never touches stock; only the later Received step does.
/// </summary>
public enum PurchaseStatus
{
    Draft = 0,
    Received = 1,
    Cancelled = 2,
    PendingApproval = 3,
    Approved = 4,
    Rejected = 5
}

public class Purchase
{
    private readonly List<PurchaseItem> _items = new();

    public int Id { get; private set; }
    public int SupplierId { get; private set; }

    /// <summary>For purchase orders this is the creation time (UTC).</summary>
    public DateTime PurchaseDateUtc { get; private set; } = DateTime.UtcNow;
    public string? SupplierInvoiceNumber { get; private set; }
    public PurchaseStatus Status { get; private set; } = PurchaseStatus.Draft;

    // ---- purchase order workflow (null on purchases created before the workflow existed)
    public string? OrderNumber { get; private set; }
    public int? BranchId { get; private set; }
    public int? CreatedByUserId { get; private set; }
    public DateTime? CreatedAtUtc { get; private set; }
    public string? Notes { get; private set; }

    public int? ApprovedByUserId { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public int? RejectedByUserId { get; private set; }
    public DateTime? RejectedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }
    public int? ReceivedByUserId { get; private set; }
    public DateTime? ReceivedAtUtc { get; private set; }
    public int? LastModifiedByUserId { get; private set; }
    public DateTime? LastModifiedAtUtc { get; private set; }

    /// <summary>Optimistic concurrency: two people approving / editing the same order cannot silently overwrite each other.</summary>
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<PurchaseItem> Items => _items.AsReadOnly();
    public decimal TotalAmount => decimal.Round(_items.Sum(x => x.LineTotal), 2, MidpointRounding.AwayFromZero);

    private Purchase() { }

    /// <summary>Original constructor, kept for existing callers (creates a Draft).</summary>
    public Purchase(int supplierId, string? invoiceNumber = null)
    {
        if (supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(supplierId));
        SupplierId = supplierId;
        SupplierInvoiceNumber = invoiceNumber?.Trim();
    }

    /// <summary>Creates a purchase order waiting for approval. Nothing is received and no stock changes.</summary>
    public static Purchase CreateOrder(int supplierId, int branchId, int createdByUserId, string orderNumber,
        DateTime createdAtUtc, string? notes = null)
    {
        if (branchId <= 0) throw new ArgumentOutOfRangeException(nameof(branchId));
        if (createdByUserId <= 0) throw new ArgumentOutOfRangeException(nameof(createdByUserId));
        if (string.IsNullOrWhiteSpace(orderNumber)) throw new ArgumentException("Order number is required.", nameof(orderNumber));

        var purchase = new Purchase(supplierId)
        {
            OrderNumber = orderNumber.Trim(),
            BranchId = branchId,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = createdAtUtc,
            PurchaseDateUtc = createdAtUtc,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            Status = PurchaseStatus.PendingApproval
        };
        return purchase;
    }

    public void AddItem(PurchaseItem item)
    {
        if (Status is not (PurchaseStatus.Draft or PurchaseStatus.PendingApproval))
            throw new InvalidOperationException("Only draft or pending purchases can be edited.");
        ArgumentNullException.ThrowIfNull(item);
        if (_items.Any(x => x.ProductId == item.ProductId && string.Equals(x.UnitCode, item.UnitCode, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The product is already on the order with the same unit.");
        _items.Add(item);
    }

    /// <summary>Quantity (and, through it, the line total) may change before approval. The unit price never changes.</summary>
    public void ChangeItemQuantity(PurchaseItem item, decimal quantity, int userId, DateTime utcNow)
    {
        RequirePending();
        if (!_items.Contains(item)) throw new InvalidOperationException("The item does not belong to this order.");
        item.ChangeQuantity(quantity);
        Touch(userId, utcNow);
    }

    public void RemoveItem(PurchaseItem item, int userId, DateTime utcNow)
    {
        RequirePending();
        if (!_items.Remove(item)) throw new InvalidOperationException("The item does not belong to this order.");
        Touch(userId, utcNow);
    }

    public void Approve(int userId, DateTime utcNow)
    {
        RequirePending();
        if (_items.Count == 0) throw new InvalidOperationException("An order without items cannot be approved.");
        Status = PurchaseStatus.Approved;
        ApprovedByUserId = userId;
        ApprovedAtUtc = utcNow;
    }

    public void Reject(int userId, string? reason, DateTime utcNow)
    {
        RequirePending();
        Status = PurchaseStatus.Rejected;
        RejectedByUserId = userId;
        RejectedAtUtc = utcNow;
        RejectionReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }

    /// <summary>Goods arrived for an approved order. The caller records the stock movements in the same transaction.</summary>
    public void MarkReceived(int userId, DateTime utcNow)
    {
        if (Status != PurchaseStatus.Approved)
            throw new InvalidOperationException("Only approved orders can be received.");
        Status = PurchaseStatus.Received;
        ReceivedByUserId = userId;
        ReceivedAtUtc = utcNow;
    }

    /// <summary>Original behaviour for drafts created by the old screen.</summary>
    public void MarkReceived()
    {
        if (Status != PurchaseStatus.Draft) throw new InvalidOperationException("Only draft purchases can be received.");
        if (_items.Count == 0) throw new InvalidOperationException("Purchase must contain items.");
        Status = PurchaseStatus.Received;
    }

    public void Cancel()
    {
        if (Status is not (PurchaseStatus.Draft or PurchaseStatus.PendingApproval))
            throw new InvalidOperationException("Only draft or pending purchases can be cancelled.");
        Status = PurchaseStatus.Cancelled;
    }

    private void RequirePending()
    {
        if (Status != PurchaseStatus.PendingApproval)
            throw new InvalidOperationException("Only orders waiting for approval can be changed.");
    }

    private void Touch(int userId, DateTime utcNow)
    {
        LastModifiedByUserId = userId;
        LastModifiedAtUtc = utcNow;
    }
}
