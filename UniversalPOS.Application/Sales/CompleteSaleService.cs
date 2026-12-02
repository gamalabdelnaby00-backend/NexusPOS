
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Enums;

using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.Sales;

public class CompleteSaleService
{
    private readonly ISaleRepository _saleRepository;
    private readonly IStockRepository _stockRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICashShiftRepository? _shiftRepository;
    private readonly PermissionChecker? _permissions;
    private readonly CurrentUserSession? _session;
    private readonly BatchInventoryService? _batches;

    public CompleteSaleService(
        ISaleRepository saleRepository,
        IStockRepository stockRepository,
        IUnitOfWork unitOfWork,
        ICashShiftRepository? shiftRepository = null,
        PermissionChecker? permissions = null,
        CurrentUserSession? session = null,
        BatchInventoryService? batches = null)
    {
        _permissions = permissions;
        _session = session;
        _batches = batches;
        _saleRepository = saleRepository;
        _stockRepository = stockRepository;
        _unitOfWork = unitOfWork;
        _shiftRepository = shiftRepository;
    }

    public async Task ExecuteAsync(int saleId)
    {
        if (saleId <= 0)
            throw new ArgumentOutOfRangeException(nameof(saleId));

        _permissions?.DemandPermission(PermissionCodes.Sales.Complete);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            // 1. Load sale.
            var sale = await _saleRepository.GetByIdAsync(saleId);

            if (sale is null)
                throw new InvalidOperationException("Sale not found.");

            // 2. Validate the sale before changing anything.
            if (sale.Status != SaleReturnStatus.Draft)
                throw new InvalidOperationException(
                    "Only draft sales can be completed.");

            // The sale must be the signed-in user's own, made in the shift that is active now.
            SaleGuard.EnsureOwner(sale, _session);

            if (sale.UserId is null or <= 0)
                throw new InvalidOperationException(
                    "Sale must be assigned to a valid user before completion.");

            if (!sale.Items.Any())
                throw new InvalidOperationException(
                    "Cannot complete a sale without items.");

            if (sale.PaidAmount < sale.TotalAmount)
                throw new InvalidOperationException(
                    "Sale must be fully paid before completion.");

            // 3. Aggregate quantities for duplicate product items.
            var requiredQuantities = sale.Items
                .GroupBy(item => item.ProductId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Sum(item => item.Quantity));

            // 4. Load and validate ALL stock balances first.
            var balances = new Dictionary<int, StockBalance>();

            foreach (var requirement in requiredQuantities)
            {
                var productId = requirement.Key;
                var requiredQuantity = requirement.Value;

                var balance = await _stockRepository
                    .GetBalanceAsync(productId);

                // A product that this branch has never received has no balance row here: nothing is in stock.
                if (balance is null)
                    throw ServiceErrors.Create(ServiceErrors.InsufficientStock,
                        $"Insufficient stock for product {productId}. " +
                        $"Available: 0, " +
                        $"Required: {requiredQuantity}.");

                if (balance.Quantity < requiredQuantity)
                    throw ServiceErrors.Create(ServiceErrors.InsufficientStock,
                        $"Insufficient stock for product {productId}. " +
                        $"Available: {balance.Quantity}, " +
                        $"Required: {requiredQuantity}.");

                balances.Add(productId, balance);
            }

            // 4a. Products stocked by batch only sell from batches that have not expired: refuse before anything changes.
            var trackedProducts = _batches is null
                ? new HashSet<int>()
                : (await _batches.TrackedAmongAsync(requiredQuantities.Keys.ToList())).ToHashSet();

            foreach (int trackedId in trackedProducts)
                await _batches!.EnsureSellableAsync(trackedId, requiredQuantities[trackedId]);

            // 4b. A sale made in a shift can only be completed while that shift is open and owned by the seller, whatever the
            //     payment method; the cash that was received is recorded against it.
            decimal cashReceived = sale.Payments
                .Where(p => p.Method == PaymentMethod.Cash)
                .Sum(p => p.Amount);

            CashShift? cashShift = null;
            // Sales made without a shift (Admin) do not touch any drawer.
            if (_shiftRepository is not null && sale.CashShiftId is not null)
            {
                cashShift = await _shiftRepository.GetByIdAsync(sale.CashShiftId.Value);

                if (cashShift is null || cashShift.Status != CashShiftStatus.Open)
                    throw ServiceErrors.Create(ServiceErrors.ShiftNotOpen,
                        "The cash shift is not open.");

                if (cashShift.UserId != sale.UserId)
                    throw ServiceErrors.Create(ServiceErrors.ShiftNotOwned,
                        "The cash shift belongs to a different user.");
            }

            // 5. Complete only after all validations succeed.
            sale.Complete();

            // 6. Deduct stock once per product and record movements.
            foreach (var requirement in requiredQuantities)
            {
                var productId = requirement.Key;
                var quantity = requirement.Value;
                var balance = balances[productId];

                balance.Decrease(quantity);

                await _stockRepository.UpdateBalanceAsync(balance);

                if (trackedProducts.Contains(productId))
                {
                    // Batch-stocked: each line takes the batch that expires first, and one movement is kept per batch it drew on.
                    foreach (var item in sale.Items.Where(i => i.ProductId == productId))
                    {
                        foreach (var part in await _batches!.AllocateForSaleAsync(item))
                        {
                            var batchMovement = new StockMovement(
                                productId,
                                StockMovementType.Sale,
                                -part.Quantity,
                                "Sale",
                                sale.Id.ToString(),
                                "Stock deducted for completed sale",
                                sale.UserId.Value);

                            if (part.BatchId is int batchId)
                                batchMovement.LinkBatch(batchId);

                            await _stockRepository.AddMovementAsync(batchMovement);
                        }
                    }

                    continue;
                }

                var movement = new StockMovement(
                    productId,
                    StockMovementType.Sale,
                    -quantity,
                    "Sale",
                    sale.Id.ToString(),
                    "Stock deducted for completed sale",
                    sale.UserId.Value);

                await _stockRepository.AddMovementAsync(movement);
            }

            // 6b. Record the cash that entered the drawer, in the same transaction as the sale.
            if (cashShift is not null && cashReceived > 0m)
            {
                await _shiftRepository!.AddCashMovementAsync(new CashMovement(
                    cashShift.Id,
                    CashMovementType.CashSale,
                    cashReceived,
                    increasesDrawer: true,
                    reason: $"Cash sale #{sale.Id}",
                    createdByUserId: sale.UserId.Value));
            }

            // 7. Persist the completed sale.
            await _saleRepository.UpdateAsync(sale);
        });
    }
}
