using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Pay a supplier (all of what is owed, or part of it), or record money the supplier paid back. The entry has one operation id for the
/// life of the window, so pressing the button twice cannot record it twice.
/// </summary>
public sealed class SupplierPaymentWindow : Window
{
    private readonly SupplierAccountService _service;
    private readonly SupplierBalanceRow _supplier;
    private readonly bool _refund;
    private readonly Guid _operationId = Guid.NewGuid();
    private readonly PaymentMethod[] _methods = Enum.GetValues<PaymentMethod>();

    private readonly TextBox _amount = Field();
    private readonly ComboBox _method;
    private readonly ComboBox _purchase = UiKit.Combo(Array.Empty<string>(), 320);
    private readonly TextBox _notes = Field();
    private readonly TextBlock _hint = new() { Foreground = UiKit.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _error = new() { Foreground = UiKit.B("#C23B3B"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _ok;
    private IReadOnlyList<OpenPurchase> _open = Array.Empty<OpenPurchase>();

    public SupplierPaymentWindow(SupplierAccountService service, SupplierBalanceRow supplier, bool refund)
    {
        _service = service;
        _supplier = supplier;
        _refund = refund;

        Title = refund ? UiKit.T("استرداد من مورد", "Refund from supplier") : UiKit.T("دفعة لمورد", "Payment to supplier");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = AppLanguage.Direction;
        Background = UiKit.PageBg;

        _method = UiKit.Combo(_methods.Select(ShiftText.MethodName).ToArray(), 200);
        _method.SelectedIndex = 0;
        _method.SelectionChanged += (_, _) => UpdateHint();

        decimal remaining = supplier.Remaining;
        _amount.Text = Math.Abs(remaining).ToString("0.##", CultureInfo.InvariantCulture);

        var form = new StackPanel { Margin = new Thickness(22) };
        form.Children.Add(new TextBlock { Text = supplier.Name, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 4) });
        form.Children.Add(new TextBlock
        {
            Text = remaining >= 0m
                ? UiKit.T("المتبقي للمورد: ", "Still owed to the supplier: ") + remaining.ToString("N2", CultureInfo.InvariantCulture)
                : UiKit.T("المورد مدين للصيدلية بـ ", "The supplier owes the pharmacy ") + (-remaining).ToString("N2", CultureInfo.InvariantCulture),
            Foreground = UiKit.Muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 12)
        });

        form.Children.Add(Labeled(UiKit.T("المبلغ *", "Amount *"), _amount));
        form.Children.Add(Labeled(UiKit.T("طريقة الدفع", "Method"), _method));
        if (!refund)
            form.Children.Add(Labeled(UiKit.T("يخص طلب", "For order"), _purchase));
        form.Children.Add(Labeled(UiKit.T("ملاحظات", "Notes"), _notes));
        form.Children.Add(_hint);
        form.Children.Add(_error);

        _ok = UiKit.PrimaryButton("Check", refund ? UiKit.T("تسجيل الاسترداد", "Record refund") : UiKit.T("تسجيل الدفعة", "Record payment"));
        _ok.Margin = new Thickness(0, 0, 8, 0);
        _ok.Click += async (_, _) => await SaveAsync();
        var cancel = new Button { Content = UiKit.T("إلغاء", "Cancel"), Padding = new Thickness(18, 8, 18, 8) };
        cancel.Click += (_, _) => DialogResult = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        form.Children.Add(buttons);

        Content = form;
        UpdateHint();
        Loaded += async (_, _) => await LoadOpenPurchasesAsync();
    }

    private async System.Threading.Tasks.Task LoadOpenPurchasesAsync()
    {
        if (_refund) return;
        try
        {
            _open = await _service.GetOpenPurchasesAsync(_supplier.SupplierId);
            _purchase.Items.Clear();
            _purchase.Items.Add(UiKit.T("على الحساب (بدون ربط بطلب)", "On account (not tied to an order)"));
            foreach (var p in _open)
                _purchase.Items.Add($"{p.Number} — " + UiKit.T("المتبقي ", "left ") + p.Remaining.ToString("N2", CultureInfo.InvariantCulture));
            _purchase.SelectedIndex = 0;
            _purchase.SelectionChanged += (_, _) =>
            {
                // choosing an order fills in what is left on it
                if (_purchase.SelectedIndex > 0)
                    _amount.Text = _open[_purchase.SelectedIndex - 1].Remaining.ToString("0.##", CultureInfo.InvariantCulture);
            };
        }
        catch (Exception ex)
        {
            _error.Text = ErrorMessageMapper.ToUserMessage(ex);
        }
    }

    private void UpdateHint() =>
        _hint.Text = _methods[Math.Max(0, _method.SelectedIndex)] == PaymentMethod.Cash
            ? UiKit.T("الدفع النقدي بيتسجّل من درج الوردية المفتوحة.", "A cash payment is taken from the drawer of your open shift.")
            : string.Empty;

    private async System.Threading.Tasks.Task SaveAsync()
    {
        if (!NumberInput.TryParse(_amount.Text, out decimal amount) || amount <= 0m || decimal.Round(amount, 2) != amount)
        {
            _error.Text = UiKit.T("المبلغ لازم يكون أكبر من صفر وحتى منزلتين عشريتين.", "The amount must be greater than zero, with at most 2 decimal places.");
            return;
        }

        int? purchaseId = !_refund && _purchase.SelectedIndex > 0 ? _open[_purchase.SelectedIndex - 1].PurchaseId : null;
        var command = new RegisterSupplierPaymentCommand(_operationId, _supplier.SupplierId, purchaseId, amount,
            _methods[Math.Max(0, _method.SelectedIndex)], _notes.Text);

        _ok.IsEnabled = false;   // one click is one entry
        try
        {
            if (_refund) await _service.RegisterRefundAsync(command);
            else await _service.RegisterPaymentAsync(command);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            _error.Text = ErrorMessageMapper.ToUserMessage(ex);
            _ok.IsEnabled = true;
        }
    }

    private static TextBox Field() => new()
    {
        Height = 38, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0),
        BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
    };

    private static StackPanel Labeled(string label, UIElement control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(control);
        return stack;
    }
}
