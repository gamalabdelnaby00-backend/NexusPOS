using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Inventory balances, built like the other modules (title, toolbar card, paged table).</summary>
public sealed class InventoryPage : UserControl
{
    private sealed record Row(int Id, string Code, string Name, string Barcode, decimal Quantity, decimal MinStock, string Unit, decimal Cost);

    private readonly AppDbContext _db;
    private readonly bool _lowStockOnly;
    private IReadOnlyList<Row> _all = Array.Empty<Row>();
    private readonly TextBox _search;
    private readonly ComboBox _stockFilter;
    private readonly PagedTable<Row> _table;

    /// <param name="lowStockOnly">The low-stock list: only items at or below their reorder level, without the stocktaking button and the stock filter.</param>
    /// <param name="title">Page title; defaults to Inventory.</param>
    public InventoryPage(AppDbContext db, bool lowStockOnly = false, string? title = null)
    {
        _db = db;
        _lowStockOnly = lowStockOnly;
        var stocktaking = UiKit.PrimaryButton("Check", AppLanguage.R("Inv_Stocktaking"));
        stocktaking.Click += (_, _) => OpenStocktaking();
        _stockFilter = UiKit.Combo(new[] { AppLanguage.R("Inv_AllStock"), AppLanguage.R("Inv_LowOnly"), AppLanguage.R("Inv_OutOnly") });
        _stockFilter.SelectedIndex = 0;
        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("Inv_SearchItem"));
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();
        _stockFilter.SelectionChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        for (int i = 0; i < 2; i++) toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _stockFilter.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        var parts = lowStockOnly ? new FrameworkElement[] { searchRoot } : new FrameworkElement[] { stocktaking, _stockFilter, searchRoot };
        if (lowStockOnly) { toolbar.ColumnDefinitions.Clear(); toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); searchRoot.Margin = new Thickness(0); }
        for (int i = 0; i < parts.Length; i++) { Grid.SetColumn(parts[i], i); toolbar.Children.Add(parts[i]); }

        var columns = new List<TableColumn<Row>>
        {
            new("#", 0.6, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("Col_Code"), 1.0, (r, _) => UiKit.Text(r.Code)),
            new(AppLanguage.R("Products_Product"), 2.2, (r, _) => UiKit.Text(r.Name, 14, UiKit.Ink, FontWeights.Medium)),
            new(AppLanguage.R("Products_Barcode"), 1.6, (r, _) => UiKit.Text(r.Barcode)),
            new(AppLanguage.R("Products_Quantity"), 1.0, (r, _) => UiKit.Text(r.Quantity.ToString("0.##"), 13, r.Quantity <= r.MinStock ? UiKit.B("#C23B3B") : UiKit.Ink, r.Quantity <= r.MinStock ? FontWeights.Bold : FontWeights.Normal)),
            new(AppLanguage.R("Products_ReorderLevel"), 1.2, (r, _) => UiKit.Text(r.MinStock.ToString("0.##"))),
            new(AppLanguage.R("Inv_Unit"), 1.0, (r, _) => UiKit.Text(r.Unit)),
            new(AppLanguage.R("Inv_CostPrice"), 1.2, (r, _) => UiKit.Text(r.Cost.ToString("N2"))),
            new(AppLanguage.R("Inv_StockValue"), 1.3, (r, _) => UiKit.Text((r.Quantity * r.Cost).ToString("N2"))),
            new(AppLanguage.R("Employees_Status"), 1.2, (r, _) => StatusChip(r)),
        };
        _table = new PagedTable<Row>(columns, AppLanguage.R("Inv_Items"), AppLanguage.R("Inv_NoItems"));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Inventory", title ?? AppLanguage.R("Main_Inventory")));
        stack.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += (_, _) => LoadRows();
    }

    private static FrameworkElement StatusChip(Row r) =>
        r.Quantity <= 0m ? UiKit.Chip(AppLanguage.R("Inv_StatusOut"), "red")
        : r.Quantity <= r.MinStock ? UiKit.Chip(AppLanguage.R("Inv_StatusLow"), "orange")
        : UiKit.Chip(AppLanguage.R("Inv_StatusAvailable"), "green");

    private void OpenStocktaking()
    {
        try
        {
            var window = new StockCountsWindow { Owner = Window.GetWindow(this) };
            window.ShowDialog();
            if (window.Changed) LoadRows();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Products_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed record ApiBalance(int Id, string Code, string Name, string Barcode, decimal Quantity, decimal MinStock, string Unit, decimal? CostPrice);

    private async void LoadRows()
    {
        try
        {
            if (Api.ApiMode.IsEnabled)
            {
                var fromApi = await Api.ApiMode.Client.GetAsync<List<ApiBalance>>(_lowStockOnly ? "api/inventory/balances?lowOnly=true" : "api/inventory/balances")
                              ?? new List<ApiBalance>();
                _all = fromApi.Select(x => new Row(x.Id, x.Code, x.Name, x.Barcode, x.Quantity, x.MinStock, x.Unit, x.CostPrice ?? 0m)).ToList();
                ApplyFilter();
                return;
            }

            // Left join: a product without a balance row still appears, with zero stock.
            var rows = (from p in _db.Products.AsNoTracking()
                        join balance in _db.StockBalances.AsNoTracking() on p.Id equals balance.ProductId into balances
                        from b in balances.DefaultIfEmpty()
                        orderby p.Name
                        select new { p.Id, p.Code, p.Name, p.Barcode, Quantity = b == null ? 0m : b.Quantity, p.MinStock, p.UnitOfMeasure, p.CostPrice }).ToList();
            _all = rows.Select(x => new Row(x.Id, x.Code, x.Name, x.Barcode, x.Quantity, x.MinStock, x.UnitOfMeasure.ToString(), x.CostPrice)).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<Row>());
            MessageBox.Show(Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex),
                AppLanguage.R("Products_ScreenLoadingError"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyFilter()
    {
        if (_table is null || _all is null) return;
        string term = _search.Text.Trim();
        int filter = _stockFilter.SelectedIndex;   // 0 all, 1 low, 2 out
        _table.SetItems(_all.Where(r =>
            (!_lowStockOnly || r.Quantity <= r.MinStock) &&
            (filter == 0 || (filter == 1 && r.Quantity > 0m && r.Quantity <= r.MinStock) || (filter == 2 && r.Quantity <= 0m)) &&
            (term.Length == 0 ||
             r.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             r.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             r.Barcode.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList());
    }
}
