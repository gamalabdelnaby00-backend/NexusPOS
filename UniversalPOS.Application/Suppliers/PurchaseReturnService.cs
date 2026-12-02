using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Suppliers;

/// <summary>
/// Purchase returns: goods of a received order sent back to the supplier. A return is created pending (nothing moves yet), and when
/// it is approved the stock goes out of the branch, the batch (for batch-stocked products) is reduced, and the supplier's account is
/// credited with its total, all in one transaction. A line cannot be returned beyond what the order received, counting returns that
/// are still pending.
/// </summary>
public sealed class PurchaseReturnService
{
    private readonly IPurchaseReturnRepository _returns;
    private readonly IPurchaseOrderRepository _orders;
    private readonly IStockRepository _stock;
    private readonly IBatchRepository _batches;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly ICurrentBranch _branch;
    private readonly TimeProvider _time;

    public PurchaseReturnService(IPurchaseReturnRepository returns, IPurchaseOrderRepository orders, IStockRepository stock,
        IBatchRepository batches, IAuditLogRepository audit, IUnitOfWork unitOfWork, CurrentUserSession session,
        PermissionChecker permissions, ICurrentBranch branch, TimeProvider? time = null)
    {
        _returns = returns; _orders = orders; _stock = stock; _batches = batches; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions; _branch = branch; _time = time ?? TimeProvider.System;
    }

    public bool CanCreate => _permissions.HasPermission(PermissionCodes.Purchases.Return);
    public bool CanApprove => _permissions.HasPermission(PermissionCodes.Purchases.Approve);

    // ------------------------------------------------------------------ reading

    public Task<IReadOnlyList<PurchaseReturnRow>> ListAsync(int? supplierId = null, PurchaseReturnStatus? status = null)
    {
        _permissions.DemandPermission(PermissionCodes.Purchases.View);
        return _returns.ListAsync(supplierId, status);
    }

    public Task<IReadOnlyList<ReceivedPurchaseOption>> ListReceivedPurchasesAsync(int supplierId)
    {
        _permissions.DemandPermission(PermissionCodes.Purchases.Return);
        return _returns.ListReceivedPurchasesAsync(supplierId);
    }

    /// <summary>The lines of a received order with how much of each can still go back.</summary>
    public async Task<IReadOnlyList<ReturnableLine>> GetReturnableLinesAsync(int purchaseId)
    {
        _permissions.DemandPermission(PermissionCodes.Purchases.Return);
        var purchase = await LoadReceivedAsync(purchaseId);
        return await LinesAsync(purchase);
    }

    /// <summary>The batches of a product that hold stock in this branch, for choosing what to send back.</summary>
    public Task<IReadOnlyList<BatchRow>> ListBatchesAsync(int productId)
    {
        _permissions.DemandPermission(PermissionCodes.Purchases.Return);
        return _batches.ListBatchesAsync(productId);
    }

    private async Task<IReadOnlyList<ReturnableLine>> LinesAsync(Purchase purchase)
    {
        var returned = await _returns.GetReturnedQuantitiesAsync(purchase.Id);
        var tracked = await _batches.GetTrackedProductIdsAsync(purchase.Items.Select(i => i.ProductId).Distinct().ToList());

        return purchase.Items.Select(i =>
        {
            returned.TryGetValue(i.Id, out decimal already);
            return new ReturnableLine(i.Id, i.ProductId, i.ProductName ?? i.ProductCode ?? i.ProductId.ToString(), tracked.Contains(i.ProductId),
                i.BaseQuantity, already, Math.Max(0m, i.BaseQuantity - already), BaseCost(i));
        }).ToList();
    }

    /// <summary>The price of one base unit: the line's price per purchase unit divided by the units in it.</summary>
    private static decimal BaseCost(PurchaseItem item) => decimal.Round(item.UnitCost / item.ConversionFactor, 4);

    private async Task<Purchase> LoadReceivedAsync(int purchaseId)
    {
        var purchase = await _orders.GetByIdAsync(purchaseId) ?? throw new InvalidOperationException("Purchase order not found.");
        if (purchase.Status != PurchaseStatus.Received)
            throw new InvalidOperationException("مرتجع المشتريات بيكون على طلب مستلم بس.");
        return purchase;
    }

    // ------------------------------------------------------------------ creating

    public async Task<int> CreateAsync(CreatePurchaseReturnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _permissions.DemandPermission(PermissionCodes.Purchases.Return);
        int userId = RequireUser();
        int branchId = _branch.BranchId ?? throw new InvalidOperationException("تعذر تحديد الفرع الحالي.");

        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new InvalidOperationException("سبب المرتجع مطلوب.");
        if (request.Lines is null || request.Lines.Count == 0)
            throw new InvalidOperationException("اختار صنف واحد على الأقل للمرتجع.");

        int id = 0;
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadReceivedAsync(request.PurchaseId);
            var lines = (await LinesAsync(purchase)).ToDictionary(l => l.PurchaseItemId);
            var items = purchase.Items.ToDictionary(i => i.Id);

            int sequence = await _orders.NextSequenceAsync("PurchaseReturn");
            var now = _time.GetUtcNow().UtcDateTime;
            var purchaseReturn = new PurchaseReturn(purchase.Id, purchase.SupplierId, branchId,
                $"PR-{now.Year}-{sequence:D6}", request.Reason, userId, now);

            foreach (var requested in request.Lines)
            {
                if (!lines.TryGetValue(requested.PurchaseItemId, out var line))
                    throw new InvalidOperationException("الصنف ده مش من أصناف الطلب.");
                if (requested.Quantity <= 0m || decimal.Round(requested.Quantity, 3) != requested.Quantity)
                    throw new InvalidOperationException("الكمية لازم تكون أكبر من صفر وحتى 3 منازل عشرية.");
                if (requested.Quantity > line.Returnable)
                    throw new InvalidOperationException($"الكمية المرتجعة للصنف {line.ProductName} أكبر من المتاح للإرجاع ({line.Returnable:0.###}).");

                int? batchId = null;
                if (line.TracksBatches)
                {
                    batchId = requested.BatchId ?? throw new InvalidOperationException($"اختار التشغيلة المرتجعة للصنف {line.ProductName}.");
                    var batch = await _batches.FindBatchByIdAsync(batchId.Value);
                    if (batch is null || batch.ProductId != line.ProductId)
                        throw new InvalidOperationException("التشغيلة دي مش تابعة للصنف.");
                }
                else if (requested.BatchId is not null)
                {
                    throw new InvalidOperationException($"الصنف {line.ProductName} مش بنظام التشغيلات.");
                }

                // Fail early when the goods are not here any more; approval checks again, because stock moves in between.
                await EnsureStockAsync(line.ProductId, line.ProductName, batchId, requested.Quantity);

                purchaseReturn.AddItem(new PurchaseReturnItem(line.PurchaseItemId, line.ProductId, line.ProductName, requested.Quantity,
                    BaseCost(items[line.PurchaseItemId]), batchId));
            }

            await _returns.AddAsync(purchaseReturn);
            await _returns.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseReturn.Create", nameof(PurchaseReturn), purchaseReturn.Id.ToString(),
                $"{purchaseReturn.ReturnNumber}; purchase={purchase.Id}; total={purchaseReturn.TotalAmount}", null));
            id = purchaseReturn.Id;
        });

        return id;
    }

    // ------------------------------------------------------------------ approving and cancelling

    /// <summary>Sends the goods back: stock (and batch) go down, the supplier is credited, the return becomes final.</summary>
    public async Task ApproveAsync(int returnId)
    {
        _permissions.DemandPermission(PermissionCodes.Purchases.Approve);
        int userId = RequireUser();
        int branchId = _branch.BranchId ?? throw new InvalidOperationException("تعذر تحديد الفرع الحالي.");

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchaseReturn = await _returns.GetByIdAsync(returnId) ?? throw new InvalidOperationException("Purchase return not found.");

            if (purchaseReturn.Status != PurchaseReturnStatus.PendingApproval)
                throw new InvalidOperationException("Only a pending return can be approved.");
            // The goods leave this branch's stock, so it is approved from this branch.
            if (purchaseReturn.BranchId != branchId)
                throw new InvalidOperationException("المرتجع ده تابع لفرع تاني. اعتمده من الفرع ده.");

            foreach (var item in purchaseReturn.Items)
            {
                await EnsureStockAsync(item.ProductId, item.ProductName, item.BatchId, item.Quantity);

                var balance = (await _stock.GetBalanceAsync(item.ProductId))!;
                balance.Decrease(item.Quantity);
                await _stock.UpdateBalanceAsync(balance);

                if (item.BatchId is int batchId)
                {
                    var batchStock = (await _batches.GetStockAsync(batchId))!;
                    batchStock.Decrease(item.Quantity);
                }

                var movement = new StockMovement(item.ProductId, StockMovementType.SupplierReturn, -item.Quantity, "PurchaseReturn",
                    purchaseReturn.ReturnNumber, $"Purchase return {purchaseReturn.ReturnNumber}", userId);
                if (item.BatchId is int linked)
                    movement.LinkBatch(linked);
                await _stock.AddMovementAsync(movement);
            }

            purchaseReturn.Approve(userId, _time.GetUtcNow().UtcDateTime);
            await _audit.AddAsync(new AuditLog(userId, "PurchaseReturn.Approve", nameof(PurchaseReturn), purchaseReturn.Id.ToString(),
                $"{purchaseReturn.ReturnNumber}; total={purchaseReturn.TotalAmount}", null));
            await _stock.SaveChangesAsync();
        });
    }

    public async Task CancelAsync(int returnId)
    {
        _permissions.DemandPermission(PermissionCodes.Purchases.Return);
        int userId = RequireUser();

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchaseReturn = await _returns.GetByIdAsync(returnId) ?? throw new InvalidOperationException("Purchase return not found.");
            purchaseReturn.Cancel(userId, _time.GetUtcNow().UtcDateTime);
            await _audit.AddAsync(new AuditLog(userId, "PurchaseReturn.Cancel", nameof(PurchaseReturn), purchaseReturn.Id.ToString(),
                purchaseReturn.ReturnNumber, null));
            await _returns.SaveChangesAsync();
        });
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The branch must still hold the goods: the product's balance, and the batch's quantity for a batch-stocked product.</summary>
    private async Task EnsureStockAsync(int productId, string name, int? batchId, decimal quantity)
    {
        decimal onHand = (await _stock.GetBalanceAsync(productId))?.Quantity ?? 0m;
        if (quantity > onHand)
            throw ServiceErrors.Create(ServiceErrors.InsufficientStock,
                $"Insufficient stock for product {productId} ({name}). Available: {onHand}, Required: {quantity}.");

        if (batchId is int id)
        {
            decimal inBatch = (await _batches.GetStockAsync(id))?.Quantity ?? 0m;
            if (quantity > inBatch)
                throw new InvalidOperationException($"كمية التشغيلة المختارة للصنف {name} ({inBatch:0.###}) أقل من المرتجع.");
        }
    }

    private int RequireUser() =>
        _session.IsAuthenticated && _session.UserId is int id ? id : throw new UnauthorizedAccessException("Sign in first.");
}
