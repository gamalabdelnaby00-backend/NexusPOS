using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Products list (mockup 4): picture, barcode, price, quantity, category, status and row actions.</summary>
public sealed class ProductsPage : UserControl
{
    private sealed record ProductRow(int Id, string Code, string Name, string Barcode, decimal Price, decimal CostPrice,
        decimal MinStock, string Unit, string Category, decimal Quantity, string? ImageKey, bool IsActive);

    private readonly AppDbContext _db;

    /// <summary>Every change is checked against the signed-in user's real permissions, not only by hiding buttons.</summary>
    private static void Demand(string permissionCode) =>
        App.Services.GetRequiredService<UniversalPOS.Application.Security.PermissionChecker>().DemandPermission(permissionCode);
    private IReadOnlyList<ProductRow> _all = Array.Empty<ProductRow>();
    private readonly TextBox _search;
    private readonly ComboBox _categoryFilter;
    private readonly ComboBox _statusFilter;
    private readonly PagedTable<ProductRow> _table;

    public ProductsPage(AppDbContext db)
    {
        _db = db;

        var add = UiKit.PrimaryButton("Plus", AppLanguage.R("Products_AddProduct"));
        add.Click += (_, _) => AddProduct();

        _categoryFilter = UiKit.Combo(new[] { AppLanguage.R("Products_AllCategories") });
        _statusFilter = UiKit.Combo(new[] { AppLanguage.R("Products_AllStatuses"), AppLanguage.R("Employees_Active"), AppLanguage.R("Employees_Inactive") });
        var categories = UiKit.ActionButton("Category", AppLanguage.R("Products_Categories"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        categories.Click += (_, _) => ManageCategories();
        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("Products_SearchForAProduct"));
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();
        _categoryFilter.SelectionChanged += (_, _) => ApplyFilter();
        _statusFilter.SelectionChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        for (int i = 0; i < 4; i++) toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _categoryFilter.Margin = new Thickness(12, 0, 0, 0);
        _statusFilter.Margin = new Thickness(12, 0, 0, 0);
        categories.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        var parts = new FrameworkElement[] { add, _categoryFilter, _statusFilter, categories, searchRoot };
        for (int i = 0; i < parts.Length; i++) { Grid.SetColumn(parts[i], i); toolbar.Children.Add(parts[i]); }

        var columns = new List<TableColumn<ProductRow>>
        {
            new("#", 0.6, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("Products_Image"), 1.0, (p, _) => ImageCell(p)),
            new(AppLanguage.R("Products_Product"), 2.0, (p, _) => UiKit.Text(p.Name, 14, p.IsActive ? UiKit.Ink : UiKit.Muted, FontWeights.Medium)),
            new(AppLanguage.R("Products_Barcode"), 1.8, (p, _) => UiKit.Text(p.Barcode)),
            new(AppLanguage.R("Products_Price"), 1.0, (p, _) => UiKit.Text(p.Price.ToString("N2"))),
            new(AppLanguage.R("Products_Quantity"), 1.0, (p, _) => QuantityCell(p)),
            new(AppLanguage.R("Products_Category"), 1.4, (p, _) => UiKit.Text(p.Category)),
            new(AppLanguage.R("Employees_Status"), 1.2, (p, _) => UiKit.Chip(p.IsActive ? AppLanguage.R("Employees_Active") : AppLanguage.R("Employees_Inactive"), p.IsActive ? "green" : "red")),
            new(AppLanguage.R("Employees_Actions"), 2.2, (p, _) => ActionsCell(p)),
        };
        _table = new PagedTable<ProductRow>(columns, AppLanguage.R("Products_Products"), AppLanguage.R("ProductAnalysis_NoMatchingProducts"));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Box", AppLanguage.R("Products_Products_2")));
        stack.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += (_, _) => LoadRows();
    }

    private static FrameworkElement ImageCell(ProductRow p)
    {
        var bitmap = UiKit.LoadBitmap(UiKit.ProductImagePath(p.ImageKey), 120);
        if (bitmap is null)
            return new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(8), Background = UiKit.B("#EEF3FA"), Child = new Viewbox { Margin = new Thickness(10), Child = UiKit.Icon("Box", 24, UiKit.B("#8CA3C4")) } };
        return new Image { Source = bitmap, Width = 44, Height = 44, Stretch = Stretch.Uniform };
    }

    private static FrameworkElement QuantityCell(ProductRow p)
    {
        var text = UiKit.Text(p.Quantity.ToString("0.##"), 13, p.Quantity <= p.MinStock ? UiKit.B("#C23B3B") : UiKit.Ink, p.Quantity <= p.MinStock ? FontWeights.Bold : FontWeights.Normal);
        text.ToolTip = p.Quantity <= p.MinStock ? AppLanguage.R("Products_AtOrBelowTheReorder") : null;
        return text;
    }

    private FrameworkElement ActionsCell(ProductRow p)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var view = UiKit.IconButton("Eye", UiKit.B("#D9E9FB"), UiKit.B("#1262C4"), AppLanguage.R("Employees_View"));
        view.Click += (_, _) => ShowDetails(p);
        var edit = UiKit.IconButton("Edit", UiKit.B("#FDE9C8"), UiKit.B("#C27A0C"), AppLanguage.R("Employees_Edit"));
        edit.Click += (_, _) => EditProduct(p.Id);
        // Products referenced by invoices cannot be deleted; the button switches the product off / on instead.
        var toggle = p.IsActive
            ? UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), AppLanguage.R("Products_DeactivateProduct"))
            : UiKit.IconButton("Check", UiKit.B("#D7F0DE"), UiKit.B("#2B7A43"), AppLanguage.R("Products_ActivateProduct"));
        toggle.Click += (_, _) => Toggle(p.Id);
        var units = UiKit.IconButton("Inventory", UiKit.B("#E6F0FD"), UiKit.B("#0B4FB3"), AppLanguage.R("Products_UnitsAndPurchasingData"));
        units.Click += (_, _) =>
        {
            try { new ProductUnitsWindow(p.Id) { Owner = Owner }.ShowDialog(); }
            catch (Exception ex) { MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        panel.Children.Add(view);
        panel.Children.Add(edit);
        panel.Children.Add(units);
        panel.Children.Add(toggle);
        return panel;
    }

    private Window? Owner => Window.GetWindow(this);

    // ------------------------------------------------------------------ API mode: add / edit with the picture

    private async System.Threading.Tasks.Task<ProductEditorWindow> BuildApiEditorAsync(Product? product, int editingId)
    {
        var categories = await Api.ApiMode.Client.GetAsync<List<ApiCategory>>("api/categories") ?? new List<ApiCategory>();
        _apiCategories = categories.Where(c => c.IsActive).Select(c => (c.Id, c.Name)).ToList();
        return new ProductEditorWindow(
            () => _apiCategories,
            (code, exceptId) => _all.Any(x => x.Id != exceptId && string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase)),
            (barcode, exceptId) => _all.Any(x => x.Id != exceptId && x.Barcode == barcode),
            async name =>
            {
                var created = await Api.ApiMode.Client.PostAsync<ApiCategory>("api/categories", new { name, code = (string?)null })
                              ?? throw new InvalidOperationException("The server returned no category.");
                _apiCategories = _apiCategories.Append((created.Id, created.Name)).ToList();
                return (created.Id, created.Name);
            },
            product, editingId) { Owner = Owner };
    }

    /// <summary>Sends the chosen picture; the product itself is already saved, so a failed picture is reported without undoing it.</summary>
    private async System.Threading.Tasks.Task UploadImageAsync(int productId, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string contentType = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => throw new InvalidOperationException(AppLanguage.R("Products_UnsupportedImageFormat"))
            };
            using var stream = File.OpenRead(path);
            await Api.ApiMode.Client.PostBytesAsync<object>($"api/products/{productId}/image", stream, contentType);
        }
        catch (Exception ex)
        {
            MessageBox.Show(UiKit.T("تم حفظ المنتج لكن تعذر رفع الصورة: ", "The product was saved but the picture could not be uploaded: ") + Api.ApiErrors.ToUserMessage(ex),
                AppLanguage.R("Products_Products_2"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async System.Threading.Tasks.Task AddProductViaApiAsync()
    {
        try
        {
            var editor = await BuildApiEditorAsync(null, 0);
            if (editor.ShowDialog() != true || editor.CreatedProduct is not { } p) return;

            var created = await Api.ApiMode.Client.PostAsync<ApiCreated>("api/products", new
            {
                name = p.Name, price = p.Price, barcode = p.Barcode, categoryId = p.CategoryId, unit = p.UnitOfMeasure.ToString(),
                code = p.Code, costPrice = p.CostPrice, minStock = p.MinStock, openingQuantity = editor.OpeningQuantity
            }) ?? throw new InvalidOperationException("The server returned no product.");
            await UploadImageAsync(created.Id, editor.SelectedImagePath);

            LoadRows();
            MessageBox.Show(AppLanguage.R("Products_ProductAddedSuccessfully"), AppLanguage.R("Products_Products_2"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(UiKit.T("تعذرت إضافة المنتج: ", "Could not add product: ") + Api.ApiErrors.ToUserMessage(ex),
                AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async System.Threading.Tasks.Task EditProductViaApiAsync(int id)
    {
        try
        {
            var row = _all.FirstOrDefault(x => x.Id == id);
            if (row is null || !_apiCategoryIds.TryGetValue(id, out int categoryId)) { LoadRows(); return; }

            // A detached copy only fills the form; the change itself is sent to the API.
            var unit = Enum.TryParse<UnitOfMeasure>(row.Unit, true, out var parsed) ? parsed : UnitOfMeasure.Piece;
            var draft = new Product(row.Name, row.Price, row.Barcode, categoryId, unit, row.Code, row.CostPrice, row.MinStock);
            if (!string.IsNullOrEmpty(row.ImageKey)) draft.SetImageKey(row.ImageKey);

            var editor = await BuildApiEditorAsync(draft, id);
            if (editor.ShowDialog() != true) return;
            var p = editor.CreatedProduct ?? draft;

            // Only what the user really changed is sent: a field he cannot see (the cost without the permission to view it) is never overwritten.
            await Api.ApiMode.Client.PutAsync($"api/products/{id}", new
            {
                name = p.Name != row.Name ? p.Name : null,
                price = p.Price != row.Price ? p.Price : (decimal?)null,
                barcode = p.Barcode != row.Barcode ? p.Barcode : null,
                categoryId = p.CategoryId != categoryId ? p.CategoryId : (int?)null,
                code = p.Code != row.Code ? p.Code : null,
                costPrice = p.CostPrice != row.CostPrice ? p.CostPrice : (decimal?)null,
                minStock = p.MinStock != row.MinStock ? p.MinStock : (decimal?)null
            });
            await UploadImageAsync(id, editor.SelectedImagePath);

            LoadRows();
            MessageBox.Show(AppLanguage.R("Products_ProductChangesSavedWithoutChanging"), AppLanguage.R("Products_Products_2"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(AppLanguage.R("Products_CouldNotEditProduct") + Api.ApiErrors.ToUserMessage(ex),
                AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async System.Threading.Tasks.Task ToggleViaApiAsync(int id)
    {
        var row = _all.FirstOrDefault(x => x.Id == id);
        if (row is null) { LoadRows(); return; }
        string action = row.IsActive ? AppLanguage.R("Products_Deactivate") : AppLanguage.R("Products_Activate");
        var answer = MessageBox.Show(
            UiKit.T($"هل تريد {action} المنتج «{row.Name}»؟", $"Do you want to {action} product '{row.Name}'?"),
            AppLanguage.R("Products_ConfirmStatusChange"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            await Api.ApiMode.Client.PostAsync($"api/products/{id}/{(row.IsActive ? "deactivate" : "activate")}");
            LoadRows();
        }
        catch (Exception ex)
        {
            MessageBox.Show(AppLanguage.R("Products_CouldNotChangeProductStatus") + Api.ApiErrors.ToUserMessage(ex),
                AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed record ApiProduct(int Id, string Code, string Name, string Barcode, decimal Price, decimal MinStock, string Unit, string Category,
        int CategoryId, string? ImageKey, bool IsActive, decimal? CostPrice, decimal? Quantity);

    private sealed record ApiCategory(int Id, string Name, string? Code, bool IsActive);
    private sealed record ApiCreated(int Id, string? Code, string? Name);

    // API mode: the category of each product (the grid only shows its name) and the categories the editor offers.
    private readonly Dictionary<int, int> _apiCategoryIds = new();
    private IReadOnlyList<(int Id, string Name)> _apiCategories = Array.Empty<(int Id, string Name)>();

    private async void LoadRows()
    {
        try
        {
            if (Api.ApiMode.IsEnabled)
            {
                var fromApi = await Api.ApiMode.Client.GetAsync<List<ApiProduct>>("api/products/catalog") ?? new List<ApiProduct>();
                _apiCategoryIds.Clear();
                foreach (var x in fromApi) _apiCategoryIds[x.Id] = x.CategoryId;
                await Api.ApiImages.PrefetchAsync(fromApi.Select(x => x.ImageKey));   // the pictures come from the server once, then from the local folder
                _all = fromApi.Select(x => new ProductRow(x.Id, x.Code, x.Name, x.Barcode, x.Price, x.CostPrice ?? 0m, x.MinStock, x.Unit, x.Category,
                    x.Quantity ?? 0m, x.ImageKey, x.IsActive)).ToList();
                RefreshCategoryFilter();
                ApplyFilter();
                return;
            }

            var rows = (from p in _db.Products.AsNoTracking()
                        join c in _db.Categories.AsNoTracking() on p.CategoryId equals c.Id
                        select new
                        {
                            p.Id, p.Code, p.Name, p.Barcode, p.Price, p.CostPrice, p.MinStock, p.UnitOfMeasure, Category = c.Name,
                            Quantity = _db.StockBalances.Where(b => b.ProductId == p.Id).Select(b => (decimal?)b.Quantity).FirstOrDefault() ?? 0m,
                            p.ImageKey, p.IsActive
                        }).OrderBy(x => x.Name).ToList();
            _all = rows.Select(x => new ProductRow(x.Id, x.Code, x.Name, x.Barcode, x.Price, x.CostPrice, x.MinStock,
                x.UnitOfMeasure.ToString(), x.Category, x.Quantity, x.ImageKey, x.IsActive)).ToList();

            RefreshCategoryFilter();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<ProductRow>());
            MessageBox.Show(Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex),
                AppLanguage.R("Products_ScreenLoadingError"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RefreshCategoryFilter()
    {
        string? previous = _categoryFilter.SelectedIndex > 0 ? _categoryFilter.SelectedItem?.ToString() : null;
        _categoryFilter.Items.Clear();
        _categoryFilter.Items.Add(AppLanguage.R("Products_AllCategories"));
        foreach (var name in _all.Select(r => r.Category).Distinct().OrderBy(x => x)) _categoryFilter.Items.Add(name);
        _categoryFilter.SelectedItem = previous is not null && _categoryFilter.Items.Contains(previous) ? previous : _categoryFilter.Items[0];
    }

    private void ApplyFilter()
    {
        if (_table is null || _all is null) return;
        string term = _search.Text.Trim();
        string? category = _categoryFilter.SelectedIndex > 0 ? _categoryFilter.SelectedItem?.ToString() : null;
        int status = _statusFilter.SelectedIndex;   // 0 all, 1 active, 2 inactive
        var rows = _all.Where(p =>
            (category is null || string.Equals(p.Category, category, StringComparison.CurrentCultureIgnoreCase)) &&
            (status == 0 || (status == 1 && p.IsActive) || (status == 2 && !p.IsActive)) &&
            (term.Length == 0 ||
             p.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             p.Barcode.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             p.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _table.SetItems(rows);
    }

    private void ShowDetails(ProductRow p)
    {
        string text = string.Join(Environment.NewLine, new[]
        {
            $"{AppLanguage.R("ProductAnalysis_Code")}: {p.Code}",
            $"{AppLanguage.R("Products_Product")}: {p.Name}",
            $"{AppLanguage.R("Products_Barcode")}: {p.Barcode}",
            $"{AppLanguage.R("Products_Category")}: {p.Category}",
            $"{AppLanguage.R("Products_SalePrice")}: {p.Price:N2}",
            $"{AppLanguage.R("Products_CostPrice")}: {p.CostPrice:N2}",
            $"{AppLanguage.R("Products_Quantity_2")}: {p.Quantity:0.##} {p.Unit}",
            $"{AppLanguage.R("Products_ReorderLevel")}: {p.MinStock:0.##}",
            $"{AppLanguage.R("Employees_Status")}: {(p.IsActive ? AppLanguage.R("Employees_Active") : AppLanguage.R("Employees_Inactive"))}"
        });
        MessageBox.Show(text, AppLanguage.R("Products_ProductDetails"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void EditProduct(int id)
    {
        if (Api.ApiMode.IsEnabled) { await EditProductViaApiAsync(id); return; }

        try
        {
            Demand(UniversalPOS.Application.Security.PermissionCodes.Products.Edit);
            var product = _db.Products.SingleOrDefault(x => x.Id == id);
            if (product is null) { LoadRows(); return; }
            var editor = new ProductEditorWindow(_db, product) { Owner = Owner };
            if (editor.ShowDialog() != true)
            {
                _db.Entry(product).Reload();   // a cancelled edit must not leave half-edited values to be saved later
                return;
            }
            await CatalogFactory.For(_db).SaveProductChangesAsync(id);
            LoadRows();
            MessageBox.Show(AppLanguage.R("Products_ProductChangesSavedWithoutChanging"),
                AppLanguage.R("Products_Products_2"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();   // drop the edits that were not saved (for example a refused price change)
            MessageBox.Show(AppLanguage.R("Products_CouldNotEditProduct") + CatalogFactory.ToUserMessage(ex),
                AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Toggle(int id)
    {
        if (Api.ApiMode.IsEnabled) { await ToggleViaApiAsync(id); return; }

        try
        {
            Demand(UniversalPOS.Application.Security.PermissionCodes.Products.Deactivate);
            var product = _db.Products.SingleOrDefault(x => x.Id == id);
            if (product is null) { LoadRows(); return; }
            string action = product.IsActive ? AppLanguage.R("Products_Deactivate") : AppLanguage.R("Products_Activate");
            var answer = MessageBox.Show(
                UiKit.T($"هل تريد {action} المنتج «{product.Name}»؟", $"Do you want to {action} product '{product.Name}'?"),
                AppLanguage.R("Products_ConfirmStatusChange"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            await CatalogFactory.For(_db).SetProductActiveAsync(id, !product.IsActive);
            LoadRows();
        }
        catch (Exception ex)
        {
            MessageBox.Show(AppLanguage.R("Products_CouldNotChangeProductStatus") + CatalogFactory.ToUserMessage(ex),
                AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ManageCategories()
    {
        try
        {
            Demand(UniversalPOS.Application.Security.PermissionCodes.Categories.View);
            new CategoryManagementWindow(_db) { Owner = Owner }.ShowDialog();
            LoadRows();
        }
        catch (Exception ex)
        {
            MessageBox.Show(AppLanguage.R("Products_CouldNotOpenCategoryManagement") + ex.GetBaseException().Message,
                AppLanguage.R("Products_Categories"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void AddProduct()
    {
        if (Api.ApiMode.IsEnabled) { await AddProductViaApiAsync(); return; }

        try
        {
            Demand(UniversalPOS.Application.Security.PermissionCodes.Products.Create);
            var editor = new ProductEditorWindow(_db) { Owner = Owner };
            if (editor.ShowDialog() != true) return;
            var product = editor.CreatedProduct;
            if (product is null) return;

            // The service adds the product, its stock balance, the opening movement and the image in one transaction.
            FileStream? imageStream = null;
            try
            {
                UniversalPOS.Infrastructure.Catalog.ProductImageUpload? image = null;
                if (!string.IsNullOrWhiteSpace(editor.SelectedImagePath))
                {
                    string extension = Path.GetExtension(editor.SelectedImagePath).ToLowerInvariant();
                    string contentType = extension switch
                    {
                        ".png" => "image/png",
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".webp" => "image/webp",
                        _ => throw new InvalidOperationException(AppLanguage.R("Products_UnsupportedImageFormat"))
                    };
                    imageStream = File.OpenRead(editor.SelectedImagePath);
                    image = new(imageStream, contentType);
                }
                await CatalogFactory.For(_db).AddProductAsync(product, editor.OpeningQuantity, image,
                    AppLanguage.R("Products_OpeningStockWhenProductWas"));
            }
            finally
            {
                imageStream?.Dispose();
            }

            LoadRows();
            MessageBox.Show(AppLanguage.R("Products_ProductAddedSuccessfully"),
                AppLanguage.R("Products_Products_2"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(UiKit.T($"تعذرت إضافة المنتج: {CatalogFactory.ToUserMessage(ex)}", $"Could not add product: {CatalogFactory.ToUserMessage(ex)}"),
                AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
