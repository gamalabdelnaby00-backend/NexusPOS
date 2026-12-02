using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Domain.Entities;

/// <summary>
/// What a shift should hold for one payment method and what the cashier really handed in. Every method is settled on its
/// own: cash is never compared with electronic payments.
/// </summary>
public class CashShiftSettlement
{
    public int Id { get; private set; }
    public int CashShiftId { get; private set; }
    public PaymentMethod Method { get; private set; }
    public decimal ExpectedAmount { get; private set; }
    public decimal ActualAmount { get; private set; }
    /// <summary>Actual - expected: negative is a shortage, positive a surplus.</summary>
    public decimal Difference { get; private set; }

    private CashShiftSettlement() { }

    public CashShiftSettlement(PaymentMethod method, decimal expectedAmount, decimal actualAmount)
    {
        if (!Enum.IsDefined(method)) throw new ArgumentException("Invalid payment method.", nameof(method));
        if (decimal.Round(expectedAmount, 2) != expectedAmount || decimal.Round(actualAmount, 2) != actualAmount)
            throw new ArgumentOutOfRangeException(nameof(actualAmount), "Amounts can have at most two decimal places.");
        // Cash in the drawer cannot be negative; an electronic method can net out negative when refunds exceed its sales.
        if (method == PaymentMethod.Cash && (expectedAmount < 0m || actualAmount < 0m))
            throw new ArgumentOutOfRangeException(nameof(actualAmount), "Cash amounts cannot be negative.");

        Method = method;
        ExpectedAmount = expectedAmount;
        ActualAmount = actualAmount;
        Difference = actualAmount - expectedAmount;
    }
}
