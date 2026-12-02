using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Start of a shift. The cashier types his employee code; his details are loaded from the database (nothing is typed by hand,
/// and the code must be the one of the employee linked to his account). Then he enters the opening cash and starts the shift.
/// </summary>
public sealed class StartShiftWindow : Window
{
    private static Api.IShiftGateway Svc => Api.ShiftGateways.Current;

    private readonly TextBox _code = NewInput();
    private readonly TextBox _opening = NewInput();
    private readonly TextBlock _codeLabel = Label(AppLanguage.R("Shifts_EmployeeCode"));
    private readonly TextBlock _openingLabel = Label(AppLanguage.R("CloseShift_OpeningCash"));
    private readonly TextBlock _shownCode = new(), _name = new(), _job = new(), _branch = new(), _day = new(), _date = new(), _time = new();
    private readonly Border _infoCard = new() { Visibility = Visibility.Collapsed };
    private readonly Border _openingCard = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _banner = new() { Foreground = UiKit.B("#B42318"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    private readonly Button _lookup, _start;
    private readonly FormValidator _codeForm = new();   // the employee code
    private readonly FormValidator _form = new();       // the opening cash (shown after the employee is verified)
    private readonly LiveClock _clock = new();
    private ShiftEmployeeInfo? _employee;
    private string _lookedUpCode = string.Empty;
    private bool _busy;

    public int? ShiftId { get; private set; }

    public StartShiftWindow()
    {
        Title = AppLanguage.R("StartShift_StartANewShiftNexusPOS");
        Width = 620; SizeToContent = SizeToContent.Height; MinHeight = 380;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _lookup = UiKit.ActionButton("Eye", AppLanguage.R("StartShift_LoadDetails"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        _start = UiKit.PrimaryButton("Check", AppLanguage.R("StartShift_StartShift"));
        _start.IsEnabled = false;
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));

        // ---- employee code
        var codeRow = new Grid();
        codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var codeBox = new StackPanel { Children = { _code } };
        _lookup.Margin = new Thickness(10, 0, 0, 0);
        _lookup.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_lookup, 1);
        codeRow.Children.Add(codeBox);
        codeRow.Children.Add(_lookup);

        var codeCard = new StackPanel();
        codeCard.Children.Add(_codeLabel);
        codeCard.Children.Add(codeRow);

        // ---- employee details (read only, loaded from the database)
        foreach (var block in new[] { _shownCode, _name, _job, _branch, _day, _date, _time })
        {
            block.FontSize = 13.5; block.Foreground = UiKit.Ink; block.FontWeight = FontWeights.SemiBold; block.VerticalAlignment = VerticalAlignment.Center;
        }
        _clock.Bind(_day, _date, _time);

        var info = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var fields = new (string Label, TextBlock Value)[]
        {
            (AppLanguage.R("Shifts_EmployeeCode"), _shownCode), (AppLanguage.R("AccountEditor_EmployeeName"), _name),
            (AppLanguage.R("AccountEditor_JobTitle"), _job), (AppLanguage.R("Employees_Branch"), _branch),
            (AppLanguage.R("SaleReturn_Day"), _day), (AppLanguage.R("Reports_Date"), _date), (AppLanguage.R("SaleReturn_Time"), _time)
        };
        for (int i = 0; i < fields.Length; i++)
        {
            if (i % 2 == 0) info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cell = ReadOnlyField(fields[i].Label, fields[i].Value);
            cell.Margin = new Thickness(i % 2 == 0 ? 0 : 8, 0, i % 2 == 0 ? 8 : 0, 10);
            Grid.SetRow(cell, i / 2); Grid.SetColumn(cell, i % 2);
            info.Children.Add(cell);
        }
        _infoCard.Child = info;

        // ---- opening cash (appears after the employee is verified)
        var openingStack = new StackPanel();
        openingStack.Children.Add(_openingLabel);
        openingStack.Children.Add(_opening);
        _openingCard.Child = openingStack;

        _codeForm.Require(_code, AppLanguage.R("AccountEditor_EnterTheEmployeeCode"), _codeLabel);
        _form.Require(_opening, AppLanguage.R("StartShift_EnterTheOpeningCashIt"), _openingLabel);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        cancel.Margin = new Thickness(10, 0, 0, 0);
        buttons.Children.Add(_start); buttons.Children.Add(cancel);

        var content = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        content.Children.Add(new TextBlock { Text = AppLanguage.R("StartShift_StartANewShift"), FontSize = 22, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue });
        content.Children.Add(new TextBlock
        {
            Text = AppLanguage.R("StartShift_TypeYourEmployeeCodeTo"),
            FontSize = 13, Foreground = UiKit.Muted, Margin = new Thickness(0, 6, 0, 16), TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(_banner);
        content.Children.Add(codeCard);
        _infoCard.Margin = new Thickness(0, 14, 0, 0); content.Children.Add(_infoCard);
        _openingCard.Margin = new Thickness(0, 6, 0, 10); content.Children.Add(_openingCard);
        content.Children.Add(buttons);

        Content = new Border { Background = UiKit.PageBg, Child = UiKit.Card(content, 0) };

        _lookup.Click += async (_, _) => await LookupAsync();
        _start.Click += async (_, _) => await StartAsync();
        cancel.Click += (_, _) => { DialogResult = false; };
        _code.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await LookupAsync(); } };
        _code.LostKeyboardFocus += async (_, _) => { if (_code.Text.Trim() != _lookedUpCode && _code.Text.Trim().Length > 0) await LookupAsync(); };
        _code.TextChanged += (_, _) => { if (_employee is not null && _code.Text.Trim() != _lookedUpCode) ResetEmployee(); };
        _opening.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await StartAsync(); } };

        Loaded += (_, _) => _code.Focus();
        Closed += (_, _) => _clock.Stop();
    }

    // ------------------------------------------------------------------ small helpers

    private static TextBox NewInput() => new()
    {
        Height = 44, Padding = new Thickness(12, 6, 12, 6), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15,
        BorderBrush = UiKit.B("#C9D9EC"), BorderThickness = new Thickness(1), Background = Brushes.White, FlowDirection = FlowDirection.LeftToRight
    };

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 7)
    };

    private static StackPanel ReadOnlyField(string label, TextBlock value)
    {
        var stack = new StackPanel();
        stack.Children.Add(Label(label));
        stack.Children.Add(new Border
        {
            Height = 40, Background = UiKit.B("#F3F6FA"), BorderBrush = UiKit.B("#D3DDEA"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0), Child = value
        });
        return stack;
    }

    private void ShowBanner(string text)
    {
        _banner.Text = text;
        _banner.Visibility = Visibility.Visible;
    }

    private void ResetEmployee()
    {
        _employee = null;
        _lookedUpCode = string.Empty;
        _infoCard.Visibility = Visibility.Collapsed;
        _openingCard.Visibility = Visibility.Collapsed;
        _start.IsEnabled = false;
    }

    // ------------------------------------------------------------------ actions

    private async Task LookupAsync()
    {
        if (_busy) return;
        _banner.Visibility = Visibility.Collapsed;
        string code = _code.Text.Trim();
        if (code.Length == 0) { _codeForm.Validate(); return; }

        try
        {
            _busy = true;
            var employee = await Svc.LookupEmployeeAsync(code);
            _employee = employee;
            _lookedUpCode = code;
            _shownCode.Text = employee.Code;
            _name.Text = employee.FullName;
            _job.Text = employee.JobTitle;
            _branch.Text = employee.BranchName;
            _infoCard.Visibility = Visibility.Visible;
            _openingCard.Visibility = Visibility.Visible;
            _start.IsEnabled = true;
            _opening.Focus();
        }
        catch (Exception ex)
        {
            ResetEmployee();
            ShowBanner(ShiftText.Error(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartAsync()
    {
        if (_busy) return;
        _banner.Visibility = Visibility.Collapsed;

        if (_employee is null)
        {
            await LookupAsync();
            return;
        }

        // required fields first (the stars appear only now, when something is missing)
        if (!_form.Validate()) return;
        if (!AmountParser.TryParse(_opening.Text, out decimal amount) || amount < 0m)
        {
            _form.ShowError(_opening, AppLanguage.R("StartShift_InvalidAmountNumbersOnlyNot"));
            return;
        }

        try
        {
            _busy = true;
            _start.IsEnabled = false;
            var result = await Svc.StartAsync(_employee.Code, amount);
            ShiftId = result.ShiftId;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowBanner(ShiftText.Error(ex));
            _start.IsEnabled = true;
        }
        finally
        {
            _busy = false;
        }
    }
}
