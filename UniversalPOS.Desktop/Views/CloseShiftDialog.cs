using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Closing a shift. The shift details are shown (read only); the cashier types the amount he really holds for every payment
/// method. The expected amounts are calculated on the server from the shift's own sales, refunds and drawer movements; they
/// are shown here only to users who may see them (otherwise it is a blind count).
/// </summary>
public sealed class CloseShiftDialog : Window
{
    private static Api.IShiftGateway Svc => Api.ShiftGateways.Current;

    private sealed class MethodRow
    {
        public required PaymentMethod Method { get; init; }
        public required decimal Expected { get; init; }
        public required TextBox Input { get; init; }
        public TextBlock? Difference { get; init; }
    }

    private readonly int _shiftId;
    private readonly StackPanel _details = new();
    private readonly StackPanel _methods = new();
    private readonly TextBox _notes = new()
    {
        Height = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(12, 8, 12, 8), FontSize = 14,
        BorderBrush = UiKit.B("#C9D9EC"), BorderThickness = new Thickness(1), Background = Brushes.White
    };
    private readonly TextBlock _total = new() { FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue };
    private readonly TextBlock _banner = new() { Foreground = UiKit.B("#B42318"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    private readonly Button _confirm;
    private readonly FormValidator _form = new();
    private readonly List<MethodRow> _rows = new();
    private ShiftClosePreview? _preview;
    private bool _busy;

    /// <summary>The result of the closing, for the screen that opened this window.</summary>
    public ShiftCloseResult? Result { get; private set; }

    public CloseShiftDialog(int shiftId)
    {
        _shiftId = shiftId;
        Title = AppLanguage.R("CloseShift_CloseShiftNexusPOS");
        Width = 720; Height = 820; MinWidth = 640; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _confirm = UiKit.PrimaryButton("Check", AppLanguage.R("CloseShift_ConfirmClosing"));
        _confirm.IsEnabled = false;
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        _confirm.Click += async (_, _) => await ConfirmAsync();
        cancel.Click += (_, _) => { DialogResult = false; };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_confirm); buttons.Children.Add(cancel);

        var notesStack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        notesStack.Children.Add(new TextBlock { Text = AppLanguage.R("CloseShift_NotesOptional"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 7) });
        notesStack.Children.Add(_notes);

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = AppLanguage.R("Shifts_CloseShift"), FontSize = 24, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue });
        root.Children.Add(new TextBlock
        {
            Text = AppLanguage.R("CloseShift_ReviewTheShiftThenEnter"),
            FontSize = 13, Foreground = UiKit.Muted, Margin = new Thickness(0, 6, 0, 16), TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(_banner);
        root.Children.Add(Section(AppLanguage.R("CloseShift_ShiftDetails"), _details));
        root.Children.Add(new Border { Height = 14 });
        root.Children.Add(Section(AppLanguage.R("CloseShift_AmountsHeldAtClosing"), new StackPanel { Children = { _methods, notesStack } }));
        root.Children.Add(buttons);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        Loaded += async (_, _) => await LoadAsync();
    }

    private static Border Section(string title, UIElement body)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Line, Margin = new Thickness(0, 10, 0, 12) });
        stack.Children.Add(body);
        return UiKit.Card(stack, 18);
    }

    private static UIElement ReadOnly(string label, string value)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 10) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(new Border
        {
            Height = 38, Background = UiKit.B("#F3F6FA"), BorderBrush = UiKit.B("#D3DDEA"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 0, 10, 0),
            Child = new TextBlock { Text = value, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, VerticalAlignment = VerticalAlignment.Center }
        });
        return stack;
    }

    private void ShowBanner(string text)
    {
        _banner.Text = text;
        _banner.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ loading

    private async Task LoadAsync()
    {
        try
        {
            var preview = await Svc.GetClosePreviewAsync(_shiftId);
            _preview = preview;
            var h = preview.Header;

            var grid = new UniformGrid { Columns = 2 };
            grid.Children.Add(ReadOnly(AppLanguage.R("CloseShift_ShiftNumber"), h.ShiftNumber ?? $"#{h.ShiftId}"));
            grid.Children.Add(ReadOnly(AppLanguage.R("Shifts_EmployeeCode"), h.EmployeeCode));
            grid.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_EmployeeName"), h.EmployeeName));
            grid.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_JobTitle"), string.IsNullOrEmpty(h.JobTitle) ? "-" : h.JobTitle));
            grid.Children.Add(ReadOnly(AppLanguage.R("Employees_Branch"), string.IsNullOrEmpty(h.BranchName) ? "-" : h.BranchName));
            grid.Children.Add(ReadOnly(AppLanguage.R("CloseShift_ShiftStarted"), h.OpenedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm")));
            grid.Children.Add(ReadOnly(AppLanguage.R("CloseShift_OpeningCash"), h.OpeningFloat.ToString("N2")));
            grid.Children.Add(ReadOnly(AppLanguage.R("CloseShift_TotalSalesInTheShift"), preview.TotalSales.ToString("N2")));
            _details.Children.Clear();
            _details.Children.Add(grid);

            BuildMethodRows(preview);
            UpdateTotals();
            _confirm.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ShowBanner(ShiftText.Error(ex));
        }
    }

    private void BuildMethodRows(ShiftClosePreview preview)
    {
        _methods.Children.Clear();
        _rows.Clear();
        bool showExpected = preview.ShowExpected;

        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        ConfigureColumns(header, showExpected);
        AddCell(header, 0, Head(AppLanguage.R("CloseShift_PaymentMethod")));
        if (showExpected) AddCell(header, 1, Head(AppLanguage.R("CloseShift_Expected")));
        AddCell(header, showExpected ? 2 : 1, Head(AppLanguage.R("CloseShift_ActualAmount")));
        if (showExpected) AddCell(header, 3, Head(AppLanguage.R("Shifts_Difference")));
        _methods.Children.Add(header);

        foreach (var line in preview.Methods)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            ConfigureColumns(row, showExpected);

            var name = new TextBlock { Text = ShiftText.MethodName(line.Method), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 11, 0, 0) };
            AddCell(row, 0, name);

            if (showExpected)
            {
                AddCell(row, 1, new TextBlock { Text = line.Expected.ToString("N2"), FontSize = 14, Foreground = UiKit.Muted, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 11, 0, 0) });
            }

            // every field starts at zero: the cashier types what he really holds
            var input = new TextBox
            {
                Height = 40, Padding = new Thickness(10, 4, 10, 4), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14, FontWeight = FontWeights.SemiBold,
                HorizontalContentAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, Text = "0",
                BorderBrush = UiKit.B("#C9D9EC"), BorderThickness = new Thickness(1), Background = Brushes.White
            };
            input.GotKeyboardFocus += (_, _) => input.SelectAll();
            // the error line of the field is added under the box, so the box sits in its own panel
            AddCell(row, showExpected ? 2 : 1, new StackPanel { Children = { input } });

            TextBlock? difference = null;
            if (showExpected)
            {
                difference = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 11, 0, 0) };
                AddCell(row, 3, difference);
            }

            var methodRow = new MethodRow { Method = line.Method, Expected = line.Expected, Input = input, Difference = difference };
            input.TextChanged += (_, _) => UpdateTotals();
            _rows.Add(methodRow);
            _methods.Children.Add(row);
            _form.Watch(input);
        }

        var totalRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        totalRow.Children.Add(new Border { Height = 1, Background = UiKit.Line, VerticalAlignment = VerticalAlignment.Top });
        var totalStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        totalStack.Children.Add(new TextBlock { Text = AppLanguage.R("CloseShift_TotalEntered"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink });
        totalStack.Children.Add(_total);
        totalRow.Children.Add(totalStack);
        _methods.Children.Add(totalRow);
    }

    private static TextBlock Head(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Muted };

    private static void ConfigureColumns(Grid grid, bool showExpected)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        if (showExpected) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        if (showExpected) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
    }

    private static void AddCell(Grid grid, int column, UIElement element)
    {
        if (element is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    // ------------------------------------------------------------------ totals

    private decimal? Typed(MethodRow row) =>
        AmountParser.TryParse(row.Input.Text, out decimal amount) ? amount : null;

    private void UpdateTotals()
    {
        decimal total = 0m;
        foreach (var row in _rows)
        {
            decimal? typed = Typed(row);
            if (typed is decimal amount) total += amount;

            if (row.Difference is not null)
            {
                if (typed is decimal value)
                {
                    decimal difference = value - row.Expected;
                    row.Difference.Text = difference.ToString("+0.00;-0.00;0.00");
                    row.Difference.Foreground = difference == 0m ? UiKit.B("#2B7A43") : difference < 0m ? UiKit.B("#C23B3B") : UiKit.B("#B66A0A");
                }
                else
                {
                    row.Difference.Text = "—";
                    row.Difference.Foreground = UiKit.Muted;
                }
            }
        }
        _total.Text = total.ToString("N2");
    }

    // ------------------------------------------------------------------ closing

    private async Task ConfirmAsync()
    {
        if (_busy || _preview is null) return;
        _banner.Visibility = Visibility.Collapsed;
        _form.Clear();

        // every field needs a valid amount; cash cannot be negative
        var amounts = new Dictionary<PaymentMethod, decimal>();
        bool valid = true;
        foreach (var row in _rows)
        {
            if (!AmountParser.TryParse(row.Input.Text, out decimal amount))
            {
                _form.ShowError(row.Input, AppLanguage.R("CloseShift_InvalidAmountNumbersOnlyAt"));
                valid = false;
            }
            else if (row.Method == PaymentMethod.Cash && amount < 0m)
            {
                _form.ShowError(row.Input, AppLanguage.R("CloseShift_CashCannotBeNegative"));
                valid = false;
            }
            else
            {
                amounts[row.Method] = amount;
            }
        }
        if (!valid) { _form.FocusFirstError(); return; }

        if (!AppDialogs.Confirm(this,
                AppLanguage.R("CloseShift_TheShiftWillBeClosed"),
                AppLanguage.R("CloseShift_ConfirmClosingTheShift"), MessageBoxImage.Warning))
            return;

        try
        {
            _busy = true;
            _confirm.IsEnabled = false;
            var result = await Svc.CloseAsync(_shiftId, amounts, string.IsNullOrWhiteSpace(_notes.Text) ? null : _notes.Text);
            Result = result;
            AppDialogs.Info(this, Summary(result), AppLanguage.R("CloseShift_ShiftClosed"));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowBanner(ShiftText.Error(ex));
            _confirm.IsEnabled = true;
        }
        finally
        {
            _busy = false;
        }
    }

    private static string Summary(ShiftCloseResult result)
    {
        var (shortage, surplus) = ShiftMath.Split(result.Lines.Select(l => l.Difference));
        var outcome = ShiftMath.Classify(result.Status, shortage, surplus);

        string verdict = outcome switch
        {
            ShiftOutcome.Balanced => AppLanguage.R("CloseShift_StatusBalancedNoDifference"),
            ShiftOutcome.Shortage => AppLanguage.T($"الحالة: عجز بمقدار {shortage:N2}", $"Status: shortage of {shortage:N2}"),
            ShiftOutcome.Surplus => AppLanguage.T($"الحالة: زيادة بمقدار {surplus:N2}", $"Status: surplus of {surplus:N2}"),
            _ => AppLanguage.T($"الحالة: عجز {shortage:N2} في بعض الطرق وزيادة {surplus:N2} في غيرها", $"Status: shortage {shortage:N2} in some methods and surplus {surplus:N2} in others")
        };

        var lines = result.Lines.Select(l =>
            $"{ShiftText.MethodName(l.Method)}: " + AppLanguage.T($"المتوقع {l.Expected:N2} | الفعلي {l.Actual:N2} | الفرق {l.Difference:+0.00;-0.00;0.00}",
                $"expected {l.Expected:N2} | actual {l.Actual:N2} | difference {l.Difference:+0.00;-0.00;0.00}"));

        return AppLanguage.T($"رقم الوردية: {result.ShiftNumber}", $"Shift number: {result.ShiftNumber}") + "\n\n" + string.Join("\n", lines) + "\n\n" +
               AppLanguage.T($"إجمالي المتوقع: {result.ExpectedTotal:N2}  |  إجمالي الفعلي: {result.ActualTotal:N2}  |  الفرق: {result.TotalDifference:+0.00;-0.00;0.00}",
                   $"Total expected: {result.ExpectedTotal:N2}  |  Total actual: {result.ActualTotal:N2}  |  Difference: {result.TotalDifference:+0.00;-0.00;0.00}") +
               "\n" + verdict;
    }
}
