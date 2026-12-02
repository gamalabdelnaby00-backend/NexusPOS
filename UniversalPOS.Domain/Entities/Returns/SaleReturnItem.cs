
using System;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Domain.Entities;

public class SaleReturnItem
{
    public int Id { get; private set; }
    public int SaleItemId { get; private set; }
    public int ProductId { get; private set; }

    public decimal Quantity { get; private set; }
    public decimal UnitRefund { get; private set; }
    public bool IsRestockable { get; private set; }
    /// <summary>Resellable, damaged or expired. Older rows are Resellable (see IsRestockable for their real answer).</summary>
    public ReturnItemCondition Condition { get; private set; } = ReturnItemCondition.Resellable;

    public decimal LineTotal => Quantity * UnitRefund;

    private SaleReturnItem()
    {
    }

    public SaleReturnItem(
        int saleItemId,
        int productId,
        decimal quantity,
        decimal unitRefund,
        bool isRestockable)
    {
        if (saleItemId <= 0)
            throw new ArgumentOutOfRangeException(nameof(saleItemId));

        if (productId <= 0)
            throw new ArgumentOutOfRangeException(nameof(productId));

        if (quantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(quantity));

        if (decimal.Round(quantity, 3) != quantity)
            throw new ArgumentOutOfRangeException(
                nameof(quantity),
                "Quantity cannot have more than 3 decimal places.");

        if (unitRefund < 0)
            throw new ArgumentOutOfRangeException(nameof(unitRefund));

        if (decimal.Round(unitRefund, 2) != unitRefund)
            throw new ArgumentOutOfRangeException(
                nameof(unitRefund),
                "Refund price cannot have more than 2 decimal places.");

        SaleItemId = saleItemId;
        ProductId = productId;
        Quantity = quantity;
        UnitRefund = unitRefund;
        IsRestockable = isRestockable;
    }

    /// <summary>A returned product with its condition: only a resellable one is put back in the stock.</summary>
    public SaleReturnItem(int saleItemId, int productId, decimal quantity, decimal unitRefund, ReturnItemCondition condition)
        : this(saleItemId, productId, quantity, unitRefund, condition == ReturnItemCondition.Resellable)
    {
        if (!Enum.IsDefined(condition)) throw new ArgumentException("Invalid condition.", nameof(condition));
        Condition = condition;
    }
}
