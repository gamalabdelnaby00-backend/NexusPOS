using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>Small modal dialogs used by the purchase order screens (quantity / unit and free text).</summary>
public static class PurchasePrompts
{
    public static bool TryParseQuantity(string? text, out decimal quantity) =>
        (decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out quantity) ||
         decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out quantity)) && quantity > 0m;

    /// <summary>Asks for a quantity and, when units are given, for the purchase unit. The price is never asked for.</summary>
    public static (string UnitCode, decimal Quantity)? AskLine(Window? owner, string productName,
        IReadOnlyList<PurchaseUnitOption>? units, string currentUnitCode, decimal currentQuantity)
    {
        (string, decimal)? result = null;
        var dialog = NewDialog(owner, AppLanguage.R("PurchasePrompts_EditItem"), 420);
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(UiKit.Text(productName, 15, UiKit.Ink, FontWeights.Bold));

        ComboBox? unitBox = null;
        if (units is { Count: > 0 })
        {
            stack.Children.Add(Label(AppLanguage.R("PurchaseOrderEditor_PurchaseUnit")));
            unitBox = new ComboBox { Height = 40, FontSize = 13, DisplayMemberPath = "Name" };
            foreach (var unit in units)
                unitBox.Items.Add(new UnitChoice(unit.Code, AppLanguage.IsArabic ? unit.NameAr : unit.NameEn));
            unitBox.SelectedItem = unitBox.Items.Cast<UnitChoice>().FirstOrDefault(u => u.Code == currentUnitCode) ?? unitBox.Items[0];
            stack.Children.Add(unitBox);
        }

        stack.Children.Add(Label(AppLanguage.R("Products_Quantity")));
        var quantityBox = new TextBox { Height = 40, FontSize = 14, Text = currentQuantity.ToString("0.###"), VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0) };
        stack.Children.Add(quantityBox);
        var error = new TextBlock { Foreground = Brushes.Firebrick, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        stack.Children.Add(error);

        var ok = UiKit.PrimaryButton("Check", AppLanguage.R("PurchasePrompts_Save"));
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        ok.IsDefault = true; cancel.IsCancel = true;
        ok.Click += (_, _) =>
        {
            if (!TryParseQuantity(quantityBox.Text, out var quantity))
            {
                error.Text = AppLanguage.R("PurchaseOrderEditor_EnterAQuantityGreaterThan");
                error.Visibility = Visibility.Visible;
                return;
            }
            string code = unitBox?.SelectedItem is UnitChoice choice ? choice.Code : currentUnitCode;
            result = (code, quantity);
            dialog.DialogResult = true;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        dialog.Content = stack;
        quantityBox.Loaded += (_, _) => { quantityBox.Focus(); quantityBox.SelectAll(); };
        return dialog.ShowDialog() == true ? result : null;
    }

    /// <summary>Returns the entered text (possibly empty), or null when the dialog is cancelled.</summary>
    public static string? AskText(Window? owner, string title, string message)
    {
        string? result = null;
        var dialog = NewDialog(owner, title, 460);
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(UiKit.Text(message, 13, UiKit.Ink));
        var box = new TextBox { Height = 90, Margin = new Thickness(0, 10, 0, 0), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 500, FontSize = 13, Padding = new Thickness(8) };
        stack.Children.Add(box);
        var ok = UiKit.PrimaryButton("Check", AppLanguage.R("Employees_Confirm"));
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        cancel.IsCancel = true;
        ok.Click += (_, _) => { result = box.Text.Trim(); dialog.DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        dialog.Content = stack;
        box.Loaded += (_, _) => box.Focus();
        return dialog.ShowDialog() == true ? result : null;
    }

    private sealed record UnitChoice(string Code, string Name);

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 14, 0, 6)
    };

    private static Window NewDialog(Window? owner, string title, double width) => new()
    {
        Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner, Background = Brushes.White,
        FontFamily = new FontFamily("Segoe UI"), FlowDirection = AppLanguage.Direction, ShowInTaskbar = false
    };
}
