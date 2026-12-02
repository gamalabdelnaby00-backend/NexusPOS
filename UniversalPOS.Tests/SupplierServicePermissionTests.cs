using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;
using UniversalPOS.Infrastructure.Suppliers;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>The supplier service refuses a caller without the permission before it touches the database.</summary>
public sealed class SupplierServicePermissionTests
{
    private static SupplierService Service(params string[] permissions)
    {
        var session = new CurrentUserSession();
        session.SignIn(7, "clerk", "Clerk", new[] { "Purchasing" }, permissions);
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer("Server=.;Database=NeverConnected;Trusted_Connection=True;").Options);
        return new SupplierService(db, session, new PermissionChecker(session));
    }

    [Fact]
    public Task Edit_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Suppliers.View").SaveSupplierChangesAsync(1));

    [Fact]
    public Task Deactivate_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Suppliers.Edit").SetSupplierActiveAsync(1, false));

    [Fact]
    public Task Delete_NeedsTheStrongestSupplierPermission() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service("Suppliers.Create", "Suppliers.Edit").DeleteSupplierAsync(1));
}
