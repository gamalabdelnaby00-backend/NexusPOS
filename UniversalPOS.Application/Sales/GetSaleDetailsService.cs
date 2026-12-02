using System;
using System.Collections.Generic;
using System.Text;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.DTOs.Sales;
using UniversalPOS.Application.Security;
using System.Linq;

namespace UniversalPOS.Application.Sales;

public class GetSaleDetailsService
{
    private readonly ISaleRepository _saleRepository;
    private readonly IProductRepository _productRepository;
    private readonly IReceiptContextRepository? _receiptContext;
    private readonly CurrentUserSession? _session;
    private readonly PermissionChecker? _permissions;
    public GetSaleDetailsService(ISaleRepository saleRepository,IProductRepository productRepository,
        IReceiptContextRepository? receiptContext = null, CurrentUserSession? session = null, PermissionChecker? permissions = null)
    {
        _saleRepository = saleRepository;
        _productRepository = productRepository;
        _receiptContext = receiptContext;
        _session = session;
        _permissions = permissions;
    }
    public async Task<SaleDetailsDto> ExecuteAsync(int saleId)
    {
        var sale = await _saleRepository.GetByIdAsync(saleId);
        if (sale is null)
            throw new InvalidOperationException("Sale not found.");

        // A user sees their own invoices; someone else's invoice needs the permission to view invoice details.
        if (_session is not null)
        {
            if (!_session.IsAuthenticated || _session.UserId is null)
                throw ServiceErrors.Create(ServiceErrors.PermissionDenied, "A signed-in user is required.");

            if (sale.UserId != _session.UserId && _permissions?.HasPermission(PermissionCodes.Sales.ViewDetails) != true)
                throw ServiceErrors.Create(ServiceErrors.PermissionDenied, "This invoice belongs to another user.");
        }

        var productIds = sale.Items.Select(item => item.ProductId).Distinct().ToList();

        var products = await _productRepository.GetByIdsAsync(productIds);

        var productsById = products.ToDictionary(product => product.Id);

        var items = sale.Items.Select(item =>
        {
            productsById.TryGetValue(item.ProductId, out var product);

            return new SaleItemDto
            {
                ProductId = item.ProductId,
                ProductName = product?.Name ?? "Unknown Product",
                UnitPrice = item.UnitPrice,
                Quantity = item.Quantity,
                TotalPrice = item.TotalPrice
            };
        }).ToList();

        // Who sold it and where: printed on the invoice. The branch only matters when the store has more than one.
        var context = _receiptContext is null ? null : await _receiptContext.GetAsync(saleId);

        return new SaleDetailsDto
        {
            Id = sale.Id,
            SaleDate = sale.SaleDate,
            Status = sale.Status,
            PaymentStatus = sale.PaymentStatus,
            Subtotal = sale.Subtotal,
            DiscountAmount = sale.DiscountAmount,
            TaxName = sale.TaxName,
            TaxRate = sale.TaxRate,
            TaxIncluded = sale.TaxIncluded,
            TaxAmount = sale.TaxAmount,
            TotalAmount = sale.TotalAmount,
            PaidAmount = sale.PaidAmount,
            Items = items,
            Payments = sale.Payments.Select(p => new SalePaymentDto { Method = p.Method, Amount = p.Amount, WalletProvider = p.WalletProvider }).ToList(),
            CashierName = context?.CashierName,
            BranchName = context is { BranchCount: > 1 } ? context.BranchName : null
        };
    }

}

