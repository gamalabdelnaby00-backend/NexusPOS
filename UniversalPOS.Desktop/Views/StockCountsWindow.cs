using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Stock count history: every count with its branch, who counted, when it started and was approved, its status and the
/// total shortage / surplus. A new count is started from here (this freezes the system balances); an open count can be
/// continued, and an open count that is no longer wanted can be cancelled.
/// </summary>
public sealed class StockCountsWindow : Window
{
    private static Api.IStockCountGateway Svc => Api.StockCountGateways.Current;

    private IReadOnlyList<StockCountRow> _all = Array.Empty<StockCountRow>();
    private List<StockBranchOption> _branches = new();
    private bool _branchesLoaded;
    private bool _canCount;

    private readonly TextBox _search;
    private readonly ComboBox _statusFilter;
    private readonly ComboBox _branchFilter = new();
    private readonly PagedTable<StockCountRow> _table;
    private readonly Button _startButton;
    private readonly TextBlock _message = new() { Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };

    private static readonly StockAdjustmentStatus?[] StatusOrder =
    {
        null, StockAdjustmentStatus.Draft, StockAdjustmentStatus.Approved, StockAdjustmentStatus.Cancelled
    };

    /// <summary>True when a count was started, saved, approved or cancelled here, so the caller can refresh its balances.</summary>
    public bool Changed { get; private set; }

    public StockCountsWindow()
    {
        Title = AppLanguage.R("StockCounts_StockCountsNexusPOS");
        Width = 1240; Height = 780; MinWidth = 980; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _startButton = UiKit.PrimaryButton("Plus", AppLanguage.R("StockCounts_StartANewCount"));
        _startButton.IsEnabled = false;   // enabled once the permission is known
        _startButton.Click += async (_, _) => await StartAsync();

        _statusFilter = UiKit.Combo(StatusOrder.Select(s => s is null ? AppLanguage.R("Products_AllStatuses") : StockCountText.Status(s.Value)));
        _statusFilter.SelectionChanged += (_, _) => ApplyFilter();

        _branchFilter.Style = (Style)System.Windows.Application.Current.FindResource("ShellComboBox");
        _branchFilter.MinWidth = 170;
        _branchFilter.Visibility = Visibility.Collapsed;   // shown only when the system has more than one branch
        _branchFilter.SelectionChanged += async (_, _) => { if (_branchesLoaded) await LoadAsync(); };

        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("StockCounts_SearchByCountNumberOr"));
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        for (int i = 0; i < 3; i++) toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _branchFilter.Margin = new Thickness(12, 0, 0, 0);
        _statusFilter.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        var parts = new FrameworkElement[] { _startButton, _branchFilter, _statusFilter, searchRoot };
        for (int i = 0; i < parts.Length; i++) { Grid.SetColumn(parts[i], i); toolbar.Children.Add(parts[i]); }

        var columns = new List<TableColumn<StockCountRow>>
        {
            new("#", 0.5, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("StockCounts_CountNo"), 1.5, (r, _) => UiKit.Text(r.CountNumber, 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("Employees_Branch"), 1.1, (r, _) => UiKit.Text(string.IsNullOrEmpty(r.BranchName) ? "-" : r.BranchName)),
            new(AppLanguage.R("StockCounts_CountedBy"), 1.4, (r, _) => UiKit.Text(string.IsNullOrEmpty(r.CountedByName) ? "-" : r.CountedByName)),
            new(AppLanguage.R("StockCounts_Started"), 1.5, (r, _) => UiKit.Text(r.StartedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm"))),
            new(AppLanguage.R("StockCounts_ApprovedOn"), 1.5, (r, _) => UiKit.Text(r.ApprovedAtUtc is DateTime a ? a.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-")),
            new(AppLanguage.R("Employees_Status"), 1.2, (r, _) => UiKit.Chip(StockCountText.Status(r.Status), StockCountText.StatusKind(r.Status))),
            new(AppLanguage.R("StockCounts_Items"), 0.8, (r, _) => UiKit.Text(r.ItemsCount.ToString("N0"))),
            new(AppLanguage.R("StockCounts_TotalShortage"), 1.1, (r, _) => UiKit.Text(r.ShortageTotal == 0m ? "0" : r.ShortageTotal.ToString("0.###"), 13, r.ShortageTotal > 0m ? UiKit.B("#C23B3B") : UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("StockCounts_TotalSurplus"), 1.1, (r, _) => UiKit.Text(r.SurplusTotal == 0m ? "0" : r.SurplusTotal.ToString("0.###"), 13, r.SurplusTotal > 0m ? UiKit.B("#2B7A43") : UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("Employees_Actions"), 1.1, (r, _) => ActionsCell(r)),
        };
        _table = new PagedTable<StockCountRow>(columns, AppLanguage.R("StockCounts_Counts"), AppLanguage.R("StockCounts_NoMatchingStockCounts"));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Inventory", AppLanguage.R("StockCounts_StockCounts")));
        stack.Children.Add(_message);
        stack.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24), Child = stack } };

        Loaded += async (_, _) => await LoadAsync();
    }

    private FrameworkElement ActionsCell(StockCountRow row)
    {
        bool open = row.Status == StockAdjustmentStatus.Draft;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var view = UiKit.IconButton(open ? "Edit" : "Eye", UiKit.B("#D9E9FB"), UiKit.B("#1262C4"),
            open ? AppLanguage.R("StockCounts_ContinueTheCount") : AppLanguage.R("StockCounts_ViewTheCount"));
        view.Click += (_, _) => OpenSheet(row.Id);

        var cancel = UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"),
            open ? AppLanguage.R("StockCountSheet_CancelTheCount") : AppLanguage.R("StockCounts_OnlyAnOpenCountCan"));
        cancel.IsEnabled = open && _canCount;
        cancel.Click += async (_, _) => await CancelAsync(row);

        panel.Children.Add(view); panel.Children.Add(cancel);
        return panel;
    }

    private async Task LoadAsync()
    {
        try
        {
            _message.Visibility = Visibility.Collapsed;
            _canCount = Svc.CanCount;
            _startButton.IsEnabled = _canCount;

            if (!_branchesLoaded)
            {
                _branches = (await Svc.ListBranchesAsync()).ToList();
                _branchFilter.Items.Clear();
                _branchFilter.Items.Add(AppLanguage.R("StockCounts_AllBranches"));
                foreach (var branch in _branches) _branchFilter.Items.Add(branch.Name);
                _branchFilter.SelectedIndex = 0;
                _branchFilter.Visibility = _branches.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                _branchesLoaded = true;
            }

            int? branchId = _branchFilter.SelectedIndex > 0 && _branchFilter.SelectedIndex <= _branches.Count
                ? _branches[_branchFilter.SelectedIndex - 1].Id : null;
            _all = await Svc.ListAsync(new StockCountFilter(branchId, null));
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<StockCountRow>());
            _message.Text = StockCountText.Error(ex);
            _message.Visibility = Visibility.Visible;
        }
    }

    private void ApplyFilter()
    {
        if (_table is null || _all is null) return;
        string term = _search.Text.Trim();
        StockAdjustmentStatus? status = _statusFilter.SelectedIndex > 0 && _statusFilter.SelectedIndex < StatusOrder.Length
            ? StatusOrder[_statusFilter.SelectedIndex] : null;

        var rows = _all.Where(r =>
            (status is null || r.Status == status) &&
            (term.Length == 0 ||
             r.CountNumber.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             r.CountedByName.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _table.SetItems(rows);
    }

    private async Task StartAsync()
    {
        var confirm = AppDialogs.Show(this,
            AppLanguage.R("StockCounts_TheCurrentSystemBalancesOf"),
            AppLanguage.R("StockCounts_StartANewCount"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _startButton.IsEnabled = false;
            var result = await Svc.StartAsync();
            Changed = true;

            if (result.Success)
            {
                await LoadAsync();
                OpenSheet(result.CountId);
            }
            else if (result.ExistingCountId is int existing)
            {
                var answer = AppDialogs.Show(this,
                    AppLanguage.T($"يوجد جرد مفتوح رقم {result.CountNumber} لهذا الفرع، ولا يمكن بدء جرد آخر قبل اعتماده أو إلغائه. هل تريد متابعته؟",
                        $"Count {result.CountNumber} is still open for this branch; another one cannot start before it is approved or cancelled. Continue it?"),
                    AppLanguage.R("StockCounts_ACountIsAlreadyOpen"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes) OpenSheet(existing);
            }
        }
        catch (Exception ex)
        {
            AppDialogs.Show(this, StockCountText.Error(ex), AppLanguage.R("StockCounts_CouldNotStartTheCount"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _startButton.IsEnabled = _canCount;
        }
    }

    private async void OpenSheet(int countId)
    {
        try
        {
            var sheet = new StockCountSheetWindow(countId) { Owner = this };
            sheet.ShowDialog();
            if (sheet.Changed) Changed = true;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            AppDialogs.Show(this, StockCountText.Error(ex), AppLanguage.R("StockCounts_CouldNotOpenTheCount"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CancelAsync(StockCountRow row)
    {
        var answer = AppDialogs.Show(this,
            AppLanguage.T($"هل تريد إلغاء الجرد {row.CountNumber}؟ لن يتغير رصيد أي منتج.", $"Cancel count {row.CountNumber}? No product balance will change."),
            AppLanguage.R("Purchases_ConfirmCancellation"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            await Svc.CancelAsync(row.Id);
            Changed = true;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            AppDialogs.Show(this, StockCountText.Error(ex), AppLanguage.R("Purchases_CouldNotCancel"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

/// <summary>Texts shared by the stock count screens: statuses and the translated business-rule errors.</summary>
internal static class StockCountText
{
    public static string Status(StockAdjustmentStatus status) => status switch
    {
        StockAdjustmentStatus.Draft => AppLanguage.R("StockCounts_Open"),
        StockAdjustmentStatus.Approved => AppLanguage.R("StockCounts_Approved"),
        _ => AppLanguage.R("Purchases_Cancelled")
    };

    public static string StatusKind(StockAdjustmentStatus status) => status switch
    {
        StockAdjustmentStatus.Approved => "green",
        StockAdjustmentStatus.Cancelled => "red",
        _ => "orange"
    };

    public static string Error(Exception ex)
    {
        if (ex is StockCountException sc)
        {
            string detail = sc.Detail is { Length: > 0 } d ? $" ({d})" : "";
            return sc.Code switch
            {
                StockCountException.NotOpen => AppLanguage.R("StockCounts_ThisCountIsNoLonger"),
                StockCountException.NothingCounted => AppLanguage.R("StockCountSheet_EnterTheCountedQuantityOf"),
                StockCountException.InvalidQuantity => AppLanguage.T($"الكمية غير صحيحة{detail}: يجب ألا تكون سالبة وبحد أقصى 3 منازل عشرية.", $"Invalid quantity{detail}: it cannot be negative and can have at most 3 decimal places."),
                StockCountException.UnitNotAllowed => AppLanguage.T($"وحدة العد غير متاحة لهذا المنتج{detail}.", $"That counting unit is not available for this product{detail}."),
                StockCountException.ItemNotFound => AppLanguage.R("StockCounts_TheProductIsNotPart"),
                StockCountException.NoBranch => AppLanguage.R("StockCounts_YourAccountHasNoBranch"),
                StockCountException.NoProducts => AppLanguage.R("StockCounts_ThereAreNoProductsTo"),
                StockCountException.BalanceTooLow => AppLanguage.T($"رصيد المنتج الحالي{detail} أقل من العجز المسجل، ربما تم بيع كميات أثناء الجرد. راجع الكمية الفعلية.", $"The current balance{detail} is lower than the recorded shortage; stock may have been sold during the count. Review the counted quantity."),
                _ => sc.Message
            };
        }

        if (ex is ConcurrencyConflictException)
            return AppLanguage.R("StockCounts_TheCountOrABalance");

        return ErrorMessageMapper.ToUserMessage(ex);
    }
}
