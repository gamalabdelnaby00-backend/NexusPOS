using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualBasic;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.DTOs.Sales;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Views
{
    /// <summary>
    /// Cashier sales screen. Products stay hidden until the cashier asks to display them (button, search or category).
    /// Tax and discount are read from the sale itself: they are zero until a manager configures them elsewhere.
    /// </summary>
    public partial class SalesWindow : Window
    {
        private const int ProductsPageSize = 8;

        private sealed record CategoryOption(int Id, string Name);

        private static readonly SolidColorBrush GreenBrush = Frozen(Color.FromRgb(0x2B, 0x9A, 0x57));
        private static readonly SolidColorBrush RedBrush = Frozen(Color.FromRgb(0xD6, 0x45, 0x45));
        private static readonly SolidColorBrush BlueBrush = Frozen(Color.FromRgb(0x0A, 0x74, 0xF0));
        private static readonly SolidColorBrush InkBrush = Frozen(Color.FromRgb(0x12, 0x29, 0x4A));

        // Every access resolves a NEW service graph (its own short-lived DbContext). Services held for the whole life of
        // the window kept tracked entities in memory, so a quantity, tax or payment changed by another service was never
        // seen again: the screen asked for a payment based on stale totals and completion then failed with
        // "Sale must be fully paid". Within one operation, copy the service into a local variable and reuse that local.
        // Database or API, decided once by Api:BaseUrl; the screen does not care which.
        private static Api.ISalesGateway Pos => Api.SalesGateways.Current;

        private readonly List<PosProduct> _allProducts = new();
        private readonly List<CartItemViewModel> _cartItems = new();
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(20) };
        private Dictionary<int, decimal> _stock = new();
        private List<CategoryOption> _categories = new();

        private int? _currentSaleId;
        private int? _lastCompletedSaleId;
        private int? _selectedCategoryId;
        private int _page = 1;
        private PaymentMethod _selectedPaymentMethod = PaymentMethod.Cash;
        private bool _isBusy;
        private bool _ready;
        private bool _syncingCategory;
        private bool _showAllRequested;
        private bool _taxWarningShown;

        public SalesWindow()
        {
            InitializeComponent();
            FlowDirection = LocalizationManager.Current.FlowDirection;

            var currentUser = App.Services.GetRequiredService<CurrentUserSession>();
            CashierNameText.Text = currentUser.DisplayName ?? currentUser.UserName ?? "Unknown user";
            CashierRoleText.Text = string.Join(" / ", currentUser.Roles);


            UpdateClock();
            _clock.Tick += (_, _) => UpdateClock();
            _clock.Start();
            Closed += (_, _) => _clock.Stop();

            SelectPaymentMethod(PaymentMethod.Cash);
            _ready = true;
            RefreshProductView();

            Loaded += SalesWindow_Loaded;
        }

        private static string T(string arabic, string english) => SalesText.T(arabic, english);

        private static SolidColorBrush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void UpdateClock() =>
            DateText.Text = DateTime.Now.ToString("dddd d MMMM yyyy  h:mm tt", CultureInfo.CurrentUICulture);

        // =========================================================
        // INITIALIZATION
        // =========================================================

        private async void SalesWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await RunSafelyAsync(async () =>
            {
                // Restore the user's open shift (or offer to open one) before any sale can be created.
                if (!await ShiftFlow.EnsureOpenShiftAsync())
                {
                    Close();
                    return;
                }

                await LoadProductsAsync();
                await CreateNewSaleAsync();
            });
        }

        /// <summary>Loads active products, their available quantities and the categories. Nothing is displayed yet.</summary>
        private async Task LoadProductsAsync()
        {
            var products = await Pos.GetProductsAsync();
            await Api.ApiImages.PrefetchAsync(products.Select(p => p.ImageKey));   // API mode only: the pictures come from the server once
            _allProducts.Clear();
            _allProducts.AddRange(products.Where(p => p.IsActive));

            _stock = new Dictionary<int, decimal>(await Pos.GetStockAsync());
            _categories = (await Pos.GetCategoriesAsync()).Select(c => new CategoryOption(c.Id, c.Name)).ToList();

            BuildCategoryControls();
            RefreshProductView();
        }

        private async Task CreateNewSaleAsync()
        {
            _currentSaleId = await Pos.CreateSaleAsync();
            ReceiptNumberText.Text = T($"فاتورة رقم {_currentSaleId}", $"Invoice #{_currentSaleId}");
            _cartItems.Clear();
            await RefreshCartAsync();
        }

        private decimal StockOf(int productId) => _stock.TryGetValue(productId, out var quantity) ? quantity : 0m;

        // =========================================================
        // CATEGORIES AND FILTERS
        // =========================================================

        private void BuildCategoryControls()
        {
            _syncingCategory = true;
            SectionComboBox.Items.Clear();
            SectionComboBox.Items.Add(AppLanguage.R("Sales_AllCategories"));
            foreach (var category in _categories) SectionComboBox.Items.Add(category.Name);
            SectionComboBox.SelectedIndex = SelectedCategoryIndex();
            _syncingCategory = false;

            CategoriesPanel.Children.Clear();
            CategoriesPanel.Children.Add(CreateCategoryButton(null, AppLanguage.R("Sales_AllCategories_2")));
            foreach (var category in _categories)
                CategoriesPanel.Children.Add(CreateCategoryButton(category.Id, category.Name));
            UpdateCategoryHighlight();
        }

        private int SelectedCategoryIndex()
        {
            if (_selectedCategoryId is not int id) return 0;
            int index = _categories.FindIndex(c => c.Id == id);
            return index < 0 ? 0 : index + 1;
        }

        private Button CreateCategoryButton(int? categoryId, string text)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            content.Children.Add(new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("SIcon.Category"), Fill = BlueBrush, Width = 18, Height = 18, Stretch = Stretch.Uniform
            });
            content.Children.Add(new TextBlock { Text = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });

            var button = new Button
            {
                Style = (Style)FindResource("RoundButton"), Height = 46, Margin = new Thickness(0, 0, 0, 8),
                HorizontalContentAlignment = HorizontalAlignment.Left, Foreground = InkBrush, Tag = categoryId, Content = content
            };
            button.Click += (_, _) => SelectCategory(categoryId);
            return button;
        }

        private void UpdateCategoryHighlight()
        {
            foreach (var child in CategoriesPanel.Children.OfType<Button>())
            {
                bool selected = (child.Tag as int?) == _selectedCategoryId;
                child.Background = selected ? Frozen(Color.FromRgb(0xDC, 0xEB, 0xFC)) : Brushes.White;
                child.BorderBrush = selected ? BlueBrush : Frozen(Color.FromRgb(0xD6, 0xE0, 0xEC));
            }
        }

        private void SelectCategory(int? categoryId)
        {
            _selectedCategoryId = categoryId;
            if (categoryId is null) _showAllRequested = true;   // choosing "all sections" is an explicit request to display products

            _syncingCategory = true;
            SectionComboBox.SelectedIndex = SelectedCategoryIndex();
            _syncingCategory = false;

            _page = 1;
            UpdateCategoryHighlight();
            RefreshProductView();
        }

        private void SectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _syncingCategory || SectionComboBox.SelectedIndex < 0) return;
            int index = SectionComboBox.SelectedIndex;
            SelectCategory(index <= 0 ? null : _categories[index - 1].Id);
        }

        private void AvailabilityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready) return;
            _page = 1;
            RefreshProductView();
        }

        // =========================================================
        // PRODUCT DISPLAY (only on request) AND SEARCH
        // =========================================================

        private bool ProductsAreVisible =>
            _showAllRequested
            || !string.IsNullOrWhiteSpace(SearchBox.Text)
            || _selectedCategoryId.HasValue
            || AvailabilityComboBox.SelectedIndex > 0;

        private IEnumerable<PosProduct> FilterProducts()
        {
            string query = SearchBox.Text?.Trim() ?? "";
            IEnumerable<PosProduct> result = _allProducts;

            if (_selectedCategoryId is int categoryId)
                result = result.Where(p => p.CategoryId == categoryId);

            int availability = AvailabilityComboBox.SelectedIndex;
            if (availability == 1) result = result.Where(p => StockOf(p.Id) > 0m);
            else if (availability == 2) result = result.Where(p => StockOf(p.Id) <= 0m);

            if (query.Length > 0)
            {
                result = result.Where(p =>
                    p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Code.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Barcode.Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            return result.OrderBy(p => p.Name);
        }

        private void RefreshProductView()
        {
            if (!_ready) return;

            bool visible = ProductsAreVisible;
            ShowProductsButton.Content = visible ? AppLanguage.R("Sales_HideProducts") : AppLanguage.R("Sales_ShowProducts");
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;

            if (!visible)
            {
                ProductsItems.ItemsSource = null;
                ProductsScroll.Visibility = Visibility.Collapsed;
                ProductsEmptyState.Visibility = Visibility.Visible;
                ProductsEmptyText.Text = SalesText.ProductsHidden;
                ProductsCountText.Text = "";
                PagerPanel.Children.Clear();
                return;
            }

            var filtered = FilterProducts().ToList();
            int pages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)ProductsPageSize));
            _page = Math.Min(Math.Max(1, _page), pages);
            ProductsCountText.Text = $"({filtered.Count})";

            if (filtered.Count == 0)
            {
                ProductsItems.ItemsSource = null;
                ProductsScroll.Visibility = Visibility.Collapsed;
                ProductsEmptyState.Visibility = Visibility.Visible;
                ProductsEmptyText.Text = AppLanguage.R("ProductAnalysis_NoMatchingProducts");
                PagerPanel.Children.Clear();
                return;
            }

            // Only the products of the current page are turned into cards (pictures load lazily, 8 at a time).
            var cards = filtered.Skip((_page - 1) * ProductsPageSize).Take(ProductsPageSize).Select(ToCard).ToList();
            ProductsItems.ItemsSource = cards;
            ProductsEmptyState.Visibility = Visibility.Collapsed;
            ProductsScroll.Visibility = Visibility.Visible;
            BuildPager(pages);
        }

        private ProductCardViewModel ToCard(PosProduct product)
        {
            decimal quantity = StockOf(product.Id);
            bool inStock = quantity > 0m;
            return new ProductCardViewModel
            {
                ProductId = product.Id,
                Name = product.Name,
                Code = product.Code,
                Barcode = product.Barcode,
                Price = product.Price,
                Quantity = quantity,
                InStock = inStock,
                StockText = inStock ? T($"متاح: {quantity:0.##}", $"In stock: {quantity:0.##}") : AppLanguage.R("Sales_OutOfStock"),
                StockBrush = inStock ? GreenBrush : RedBrush,
                InStockVisibility = inStock ? Visibility.Visible : Visibility.Collapsed,
                ImageSource = LoadProductImage(product)
            };
        }

        private static ImageSource? LoadProductImage(PosProduct product)
        {
            try
            {
                string? path = null;
                if (!string.IsNullOrWhiteSpace(product.ImageKey))
                {
                    var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "ProductImages");
                    var full = Path.GetFullPath(Path.Combine(root, product.ImageKey.Replace('/', Path.DirectorySeparatorChar)));
                    if (full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                        path = full;
                }
                if (path is null)
                {
                    var bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Images", "Products", $"{product.Id}.png");
                    if (File.Exists(bundled)) path = bundled;
                }
                if (path is null) return null;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 220;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private void BuildPager(int pages)
        {
            PagerPanel.Children.Clear();
            if (pages <= 1) return;

            PagerPanel.Children.Add(PagerButton("«", _page > 1, false, () => GoToPage(1)));
            PagerPanel.Children.Add(PagerButton("‹", _page > 1, false, () => GoToPage(_page - 1)));
            int start = Math.Max(1, Math.Min(_page - 2, pages - 4));
            int end = Math.Min(pages, start + 4);
            for (int number = start; number <= end; number++)
            {
                int target = number;
                PagerPanel.Children.Add(PagerButton(number.ToString(), true, number == _page, () => GoToPage(target)));
            }
            PagerPanel.Children.Add(PagerButton("›", _page < pages, false, () => GoToPage(_page + 1)));
            PagerPanel.Children.Add(PagerButton("»", _page < pages, false, () => GoToPage(pages)));
        }

        private Button PagerButton(string text, bool enabled, bool current, Action onClick)
        {
            var button = new Button
            {
                Style = (Style)FindResource("PagerButton"), Content = text, IsEnabled = enabled,
                Background = current ? BlueBrush : Brushes.White,
                Foreground = current ? Brushes.White : InkBrush,
                BorderBrush = current ? BlueBrush : Frozen(Color.FromRgb(0xD2, 0xE2, 0xF5))
            };
            button.Click += (_, _) => onClick();
            return button;
        }

        private void GoToPage(int page)
        {
            _page = page;
            RefreshProductView();
        }

        private void ShowProducts_Click(object sender, RoutedEventArgs e)
        {
            if (ProductsAreVisible)
            {
                // Hide again: clear the search, the category and the availability filter.
                _showAllRequested = false;
                _selectedCategoryId = null;
                SearchBox.Text = "";
                _syncingCategory = true;
                SectionComboBox.SelectedIndex = 0;
                AvailabilityComboBox.SelectedIndex = 0;
                _syncingCategory = false;
                UpdateCategoryHighlight();
            }
            else
            {
                _showAllRequested = true;
            }

            _page = 1;
            RefreshProductView();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_ready) return;
            _page = 1;
            RefreshProductView();
        }

        /// <summary>Enter adds the exact code / barcode match (barcode scanners send Enter), or the only search result.</summary>
        private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            string query = SearchBox.Text?.Trim() ?? "";
            if (query.Length == 0) return;

            var match = FindProduct(query);
            if (match is null)
            {
                var results = FilterProducts().Take(2).ToList();
                if (results.Count == 1) match = results[0];
            }

            if (match is null)
            {
                MessageBox.Show(AppLanguage.R("Sales_NoProductMatchesThisCode"), AppLanguage.R("Sales_Search"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SearchBox.Clear();
            await AddProductToCartAsync(match);
        }

        private PosProduct? FindProduct(string codeOrBarcode) =>
            _allProducts.FirstOrDefault(p =>
                string.Equals(p.Barcode, codeOrBarcode, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Code, codeOrBarcode, StringComparison.OrdinalIgnoreCase));

        private void ScanBarcode_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        private async void AddManualProduct_Click(object sender, RoutedEventArgs e)
        {
            var input = PromptWindow.Ask(this, AppLanguage.R("Sales_AddProductManually"), AppLanguage.R("Sales_ProductCodeOrBarcode"),
                AppLanguage.R("Sales_EnterTheProductCodeOr"));
            if (input is null) return;

            var match = FindProduct(input.Trim());
            if (match is null)
            {
                MessageBox.Show(AppLanguage.R("Sales_NoProductMatchesThisCode"), AppLanguage.R("Sales_AddProductManually"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            await AddProductToCartAsync(match);
        }

        // =========================================================
        // ADD PRODUCT TO CART
        // =========================================================

        private async void AddProduct_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not ProductCardViewModel card) return;

            var product = _allProducts.FirstOrDefault(p => p.Id == card.ProductId);
            if (product is not null) await AddProductToCartAsync(product);
        }

        private async Task AddProductToCartAsync(PosProduct product)
        {
            decimal available = StockOf(product.Id);
            decimal inCart = _cartItems.Where(i => i.ProductId == product.Id).Sum(i => i.Quantity);

            if (available <= 0m)
            {
                MessageBox.Show(T($"المنتج «{product.Name}» غير متوفر في المخزون.", $"Product '{product.Name}' is out of stock."), AppLanguage.R("Sales_Stock"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (inCart + 1m > available)
            {
                MessageBox.Show(T($"الكمية المتاحة من «{product.Name}» هي {available:0.##} فقط، وقد أضفتها كلها إلى الفاتورة.", $"Only {available:0.##} of '{product.Name}' are available, and all of them are already on the invoice."),
                    AppLanguage.R("Sales_Stock"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await RunSafelyAsync(async () =>
            {
                if (!_currentSaleId.HasValue) await CreateNewSaleAsync();

                await Pos.AddProductAsync(_currentSaleId!.Value, product.Barcode, 1m);
                await RefreshCartAsync();
            });
        }

        // =========================================================
        // CART REFRESH AND TOTALS
        // =========================================================

        private async Task RefreshCartAsync()
        {
            if (!_currentSaleId.HasValue) return;
            int saleId = _currentSaleId.Value;

            await ApplyConfiguredTaxAsync(saleId);

            var details = await Pos.GetDetailsAsync(saleId);

            _cartItems.Clear();
            int index = 1;
            foreach (var item in details.Items)
            {
                _cartItems.Add(new CartItemViewModel
                {
                    Index = index++,
                    ProductId = item.ProductId,
                    Name = item.ProductName,
                    UnitPrice = item.UnitPrice,
                    Quantity = item.Quantity,
                    Total = item.TotalPrice
                });
            }

            CartItems.ItemsSource = null;
            CartItems.ItemsSource = _cartItems.ToList();
            EmptyCartText.Visibility = _cartItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            UpdateTotals(details);
        }

        /// <summary>
        /// Copies the configured tax onto the draft sale. With tax disabled (the default) this clears it, so the
        /// invoice stays at zero tax until a manager turns it on from the settings screen.
        /// </summary>
        private async Task ApplyConfiguredTaxAsync(int saleId)
        {
            try
            {
                await Pos.ApplyConfiguredTaxAsync(saleId);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("Could not apply the configured tax: " + ex);
                if (_taxWarningShown) return;
                _taxWarningShown = true;
                MessageBox.Show(AppLanguage.R("Sales_CouldNotApplyTheTax"), AppLanguage.R("Sales_Tax"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void UpdateTotals(SaleDetailsDto details)
        {
            SubtotalText.Text = details.Subtotal.ToString("N2");
            DiscountText.Text = details.DiscountAmount.ToString("N2");
            DiscountPercentText.Text = (details.Subtotal > 0m ? details.DiscountAmount / details.Subtotal * 100m : 0m).ToString("0.##") + "%";

            if (details.TaxRate is decimal rate)
            {
                string name = string.IsNullOrWhiteSpace(details.TaxName) ? AppLanguage.R("Sales_Tax") : details.TaxName;
                VatLabelText.Text = $"{name} ({rate:0.##}%){(details.TaxIncluded ? AppLanguage.R("Sales_Inclusive") : "")}:";
            }
            else
            {
                VatLabelText.Text = AppLanguage.R("Sales_Tax0");
            }

            VatText.Text = details.TaxAmount.ToString("N2");
            TotalText.Text = details.TotalAmount.ToString("N2");
        }

        // =========================================================
        // INCREASE / DECREASE QUANTITY
        // =========================================================

        private async void IncreaseQuantity_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not CartItemViewModel item) return;

            decimal available = StockOf(item.ProductId);
            if (item.Quantity + 1m > available)
            {
                MessageBox.Show(T($"الكمية المتاحة من «{item.Name}» هي {available:0.##} فقط.", $"Only {available:0.##} of '{item.Name}' are available."), AppLanguage.R("Sales_Stock"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await ChangeQuantityAsync(item, item.Quantity + 1m);
        }

        private async void DecreaseQuantity_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not CartItemViewModel item) return;

            if (item.Quantity <= 1m)
            {
                MessageBox.Show(AppLanguage.R("Sales_UseTheDeleteButtonTo"), AppLanguage.R("PurchaseOrderDetails_EditQuantity"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            await ChangeQuantityAsync(item, item.Quantity - 1m);
        }

        private async Task ChangeQuantityAsync(CartItemViewModel item, decimal newQuantity)
        {
            await RunSafelyAsync(async () =>
            {
                if (!_currentSaleId.HasValue) return;

                await Pos.ChangeItemQuantityAsync(_currentSaleId.Value, item.ProductId, newQuantity);
                await RefreshCartAsync();
            });
        }

        // =========================================================
        // REMOVE PRODUCT / CLEAR CART / CANCEL SALE
        // =========================================================

        private async void RemoveCartItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not CartItemViewModel item) return;

            var answer = MessageBox.Show(T($"هل تريد حذف {item.Name} من الفاتورة؟", $"Remove {item.Name} from the invoice?"), AppLanguage.R("PurchaseOrderDetails_ConfirmRemoval"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            await RunSafelyAsync(async () =>
            {
                if (!_currentSaleId.HasValue) return;

                await Pos.RemoveItemAsync(_currentSaleId.Value, item.ProductId);
                await RefreshCartAsync();
            });
        }

        private async void ClearCart_Click(object sender, RoutedEventArgs e)
        {
            if (_cartItems.Count == 0) return;

            var answer = MessageBox.Show(AppLanguage.R("Sales_RemoveAllProductsFromThe"), AppLanguage.R("Sales_ClearCart"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            await RunSafelyAsync(async () =>
            {
                if (!_currentSaleId.HasValue) return;

                await Pos.ClearItemsAsync(_currentSaleId.Value);
                await RefreshCartAsync();
            });
        }

        private async void CancelSale_Click(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(AppLanguage.R("Sales_CancelThisInvoiceAndStart"), AppLanguage.R("Sales_CancelInvoice"),
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            await RunSafelyAsync(async () =>
            {
                if (_currentSaleId.HasValue) await Pos.CancelAsync(_currentSaleId.Value);
                await CreateNewSaleAsync();
            });
        }

        // =========================================================
        // PAYMENT METHOD SELECTION
        // =========================================================

        private void PaymentMethod_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;

            if (!Enum.TryParse(button.Tag?.ToString(), true, out PaymentMethod method))
            {
                MessageBox.Show(AppLanguage.R("Sales_UnknownPaymentMethod"), AppLanguage.R("Sales_Payment"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SelectPaymentMethod(method);
        }

        private void SelectPaymentMethod(PaymentMethod method)
        {
            _selectedPaymentMethod = method;
            StylePaymentButton(CashButton, CashCheck, method == PaymentMethod.Cash);
            StylePaymentButton(CardButton, CardCheck, method == PaymentMethod.Card);
            StylePaymentButton(InstaPayButton, InstaPayCheck, method == PaymentMethod.InstaPay);
            StylePaymentButton(EWalletButton, EWalletCheck, method == PaymentMethod.EWallet);
            StylePaymentButton(BankTransferButton, BankTransferCheck, method == PaymentMethod.BankTransfer);
        }

        private static void StylePaymentButton(Button button, Border check, bool selected)
        {
            button.Background = selected ? Frozen(Color.FromRgb(0xEA, 0xF4, 0xFF)) : Brushes.White;
            button.BorderBrush = selected ? BlueBrush : Frozen(Color.FromRgb(0xD6, 0xE0, 0xEC));
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }

        // =========================================================
        // SPLIT PAYMENT
        // =========================================================

        private async void SplitPayment_Click(object sender, RoutedEventArgs e)
        {
            await RunSafelyAsync(async () =>
            {
                if (!_currentSaleId.HasValue) return;

                var details = await Pos.GetDetailsAsync(_currentSaleId.Value);
                if (details.Items.Count == 0)
                {
                    MessageBox.Show(AppLanguage.R("Sales_AddProductsToTheInvoice"), AppLanguage.R("Sales_SplitPayment"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var remaining = details.RemainingAmount;

                var amountText = PromptWindow.Ask(this, AppLanguage.R("Sales_SplitPayment"),
                    T($"المتبقي: {remaining:N2}. أدخل المبلغ الذي ستدفعه بوسيلة الدفع الأولى", $"Remaining: {remaining:N2}. Enter the amount to pay with the first payment method"),
                    AppLanguage.R("Sales_EnterTheAmount"), (remaining / 2m).ToString("0.00", CultureInfo.InvariantCulture),
                    text => !AmountParser.TryParse(text, out var value) || value <= 0m || value >= remaining
                        ? AppLanguage.R("Sales_TheFirstAmountMustBe")
                        : null);
                if (amountText is null || !AmountParser.TryParse(amountText, out var firstAmount)) return;

                var firstMethod = AskPaymentMethod(AppLanguage.R("Sales_ChooseTheFirstPaymentMethod"));
                if (!firstMethod.HasValue) return;

                var secondMethod = AskPaymentMethod(AppLanguage.R("Sales_ChooseTheSecondPaymentMethod"), firstMethod);
                if (!secondMethod.HasValue) return;

                if (firstMethod.Value == secondMethod.Value)
                {
                    MessageBox.Show(AppLanguage.R("Sales_ChooseTwoDifferentPaymentMethods"), AppLanguage.R("Sales_SplitPayment"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string? firstProvider = null;
                string? secondProvider = null;

                if (firstMethod == PaymentMethod.EWallet)
                {
                    firstProvider = AskWalletProvider();
                    if (string.IsNullOrWhiteSpace(firstProvider)) return;
                }

                if (secondMethod == PaymentMethod.EWallet)
                {
                    secondProvider = AskWalletProvider();
                    if (string.IsNullOrWhiteSpace(secondProvider)) return;
                }

                var secondAmount = remaining - firstAmount;

                await Pos.RegisterSplitPaymentAsync(
                    _currentSaleId.Value, firstAmount, firstMethod.Value,
                    secondAmount, secondMethod.Value, firstProvider, secondProvider);

                await FinishSaleAndShowInvoiceAsync();
            });
        }

        private PaymentMethod? AskPaymentMethod(string title, PaymentMethod? exclude = null)
        {
            // pick from a list instead of typing an English word
            var methods = Enum.GetValues<PaymentMethod>().Where(m => m != exclude).ToList();
            int? index = ChoiceWindow.Ask(this, AppLanguage.R("Sales_SplitPayment"), title, methods.Select(ShiftText.MethodName).ToList());
            return index is int chosen ? methods[chosen] : null;
        }

        private string? AskWalletProvider() =>
            PromptWindow.Ask(this, AppLanguage.R("Sales_EWallet"), AppLanguage.R("Sales_EWalletProviderName"),
                AppLanguage.R("Sales_EnterTheWalletProviderName"));

        // =========================================================
        // COMPLETE PAYMENT
        // =========================================================

        private async void CompletePayment_Click(object sender, RoutedEventArgs e)
        {
            await RunSafelyAsync(async () =>
            {
                if (!_currentSaleId.HasValue) return;

                var details = await Pos.GetDetailsAsync(_currentSaleId.Value);
                if (details.Items.Count == 0)
                {
                    MessageBox.Show(AppLanguage.R("Sales_AddAtLeastOneProduct"), AppLanguage.R("Sales_CompleteSale"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var remaining = details.RemainingAmount;
                if (remaining <= 0)
                {
                    await FinishSaleAndShowInvoiceAsync();
                    return;
                }

                string? walletProvider = null;
                if (_selectedPaymentMethod == PaymentMethod.EWallet)
                {
                    walletProvider = AskWalletProvider();
                    if (string.IsNullOrWhiteSpace(walletProvider)) return;
                }

                // The registered payment never exceeds the outstanding balance of the invoice.
                await Pos.RegisterPaymentAsync(_currentSaleId.Value, remaining, _selectedPaymentMethod, walletProvider);

                await FinishSaleAndShowInvoiceAsync();
            });
        }

        private async Task FinishSaleAndShowInvoiceAsync()
        {
            if (!_currentSaleId.HasValue) return;
            var completedSaleId = _currentSaleId.Value;

            // Completes the sale and deducts stock in one transaction.
            await Pos.CompleteAsync(completedSaleId);
            _lastCompletedSaleId = completedSaleId;

            var details = await Pos.GetDetailsAsync(completedSaleId);
            try
            {
                // The invoice as designed in Settings; printed straight away when automatic printing is on.
                await ReceiptPrinter.ShowAsync(this, details, autoPrint: true);
            }
            catch (Exception ex)
            {
                // The sale is already complete; a printing problem must not leave the screen on the finished invoice.
                MessageBox.Show(Msg(ex), AppLanguage.R("Sales_PrintInvoice"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            await LoadProductsAsync();      // quantities changed
            await CreateNewSaleAsync();
        }

        // =========================================================
        // INVOICE PREVIEW AND PRINTING
        // =========================================================

        private async void PrintInvoice_Click(object sender, RoutedEventArgs e)
        {
            await RunSafelyAsync(async () =>
            {
                int? saleId = _cartItems.Count > 0 ? _currentSaleId : _lastCompletedSaleId;
                if (!saleId.HasValue)
                {
                    MessageBox.Show(AppLanguage.R("Sales_ThereIsNoInvoiceTo"), AppLanguage.R("Sales_PrintInvoice"),
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var details = await Pos.GetDetailsAsync(saleId.Value);
                await ReceiptPrinter.ShowAsync(this, details, autoPrint: false);
            });
        }

        // =========================================================
        // SAFE EXECUTION
        // =========================================================

        private static string Msg(Exception ex) => Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex);

        private async Task RunSafelyAsync(Func<Task> operation)
        {
            if (_isBusy) return;

            try
            {
                _isBusy = true;
                await operation();
            }
            catch (Exception ex)
            {
                MessageBox.Show(Msg(ex), AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isBusy = false;
            }
        }
    }

    // =============================================================
    // VIEW MODELS USED BY THE XAML
    // =============================================================

    public class ProductCardViewModel
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public string Code { get; set; } = "";
        public string Barcode { get; set; } = "";
        public decimal Price { get; set; }
        public decimal Quantity { get; set; }
        public bool InStock { get; set; }
        public string StockText { get; set; } = "";
        public Brush StockBrush { get; set; } = Brushes.Gray;
        public Visibility InStockVisibility { get; set; } = Visibility.Collapsed;
        public ImageSource? ImageSource { get; set; }
        public Visibility PlaceholderVisibility => ImageSource is null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class CartItemViewModel
    {
        public int Index { get; set; }
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal Quantity { get; set; }
        public decimal Total { get; set; }
        public string QuantityText => Quantity.ToString("0.###");
    }
}

namespace UniversalPOS.Desktop.Views
{
    /// <summary>
    /// Texts of the sales screen in both languages. The XAML reads these through x:Static when the window opens,
    /// so the screen always matches the language chosen on the sign-in screen or inside the application.
    /// </summary>
    public static class SalesText
    {
        public static bool IsArabic => AppearanceManager.Current.Language.Equals("ar", StringComparison.OrdinalIgnoreCase);
        public static string T(string arabic, string english) => IsArabic ? arabic : english;

        public static string WindowTitle => AppLanguage.R("Sales_SalesNexusPOS");
        public static string Increase => AppLanguage.R("Sales_IncreaseQuantity");
        public static string Decrease => AppLanguage.R("Sales_DecreaseQuantity");
        public static string RemoveFromInvoice => AppLanguage.R("Sales_RemoveFromInvoice");
        public static string SalesTitle => AppLanguage.R("Reports_Sales");
        public static string AddManual => AppLanguage.R("Sales_AddProductManually");
        public static string ScanBarcode => AppLanguage.R("Sales_ScanBarcode");
        public static string AllStatuses => AppLanguage.R("Products_AllStatuses");
        public static string Available => AppLanguage.R("Sales_Available");
        public static string OutOfStockShort => AppLanguage.R("Sales_OutOfStock");
        public static string SearchHint => AppLanguage.R("Sales_SearchByCodeBarcodeOr");
        public static string InvoiceItems => AppLanguage.R("Sales_InvoiceItems");
        public static string ColProduct => AppLanguage.R("ProductAnalysis_Product");
        public static string ColQuantity => AppLanguage.R("Sales_Qty");
        public static string ColUnitPrice => AppLanguage.R("PurchaseOrderDetails_UnitPrice");
        public static string ColTotal => AppLanguage.R("Purchases_Total");
        public static string EmptyCart => AppLanguage.R("Sales_NoProductsAddedYet");
        public static string Subtotal => AppLanguage.R("Sales_Subtotal");
        public static string Discount => AppLanguage.R("Sales_Discount");
        public static string Tax => AppLanguage.R("Sales_Tax_2");
        public static string GrandTotal => AppLanguage.R("Sales_GrandTotal");
        public static string Products => AppLanguage.R("Products_Products_2");
        public static string ProductsHidden => AppLanguage.R("Sales_ProductsAreHiddenPressShow");
        public static string Categories => AppLanguage.R("Sales_Categories");
        public static string CompleteSale => AppLanguage.R("Sales_CompleteSale");
        public static string PaymentMethodLabel => AppLanguage.R("CloseShift_PaymentMethod");
        public static string Cash => AppLanguage.R("Sales_Cash");
        public static string Card => AppLanguage.R("Sales_BankCard");
        public static string InstaPay => AppLanguage.R("Sales_InstapayWallet");
        public static string BankTransfer => AppLanguage.R("ShiftText_BankTransfer");
        public static string EWallet => AppLanguage.R("Sales_EWallet_2");
        public static string ClearCart => AppLanguage.R("Sales_ClearCart");
        public static string CancelButton => AppLanguage.R("AccountEditor_Cancel");
        public static string SplitPayment => AppLanguage.R("Sales_SplitPayment_2");
        public static string PrintInvoice => AppLanguage.R("Sales_PrintInvoice");
    }
}
