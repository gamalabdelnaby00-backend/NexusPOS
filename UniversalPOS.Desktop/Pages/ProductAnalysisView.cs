using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Reporting;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// Product sales analysis (part of the Reports screen): best and worst sellers, quantities, sales value, average sales,
/// stock cover and a performance class for every product, for any period and branch. Everything is computed from the
/// completed sales (net of completed returns) and the stock balances in the database.
/// Sales have no branch of their own: the branch of a sale is the branch of the cashier who made it.
/// </summary>
public sealed class ProductAnalysisView : UserControl
{
    private readonly AppDbContext _db;
    private readonly DatePicker _fromPicker = new(), _toPicker = new();
    private readonly ComboBox _periodBox, _branchBox, _categoryBox, _sortBox;
    private readonly TextBox _search;
    private readonly TextBlock _message = new() { Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _loading = new() { Foreground = UiKit.Muted, FontSize = 13, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
    private readonly UniformGrid _kpis = new() { Columns = 4, Margin = new Thickness(0, 0, 0, 16) };
    private readonly Border _topHost = new(), _leastHost = new(), _pieHost = new(), _trendHost = new();
    private readonly PagedTable<ProductSalesRow> _table;

    private readonly List<(int Id, string Name)> _branches = new();
    private List<string> _categoryNames = new();
    private List<SaleLineFact> _facts = new();
    private List<ProductFact> _products = new();
    private ProductSalesAnalysis? _analysis;
    private DateTime _from, _to;
    private bool _suppress, _busy, _initialized;

    public ProductAnalysisView(AppDbContext db)
    {
        _db = db;

        _periodBox = UiKit.Combo(new[]
        {
            AppLanguage.R("ProductAnalysis_Today"), AppLanguage.R("ProductAnalysis_Last7Days"), AppLanguage.R("ProductAnalysis_Last30Days"),
            AppLanguage.R("ProductAnalysis_Last90Days"), AppLanguage.R("ProductAnalysis_ThisMonth"), AppLanguage.R("ProductAnalysis_CustomPeriod")
        }, 170);
        _periodBox.SelectedIndex = 2;

        foreach (var picker in new[] { _fromPicker, _toPicker })
        {
            picker.Height = 42; picker.Width = 150; picker.FontSize = 13; picker.VerticalContentAlignment = VerticalAlignment.Center;
        }

        _branchBox = UiKit.Combo(new[] { AppLanguage.R("ProductAnalysis_AllBranches") }, 170);
        _categoryBox = UiKit.Combo(new[] { AppLanguage.R("ProductAnalysis_AllCategories") }, 170);
        _sortBox = UiKit.Combo(new[]
        {
            AppLanguage.R("ProductAnalysis_HighestSalesValue"), AppLanguage.R("ProductAnalysis_LowestSalesValue"),
            AppLanguage.R("ProductAnalysis_HighestQuantity"), AppLanguage.R("ProductAnalysis_LowestQuantity"),
            AppLanguage.R("ProductAnalysis_HighestDailyRate"), AppLanguage.R("ProductAnalysis_LowestStock"),
            AppLanguage.R("ProductAnalysis_NameAZ")
        }, 190);
        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("ProductAnalysis_SearchByProductNameOr"), 260);
        _search = searchBox;

        var columns = new List<TableColumn<ProductSalesRow>>
        {
            new("#", 0.45, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("ProductAnalysis_Code"), 0.9, (r, _) => UiKit.Text(r.Code, 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("ProductAnalysis_Product"), 2.0, (r, _) => UiKit.Text(r.Name), HorizontalAlignment.Left),
            new(AppLanguage.R("ProductAnalysis_Category"), 1.1, (r, _) => UiKit.Text(string.IsNullOrEmpty(r.CategoryName) ? "-" : r.CategoryName)),
            new(AppLanguage.R("ProductAnalysis_QtySold"), 1.0, (r, _) => UiKit.Text(r.QuantitySold.ToString("0.###"))),
            new(AppLanguage.R("ProductAnalysis_SalesValue"), 1.1, (r, _) => UiKit.Text(r.SalesAmount.ToString("N2"), 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("ProductAnalysis_Share"), 0.7, (r, _) => UiKit.Text(r.SalesAmount > 0m ? r.SharePercent.ToString("0.#") + "%" : "-")),
            new(AppLanguage.R("ProductAnalysis_AvgDailyQty"), 1.1, (r, _) => UiKit.Text(r.QuantitySold > 0m ? r.AverageDailyQuantity.ToString("0.###") : "-")),
            new(AppLanguage.R("ProductAnalysis_AvgPrice"), 0.9, (r, _) => UiKit.Text(r.QuantitySold > 0m ? r.AveragePrice.ToString("N2") : "-")),
            new(AppLanguage.R("ProductAnalysis_StockNow"), 0.9, (r, _) => UiKit.Text(r.Stock.ToString("0.###"))),
            new(AppLanguage.R("ProductAnalysis_CoverDays"), 0.9, (r, _) => UiKit.Text(r.DaysOfCover is decimal d ? d.ToString("0.#") : "-")),
            new(AppLanguage.R("ProductAnalysis_Class"), 1.3, (r, _) => UiKit.Chip(PerformanceText(r.Performance), PerformanceKind(r.Performance))),
        };
        _table = new PagedTable<ProductSalesRow>(columns, AppLanguage.R("ProductAnalysis_Products"), AppLanguage.R("ProductAnalysis_NoMatchingProducts"));

        // ---- filters
        var filters = new WrapPanel { Orientation = Orientation.Horizontal };
        filters.Children.Add(Labeled(AppLanguage.R("ProductAnalysis_Period"), _periodBox));
        filters.Children.Add(Labeled(AppLanguage.R("ProductAnalysis_From"), _fromPicker));
        filters.Children.Add(Labeled(AppLanguage.R("ProductAnalysis_To"), _toPicker));
        filters.Children.Add(Labeled(AppLanguage.R("Employees_Branch"), _branchBox));
        filters.Children.Add(Labeled(AppLanguage.R("ProductAnalysis_Category"), _categoryBox));

        var tableTools = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        searchRoot.Margin = new Thickness(0, 0, 12, 0);
        tableTools.Children.Add(searchRoot);
        tableTools.Children.Add(Labeled(AppLanguage.R("ProductAnalysis_SortBy"), _sortBox, inline: true));

        var topRow = TwoColumns(Section(AppLanguage.R("ProductAnalysis_Top10ProductsBySales"), _topHost),
            Section(AppLanguage.R("ProductAnalysis_Bottom10ProductsAmongThose"), _leastHost));
        var middleRow = TwoColumns(Section(AppLanguage.R("ProductAnalysis_ProductsByPerformance"), _pieHost),
            Section(AppLanguage.R("ProductAnalysis_SalesDuringThePeriod"), _trendHost));

        var tableCard = Section(AppLanguage.R("ProductAnalysis_ProductDetails"), new StackPanel { Children = { tableTools, _table } });
        tableCard.Margin = new Thickness(0, 16, 0, 0);

        var root = new StackPanel();
        root.Children.Add(UiKit.Card(filters, 18));
        root.Children.Add(new Border { Height = 12 });
        root.Children.Add(_message);
        root.Children.Add(_loading);
        root.Children.Add(_kpis);
        root.Children.Add(topRow);
        root.Children.Add(new Border { Height = 16 });
        root.Children.Add(middleRow);
        root.Children.Add(tableCard);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root, Padding = new Thickness(0, 0, 4, 0) };

        _periodBox.SelectionChanged += async (_, _) =>
        {
            if (_suppress) return;
            ApplyPreset();
            await ReloadAsync();
        };
        _fromPicker.SelectedDateChanged += async (_, _) => await OnCustomDateAsync();
        _toPicker.SelectedDateChanged += async (_, _) => await OnCustomDateAsync();
        _branchBox.SelectionChanged += async (_, _) => { if (!_suppress) await ReloadAsync(); };
        _categoryBox.SelectionChanged += (_, _) => { if (!_suppress) Recompute(); };
        _sortBox.SelectionChanged += (_, _) => { if (!_suppress) ApplyTable(); };
        _search.TextChanged += (_, _) => ApplyTable();

        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            await LoadBranchesAsync();
            ApplyPreset();
            await ReloadAsync();
        };
    }

    // ------------------------------------------------------------------ small layout helpers

    private static FrameworkElement Labeled(string label, FrameworkElement control, bool inline = false)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 14, 8) };
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(control);
        if (inline) panel.Margin = new Thickness(0, 0, 0, 0);
        return panel;
    }

    private static Border Section(string title, UIElement body)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Line, Margin = new Thickness(0, 10, 0, 12) });
        stack.Children.Add(body);
        return UiKit.Card(stack, 18);
    }

    private static UIElement TwoColumns(UIElement first, UIElement second)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (first is FrameworkElement f) f.Margin = new Thickness(0, 0, 8, 0);
        if (second is FrameworkElement s) s.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(second, 1);
        grid.Children.Add(first);
        grid.Children.Add(second);
        return grid;
    }

    private static Border Kpi(string icon, string title, string value, string? note, string accent, string border, string background, string iconBg)
    {
        var accentBrush = UiKit.B(accent);
        var iconBox = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(12), Background = UiKit.B(iconBg), VerticalAlignment = VerticalAlignment.Top,
            Child = new Viewbox { Margin = new Thickness(11), Child = UiKit.Icon(icon, 24, accentBrush) }
        };
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = accentBrush });
        texts.Children.Add(new TextBlock { Text = value, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = accentBrush, Margin = new Thickness(0, 4, 0, 0) });
        if (note is not null)
            texts.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = UiKit.Muted, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(iconBox);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        return new Border
        {
            Background = UiKit.B(background), BorderBrush = UiKit.B(border), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16), Margin = new Thickness(6, 0, 6, 0), Child = grid
        };
    }

    /// <summary>Horizontal bars drawn with plain elements: the label, a bar proportional to the value, the value.</summary>
    private static UIElement BarList(IReadOnlyList<(string Label, decimal Value)> items, string colorHex)
    {
        if (items.Count == 0) return EmptyText(AppLanguage.R("ProductAnalysis_NoSalesInThisPeriod"));

        decimal max = items.Max(i => i.Value);
        if (max <= 0m) max = 1m;
        var stack = new StackPanel();
        foreach (var item in items)
        {
            double fraction = Math.Min(1.0, Math.Max(0.02, (double)(item.Value / max)));
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock { Text = item.Label, FontSize = 12.5, Foreground = UiKit.Ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = item.Label };

            var bar = new Grid { Height = 14, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - fraction, GridUnitType.Star) });
            bar.Children.Add(new Border { Background = UiKit.B(colorHex), CornerRadius = new CornerRadius(7) });
            Grid.SetColumn(bar, 1);

            var value = UiKit.Text(item.Value.ToString("N2"), 12.5, UiKit.Ink, FontWeights.SemiBold);
            value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(value, 2);

            row.Children.Add(label); row.Children.Add(bar); row.Children.Add(value);
            stack.Children.Add(row);
        }
        return stack;
    }

    private static TextBlock EmptyText(string text) => new()
    {
        Text = text, Foreground = UiKit.Muted, Margin = new Thickness(0, 40, 0, 40), HorizontalAlignment = HorizontalAlignment.Center
    };

    private static string PerformanceText(ProductPerformance p) => p switch
    {
        ProductPerformance.Top => AppLanguage.R("ProductAnalysis_TopSeller"),
        ProductPerformance.Medium => AppLanguage.R("ProductAnalysis_Medium"),
        ProductPerformance.Weak => AppLanguage.R("ProductAnalysis_Weak"),
        _ => AppLanguage.R("ProductAnalysis_NoSales")
    };

    private static string PerformanceKind(ProductPerformance p) => p switch
    {
        ProductPerformance.Top => "green",
        ProductPerformance.Medium => "orange",
        ProductPerformance.Weak => "red",
        _ => "gray"
    };

    // ------------------------------------------------------------------ filters

    private async Task LoadBranchesAsync()
    {
        _suppress = true;
        try
        {
            _branches.Clear();
            var branches = Api.ApiMode.IsEnabled
                ? (await Api.ApiMode.Client.GetAsync<List<ApiBranch>>("api/reports/product-analysis/branches") ?? new List<ApiBranch>())
                    .Select(b => (b.Id, b.Name)).ToList()
                : _db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => new { b.Id, b.Name }).ToList()
                    .Select(b => (b.Id, b.Name)).ToList();
            foreach (var branch in branches) _branches.Add(branch);
            _branchBox.Items.Clear();
            _branchBox.Items.Add(AppLanguage.R("ProductAnalysis_AllBranches"));
            foreach (var branch in _branches) _branchBox.Items.Add(branch.Name);
            _branchBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            _suppress = false;
        }
    }

    private void ApplyPreset()
    {
        var today = DateTime.Today;
        (DateTime from, DateTime to)? range = _periodBox.SelectedIndex switch
        {
            0 => (today, today),
            1 => (today.AddDays(-6), today),
            2 => (today.AddDays(-29), today),
            3 => (today.AddDays(-89), today),
            4 => (new DateTime(today.Year, today.Month, 1), today),
            _ => null
        };
        if (range is null) return;

        _suppress = true;
        _fromPicker.SelectedDate = range.Value.from;
        _toPicker.SelectedDate = range.Value.to;
        _suppress = false;
    }

    private async Task OnCustomDateAsync()
    {
        if (_suppress || !_initialized) return;
        _suppress = true;
        _periodBox.SelectedIndex = 5;
        _suppress = false;
        await ReloadAsync();
    }

    private void SetEnabled(bool enabled)
    {
        foreach (UIElement element in new UIElement[] { _periodBox, _fromPicker, _toPicker, _branchBox, _categoryBox })
            element.IsEnabled = enabled;
    }

    // ------------------------------------------------------------------ loading

    private async Task ReloadAsync()
    {
        if (_busy) return;
        _busy = true;
        SetEnabled(false);
        _message.Visibility = Visibility.Collapsed;
        _loading.Text = AppLanguage.R("ProductAnalysis_LoadingData");
        _loading.Visibility = Visibility.Visible;

        try
        {
            var fromDate = (_fromPicker.SelectedDate ?? DateTime.Today).Date;
            var toDate = (_toPicker.SelectedDate ?? DateTime.Today).Date;
            if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);
            int? branchId = _branchBox.SelectedIndex > 0 && _branchBox.SelectedIndex <= _branches.Count ? _branches[_branchBox.SelectedIndex - 1].Id : null;

            var data = Api.ApiMode.IsEnabled
                ? await LoadDataFromApiAsync(fromDate, toDate, branchId)
                : await Task.Run(() => LoadData(fromDate, toDate, branchId));
            _from = fromDate; _to = toDate;
            _facts = data.Facts;
            _products = data.Products;

            // categories of the loaded products (the selection is kept when it still exists)
            string? previous = _categoryBox.SelectedIndex > 0 && _categoryBox.SelectedIndex <= _categoryNames.Count ? _categoryNames[_categoryBox.SelectedIndex - 1] : null;
            _categoryNames = _products.Select(p => p.CategoryName).Where(c => !string.IsNullOrEmpty(c)).Distinct().OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
            _suppress = true;
            _categoryBox.Items.Clear();
            _categoryBox.Items.Add(AppLanguage.R("ProductAnalysis_AllCategories"));
            foreach (var name in _categoryNames) _categoryBox.Items.Add(name);
            int index = previous is null ? -1 : _categoryNames.IndexOf(previous);
            _categoryBox.SelectedIndex = index >= 0 ? index + 1 : 0;
            _suppress = false;

            Recompute();
        }
        catch (Exception ex)
        {
            _suppress = false;
            ShowError(ex);
        }
        finally
        {
            _loading.Visibility = Visibility.Collapsed;
            SetEnabled(true);
            _busy = false;
        }
    }

    private sealed record ApiBranch(int Id, string Name);
    private sealed record ApiAnalysisData(List<SaleLineFact> Facts, List<ProductFact> Products);

    /// <summary>API mode: the server reads the period (net of returns); the ranking below is still computed here by the shared analyzer.</summary>
    private static async Task<(List<SaleLineFact> Facts, List<ProductFact> Products)> LoadDataFromApiAsync(DateTime fromDate, DateTime toDate, int? branchId)
    {
        string path = $"api/reports/product-analysis/data?from={fromDate:yyyy-MM-dd}&to={toDate:yyyy-MM-dd}" + (branchId is int b ? $"&branchId={b}" : "");
        var data = await Api.ApiMode.Client.GetAsync<ApiAnalysisData>(path) ?? new ApiAnalysisData(new(), new());
        return (data.Facts, data.Products);
    }

    private void ShowError(Exception ex)
    {
        _message.Text = Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex);
        _message.Visibility = Visibility.Visible;
    }

    /// <summary>Reads the sales, returns, products and stock of the period. Runs off the UI thread.</summary>
    private (List<SaleLineFact> Facts, List<ProductFact> Products) LoadData(DateTime fromDate, DateTime toDate, int? branchId)
    {
        DateTime end = toDate.AddDays(1);

        // Sales carry no branch: it is the branch of the cashier (user -> employee -> branch, or the first active branch).
        int? firstBranch = _db.Branches.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Id).Select(b => (int?)b.Id).FirstOrDefault();
        var employeeBranch = _db.Employees.AsNoTracking().Select(e => new { e.Id, e.BranchId }).ToDictionary(e => e.Id, e => e.BranchId);
        var userBranch = _db.Users.AsNoTracking().Select(u => new { u.Id, u.EmployeeId }).ToList()
            .ToDictionary(u => u.Id, u => u.EmployeeId is int employeeId && employeeBranch.TryGetValue(employeeId, out var branch) ? (int?)branch : firstBranch);
        int? BranchOf(int? userId) => userId is int id && userBranch.TryGetValue(id, out var found) ? found : firstBranch;

        // completed sales only: drafts and cancelled invoices never count
        var saleRows = (from s in _db.Sales.AsNoTracking()
                        where s.Status == SaleReturnStatus.Completed && s.SaleDate >= fromDate && s.SaleDate < end
                        from i in s.Items
                        select new { SaleId = s.Id, s.UserId, s.SaleDate, i.ProductId, i.Quantity, i.UnitPrice }).ToList();

        var facts = saleRows
            .Where(r => branchId is null || BranchOf(r.UserId) == branchId)
            .Select(r => new SaleLineFact(r.SaleId, r.ProductId, r.SaleDate, r.Quantity, decimal.Round(r.UnitPrice * r.Quantity, 2, MidpointRounding.AwayFromZero)))
            .ToList();

        // completed returns in the period reduce what was sold (the branch is the one of the original sale)
        DateTime fromUtc = fromDate.ToUniversalTime(), endUtc = end.ToUniversalTime();
        var returnRows = (from r in _db.SaleReturns.AsNoTracking()
                          where r.Status == SaleReturnStatus.Completed && r.CreatedAtUtc >= fromUtc && r.CreatedAtUtc < endUtc
                          from i in r.Items
                          select new { r.SaleId, r.CreatedAtUtc, i.ProductId, i.Quantity, i.UnitRefund }).ToList();
        var returnedSaleIds = returnRows.Select(r => r.SaleId).Distinct().ToList();
        var saleUsers = _db.Sales.AsNoTracking().Where(s => returnedSaleIds.Contains(s.Id)).Select(s => new { s.Id, s.UserId }).ToDictionary(s => s.Id, s => s.UserId);
        foreach (var r in returnRows)
        {
            saleUsers.TryGetValue(r.SaleId, out var userId);
            if (branchId is not null && BranchOf(userId) != branchId) continue;
            facts.Add(new SaleLineFact(r.SaleId, r.ProductId, r.CreatedAtUtc.ToLocalTime(), -r.Quantity,
                -decimal.Round(r.Quantity * r.UnitRefund, 2, MidpointRounding.AwayFromZero)));
        }

        var categories = _db.Categories.AsNoTracking().ToDictionary(c => c.Id, c => c.Name);
        var productRows = (from p in _db.Products.AsNoTracking()
                           select new
                           {
                               p.Id, p.Code, p.Name, p.CategoryId, p.IsActive,
                               Stock = _db.StockBalances.Where(b => b.ProductId == p.Id).Select(b => (decimal?)b.Quantity).FirstOrDefault() ?? 0m
                           }).ToList();
        var soldIds = facts.Select(f => f.ProductId).ToHashSet();
        var products = productRows
            .Where(p => p.IsActive || soldIds.Contains(p.Id))
            .Select(p => new ProductFact(p.Id, p.Code, p.Name, p.CategoryId, categories.TryGetValue(p.CategoryId, out var categoryName) ? categoryName : "", p.Stock))
            .ToList();

        return (facts, products);
    }

    // ------------------------------------------------------------------ analysis and display

    private void Recompute()
    {
        string? category = _categoryBox.SelectedIndex > 0 && _categoryBox.SelectedIndex <= _categoryNames.Count ? _categoryNames[_categoryBox.SelectedIndex - 1] : null;
        var products = category is null ? _products : _products.Where(p => string.Equals(p.CategoryName, category, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var ids = products.Select(p => p.ProductId).ToHashSet();
        var facts = _facts.Where(f => ids.Contains(f.ProductId)).ToList();

        int days = (_to - _from).Days + 1;
        _analysis = ProductSalesAnalyzer.Analyze(facts, products, days);
        var summary = _analysis.Summary;

        _kpis.Children.Clear();
        _kpis.Children.Add(Kpi("Bag", AppLanguage.R("ProductAnalysis_TotalSalesValue"), summary.TotalAmount.ToString("N2"),
            UiKit.T($"{summary.Days} يوم (بعد خصم المرتجعات)", $"{summary.Days} day(s), net of returns"), "#1F5FBF", "#BBD3F2", "#F7FAFF", "#DCEAFB"));
        _kpis.Children.Add(Kpi("Box", AppLanguage.R("ProductAnalysis_TotalQuantitySold"), summary.TotalQuantity.ToString("0.###"),
            null, "#2B8A57", "#BFE5CF", "#F6FCF8", "#D8F1E2"));
        _kpis.Children.Add(Kpi("Cart", AppLanguage.R("ProductAnalysis_ProductsSold"), summary.ProductsSold.ToString("N0"),
            UiKit.T($"من أصل {summary.ProductsTotal:N0} منتج", $"out of {summary.ProductsTotal:N0} products"), "#6B46C1", "#D5C8F0", "#FAF8FF", "#E7DEFA"));
        _kpis.Children.Add(Kpi("Trend", AppLanguage.R("ProductAnalysis_AverageSalesPerProduct"), summary.AverageAmountPerSoldProduct.ToString("N2"),
            AppLanguage.R("ProductAnalysis_SoldProductsOnly"), "#D9780B", "#F6D9A8", "#FFFBF3", "#FBE8C6"));

        var sold = _analysis.Rows.Where(r => r.Performance != ProductPerformance.NoSales).ToList();
        _topHost.Child = BarList(sold.OrderByDescending(r => r.SalesAmount).ThenBy(r => r.Name).Take(10).Select(r => (r.Name, r.SalesAmount)).ToList(), "#1E88F2");
        _leastHost.Child = BarList(sold.OrderBy(r => r.SalesAmount).ThenBy(r => r.Name).Take(10).Select(r => (r.Name, r.SalesAmount)).ToList(), "#EF5B5B");

        _pieHost.Child = PerformancePie(_analysis.Rows);
        _trendHost.Child = TrendChart(facts);

        ApplyTable();
    }

    private UIElement PerformancePie(IReadOnlyList<ProductSalesRow> rows)
    {
        var order = new[] { ProductPerformance.Top, ProductPerformance.Medium, ProductPerformance.Weak, ProductPerformance.NoSales };
        var slices = order.Select(p => (Label: PerformanceText(p), Value: (double)rows.Count(r => r.Performance == p))).ToList();
        double total = slices.Sum(s => s.Value);
        if (total <= 0) return EmptyText(AppLanguage.R("ProductAnalysis_NoProducts"));

        var pie = new PieChart { Width = 160, Height = 160, VerticalAlignment = VerticalAlignment.Center };
        pie.SetSlices(slices);

        var legend = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < slices.Count; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = UiKit.B(PieChart.Palette[i % PieChart.Palette.Length]), VerticalAlignment = VerticalAlignment.Center };
            var name = UiKit.Text(slices[i].Label, 13);
            name.Margin = new Thickness(8, 0, 12, 0);
            var count = UiKit.Text($"{slices[i].Value:N0}  ({slices[i].Value / total:0%})", 13, UiKit.Muted);
            Grid.SetColumn(name, 1); Grid.SetColumn(count, 2);
            row.Children.Add(dot); row.Children.Add(name); row.Children.Add(count);
            legend.Children.Add(row);
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(legend);
        Grid.SetColumn(pie, 1);
        grid.Children.Add(pie);
        return grid;
    }

    private UIElement TrendChart(IReadOnlyList<SaleLineFact> facts)
    {
        if (facts.Count == 0) return EmptyText(AppLanguage.R("ProductAnalysis_NoSalesInThisPeriod"));

        // one point per day, or per week when the period is long
        int step = (_to - _from).Days + 1 <= 31 ? 1 : 7;
        DateTime end = _to.AddDays(1);
        var points = new List<(string, double)>();
        for (var day = _from; day <= _to; day = day.AddDays(step))
        {
            var next = day.AddDays(step) > end ? end : day.AddDays(step);
            double amount = (double)facts.Where(f => f.Date >= day && f.Date < next).Sum(f => f.Amount);
            points.Add((day.ToString("dd/MM"), amount));
        }

        var chart = new AreaLineChart { Height = 230, Margin = new Thickness(0, 6, 0, 0) };
        chart.SetPoints(points);
        return chart;
    }

    private void ApplyTable()
    {
        if (_analysis is null) return;
        string term = _search.Text.Trim();
        var rows = _analysis.Rows.Where(r => term.Length == 0
            || r.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
            || r.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase));

        IEnumerable<ProductSalesRow> sorted = _sortBox.SelectedIndex switch
        {
            1 => rows.OrderBy(r => r.SalesAmount).ThenBy(r => r.Name),
            2 => rows.OrderByDescending(r => r.QuantitySold).ThenBy(r => r.Name),
            3 => rows.OrderBy(r => r.QuantitySold).ThenBy(r => r.Name),
            4 => rows.OrderByDescending(r => r.AverageDailyQuantity).ThenBy(r => r.Name),
            5 => rows.OrderBy(r => r.Stock).ThenBy(r => r.Name),
            6 => rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderByDescending(r => r.SalesAmount).ThenBy(r => r.Name)
        };
        _table.SetItems(sorted.ToList());
    }
}
