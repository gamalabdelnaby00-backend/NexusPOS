using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Windows;
using System.Linq;
using System.Windows.Threading;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.SalesReturns;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Stock;
using UniversalPOS.Desktop.Startup;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Infrastructure.Data;
using UniversalPOS.Infrastructure.Data.Seeding;
using UniversalPOS.Infrastructure.Repositories;

namespace UniversalPOS.Desktop
{
    public partial class App : System.Windows.Application
    {
        public static IServiceProvider Services { get; private set; } = null!;

        // Database initialisation runs once, in the background, while the sign-in window is already visible.
        // Sign-in waits for StartupInitializer.Current.Completion, so seeding cannot race the first login.
        public static Task StartupInitializationTask => StartupInitializer.Current.Completion;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Every window gets the NexusPOS icon (title bar and taskbar), including the sign-in window.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is not Window window) return;
                    BrandAssets.ApplyTo(window);
                    UseEnglishDigits(window);
                }));

            // Digits typed with an Arabic keyboard layout (\u0660-\u0669) are stored and shown as 0-9.
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TextBox), UIElement.PreviewTextInputEvent,
                new System.Windows.Input.TextCompositionEventHandler(NormalizeTypedDigits));

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            AppearanceManager.Current.Load();
            try
            {
                IConfiguration configuration = new ConfigurationBuilder()
                    .SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json",optional: false,
                        reloadOnChange: true).AddUserSecrets<App>().Build();
                // Optional API mode ("Api:BaseUrl"): the screens that were moved to the API use it; the others still use the database.
                Api.ApiMode.Configure(configuration);
                var services = new ServiceCollection();

                // Configuration
                services.AddSingleton<IConfiguration>(configuration);

                // Database
                var configuredConnectionString = configuration.GetConnectionString("NexusPOS");
                if (string.IsNullOrWhiteSpace(configuredConnectionString))
                {
                    // A workstation that only talks to the API needs no database address; a screen that still needs one fails clearly.
                    if (!Api.ApiMode.IsEnabled)
                        throw new InvalidOperationException(
                            "Connection string 'NexusPOS' is missing. Configure it in User Secrets.");
                    configuredConnectionString = "Server=.;Database=NexusPOS_NotConfigured;Trusted_Connection=True;TrustServerCertificate=True;";
                }

                // SQL Server may need longer than the default 15 seconds during startup/login.
                // Preserve the existing server/database/credentials; only extend connection timeout.
                var sqlConnectionBuilder = new SqlConnectionStringBuilder(configuredConnectionString)
                {
                    ConnectTimeout = Math.Max(60, new SqlConnectionStringBuilder(configuredConnectionString).ConnectTimeout)
                };
                // One DbContext per resolved object graph (see ScopePerResolveServiceProvider): the repositories behind a
                // service share a context, so UnitOfWork transactions really cover every change of an operation, while
                // two separate operations never share (or reuse stale) tracked entities.
                services.AddDbContext<AppDbContext>(options =>
                    options.UseSqlServer(sqlConnectionBuilder.ConnectionString, sql => sql.CommandTimeout(60)),
                    contextLifetime: ServiceLifetime.Scoped,
                    optionsLifetime: ServiceLifetime.Singleton);

                // Repositories
                services.AddTransient<ISaleRepository, SaleRepository>();
                services.AddTransient<IProductRepository, ProductRepository>();
                services.AddTransient<IStockRepository, StockRepository>();
                services.AddTransient<IUnitOfWork, UnitOfWork>();
                services.AddTransient<IUserRepository, UserRepository>();
                services.AddTransient<IPosTerminalRepository, PosTerminalRepository>();
                services.AddTransient<ICashShiftRepository, CashShiftRepository>();
                services.AddTransient<ISaleReturnRepository, SaleReturnRepository>();
                services.AddTransient<IAuditLogRepository, AuditLogRepository>();
                services.AddTransient<IEmployeeRepository, EmployeeRepository>();
                services.AddTransient<UniversalPOS.Application.Employees.EmployeeService>();
                services.AddTransient<ISystemSettingsRepository, SystemSettingsRepository>();

                // Current user session
                services.AddSingleton<CurrentUserSession>();
                services.AddSingleton<UniversalPOS.Application.Abstractions.ICurrentBranch, UniversalPOS.Infrastructure.Data.CurrentBranchProvider>();

                // Authentication and security
                services.AddTransient<LoginService>();
                services.AddTransient<UserAccountManagementService>();
                services.AddTransient<IPermissionOverrideRepository, PermissionOverrideRepository>();
                services.AddTransient<PermissionOverrideService>();
                services.AddTransient<PermissionChecker>();
                // Product images are kept under the user's local application data, as before.
                services.AddSingleton<UniversalPOS.Application.Abstractions.Storage.IProductImageStorage>(_ =>
                    new UniversalPOS.Infrastructure.Storage.FileSystemProductImageStorage(System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "ProductImages")));

                // Cash management
                services.AddTransient<OpenCashShiftService>();
                services.AddTransient<CloseCashShiftService>();
                services.AddTransient<RegisterCashMovementService>();
                services.AddTransient<ApproveShiftDifferenceService>();
                services.AddTransient<ActiveShiftService>();

                // Sales
                services.AddTransient<CreateSaleService>();
                services.AddTransient<AddProductToSaleService>();
                services.AddTransient<GetSaleDetailsService>();
                services.AddTransient<RegisterPaymentService>();
                services.AddTransient<CompleteSaleService>();
                services.AddTransient<CancelSaleService>();
                services.AddTransient<SaleAdjustmentService>();
                services.AddTransient<UniversalPOS.Application.Settings.SettingsService>();
                services.AddTransient<IReceiptTemplateRepository, ReceiptTemplateRepository>();
                services.AddTransient<IReceiptContextRepository, ReceiptContextRepository>();
                services.AddTransient<IBatchRepository, BatchRepository>();
                services.AddTransient<UniversalPOS.Application.Batches.BatchTrackingService>();
                services.AddTransient<UniversalPOS.Application.Batches.BatchInventoryService>();
                services.AddTransient<UniversalPOS.Application.Batches.BatchReceiptService>();
                services.AddTransient<IExpiryReportRepository, ExpiryReportRepository>();
                services.AddTransient<UniversalPOS.Application.Batches.ExpiryReportService>();
                services.AddTransient<ISupplierAccountRepository, SupplierAccountRepository>();
                services.AddTransient<IPurchaseReturnRepository, PurchaseReturnRepository>();
                services.AddTransient<UniversalPOS.Application.Suppliers.SupplierAccountService>();
                services.AddTransient<UniversalPOS.Application.Suppliers.PurchaseReturnService>();
                services.AddTransient<UniversalPOS.Application.Settings.ReceiptTemplateService>();

                // Purchase orders (create, approve, receive) and the analysis shown to the approver
                services.AddTransient<IPurchaseOrderRepository, PurchaseOrderRepository>();
                services.AddTransient<UniversalPOS.Application.Purchasing.PurchaseOrderService>();
                services.AddTransient<UniversalPOS.Application.Purchasing.PurchaseAnalysisService>();

                // Shifts: start with the employee code, close with the amount of every payment method
                services.AddTransient<IShiftManagementRepository, ShiftManagementRepository>();
                services.AddTransient<UniversalPOS.Application.CashManagement.ShiftService>();

                // Sale returns: 48 hours, shift of the employee who takes the return, refund per payment method
                services.AddTransient<IReturnManagementRepository, ReturnManagementRepository>();
                services.AddTransient<UniversalPOS.Application.Security.ISupervisorAuthorizer, UniversalPOS.Application.Security.SupervisorAuthorizer>();
                services.AddTransient<UniversalPOS.Application.SalesReturns.SaleReturnService>();

                // Stock counts (frozen snapshot, unit conversion, one-time approval)
                services.AddTransient<IStockCountRepository, StockCountRepository>();
                services.AddTransient<UniversalPOS.Application.Inventory.StockCountService>();

                // Products and inventory
                services.AddTransient<GetProductsService>();
                services.AddTransient<StockService>();

                // Initial data and permissions
                services.AddTransient<PermissionSeeder>();
                services.AddTransient<InitialDataSeeder>();

                // Windows
                services.AddTransient<LoginWindow>();
                services.AddTransient<MainWindow>();
                services.AddTransient<SalesWindow>();

                // Build service provider
                Services = new ScopePerResolveServiceProvider(services.BuildServiceProvider());

                // Start the database work first so it runs while the sign-in window is being created and shown.
                // In API mode the server owns the database (migrations, seeding): the workstation does not touch it at startup.
                if (!Api.ApiMode.IsEnabled)
                    StartupInitializer.Current.Begin(InitializeStartupDataAsync);

                var loginWindow = Services.GetRequiredService<LoginWindow>();
                System.Windows.Application.Current.MainWindow = loginWindow;
                loginWindow.Show();
            }
            catch (Exception ex)
            {
                string reference = AppLog.Error("Application startup failed", ex);
                MessageBox.Show(
                    DatabaseErrorClassifier.ToUserMessage(ex, reference),
                    AppLanguage.R("App_StartupError"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(-1);
            }
        }
        /// <summary>Connect, apply pending migrations and seed once. Errors are NOT swallowed: the initializer records them.</summary>
        private static async Task InitializeStartupDataAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // Opening the connection throws the real SqlException (unreachable server, bad login, missing database),
            // and warms the EF model and connection pool so the first sign-in is quick.
            await db.Database.OpenConnectionAsync();
            await db.Database.CloseConnectionAsync();

            var pending = await db.Database.GetPendingMigrationsAsync();
            if (pending.Any())
            {
                AppLog.Info("Applying pending migrations: " + string.Join(", ", pending));
                await db.Database.MigrateAsync();
            }

            var seeder = scope.ServiceProvider.GetRequiredService<InitialDataSeeder>();
            await seeder.SeedAsync();
        }

        /// <summary>Numbers are drawn with the digits 0-9 in every window (Arabic-Indic digits are never substituted).</summary>
        private static void UseEnglishDigits(Window window)
        {
            System.Windows.Media.NumberSubstitution.SetSubstitution(window, System.Windows.Media.NumberSubstitutionMethod.European);
        }

        private static void NormalizeTypedDigits(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            if (sender is not System.Windows.Controls.TextBox box || string.IsNullOrEmpty(e.Text)) return;

            string converted = UniversalPOS.Application.Suppliers.SupplierValidator.NormalizeDigits(e.Text);
            if (converted == e.Text) return;

            e.Handled = true;
            int start = box.SelectionStart;
            box.SelectedText = converted;                       // replaces the selection, or inserts at the caret
            box.Select(start + converted.Length, 0);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            string reference = AppLog.Error("Unhandled UI exception", e.Exception);
            MessageBox.Show(
                AppLanguage.T(
                    $"حدث خطأ غير متوقع. لم يتم عرض التفاصيل التقنية لحماية بيانات النظام. رقم المرجع: {reference}",
                    $"An unexpected error occurred. Technical details are hidden to protect system data. Reference: {reference}"),
                AppLanguage.R("App_UnexpectedError"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
                System.Diagnostics.Trace.WriteLine("Unhandled application exception: " + exception);
            else
                System.Diagnostics.Trace.WriteLine("Unhandled application exception: " + e.ExceptionObject);
        }

    }

    /// <summary>
    /// Creates a new DI scope for every resolution. All services and repositories of the requested object graph share
    /// one scoped DbContext (so a UnitOfWork transaction covers all of them), and separate resolutions never share
    /// tracked entities. The scope of a resolved Window is disposed when that window closes; the scope of any other resolved object is disposed once that object is no longer reachable.
    /// </summary>
    internal sealed class ScopePerResolveServiceProvider : IServiceProvider
    {
        private sealed class ScopeLease
        {
            private readonly IServiceScope _scope;
            public ScopeLease(IServiceScope scope) => _scope = scope;
            ~ScopeLease() { try { _scope.Dispose(); } catch { /* nothing useful to do while finalizing */ } }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ScopeLease> Leases = new();

        private readonly ServiceProvider _root;
        private readonly IServiceScopeFactory _scopeFactory;

        public ScopePerResolveServiceProvider(ServiceProvider root)
        {
            _root = root;
            _scopeFactory = root.GetRequiredService<IServiceScopeFactory>();
        }

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceScopeFactory)) return _scopeFactory;
            if (serviceType == typeof(IServiceProvider)) return this;

            var scope = _scopeFactory.CreateScope();
            object? resolved;
            try
            {
                resolved = scope.ServiceProvider.GetService(serviceType);
            }
            catch
            {
                scope.Dispose();
                throw;
            }

            // A window owns the scope (and so its DbContext) it was resolved in: release it when the window closes.
            if (resolved is System.Windows.Window window)
            {
                window.Closed += (_, _) => scope.Dispose();
            }
            else if (resolved is not null && !resolved.GetType().IsValueType)
            {
                // Any other object (a service, a DbContext) keeps its scope alive only as long as it is reachable; once nothing
                // refers to it any more the lease is finalized and the scope - and its DbContext and connection - is released.
                try { Leases.Add(resolved, new ScopeLease(scope)); }
                catch (ArgumentException)
                {
                    // The same object was resolved before (a singleton): this scope holds nothing of its own.
                    scope.Dispose();
                }
            }

            return resolved;
        }
    }
}
