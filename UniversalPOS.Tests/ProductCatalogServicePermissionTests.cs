using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Storage;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Catalog;
using UniversalPOS.Infrastructure.Data;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>
/// The catalog service refuses a caller without the permission and rejects bad input before it touches the database.
/// (The DbContext below is never connected: every check under test happens first.)
/// </summary>
public sealed class ProductCatalogServicePermissionTests
{
    private sealed class NoImages : IProductImageStorage
    {
        public Task<string> SaveAsync(int productId, Stream content, string contentType, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(string imageKey, CancellationToken cancellationToken = default) => Task.FromResult<Stream?>(null);
        public Task DeleteAsync(string imageKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static ProductCatalogService Service(params string[] permissions)
    {
        var session = new CurrentUserSession();
        session.SignIn(7, "clerk", "Clerk", new[] { "Inventory" }, permissions);
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer("Server=.;Database=NeverConnected;Trusted_Connection=True;").Options);
        return new ProductCatalogService(db, session, new PermissionChecker(session), new NoImages());
    }

    private static Product SomeProduct() => new("Keyboard", 100m, "KB001", 1);

    [Fact]
    public Task AddProduct_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Products.View").AddProductAsync(SomeProduct()));

    [Fact]
    public async Task AddProduct_NegativeOpeningQuantity_IsRejectedBeforeAnyDatabaseWork()
    {
        var ex = await Assert.ThrowsAsync<CatalogException>(() => Service("Products.Create").AddProductAsync(SomeProduct(), -1m));
        Assert.Equal("OpeningQuantityInvalid", ex.Code);
    }

    [Fact]
    public Task EditProduct_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Products.View").UpdateProductAsync(1, new ProductUpdate("X", null, null, null, null, null, null)));

    [Fact]
    public Task DeactivateProduct_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Products.Edit").SetProductActiveAsync(1, false));

    [Fact]
    public Task AddCategory_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Categories.View").AddCategoryAsync("Drinks", null));

    [Fact]
    public Task EditCategory_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Categories.Create").UpdateCategoryAsync(1, "Drinks", null));

    [Fact]
    public Task DeactivateCategory_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Categories.Edit").SetCategoryActiveAsync(1, false));

    [Fact]
    public Task AddUnit_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Products.Edit").AddUnitAsync(1, "BOX", "علبة", "Box", 10m, false, true, true));

    [Fact]
    public async Task AddUnit_MissingFields_IsRejectedBeforeAnyDatabaseWork()
    {
        var ex = await Assert.ThrowsAsync<CatalogException>(() => Service("Units.Manage").AddUnitAsync(1, "", "علبة", "Box", 10m, false, true, true));
        Assert.Equal("UnitFieldsRequired", ex.Code);
    }

    [Fact]
    public async Task AddUnit_ZeroFactor_IsRejectedBeforeAnyDatabaseWork()
    {
        var ex = await Assert.ThrowsAsync<CatalogException>(() => Service("Units.Manage").AddUnitAsync(1, "BOX", "علبة", "Box", 0m, false, true, true));
        Assert.Equal("UnitFactorInvalid", ex.Code);
    }

    [Fact]
    public Task SavePurchasingInfo_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Products.Edit").SavePurchasingInfoAsync(1, "ACME", null));
}
