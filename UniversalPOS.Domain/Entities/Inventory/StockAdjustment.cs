namespace UniversalPOS.Domain.Entities;

public enum StockAdjustmentStatus { Draft = 0, Approved = 1, Cancelled = 2 }

public class StockAdjustment
{
    private readonly List<StockAdjustmentItem> _items = new();
    public int Id { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public StockAdjustmentStatus Status { get; private set; } = StockAdjustmentStatus.Draft;
    public int CreatedByUserId { get; private set; }
    public int? ApprovedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;
    public DateTime? ApprovedAtUtc { get; private set; }
    public IReadOnlyCollection<StockAdjustmentItem> Items => _items.AsReadOnly();

    // ---- stock count (physical inventory) columns. Older adjustments have none of these (all null).
    /// <summary>Generated number of a stock count (for example CNT-2026-000001). Null for old adjustments.</summary>
    public string? CountNumber { get; private set; }
    public int? BranchId { get; private set; }
    /// <summary>When the count started: the moment the system balances were frozen into the items.</summary>
    public DateTime? StartedAtUtc { get; private set; }
    /// <summary>Concurrency token: two people approving the same count cannot both succeed.</summary>
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();
    private StockAdjustment() { }
    public StockAdjustment(string reason, int createdByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reason is required.", nameof(reason));
        if (createdByUserId <= 0) throw new ArgumentOutOfRangeException(nameof(createdByUserId));
        Reason = reason.Trim(); CreatedByUserId = createdByUserId;
    }

    /// <summary>Starts a stock count: a draft whose items will hold the frozen system balances.</summary>
    public static StockAdjustment StartCount(string countNumber, int branchId, int startedByUserId, DateTime startedAtUtc, string? notes)
    {
        if (string.IsNullOrWhiteSpace(countNumber)) throw new ArgumentException("Count number is required.", nameof(countNumber));
        if (branchId <= 0) throw new ArgumentOutOfRangeException(nameof(branchId));
        var count = new StockAdjustment(string.IsNullOrWhiteSpace(notes) ? $"Stock count {countNumber.Trim()}" : notes.Trim(), startedByUserId);
        count.CountNumber = countNumber.Trim();
        count.BranchId = branchId;
        count.StartedAtUtc = startedAtUtc;
        count.CreatedAtUtc = startedAtUtc;
        return count;
    }

    /// <summary>Approves a count. Unlike <see cref="Approve"/>, it records the approval time it is given.</summary>
    public void ApproveCount(int approverUserId, DateTime approvedAtUtc)
    {
        if (Status != StockAdjustmentStatus.Draft) throw new InvalidOperationException("Only an open count can be approved.");
        if (approverUserId <= 0) throw new ArgumentOutOfRangeException(nameof(approverUserId));
        if (!_items.Any(x => x.IsCounted)) throw new InvalidOperationException("Count at least one product before approving.");
        ApprovedByUserId = approverUserId; ApprovedAtUtc = approvedAtUtc; Status = StockAdjustmentStatus.Approved;
    }

    public void AddItem(StockAdjustmentItem item)
    {
        if (Status != StockAdjustmentStatus.Draft) throw new InvalidOperationException("Only draft adjustments can be edited.");
        ArgumentNullException.ThrowIfNull(item);
        if (_items.Any(x => x.ProductId == item.ProductId)) throw new InvalidOperationException("A product can appear only once in an adjustment.");
        _items.Add(item);
    }
    public void Approve(int approverUserId)
    {
        if (Status != StockAdjustmentStatus.Draft) throw new InvalidOperationException("Only draft adjustments can be approved.");
        if (approverUserId <= 0) throw new ArgumentOutOfRangeException(nameof(approverUserId));
        if (_items.Count == 0) throw new InvalidOperationException("An adjustment must contain at least one item.");
        ApprovedByUserId = approverUserId; ApprovedAtUtc = DateTime.UtcNow; Status = StockAdjustmentStatus.Approved;
    }
    public void Cancel()
    {
        if (Status != StockAdjustmentStatus.Draft) throw new InvalidOperationException("Only draft adjustments can be cancelled.");
        Status = StockAdjustmentStatus.Cancelled;
    }
}
