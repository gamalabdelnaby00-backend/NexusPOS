using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Sales;

public class AddProductToSaleService
{
    private readonly ISaleRepository _saleRepository;
    private readonly IProductRepository _productRepository;
    private readonly PermissionChecker? _permissions;
    private readonly IStockRepository? _stockRepository;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly CurrentUserSession? _session;
    private readonly ICashShiftRepository? _shiftRepository;
    private readonly BatchInventoryService? _batches;

    public AddProductToSaleService(
        ISaleRepository saleRepository,
        IProductRepository productRepository,
        PermissionChecker? permissions = null,
        IStockRepository? stockRepository = null,
        IUnitOfWork? unitOfWork = null,
        CurrentUserSession? session = null,
        ICashShiftRepository? shiftRepository = null,
        BatchInventoryService? batches = null)
    {
        _saleRepository = saleRepository;
        _productRepository = productRepository;
        _permissions = permissions;
        _stockRepository = stockRepository;
        _unitOfWork = unitOfWork;
        _session = session;
        _shiftRepository = shiftRepository;
        _batches = batches;
    }

    public async Task ExecuteAsync(
        int saleId,
        string barcode,
        decimal quantity)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.AddItems);

        if (saleId <= 0)
            throw new ArgumentOutOfRangeException(nameof(saleId));

        if (string.IsNullOrWhiteSpace(barcode))
            throw new ArgumentException(
                "Barcode is required.",
                nameof(barcode));

        if (quantity <= 0m)
            throw new ArgumentOutOfRangeException(
                nameof(quantity),
                "Quantity must be greater than zero.");

        if (decimal.Round(quantity, 3) != quantity)
            throw new ArgumentOutOfRangeException(
                nameof(quantity),
                "Quantity cannot have more than 3 decimal places.");

        // One transaction: the sale is read, checked and saved as one step, so a payment or a completion that arrives at the
        // same moment can never find the invoice half changed.
        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await _saleRepository.GetByIdAsync(saleId);

            if (sale is null)
                throw new InvalidOperationException("Sale not found.");

            SaleGuard.EnsureOwner(sale, _session);

            if (sale.Status != SaleReturnStatus.Draft)
                throw new InvalidOperationException("Cannot modify a sale that is not in Draft status.");

            await SaleGuard.EnsureShiftOpenAsync(sale, _shiftRepository);

            var product =
                await _productRepository.GetByBarcodeAsync(barcode.Trim());

            if (product is null)
                throw new InvalidOperationException("Product not found.");

            if (!product.IsActive)
                throw new InvalidOperationException("Cannot sell an inactive product.");

            // What is already on the invoice for this product counts too: it is the total that has to be in stock.
            decimal alreadyOnInvoice = sale.Items.Where(i => i.ProductId == product.Id).Sum(i => i.Quantity);
            await SaleGuard.EnsureStockAsync(_stockRepository, product.Id, alreadyOnInvoice + quantity, _batches);

            sale.AddProduct(product, quantity);

            await _saleRepository.UpdateAsync(sale);
        });
    }
}
