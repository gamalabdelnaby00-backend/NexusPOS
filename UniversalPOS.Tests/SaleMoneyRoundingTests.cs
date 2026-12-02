using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>
/// Regression tests for "Sale must be fully paid before completion": money must be held with the two decimals a
/// Payment row can store, otherwise paying exactly the remaining amount could never settle the sale.
/// </summary>
public class SaleMoneyRoundingTests
{
    [Fact]
    public void Item_total_and_sale_total_have_at_most_two_decimals()
    {
        var sale = new Sale();
        sale.AddItem(new SaleItem(1, 10.05m, 0.333m));   // 3.34665 before rounding

        Assert.Equal(3.35m, sale.Subtotal);
        Assert.Equal(3.35m, sale.TotalAmount);
        Assert.Equal(decimal.Round(sale.TotalAmount, 2), sale.TotalAmount);
    }

    [Fact]
    public void Paying_the_remaining_amount_fully_pays_a_fractional_sale()
    {
        var sale = new Sale();
        sale.AddItem(new SaleItem(1, 10.05m, 0.333m));
        sale.AddItem(new SaleItem(2, 7.77m, 1.5m));

        decimal remaining = decimal.Round(sale.TotalAmount - sale.PaidAmount, 2);
        sale.AddPayment(new Payment(remaining, PaymentMethod.Cash));

        Assert.True(sale.PaidAmount >= sale.TotalAmount);
    }
}
