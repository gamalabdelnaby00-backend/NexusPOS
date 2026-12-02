using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Reports dashboard (mockup 1): KPI cards, 7-day sales chart, sales by category and recent transactions.</summary>
public sealed class ReportsPage : UserControl
{
    private sealed record Transaction(DateTime Date, bool IsSale, string Statement, decimal Amount);

    private const int PeriodDays = 30;
    private readonly AppDbContext _db;
    private readonly StackPanel _root = new();

    private readonly ScrollViewer _overview;
    private readonly Border _host = new();
    private readonly Border _overviewTab, _analysisTab;
    private ProductAnalysisView? _analysis;

    public ReportsPage(AppDbContext db)
    {
        _db = db;
        _overview = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _root, Padding = new Thickness(0, 0, 4, 0) };

        // Two tabs: the dashboard, and the product sales analysis (only for people who may see the sales reports).
        _overviewTab = Tab(AppLanguage.R("Reports_Overview"), 0);
        _analysisTab = Tab(AppLanguage.R("Reports_ProductSalesAnalysis"), 1);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        tabs.Children.Add(_overviewTab);
        if (App.Services.GetRequiredService<PermissionChecker>().HasPermission(PermissionCodes.Reports.Sales))
            tabs.Children.Add(_analysisTab);

        var layout = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top);
        layout.Children.Add(tabs);
        layout.Children.Add(_host);
        Content = layout;

        ShowTab(0);
        Loaded += (_, _) => Build();
    }

    private Border Tab(string text, int index)
    {
        var tab = new Border
        {
            Padding = new Thickness(18, 10, 18, 8), Margin = new Thickness(0, 0, 6, 0), Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(0, 0, 0, 3), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent,
            Child = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Muted }
        };
        tab.MouseLeftButtonUp += (_, _) => ShowTab(index);
        return tab;
    }

    private void ShowTab(int index)
    {
        bool analysis = index == 1;
        if (analysis) _analysis ??= new ProductAnalysisView(_db);
        UIElement shown = analysis ? _analysis! : _overview;
        _host.Child = shown;

        foreach (var (tab, selected) in new[] { (_overviewTab, !analysis), (_analysisTab, analysis) })
        {
            tab.BorderBrush = selected ? UiKit.Blue : Brushes.Transparent;
            ((TextBlock)tab.Child).Foreground = selected ? UiKit.DeepBlue : UiKit.Muted;
        }
    }

    /// <summary>Everything the dashboard shows. A figure the user may not see is null.</summary>
    private sealed record ReportData(decimal? SalesNow, decimal? SalesBefore, decimal? ProfitNow, decimal? ProfitBefore,
        decimal? PurchasesNow, decimal? PurchasesBefore, int ProductCount, int ActiveCount,
        List<Transaction> Recent, List<(string Label, double Value)> Categories, List<(string Label, double Value)> Last7);

    // The shape of the API answer (camelCase JSON). The server applies the permissions: a figure the caller may not see is null.
    private sealed record ApiTransaction(DateTime Date, bool IsSale, string Reference, decimal Amount);
    private sealed record ApiPoint(string? Label, double Value);
    private sealed record ApiOverview(decimal? SalesNow, decimal? SalesBefore, decimal? ProfitNow, decimal? ProfitBefore,
        decimal? PurchasesNow, decimal? PurchasesBefore, int ProductCount, int ActiveCount,
        List<ApiTransaction>? Recent, List<ApiPoint>? Categories, List<ApiPoint>? Last7);

    private async void Build()
    {
        _root.Children.Clear();
        try
        {
            // Each figure is shown only to a user who holds the matching report permission (the menu entry only needs one of them).
            var permissions = App.Services.GetRequiredService<PermissionChecker>();
            bool canSales = permissions.HasPermission(PermissionCodes.Reports.Sales);
            bool canProfit = permissions.HasPermission(PermissionCodes.Reports.Profit);
            bool canPurchases = permissions.HasPermission(PermissionCodes.Reports.Purchases);
            if (!canSales && !canProfit && !canPurchases)
                throw new UnauthorizedAccessException(AppLanguage.R("PermissionDenied"));

            var data = Api.ApiMode.IsEnabled ? await LoadFromApiAsync() : LoadFromDatabase(canSales, canProfit, canPurchases);
            Render(data, canSales);
        }
        catch (Exception ex)
        {
            _root.Children.Add(new TextBlock
            {
                Text = Api.ApiMode.IsEnabled ? Api.ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex),
                Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0)
            });
        }
    }

    private async System.Threading.Tasks.Task<ReportData> LoadFromApiAsync()
    {
        var answer = await Api.ApiMode.Client.GetAsync<ApiOverview>($"api/reports/overview?days={PeriodDays}")
            ?? throw new InvalidOperationException("The server returned no report.");
        string Uncategorised(string? label) => string.IsNullOrWhiteSpace(label) ? AppLanguage.R("Reports_Uncategorised") : label;
        string Describe(ApiTransaction t) => t.IsSale
            ? UiKit.T($"فاتورة بيع #{t.Reference}", $"Sales invoice #{t.Reference}")
            : UiKit.T($"فاتورة شراء {t.Reference}", $"Purchase invoice {t.Reference}");
        return new ReportData(answer.SalesNow, answer.SalesBefore, answer.ProfitNow, answer.ProfitBefore, answer.PurchasesNow, answer.PurchasesBefore,
            answer.ProductCount, answer.ActiveCount,
            (answer.Recent ?? new()).Select(t => new Transaction(t.Date.ToLocalTime(), t.IsSale, Describe(t), t.Amount)).ToList(),
            (answer.Categories ?? new()).Select(p => (Uncategorised(p.Label), p.Value)).ToList(),
            (answer.Last7 ?? new()).Select(p => (p.Label ?? "", p.Value)).ToList());
    }

    private ReportData LoadFromDatabase(bool canSales, bool canProfit, bool canPurchases)
    {
            var today = DateTime.Today;
            var from = today.AddDays(-(PeriodDays - 1));
            var previousFrom = today.AddDays(-(2 * PeriodDays - 1));

            // Completed sales only (drafts and cancelled invoices never count). Two periods are loaded so each KPI can show the change.
            var sales = _db.Sales.AsNoTracking().Include(s => s.Items)
                .Where(s => s.Status == SaleReturnStatus.Completed && s.SaleDate >= previousFrom).ToList();
            var products = _db.Products.AsNoTracking().Select(p => new { p.Id, p.CostPrice, p.CategoryId, p.IsActive }).ToList();
            var productById = products.ToDictionary(p => p.Id);
            var categories = _db.Categories.AsNoTracking().ToDictionary(c => c.Id, c => c.Name);

            var previousFromUtc = previousFrom.ToUniversalTime();
            var purchases = (from p in _db.Purchases.AsNoTracking()
                             where p.Status == PurchaseStatus.Received && p.PurchaseDateUtc >= previousFromUtc
                             select new
                             {
                                 p.Id, p.PurchaseDateUtc, p.SupplierInvoiceNumber,
                                 Total = _db.PurchaseItems.Where(i => EF.Property<int>(i, "PurchaseId") == p.Id)
                                     .Select(i => (decimal?)(i.UnitCost * i.Quantity)).Sum() ?? 0m
                             }).ToList();

            // Completed returns reduce the sales and the profit of the period in which the goods came back.
            var returns = _db.SaleReturns.AsNoTracking().Include(r => r.Items)
                .Where(r => r.Status == SaleReturnStatus.Completed && r.CreatedAtUtc >= previousFromUtc).ToList();
            var currentReturns = returns.Where(r => r.CreatedAtUtc.ToLocalTime() >= from).ToList();
            var earlierReturns = returns.Where(r => r.CreatedAtUtc.ToLocalTime() < from).ToList();

            var currentSales = sales.Where(s => s.SaleDate >= from).ToList();
            var earlierSales = sales.Where(s => s.SaleDate < from).ToList();
            decimal salesNow = currentSales.Sum(s => s.TotalAmount) - currentReturns.Sum(r => r.TotalRefund);
            decimal salesBefore = earlierSales.Sum(s => s.TotalAmount) - earlierReturns.Sum(r => r.TotalRefund);

            // The cost recorded on the invoice line when it was sold; older lines (no recorded cost) use the product's current cost.
            decimal Cost(IEnumerable<Sale> list) => list.SelectMany(s => s.Items)
                .Sum(i => (i.UnitCost ?? (productById.TryGetValue(i.ProductId, out var p) ? p.CostPrice : 0m)) * i.Quantity);
            var soldCostByItem = sales.SelectMany(s => s.Items).ToDictionary(i => i.Id, i => i.UnitCost);
            // Only goods that went back on the shelf give their cost back; damaged goods stay a loss.
            decimal ReturnedCost(IEnumerable<SaleReturn> list) => list.SelectMany(r => r.Items).Where(i => i.IsRestockable)
                .Sum(i => (soldCostByItem.TryGetValue(i.SaleItemId, out var sold) && sold.HasValue ? sold.Value
                           : productById.TryGetValue(i.ProductId, out var p) ? p.CostPrice : 0m) * i.Quantity);
            decimal profitNow = salesNow - (Cost(currentSales) - ReturnedCost(currentReturns));
            decimal profitBefore = salesBefore - (Cost(earlierSales) - ReturnedCost(earlierReturns));

            var currentPurchases = purchases.Where(p => p.PurchaseDateUtc.ToLocalTime() >= from).ToList();
            decimal purchasesNow = currentPurchases.Sum(p => p.Total);
            decimal purchasesBefore = purchases.Where(p => p.PurchaseDateUtc.ToLocalTime() < from).Sum(p => p.Total);

            var recent = sales.Select(s => new Transaction(s.SaleDate, true, UiKit.T($"فاتورة بيع #{s.Id}", $"Sales invoice #{s.Id}"), s.TotalAmount))
                .Concat(purchases.Select(p => new Transaction(p.PurchaseDateUtc.ToLocalTime(), false,
                    UiKit.T($"فاتورة شراء {(string.IsNullOrWhiteSpace(p.SupplierInvoiceNumber) ? $"PO-{p.Id:D4}" : p.SupplierInvoiceNumber)}",
                            $"Purchase invoice {(string.IsNullOrWhiteSpace(p.SupplierInvoiceNumber) ? $"PO-{p.Id:D4}" : p.SupplierInvoiceNumber)}"), p.Total)))
                .OrderByDescending(t => t.Date).Take(5).ToList();

            var byCategory = currentSales.SelectMany(s => s.Items)
                .GroupBy(i => productById.TryGetValue(i.ProductId, out var p) && categories.TryGetValue(p.CategoryId, out var name) ? name : AppLanguage.R("Reports_Uncategorised"))
                .Select(g => (Label: g.Key, Value: (double)g.Sum(i => i.TotalPrice))).OrderByDescending(x => x.Value).ToList();

            var days = Enumerable.Range(0, 7).Select(i => today.AddDays(-(6 - i))).ToList();
            var series = days.Select(d => (d.ToString("dd/MM"),
                (double)(sales.Where(s => s.SaleDate.Date == d).Sum(s => s.TotalAmount)
                         - returns.Where(r => r.CreatedAtUtc.ToLocalTime().Date == d).Sum(r => r.TotalRefund)))).ToList();

            return new ReportData(canSales ? salesNow : null, canSales ? salesBefore : null, canProfit ? profitNow : null, canProfit ? profitBefore : null,
                canPurchases ? purchasesNow : null, canPurchases ? purchasesBefore : null, products.Count, products.Count(p => p.IsActive),
                recent, byCategory, series);
    }

    private void Render(ReportData data, bool canSales)
    {
            const string Hidden = "—";
            string Money(decimal? value) => value.HasValue ? value.Value.ToString("N2") : Hidden;
            (string Text, bool Up)? ChangeOf(decimal? now, decimal? before) => now.HasValue && before.HasValue ? Change(now.Value, before.Value) : null;

            // ---- header card with the four KPI cards (right to left: products, profit, purchases, sales)
            var kpis = new UniformGrid { Columns = 4, Margin = new Thickness(0, 14, 0, 0) };
            kpis.Children.Add(Kpi("Box", AppLanguage.R("Reports_TotalProducts"), data.ProductCount.ToString("N0"),
                UiKit.T($"{data.ActiveCount:N0} نشط", $"{data.ActiveCount:N0} active"), null, "#6B46C1", "#D5C8F0", "#FAF8FF", "#E7DEFA"));
            kpis.Children.Add(Kpi("Trend", AppLanguage.R("Reports_NetProfit"), Money(data.ProfitNow),
                null, ChangeOf(data.ProfitNow, data.ProfitBefore), "#D9780B", "#F6D9A8", "#FFFBF3", "#FBE8C6"));
            kpis.Children.Add(Kpi("Receipt", AppLanguage.R("Reports_TotalPurchases"), Money(data.PurchasesNow),
                null, ChangeOf(data.PurchasesNow, data.PurchasesBefore), "#2B8A57", "#BFE5CF", "#F6FCF8", "#D8F1E2"));
            kpis.Children.Add(Kpi("Bag", AppLanguage.R("Reports_TotalSales"), Money(data.SalesNow),
                null, ChangeOf(data.SalesNow, data.SalesBefore), "#1F5FBF", "#BBD3F2", "#F7FAFF", "#DCEAFB"));

            var headerStack = new StackPanel();
            headerStack.Children.Add(new TextBlock { Text = AppLanguage.R("Reports_Reports"), FontSize = 28, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue });
            headerStack.Children.Add(new TextBlock
            {
                Text = UiKit.T($"آخر {PeriodDays} يومًا مقارنة بالفترة السابقة. الربح محسوب بتكلفة وقت البيع (والفواتير القديمة بالتكلفة الحالية).",
                               $"Last {PeriodDays} days compared with the previous period. Profit uses the cost recorded when the item was sold (older invoices use the current cost)."),
                FontSize = 12, Foreground = UiKit.Muted, Margin = new Thickness(0, 4, 0, 0)
            });
            headerStack.Children.Add(kpis);
            _root.Children.Add(UiKit.Card(headerStack, 20));

            // ---- bottom row: recent transactions | sales by category | last 7 days
            var bottom = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });

            var transactionsCard = SectionCard(AppLanguage.R("Reports_RecentTransactions"), TransactionsTable(data.Recent));
            transactionsCard.Margin = new Thickness(0, 0, 0, 0);
            Grid.SetColumn(transactionsCard, 0);

            var slices = data.Categories.Take(4).ToList();
            double rest = data.Categories.Skip(4).Sum(x => x.Value);
            if (rest > 0) slices.Add((AppLanguage.R("Reports_Other"), rest));
            var pieCard = SectionCard(AppLanguage.R("Reports_SalesByCategory"), PieWithLegend(slices));
            pieCard.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(pieCard, 1);

            var chart = new AreaLineChart { Height = 250, Margin = new Thickness(0, 6, 0, 0) };
            chart.SetPoints(data.Last7);
            var lineCard = SectionCard(AppLanguage.R("Reports_SalesInTheLast7"), chart);
            lineCard.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(lineCard, 2);

            bottom.Children.Add(transactionsCard); bottom.Children.Add(pieCard); bottom.Children.Add(lineCard);
            if (canSales) _root.Children.Add(bottom);   // transactions, categories and the 7-day chart are sales data
    }

    private static (string Text, bool Up)? Change(decimal now, decimal before)
    {
        if (before == 0m) return now == 0m ? ("0%", true) : null;
        decimal pct = (now - before) / Math.Abs(before) * 100m;
        return ((pct >= 0 ? "+" : "") + pct.ToString("0.#") + "%", pct >= 0);
    }

    private static Border Kpi(string icon, string title, string value, string? note, (string Text, bool Up)? change,
        string accent, string border, string background, string iconBg)
    {
        var accentBrush = UiKit.B(accent);
        var iconBox = new Border
        {
            Width = 50, Height = 50, CornerRadius = new CornerRadius(12), Background = UiKit.B(iconBg), VerticalAlignment = VerticalAlignment.Top,
            Child = new Viewbox { Margin = new Thickness(12), Child = UiKit.Icon(icon, 26, accentBrush) }
        };
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = accentBrush });
        // Amounts are always drawn left-to-right (so "1,234.50" is never reordered in Arabic) and shrink to fit the card
        // instead of being cut off.
        texts.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0),
            Child = new TextBlock
            {
                Text = value, FontSize = 30, FontWeight = FontWeights.Bold, Foreground = accentBrush,
                FlowDirection = FlowDirection.LeftToRight, TextWrapping = TextWrapping.NoWrap
            }
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(iconBox);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        FrameworkElement? badge = null;
        if (change is { } c)
        {
            var color = c.Up ? "#2B7A43" : "#C23B3B";
            var chipBg = c.Up ? "#E3F5E8" : "#FDE3E3";
            var inner = new StackPanel { Orientation = Orientation.Horizontal };
            inner.Children.Add(UiKit.Icon(c.Up ? "ArrowUp" : "ArrowDown", 16, UiKit.B(color)));
            inner.Children.Add(new TextBlock { Text = c.Text, Foreground = UiKit.B(color), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight });
            badge = new Border { Background = UiKit.B(chipBg), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), Child = inner };
        }
        else if (note is not null)
        {
            badge = new Border
            {
                Background = UiKit.B("#EFE9FB"), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3),
                Child = new TextBlock { Text = note, Foreground = accentBrush, FontSize = 12, FontWeight = FontWeights.SemiBold }
            };
        }
        if (badge is not null)
        {
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(badge, 1); Grid.SetColumnSpan(badge, 2);
            grid.Children.Add(badge);
        }

        return new Border
        {
            Background = UiKit.B(background), BorderBrush = UiKit.B(border), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16), Margin = new Thickness(6, 0, 6, 0), Child = grid
        };
    }

    private static Border SectionCard(string title, UIElement body)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Line, Margin = new Thickness(0, 10, 0, 12) });
        stack.Children.Add(body);
        return UiKit.Card(stack, 18);
    }

    private static UIElement PieWithLegend(IReadOnlyList<(string Label, double Value)> slices)
    {
        double total = slices.Sum(s => s.Value);
        if (total <= 0)
            return new TextBlock { Text = AppLanguage.R("ProductAnalysis_NoSalesInThisPeriod"), Foreground = UiKit.Muted, Margin = new Thickness(0, 40, 0, 40), HorizontalAlignment = HorizontalAlignment.Center };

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
            var pct = UiKit.Text((slices[i].Value / total).ToString("0%"), 13, UiKit.Muted);
            Grid.SetColumn(name, 1); Grid.SetColumn(pct, 2);
            row.Children.Add(dot); row.Children.Add(name); row.Children.Add(pct);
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

    private static UIElement TransactionsTable(IReadOnlyList<Transaction> rows)
    {
        var widths = new[] { 1.2, 0.9, 1.9, 1.1 };
        Grid Row(Brush? background)
        {
            var g = new Grid { Background = background, MinHeight = 38 };
            foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            return g;
        }
        void Put(Grid g, int col, string text, bool bold = false, Brush? fg = null, bool numeric = false)
        {
            var t = UiKit.Text(text, 12.5, fg ?? UiKit.Ink, bold ? FontWeights.SemiBold : FontWeights.Normal);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            if (numeric) t.FlowDirection = FlowDirection.LeftToRight;   // dates and amounts keep their digit order in RTL
            t.Margin = new Thickness(6, 8, 6, 8);
            Grid.SetColumn(t, col);
            g.Children.Add(t);
        }

        var stack = new StackPanel();
        var header = Row(UiKit.TableHeader);
        Put(header, 0, AppLanguage.R("Reports_Date"), true); Put(header, 1, AppLanguage.R("Reports_Type"), true);
        Put(header, 2, AppLanguage.R("Reports_Details"), true); Put(header, 3, AppLanguage.R("Reports_Amount"), true);
        stack.Children.Add(header);
        if (rows.Count == 0)
            stack.Children.Add(new TextBlock { Text = AppLanguage.R("Reports_NoTransactionsYet"), Foreground = UiKit.Muted, Margin = new Thickness(0, 24, 0, 24), HorizontalAlignment = HorizontalAlignment.Center });
        foreach (var t in rows)
        {
            var g = Row(null);
            Put(g, 0, t.Date.ToString("yyyy/MM/dd"), numeric: true);
            Put(g, 1, t.IsSale ? AppLanguage.R("Reports_Sales") : AppLanguage.R("Reports_Purchases"));
            Put(g, 2, t.Statement);
            Put(g, 3, t.Amount.ToString("N2"), numeric: true);
            stack.Children.Add(new Border { BorderBrush = UiKit.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = g });
        }
        return new Border { BorderBrush = UiKit.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = stack };
    }
}
