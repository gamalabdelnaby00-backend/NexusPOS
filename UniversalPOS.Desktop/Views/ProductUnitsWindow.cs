using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Units and purchasing data of one product: manufacturer, usual supplier, and the units it is bought / sold in with their
/// conversion to the base stock unit (for example: strip = 10, box = 30). Purchase orders read these rows, so a box of 30 adds 30
/// base units to stock when it is received.
/// </summary>
public sealed class ProductUnitsWindow : Window
{
    private sealed record Preset(string Code, string Ar, string En);
    private sealed record SupplierItem(int? Id, string Name);
    private sealed record UnitRow(int Id, string Code, string NameAr, string NameEn, decimal ConversionToBase, bool IsBase, bool AllowPurchase, bool AllowSale, bool IsActive);
    private sealed record ProductHeader(string Name, UnitOfMeasure UnitOfMeasure, decimal CostPrice, string? Manufacturer, int? PreferredSupplierId);
    private sealed record ApiHeader(string Name, string Unit, decimal? CostPrice, string? Manufacturer, int? PreferredSupplierId);
    private sealed record ApiSupplier(int Id, string Name, bool IsActive);

    private static string Msg(Exception ex) => Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : CatalogFactory.ToUserMessage(ex);

    private static readonly Preset[] Presets =
    {
        new("Box", "علبة", "Box"), new("Strip", "شريط", "Strip"), new("Bottle", "زجاجة", "Bottle"),
        new("Pack", "عبوة", "Pack"), new("Unit", "وحدة", "Unit")
    };

    private readonly IServiceScope _scope = App.Services.CreateScope();
    private readonly AppDbContext _db;
    private readonly int _productId;
    private readonly bool _canManage;
    private ProductHeader _product = null!;
    private List<UnitRow> _units = new();

    private readonly TextBox _manufacturer = new();
    private readonly ComboBox _supplier = new();
    private readonly ComboBox _preset = new();
    private readonly TextBox _code = new(), _nameAr = new(), _nameEn = new(), _factor = new();
    private readonly CheckBox _isBase = new(), _allowPurchase = new(), _allowSale = new();
    private readonly TextBlock _message = new();
    private readonly TextBlock _baseInfo = new();
    private readonly StackPanel _tableHost = new();

    public ProductUnitsWindow(int productId)
    {
        _db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _productId = productId;

        var session = App.Services.GetRequiredService<CurrentUserSession>();
        var permissions = App.Services.GetRequiredService<PermissionChecker>();
        _canManage = session.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase) || permissions.HasPermission(PermissionCodes.Units.Manage);

        Title = AppLanguage.R("ProductUnits_ProductUnitsAndPurchasingData");
        Width = 1100; Height = 800; MinWidth = 900; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;
        Closed += (_, _) => _scope.Dispose();

        _message.FontWeight = FontWeights.SemiBold; _message.TextWrapping = TextWrapping.Wrap; _message.Margin = new Thickness(0, 0, 0, 10);
        _message.Visibility = Visibility.Collapsed;
        Loaded += async (_, _) => await LoadAsync();
    }

    private void Notify(string? text, bool error = true)
    {
        _message.Text = text ?? "";
        _message.Foreground = error ? Brushes.Firebrick : UiKit.B("#2B7A43");
        _message.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 0, 0, 6) };

    private async System.Threading.Tasks.Task LoadAsync()
    {
        try
        {
            List<SupplierItem> suppliers;
            if (Api.ApiMode.IsEnabled)
            {
                var header = await Api.ApiMode.Client.GetAsync<ApiHeader>($"api/products/{_productId}/purchasing")
                             ?? throw new InvalidOperationException("The server returned no product.");
                _product = new ProductHeader(header.Name, Enum.TryParse<UnitOfMeasure>(header.Unit, true, out var unit) ? unit : UnitOfMeasure.Piece,
                    header.CostPrice ?? 0m, header.Manufacturer, header.PreferredSupplierId);
                var fromApi = await Api.ApiMode.Client.GetAsync<List<ApiSupplier>>("api/suppliers") ?? new List<ApiSupplier>();
                suppliers = fromApi.Where(x => x.IsActive).OrderBy(x => x.Name).Select(x => new SupplierItem(x.Id, x.Name)).ToList();
            }
            else
            {
                var product = await _db.Products.FirstAsync(p => p.Id == _productId);
                _product = new ProductHeader(product.Name, product.UnitOfMeasure, product.CostPrice, product.Manufacturer, product.PreferredSupplierId);
                var fromDb = await _db.Suppliers.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
                suppliers = fromDb.Select(s => new SupplierItem(s.Id, s.Name)).ToList();
            }
            Content = BuildContent(suppliers);
            await RefreshUnitsAsync();
        }
        catch (Exception ex)
        {
            Content = new TextBlock { Text = Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex), Foreground = Brushes.Firebrick, Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
        }
    }

    private UIElement BuildContent(List<SupplierItem> suppliers)
    {
        var (arName, enName) = PurchaseUnitResolver.BaseUnitNames(_product.UnitOfMeasure);
        var root = new StackPanel();
        root.Children.Add(UiKit.PageTitle("Box", _product.Name));
        root.Children.Add(_message);

        // ---- purchasing data
        _manufacturer.Text = _product.Manufacturer ?? ""; _manufacturer.Height = 42; _manufacturer.MaxLength = 150; _manufacturer.FontSize = 13;
        _manufacturer.VerticalContentAlignment = VerticalAlignment.Center; _manufacturer.Padding = new Thickness(10, 0, 10, 0); _manufacturer.IsEnabled = _canManage;
        _supplier.Height = 42; _supplier.FontSize = 13; _supplier.DisplayMemberPath = "Name"; _supplier.IsEnabled = _canManage;
        _supplier.Items.Add(new SupplierItem(null, AppLanguage.R("ProductUnits_None")));
        foreach (var s in suppliers) _supplier.Items.Add(s);
        _supplier.SelectedItem = _supplier.Items.Cast<SupplierItem>().FirstOrDefault(s => s.Id == _product.PreferredSupplierId) ?? _supplier.Items[0];

        var saveInfo = UiKit.PrimaryButton("Save", AppLanguage.R("ProductUnits_SavePurchasingData"));
        saveInfo.IsEnabled = _canManage;
        saveInfo.Margin = new Thickness(0, 24, 0, 0);
        saveInfo.Click += async (_, _) => await SavePurchasingInfoAsync();

        var infoGrid = new Grid();
        for (int i = 0; i < 3; i++) infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 2 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        var manufacturerStack = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        manufacturerStack.Children.Add(Label(AppLanguage.R("ProductUnits_ManufacturerBrand")));
        manufacturerStack.Children.Add(_manufacturer);
        var supplierStack = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        supplierStack.Children.Add(Label(AppLanguage.R("ProductUnits_UsualSupplier")));
        supplierStack.Children.Add(_supplier);
        Grid.SetColumn(supplierStack, 1); Grid.SetColumn(saveInfo, 2);
        infoGrid.Children.Add(manufacturerStack); infoGrid.Children.Add(supplierStack); infoGrid.Children.Add(saveInfo);
        var infoCard = UiKit.Card(new StackPanel { Children = { new TextBlock { Text = AppLanguage.R("ProductUnits_PurchasingData"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 10) }, infoGrid } }, 18);
        infoCard.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(infoCard);

        // ---- units
        _baseInfo.Text = AppLanguage.T(
            $"الوحدة الأساسية للمخزون: {arName}. سعر الشراء المسجل للمنتج ({_product.CostPrice:N2}) هو سعر الوحدة الأساسية، وسعر أي وحدة أكبر = السعر × المعامل. المخزون دائمًا بالوحدة الأساسية.",
            $"Base stock unit: {enName}. The product's cost price ({_product.CostPrice:N2}) is per base unit; a bigger unit costs the price times its factor. Stock is always kept in the base unit.");
        _baseInfo.Foreground = UiKit.Muted; _baseInfo.FontSize = 12.5; _baseInfo.TextWrapping = TextWrapping.Wrap; _baseInfo.Margin = new Thickness(0, 0, 0, 10);

        var unitsStack = new StackPanel();
        unitsStack.Children.Add(new TextBlock { Text = AppLanguage.R("ProductUnits_ProductUnits"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 4) });
        unitsStack.Children.Add(_baseInfo);
        unitsStack.Children.Add(_tableHost);
        if (_canManage) unitsStack.Children.Add(BuildAddForm());
        var unitsCard = UiKit.Card(unitsStack, 18);
        root.Children.Add(unitsCard);

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24), Child = root } };
    }

    private UIElement BuildAddForm()
    {
        _preset.Height = 40; _preset.FontSize = 13; _preset.DisplayMemberPath = "Ar";
        _preset.Items.Add(new Preset("", AppLanguage.R("ProductUnits_QuickPick"), ""));
        foreach (var p in Presets) _preset.Items.Add(p);
        _preset.SelectedIndex = 0;
        _preset.SelectionChanged += (_, _) =>
        {
            if (_preset.SelectedItem is Preset p && p.Code.Length > 0) { _code.Text = p.Code; _nameAr.Text = p.Ar; _nameEn.Text = p.En; }
        };
        foreach (var box in new[] { _code, _nameAr, _nameEn, _factor })
        {
            box.Height = 40; box.FontSize = 13; box.VerticalContentAlignment = VerticalAlignment.Center; box.Padding = new Thickness(8, 0, 8, 0);
        }
        _code.MaxLength = 30; _nameAr.MaxLength = 100; _nameEn.MaxLength = 100; _factor.Text = "1";
        _isBase.Content = AppLanguage.R("ProductUnits_BaseUnitFactor1"); _isBase.VerticalAlignment = VerticalAlignment.Center;
        _isBase.Checked += (_, _) => { _factor.Text = "1"; _factor.IsEnabled = false; };
        _isBase.Unchecked += (_, _) => _factor.IsEnabled = true;
        _allowPurchase.Content = AppLanguage.R("ProductUnits_AllowedForPurchase"); _allowPurchase.IsChecked = true; _allowPurchase.VerticalAlignment = VerticalAlignment.Center;
        _allowSale.Content = AppLanguage.R("ProductUnits_AllowedForSale"); _allowSale.IsChecked = true; _allowSale.VerticalAlignment = VerticalAlignment.Center;

        var add = UiKit.PrimaryButton("Plus", AppLanguage.R("ProductUnits_AddUnit"));
        add.Margin = new Thickness(0, 24, 0, 0);
        add.Click += async (_, _) => await AddUnitAsync();

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        UIElement Field(string label, UIElement control, double width)
        {
            var s = new StackPanel { Width = width, Margin = new Thickness(0, 0, 10, 0) };
            s.Children.Add(Label(label)); s.Children.Add(control);
            return s;
        }
        row.Children.Add(Field(AppLanguage.R("ProductUnits_QuickPick_2"), _preset, 150));
        row.Children.Add(Field(AppLanguage.R("ProductUnits_Code"), _code, 110));
        row.Children.Add(Field(AppLanguage.R("ProductUnits_ArabicName"), _nameAr, 150));
        row.Children.Add(Field(AppLanguage.R("ProductUnits_EnglishName"), _nameEn, 150));
        row.Children.Add(Field(AppLanguage.R("ProductUnits_FactorToBaseUnit"), _factor, 150));

        var flags = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        _isBase.Margin = new Thickness(0, 0, 18, 0); _allowPurchase.Margin = new Thickness(0, 0, 18, 0);
        flags.Children.Add(_isBase); flags.Children.Add(_allowPurchase); flags.Children.Add(_allowSale);

        var stack = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Line, Margin = new Thickness(0, 0, 0, 12) });
        stack.Children.Add(new TextBlock { Text = AppLanguage.R("ProductUnits_AddAUnit"), FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, FontSize = 14 });
        stack.Children.Add(row);
        stack.Children.Add(flags);
        stack.Children.Add(add);
        return stack;
    }

    private async System.Threading.Tasks.Task RefreshUnitsAsync()
    {
        if (Api.ApiMode.IsEnabled)
            _units = (await Api.ApiMode.Client.GetAsync<List<UnitRow>>($"api/products/{_productId}/units") ?? new List<UnitRow>()).OrderBy(u => u.ConversionToBase).ToList();
        else
            _units = (await _db.ProductUnits.AsNoTracking().Where(u => u.ProductId == _productId).OrderBy(u => u.ConversionToBase).ToListAsync())
                .Select(u => new UnitRow(u.Id, u.Code, u.NameAr, u.NameEn, u.ConversionToBase, u.IsBase, u.AllowPurchase, u.AllowSale, u.IsActive)).ToList();
        var units = _units;
        var columns = new List<TableColumn<UnitRow>>
        {
            new(AppLanguage.R("ProductUnits_Code"), 1.0, (u, _) => UiKit.Text(u.Code)),
            new(AppLanguage.R("ProductUnits_Arabic"), 1.2, (u, _) => UiKit.Text(u.NameAr)),
            new(AppLanguage.R("ProductUnits_English"), 1.2, (u, _) => UiKit.Text(u.NameEn)),
            new(AppLanguage.R("ProductUnits_Factor"), 0.9, (u, _) => UiKit.Text(u.ConversionToBase.ToString("0.####"))),
            new(AppLanguage.R("ProductUnits_Base"), 0.7, (u, _) => UiKit.Text(u.IsBase ? "✓" : "-")),
            new(AppLanguage.R("ProductUnits_Purchase"), 0.8, (u, _) => UiKit.Text(u.AllowPurchase ? "✓" : "-")),
            new(AppLanguage.R("ProductUnits_Sale"), 0.7, (u, _) => UiKit.Text(u.AllowSale ? "✓" : "-")),
            new(AppLanguage.R("Employees_Status"), 1.0, (u, _) => UiKit.Chip(u.IsActive ? AppLanguage.R("ProductUnits_Active") : AppLanguage.R("ProductUnits_Inactive"), u.IsActive ? "green" : "gray")),
            new(AppLanguage.R("Employees_Actions"), 0.9, (u, _) => ToggleCell(u)),
        };
        var table = new PagedTable<UnitRow>(columns, AppLanguage.R("ProductUnits_Units"),
            AppLanguage.R("ProductUnits_NoUnitsDefinedTheProduct"));
        table.SetItems(units);
        _tableHost.Children.Clear();
        _tableHost.Children.Add(table);
    }

    private FrameworkElement ToggleCell(UnitRow unit)
    {
        var button = unit.IsActive
            ? UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), AppLanguage.R("ProductUnits_DeactivateUnit"))
            : UiKit.IconButton("Check", UiKit.B("#D7F0DE"), UiKit.B("#2B7A43"), AppLanguage.R("ProductUnits_ActivateUnit"));
        button.IsEnabled = _canManage;
        button.Click += async (_, _) => await ToggleAsync(unit.Id);
        return button;
    }

    private async System.Threading.Tasks.Task ToggleAsync(int unitId)
    {
        try
        {
            // Units are never deleted: old purchase orders keep their own frozen copy, and stock history refers to them.
            var unit = _units.First(u => u.Id == unitId);
            if (Api.ApiMode.IsEnabled)
                await Api.ApiMode.Client.PostAsync($"api/units/{unitId}/{(unit.IsActive ? "deactivate" : "activate")}");
            else
                await CatalogFactory.For(_db).SetUnitActiveAsync(unitId, !unit.IsActive);
            Notify(null);
            await RefreshUnitsAsync();
        }
        catch (Exception ex) { Notify(Msg(ex)); }
    }

    private async System.Threading.Tasks.Task AddUnitAsync()
    {
        try
        {
            string code = _code.Text.Trim();
            bool parsed = decimal.TryParse(_factor.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var factor) ||
                          decimal.TryParse(_factor.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out factor);
            if (!parsed)
            {
                Notify(AppLanguage.R("ProductUnits_TheFactorMustBeGreater"));
                return;
            }

            // Required fields, factor, duplicate code, one base unit, permission and audit are all checked by the service.
            if (Api.ApiMode.IsEnabled)
                await Api.ApiMode.Client.PostAsync($"api/products/{_productId}/units", new
                {
                    code, nameAr = _nameAr.Text, nameEn = _nameEn.Text, factor, isBase = _isBase.IsChecked == true,
                    allowPurchase = _allowPurchase.IsChecked == true, allowSale = _allowSale.IsChecked == true
                });
            else
                await CatalogFactory.For(_db).AddUnitAsync(_productId, code, _nameAr.Text, _nameEn.Text, factor, _isBase.IsChecked == true,
                    _allowPurchase.IsChecked == true, _allowSale.IsChecked == true);

            _code.Clear(); _nameAr.Clear(); _nameEn.Clear(); _factor.Text = "1"; _isBase.IsChecked = false; _preset.SelectedIndex = 0;
            Notify(AppLanguage.R("ProductUnits_TheUnitWasAdded"), error: false);
            await RefreshUnitsAsync();
        }
        catch (Exception ex) { Notify(Msg(ex)); }
    }

    private async System.Threading.Tasks.Task SavePurchasingInfoAsync()
    {
        try
        {
            var chosen = _supplier.SelectedItem as SupplierItem;
            if (Api.ApiMode.IsEnabled)
                await Api.ApiMode.Client.PutAsync($"api/products/{_productId}/purchasing", new { manufacturer = _manufacturer.Text, preferredSupplierId = chosen?.Id });
            else
                await CatalogFactory.For(_db).SavePurchasingInfoAsync(_productId, _manufacturer.Text, chosen?.Id);
            Notify(AppLanguage.R("ProductUnits_PurchasingDataSaved"), error: false);
        }
        catch (Exception ex) { Notify(Msg(ex)); }
    }
}
