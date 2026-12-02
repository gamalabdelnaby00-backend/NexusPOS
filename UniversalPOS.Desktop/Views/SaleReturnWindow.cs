using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.SalesReturns;
using ReturnableLine = UniversalPOS.Application.SalesReturns.ReturnableLine;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Sale returns. The employee, branch and open shift come from the signed-in user. The cashier types the invoice number, the
/// invoice is read from the database, and he chooses the products and quantities to return. The 48-hour rule, the remaining
/// quantities, the price of the invoice, the refund per payment method, the stock and the cash drawer are all decided by the
/// server (<see cref="SaleReturnService"/>); this screen only shows the result.
/// </summary>
public sealed class SaleReturnWindow : Window
{
    private static Api.ISaleReturnGateway Svc => Api.SaleReturnGateways.Current;

    private static readonly Brush NormalBorder = UiKit.B("#C9D9EC");
    private static readonly Brush ErrorBrush = UiKit.B("#C23B3B");

    private sealed class LineVm
    {
        public required ReturnableLine Line { get; init; }
        public bool Selected { get; set; }
        public string QtyText { get; set; } = string.Empty;
        public ReturnItemCondition Condition { get; set; } = ReturnItemCondition.Resellable;

        public decimal? Qty => AmountParser.TryParse(QtyText, out decimal q, 3) ? q : null;
        public bool Invalid => Selected && (Qty is not decimal q || q <= 0m || q > Line.Remaining);
        public decimal Value => Selected && Qty is decimal q ? decimal.Round(q * Line.UnitPrice, 2, MidpointRounding.AwayFromZero) : 0m;

        public CheckBox? Check { get; set; }
        public TextBox? QtyBox { get; set; }
        public TextBlock? ValueBlock { get; set; }
    }

    private static readonly PaymentMethod[] Methods = Enum.GetValues<PaymentMethod>();

    // ---- header (who, where, which shift) and the clock
    private readonly TextBlock _day = new(), _date = new(), _time = new(), _employee = new(), _employeeCode = new(), _branch = new(), _shift = new();
    private readonly LiveClock _clock = new();

    // ---- search
    private readonly TextBox _invoice = new();
    private readonly TextBlock _invoiceLabel = new();
    private readonly Button _find;
    private readonly FormValidator _searchForm = new();

    // ---- invoice
    private readonly Border _invoiceCard = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _invNumber = new(), _invDate = new(), _invCashier = new(), _invCustomer = new(), _invBranch = new(), _invTotal = new(), _invMethods = new(), _invStatus = new();
    private readonly TextBlock _banner = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };

    // ---- items and confirmation
    private readonly Border _itemsCard = new() { Visibility = Visibility.Collapsed };
    private readonly Border _confirmCard = new() { Visibility = Visibility.Collapsed };
    private readonly PagedTable<LineVm> _table;
    private readonly TextBox _reason = new(), _reference = new();
    private readonly TextBlock _reasonLabel = new();
    private readonly ComboBox _refundMethod;
    private readonly TextBlock _total = new() { FontSize = 20, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue };
    private readonly Button _confirm;
    private readonly FormValidator _form = new();

    private ReturnContext? _context;
    private ReturnLookupResult? _lookup;
    private List<LineVm> _lines = new();
    private Guid _operationId = Guid.NewGuid();
    private bool _editable, _busy;

    /// <summary>True when a return was made, so the screens behind (stock, shifts) can refresh.</summary>
    public bool Changed { get; private set; }

    public SaleReturnWindow()
    {
        Title = AppLanguage.R("Returns_ReturnsNexusPOS");
        Width = 1280; Height = 880; MinWidth = 1000; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _clock.Bind(_day, _date, _time);

        _find = UiKit.PrimaryButton("Search", AppLanguage.R("SaleReturn_FindInvoice"));
        _find.Click += async (_, _) => await FindAsync();
        _confirm = UiKit.PrimaryButton("Check", AppLanguage.R("SaleReturn_ConfirmReturn"));
        _confirm.IsEnabled = false;
        _confirm.Click += async (_, _) => await ConfirmAsync();

        _refundMethod = UiKit.Combo(new[] { AppLanguage.R("SaleReturn_SameAsTheOriginalPayment") }
            .Concat(Methods.Select(ShiftText.MethodName)), 280);

        var columns = new List<TableColumn<LineVm>>
        {
            new(AppLanguage.R("SaleReturn_Select"), 0.55, (v, _) => SelectCell(v)),
            new(AppLanguage.R("PurchaseOrderDetails_Code"), 0.9, (v, _) => Cell(v.Line.Code, bold: true)),
            new(AppLanguage.R("Products_Product"), 2.0, (v, _) => Cell(v.Line.Name), HorizontalAlignment.Left),
            new(AppLanguage.R("SaleReturn_Sold"), 0.8, (v, _) => Cell(Q(v.Line.OriginalQuantity))),
            new(AppLanguage.R("SaleReturn_ReturnedBefore"), 0.8, (v, _) => Cell(Q(v.Line.PreviouslyReturned))),
            new(AppLanguage.R("SaleReturn_CanReturn"), 0.9, (v, _) => Cell(Q(v.Line.Remaining), bold: true)),
            new(AppLanguage.R("SaleReturn_ReturnQty"), 1.0, (v, _) => QuantityCell(v)),
            new(AppLanguage.R("PurchaseOrderDetails_Unit"), 0.7, (v, _) => Cell(UnitName(v.Line))),
            new(AppLanguage.R("SaleReturn_OriginalPrice"), 0.9, (v, _) => Cell(v.Line.UnitPrice.ToString("N2"))),
            new(AppLanguage.R("SaleReturn_RefundValue"), 0.9, (v, _) => ValueCell(v)),
            new(AppLanguage.R("SaleReturn_Condition"), 1.3, (v, _) => ConditionCell(v)),
        };
        _table = new PagedTable<LineVm>(columns, AppLanguage.R("SaleReturn_Items"), AppLanguage.R("SaleReturn_NoItems"));

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(UiKit.PageTitle("Return", AppLanguage.R("SaleReturn_SalesReturns")));
        root.Children.Add(BuildHeaderCard());
        root.Children.Add(new Border { Height = 14 });
        root.Children.Add(BuildSearchCard());
        root.Children.Add(new Border { Height = 14 });
        root.Children.Add(_banner);
        BuildInvoiceCard();
        root.Children.Add(_invoiceCard);
        BuildItemsCard();
        _itemsCard.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_itemsCard);
        BuildConfirmCard();
        _confirmCard.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_confirmCard);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        Loaded += async (_, _) => await LoadContextAsync();
        Closed += (_, _) => _clock.Stop();
    }

    // ------------------------------------------------------------------ layout

    private static string Q(decimal value) => value.ToString("0.###");

    private static string UnitName(ReturnableLine line)
    {
        var names = PurchaseUnitResolver.BaseUnitNames(line.Unit);
        return AppLanguage.IsArabic ? names.Ar : names.En;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 7)
    };

    private static StackPanel Field(string label, TextBlock value)
    {
        value.FontSize = 13.5; value.FontWeight = FontWeights.SemiBold; value.Foreground = UiKit.Ink; value.VerticalAlignment = VerticalAlignment.Center;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        var stack = new StackPanel { Margin = new Thickness(0, 0, 10, 10) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(new Border
        {
            Height = 38, Background = UiKit.B("#F3F6FA"), BorderBrush = UiKit.B("#D3DDEA"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 0, 10, 0), Child = value
        });
        return stack;
    }

    private static Border Section(string title, UIElement body)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Line, Margin = new Thickness(0, 10, 0, 12) });
        stack.Children.Add(body);
        return UiKit.Card(stack, 18);
    }

    private UIElement BuildHeaderCard()
    {
        var grid = new UniformGrid { Columns = 4 };
        grid.Children.Add(Field(AppLanguage.R("Reports_Date"), _date));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_Day"), _day));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_Time"), _time));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_OpenShift"), _shift));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_Employee"), _employee));
        grid.Children.Add(Field(AppLanguage.R("Shifts_EmployeeCode"), _employeeCode));
        grid.Children.Add(Field(AppLanguage.R("Employees_Branch"), _branch));
        return Section(AppLanguage.R("SaleReturn_ReturnDetails"), grid);
    }

    private UIElement BuildSearchCard()
    {
        _invoiceLabel.Text = AppLanguage.R("SaleReturn_InvoiceNumber");
        _invoiceLabel.FontSize = 13; _invoiceLabel.FontWeight = FontWeights.SemiBold; _invoiceLabel.Foreground = UiKit.Ink; _invoiceLabel.Margin = new Thickness(0, 0, 0, 7);
        _invoice.Height = 42; _invoice.Padding = new Thickness(12, 6, 12, 6); _invoice.FontSize = 15; _invoice.BorderBrush = NormalBorder;
        _invoice.BorderThickness = new Thickness(1); _invoice.Background = Brushes.White; _invoice.VerticalContentAlignment = VerticalAlignment.Center;
        _invoice.FlowDirection = FlowDirection.LeftToRight;
        _invoice.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await FindAsync(); } };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 420 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var box = new StackPanel { Children = { _invoice } };
        _find.Margin = new Thickness(10, 0, 0, 0); _find.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_find, 1);
        row.Children.Add(box); row.Children.Add(_find);

        _searchForm.Require(_invoice, AppLanguage.R("SaleReturn_EnterTheInvoiceNumber"), _invoiceLabel);

        var stack = new StackPanel();
        stack.Children.Add(_invoiceLabel);
        stack.Children.Add(row);
        return Section(AppLanguage.R("SaleReturn_FindTheInvoice"), stack);
    }

    private void BuildInvoiceCard()
    {
        var grid = new UniformGrid { Columns = 4 };
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_InvoiceNo"), _invNumber));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_IssuedAt"), _invDate));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_SoldBy"), _invCashier));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_Customer"), _invCustomer));
        grid.Children.Add(Field(AppLanguage.R("Employees_Branch"), _invBranch));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_InvoiceTotal"), _invTotal));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_Payment"), _invMethods));
        grid.Children.Add(Field(AppLanguage.R("SaleReturn_Status"), _invStatus));
        _invoiceCard.Child = Section(AppLanguage.R("SaleReturn_Invoice"), grid);
    }

    private void BuildItemsCard()
    {
        var selectAll = UiKit.ActionButton("Check", AppLanguage.R("SaleReturn_SelectAll"), UiKit.Soft, UiKit.Ink, NormalBorder);
        var clearAll = UiKit.ActionButton("Cancel", AppLanguage.R("SaleReturn_ClearSelection"), UiKit.Soft, UiKit.Ink, NormalBorder);
        clearAll.Margin = new Thickness(10, 0, 0, 0);
        selectAll.Click += (_, _) => SelectAll(true);
        clearAll.Click += (_, _) => SelectAll(false);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        tools.Children.Add(selectAll); tools.Children.Add(clearAll);

        _itemsCard.Child = Section(AppLanguage.R("SaleReturn_ProductsToReturn"), new StackPanel { Children = { tools, _table } });
    }

    private void BuildConfirmCard()
    {
        _reasonLabel.Text = AppLanguage.R("SaleReturn_ReturnReason");
        _reasonLabel.FontSize = 13; _reasonLabel.FontWeight = FontWeights.SemiBold; _reasonLabel.Foreground = UiKit.Ink; _reasonLabel.Margin = new Thickness(0, 0, 0, 7);
        // the fields of this card are plain controls: build them once and keep a reference
        _reason.Height = 70; _reason.AcceptsReturn = true; _reason.TextWrapping = TextWrapping.Wrap; _reason.Padding = new Thickness(12, 8, 12, 8);
        _reason.FontSize = 14; _reason.BorderBrush = NormalBorder; _reason.BorderThickness = new Thickness(1); _reason.Background = Brushes.White;

        _reference.Height = 42; _reference.Padding = new Thickness(12, 6, 12, 6); _reference.FontSize = 14; _reference.BorderBrush = NormalBorder;
        _reference.BorderThickness = new Thickness(1); _reference.Background = Brushes.White; _reference.VerticalContentAlignment = VerticalAlignment.Center;

        var reasonStack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        reasonStack.Children.Add(_reasonLabel);
        reasonStack.Children.Add(_reason);

        var methodStack = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        methodStack.Children.Add(Label(AppLanguage.R("SaleReturn_RefundMethod")));
        methodStack.Children.Add(_refundMethod);

        var referenceStack = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Width = 300 };
        referenceStack.Children.Add(Label(AppLanguage.R("SaleReturn_TransactionReferenceOptional")));
        referenceStack.Children.Add(_reference);

        var totalStack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 14, 0) };
        totalStack.Children.Add(new TextBlock { Text = AppLanguage.R("SaleReturn_TotalRefund"), FontSize = 12.5, Foreground = UiKit.Muted });
        totalStack.Children.Add(_total);

        _confirm.VerticalAlignment = VerticalAlignment.Bottom;
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(methodStack); row.Children.Add(referenceStack); row.Children.Add(totalStack); row.Children.Add(_confirm);

        _form.Require(_reason, AppLanguage.R("ReturnText_TheReturnReasonIsRequired"), _reasonLabel);
        _total.Text = 0m.ToString("N2");

        _confirmCard.Child = Section(AppLanguage.R("SaleReturn_ConfirmTheReturn"), new StackPanel { Children = { reasonStack, row } });
    }

    // ------------------------------------------------------------------ table cells

    private static TextBlock Cell(string text, bool bold = false)
    {
        var block = UiKit.Text(text, 12.5, UiKit.Ink, bold ? FontWeights.SemiBold : FontWeights.Normal);
        block.TextAlignment = TextAlignment.Center;
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private FrameworkElement SelectCell(LineVm vm)
    {
        var check = new CheckBox
        {
            IsChecked = vm.Selected, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = _editable && vm.Line.Remaining > 0m
        };
        vm.Check = check;
        check.Click += (_, _) =>
        {
            vm.Selected = check.IsChecked == true;
            if (vm.Selected && string.IsNullOrWhiteSpace(vm.QtyText))
            {
                vm.QtyText = Q(vm.Line.Remaining);               // a first click means "the whole remaining quantity"; edit it for a part
                if (vm.QtyBox is not null) vm.QtyBox.Text = vm.QtyText;
            }
            RefreshRow(vm);
        };
        return check;
    }

    private FrameworkElement QuantityCell(LineVm vm)
    {
        var box = new TextBox
        {
            Width = 86, Height = 34, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Padding = new Thickness(6, 0, 6, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight, BorderBrush = NormalBorder, Text = vm.QtyText,
            IsEnabled = _editable && vm.Line.Remaining > 0m
        };
        vm.QtyBox = box;
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        box.TextChanged += (_, _) =>
        {
            vm.QtyText = box.Text;
            if (!vm.Selected && !string.IsNullOrWhiteSpace(box.Text) && vm.Qty is > 0m)
            {
                vm.Selected = true;
                if (vm.Check is not null) vm.Check.IsChecked = true;
            }
            RefreshRow(vm);
        };
        RefreshQuantityBox(vm);
        return box;
    }

    private FrameworkElement ValueCell(LineVm vm)
    {
        var block = Cell(vm.Value.ToString("N2"), bold: true);
        vm.ValueBlock = block;
        return block;
    }

    private FrameworkElement ConditionCell(LineVm vm)
    {
        var combo = UiKit.Combo(new[]
        {
            AppLanguage.R("SaleReturn_Resellable"), AppLanguage.R("SaleReturn_Damaged"), AppLanguage.R("SaleReturn_Expired")
        }, 130);
        combo.SelectedIndex = (int)vm.Condition;
        combo.IsEnabled = _editable && vm.Line.Remaining > 0m;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) vm.Condition = (ReturnItemCondition)combo.SelectedIndex; };
        return combo;
    }

    private static void RefreshQuantityBox(LineVm vm)
    {
        if (vm.QtyBox is null) return;
        bool bad = vm.Invalid;
        vm.QtyBox.BorderBrush = bad ? ErrorBrush : NormalBorder;
        vm.QtyBox.ToolTip = bad
            ? AppLanguage.T($"أدخل كمية أكبر من صفر ولا تتجاوز {Q(vm.Line.Remaining)}", $"Enter a quantity above zero, at most {Q(vm.Line.Remaining)}")
            : null;
    }

    private void RefreshRow(LineVm vm)
    {
        RefreshQuantityBox(vm);
        if (vm.ValueBlock is not null) vm.ValueBlock.Text = vm.Value.ToString("N2");
        UpdateTotal();
    }

    private void UpdateTotal()
    {
        _total.Text = _lines.Sum(l => l.Value).ToString("N2");
    }

    private void SelectAll(bool selected)
    {
        foreach (var vm in _lines.Where(l => l.Line.Remaining > 0m))
        {
            vm.Selected = selected;
            vm.QtyText = selected ? Q(vm.Line.Remaining) : string.Empty;
        }
        _table.SetItems(_lines);
        UpdateTotal();
    }

    // ------------------------------------------------------------------ loading

    private void ShowBanner(string text, bool error = true)
    {
        _banner.Text = text;
        _banner.Foreground = UiKit.B(error ? "#B42318" : "#19734A");
        _banner.Visibility = Visibility.Visible;
    }

    private async Task LoadContextAsync()
    {
        try
        {
            _context = await Svc.GetContextAsync();
            _employee.Text = _context.EmployeeName;
            _employeeCode.Text = _context.EmployeeCode;
            _branch.Text = string.IsNullOrEmpty(_context.BranchName) ? "-" : _context.BranchName;
            _shift.Text = _context.ShiftNumber ?? "-";

            if (_context.ShiftId is null)
            {
                ShowBanner(ReturnText.Error(new ReturnException(ReturnException.NoOpenShift, "")));
                _find.IsEnabled = false;
                _invoice.IsEnabled = false;
            }
            else
            {
                _invoice.Focus();
            }
        }
        catch (Exception ex)
        {
            ShowBanner(ReturnText.Error(ex));
        }
    }

    private async Task FindAsync()
    {
        if (_busy) return;
        _banner.Visibility = Visibility.Collapsed;
        if (!_searchForm.Validate()) return;

        string text = UniversalPOS.Application.Suppliers.SupplierValidator.NormalizeDigits(_invoice.Text).Trim().TrimStart('#');
        if (!int.TryParse(text, out int saleId) || saleId <= 0)
        {
            _searchForm.ShowError(_invoice, AppLanguage.R("SaleReturn_EnterAValidInvoiceNumber"));
            return;
        }

        await LoadSaleAsync(saleId);
    }

    private async Task LoadSaleAsync(int saleId)
    {
        try
        {
            _busy = true;
            var lookup = await Svc.FindSaleAsync(saleId);
            _lookup = lookup;
            var sale = lookup.Sale;

            _invNumber.Text = $"#{sale.SaleId}";
            _invDate.Text = sale.SoldAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
            _invCashier.Text = string.IsNullOrEmpty(sale.CashierCode) ? sale.CashierName : $"{sale.CashierName} ({sale.CashierCode})";
            _invCustomer.Text = string.IsNullOrEmpty(sale.CustomerPhone) ? "-" : sale.CustomerPhone;
            _invBranch.Text = string.IsNullOrEmpty(sale.BranchName) ? "-" : sale.BranchName;
            _invTotal.Text = sale.TotalAmount.ToString("N2");
            _invMethods.Text = string.Join(" + ", sale.PaidByMethod.Select(p => $"{ShiftText.MethodName(p.Key)} {p.Value:N2}"));
            _invStatus.Text = sale.Status == SaleReturnStatus.Completed ? AppLanguage.R("SaleReturn_Completed") : AppLanguage.R("SaleReturn_NotCompleted");

            _lines = sale.Lines.Select(l => new LineVm { Line = l }).ToList();
            _operationId = Guid.NewGuid();   // a new invoice is a new operation

            bool completed = sale.Status == SaleReturnStatus.Completed;
            bool anyLeft = sale.Lines.Any(l => l.Remaining > 0m);
            _editable = completed && lookup.WithinReturnWindow && anyLeft && _context?.ShiftId is not null && Svc.CanCreate;

            if (!lookup.WithinReturnWindow)
                ShowBanner(AppLanguage.T($"انتهت مدة الإرجاع: مرّ {lookup.HoursSinceSale:0.#} ساعة على إصدار الفاتورة والحد الأقصى 48 ساعة.",
                    $"The return period has ended: {lookup.HoursSinceSale:0.#} hours have passed since the invoice (maximum 48)."));
            else if (!completed)
                ShowBanner(ReturnText.Error(new ReturnException(ReturnException.SaleNotCompleted, "")));
            else if (!anyLeft)
                ShowBanner(AppLanguage.R("SaleReturn_EverythingOnThisInvoiceHas"), error: false);

            _invoiceCard.Visibility = Visibility.Visible;
            _itemsCard.Visibility = Visibility.Visible;
            _confirmCard.Visibility = Visibility.Visible;
            _table.SetItems(_lines);
            UpdateTotal();
            _confirm.IsEnabled = _editable;
        }
        catch (Exception ex)
        {
            _lookup = null;
            _lines = new List<LineVm>();
            _invoiceCard.Visibility = Visibility.Collapsed;
            _itemsCard.Visibility = Visibility.Collapsed;
            _confirmCard.Visibility = Visibility.Collapsed;
            ShowBanner(ReturnText.Error(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    // ------------------------------------------------------------------ confirming

    private async Task ConfirmAsync()
    {
        if (_busy || _lookup is null) return;
        _banner.Visibility = Visibility.Collapsed;
        var sale = _lookup.Sale;

        var chosen = _lines.Where(l => l.Selected).ToList();
        if (chosen.Count == 0)
        {
            ShowBanner(ReturnText.Error(new ReturnException(ReturnException.NothingSelected, "")));
            return;
        }

        var invalid = chosen.FirstOrDefault(l => l.Invalid);
        if (invalid is not null)
        {
            RefreshQuantityBox(invalid);
            ShowBanner(AppLanguage.T($"كمية غير صحيحة للمنتج «{invalid.Line.Name}»: أكبر من صفر ولا تتجاوز {Q(invalid.Line.Remaining)}.",
                $"Invalid quantity for '{invalid.Line.Name}': above zero, at most {Q(invalid.Line.Remaining)}."));
            invalid.QtyBox?.Focus();
            return;
        }

        if (!_form.Validate()) return;   // the reason: the red star and the message appear only now

        decimal total = chosen.Sum(l => l.Value);
        PaymentMethod? method = _refundMethod.SelectedIndex > 0 ? Methods[_refundMethod.SelectedIndex - 1] : null;
        string methodText = method is PaymentMethod m ? ShiftText.MethodName(m) : AppLanguage.R("SaleReturn_TheOriginalPaymentMethod");

        if (!AppDialogs.Confirm(this,
                AppLanguage.T($"سيتم إرجاع {chosen.Count} صنف بقيمة {total:N2} ورد المبلغ بـ: {methodText}.\nلا يمكن التراجع عن العملية. هل تريد المتابعة؟",
                    $"{chosen.Count} item(s) worth {total:N2} will be returned and refunded with: {methodText}.\nThis cannot be undone. Continue?"),
                AppLanguage.R("SaleReturn_ConfirmTheReturn"), MessageBoxImage.Question)) return;

        try
        {
            _busy = true;
            _confirm.IsEnabled = false;
            var command = new SaleReturnCommand(sale.SaleId, _reason.Text.Trim(),
                chosen.Select(l => new ReturnLineCommand(l.Line.SaleItemId, l.Qty!.Value, l.Condition)).ToList(),
                method, string.IsNullOrWhiteSpace(_reference.Text) ? null : _reference.Text.Trim(), _operationId);

            // What the cashier may not do alone (another branch, another refund method) is approved by a supervisor who types his own
            // login here; the cashier stays signed in. A wrong login can be retried a few times.
            SaleReturnResult result;
            SupervisorCredentials? supervisor = null;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    result = await Svc.ExecuteAsync(command with { Supervisor = supervisor });
                    break;
                }
                catch (ReturnException ex) when (attempt < 3 &&
                    (ex.Code == ReturnException.MethodNeedsApproval || ex.Code == ReturnException.CrossBranch || ex.Code == ReturnException.SupervisorInvalid))
                {
                    string why = ex.Code == ReturnException.CrossBranch
                        ? AppLanguage.R("SaleReturn_ThisInvoiceBelongsToAnother")
                        : AppLanguage.R("SaleReturn_RefundingWithAMethodOther");
                    var dialog = new SupervisorApprovalDialog(why, ex.Code == ReturnException.SupervisorInvalid ? ReturnText.Error(ex) : null) { Owner = this };
                    if (dialog.ShowDialog() != true) throw;   // cancelled: the original message is shown
                    supervisor = dialog.Credentials;
                }
            }
            Changed = true;

            string refunds = string.Join("\n", result.Refunds.Select(r => $"{ShiftText.MethodName(r.Method)}: {r.Amount:N2}"));
            string text = result.AlreadyProcessed
                ? AppLanguage.T($"تم تسجيل هذا المرتجع من قبل ولم يتم تكراره.\nرقم المرتجع: {result.ReturnNumber}", $"This return was already recorded and was not repeated.\nReturn number: {result.ReturnNumber}")
                : AppLanguage.T($"تم تسجيل المرتجع بنجاح.\nرقم المرتجع: {result.ReturnNumber}\nالقيمة المستردة: {result.TotalRefund:N2}\n{refunds}",
                    $"The return was recorded.\nReturn number: {result.ReturnNumber}\nAmount refunded: {result.TotalRefund:N2}\n{refunds}");
            if (result.MethodDiffersFromOriginal)
                text += "\n" + AppLanguage.R("SaleReturn_RefundedWithADifferentMethod");
            if (!string.IsNullOrEmpty(result.ApprovedBy))
                text += "\n" + AppLanguage.T($"بموافقة المشرف: {result.ApprovedBy}", $"Approved by the supervisor: {result.ApprovedBy}");
            AppDialogs.Info(this, text, AppLanguage.R("SaleReturn_Done"));

            _reason.Clear();
            _reference.Clear();
            _refundMethod.SelectedIndex = 0;
            _form.Clear();
            _busy = false;
            await LoadSaleAsync(sale.SaleId);   // shows the new quantities that can still be returned
        }
        catch (Exception ex)
        {
            ShowBanner(ReturnText.Error(ex));
            _confirm.IsEnabled = _editable;
        }
        finally
        {
            _busy = false;
        }
    }
}
