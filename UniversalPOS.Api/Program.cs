using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using UniversalPOS.Api.Tenancy;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Abstractions.Storage;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Employees;
using UniversalPOS.Application.Settings;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.SalesReturns;
using UniversalPOS.Application.Stock;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Catalog;
using UniversalPOS.Infrastructure.Data;
using UniversalPOS.Infrastructure.Repositories;
using UniversalPOS.Infrastructure.Security;
using UniversalPOS.Infrastructure.Storage;
using UniversalPOS.Infrastructure.Suppliers;
using UniversalPOS.Api;
using UniversalPOS.Application.Abstractions;

var builder = WebApplication.CreateBuilder(args);

// ---- configuration (User Secrets / environment, never committed) --------------------------------------------------
string connectionString = builder.Configuration.GetConnectionString("NexusPOS")
    ?? throw new InvalidOperationException("Connection string 'NexusPOS' is missing. Configure it in User Secrets or environment variables.");
string jwtKey = builder.Configuration["Jwt:Key"] ?? "";
if (jwtKey.Length < 32)
    throw new InvalidOperationException("Jwt:Key is missing or shorter than 32 characters. Configure it in User Secrets or environment variables.");
string jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "NexusPOS";
string jwtAudience = builder.Configuration["Jwt:Audience"] ?? "NexusPOS.Clients";
int tokenMinutes = int.TryParse(builder.Configuration["Jwt:ExpiresMinutes"], out var m) && m is > 0 and <= 1440 ? m : 60;
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));

// ---- services -----------------------------------------------------------------------------------------------------
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddHttpContextAccessor();
// Enums travel as their names ("Cash", "Resellable"), so a client never depends on the numbers.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddScoped<ITenantConnectionStringResolver, TenantConnectionStringResolver>();
builder.Services.AddHealthChecks();

// One DbContext and one user session PER REQUEST. (The desktop app registers the session as a singleton because it has
// a single signed-in user; sharing it here would leak one caller's permissions to another.)
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString, sql => sql.CommandTimeout(60)));
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<CurrentUserSession>();
builder.Services.AddScoped<ICurrentBranch, CurrentBranchProvider>();
builder.Services.AddScoped<LoginService>();
builder.Services.AddScoped<PermissionChecker>();
builder.Services.AddSingleton<IProductImageStorage>(_ => new FileSystemProductImageStorage(
    builder.Configuration["ProductImages:Root"] ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "ProductImages")));
builder.Services.AddScoped<ProductCatalogService>();
builder.Services.AddSingleton(_ => new EmployeePhotoStorage(
    builder.Configuration["EmployeePhotos:Root"] ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "employee-photos")));

// Sales, cash shifts and purchasing: the same repositories and Application services the desktop uses. One scope per request
// means one DbContext, so the unit of work really covers every change of an operation.
builder.Services.AddScoped<ISaleRepository, SaleRepository>();
builder.Services.AddScoped<IProductRepository, ProductRepository>();
builder.Services.AddScoped<IStockRepository, StockRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IPosTerminalRepository, PosTerminalRepository>();
builder.Services.AddScoped<ICashShiftRepository, CashShiftRepository>();
builder.Services.AddScoped<IAuditLogRepository, AuditLogRepository>();
builder.Services.AddScoped<IPurchaseOrderRepository, PurchaseOrderRepository>();
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<ActiveShiftService>();
builder.Services.AddScoped<OpenCashShiftService>();
builder.Services.AddScoped<CloseCashShiftService>();
builder.Services.AddScoped<CreateSaleService>();
builder.Services.AddScoped<AddProductToSaleService>();
builder.Services.AddScoped<GetSaleDetailsService>();
builder.Services.AddScoped<RegisterPaymentService>();
builder.Services.AddScoped<CompleteSaleService>();
builder.Services.AddScoped<CancelSaleService>();
builder.Services.AddScoped<PurchaseOrderService>();
builder.Services.AddScoped<PurchaseAnalysisService>();
builder.Services.AddScoped<ISaleReturnRepository, SaleReturnRepository>();
builder.Services.AddScoped<IReturnManagementRepository, ReturnManagementRepository>();
builder.Services.AddScoped<ISupervisorAuthorizer, SupervisorAuthorizer>();
builder.Services.AddScoped<SaleReturnService>();
builder.Services.AddScoped<SupplierService>();
builder.Services.AddScoped<RolePermissionManagementService>();
builder.Services.AddScoped<UserAccountManagementService>();
builder.Services.AddScoped<IPermissionOverrideRepository, PermissionOverrideRepository>();
builder.Services.AddScoped<PermissionOverrideService>();
builder.Services.AddScoped<IStockCountRepository, StockCountRepository>();
builder.Services.AddScoped<StockCountService>();
builder.Services.AddScoped<IShiftManagementRepository, ShiftManagementRepository>();
builder.Services.AddScoped<ApproveShiftDifferenceService>();
builder.Services.AddScoped<ShiftService>();
builder.Services.AddScoped<SaleCartService>();
builder.Services.AddScoped<SaleAdjustmentService>();
builder.Services.AddScoped<GetProductsService>();
builder.Services.AddScoped<IEmployeeRepository, EmployeeRepository>();
builder.Services.AddScoped<EmployeeService>();
builder.Services.AddScoped<ISystemSettingsRepository, SystemSettingsRepository>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<IReceiptTemplateRepository, ReceiptTemplateRepository>();
builder.Services.AddScoped<IReceiptContextRepository, ReceiptContextRepository>();
builder.Services.AddScoped<IBatchRepository, BatchRepository>();
builder.Services.AddScoped<BatchTrackingService>();
builder.Services.AddScoped<BatchInventoryService>();
builder.Services.AddScoped<BatchReceiptService>();
builder.Services.AddScoped<IExpiryReportRepository, ExpiryReportRepository>();
builder.Services.AddScoped<ExpiryReportService>();
builder.Services.AddScoped<ISupplierAccountRepository, SupplierAccountRepository>();
builder.Services.AddScoped<IPurchaseReturnRepository, PurchaseReturnRepository>();
builder.Services.AddScoped<UniversalPOS.Application.Suppliers.SupplierAccountService>();
builder.Services.AddScoped<UniversalPOS.Application.Suppliers.PurchaseReturnService>();
builder.Services.AddScoped<ReceiptTemplateService>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = jwtIssuer,
            ValidateAudience = true, ValidAudience = jwtAudience,
            ValidateIssuerSigningKey = true, IssuerSigningKey = signingKey,
            ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
            NameClaimType = "name", RoleClaimType = "role"
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Slows password guessing: 10 sign-in attempts per minute per client address.
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var app = builder.Build();

var supportedCultures = new[] { new CultureInfo("en-US"), new CultureInfo("ar-EG") };
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture("en-US"),
    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures,
    FallBackToParentCultures = true,
    FallBackToParentUICultures = true
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Fill this request's own session from the validated token, so the Application-layer permission checks see the caller.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var session = context.RequestServices.GetRequiredService<CurrentUserSession>();
        if (!session.IsAuthenticated && int.TryParse(context.User.FindFirstValue("uid"), out int userId) && userId > 0)
        {
            session.SignIn(userId, context.User.FindFirstValue("name") ?? "", context.User.FindFirstValue("display_name") ?? "",
                context.User.FindAll("role").Select(c => c.Value), context.User.FindAll("perm").Select(c => c.Value));
        }
    }
    await next();
});

// The cash shift and the terminal are NOT taken from the token or from the client: for a signed-in user they are looked up in the
// database on every request (the user's own open shift), so a closed or foreign shift can never be used.
app.Use(async (context, next) =>
{
    var session = context.RequestServices.GetRequiredService<CurrentUserSession>();
    if (session.IsAuthenticated)
        await context.RequestServices.GetRequiredService<ActiveShiftService>().RestoreAsync();
    await next();
});

// ---- endpoints ----------------------------------------------------------------------------------------------------
app.MapHealthChecks("/health");
app.MapGet("/api/system/cultures", () => Results.Ok(new[]
{
    new { Code = "en-US", DisplayName = "English", IsRightToLeft = false },
    new { Code = "ar-EG", DisplayName = "العربية", IsRightToLeft = true }
}));

app.MapPost("/api/auth/login", async (LoginRequest request, LoginService login, CurrentUserSession session) =>
{
    // Same message for an unknown user, a wrong password and an inactive account: nothing is revealed about which.
    if (!await login.ExecuteAsync(request.UserName ?? "", request.Password ?? "") || session.UserId is null)
    {
        // A locked account is reported as 423 with the time it unlocks; every other failure looks the same (401).
        return login.LastFailure == LoginFailure.LockedOut
            ? Results.Json(new { code = "AccountLocked", lockedUntilUtc = login.LockedUntilUtc }, statusCode: StatusCodes.Status423Locked)
            : Results.Unauthorized();
    }

    var now = DateTime.UtcNow;
    var claims = new List<Claim>
    {
        new("uid", session.UserId.Value.ToString(CultureInfo.InvariantCulture)),
        new("name", session.UserName ?? ""),
        new("display_name", session.DisplayName ?? "")
    };
    claims.AddRange(session.Roles.Select(r => new Claim("role", r)));
    claims.AddRange(session.Permissions.Select(p => new Claim("perm", p)));

    var expires = now.AddMinutes(tokenMinutes);
    string token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = jwtIssuer, Audience = jwtAudience, Subject = new ClaimsIdentity(claims),
        NotBefore = now, Expires = expires,
        SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)
    });
    return Results.Ok(new LoginResponse(token, expires, session.UserName ?? "", session.DisplayName ?? "", session.Roles.ToArray()));
}).AllowAnonymous().RequireRateLimiting("login");

var api = app.MapGroup("/api").RequireAuthorization();

// One place turns the service's failures into HTTP answers: no permission = 403, a broken rule = 400 with a stable code.
api.AddEndpointFilter(async (context, next) =>
{
    try { return await next(context); }
    catch (UnauthorizedAccessException) { return Results.Forbid(); }
    catch (CatalogException ex) { return Results.BadRequest(new { code = ex.Code, message = ex.Message }); }
    catch (ShiftException ex) { return Results.BadRequest(new { code = ex.Code, message = ex.Message }); }
    catch (StockCountException ex) { return Results.BadRequest(new { code = ex.Code, message = ex.Message, detail = ex.Detail }); }
    catch (AccountException ex) { return Results.BadRequest(new { code = ex.Code, message = ex.Message }); }
    catch (ReturnException ex) { return Results.BadRequest(new { code = ex.Code, message = ex.Message, detail = ex.Detail }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { code = "InvalidArgument", message = ex.Message }); }
    catch (ConcurrencyConflictException) { return Results.Conflict(new { code = "Concurrency", message = "The record was changed by someone else. Reload and try again." }); }
    catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 } && ex is not DbUpdateConcurrencyException)
    { return Results.Conflict(new { code = "Duplicate", message = "A record with the same code or barcode already exists." }); }
    catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "Concurrency", message = "The record was changed by someone else. Reload and try again." }); }
    catch (InvalidOperationException ex) { return Results.BadRequest(new { code = "RuleViolation", message = ex.Message }); }
});

api.MapGet("/me", (CurrentUserSession session) => Results.Ok(new
{
    session.UserId, session.UserName, session.DisplayName, Roles = session.Roles, Permissions = session.Permissions
}));

api.MapGet("/products", async (AppDbContext db, PermissionChecker permissions, string? search, int? page, int? pageSize) =>
{
    if (!permissions.HasPermission(PermissionCodes.Products.View)) return Results.Forbid();
    bool canSeeCost = permissions.HasPermission(PermissionCodes.Inventory.ViewCost);
    bool canSeeStock = permissions.HasPermission(PermissionCodes.Inventory.ViewBalances);
    (int skip, int take) = Paging(page, pageSize);
    string term = (search ?? "").Trim();

    var query = db.Products.AsNoTracking()
        .Where(p => term == "" || p.Name.Contains(term) || p.Code.Contains(term) || p.Barcode.Contains(term));
    int total = await query.CountAsync();
    var items = await (from p in query
                       join b in db.StockBalances.AsNoTracking() on p.Id equals b.ProductId into balances
                       from balance in balances.DefaultIfEmpty()
                       orderby p.Name
                       select new
                       {
                           p.Id, p.Code, p.Name, p.Barcode, p.Price, p.MinStock, Unit = p.UnitOfMeasure.ToString(), p.IsActive,
                           CostPrice = canSeeCost ? (decimal?)p.CostPrice : null,
                           Quantity = canSeeStock ? (decimal?)(balance == null ? 0m : balance.Quantity) : null
                       }).Skip(skip).Take(take).ToListAsync();
    return Results.Ok(new { total, items });
});

api.MapGet("/inventory/movements", async (AppDbContext db, PermissionChecker permissions, int? productId, int? page, int? pageSize) =>
{
    if (!permissions.HasPermission(PermissionCodes.Inventory.ViewMovements)) return Results.Forbid();
    (int skip, int take) = Paging(page, pageSize);
    var query = db.StockMovements.AsNoTracking().Where(x => productId == null || x.ProductId == productId);
    int total = await query.CountAsync();
    var items = await query.OrderByDescending(x => x.CreatedAtUtc)
        .Select(x => new { x.Id, x.ProductId, Type = x.Type.ToString(), x.QuantityChange, x.ReferenceType, x.ReferenceId, x.Reason, x.CreatedAtUtc, x.CreatedByUserId })
        .Skip(skip).Take(take).ToListAsync();
    return Results.Ok(new { total, items });
});

// ---- catalog: products, categories and units (all rules, permissions and audit live in ProductCatalogService) -------
api.MapPost("/products", async (CreateProductRequest request, ProductCatalogService catalog) =>
{
    var unit = Enum.TryParse<UnitOfMeasure>(request.Unit, true, out var parsed) ? parsed : UnitOfMeasure.Piece;
    var product = new Product(request.Name, request.Price, request.Barcode, request.CategoryId, unit, request.Code, request.CostPrice, request.MinStock);
    await catalog.AddProductAsync(product, request.OpeningQuantity);
    return Results.Created($"/api/products/{product.Id}", new { product.Id, product.Code, product.Name });
});
api.MapPut("/products/{id:int}", async (int id, ProductUpdate update, ProductCatalogService catalog) =>
{
    var product = await catalog.UpdateProductAsync(id, update);
    return Results.Ok(new { product.Id, product.Code, product.Name, product.Price });
});
// The image arrives as the raw request body (Content-Type image/jpeg, image/png or image/webp, at most 5 MB - the storage enforces both).
api.MapPost("/products/{id:int}/image", async (int id, HttpRequest http, ProductCatalogService catalog) =>
{
    string key = await catalog.SetProductImageAsync(id, new ProductImageUpload(http.Body, http.ContentType ?? ""));
    return Results.Ok(new { imageKey = key });
});
// Serves a stored image to a signed-in user who may see products (the desktop keeps a local copy).
api.MapGet("/images/{**key}", async (string key, IProductImageStorage images, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Products.View)) return Results.Forbid();
    if (string.IsNullOrWhiteSpace(key) || key.Contains("..", StringComparison.Ordinal)) return Results.BadRequest(new { code = "InvalidArgument", message = "Invalid image key." });
    var stream = await images.OpenReadAsync(key);
    if (stream is null) return Results.NotFound();
    string contentType = Path.GetExtension(key).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
    return Results.File(stream, contentType);
});
api.MapPost("/products/{id:int}/activate", async (int id, ProductCatalogService catalog) => { await catalog.SetProductActiveAsync(id, true); return Results.NoContent(); });
api.MapPost("/products/{id:int}/deactivate", async (int id, ProductCatalogService catalog) => { await catalog.SetProductActiveAsync(id, false); return Results.NoContent(); });

api.MapGet("/categories", async (AppDbContext db, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Categories.View)) return Results.Forbid();
    return Results.Ok(await db.Categories.AsNoTracking().OrderBy(c => c.Name)
        .Select(c => new { c.Id, c.Name, c.Code, c.IsActive, ProductCount = db.Products.Count(p => p.CategoryId == c.Id) }).ToListAsync());
});
api.MapPost("/categories", async (CategoryRequest request, ProductCatalogService catalog) =>
{
    var category = await catalog.AddCategoryAsync(request.Name ?? "", request.Code);
    return Results.Created($"/api/categories/{category.Id}", new { category.Id, category.Name, category.Code });
});
api.MapPut("/categories/{id:int}", async (int id, CategoryRequest request, ProductCatalogService catalog) =>
{
    await catalog.UpdateCategoryAsync(id, request.Name ?? "", request.Code);
    return Results.NoContent();
});
api.MapPost("/categories/{id:int}/activate", async (int id, ProductCatalogService catalog) => { await catalog.SetCategoryActiveAsync(id, true); return Results.NoContent(); });
api.MapPost("/categories/{id:int}/deactivate", async (int id, ProductCatalogService catalog) => { await catalog.SetCategoryActiveAsync(id, false); return Results.NoContent(); });

api.MapGet("/products/{id:int}/units", async (int id, AppDbContext db, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Products.View)) return Results.Forbid();
    return Results.Ok(await db.ProductUnits.AsNoTracking().Where(u => u.ProductId == id).OrderBy(u => u.ConversionToBase)
        .Select(u => new { u.Id, u.Code, u.NameAr, u.NameEn, u.ConversionToBase, u.IsBase, u.AllowPurchase, u.AllowSale, u.IsActive }).ToListAsync());
});
// The purchasing data of one product (the units screen): its name, base unit, cost (only for a caller who may see costs), manufacturer, usual supplier.
api.MapGet("/products/{id:int}/purchasing", async (int id, AppDbContext db, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Products.View)) return Results.Forbid();
    bool canSeeCost = permissions.HasPermission(PermissionCodes.Inventory.ViewCost);
    var p = await db.Products.AsNoTracking().Where(x => x.Id == id)
        .Select(x => new { x.Name, Unit = x.UnitOfMeasure.ToString(), CostPrice = canSeeCost ? (decimal?)x.CostPrice : null, x.Manufacturer, x.PreferredSupplierId }).FirstOrDefaultAsync();
    return p is null ? Results.NotFound(new { code = "ProductNotFound", message = "The product was not found." }) : Results.Ok(p);
});
api.MapPut("/products/{id:int}/purchasing", async (int id, PurchasingInfoRequest request, ProductCatalogService catalog) =>
{
    await catalog.SavePurchasingInfoAsync(id, request.Manufacturer, request.PreferredSupplierId);
    return Results.NoContent();
});
api.MapPost("/products/{id:int}/units", async (int id, UnitRequest request, ProductCatalogService catalog) =>
{
    var unit = await catalog.AddUnitAsync(id, request.Code ?? "", request.NameAr ?? "", request.NameEn ?? "", request.Factor, request.IsBase, request.AllowPurchase, request.AllowSale);
    return Results.Created($"/api/products/{id}/units", new { unit.Id, unit.Code });
});
api.MapPost("/units/{id:int}/activate", async (int id, ProductCatalogService catalog) => { await catalog.SetUnitActiveAsync(id, true); return Results.NoContent(); });
api.MapPost("/units/{id:int}/deactivate", async (int id, ProductCatalogService catalog) => { await catalog.SetUnitActiveAsync(id, false); return Results.NoContent(); });

// ---- cash shifts ---------------------------------------------------------------------------------------------------
api.MapGet("/shifts/active", (CurrentUserSession session) => Results.Ok(new { session.CashShiftId, session.TerminalId }));
// The shift screens (employee code, expected cash per payment method, difference approval) - ShiftService enforces the rules and the audit.
api.MapGet("/shifts/scope", async (ShiftService service) => Results.Ok(await service.GetScopeAsync()));
api.MapGet("/shifts/branches", async (ShiftService service) => Results.Ok(await service.ListBranchesAsync()));
api.MapGet("/shifts/employee/{code}", async (string code, ShiftService service) => Results.Ok(await service.LookupEmployeeAsync(code)));
api.MapPost("/shifts/start", async (StartShiftRequest request, ShiftService service) => Results.Ok(await service.StartAsync(request.EmployeeCode ?? "", request.OpeningCash)));
api.MapGet("/shifts", async (ShiftService service, string? employeeCode, int? branchId, DateTime? from, DateTime? to, CashShiftStatus? status) =>
    Results.Ok(await service.ListAsync(new ShiftListFilter(employeeCode, branchId, from, to, status))));
api.MapPost("/shifts/{id:int}/approve-difference", async (int id, ShiftService service) => { await service.ApproveDifferenceAsync(id); return Results.NoContent(); });
api.MapGet("/shifts/{id:int}/settlements", async (int id, ShiftService service) => Results.Ok(await service.GetSettlementsAsync(id)));
api.MapGet("/shifts/{id:int}/close-preview", async (int id, ShiftService service) => Results.Ok(await service.GetClosePreviewAsync(id)));
api.MapPost("/shifts/{id:int}/settle", async (int id, SettleShiftRequest request, ShiftService service) =>
    Results.Ok(await service.CloseAsync(id, request.Actuals ?? new Dictionary<PaymentMethod, decimal>(), request.Notes)));
api.MapPost("/shifts/open", async (OpenShiftRequest request, OpenCashShiftService open, CurrentUserSession session, PermissionChecker permissions) =>
{
    permissions.DemandPermission(PermissionCodes.Shifts.Open);
    // Always the signed-in user: a client can never open a shift for somebody else.
    int shiftId = await open.ExecuteAsync(session.UserId ?? throw new UnauthorizedAccessException(), request.TerminalId, request.OpeningFloat);
    return Results.Ok(new { shiftId });
});
api.MapPost("/shifts/{id:int}/close", async (int id, CloseShiftRequest request, CloseCashShiftService close) =>
    Results.Ok(await close.ExecuteAsync(id, request.CountedCash, request.Notes)));

// ---- sales ---------------------------------------------------------------------------------------------------------
var sales = api.MapGroup("/sales");
sales.MapPost("/", async (CreateSaleService create) => Results.Ok(new { saleId = await create.ExecuteAsync() }));
// The products the sale screen lists (active only, no cost price).
sales.MapGet("/pos-products", async (GetProductsService products, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Products.View)) return Results.Forbid();
    return Results.Ok((await products.ExecuteAsync()).Where(p => p.IsActive)
        .Select(p => new PosProduct(p.Id, p.Code, p.Name, p.Barcode, p.Price, p.CategoryId, p.ImageKey, p.IsActive)).ToList());
});
sales.MapPut("/{id:int}/items/{productId:int}", async (int id, int productId, QuantityRequest request, SaleCartService cart) =>
{
    await cart.ChangeItemQuantityAsync(id, productId, request.Quantity);
    return Results.NoContent();
});
sales.MapDelete("/{id:int}/items/{productId:int}", async (int id, int productId, SaleCartService cart) => { await cart.RemoveItemAsync(id, productId); return Results.NoContent(); });
sales.MapDelete("/{id:int}/items", async (int id, SaleCartService cart) => { await cart.ClearItemsAsync(id); return Results.NoContent(); });
sales.MapPost("/{id:int}/tax", async (int id, SaleAdjustmentService adjustments) => { await adjustments.ApplyConfiguredTaxAsync(id); return Results.NoContent(); });
sales.MapGet("/{id:int}", async (int id, GetSaleDetailsService details, PermissionChecker permissions) =>
{
    permissions.DemandPermission(PermissionCodes.Sales.ViewDetails);
    return Results.Ok(await details.ExecuteAsync(id));
});
sales.MapPost("/{id:int}/items", async (int id, AddItemRequest request, AddProductToSaleService add) =>
{
    await add.ExecuteAsync(id, request.Barcode ?? "", request.Quantity);
    return Results.NoContent();
});
sales.MapPost("/{id:int}/payments", async (int id, PaymentRequest request, RegisterPaymentService pay) =>
{
    await pay.ExecuteAsync(id, request.Amount, request.Method, request.WalletProvider);
    return Results.NoContent();
});
sales.MapPost("/{id:int}/split-payment", async (int id, SplitPaymentRequest request, RegisterPaymentService pay) =>
{
    await pay.ExecuteSplitPaymentAsync(id, request.FirstAmount, request.FirstMethod, request.SecondAmount, request.SecondMethod,
        request.FirstWalletProvider, request.SecondWalletProvider);
    return Results.NoContent();
});
sales.MapPost("/{id:int}/complete", async (int id, CompleteSaleService complete) => { await complete.ExecuteAsync(id); return Results.NoContent(); });
sales.MapPost("/{id:int}/cancel", async (int id, CancelSaleService cancel) => { await cancel.ExecuteAsync(id); return Results.NoContent(); });

// ---- purchasing (permissions, transactions, audit and the approval flow live in PurchaseOrderService) -----------------
var purchases = api.MapGroup("/purchases");
purchases.MapGet("/suppliers", async (PurchaseOrderService service, string? term) => Results.Ok(await service.SearchSuppliersAsync(term)));
purchases.MapGet("/creator-context", async (PurchaseOrderService service) => Results.Ok(await service.GetCreatorContextAsync()));
purchases.MapGet("/find-product", async (PurchaseOrderService service, string code) => Results.Ok(await service.FindProductAsync(code)));
purchases.MapGet("/", async (PurchaseOrderService service, string? search, int? supplierId, int? branchId, PurchaseStatus? status, int? createdByUserId) =>
    Results.Ok(await service.ListAsync(new PurchaseOrderFilter(supplierId, branchId, status, search, createdByUserId))));
purchases.MapGet("/{id:int}", async (int id, PurchaseOrderService service) => Results.Ok(await service.GetDetailsAsync(id)));
purchases.MapGet("/{id:int}/analysis", async (int id, PurchaseAnalysisService analysis, int? days) => Results.Ok(await analysis.AnalyzeAsync(id, Math.Clamp(days ?? 90, 1, 365))));
// The answer carries Success and the per-field Errors, as the service returns them, so a client can show each message at its field.
purchases.MapPost("/", async (CreatePurchaseOrderRequest request, PurchaseOrderService service) => Results.Ok(await service.CreateAsync(request)));
purchases.MapPut("/{id:int}/items/{itemId:int}", async (int id, int itemId, QuantityRequest request, PurchaseOrderService service) =>
{
    await service.UpdateItemQuantityAsync(id, itemId, request.Quantity);
    return Results.NoContent();
});
purchases.MapDelete("/{id:int}/items/{itemId:int}", async (int id, int itemId, PurchaseOrderService service) => { await service.RemoveItemAsync(id, itemId); return Results.NoContent(); });
purchases.MapPost("/{id:int}/approve", async (int id, PurchaseOrderService service) => { await service.ApproveAsync(id); return Results.NoContent(); });
purchases.MapPost("/{id:int}/reject", async (int id, RejectRequest request, PurchaseOrderService service) => { await service.RejectAsync(id, request.Reason); return Results.NoContent(); });
purchases.MapPost("/{id:int}/cancel", async (int id, PurchaseOrderService service) => { await service.CancelAsync(id); return Results.NoContent(); });
purchases.MapPost("/{id:int}/receive", async (int id, ReceivePurchaseRequest? request, PurchaseOrderService service) => { await service.ReceiveAsync(id, request?.Batches); return Results.NoContent(); });

// ---- sale returns (window, quantities, refund limits, drawer cash, supervisor approval and idempotency live in SaleReturnService) ----
var returns = api.MapGroup("/returns");
returns.MapGet("/context", async (SaleReturnService service) => Results.Ok(await service.GetContextAsync()));
returns.MapGet("/lookup/{saleId:int}", async (int saleId, SaleReturnService service) => Results.Ok(await service.FindSaleAsync(saleId)));
returns.MapPost("/", async (CreateReturnRequest request, SaleReturnService service) =>
{
    // The client creates OperationId once per return and repeats it when it retries: the same id never returns the goods twice.
    if (request.OperationId == Guid.Empty)
        return Results.BadRequest(new { code = "OperationIdRequired", message = "OperationId is required." });

    var lines = (request.Lines ?? new List<ReturnLineRequest>()).Select(l => new ReturnLineCommand(l.SaleItemId, l.Quantity, l.Condition)).ToList();
    var supervisor = request.SupervisorUserName is null ? null : new SupervisorCredentials(request.SupervisorUserName, request.SupervisorPassword ?? "");
    var result = await service.ExecuteAsync(new SaleReturnCommand(request.SaleId, request.Reason ?? "", lines, request.RefundMethod,
        request.ExternalReference, request.OperationId, supervisor));
    return result.AlreadyProcessed ? Results.Ok(result) : Results.Created($"/api/returns/{result.ReturnId}", result);
});

// ---- reports and the lists behind the inventory screens ------------------------------------------------------------
api.MapGet("/reports/overview", ReportsEndpoint.Overview);
api.MapGet("/reports/product-analysis/branches", ReportsEndpoint.AnalysisBranches);
api.MapGet("/reports/product-analysis/data", ReportsEndpoint.ProductAnalysisData);

// The product list of the products screen: every product with its category and (for a caller who may see them) balance and cost.
api.MapGet("/products/catalog", async (AppDbContext db, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Products.View)) return Results.Forbid();
    bool canSeeCost = permissions.HasPermission(PermissionCodes.Inventory.ViewCost);
    bool canSeeStock = permissions.HasPermission(PermissionCodes.Inventory.ViewBalances);
    var rows = await (from p in db.Products.AsNoTracking()
                      join c in db.Categories.AsNoTracking() on p.CategoryId equals c.Id
                      join b in db.StockBalances.AsNoTracking() on p.Id equals b.ProductId into balances
                      from balance in balances.DefaultIfEmpty()
                      orderby p.Name
                      select new
                      {
                          p.Id, p.Code, p.Name, p.Barcode, p.Price, p.MinStock, Unit = p.UnitOfMeasure.ToString(), Category = c.Name, p.CategoryId, p.ImageKey, p.IsActive,
                          CostPrice = canSeeCost ? (decimal?)p.CostPrice : null,
                          Quantity = canSeeStock ? (decimal?)(balance == null ? 0m : balance.Quantity) : null
                      }).Take(5000).ToListAsync();
    return Results.Ok(rows);
});

// Every product with its balance, for the inventory and low-stock screens (the cost only for a caller who may see costs).
api.MapGet("/inventory/balances", async (AppDbContext db, PermissionChecker permissions, bool? lowOnly) =>
{
    if (!permissions.HasPermission(PermissionCodes.Inventory.ViewBalances)) return Results.Forbid();
    bool canSeeCost = permissions.HasPermission(PermissionCodes.Inventory.ViewCost);
    var rows = await (from p in db.Products.AsNoTracking()
                      join b in db.StockBalances.AsNoTracking() on p.Id equals b.ProductId into balances
                      from balance in balances.DefaultIfEmpty()
                      let quantity = balance == null ? 0m : balance.Quantity
                      where lowOnly != true || quantity <= p.MinStock
                      orderby p.Name
                      select new
                      {
                          p.Id, p.Code, p.Name, p.Barcode, Quantity = quantity, p.MinStock, Unit = p.UnitOfMeasure.ToString(),
                          CostPrice = canSeeCost ? (decimal?)p.CostPrice : null
                      }).Take(5000).ToListAsync();
    return Results.Ok(rows);
});

// The latest stock movements with the product and user names (the paged /inventory/movements stays for clients that need raw ids).
api.MapGet("/inventory/movement-history", async (AppDbContext db, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Inventory.ViewMovements)) return Results.Forbid();
    var rows = await (from m in db.StockMovements.AsNoTracking()
                      join p in db.Products.AsNoTracking() on m.ProductId equals p.Id
                      join u in db.Users.AsNoTracking() on m.CreatedByUserId equals u.Id into users
                      from user in users.DefaultIfEmpty()
                      orderby m.CreatedAtUtc descending
                      select new
                      {
                          m.CreatedAtUtc, Product = p.Name, Type = m.Type.ToString(), m.QuantityChange, m.ReferenceType, m.ReferenceId, m.Reason,
                          By = user == null ? "" : user.DisplayName
                      }).Take(5000).ToListAsync();
    return Results.Ok(rows);
});

// ---- suppliers -----------------------------------------------------------------------------------------------------
var suppliers = api.MapGroup("/suppliers");
suppliers.MapGet("/", async (AppDbContext db, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Suppliers.View)) return Results.Forbid();
    return Results.Ok(await db.Suppliers.AsNoTracking().OrderBy(x => x.Name)
        .Select(x => new { x.Id, x.Code, x.Name, x.Phone, x.TaxNumber, x.Address, x.IsActive }).ToListAsync());
});
suppliers.MapPost("/", async (SupplierRequest request, SupplierService service) =>
{
    var supplier = new Supplier(request.Name ?? "", request.Phone, request.TaxNumber);
    supplier.SetAddress(request.Address);
    if (!string.IsNullOrWhiteSpace(request.Code)) supplier.SetCode(request.Code);
    await service.AddSupplierAsync(supplier);
    return Results.Created($"/api/suppliers/{supplier.Id}", new { supplier.Id, supplier.Code, supplier.Name });
});
suppliers.MapPut("/{id:int}", async (int id, SupplierRequest request, SupplierService service) =>
{
    var supplier = await service.UpdateSupplierAsync(id, request.Name ?? "", request.Phone, request.TaxNumber, request.Address);
    return Results.Ok(new { supplier.Id, supplier.Code, supplier.Name });
});
suppliers.MapPost("/{id:int}/activate", async (int id, SupplierService service) => { await service.SetSupplierActiveAsync(id, true); return Results.NoContent(); });
suppliers.MapPost("/{id:int}/deactivate", async (int id, SupplierService service) => { await service.SetSupplierActiveAsync(id, false); return Results.NoContent(); });
suppliers.MapDelete("/{id:int}", async (int id, SupplierService service) => { await service.DeleteSupplierAsync(id); return Results.NoContent(); });

// ---- roles and their permissions (who may manage which role, and which permission may be granted, is enforced by the service) ----
var roles = api.MapGroup("/roles");
roles.MapGet("/", async (RolePermissionManagementService service) => Results.Ok(await service.GetManageableRolesAsync()));
roles.MapGet("/{id:int}/permissions", async (int id, RolePermissionManagementService service) => Results.Ok(await service.GetRolePermissionsAsync(id)));
roles.MapPut("/{id:int}/permissions/{permissionId:int}", async (int id, int permissionId, RolePermissionRequest request, RolePermissionManagementService service) =>
{
    await service.SetPermissionAsync(id, permissionId, request.Granted);
    return Results.NoContent();
});

// ---- stock counts (who may count and approve, the frozen snapshot, the stock adjustment and the audit live in StockCountService) -----
var stockCounts = api.MapGroup("/stock-counts");
stockCounts.MapGet("/branches", async (StockCountService service) => Results.Ok(await service.ListBranchesAsync()));
stockCounts.MapGet("/", async (StockCountService service, int? branchId) => Results.Ok(await service.ListAsync(new StockCountFilter(branchId, null))));
stockCounts.MapPost("/", async (StartCountRequest request, StockCountService service) => Results.Ok(await service.StartAsync(request.Notes)));
stockCounts.MapGet("/{id:int}", async (int id, StockCountService service) => Results.Ok(await service.GetAsync(id)));
stockCounts.MapPut("/{id:int}/entries", async (int id, List<StockCountEntry> entries, StockCountService service) =>
{
    await service.SaveEntriesAsync(id, entries);
    return Results.NoContent();
});
stockCounts.MapPost("/{id:int}/approve", async (int id, ApproveCountRequest request, StockCountService service) =>
    Results.Ok(await service.ApproveAsync(id, request.Entries)));
stockCounts.MapPost("/{id:int}/cancel", async (int id, StockCountService service) => { await service.CancelAsync(id); return Results.NoContent(); });

// ---- login accounts (rank rules, own-account rules, password strength and audit live in UserAccountManagementService) ----------
var accounts = api.MapGroup("/accounts");
accounts.MapGet("/", async (UserAccountManagementService service, string? query) => Results.Ok(await service.ListAsync(query)));
accounts.MapGet("/assignable-roles", async (UserAccountManagementService service) => Results.Ok(await service.GetAssignableRolesAsync()));
accounts.MapGet("/employee/{code}", async (string code, UserAccountManagementService service) => Results.Ok(await service.LookupEmployeeAsync(code)));
accounts.MapGet("/{id:int}", async (int id, UserAccountManagementService service) => Results.Ok(await service.GetDetailsAsync(id)));
// Personal permission settings of one account (grant / deny / follow the roles), with reasons and the rank and audit rules of the service.
accounts.MapGet("/{id:int}/access", async (int id, PermissionOverrideService service) => Results.Ok(await service.GetAsync(id)));
accounts.MapPut("/{id:int}/access", async (int id, SaveAccessRequest request, PermissionOverrideService service) =>
    Results.Ok(new { saved = await service.SaveAsync(id, request.Changes ?? new List<PermissionOverrideChange>()) }));
accounts.MapPost("/", async (CreateAccountCommand command, UserAccountManagementService service) =>
{
    int id = await service.CreateAccountAsync(command);
    return Results.Created($"/api/accounts/{id}", new { id });
});
accounts.MapPut("/{id:int}", async (int id, UpdateAccountRequest request, UserAccountManagementService service) =>
{
    await service.UpdateAccountAsync(new UpdateAccountCommand(id, request.UserName ?? "", request.RoleName ?? "", request.IsActive));
    return Results.NoContent();
});
accounts.MapPost("/{id:int}/reset-password", async (int id, ResetPasswordRequest request, UserAccountManagementService service) =>
{
    await service.ResetPasswordAsync(id, request.NewPassword ?? "");
    return Results.NoContent();
});
accounts.MapDelete("/{id:int}", async (int id, UserAccountManagementService service) => { await service.DeleteAccountAsync(id); return Results.NoContent(); });

// ---- employees (validation, unique codes, optional login account, permissions and audit live in EmployeeService) ----------
var employees = api.MapGroup("/employees");
employees.MapGet("/", async (EmployeeService service) => Results.Ok(await service.ListAsync()));
employees.MapGet("/branches", async (EmployeeService service) => Results.Ok(await service.GetBranchesAsync()));
employees.MapGet("/departments", async (EmployeeService service) => Results.Ok(await service.GetDepartmentsAsync()));
employees.MapGet("/{code}", async (string code, EmployeeService service) =>
{
    var e = await service.GetByCodeAsync(code);
    return e is null
        ? Results.NotFound(new { code = "EmployeeNotFound", message = "The employee was not found." })
        : Results.Ok(new { e.Code, e.FullName, e.Phone, e.Email, e.JobTitle, e.BranchId, e.DepartmentId, e.HireDate, e.PhotoKey, e.IsActive });
});
// The answer carries Success and the per-field Errors, as the service returns them, so the form can show each message at its field.
employees.MapPost("/", async (CreateEmployeeRequest request, EmployeeService service) => Results.Ok(await service.CreateAsync(request)));
employees.MapPut("/{code}", async (string code, CreateEmployeeRequest request, EmployeeService service) => Results.Ok(await service.UpdateAsync(code, request)));
// Photos: the raw image is the request body; the answer is the key to put in the employee. A form that fails afterwards deletes the photo again.
employees.MapPost("/photo", async (HttpRequest http, EmployeePhotoStorage photos, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Employees.Create) && !permissions.HasPermission(PermissionCodes.Employees.Edit)) return Results.Forbid();
    return Results.Ok(new { photoKey = await photos.SaveAsync(http.Body, http.ContentType ?? "") });
});
employees.MapDelete("/photo/{key}", (string key, EmployeePhotoStorage photos, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Employees.Create) && !permissions.HasPermission(PermissionCodes.Employees.Edit)) return Results.Forbid();
    photos.Delete(key);
    return Results.NoContent();
});
employees.MapGet("/photo/{key}", (string key, EmployeePhotoStorage photos, PermissionChecker permissions) =>
{
    if (!permissions.HasPermission(PermissionCodes.Employees.View)) return Results.Forbid();
    var stream = photos.Open(key);
    if (stream is null) return Results.NotFound();
    string contentType = Path.GetExtension(key).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
    return Results.File(stream, contentType);
});
employees.MapPost("/{code}/activate", async (string code, EmployeeService service) => { await service.SetActiveAsync(code, true); return Results.NoContent(); });
employees.MapPost("/{code}/deactivate", async (string code, EmployeeService service) => { await service.SetActiveAsync(code, false); return Results.NoContent(); });

// ---- settings (tax and the cashier discount limit; changing them needs Settings.Manage) ---------------------------------
var settings = api.MapGroup("/settings");
settings.MapGet("/", async (SettingsService service) =>
{
    var s = await service.GetAsync();
    return Results.Ok(new { s.TaxEnabled, s.TaxName, s.TaxRate, s.TaxIncluded, s.MaxCashierDiscountPercent });
});
settings.MapPut("/tax", async (TaxSettingsRequest request, SettingsService service) =>
{
    await service.ConfigureTaxAsync(request.Enabled, request.Name ?? "", request.Rate, request.Included);
    return Results.NoContent();
});
settings.MapGet("/receipt", async (ReceiptTemplateService service) => Results.Ok((await service.GetAsync()).ToValues()));
settings.MapPut("/receipt", async (UniversalPOS.Domain.Entities.Settings.ReceiptTemplateValues values, ReceiptTemplateService service) =>
{
    await service.SaveAsync(values);
    return Results.NoContent();
});
settings.MapPut("/discount-limit", async (DiscountLimitRequest request, SettingsService service) =>
{
    await service.ConfigureDiscountLimitAsync(request.MaxCashierPercent);
    return Results.NoContent();
});

app.Run();

static (int Skip, int Take) Paging(int? page, int? pageSize)
{
    int size = Math.Clamp(pageSize ?? 50, 1, 200);
    int number = Math.Max(page ?? 1, 1);
    return ((number - 1) * size, size);
}

public sealed record CreateProductRequest(string Name, decimal Price, string Barcode, int CategoryId, string? Unit, string? Code, decimal CostPrice, decimal MinStock, decimal OpeningQuantity);
public sealed record CategoryRequest(string? Name, string? Code);
public sealed record UnitRequest(string? Code, string? NameAr, string? NameEn, decimal Factor, bool IsBase, bool AllowPurchase = true, bool AllowSale = true);
public sealed record OpenShiftRequest(int TerminalId, decimal OpeningFloat);
public sealed record CloseShiftRequest(decimal CountedCash, string? Notes);
public sealed record AddItemRequest(string? Barcode, decimal Quantity);
public sealed record PaymentRequest(decimal Amount, PaymentMethod Method, string? WalletProvider);
public sealed record SplitPaymentRequest(decimal FirstAmount, PaymentMethod FirstMethod, decimal SecondAmount, PaymentMethod SecondMethod, string? FirstWalletProvider, string? SecondWalletProvider);
public sealed record ReturnLineRequest(int SaleItemId, decimal Quantity, ReturnItemCondition Condition);
public sealed record CreateReturnRequest(int SaleId, string? Reason, List<ReturnLineRequest>? Lines, PaymentMethod? RefundMethod, string? ExternalReference,
    Guid OperationId, string? SupervisorUserName, string? SupervisorPassword);
public sealed record SupplierRequest(string? Name, string? Phone, string? TaxNumber, string? Address, string? Code);
public sealed record TaxSettingsRequest(bool Enabled, string? Name, decimal Rate, bool Included);
public sealed record DiscountLimitRequest(decimal MaxCashierPercent);
public sealed record SaveAccessRequest(List<PermissionOverrideChange>? Changes);
public sealed record StartShiftRequest(string? EmployeeCode, decimal OpeningCash);
public sealed record SettleShiftRequest(Dictionary<PaymentMethod, decimal>? Actuals, string? Notes);
public sealed record QuantityRequest(decimal Quantity);
public sealed record ReceivePurchaseRequest(List<ReceivedBatchLine>? Batches);
public sealed record PurchasingInfoRequest(string? Manufacturer, int? PreferredSupplierId);
public sealed record StartCountRequest(string? Notes);
public sealed record ApproveCountRequest(List<StockCountEntry>? Entries);
public sealed record UpdateAccountRequest(string? UserName, string? RoleName, bool IsActive);
public sealed record ResetPasswordRequest(string? NewPassword);
public sealed record RolePermissionRequest(bool Granted);
public sealed record RejectRequest(string? Reason);
public sealed record LoginRequest(string? UserName, string? Password);
public sealed record LoginResponse(string Token, DateTime ExpiresAtUtc, string UserName, string DisplayName, string[] Roles);

public partial class Program { }
