using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Stock;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Purchasing;

/// <summary>
/// Purchase orders: create (waiting for approval), review / edit quantities, approve or reject, and receive.
/// Creating and approving never change stock; only <see cref="ReceiveAsync"/> does, in one transaction.
/// Prices always come from the product (frozen on the order), never from the caller.
/// </summary>
public sealed class PurchaseOrderService
{
    private readonly IPurchaseOrderRepository _orders;
    private readonly StockService _stock;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;
    private readonly BatchInventoryService? _batchInventory;
    private readonly BatchReceiptService? _batchReceipts;

    public PurchaseOrderService(IPurchaseOrderRepository orders, StockService stock, IAuditLogRepository audit,
        IUnitOfWork unitOfWork, CurrentUserSession session, PermissionChecker permissions, TimeProvider? time = null,
        BatchInventoryService? batchInventory = null, BatchReceiptService? batchReceipts = null)
    {
        _batchInventory = batchInventory; _batchReceipts = batchReceipts;
        _orders = orders; _stock = stock; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions; _time = time ?? TimeProvider.System;
    }

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    private int RequireUser() =>
        _session.UserId ?? throw new UnauthorizedAccessException("Sign in first.");

    private void Require(string permission)
    {
        if (!_permissions.HasPermission(permission))
            throw new UnauthorizedAccessException($"Permission denied: {permission}");
    }

    // ------------------------------------------------------------------ lookups for the order screen

    public async Task<IReadOnlyList<SupplierOption>> SearchSuppliersAsync(string? term)
    {
        RequireUser();
        if (!_permissions.HasPermission(PermissionCodes.Purchases.Create) && !_permissions.HasPermission(PermissionCodes.Purchases.View))
            throw new UnauthorizedAccessException("Permission denied: " + PermissionCodes.Purchases.Create);
        return await _orders.SearchSuppliersAsync(term, 20);
    }

    /// <summary>Who is creating the order and from which branch (taken from the signed-in user, never typed).</summary>
    public async Task<PurchaseUserContext> GetCreatorContextAsync()
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.Create);
        return await _orders.GetUserContextAsync(userId)
            ?? throw new InvalidOperationException("The signed-in user has no branch. Link the user to an employee with a branch.");
    }

    /// <summary>Finds an active product by code or barcode and returns its unit options with prices.</summary>
    public async Task<PurchaseProductLookup> FindProductAsync(string codeOrBarcode)
    {
        RequireUser();
        Require(PermissionCodes.Purchases.Create);
        if (string.IsNullOrWhiteSpace(codeOrBarcode)) return new PurchaseProductLookup(null, "CodeRequired");

        var data = await _orders.FindProductAsync(codeOrBarcode.Trim());
        if (data is null) return new PurchaseProductLookup(null, "ProductNotFound");
        if (!data.IsActive) return new PurchaseProductLookup(null, "ProductInactive");

        var units = PurchaseUnitResolver.Build(data);
        if (units.Count == 0) return new PurchaseProductLookup(null, "NoPurchaseUnit");
        if (data.BaseCost <= 0m) return new PurchaseProductLookup(null, "NoCost");

        return new PurchaseProductLookup(ToInfo(data, units), null);
    }

    private static PurchaseProductInfo ToInfo(PurchaseProductData d, IReadOnlyList<PurchaseUnitOption> units) =>
        new(d.ProductId, d.Code, d.Name, d.Barcode, d.CategoryName, d.Manufacturer, d.PreferredSupplierName, units,
            PurchaseUnitResolver.DefaultUnitCode(units));

    // ------------------------------------------------------------------ create

    public async Task<PurchaseOrderResult> CreateAsync(CreatePurchaseOrderRequest request)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.Create);
        ArgumentNullException.ThrowIfNull(request);

        var errors = new Dictionary<string, string>();
        if (request.SupplierId <= 0) errors["Supplier"] = "Required";
        else if (!await _orders.SupplierIsActiveAsync(request.SupplierId)) errors["Supplier"] = "InvalidSupplier";
        if (request.Lines.Count == 0) errors["Lines"] = "NoLines";

        var creator = await _orders.GetUserContextAsync(userId);
        if (creator is null) errors["Branch"] = "NoBranch";

        // one line per product + unit: repeated lines are merged
        var merged = new List<(PurchaseProductData Product, PurchaseUnitOption Unit, decimal Quantity)>();
        for (int i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            string key = $"Lines[{i}]";
            if (line.Quantity <= 0m) { errors[key] = "QuantityInvalid"; continue; }

            var product = await _orders.GetProductAsync(line.ProductId);
            if (product is null) { errors[key] = "ProductNotFound"; continue; }
            if (!product.IsActive) { errors[key] = "ProductInactive"; continue; }

            var units = PurchaseUnitResolver.Build(product);
            var unit = line.UnitCode is null
                ? units.FirstOrDefault(u => u.Code == PurchaseUnitResolver.DefaultUnitCode(units))
                : units.FirstOrDefault(u => string.Equals(u.Code, line.UnitCode, StringComparison.OrdinalIgnoreCase));
            if (unit is null) { errors[key] = "UnitNotAllowed"; continue; }
            if (unit.UnitCost <= 0m) { errors[key] = "NoCost"; continue; }

            int existing = merged.FindIndex(m => m.Product.ProductId == product.ProductId && m.Unit.Code == unit.Code);
            if (existing >= 0) merged[existing] = (product, unit, merged[existing].Quantity + line.Quantity);
            else merged.Add((product, unit, line.Quantity));
        }

        if (errors.Count > 0) return new PurchaseOrderResult { Success = false, Errors = errors };

        Purchase? purchase = null;
        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            DateTime now = UtcNow;
            int year = _time.GetLocalNow().Year;
            int sequence = await _orders.NextSequenceAsync($"PurchaseOrder-{year}");
            string number = $"PO-{year}-{sequence:D6}";

            purchase = Purchase.CreateOrder(request.SupplierId, creator!.BranchId, userId, number, now, request.Notes);
            foreach (var (product, unit, quantity) in merged)
            {
                // The price is the product's cost at this moment, frozen on the line.
                purchase.AddItem(new PurchaseItem(product.ProductId, product.Code, product.Name, unit.Code, unit.NameAr,
                    unit.NameEn, unit.Factor, unit.UnitCost, quantity));
            }

            await _orders.AddAsync(purchase);
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.Create", nameof(Purchase), purchase.Id.ToString(),
                $"number={number}; supplier={request.SupplierId}; branch={creator.BranchId}; lines={merged.Count}; total={purchase.TotalAmount:0.00}", null));
        });

        return new PurchaseOrderResult { Success = true, PurchaseId = purchase!.Id, OrderNumber = purchase.OrderNumber };
    }

    // ------------------------------------------------------------------ read

    public async Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(PurchaseOrderFilter? filter = null)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.View);
        filter ??= new PurchaseOrderFilter();

        // People who only create orders see their own; reviewers and receivers see everyone's.
        bool reviewer = _permissions.HasPermission(PermissionCodes.Purchases.Approve)
                        || _permissions.HasPermission(PermissionCodes.Purchases.EditPending)
                        || _permissions.HasPermission(PermissionCodes.Purchases.Receive);
        if (!reviewer) filter = filter with { CreatedByUserId = userId };

        return await _orders.ListAsync(filter);
    }

    public async Task<PurchaseOrderDetails> GetDetailsAsync(int purchaseId)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.View);
        var purchase = await LoadAsync(purchaseId);

        bool reviewer = _permissions.HasPermission(PermissionCodes.Purchases.Approve)
                        || _permissions.HasPermission(PermissionCodes.Purchases.EditPending)
                        || _permissions.HasPermission(PermissionCodes.Purchases.Receive);
        if (!reviewer && purchase.CreatedByUserId != userId)
            throw new UnauthorizedAccessException("You can only open your own purchase orders.");

        return await BuildDetailsAsync(purchase);
    }

    private async Task<PurchaseOrderDetails> BuildDetailsAsync(Purchase purchase)
    {
        var names = await _orders.GetNamesAsync(purchase);
        var tracked = _batchInventory is null
            ? new HashSet<int>()
            : (await _batchInventory.TrackedAmongAsync(purchase.Items.Select(i => i.ProductId).Distinct().ToList())).ToHashSet();
        return new PurchaseOrderDetails
        {
            Id = purchase.Id,
            OrderNumber = purchase.OrderNumber ?? $"PO-{purchase.Id:D4}",
            Status = purchase.Status,
            SupplierId = purchase.SupplierId,
            Names = names,
            CreatedAtUtc = purchase.CreatedAtUtc ?? purchase.PurchaseDateUtc,
            ApprovedAtUtc = purchase.ApprovedAtUtc,
            RejectedAtUtc = purchase.RejectedAtUtc,
            RejectionReason = purchase.RejectionReason,
            ReceivedAtUtc = purchase.ReceivedAtUtc,
            LastModifiedAtUtc = purchase.LastModifiedAtUtc,
            Notes = purchase.Notes,
            TotalAmount = purchase.TotalAmount,
            Lines = purchase.Items.Select(i => new PurchaseOrderLine(
                i.Id, i.ProductId, i.ProductCode ?? "", i.ProductName ?? "", i.UnitCode ?? "", i.UnitNameAr ?? "", i.UnitNameEn ?? "",
                i.ConversionFactor, i.Quantity, i.UnitCost, i.LineTotal, i.BaseQuantity, tracked.Contains(i.ProductId))).ToList()
        };
    }

    // ------------------------------------------------------------------ review: edit quantities, approve, reject

    public async Task UpdateItemQuantityAsync(int purchaseId, int itemId, decimal quantity)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.EditPending);
        if (quantity <= 0m) throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be greater than zero.");

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadAsync(purchaseId);
            var item = purchase.Items.FirstOrDefault(i => i.Id == itemId)
                ?? throw new KeyNotFoundException("The item is not on this order.");
            decimal old = item.Quantity;
            purchase.ChangeItemQuantity(item, quantity, userId, UtcNow);
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.EditQuantity", nameof(Purchase), purchase.Id.ToString(),
                $"number={purchase.OrderNumber}; product={item.ProductId}; quantity {old:0.###} -> {quantity:0.###}; total={purchase.TotalAmount:0.00}", null));
        });
    }

    public async Task RemoveItemAsync(int purchaseId, int itemId)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.EditPending);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadAsync(purchaseId);
            var item = purchase.Items.FirstOrDefault(i => i.Id == itemId)
                ?? throw new KeyNotFoundException("The item is not on this order.");
            purchase.RemoveItem(item, userId, UtcNow);
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.RemoveItem", nameof(Purchase), purchase.Id.ToString(),
                $"number={purchase.OrderNumber}; product={item.ProductId}; total={purchase.TotalAmount:0.00}", null));
        });
    }

    public async Task ApproveAsync(int purchaseId)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.Approve);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadAsync(purchaseId);
            purchase.Approve(userId, UtcNow);      // status only: stock is NOT touched
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.Approve", nameof(Purchase), purchase.Id.ToString(),
                $"number={purchase.OrderNumber}; total={purchase.TotalAmount:0.00}", null));
        });
    }

    public async Task RejectAsync(int purchaseId, string? reason)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.Approve);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadAsync(purchaseId);
            purchase.Reject(userId, reason, UtcNow);
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.Reject", nameof(Purchase), purchase.Id.ToString(),
                $"number={purchase.OrderNumber}; reason={purchase.RejectionReason}", null));
        });
    }

    public async Task CancelAsync(int purchaseId)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.Cancel);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadAsync(purchaseId);
            purchase.Cancel();
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.Cancel", nameof(Purchase), purchase.Id.ToString(),
                $"number={purchase.OrderNumber}", null));
        });
    }

    // ------------------------------------------------------------------ receiving (the only step that changes stock)

    /// <summary>
    /// Receives an approved order into stock. A line of a batch-stocked product needs its batches (number, expiry, quantity) in
    /// <paramref name="batches"/>: they add up to the line, and each becomes a batch of the product with the line's cost.
    /// </summary>
    public async Task ReceiveAsync(int purchaseId, IReadOnlyList<ReceivedBatchLine>? batches = null)
    {
        int userId = RequireUser();
        Require(PermissionCodes.Purchases.Receive);

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var purchase = await LoadAsync(purchaseId);
            if (purchase.Status != PurchaseStatus.Approved)
                throw new InvalidOperationException("Only approved orders can be received.");

            string number = purchase.OrderNumber ?? $"PO-{purchase.Id:D4}";

            // Which lines are stocked by batch, and are their batches complete? Checked before any stock changes.
            var tracked = _batchInventory is null || _batchReceipts is null
                ? new HashSet<int>()
                : (await _batchInventory.TrackedAmongAsync(purchase.Items.Select(i => i.ProductId).Distinct().ToList())).ToHashSet();
            var entries = batches ?? Array.Empty<ReceivedBatchLine>();
            ValidateBatchLines(purchase, tracked, entries);

            foreach (var item in purchase.Items)
            {
                if (tracked.Contains(item.ProductId))
                {
                    // The cost of a batch is per base unit: the line's price per box divided by the units in the box.
                    decimal baseCost = decimal.Round(item.UnitCost / item.ConversionFactor, 4);
                    foreach (var line in entries.Where(e => e.PurchaseItemId == item.Id))
                    {
                        await _batchReceipts!.ReceiveCoreAsync(new ReceiveBatchCommand(item.ProductId, line.BatchNumber, line.ExpiryDate,
                            line.ProductionDate, line.Quantity, baseCost, StockMovementType.PurchaseReceipt, "PurchaseOrder", number,
                            $"Purchase order {number} received"), userId);
                    }

                    continue;
                }

                // Stock is always kept in the base unit, so a box of 30 adds 30 base units.
                await _stock.IncreaseAsync(item.ProductId, item.BaseQuantity, StockMovementType.PurchaseReceipt,
                    "PurchaseOrder", number, $"Purchase order {number} received", userId);
            }

            purchase.MarkReceived(userId, UtcNow);
            await _orders.SaveChangesAsync();
            await _audit.AddAsync(new AuditLog(userId, "PurchaseOrder.Receive", nameof(Purchase), purchase.Id.ToString(),
                $"number={number}; lines={purchase.Items.Count}", null));
        });
    }

    private static void ValidateBatchLines(Purchase purchase, HashSet<int> tracked, IReadOnlyList<ReceivedBatchLine> entries)
    {
        var items = purchase.Items.ToDictionary(i => i.Id);

        foreach (var entry in entries)
        {
            if (!items.TryGetValue(entry.PurchaseItemId, out var item) || !tracked.Contains(item.ProductId))
                throw new InvalidOperationException("بيانات التشغيلة دي مش تابعة لبند من الطلب بنظام التشغيلات.");
        }

        foreach (var item in purchase.Items.Where(i => tracked.Contains(i.ProductId)))
        {
            var lines = entries.Where(e => e.PurchaseItemId == item.Id).ToList();
            string name = item.ProductName ?? item.ProductCode ?? item.ProductId.ToString();

            if (lines.Count == 0)
                throw new InvalidOperationException($"أدخل بيانات التشغيلة للصنف {name}.");

            if (lines.Sum(l => l.Quantity) != item.BaseQuantity)
                throw new InvalidOperationException($"مجموع كميات التشغيلات للصنف {name} لازم يساوي الكمية المستلمة ({item.BaseQuantity}).");
        }
    }

    private async Task<Purchase> LoadAsync(int purchaseId) =>
        await _orders.GetByIdAsync(purchaseId) ?? throw new KeyNotFoundException($"Purchase {purchaseId} was not found.");
}
