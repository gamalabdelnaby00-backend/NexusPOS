using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.Batches;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Asks for what a batch coming into stock needs: its number, expiry and production dates, quantity and cost.</summary>
public sealed class ReceiveBatchWindow : Window
{
    private readonly BatchProductRow _product;
    private readonly TextBox _number = Field();
    private readonly DatePicker _expiry = new() { Height = 38 };
    private readonly DatePicker _production = new() { Height = 38 };
    private readonly TextBox _quantity = Field();
    private readonly TextBox _cost = Field();
    private readonly TextBlock _error = new() { Foreground = UiKit.B("#C23B3B"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    /// <summary>What the user entered, once the window was closed with OK.</summary>
    public ReceiveBatchCommand? Result { get; private set; }

    public ReceiveBatchWindow(BatchProductRow product)
    {
        _product = product;
        Title = UiKit.T("استلام تشغيلة", "Receive a batch");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = AppLanguage.Direction;
        Background = UiKit.PageBg;

        _cost.Text = product.CostPrice.ToString("0.####", CultureInfo.InvariantCulture);

        var form = new StackPanel { Margin = new Thickness(22) };
        form.Children.Add(new TextBlock { Text = product.Name, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        form.Children.Add(Labeled(UiKit.T("رقم التشغيلة *", "Batch number *"), _number));
        form.Children.Add(Labeled(UiKit.T("تاريخ الانتهاء *", "Expiry date *"), _expiry));
        form.Children.Add(Labeled(UiKit.T("تاريخ الإنتاج (اختياري)", "Production date (optional)"), _production));
        form.Children.Add(Labeled(UiKit.T("الكمية *", "Quantity *"), _quantity));
        form.Children.Add(Labeled(UiKit.T("تكلفة الوحدة *", "Unit cost *"), _cost));
        form.Children.Add(_error);

        var ok = UiKit.PrimaryButton("Check", UiKit.T("استلام", "Receive"));
        ok.Margin = new Thickness(0, 0, 8, 0);
        ok.Click += (_, _) => Confirm();
        var cancel = new Button { Content = UiKit.T("إلغاء", "Cancel"), Padding = new Thickness(18, 8, 18, 8) };
        cancel.Click += (_, _) => DialogResult = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        form.Children.Add(buttons);

        Content = form;
        Loaded += (_, _) => _number.Focus();
    }

    private void Confirm()
    {
        string number = _number.Text.Trim();
        if (number.Length == 0) { Fail(UiKit.T("اكتب رقم التشغيلة.", "Enter the batch number.")); return; }
        if (_expiry.SelectedDate is not DateTime expiry) { Fail(UiKit.T("اختار تاريخ الانتهاء.", "Choose the expiry date.")); return; }
        if (expiry.Date < DateTime.Today) { Fail(UiKit.T("تاريخ الانتهاء فات.", "The expiry date has passed.")); return; }
        if (_production.SelectedDate is DateTime made && made.Date > expiry.Date) { Fail(UiKit.T("تاريخ الإنتاج بعد تاريخ الانتهاء.", "The production date is after the expiry date.")); return; }
        if (!TryNumber(_quantity.Text, out decimal quantity) || quantity <= 0m || decimal.Round(quantity, 3) != quantity)
        { Fail(UiKit.T("الكمية لازم تكون أكبر من صفر وحتى 3 منازل عشرية.", "The quantity must be greater than zero, with at most 3 decimal places.")); return; }
        if (!TryNumber(_cost.Text, out decimal cost) || cost < 0m) { Fail(UiKit.T("التكلفة لازم تكون رقم صحيح وغير سالب.", "The cost must be a valid, non-negative number.")); return; }

        Result = new ReceiveBatchCommand(_product.ProductId, number, expiry, _production.SelectedDate, quantity, cost);
        DialogResult = true;
    }

    private void Fail(string message) => _error.Text = message;

    /// <summary>Accepts digits 0-9 or Arabic-Indic digits, with a dot or an Arabic decimal mark.</summary>
    private static bool TryNumber(string text, out decimal value)
    {
        var chars = text.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + (chars[i] - '\u0660'));
            else if (chars[i] is '\u066B' or ',' or '\u060C') chars[i] = '.';
        }

        return decimal.TryParse(new string(chars), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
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
