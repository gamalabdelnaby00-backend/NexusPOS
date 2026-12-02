using System;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Storage;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Infrastructure.Catalog;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.UI;

/// <summary>
/// Builds the catalog service on the screen's own DbContext (so an entity the screen already loaded is the one the service
/// saves) and turns its failures into texts in the current language.
/// </summary>
public static class CatalogFactory
{
    public static ProductCatalogService For(AppDbContext db) => new(
        db,
        App.Services.GetRequiredService<CurrentUserSession>(),
        App.Services.GetRequiredService<PermissionChecker>(),
        App.Services.GetRequiredService<IProductImageStorage>());

    public static UniversalPOS.Infrastructure.Suppliers.SupplierService SuppliersFor(AppDbContext db) => new(
        db,
        App.Services.GetRequiredService<CurrentUserSession>(),
        App.Services.GetRequiredService<PermissionChecker>());

    public static string ToUserMessage(Exception ex)
    {
        var inner = ex.GetBaseException();
        if (inner is UnauthorizedAccessException) return AppLanguage.R("Main_YouDoNotHavePermission");
        if (inner is CatalogException catalog)
        {
            return catalog.Code switch
            {
                "CategoryNameExists" => UiKit.T("اسم التصنيف مستخدم بالفعل.", "Category name already exists."),
                "CategoryCodeExists" => UiKit.T("كود التصنيف مستخدم بالفعل.", "Category code already exists."),
                "CategoryNotFound" => UiKit.T("التصنيف غير موجود.", "The category was not found."),
                "ProductNotFound" or "ProductNotTracked" => UiKit.T("المنتج غير موجود.", "The product was not found."),
                "SupplierNotFound" => UiKit.T("المورد غير موجود.", "The supplier was not found."),
                "SupplierInUse" => AppLanguage.R("Suppliers_TheSupplierCannotBeDeleted"),
                "UnitNotFound" => UiKit.T("الوحدة غير موجودة.", "The unit was not found."),
                "OpeningQuantityInvalid" => UiKit.T("لا يمكن أن تكون الكمية الافتتاحية سالبة.", "The opening quantity cannot be negative."),
                "UnitFieldsRequired" => AppLanguage.R("ProductUnits_EnterTheCodeAndThe"),
                "UnitFactorInvalid" => AppLanguage.R("ProductUnits_TheFactorMustBeGreater"),
                "UnitCodeExists" => AppLanguage.R("ProductUnits_ThisCodeIsAlreadyUsed"),
                "UnitBaseExists" => AppLanguage.R("ProductUnits_TheProductAlreadyHasA"),
                _ => catalog.Message
            };
        }
        return inner.Message;
    }
}
