using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Storage;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Catalog;

/// <summary>A business-rule failure of the catalog. <see cref="Code"/> is stable so a screen or an API client can show its own text.</summary>
public sealed class CatalogException : InvalidOperationException
{
    public string Code { get; }

    public CatalogException(string code, string message) : base(message) => Code = code;
}

/// <summary>An image to store with a product (JPEG, PNG or WebP, at most 5 MB; the storage enforces both).</summary>
public sealed record ProductImageUpload(Stream Content, string ContentType);

/// <summary>Fields of a product to change; a null field is left as it is.</summary>
public sealed record ProductUpdate(string? Name, decimal? Price, string? Barcode, int? CategoryId, string? Code, decimal? CostPrice, decimal? MinStock);

/// <summary>
/// Creates and changes products, categories and product units. Every operation checks the signed-in user's permission itself
/// (not only the screen's buttons), runs in one transaction where it changes several tables, and writes an audit entry.
/// The desktop screens and the API both use this service. Every await uses ConfigureAwait(false) so a UI caller can never deadlock.
/// </summary>
public sealed class ProductCatalogService
{
    private readonly AppDbContext _db;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly IProductImageStorage _images;

    public ProductCatalogService(AppDbContext db, CurrentUserSession session, PermissionChecker permissions, IProductImageStorage images)
    {
        _db = db;
        _session = session;
        _permissions = permissions;
        _images = images;
    }

    private int RequireUser() =>
        _session.UserId ?? throw new UnauthorizedAccessException("A user must be signed in.");

    private void Audit(int userId, string action, string entity, string? entityId, string details) =>
        _db.AuditLogs.Add(new AuditLog(userId, action, entity, entityId, details, null));

    // ================================================================== products

    /// <summary>Adds a product with its stock balance, an opening-stock movement and (optionally) an image, all or nothing.</summary>
    public async Task<Product> AddProductAsync(Product product, decimal openingQuantity = 0m, ProductImageUpload? image = null,
        string? openingStockReason = null, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Products.Create);
        int userId = RequireUser();
        ArgumentNullException.ThrowIfNull(product);
        if (openingQuantity < 0m)
            throw new CatalogException("OpeningQuantityInvalid", "The opening quantity cannot be negative.");

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        string? savedImageKey = null;
        try
        {
            _db.Products.Add(product);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);   // gives the product its Id

            if (image is not null)
            {
                savedImageKey = await _images.SaveAsync(product.Id, image.Content, image.ContentType, cancellationToken).ConfigureAwait(false);
                product.SetImageKey(savedImageKey);
            }

            _db.StockBalances.Add(new StockBalance(product.Id, openingQuantity));
            if (openingQuantity > 0m)
            {
                _db.StockMovements.Add(new StockMovement(product.Id, StockMovementType.AdjustmentIncrease, openingQuantity,
                    "OpeningStock", product.Id.ToString(), openingStockReason ?? "Opening stock when the product was created", userId));
            }

            Audit(userId, "Product.Create", nameof(Product), product.Id.ToString(),
                $"code={product.Code}; barcode={product.Barcode}; price={product.Price}; cost={product.CostPrice}; opening={openingQuantity}");
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return product;
        }
        catch
        {
            // Nothing was committed: do not leave the image file behind or keep the half-added product tracked.
            if (savedImageKey is not null)
            {
                try { await _images.DeleteAsync(savedImageKey, CancellationToken.None).ConfigureAwait(false); } catch { /* best effort */ }
            }
            if (_db.Entry(product).State != EntityState.Detached) _db.Entry(product).State = EntityState.Detached;
            throw;
        }
    }

    /// <summary>
    /// Saves a product that the caller changed in place (the desktop editor edits the tracked entity). Changing the price or
    /// the cost needs its own permission, and a product that is not tracked by this service's context is refused.
    /// </summary>
    public async Task SaveProductChangesAsync(int productId, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Products.Edit);
        int userId = RequireUser();
        var product = _db.Products.Local.FirstOrDefault(p => p.Id == productId)
            ?? throw new CatalogException("ProductNotTracked", "The product to save was not loaded for editing.");

        _db.ChangeTracker.DetectChanges();
        var entry = _db.Entry(product);
        if (entry.Property(nameof(Product.Price)).IsModified) _permissions.DemandPermission(PermissionCodes.Products.ChangePrice);
        if (entry.Property(nameof(Product.CostPrice)).IsModified) _permissions.DemandPermission(PermissionCodes.Products.ChangeCost);

        Audit(userId, "Product.Edit", nameof(Product), product.Id.ToString(), $"code={product.Code}; price={product.Price}; cost={product.CostPrice}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the given fields of a product (used by the API; the desktop editor uses SaveProductChangesAsync).</summary>
    public async Task<Product> UpdateProductAsync(int productId, ProductUpdate update, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Products.Edit);
        int userId = RequireUser();
        ArgumentNullException.ThrowIfNull(update);
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("ProductNotFound", "The product was not found.");

        if (update.Price is not null && update.Price != product.Price)
        {
            _permissions.DemandPermission(PermissionCodes.Products.ChangePrice);
            product.ChangePrice(update.Price.Value);
        }
        if (update.CostPrice is not null && update.CostPrice != product.CostPrice)
        {
            _permissions.DemandPermission(PermissionCodes.Products.ChangeCost);
            product.ChangeCost(update.CostPrice.Value);
        }
        if (update.Name is not null) product.ChangeName(update.Name);
        if (update.Barcode is not null) product.ChangeBarcode(update.Barcode);
        if (update.Code is not null) product.ChangeCode(update.Code);
        if (update.MinStock is not null) product.ChangeMinStock(update.MinStock.Value);
        if (update.CategoryId is not null)
        {
            if (!await _db.Categories.AnyAsync(c => c.Id == update.CategoryId, cancellationToken).ConfigureAwait(false))
                throw new CatalogException("CategoryNotFound", "The category was not found.");
            product.ChangeCategory(update.CategoryId.Value);
        }

        Audit(userId, "Product.Edit", nameof(Product), product.Id.ToString(), $"code={product.Code}; price={product.Price}; cost={product.CostPrice}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return product;
    }

    /// <summary>Stores a new image for a product and removes the old one; the file is deleted again if the database save fails.</summary>
    public async Task<string> SetProductImageAsync(int productId, ProductImageUpload image, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Products.Edit);
        int userId = RequireUser();
        ArgumentNullException.ThrowIfNull(image);
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("ProductNotFound", "The product was not found.");

        string? oldKey = product.ImageKey;
        string newKey = await _images.SaveAsync(product.Id, image.Content, image.ContentType, cancellationToken).ConfigureAwait(false);
        try
        {
            product.SetImageKey(newKey);
            Audit(userId, "Product.Image", nameof(Product), product.Id.ToString(), $"code={product.Code}");
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            try { await _images.DeleteAsync(newKey, CancellationToken.None).ConfigureAwait(false); } catch { /* best effort */ }
            throw;
        }

        if (!string.IsNullOrEmpty(oldKey) && oldKey != newKey)
        {
            try { await _images.DeleteAsync(oldKey, CancellationToken.None).ConfigureAwait(false); } catch { /* the old file is only clutter now */ }
        }
        return newKey;
    }

    public async Task SetProductActiveAsync(int productId, bool active, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Products.Deactivate);
        int userId = RequireUser();
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("ProductNotFound", "The product was not found.");
        if (product.IsActive == active) return;

        if (active) product.Activate(); else product.Deactivate();
        Audit(userId, active ? "Product.Activate" : "Product.Deactivate", nameof(Product), product.Id.ToString(), $"code={product.Code}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ================================================================== categories

    public async Task<Category> AddCategoryAsync(string name, string? code, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Categories.Create);
        int userId = RequireUser();
        var category = new Category(name, code);   // validates the name and the code length
        await EnsureCategoryIsUniqueAsync(category.Name, category.Code, exceptId: null, cancellationToken).ConfigureAwait(false);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        _db.Categories.Add(category);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Audit(userId, "Category.Create", nameof(Category), category.Id.ToString(), $"name={category.Name}; code={category.Code}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return category;
    }

    public async Task UpdateCategoryAsync(int categoryId, string name, string? code, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Categories.Edit);
        int userId = RequireUser();
        var category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == categoryId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("CategoryNotFound", "The category was not found.");

        string cleanName = (name ?? "").Trim();
        string? cleanCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        await EnsureCategoryIsUniqueAsync(cleanName, cleanCode, categoryId, cancellationToken).ConfigureAwait(false);

        category.UpdateDetails(name!, code);
        Audit(userId, "Category.Edit", nameof(Category), category.Id.ToString(), $"name={category.Name}; code={category.Code}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetCategoryActiveAsync(int categoryId, bool active, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Categories.Deactivate);
        int userId = RequireUser();
        var category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == categoryId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("CategoryNotFound", "The category was not found.");
        if (category.IsActive == active) return;

        if (active) category.Activate(); else category.Deactivate();
        Audit(userId, active ? "Category.Activate" : "Category.Deactivate", nameof(Category), category.Id.ToString(), $"name={category.Name}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureCategoryIsUniqueAsync(string name, string? code, int? exceptId, CancellationToken cancellationToken)
    {
        if (await _db.Categories.AnyAsync(c => c.Name == name && (exceptId == null || c.Id != exceptId), cancellationToken).ConfigureAwait(false))
            throw new CatalogException("CategoryNameExists", "The category name is already used.");
        if (code is not null &&
            await _db.Categories.AnyAsync(c => c.Code == code && (exceptId == null || c.Id != exceptId), cancellationToken).ConfigureAwait(false))
            throw new CatalogException("CategoryCodeExists", "The category code is already used.");
    }

    // ================================================================== product units

    public async Task<ProductUnit> AddUnitAsync(int productId, string code, string nameAr, string nameEn, decimal factor, bool isBase,
        bool allowPurchase, bool allowSale, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Units.Manage);
        int userId = RequireUser();

        code = (code ?? "").Trim();
        if (code.Length == 0 || string.IsNullOrWhiteSpace(nameAr) || string.IsNullOrWhiteSpace(nameEn))
            throw new CatalogException("UnitFieldsRequired", "Enter the code and the Arabic and English names.");
        if (factor <= 0m)
            throw new CatalogException("UnitFactorInvalid", "The factor must be greater than zero.");
        if (!await _db.Products.AnyAsync(p => p.Id == productId, cancellationToken).ConfigureAwait(false))
            throw new CatalogException("ProductNotFound", "The product was not found.");
        if (await _db.ProductUnits.AnyAsync(u => u.ProductId == productId && u.Code == code, cancellationToken).ConfigureAwait(false))
            throw new CatalogException("UnitCodeExists", "This code is already used for the product.");
        if (isBase && await _db.ProductUnits.AnyAsync(u => u.ProductId == productId && u.IsBase && u.IsActive, cancellationToken).ConfigureAwait(false))
            throw new CatalogException("UnitBaseExists", "The product already has an active base unit.");

        var unit = new ProductUnit(productId, code, nameAr, nameEn, isBase ? 1m : factor, isBase, allowPurchase, allowSale);
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        _db.ProductUnits.Add(unit);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Audit(userId, "ProductUnit.Create", nameof(ProductUnit), unit.Id.ToString(), $"product={productId}; code={unit.Code}; factor={unit.ConversionToBase}; base={unit.IsBase}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return unit;
    }

    /// <summary>Units are never deleted (old purchase orders and the stock history refer to them), only deactivated.</summary>
    public async Task SetUnitActiveAsync(int unitId, bool active, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Units.Manage);
        int userId = RequireUser();
        var unit = await _db.ProductUnits.FirstOrDefaultAsync(u => u.Id == unitId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("UnitNotFound", "The unit was not found.");
        if (unit.IsActive == active) return;

        if (active && unit.IsBase &&
            await _db.ProductUnits.AnyAsync(u => u.ProductId == unit.ProductId && u.IsBase && u.IsActive && u.Id != unit.Id, cancellationToken).ConfigureAwait(false))
            throw new CatalogException("UnitBaseExists", "The product already has an active base unit.");

        if (active) unit.Activate(); else unit.Deactivate();
        Audit(userId, active ? "ProductUnit.Activate" : "ProductUnit.Deactivate", nameof(ProductUnit), unit.Id.ToString(), $"code={unit.Code}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SavePurchasingInfoAsync(int productId, string? manufacturer, int? preferredSupplierId, CancellationToken cancellationToken = default)
    {
        _permissions.DemandPermission(PermissionCodes.Units.Manage);
        int userId = RequireUser();
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogException("ProductNotFound", "The product was not found.");

        product.SetPurchasingInfo(manufacturer, preferredSupplierId);
        Audit(userId, "Product.PurchasingInfo", nameof(Product), product.Id.ToString(), $"supplier={preferredSupplierId}");
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
