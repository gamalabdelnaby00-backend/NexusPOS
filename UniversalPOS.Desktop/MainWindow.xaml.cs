using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Employees;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.Pages;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Infrastructure.Data;
using UniversalPOS.Infrastructure.Security;

namespace UniversalPOS.Desktop
{
    /// <summary>
    /// Application shell: a fixed sidebar and header, with the screens swapping inside the content area.
    /// Cashier-facing flows (sales, returns) and the role / account editors keep opening as dialogs on top of it.
    /// </summary>
    public partial class MainWindow : Window
    {
        private sealed record NavItem(string Key, string Icon, string Arabic, string English, bool Extra = false);

        private static readonly NavItem[] NavItems =
        {
            new("Home", "Home", "الرئيسية", "Home"),
            new("Employees", "People", "الموظفين", "Employees"),
            new("Products", "Box", "المنتجات", "Products"),
            new("Purchases", "Cart", "المشتريات", "Purchases"),
            new("Sales", "Receipt", "المبيعات", "Sales"),
            new("Reports", "Chart", "التقارير", "Reports"),
            new("Settings", "Settings", "الإعدادات", "Settings"),
            new("Suppliers", "Truck", "الموردين", "Suppliers", true),
            new("SupplierAccounts", "Truck", "حسابات الموردين", "Supplier accounts", true),
            new("Inventory", "Inventory", "المخزون", "Inventory", true),
            new("InventoryCount", "Check", "الجرد", "Inventory count", true),
            new("Batches", "Inventory", "التشغيلات والصلاحية", "Batches & expiry", true),
            new("Expiry", "Bell", "الصلاحية والتنبيهات", "Expiry & alerts", true),
            new("StockMovements", "Swap", "حركات المخزون", "Stock movements", true),
            new("Shifts", "Clock", "الورديات والعهدة", "Shifts & cash", true),
            new("Returns", "Return", "المرتجعات", "Returns", true),
            new("Roles", "Shield", "الأدوار والصلاحيات", "Roles & permissions", true),
            new("Accounts", "Account", "حسابات الدخول", "Login accounts", true),
        };

        /// <summary>The sidebar of a cashier, in this exact order. Only the entries the cashier may open are shown.</summary>
        private static readonly string[] CashierOrder =
        {
            "Sales", "Products", "Purchases", "Inventory", "InventoryCount", "StockMovements", "Shifts", "Returns"
        };

        private readonly CurrentUserSession _session;
        private readonly PermissionChecker _permissionChecker;
        private readonly Dictionary<string, Button> _navButtons = new();
        private string _currentKey = "Home";
        private bool _ready;

        public MainWindow()
        {
            InitializeComponent();
            _session = App.Services.GetRequiredService<CurrentUserSession>();
            _permissionChecker = App.Services.GetRequiredService<PermissionChecker>();
            Loaded += MainWindow_Loaded;
        }

        private bool IsAdmin => _session.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase);
        private bool IsCashier => _session.Roles.Contains("Cashier", StringComparer.OrdinalIgnoreCase);
        /// <summary>A user whose only role is Cashier gets the cashier sidebar. Admin, Manager and Accountant keep the menu their permissions give.</summary>
        private bool CashierLayout => _session.Roles.Count > 0 && _session.Roles.All(r => string.Equals(r, "Cashier", StringComparison.OrdinalIgnoreCase));
        private static string T(string arabic, string english) => UiKit.T(arabic, english);

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_session.IsAuthenticated)
            {
                MessageBox.Show(AppLanguage.R("Main_PleaseSignInFirst"), AppLanguage.R("Main_SignIn"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
                return;
            }

            _ready = true;
            BuildChrome();

            if (CashierLayout)
            {
                // Sales is the first screen of a cashier; the home page stays behind it as the background.
                ShowPage("Home");
                _currentKey = "Sales";
                HighlightNav();
                Navigate("Sales");
            }
            else
            {
                Navigate("Home");
            }

            // A saved dark preference is applied as soon as the shell is shown.
            if (AppearanceManager.Current.IsDark)
                Dispatcher.BeginInvoke(new Action(() => AppearanceManager.Current.ApplyThemeTo(this)), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>Called by AppearanceManager when the language or the theme changes. The chrome and the current page are rebuilt
        /// with the light palette, then re-coloured for the dark theme once they are laid out.</summary>
        public void ApplyGlobalPreferences(string language, string theme)
        {
            if (!_ready) return;
            BuildChrome();
            ShowPage(_currentKey);
            // Always applied (light too): it restores the window-level colours that a previous dark pass changed.
            Dispatcher.BeginInvoke(new Action(() => AppearanceManager.Current.ApplyThemeTo(this)), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private bool Can(params string[] codes)
        {
            if (!_session.IsAuthenticated) return false;
            if (IsAdmin) return true;
            return codes.Any(code => _permissionChecker.HasPermission(code));
        }

        // Uses the real permission codes (PermissionCodes). Admin passes every check inside Can().
        private bool Allowed(string key) => key switch
        {
            "Home" or "Settings" => true,
            "Employees" => Can(PermissionCodes.Employees.View, PermissionCodes.Users.View),
            // Cashiers only see the low-stock list under "Products", as before.
            "Products" => IsCashier || Can(PermissionCodes.Products.View, PermissionCodes.Categories.View),
            "Purchases" => Can(PermissionCodes.Purchases.View, PermissionCodes.Purchases.Create),
            "Suppliers" => Can(PermissionCodes.Suppliers.View, PermissionCodes.SupplierPayments.View),
            "SupplierAccounts" => Can(PermissionCodes.SupplierBalances.View),
            // Current approved cashier policy: sales and returns are always available to Cashier accounts.
            "Sales" => IsCashier || Can(PermissionCodes.Sales.View, PermissionCodes.Sales.Create),
            "Returns" => IsCashier || Can(PermissionCodes.Returns.View, PermissionCodes.Returns.Create),
            "Reports" => Can(PermissionCodes.Reports.Sales, PermissionCodes.Reports.Payments, PermissionCodes.Reports.Returns,
                PermissionCodes.Reports.Shifts, PermissionCodes.Reports.Inventory, PermissionCodes.Reports.Purchases,
                PermissionCodes.Reports.Profit),
            "Inventory" or "StockMovements" => Can(PermissionCodes.Inventory.ViewBalances, PermissionCodes.Inventory.ViewMovements,
                PermissionCodes.Inventory.CountStock, PermissionCodes.Inventory.AdjustStock),
            "InventoryCount" => Can(PermissionCodes.Inventory.CountStock, PermissionCodes.Inventory.ApproveCount),
            "Batches" => Can(PermissionCodes.Inventory.ViewBalances),
            "Expiry" => Can(PermissionCodes.Inventory.ViewBalances),
            "Shifts" => Can(PermissionCodes.Shifts.ViewOwn, PermissionCodes.Shifts.ViewAll, PermissionCodes.Shifts.Open, PermissionCodes.Shifts.Close),
            "Roles" => Can(PermissionCodes.Roles.View, PermissionCodes.Roles.ManagePermissions),
            "Accounts" => Can(PermissionCodes.Users.View),
            _ => false
        };

        // ------------------------------------------------------------------ chrome (sidebar + header)

        private void BuildChrome()
        {
            var direction = AppLanguage.Direction;
            FlowDirection = direction;
            RootGrid.FlowDirection = direction;      // column 0 (the sidebar) is on the right in Arabic and on the left in English
            ContentRoot.FlowDirection = direction;
            SidebarBorder.FlowDirection = direction;
            Title = "NexusPOS";
            BuildBrand();
            BuildSidebar();
            BuildHeader();
        }

        private void BuildBrand()
        {
            BrandPanel.Children.Clear();
            // The same emblem file that is used for the application icon; it never changes with the language or theme.
            BrandPanel.Children.Add(new Image
            {
                Source = BrandAssets.Emblem, Width = 44, Height = 44, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            });
            BrandPanel.Children.Add(new TextBlock
            {
                Text = "NexusPOS", Foreground = Brushes.White, FontSize = 22, FontWeight = FontWeights.Bold,
                Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            });
        }

        private void BuildSidebar()
        {
            NavPanel.Children.Clear();
            SidebarFooter.Children.Clear();
            _navButtons.Clear();

            bool cashierLayout = CashierLayout;
            IEnumerable<NavItem> items = cashierLayout
                ? CashierOrder.Select(key => NavItems.First(n => n.Key == key))
                : NavItems;

            bool extrasHeaderAdded = false;
            foreach (var item in items)
            {
                if (!Allowed(item.Key)) continue;
                if (!cashierLayout && item.Extra && !extrasHeaderAdded)
                {
                    extrasHeaderAdded = true;
                    NavPanel.Children.Add(new Border { Height = 1, Background = UiKit.B("#1D4575"), Margin = new Thickness(6, 12, 6, 8) });
                    NavPanel.Children.Add(new TextBlock
                    {
                        Text = AppLanguage.R("Main_MoreSections"), Foreground = UiKit.B("#8FB0D8"), FontSize = 11,
                        Margin = new Thickness(10, 0, 0, 6)
                    });
                }
                var button = NavButton(item.Icon, T(item.Arabic, item.English));
                var key = item.Key;
                button.Click += (_, _) => Navigate(key);
                _navButtons[item.Key] = button;
                NavPanel.Children.Add(button);
            }

            var logout = NavButton("Logout", AppLanguage.R("Main_SignOut"), UiKit.B("#F4B6B6"));
            logout.Click += (_, _) => Logout();
            SidebarFooter.Children.Add(new Border { Height = 1, Background = UiKit.B("#1D4575"), Margin = new Thickness(6, 0, 6, 8) });
            SidebarFooter.Children.Add(logout);
            HighlightNav();
        }

        private static Button NavButton(string icon, string text, Brush? foreground = null)
        {
            var button = new Button
            {
                Style = (Style)System.Windows.Application.Current.FindResource("ShellNavButton"),
                Height = 42, Margin = new Thickness(0, 1, 0, 1)
            };
            if (foreground is not null) button.Foreground = foreground;
            var iconPath = UiKit.Icon(icon, 20, Brushes.White);
            // The icon follows the button's foreground, so the selected / hover colours apply to it too.
            iconPath.SetBinding(Shape.FillProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(iconPath);
            panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 14 });
            button.Content = panel;
            return button;
        }

        private void HighlightNav()
        {
            foreach (var (key, button) in _navButtons)
                button.Tag = key == _currentKey ? "Selected" : null;
        }

        private void BuildHeader()
        {
            var grid = new Grid();
            var user = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };

            var avatar = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Background = UiKit.B("#0A74F0"),
                Child = new Viewbox { Margin = new Thickness(8), Child = UiKit.Icon("Account", 26, Brushes.White) }
            };
            var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = _session.DisplayName ?? string.Empty, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
            texts.Children.Add(new TextBlock { Text = string.Join(" / ", _session.Roles), FontSize = 12, Foreground = UiKit.Muted, Margin = new Thickness(0, 2, 0, 0) });

            var bell = new Button
            {
                Style = (Style)System.Windows.Application.Current.FindResource("ShellButton"), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
                Width = 40, Height = 40, Padding = new Thickness(0), Margin = new Thickness(22, 0, 0, 0),
                ToolTip = AppLanguage.R("Main_LowStockItems"), Content = UiKit.Icon("Bell", 22, UiKit.B("#0A74F0"))
            };
            bell.Click += (_, _) => { if (Allowed("Inventory") || IsCashier) ShowSection("LowStock", AppLanguage.R("Main_LowStockProducts")); };

            user.Children.Add(avatar); user.Children.Add(texts); user.Children.Add(bell);
            grid.Children.Add(user);

            // Language switch, same choices as the sign-in screen; the preference is saved and shared by both.
            var language = BuildLanguageSwitch();
            var theme = BuildThemeSwitch();
            theme.Margin = new Thickness(0, 0, 10, 0);
            var switches = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            switches.Children.Add(theme);
            switches.Children.Add(language);
            grid.Children.Add(switches);

            HeaderBorder.Child = grid;
        }

        /// <summary>Light / Dark switch next to the language selector. The label is localized and shows the mode a click switches to.</summary>
        private FrameworkElement BuildThemeSwitch()
        {
            bool dark = AppearanceManager.Current.IsDark;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(UiKit.Icon(dark ? "Sun" : "Moon", 20, UiKit.B("#0B5FCC")));
            content.Children.Add(new TextBlock
            {
                Text = AppLanguage.R(dark ? "Main_ThemeToLight" : "Main_ThemeToDark"), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink
            });
            var button = new Button
            {
                Style = (Style)System.Windows.Application.Current.FindResource("ShellButton"), Background = Brushes.White, BorderBrush = UiKit.B("#D3E2F5"),
                Foreground = UiKit.Ink, Height = 40, Padding = new Thickness(12, 0, 12, 0),
                ToolTip = AppLanguage.R("Main_ChangeTheme"), Content = content
            };
            button.Click += (_, _) => AppearanceManager.Current.SetTheme(dark ? "Light" : "Dark");   // saved, then every open window is refreshed
            return button;
        }

        private FrameworkElement BuildLanguageSwitch()
        {
            bool arabic = AppLanguage.IsArabic;
            var host = new Grid();

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(UiKit.Icon("Globe", 20, UiKit.B("#0B5FCC")));
            content.Children.Add(new TextBlock
            {
                Text = arabic ? "العربية" : "English", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink
            });
            content.Children.Add(UiKit.Icon("ChevronDown", 16, UiKit.Muted));

            var button = new Button
            {
                Style = (Style)System.Windows.Application.Current.FindResource("ShellButton"), Background = Brushes.White, BorderBrush = UiKit.B("#D3E2F5"),
                Foreground = UiKit.Ink, Height = 40, Padding = new Thickness(12, 0, 12, 0),
                ToolTip = AppLanguage.R("Main_ChangeLanguage"), Content = content
            };

            var popup = new Popup
            {
                PlacementTarget = button, Placement = PlacementMode.Bottom, StaysOpen = false,
                AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade
            };
            var menu = new StackPanel { FlowDirection = AppLanguage.Direction };
            menu.Children.Add(LanguageOption("العربية", "ar", arabic, popup));
            menu.Children.Add(LanguageOption("English", "en", !arabic, popup));
            popup.Child = new Border
            {
                MinWidth = 180, Margin = new Thickness(8, 6, 8, 14), Background = Brushes.White, BorderBrush = UiKit.B("#D3E2F5"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Child = menu,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.16, Color = Color.FromRgb(0x0B, 0x2A, 0x4F) }
            };

            button.Click += (_, _) => popup.IsOpen = !popup.IsOpen;
            host.Children.Add(button);
            host.Children.Add(popup);
            return host;
        }

        private static Button LanguageOption(string text, string code, bool selected, Popup popup)
        {
            var row = new Grid { MinWidth = 150 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var check = UiKit.Icon("Check", 18, UiKit.Blue);
            check.Visibility = selected ? Visibility.Visible : Visibility.Hidden;   // selected == the language that is actually active
            check.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(check);
            var label = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            var option = new Button
            {
                Style = (Style)System.Windows.Application.Current.FindResource("ShellButton"),
                Background = selected ? UiKit.B("#E6F0FD") : Brushes.White, BorderBrush = Brushes.Transparent,
                Foreground = UiKit.Ink, Height = 40, Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(12, 0, 12, 0), Content = row
            };
            option.Click += (_, _) =>
            {
                popup.IsOpen = false;
                AppearanceManager.Current.SetLanguage(code);   // saved, then every open window (this one included) is refreshed
            };
            return option;
        }

        // ------------------------------------------------------------------ navigation

        private void Navigate(string key)
        {
            if (!Allowed(key)) { ShowDenied(); return; }

            switch (key)
            {
                // Each of these is its own window (not modal, so the main window stays usable) and exists only once.
                case "Sales": OpenSingle("Sales", AppLanguage.R("Main_CouldNotOpenSales"), () => App.Services.GetRequiredService<SalesWindow>()); return;
                case "InventoryCount": OpenSingle("InventoryCount", AppLanguage.R("Main_CouldNotOpenInventoryCount"), () => new StockCountsWindow()); return;
                case "Returns": OpenSingle("Returns", AppLanguage.R("Main_CouldNotOpenReturns"), () => new SaleReturnWindow()); return;
                case "Roles": OpenRoles(); return;
                case "Accounts": OpenSingle("Accounts", AppLanguage.R("Main_CouldNotOpenLoginAccounts"), () => new AccountsManagementWindow()); return;
            }

            if (IsModuleKey(key)) { OpenModule(key); return; }

            _currentKey = key;
            HighlightNav();
            ShowPage(key);
        }

        // ------------------------------------------------------------------ module windows

        private readonly Dictionary<string, ModuleWindow> _moduleWindows = new();

        /// <summary>Screens that open in their own window. Home and Settings stay inside the main window.</summary>
        private static bool IsModuleKey(string key) => key is "Employees" or "Products" or "Purchases" or "Reports" or "Suppliers"
            or "Inventory" or "StockMovements" or "Shifts" or "LowStock" or "Batches" or "Expiry" or "SupplierAccounts";

        private string ModuleTitle(string key)
        {
            if (key == "LowStock") return AppLanguage.R("Main_LowStockProducts");
            var item = NavItems.First(n => n.Key == key);
            return "NexusPOS - " + T(item.Arabic, item.English);
        }

        private void OpenModule(string key)
        {
            // Never a second copy of the same screen: bring the open one to the front.
            if (_moduleWindows.TryGetValue(key, out var open))
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return;
            }

            OpenDialog(AppLanguage.R("Main_CouldNotOpenScreen"), () =>
            {
                var window = new ModuleWindow(key, () => ModuleTitle(key), scope => BuildModulePage(key, scope)) { Owner = this };
                window.Closed += (_, _) => _moduleWindows.Remove(key);
                _moduleWindows[key] = window;
                window.Show();
            });
        }

        private UIElement BuildModulePage(string key, IServiceScope scope)
        {
            AppDbContext Db() => scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return key switch
            {
                "Employees" => new EmployeesPage(scope.ServiceProvider.GetRequiredService<EmployeeService>(), _permissionChecker),
                "Products" when IsCashier => new InventoryPage(Db(), lowStockOnly: true, title: AppLanguage.R("Main_LowStockProducts_2")),
                "Products" => new ProductsPage(Db()),
                "Purchases" => new PurchasesPage(),
                "Reports" => new ReportsPage(Db()),
                "Suppliers" => Api.ApiMode.IsEnabled
                    ? new SuppliersApiPage(Can(PermissionCodes.Suppliers.Create), Can(PermissionCodes.Suppliers.Edit), Can(PermissionCodes.Suppliers.Deactivate))
                    : new SuppliersPage(Db(), Can(PermissionCodes.Suppliers.Create), Can(PermissionCodes.Suppliers.Edit), Can(PermissionCodes.Suppliers.Deactivate)),
                "Inventory" => new InventoryPage(Db()),
                "StockMovements" => new StockMovementsPage(Db()),
                "Batches" => new BatchesPage(scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Batches.BatchTrackingService>(), scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Batches.BatchReceiptService>(), Can(PermissionCodes.Inventory.ViewCost)),
                "Expiry" => new ExpiryPage(scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Batches.ExpiryReportService>(), scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Settings.SettingsService>(), Can(PermissionCodes.Settings.Manage)),
                "SupplierAccounts" => new SupplierAccountsPage(scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Suppliers.SupplierAccountService>(), scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Suppliers.PurchaseReturnService>()),
                "Shifts" => new ShiftsPage(),
                "LowStock" => new InventoryPage(Db(), lowStockOnly: true, title: AppLanguage.R("Main_LowStockProducts")),
                _ => throw new InvalidOperationException("Unknown module: " + key)
            };
        }

        private readonly Dictionary<string, Window> _singleWindows = new();

        /// <summary>Shows a window next to the main window, once: asking again brings the open one to the front.</summary>
        private void OpenSingle(string key, string errorTitle, Func<Window> create, Action? afterClosed = null)
        {
            if (_singleWindows.TryGetValue(key, out var open))
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return;
            }

            OpenDialog(errorTitle, () =>
            {
                var window = create();
                window.Owner = this;
                window.Closed += (_, _) => { _singleWindows.Remove(key); afterClosed?.Invoke(); };
                _singleWindows[key] = window;
                window.Show();
            });
        }

        private void OpenRoles()
        {
            if (Api.ApiMode.IsEnabled)
            {
                // The server decides who may manage which role; nothing here touches the database.
                OpenSingle("Roles", AppLanguage.R("Main_CouldNotOpenRoles"), () => new RolePermissionsWindow(new Api.ApiRolePermissionGateway()));
                return;
            }

            // The roles screen works on its own DbContext; it lives as long as the window and is released when it closes.
            IServiceScope? scope = null;
            OpenSingle("Roles", AppLanguage.R("Main_CouldNotOpenRoles"), () =>
            {
                scope = App.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                return new RolePermissionsWindow(new Api.DirectRolePermissionGateway(new RolePermissionManagementService(db, _session)));
            }, () => scope?.Dispose());
        }

        private void OpenDialog(string errorTitle, Action open)
        {
            try { open(); }
            catch (Exception ex)
            {
                MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), errorTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>Only the screens that live inside the main window (Home and Settings); every module has its own window.</summary>
        private void ShowPage(string key)
        {
            try
            {
                UIElement page = key switch
                {
                    "Settings" => new SettingsPage(_session, ShowMyPermissions),
                    _ => new HomePage(_session.DisplayName ?? string.Empty, HomeTiles())
                };
                PageHost.Content = page;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Could not open page '{key}': {ex}");
                PageHost.Content = new TextBlock
                {
                    Text = ErrorMessageMapper.ToUserMessage(ex), Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8)
                };
            }
        }

        private void ShowSection(string section, string title) => OpenModule(section == "LowStock" ? "LowStock" : "Inventory");

        private IEnumerable<HomeTile> HomeTiles()
        {
            var descriptions = new Dictionary<string, (string Ar, string En)>
            {
                ["Employees"] = ("بيانات الموظفين وأقسامهم", "Employee records and departments"),
                ["Products"] = ("الأصناف والأسعار والتصنيفات", "Items, prices and categories"),
                ["Purchases"] = ("فواتير الشراء من الموردين", "Purchase invoices from suppliers"),
                ["Sales"] = ("إنشاء الفواتير وإتمام البيع", "Create invoices and complete sales"),
                ["Reports"] = ("ملخصات المبيعات والمشتريات", "Sales and purchase summaries"),
                ["Settings"] = ("اللغة وبيانات حسابك", "Language and your account"),
                ["Suppliers"] = ("بيانات الموردين", "Supplier records"),
                ["SupplierAccounts"] = ("المشتريات والمدفوعات والمرتجعات وكشف حساب كل مورد", "Purchases, payments, returns and each supplier's statement"),
                ["Inventory"] = ("أرصدة المخزون والجرد", "Stock balances and stocktaking"),
                ["StockMovements"] = ("سجل حركات المخزون", "Stock movement history"),
                ["Batches"] = ("تشغيلات الأدوية وتواريخ الصلاحية", "Medicine batches and expiry dates"),
                ["Expiry"] = ("الأدوية القريبة من انتهاء الصلاحية والمنتهية", "Medicines near expiry and expired"),
                ["Shifts"] = ("متابعة النقدية والورديات", "Track cash and shifts"),
                ["Returns"] = ("إدارة مرتجعات البيع", "Manage sales returns"),
                ["Roles"] = ("تحديد صلاحيات كل دور", "Set the permissions of each role"),
                ["Accounts"] = ("إدارة حسابات الدخول", "Manage login accounts"),
            };
            foreach (var item in NavItems)
            {
                if (item.Key == "Home" || !Allowed(item.Key)) continue;
                var key = item.Key;
                var (ar, en) = descriptions.TryGetValue(key, out var d) ? d : ("", "");
                yield return new HomeTile(item.Icon, T(item.Arabic, item.English), T(ar, en), () => Navigate(key));
            }
        }

        private void ShowMyPermissions() =>
            new MyPermissionsWindow(_session) { Owner = this }.ShowDialog();

        private void Logout()
        {
            var result = MessageBox.Show(AppLanguage.R("Main_DoYouWantToSign"), AppLanguage.R("Main_SignOut"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            // Offer to close an open cash shift before leaving. Declining keeps the shift open;
            // it is restored (never duplicated) the next time this user signs in.
            if (_session.CashShiftId is int openShiftId)
            {
                var loc = LocalizationManager.Current;
                var closeAnswer = MessageBox.Show(loc["CloseShiftPrompt"], loc["CloseShiftTitle"], MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (closeAnswer == MessageBoxResult.Cancel) return;
                if (closeAnswer == MessageBoxResult.Yes)
                {
                    var closeWindow = new CloseShiftWindow(
                        App.Services.GetRequiredService<UniversalPOS.Application.CashManagement.CloseCashShiftService>(),
                        _permissionChecker, openShiftId) { Owner = this };
                    if (closeWindow.ShowDialog() != true) return;
                }
            }

            _session.SignOut();
            var loginWindow = App.Services.GetRequiredService<LoginWindow>();
            loginWindow.Show();
            Close();
        }

        private void ShowDenied()
        {
            MessageBox.Show(AppLanguage.R("Main_YouDoNotHavePermission"),
                AppLanguage.R("Main_InsufficientPermissions"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
