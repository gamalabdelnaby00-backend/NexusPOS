using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// Purchase orders list. Everything goes through PurchaseOrderService, which applies the permissions: people who can only
/// create orders see their own, reviewers see all. The eye opens the full details (review, approve, receive, print).
/// </summary>
public sealed class PurchasesPage : UserControl
{
    private static Api.IPurchaseGateway Orders => Api.PurchaseGateways.Current;

    private readonly PermissionChecker _permissions = App.Services.GetRequiredService<PermissionChecker>();
    private readonly CurrentUserSession _session = App.Services.GetRequiredService<CurrentUserSession>();
    private IReadOnlyList<PurchaseOrderRow> _all = Array.Empty<PurchaseOrderRow>();
    private readonly TextBox _search;
    private readonly ComboBox _supplierFilter;
    private readonly ComboBox _statusFilter;
    private readonly PagedTable<PurchaseOrderRow> _table;
    private readonly TextBlock _message = new() { Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };

    private static readonly PurchaseStatus?[] StatusOrder =
    {
        null, PurchaseStatus.PendingApproval, PurchaseStatus.Approved, PurchaseStatus.Rejected, PurchaseStatus.Received, PurchaseStatus.Cancelled, PurchaseStatus.Draft
    };

    public PurchasesPage()
    {
        var add = UiKit.PrimaryButton("Plus", AppLanguage.R("Purchases_NewPurchaseOrder"));
        add.IsEnabled = Can(PermissionCodes.Purchases.Create);
        add.Click += (_, _) => AddOrder();

        _supplierFilter = UiKit.Combo(new[] { AppLanguage.R("Purchases_AllSuppliers") });
        _statusFilter = UiKit.Combo(StatusOrder.Select(s => s is null ? AppLanguage.R("Products_AllStatuses") : StatusText(s.Value)));
        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("Purchases_SearchByOrderNumberOr"));
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();
        _supplierFilter.SelectionChanged += (_, _) => ApplyFilter();
        _statusFilter.SelectionChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        for (int i = 0; i < 3; i++) toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _supplierFilter.Margin = new Thickness(12, 0, 0, 0);
        _statusFilter.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        var parts = new FrameworkElement[] { add, _supplierFilter, _statusFilter, searchRoot };
        for (int i = 0; i < parts.Length; i++) { Grid.SetColumn(parts[i], i); toolbar.Children.Add(parts[i]); }

        var columns = new List<TableColumn<PurchaseOrderRow>>
        {
            new("#", 0.5, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("Purchases_OrderNo"), 1.5, (p, _) => UiKit.Text(p.OrderNumber, 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("Purchases_Supplier"), 1.8, (p, _) => UiKit.Text(p.SupplierName), HorizontalAlignment.Left),
            new(AppLanguage.R("Employees_Branch"), 1.1, (p, _) => UiKit.Text(string.IsNullOrEmpty(p.BranchName) ? "-" : p.BranchName)),
            new(AppLanguage.R("Purchases_CreatedBy"), 1.3, (p, _) => UiKit.Text(string.IsNullOrEmpty(p.CreatedByName) ? "-" : p.CreatedByName)),
            new(AppLanguage.R("Purchases_Created"), 1.4, (p, _) => UiKit.Text(p.CreatedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm"))),
            new(AppLanguage.R("Purchases_Total"), 1.0, (p, _) => UiKit.Text(p.TotalAmount.ToString("N2"), 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("Employees_Status"), 1.4, (p, _) => UiKit.Chip(StatusText(p.Status), StatusKind(p.Status))),
            new(AppLanguage.R("Purchases_ApprovedOn"), 1.3, (p, _) => UiKit.Text(p.ApprovedAtUtc is DateTime a ? a.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-")),
            new(AppLanguage.R("Purchases_ApprovedBy"), 1.2, (p, _) => UiKit.Text(p.ApprovedByName ?? "-")),
            new(AppLanguage.R("Employees_Actions"), 1.1, (p, _) => ActionsCell(p)),
        };
        _table = new PagedTable<PurchaseOrderRow>(columns, AppLanguage.R("Purchases_Orders"), AppLanguage.R("Purchases_NoMatchingPurchaseOrders"));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Doc", AppLanguage.R("Purchases_Purchases")));
        stack.Children.Add(_message);
        stack.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += async (_, _) => await LoadAsync();
    }

    private bool Can(string code) => _session.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase) || _permissions.HasPermission(code);

    // The creator sees "approved" as done; the internal status stays Approved.
    private static string StatusText(PurchaseStatus s) => s switch
    {
        PurchaseStatus.PendingApproval => AppLanguage.R("Purchases_WaitingForApproval"),
        PurchaseStatus.Approved => AppLanguage.R("Purchases_Approved"),
        PurchaseStatus.Rejected => AppLanguage.R("Purchases_Rejected"),
        PurchaseStatus.Received => AppLanguage.R("Purchases_Received"),
        PurchaseStatus.Cancelled => AppLanguage.R("Purchases_Cancelled"),
        _ => AppLanguage.R("Purchases_Processing")
    };

    private static string StatusKind(PurchaseStatus s) => s switch
    {
        PurchaseStatus.Approved or PurchaseStatus.Received => "green",
        PurchaseStatus.Rejected or PurchaseStatus.Cancelled => "red",
        _ => "orange"
    };

    private Window? Owner => Window.GetWindow(this);

    private FrameworkElement ActionsCell(PurchaseOrderRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var view = UiKit.IconButton("Eye", UiKit.B("#D9E9FB"), UiKit.B("#1262C4"), AppLanguage.R("Purchases_ViewOrder"));
        view.Click += (_, _) => OpenDetails(row.Id);
        var cancel = UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"),
            row.Status == PurchaseStatus.PendingApproval ? AppLanguage.R("Purchases_CancelOrder") : AppLanguage.R("Purchases_OnlyOrdersWaitingForApproval"));
        cancel.IsEnabled = row.Status == PurchaseStatus.PendingApproval && Can(PermissionCodes.Purchases.Cancel);
        cancel.Click += async (_, _) => await CancelAsync(row);
        panel.Children.Add(view); panel.Children.Add(cancel);
        return panel;
    }

    private async Task LoadAsync()
    {
        try
        {
            _message.Visibility = Visibility.Collapsed;
            _all = await Orders.ListAsync();

            string? previous = _supplierFilter.SelectedIndex > 0 ? _supplierFilter.SelectedItem?.ToString() : null;
            _supplierFilter.Items.Clear();
            _supplierFilter.Items.Add(AppLanguage.R("Purchases_AllSuppliers"));
            foreach (var name in _all.Select(r => r.SupplierName).Distinct().OrderBy(x => x)) _supplierFilter.Items.Add(name);
            _supplierFilter.SelectedItem = previous is not null && _supplierFilter.Items.Contains(previous) ? previous : _supplierFilter.Items[0];
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<PurchaseOrderRow>());
            _message.Text = ErrorMessageMapper.ToUserMessage(ex);
            _message.Visibility = Visibility.Visible;
        }
    }

    private void ApplyFilter()
    {
        if (_table is null || _all is null) return;
        string term = _search.Text.Trim();
        string? supplier = _supplierFilter.SelectedIndex > 0 ? _supplierFilter.SelectedItem?.ToString() : null;
        PurchaseStatus? status = _statusFilter.SelectedIndex > 0 && _statusFilter.SelectedIndex < StatusOrder.Length ? StatusOrder[_statusFilter.SelectedIndex] : null;

        var rows = _all.Where(p =>
            (supplier is null || string.Equals(p.SupplierName, supplier, StringComparison.CurrentCultureIgnoreCase)) &&
            (status is null || p.Status == status) &&
            (term.Length == 0 || p.OrderNumber.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             p.SupplierName.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _table.SetItems(rows);
    }

    private async void AddOrder()
    {
        try
        {
            var editor = new PurchaseOrderEditorWindow { Owner = Owner };
            if (editor.ShowDialog() == true) await LoadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Main_CouldNotOpenScreen"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OpenDetails(int id)
    {
        try
        {
            var window = new PurchaseOrderDetailsWindow(id) { Owner = Owner };
            window.ShowDialog();
            if (window.Changed) await LoadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Purchases_CouldNotOpenTheOrder"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CancelAsync(PurchaseOrderRow row)
    {
        var answer = MessageBox.Show(AppLanguage.T($"هل تريد إلغاء طلب الشراء {row.OrderNumber}؟", $"Cancel purchase order {row.OrderNumber}?"),
            AppLanguage.R("Purchases_ConfirmCancellation"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            await Orders.CancelAsync(row.Id);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Purchases_CouldNotCancel"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
