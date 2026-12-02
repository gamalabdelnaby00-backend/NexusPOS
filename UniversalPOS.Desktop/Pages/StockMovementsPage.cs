using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Enums;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Read-only stock movement history, built like the other modules (title, toolbar card, paged table).</summary>
public sealed class StockMovementsPage : UserControl
{
    private sealed record Row(DateTime Date, string Product, StockMovementType Type, decimal Change, string Reference, string Notes, string By);

    private readonly AppDbContext _db;
    private IReadOnlyList<Row> _all = Array.Empty<Row>();
    private readonly TextBox _search;
    private readonly ComboBox _typeFilter;
    private readonly PagedTable<Row> _table;

    private static readonly StockMovementType[] Types = Enum.GetValues<StockMovementType>();

    private static string TypeName(StockMovementType t) => AppLanguage.R("MovType_" + t);

    public StockMovementsPage(AppDbContext db)
    {
        _db = db;
        _typeFilter = UiKit.Combo(new[] { AppLanguage.R("Mov_AllTypes") }.Concat(Types.Select(TypeName)).ToArray());
        _typeFilter.SelectedIndex = 0;
        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("Mov_Search"));
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();
        _typeFilter.SelectionChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRoot.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_typeFilter, 0); Grid.SetColumn(searchRoot, 1);
        toolbar.Children.Add(_typeFilter); toolbar.Children.Add(searchRoot);

        var columns = new List<TableColumn<Row>>
        {
            new("#", 0.6, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("Mov_Date"), 1.6, (r, _) => { var t = UiKit.Text(r.Date.ToString("yyyy/MM/dd HH:mm")); t.FlowDirection = FlowDirection.LeftToRight; return t; }),
            new(AppLanguage.R("Products_Product"), 2.2, (r, _) => UiKit.Text(r.Product, 14, UiKit.Ink, FontWeights.Medium)),
            new(AppLanguage.R("Mov_Type"), 1.8, (r, _) => UiKit.Chip(TypeName(r.Type), r.Change >= 0m ? "green" : "orange")),
            new(AppLanguage.R("Mov_Change"), 1.0, (r, _) =>
            {
                var t = UiKit.Text(r.Change.ToString("+0.##;-0.##;0"), 13, r.Change < 0m ? UiKit.B("#C23B3B") : UiKit.B("#2B7A43"), FontWeights.SemiBold);
                t.FlowDirection = FlowDirection.LeftToRight;
                return t;
            }),
            new(AppLanguage.R("Mov_Reference"), 1.5, (r, _) => UiKit.Text(r.Reference)),
            new(AppLanguage.R("Mov_Notes"), 2.4, (r, _) => UiKit.Text(r.Notes)),
            new(AppLanguage.R("Mov_By"), 1.4, (r, _) => UiKit.Text(r.By)),
        };
        _table = new PagedTable<Row>(columns, AppLanguage.R("Mov_Movements"), AppLanguage.R("Mov_NoMovements"));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Swap", AppLanguage.R("Main_StockMovements")));
        stack.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += (_, _) => LoadRows();
    }

    private sealed record ApiMovement(DateTime CreatedAtUtc, string Product, StockMovementType Type, decimal QuantityChange,
        string? ReferenceType, string? ReferenceId, string? Reason, string? By);

    private async void LoadRows()
    {
        try
        {
            if (Api.ApiMode.IsEnabled)
            {
                var fromApi = await Api.ApiMode.Client.GetAsync<List<ApiMovement>>("api/inventory/movement-history") ?? new List<ApiMovement>();
                _all = fromApi.Select(x => new Row(x.CreatedAtUtc.ToLocalTime(), x.Product, x.Type, x.QuantityChange,
                    string.IsNullOrWhiteSpace(x.ReferenceType) ? (x.ReferenceId ?? "") : $"{x.ReferenceType} #{x.ReferenceId}", x.Reason ?? "", x.By ?? "")).ToList();
                ApplyFilter();
                return;
            }

            var rows = (from m in _db.StockMovements.AsNoTracking()
                        join p in _db.Products.AsNoTracking() on m.ProductId equals p.Id
                        join u in _db.Users.AsNoTracking() on m.CreatedByUserId equals u.Id into users
                        from user in users.DefaultIfEmpty()
                        orderby m.CreatedAtUtc descending
                        select new { m.CreatedAtUtc, Product = p.Name, m.Type, m.QuantityChange, m.ReferenceType, m.ReferenceId, m.Reason, By = user == null ? "" : user.DisplayName })
                       .Take(5000).ToList();
            _all = rows.Select(x => new Row(x.CreatedAtUtc.ToLocalTime(), x.Product, x.Type, x.QuantityChange,
                string.IsNullOrWhiteSpace(x.ReferenceType) ? (x.ReferenceId ?? "") : $"{x.ReferenceType} #{x.ReferenceId}", x.Reason ?? "", x.By)).ToList();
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
        int typeIndex = _typeFilter.SelectedIndex;   // 0 = all
        _table.SetItems(_all.Where(r =>
            (typeIndex <= 0 || r.Type == Types[typeIndex - 1]) &&
            (term.Length == 0 ||
             r.Product.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             r.Reference.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             r.Notes.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList());
    }
}
