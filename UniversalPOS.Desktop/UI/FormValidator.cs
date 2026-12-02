using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace UniversalPOS.Desktop.UI;

/// <summary>
/// One way of validating a form, used by every screen. A required field shows nothing when the screen opens; when the user
/// tries to save and the field is empty, a red * appears next to its label, a message appears under it and the border turns
/// red. As soon as the field has a valid value the marks disappear. Optional fields are never reported as required; a screen
/// can still show its own message under any field (a wrong phone format, a duplicate name) with <see cref="ShowError"/>.
/// The business rules stay in the services: this class only presents the result.
/// </summary>
public sealed class FormValidator
{
    private sealed class Entry
    {
        public required FrameworkElement Input { get; init; }
        public required Func<bool> HasValue { get; init; }
        public string? RequiredMessage { get; init; }          // null = optional field (only custom messages)
        public Run? Star { get; init; }
        public TextBlock? Error { get; set; }
        public Brush? NormalBorder { get; set; }
        public bool Flagged { get; set; }
    }

    private static readonly Brush Red = UiKit.B("#C23B3B");
    private readonly List<Entry> _entries = new();

    /// <summary>
    /// Where a message goes when its field has no room for an inline line (the field sits in a grid, not in a vertical stack). The red
    /// star and the red border are still shown on the field itself.
    /// </summary>
    public Action<string>? Report { get; set; }

    /// <summary>Registers a required field. <paramref name="label"/> is the text next to the field, where the * will appear.</summary>
    public FormValidator Require(FrameworkElement input, string requiredMessage, TextBlock? label = null, Func<bool>? hasValue = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        Run? star = null;
        if (label is not null)
        {
            star = new Run(string.Empty) { Foreground = Red, FontWeight = FontWeights.Bold };
            label.Inlines.Add(star);
        }

        Register(new Entry { Input = input, HasValue = hasValue ?? DefaultHasValue(input), RequiredMessage = requiredMessage, Star = star });
        return this;
    }

    /// <summary>Registers an optional field so that <see cref="ShowError"/> can show a message under it.</summary>
    public FormValidator Watch(FrameworkElement input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Register(new Entry { Input = input, HasValue = () => true });
        return this;
    }

    /// <summary>Marks every empty required field. Returns true when all of them have a value; the first bad field gets the focus.</summary>
    public bool Validate()
    {
        Entry? first = null;
        foreach (var entry in _entries)
        {
            if (entry.RequiredMessage is null) continue;
            if (entry.HasValue()) { Clear(entry); continue; }
            Show(entry, entry.RequiredMessage);
            first ??= entry;
        }
        first?.Input.Focus();
        return first is null;
    }

    /// <summary>Shows a message under a field (format, duplicate, rule from the service...). It disappears when the field is edited.</summary>
    public void ShowError(FrameworkElement input, string message)
    {
        var entry = _entries.Find(e => ReferenceEquals(e.Input, input));
        if (entry is null)
        {
            Watch(input);
            entry = _entries[^1];
        }
        Show(entry, message, keepStar: entry.Star is not null && entry.Flagged);
    }

    /// <summary>Puts the focus on the first marked field (in the order the fields were registered).</summary>
    public void FocusFirstError()
    {
        var entry = _entries.Find(e => e.Flagged);
        entry?.Input.Focus();
    }

    /// <summary>True when something is marked at the moment.</summary>
    public bool HasErrors => _entries.Exists(e => e.Flagged);

    /// <summary>Removes every mark (for example after a successful save or when the form is cleared).</summary>
    public void Clear()
    {
        foreach (var entry in _entries) Clear(entry);
    }

    // ------------------------------------------------------------------ internals

    private void Register(Entry entry)
    {
        if (entry.Input.Parent is StackPanel panel)
        {
            entry.Error = new TextBlock
            {
                Foreground = Red, FontSize = 12, Margin = new Thickness(2, 5, 0, 0),
                TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed
            };
            panel.Children.Insert(panel.Children.IndexOf(entry.Input) + 1, entry.Error);
        }

        Hook(entry);
        _entries.Add(entry);
    }

    private static Func<bool> DefaultHasValue(FrameworkElement input) => input switch
    {
        TextBox box => () => !string.IsNullOrWhiteSpace(box.Text),
        PasswordBox password => () => password.Password.Length > 0,
        DatePicker date => () => date.SelectedDate is not null,
        ComboBox combo => () => combo.SelectedIndex >= 0 || (combo.IsEditable && !string.IsNullOrWhiteSpace(combo.Text)),
        Selector selector => () => selector.SelectedIndex >= 0,
        ToggleButton toggle => () => toggle.IsChecked == true,
        _ => () => true
    };

    private static void Hook(Entry entry)
    {
        void Changed() { if (entry.Flagged && entry.HasValue()) ClearEntry(entry); }

        switch (entry.Input)
        {
            case TextBox box: box.TextChanged += (_, _) => Changed(); break;
            case PasswordBox password: password.PasswordChanged += (_, _) => Changed(); break;
            case DatePicker date: date.SelectedDateChanged += (_, _) => Changed(); break;
            case Selector selector: selector.SelectionChanged += (_, _) => Changed(); break;
            case ToggleButton toggle: toggle.Click += (_, _) => Changed(); break;
        }
    }

    private void Show(Entry entry, string message, bool keepStar = false)
    {
        entry.Flagged = true;
        if (entry.Star is not null && (entry.RequiredMessage is not null || keepStar)) entry.Star.Text = " *";
        if (entry.Error is not null)
        {
            entry.Error.Text = message;
            entry.Error.Visibility = Visibility.Visible;
        }
        else
        {
            Report?.Invoke(message);
        }
        if (entry.Input is Control control)
        {
            entry.NormalBorder ??= control.BorderBrush;
            control.BorderBrush = Red;
        }
    }

    private void Clear(Entry entry) => ClearEntry(entry);

    private static void ClearEntry(Entry entry)
    {
        entry.Flagged = false;
        if (entry.Star is not null) entry.Star.Text = string.Empty;
        if (entry.Error is not null) entry.Error.Visibility = Visibility.Collapsed;
        if (entry.Input is Control control && entry.NormalBorder is not null) control.BorderBrush = entry.NormalBorder;
    }
}
