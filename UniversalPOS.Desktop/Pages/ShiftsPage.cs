using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// Shifts and cash custody. A cashier sees only his own shifts and can close his open one; whoever may view all shifts sees
/// everybody's, can search by employee code and filter by branch, date and status. Every figure comes from the invoices,
/// refunds and drawer movements of the shift itself. Nothing here edits a shift: it is only viewed, closed, or (with the
/// permission) its difference approved.
/// </summary>
public sealed class ShiftsPage : UserControl
{
    private static Api.IShiftGateway Svc => Api.ShiftGateways.Current;

    private readonly CurrentUserSession _session = App.Services.GetRequiredService<CurrentUserSession>();
    private readonly PermissionChecker _permissions = App.Services.GetRequiredService<PermissionChecker>();

    private static readonly CashShiftStatus?[] StatusOrder = { null, CashShiftStatus.Open, CashShiftStatus.PendingApproval, CashShiftStatus.Closed };

    private readonly bool _canViewAll, _canClose, _canReconcile, _canApprove, _showExpectedOpen;
    private readonly TextBox? _employeeSearch;
    private readonly ComboBox _branchBox, _statusBox;
    private readonly DatePicker _fromPicker = new(), _toPicker = new();
    private readonly Button _closeButton;
    private readonly PagedTable<ShiftRow> _table;
    private readonly TextBlock _message = new() { Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _scopeNote = new() { Foreground = UiKit.Muted, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private List<ShiftBranchOption> _branches = new();
    private bool _branchesLoaded, _suppress;
    private int _version;
    private int? _ownShiftId;

    public ShiftsPage()
    {
        _canViewAll = _permissions.HasPermission(PermissionCodes.Shifts.ViewAll);
        _canClose = _permissions.HasPermission(PermissionCodes.Shifts.Close);
        _canReconcile = _permissions.HasPermission(PermissionCodes.Shifts.Reconcile);
        _canApprove = _permissions.HasPermission(PermissionCodes.Shifts.ApproveDifference);
        _showExpectedOpen = _permissions.HasPermission(PermissionCodes.Shifts.ViewExpectedCash);

        _closeButton = UiKit.PrimaryButton("Clock", AppLanguage.R("Shifts_CloseShift"));
        _closeButton.Click += (_, _) => CloseShift(_ownShiftId);

        _statusBox = UiKit.Combo(new[]
        {
            AppLanguage.R("Shifts_AllStatuses"), AppLanguage.R("Shifts_Open"), AppLanguage.R("Shifts_WaitingForApproval"), AppLanguage.R("Shifts_Closed")
        }, 190);
        _branchBox = UiKit.Combo(new[] { AppLanguage.R("ProductAnalysis_AllBranches") }, 170);
        _branchBox.Visibility = Visibility.Collapsed;

        foreach (var picker in new[] { _fromPicker, _toPicker })
        {
            picker.Height = 42; picker.Width = 150; picker.FontSize = 13; picker.VerticalContentAlignment = VerticalAlignment.Center;
        }

        var filters = new WrapPanel { Orientation = Orientation.Horizontal };
        filters.Children.Add(Group(null, _closeButton));
        if (_canViewAll)
        {
            var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("Shifts_SearchByEmployeeCode"), 300);
            _employeeSearch = searchBox;
            filters.Children.Add(Group(AppLanguage.R("Shifts_Employee"), searchRoot));
            filters.Children.Add(Group(AppLanguage.R("Employees_Branch"), _branchBox));
            _employeeSearch.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
            _employeeSearch.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { _debounce.Stop(); await LoadAsync(); } };
        }
        filters.Children.Add(Group(AppLanguage.R("Employees_Status"), _statusBox));
        filters.Children.Add(Group(AppLanguage.R("Shifts_From"), _fromPicker));
        filters.Children.Add(Group(AppLanguage.R("Shifts_To"), _toPicker));

        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadAsync(); };
        _statusBox.SelectionChanged += async (_, _) => { if (!_suppress) await LoadAsync(); };
        _branchBox.SelectionChanged += async (_, _) => { if (!_suppress) await LoadAsync(); };
        _fromPicker.SelectedDateChanged += async (_, _) => await LoadAsync();
        _toPicker.SelectedDateChanged += async (_, _) => await LoadAsync();

        var columns = new List<TableColumn<ShiftRow>>
        {
            new(AppLanguage.R("Col_Code"), 0.9, (r, _) => Cell(r.EmployeeCode, bold: true)),
            new(AppLanguage.R("Col_Name"), 1.3, (r, _) => Cell(r.EmployeeName)),
            new(AppLanguage.R("Employees_Branch"), 0.9, (r, _) => Cell(string.IsNullOrEmpty(r.BranchName) ? "-" : r.BranchName)),
            new(AppLanguage.R("Col_ShiftNo"), 1.2, (r, _) => Cell(r.ShiftNumber, bold: true)),
            new(AppLanguage.R("Col_ShiftStart"), 1.3, (r, _) => Cell(r.OpenedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm"))),
            new(AppLanguage.R("Col_OpeningBalance"), 1.1, (r, _) => Cell(r.OpeningFloat.ToString("N2"))),
            new(AppLanguage.R("Shifts_CashSales"), 1.0, (r, _) => Cell(r.CashSales.ToString("N2"))),
            new(AppLanguage.R("Shifts_OtherMethods"), 1.0, (r, _) => Cell(r.OtherSales.ToString("N2"))),
            new(AppLanguage.R("Reports_TotalSales"), 1.0, (r, _) => Cell(r.TotalSales.ToString("N2"), bold: true)),
            new(AppLanguage.R("Col_ClosingBalance"), 1.1, (r, _) => Cell(r.ActualTotal is decimal a ? a.ToString("N2") : "-")),
            new(AppLanguage.R("Shifts_Expected"), 1.0, (r, _) => Cell(ExpectedText(r))),
            new(AppLanguage.R("Shifts_Difference"), 0.9, (r, _) => DifferenceCell(r)),
            new(AppLanguage.R("Employees_Status"), 0.9, (r, _) => StatusCell(r)),
            new(AppLanguage.R("Col_ShiftEnd"), 1.3, (r, _) => Cell(r.ClosedAtUtc is DateTime c ? c.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-")),
            new(AppLanguage.R("Shifts_Actions"), 1.0, (r, _) => ActionsCell(r)),
        };
        _table = new PagedTable<ShiftRow>(columns, AppLanguage.R("Shifts_Shifts"), AppLanguage.R("Shifts_NoMatchingShifts"));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Clock", AppLanguage.R("Shifts_ShiftsCashCustody")));
        stack.Children.Add(_message);
        stack.Children.Add(_scopeNote);
        stack.Children.Add(UiKit.Card(filters, 18));
        stack.Children.Add(new Border { Height = 14 });
        stack.Children.Add(UiKit.Card(_table, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };

        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => _debounce.Stop();
    }

    // ------------------------------------------------------------------ pieces of the table

    private static TextBlock Cell(string text, bool bold = false)
    {
        var block = UiKit.Text(text, 12, UiKit.Ink, bold ? FontWeights.SemiBold : FontWeights.Normal);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextAlignment = TextAlignment.Center;
        return block;
    }

    private string ExpectedText(ShiftRow row)
    {
        if (row.ExpectedTotal is not decimal expected) return "-";
        // an open shift's expected cash is hidden from users who may not see it (blind count)
        if (row.Status == CashShiftStatus.Open && !_showExpectedOpen) return "-";
        return expected.ToString("N2");
    }

    private FrameworkElement DifferenceCell(ShiftRow row)
    {
        if (row.Status == CashShiftStatus.Open || row.TotalDifference is not decimal difference) return Cell("-");
        var block = Cell(difference.ToString("+0.00;-0.00;0.00"), bold: true);
        block.Foreground = difference == 0m ? UiKit.B("#2B7A43") : difference < 0m ? UiKit.B("#C23B3B") : UiKit.B("#B66A0A");
        return block;
    }

    private static FrameworkElement StatusCell(ShiftRow row)
    {
        var chip = UiKit.Chip(ShiftText.Outcome(row.Outcome), ShiftText.OutcomeKind(row.Outcome));
        if (row.Status == CashShiftStatus.PendingApproval)
            chip.ToolTip = AppLanguage.R("Shifts_WaitingForTheDifferenceTo");
        return chip;
    }

    private FrameworkElement ActionsCell(ShiftRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

        var details = UiKit.IconButton("Eye", UiKit.B("#D9E9FB"), UiKit.B("#1262C4"), AppLanguage.R("Shifts_ShiftDetails"));
        details.Click += async (_, _) => await ShowDetailsAsync(row);
        panel.Children.Add(details);

        bool own = row.UserId == _session.UserId;
        if (row.Status == CashShiftStatus.Open && (own ? _canClose : _canReconcile))
        {
            var close = UiKit.IconButton("Clock", UiKit.B("#FDE9C8"), UiKit.B("#C27A0C"), AppLanguage.R("Shifts_CloseShift"));
            close.Click += (_, _) => CloseShift(row.ShiftId);
            panel.Children.Add(close);
        }

        if (row.Status == CashShiftStatus.PendingApproval && _canApprove && !own)
        {
            var approve = UiKit.IconButton("Check", UiKit.B("#D7F0DE"), UiKit.B("#2B7A43"), AppLanguage.R("Shifts_ApproveTheDifference"));
            approve.Click += async (_, _) => await ApproveAsync(row);
            panel.Children.Add(approve);
        }

        return panel;
    }

    private static FrameworkElement Group(string? label, FrameworkElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 14, 8) };
        if (label is not null)
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 0, 0, 6) });
        else
            panel.Children.Add(new TextBlock { Text = " ", FontSize = 13, Margin = new Thickness(0, 0, 0, 6) });   // keeps the button level with the fields
        panel.Children.Add(control);
        return panel;
    }

    // ------------------------------------------------------------------ loading

    private async Task LoadAsync()
    {
        int version = ++_version;
        try
        {
            _message.Visibility = Visibility.Collapsed;

            if (!_branchesLoaded && _canViewAll)
            {
                _branches = (await Svc.ListBranchesAsync()).ToList();
                _suppress = true;
                _branchBox.Items.Clear();
                _branchBox.Items.Add(AppLanguage.R("ProductAnalysis_AllBranches"));
                foreach (var branch in _branches) _branchBox.Items.Add(branch.Name);
                _branchBox.SelectedIndex = 0;
                _suppress = false;
                _branchBox.Visibility = _branches.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                _branchesLoaded = true;

                // a branch manager is told what he is looking at: only the shifts of his branch
                var scope = await Svc.GetScopeAsync();
                if (!scope.AllBranches)
                {
                    string? branchName = _branches.FirstOrDefault(b => b.Id == scope.BranchId)?.Name;
                    _scopeNote.Text = branchName is not null
                        ? UiKit.T($"تعرض هذه الشاشة ورديات فرع «{branchName}» فقط.", $"This screen shows the shifts of the '{branchName}' branch only.")
                        : AppLanguage.R("Shifts_ThisScreenShowsYourOwn");
                    _scopeNote.Visibility = Visibility.Visible;
                }
            }

            CashShiftStatus? status = _statusBox.SelectedIndex > 0 && _statusBox.SelectedIndex < StatusOrder.Length ? StatusOrder[_statusBox.SelectedIndex] : null;
            int? branchId = _branchBox.SelectedIndex > 0 && _branchBox.SelectedIndex <= _branches.Count ? _branches[_branchBox.SelectedIndex - 1].Id : null;
            string? code = string.IsNullOrWhiteSpace(_employeeSearch?.Text) ? null : _employeeSearch!.Text.Trim();

            var rows = await Svc.ListAsync(new ShiftListFilter(code, branchId, _fromPicker.SelectedDate, _toPicker.SelectedDate, status));
            if (version != _version) return;   // a newer search was started meanwhile

            _table.SetItems(rows);

            _ownShiftId = await Api.ShiftGateways.Current.RestoreActiveShiftAsync();
            _closeButton.Visibility = _canClose ? Visibility.Visible : Visibility.Collapsed;
            _closeButton.IsEnabled = _ownShiftId is not null;
            _closeButton.ToolTip = _ownShiftId is null ? AppLanguage.R("Shifts_YouHaveNoOpenShift") : null;
        }
        catch (Exception ex)
        {
            _suppress = false;
            _table.SetItems(Array.Empty<ShiftRow>());
            _message.Text = ShiftText.Error(ex);
            _message.Visibility = Visibility.Visible;
        }
    }

    // ------------------------------------------------------------------ actions

    private async void CloseShift(int? shiftId)
    {
        if (shiftId is not int id) return;
        var dialog = new CloseShiftDialog(id) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) await LoadAsync();
    }

    private async Task ApproveAsync(ShiftRow row)
    {
        if (!AppDialogs.Confirm(Window.GetWindow(this),
                UiKit.T($"هل تريد اعتماد فرق الوردية {row.ShiftNumber}؟", $"Approve the difference of shift {row.ShiftNumber}?"),
                AppLanguage.R("Shifts_ApproveTheDifference"), MessageBoxImage.Question)) return;

        try
        {
            await Svc.ApproveDifferenceAsync(row.ShiftId);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            AppDialogs.Error(Window.GetWindow(this), ShiftText.Error(ex), AppLanguage.R("Shifts_CouldNotApprove"));
        }
    }

    private async Task ShowDetailsAsync(ShiftRow row)
    {
        var owner = Window.GetWindow(this);
        try
        {
            string header = UiKit.T($"الوردية {row.ShiftNumber}  |  {row.EmployeeName} ({row.EmployeeCode})", $"Shift {row.ShiftNumber}  |  {row.EmployeeName} ({row.EmployeeCode})");
            if (row.Status == CashShiftStatus.Open)
            {
                AppDialogs.Info(owner, header + "\n\n" + AppLanguage.R("Shifts_TheShiftIsStillOpen"),
                    AppLanguage.R("Shifts_ShiftDetails"));
                return;
            }

            var lines = await Svc.GetSettlementsAsync(row.ShiftId);
            string body = lines.Count == 0
                ? AppLanguage.R("Shifts_NoPerMethodDetailFor")
                : string.Join("\n", lines.Select(l => $"{ShiftText.MethodName(l.Method)}: " + UiKit.T(
                    $"المتوقع {l.Expected:N2} | الفعلي {l.Actual:N2} | الفرق {l.Difference:+0.00;-0.00;0.00}",
                    $"expected {l.Expected:N2} | actual {l.Actual:N2} | difference {l.Difference:+0.00;-0.00;0.00}")));
            AppDialogs.Info(owner, header + "\n\n" + body, AppLanguage.R("Shifts_ShiftDetails"));
        }
        catch (Exception ex)
        {
            AppDialogs.Error(owner, ShiftText.Error(ex), AppLanguage.R("Shifts_CouldNotShowTheDetails"));
        }
    }
}
