using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// A small question with one text field, in the look of the application (it replaces the plain system input box, which is not styled,
/// not right-to-left and cannot show why an answer is refused). A required answer shows the red * and a message when it is left empty;
/// a screen can also refuse an answer with its own message.
/// </summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _input = new();
    private readonly TextBlock _label = new();
    private readonly FormValidator _form = new();
    private readonly Func<string, string?>? _validate;
    private readonly bool _required;

    /// <summary>The trimmed answer when the dialog was confirmed.</summary>
    public string? Answer { get; private set; }

    /// <param name="validate">Returns a message when the answer is not acceptable, or null when it is.</param>
    private PromptWindow(string title, string label, string requiredMessage, string initial, bool required, Func<string, string?>? validate)
    {
        _required = required;
        _validate = validate;
        Title = title;
        Width = 520; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _label.Text = label; _label.FontSize = 13.5; _label.FontWeight = FontWeights.SemiBold; _label.Foreground = UiKit.Ink;
        _label.TextWrapping = TextWrapping.Wrap; _label.Margin = new Thickness(0, 0, 0, 8);
        _input.Text = initial; _input.Height = 44; _input.Padding = new Thickness(12, 6, 12, 6); _input.FontSize = 15; _input.VerticalContentAlignment = VerticalAlignment.Center;
        _input.BorderBrush = UiKit.B("#C9D9EC"); _input.BorderThickness = new Thickness(1); _input.Background = Brushes.White;

        var field = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        field.Children.Add(_label); field.Children.Add(_input);
        if (required) _form.Require(_input, requiredMessage, _label);
        else _form.Watch(_input);

        var ok = UiKit.PrimaryButton("Check", AppLanguage.R("Choice_OK"));
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        ok.Click += (_, _) => Confirm();
        cancel.Click += (_, _) => { DialogResult = false; };
        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Confirm(); } };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(field); root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
    }

    private void Confirm()
    {
        _form.Clear();
        if (_required && !_form.Validate()) return;

        string text = _input.Text.Trim();
        if (_validate?.Invoke(text) is { } problem)
        {
            _form.ShowError(_input, problem);
            _input.Focus();
            return;
        }

        Answer = text;
        DialogResult = true;
    }

    /// <summary>Shows the question; returns the answer, or null when the user cancelled.</summary>
    public static string? Ask(Window? owner, string title, string label, string requiredMessage, string initial = "", Func<string, string?>? validate = null, bool required = true)
    {
        var dialog = new PromptWindow(title, label, requiredMessage, initial, required, validate);
        if (owner is not null && owner.IsVisible) dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog.Answer : null;
    }
}
