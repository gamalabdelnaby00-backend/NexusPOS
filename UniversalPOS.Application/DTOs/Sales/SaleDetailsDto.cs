using System;
using System.Collections.Generic;
using System.Text;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.DTOs.Sales;

public class SaleDetailsDto
{
    public int Id { get; init; }
    public DateTime SaleDate { get; init; }
    public SaleReturnStatus Status { get; init; }
    public PaymentStatus PaymentStatus { get; init; }

    public decimal Subtotal { get; init; }
    public decimal DiscountAmount { get; init; }
    public string? TaxName { get; init; }
    public decimal? TaxRate { get; init; }
    public bool TaxIncluded { get; init; } = true;
    public decimal TaxAmount { get; init; }
    public decimal TotalAmount { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal RemainingAmount => decimal.Round(TotalAmount - PaidAmount, 2);
    public List<SaleItemDto> Items { get; init; } = new();
    public List<SalePaymentDto> Payments { get; init; } = new();
    /// <summary>Who made the sale (the user's display name).</summary>
    public string? CashierName { get; init; }
    /// <summary>The branch the sale was made in, only when the store has more than one branch; otherwise null.</summary>
    public string? BranchName { get; init; }
}

