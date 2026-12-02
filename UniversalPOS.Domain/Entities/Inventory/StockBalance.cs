
namespace UniversalPOS.Domain.Entities;

public class StockBalance
{
    /// <summary>The branch this balance belongs to; every product has its own balance in each branch. Set once, when the balance is saved.</summary>
    public int BranchId { get; private set; }

    public int ProductId { get; private set; }

    public decimal Quantity { get; private set; }

    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    private StockBalance()
    {
    }

    public StockBalance(int productId, decimal openingQuantity = 0m)
    {
        if (productId <= 0)
            throw new ArgumentOutOfRangeException(nameof(productId));

        if (openingQuantity < 0m)
            throw new ArgumentOutOfRangeException(nameof(openingQuantity),"Opening quantity cannot be negative.");
        if (decimal.Round(openingQuantity, 3) != openingQuantity)
            throw new ArgumentOutOfRangeException(nameof(openingQuantity),"Quantity cannot have more than 3 decimal places.");

        ProductId = productId;
        Quantity = openingQuantity;
    }

    /// <summary>Gives the balance its branch. A balance belongs to one branch for its whole life.</summary>
    public void AssignBranch(int branchId)
    {
        if (branchId <= 0)
            throw new ArgumentOutOfRangeException(nameof(branchId));

        if (BranchId != 0 && BranchId != branchId)
            throw new InvalidOperationException("A stock balance belongs to one branch and cannot move to another.");

        BranchId = branchId;
    }

    public void Increase(decimal quantity)
    {
        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(quantity));

        if (decimal.Round(quantity, 3) != quantity)
            throw new ArgumentOutOfRangeException(nameof(quantity),"Quantity cannot have more than 3 decimal places.");
        Quantity += quantity;
    }

    public void Decrease(decimal quantity)
    {
        ValidateQuantity(quantity);

        if (quantity > Quantity)
        {
            throw new InvalidOperationException("Insufficient stock balance.");
        }

        Quantity -= quantity;
    }

    private static void ValidateQuantity(decimal quantity)
    {
        if (quantity <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity),"Quantity must be greater than zero.");
        }

        if (decimal.Round(quantity, 3) != quantity)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity),"Quantity cannot have more than 3 decimal places.");
        }
    }
}
