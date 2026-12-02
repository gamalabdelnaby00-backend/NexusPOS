using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>Pick one item from a list (for example a payment method). A styled replacement for typing a value into an input box.</summary>
public sealed class ChoiceWindow : Window
{
    private readonly ComboBox _combo;

    private ChoiceWindow(string title, string label, IReadOnlyList<string> items, int selected)
    {
        Title = title;
        Width = 480; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _combo = UiKit.Combo(items, 380);
        _combo.SelectedIndex = items.Count == 0 ? -1 : System.Math.Clamp(selected, 0, items.Count - 1);

        var ok = UiKit.PrimaryButton("Check", AppLanguage.R("Choice_OK"));
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        ok.Click += (_, _) => { if (_combo.SelectedIndex >= 0) DialogResult = true; };
        cancel.Click += (_, _) => { DialogResult = false; };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = label, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        root.Children.Add(_combo);
        root.Children.Add(buttons);
        Content = root;
    }

    /// <summary>The index of the chosen item, or null when the user cancelled.</summary>
    public static int? Ask(Window? owner, string title, string label, IReadOnlyList<string> items, int selected = 0)
    {
        var dialog = new ChoiceWindow(title, label, items, selected);
        if (owner is not null && owner.IsVisible) dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog.IndexOf() : null;
    }

    private int IndexOf() => _combo.SelectedIndex;
}
