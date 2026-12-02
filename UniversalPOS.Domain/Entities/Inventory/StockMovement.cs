using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Domain.Entities;

public class StockMovement
{
    public int Id { get; private set; }
    /// <summary>The branch whose stock moved. Set once, when the movement is saved.</summary>
    public int BranchId { get; private set; }
    public int ProductId { get; private set; }
    /// <summary>The batch the quantity came from or went into, for products that are stocked by batch.</summary>
    public int? BatchId { get; private set; }
    public StockMovementType Type { get; private set; }
    public decimal QuantityChange { get; private set; }
    public string ReferenceType { get; private set; } = string.Empty;
    public string ReferenceId { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;
    public int CreatedByUserId { get; private set; }

    private StockMovement() { }

    public void LinkBatch(int batchId)
    {
        if (batchId <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchId));

        BatchId = batchId;
    }

    /// <summary>Gives the movement its branch. A movement belongs to one branch for its whole life.</summary>
    public void AssignBranch(int branchId)
    {
        if (branchId <= 0)
            throw new ArgumentOutOfRangeException(nameof(branchId));

        if (BranchId != 0 && BranchId != branchId)
            throw new InvalidOperationException("A stock movement belongs to one branch and cannot move to another.");

        BranchId = branchId;
    }

    public StockMovement(int productId,StockMovementType type,decimal quantityChange,string referenceType,string referenceId,string reason,int createdByUserId)
    {
        if (productId <= 0 || createdByUserId <= 0)
            throw new ArgumentOutOfRangeException("IDs must be positive.");

        if (quantityChange == 0)
            throw new ArgumentOutOfRangeException(nameof(quantityChange));

        if (string.IsNullOrWhiteSpace(referenceType) || string.IsNullOrWhiteSpace(referenceId) || string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Reference and reason are required.");
        }

        ProductId = productId;
        Type = type;
        QuantityChange = quantityChange;
        ReferenceType = referenceType.Trim();
        ReferenceId = referenceId.Trim();
        Reason = reason.Trim();
        CreatedByUserId = createdByUserId;
    }
}
