using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Batches;

/// <summary>One batch coming into stock: which product, the batch's own number and dates, how much, and what it cost.</summary>
public sealed record ReceiveBatchCommand(
    int ProductId,
    string BatchNumber,
    DateTime ExpiryDate,
    DateTime? ProductionDate,
    decimal Quantity,
    decimal UnitCost,
    StockMovementType MovementType = StockMovementType.AdjustmentIncrease,
    string ReferenceType = "BatchReceipt",
    string? ReferenceId = null,
    string? Reason = null);

/// <summary>
/// Receives stock of a batch-stocked product into the current branch: the batch (new, or an existing one of the same number), the
/// batch's quantity, the product's stock balance and the movement are changed together. Receiving the same batch number again
/// adds to the batch and averages its cost over what is in stock.
/// </summary>
public sealed class BatchReceiptService
{
    private readonly IBatchRepository _batches;
    private readonly IStockRepository _stock;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;

    public BatchReceiptService(IBatchRepository batches, IStockRepository stock, IAuditLogRepository audit, IUnitOfWork unitOfWork,
        CurrentUserSession session, PermissionChecker permissions, TimeProvider? time = null)
    {
        _batches = batches; _stock = stock; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions; _time = time ?? TimeProvider.System;
    }

    public bool CanReceive => _permissions.HasPermission(PermissionCodes.Inventory.ReceiveStock);

    /// <summary>Receives one batch with its own transaction and audit entry; returns the batch's id.</summary>
    public async Task<int> ReceiveAsync(ReceiveBatchCommand command)
    {
        _permissions.DemandPermission(PermissionCodes.Inventory.ReceiveStock);
        if (!_session.IsAuthenticated || _session.UserId is null)
            throw new UnauthorizedAccessException("Sign in first.");
        int userId = _session.UserId.Value;

        int batchId = 0;
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            batchId = await ReceiveCoreAsync(command, userId);
            await _audit.AddAsync(new AuditLog(userId, "Batch.Receive", nameof(ProductBatch), batchId.ToString(),
                $"product={command.ProductId}; batch={command.BatchNumber.Trim()}; quantity={command.Quantity}; expiry={command.ExpiryDate:yyyy-MM-dd}", null));
        });
        return batchId;
    }

    /// <summary>
    /// The receiving itself, for callers that already hold a transaction and have checked permission (a purchase order being received).
    /// </summary>
    public async Task<int> ReceiveCoreAsync(ReceiveBatchCommand c, int userId)
    {
        string number = (c.BatchNumber ?? string.Empty).Trim();
        if (number.Length == 0)
            throw new InvalidOperationException("رقم التشغيلة مطلوب.");
        if (string.Equals(number, ProductBatch.OpeningBatchNumber, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("رقم التشغيلة OPENING محجوز للرصيد الافتتاحي.");
        if (c.Quantity <= 0m || decimal.Round(c.Quantity, 3) != c.Quantity)
            throw new InvalidOperationException("الكمية لازم تكون أكبر من صفر وحتى 3 منازل عشرية.");
        if (c.UnitCost < 0m)
            throw new InvalidOperationException("التكلفة لا يمكن أن تكون سالبة.");
        if (c.ProductionDate is not null && c.ProductionDate.Value.Date > c.ExpiryDate.Date)
            throw new InvalidOperationException("تاريخ الإنتاج لا يمكن أن يكون بعد تاريخ الانتهاء.");
        if (c.ExpiryDate.Date < _time.GetLocalNow().Date)
            throw new InvalidOperationException("تاريخ الانتهاء فات. ما ينفعش تستلم تشغيلة منتهية.");

        var product = await _batches.GetProductAsync(c.ProductId)
            ?? throw new InvalidOperationException("Product not found.");
        if (!product.TracksBatches)
            throw new InvalidOperationException("المنتج ده مش بنظام التشغيلات. فعّل التتبع له الأول.");

        var batch = await _batches.FindBatchAsync(product.Id, number);
        if (batch is null)
        {
            batch = new ProductBatch(product.Id, number, c.ExpiryDate, c.ProductionDate, c.UnitCost);
            await _batches.AddBatchAsync(batch);
            await _batches.SaveChangesAsync();   // the stock rows and the movement need the batch's id
        }
        else
        {
            if (batch.ExpiryDate != c.ExpiryDate.Date)
                throw new InvalidOperationException("التشغيلة دي موجودة بتاريخ انتهاء مختلف.");

            // the batch's cost is the average over what is in stock (all branches) and what comes in now
            decimal inStock = await _batches.GetBatchQuantityAllBranchesAsync(batch.Id);
            if (inStock > 0m)
                batch.ChangeCost(decimal.Round((inStock * batch.UnitCost + c.Quantity * c.UnitCost) / (inStock + c.Quantity), 4));
            else
                batch.ChangeCost(c.UnitCost);
        }

        var balance = await _stock.GetBalanceAsync(product.Id);
        if (balance is null)
        {
            balance = new StockBalance(product.Id, 0m);
            await _stock.AddBalanceAsync(balance);
        }
        balance.Increase(c.Quantity);

        var batchStock = await _batches.GetStockAsync(batch.Id);
        if (batchStock is null)
        {
            batchStock = new BatchStock(batch.Id, 0m);
            await _batches.AddStockAsync(batchStock);
        }
        batchStock.Increase(c.Quantity);

        var movement = new StockMovement(product.Id, c.MovementType, c.Quantity, c.ReferenceType, c.ReferenceId ?? batch.Id.ToString(),
            c.Reason ?? $"Batch {number} received", userId);
        movement.LinkBatch(batch.Id);
        await _stock.AddMovementAsync(movement);

        await _stock.SaveChangesAsync();
        return batch.Id;
    }
}
