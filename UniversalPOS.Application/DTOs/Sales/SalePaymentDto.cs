using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.DTOs.Sales;

public class SalePaymentDto
{
    public PaymentMethod Method { get; init; }
    public decimal Amount { get; init; }
    public string? WalletProvider { get; init; }
}
