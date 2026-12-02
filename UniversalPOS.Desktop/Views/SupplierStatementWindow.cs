using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>A supplier's statement: every received order, return, payment and refund in date order with the running balance.</summary>
public sealed class SupplierStatementWindow : Window
{
    private readonly SupplierAccountService _service;
    private readonly SupplierBalanceRow _supplier;
    private readonly DatePicker _from = new() { Height = 36, Width = 130 };
    private readonly DatePicker _to = new() { Height = 36, Width = 130 };
    private readonly TextBlock _summary = new() { Foreground = UiKit.Ink, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 12) };
    private readonly PagedTable<StatementEntry> _table;

    public SupplierStatementWindow(SupplierAccountService service, SupplierBalanceRow supplier)
    {
        _service = service;
        _supplier = supplier;

        Title = UiKit.T("كشف حساب: ", "Statement: ") + supplier.Name;
        Width = 900;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = AppLanguage.Direction;
        Background = UiKit.PageBg;

        _table = new PagedTable<StatementEntry>(new List<TableColumn<StatementEntry>>
        {
            new(UiKit.T("التاريخ", "Date"), 1.5, (e, _) => Ltr(e.DateUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture))),
            new(UiKit.T("النوع", "Type"), 1.3, (e, _) => TypeChip(e.Type)),
            new(UiKit.T("المرجع", "Reference"), 2.2, (e, _) => UiKit.Text(string.IsNullOrWhiteSpace(e.Note) ? e.Reference : $"{e.Reference} — {e.Note}")),
            new(UiKit.T("عليك", "You owe"), 1.2, (e, _) => Ltr(e.Increase == 0m ? "-" : Money(e.Increase))),
            new(UiKit.T("سداد / خصم", "Paid / credited"), 1.2, (e, _) => Ltr(e.Decrease == 0m ? "-" : Money(e.Decrease))),
            new(UiKit.T("الرصيد", "Balance"), 1.3, (e, _) => Ltr(Money(e.Balance))),
        }, UiKit.T("حركة", "entries"), UiKit.T("لا توجد حركات في الفترة دي.", "No entries in this period."));

        var search = UiKit.PrimaryButton("Check", UiKit.T("عرض", "Show"));
        search.Click += async (_, _) => await LoadAsync();

        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        filters.Children.Add(Labeled(UiKit.T("من", "From"), _from));
        filters.Children.Add(Labeled(UiKit.T("إلى", "To"), _to));
        filters.Children.Add(Labeled(" ", search));

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = supplier.Name, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        panel.Children.Add(_summary);
        panel.Children.Add(filters);
        panel.Children.Add(_table);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        Loaded += async (_, _) => await LoadAsync();
    }

    private async System.Threading.Tasks.Task LoadAsync()
    {
        try
        {
            var statement = await _service.GetStatementAsync(_supplier.SupplierId, _from.SelectedDate, _to.SelectedDate);
            _summary.Text = UiKit.T(
                $"الرصيد الافتتاحي: {Money(statement.OpeningBalance)}   |   المشتريات: {Money(statement.TotalPurchases)}   |   المرتجعات: {Money(statement.TotalReturns)}   |   المدفوع: {Money(statement.TotalPaid)}   |   المتبقي: {Money(statement.ClosingBalance)}",
                $"Opening: {Money(statement.OpeningBalance)}   |   Purchases: {Money(statement.TotalPurchases)}   |   Returns: {Money(statement.TotalReturns)}   |   Paid: {Money(statement.TotalPaid)}   |   Remaining: {Money(statement.ClosingBalance)}");
            _table.SetItems(statement.Entries);
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<StatementEntry>());
            MessageBox.Show(this, ErrorMessageMapper.ToUserMessage(ex), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static UIElement TypeChip(StatementEntryType type) => type switch
    {
        StatementEntryType.Purchase => UiKit.Chip(UiKit.T("فاتورة شراء", "Purchase"), "blue"),
        StatementEntryType.Return => UiKit.Chip(UiKit.T("مرتجع", "Return"), "orange"),
        StatementEntryType.Payment => UiKit.Chip(UiKit.T("دفعة", "Payment"), "green"),
        _ => UiKit.Chip(UiKit.T("استرداد", "Refund"), "gray")
    };

    private static string Money(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);

    private static TextBlock Ltr(string text)
    {
        var block = UiKit.Text(text);
        block.FlowDirection = FlowDirection.LeftToRight;
        return block;
    }

    private static StackPanel Labeled(string label, UIElement control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 3) });
        stack.Children.Add(control);
        return stack;
    }
}
