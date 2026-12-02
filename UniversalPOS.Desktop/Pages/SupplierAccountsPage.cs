using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// Supplier accounts: for each supplier what was bought, sent back, paid and what is still owed, with the statement, payments and
/// refunds; and the purchase returns (new, approve, cancel).
/// </summary>
public sealed class SupplierAccountsPage : UserControl
{
    private readonly SupplierAccountService _accounts;
    private readonly PurchaseReturnService _returns;
    private readonly TextBox _search;
    private readonly PagedTable<SupplierBalanceRow> _suppliers;
    private readonly PagedTable<PurchaseReturnRow> _returnsTable;
    private readonly Border _returnsCard;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private IReadOnlyList<SupplierBalanceRow> _rows = Array.Empty<SupplierBalanceRow>();
    private bool _busy;

    public SupplierAccountsPage(SupplierAccountService accounts, PurchaseReturnService returns)
    {
        _accounts = accounts;
        _returns = returns;

        var (searchRoot, searchBox) = UiKit.SearchBox(UiKit.T("ابحث باسم المورد أو الكود أو التليفون", "Search by supplier name, code or phone"));
        _search = searchBox;
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadSuppliersAsync(); };
        _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };

        _suppliers = new PagedTable<SupplierBalanceRow>(SupplierColumns(), UiKit.T("مورد", "suppliers"), UiKit.T("لا يوجد موردين مطابقين.", "No matching suppliers."));
        _returnsTable = new PagedTable<PurchaseReturnRow>(ReturnColumns(), UiKit.T("مرتجع", "returns"), UiKit.T("لا توجد مرتجعات مشتريات.", "No purchase returns."));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Truck", UiKit.T("حسابات الموردين", "Supplier accounts")));

        var top = new StackPanel();
        searchRoot.Margin = new Thickness(0, 0, 0, 14);
        top.Children.Add(searchRoot);
        top.Children.Add(_suppliers);
        stack.Children.Add(UiKit.Card(top, 18));

        var newReturn = UiKit.PrimaryButton("Check", UiKit.T("مرتجع مشتريات جديد", "New purchase return"));
        newReturn.HorizontalAlignment = HorizontalAlignment.Left;
        newReturn.Margin = new Thickness(0, 0, 0, 12);
        newReturn.Visibility = returns.CanCreate ? Visibility.Visible : Visibility.Collapsed;
        newReturn.Click += (_, _) => OpenReturnEditor(null);

        var returnsPanel = new StackPanel();
        returnsPanel.Children.Add(new TextBlock { Text = UiKit.T("مرتجعات المشتريات", "Purchase returns"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 10) });
        returnsPanel.Children.Add(newReturn);
        returnsPanel.Children.Add(_returnsTable);
        _returnsCard = UiKit.Card(returnsPanel, 18);
        _returnsCard.Margin = new Thickness(0, 16, 0, 0);
        stack.Children.Add(_returnsCard);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += async (_, _) => { await LoadSuppliersAsync(); await LoadReturnsAsync(); };
    }

    // ------------------------------------------------------------------ columns

    private IReadOnlyList<TableColumn<SupplierBalanceRow>> SupplierColumns() => new List<TableColumn<SupplierBalanceRow>>
    {
        new(UiKit.T("المورد", "Supplier"), 2.4, (r, _) => UiKit.Text(r.Name, 14, UiKit.Ink, FontWeights.Medium)),
        new(UiKit.T("المشتريات", "Purchases"), 1.2, (r, _) => Ltr(Money(r.Purchases))),
        new(UiKit.T("المرتجعات", "Returns"), 1.1, (r, _) => Ltr(Money(r.Returns))),
        new(UiKit.T("المدفوع", "Paid"), 1.1, (r, _) => Ltr(Money(r.Paid - r.Refunded))),
        new(UiKit.T("المتبقي", "Remaining"), 1.3, (r, _) => r.Remaining switch
        {
            > 0m => UiKit.Chip(Money(r.Remaining), "red"),
            < 0m => UiKit.Chip(UiKit.T("له علينا ", "owes us ") + Money(-r.Remaining), "blue"),
            _ => UiKit.Chip(UiKit.T("مسدّد", "Settled"), "green")
        }),
        new(UiKit.T("إجراءات", "Actions"), 3.6, (r, _) => SupplierActions(r)),
    };

    private IReadOnlyList<TableColumn<PurchaseReturnRow>> ReturnColumns() => new List<TableColumn<PurchaseReturnRow>>
    {
        new(UiKit.T("الرقم", "Number"), 1.5, (r, _) => Ltr(r.ReturnNumber)),
        new(UiKit.T("التاريخ", "Date"), 1.2, (r, _) => Ltr(r.CreatedAtUtc.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))),
        new(UiKit.T("المورد", "Supplier"), 2.0, (r, _) => UiKit.Text(r.SupplierName)),
        new(UiKit.T("الطلب", "Order"), 1.4, (r, _) => Ltr(r.PurchaseNumber)),
        new(UiKit.T("الإجمالي", "Total"), 1.1, (r, _) => Ltr(Money(r.Total))),
        new(UiKit.T("الحالة", "Status"), 1.2, (r, _) => r.Status switch
        {
            PurchaseReturnStatus.Approved => UiKit.Chip(UiKit.T("معتمد", "Approved"), "green"),
            PurchaseReturnStatus.Cancelled => UiKit.Chip(UiKit.T("ملغي", "Cancelled"), "gray"),
            _ => UiKit.Chip(UiKit.T("بانتظار الاعتماد", "Pending"), "orange")
        }),
        new(UiKit.T("السبب", "Reason"), 2.2, (r, _) => UiKit.Text(r.Reason)),
        new(UiKit.T("إجراءات", "Actions"), 2.2, (r, _) => ReturnActions(r)),
    };

    private UIElement SupplierActions(SupplierBalanceRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

        var statement = SmallButton(UiKit.T("كشف حساب", "Statement"));
        statement.Click += (_, _) => new SupplierStatementWindow(_accounts, row) { Owner = Window.GetWindow(this) }.ShowDialog();
        panel.Children.Add(statement);

        if (_accounts.CanRegisterPayment && row.Remaining > 0m)
        {
            var pay = SmallButton(UiKit.T("دفعة", "Pay"));
            pay.Click += async (_, _) => await OpenPaymentAsync(row, refund: false);
            panel.Children.Add(pay);
        }

        if (_accounts.CanRegisterRefund && row.Remaining < 0m)
        {
            var refund = SmallButton(UiKit.T("استرداد", "Refund"));
            refund.Click += async (_, _) => await OpenPaymentAsync(row, refund: true);
            panel.Children.Add(refund);
        }

        if (_returns.CanCreate)
        {
            var back = SmallButton(UiKit.T("مرتجع", "Return"));
            back.Click += (_, _) => OpenReturnEditor(row.SupplierId);
            panel.Children.Add(back);
        }

        return panel;
    }

    private UIElement ReturnActions(PurchaseReturnRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (row.Status != PurchaseReturnStatus.PendingApproval) return panel;

        if (_returns.CanApprove)
        {
            var approve = SmallButton(UiKit.T("اعتماد", "Approve"));
            approve.Click += async (_, _) => await ApproveAsync(row);
            panel.Children.Add(approve);
        }

        if (_returns.CanCreate)
        {
            var cancel = SmallButton(UiKit.T("إلغاء", "Cancel"));
            cancel.Click += async (_, _) => await CancelAsync(row);
            panel.Children.Add(cancel);
        }

        return panel;
    }

    // ------------------------------------------------------------------ loading and actions

    private async System.Threading.Tasks.Task LoadSuppliersAsync()
    {
        try
        {
            _rows = await _accounts.GetBalancesAsync(_search.Text);
            _suppliers.SetItems(_rows);
        }
        catch (Exception ex)
        {
            _suppliers.SetItems(Array.Empty<SupplierBalanceRow>());
            Show(ex);
        }
    }

    private async System.Threading.Tasks.Task LoadReturnsAsync()
    {
        try
        {
            _returnsTable.SetItems(await _returns.ListAsync());
            _returnsCard.Visibility = Visibility.Visible;
        }
        catch (UnauthorizedAccessException)
        {
            _returnsCard.Visibility = Visibility.Collapsed;   // without the purchases permission the returns list stays hidden
        }
        catch (Exception ex)
        {
            Show(ex);
        }
    }

    private async System.Threading.Tasks.Task ReloadAsync()
    {
        await LoadSuppliersAsync();
        await LoadReturnsAsync();
    }

    private async System.Threading.Tasks.Task OpenPaymentAsync(SupplierBalanceRow row, bool refund)
    {
        var dialog = new SupplierPaymentWindow(_accounts, row, refund) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
            await ReloadAsync();
    }

    private void OpenReturnEditor(int? supplierId)
    {
        var editor = new PurchaseReturnEditorWindow(_returns, _rows, supplierId) { Owner = Window.GetWindow(this) };
        editor.ShowDialog();
        if (editor.Saved)
            _ = ReloadAsync();
    }

    private async System.Threading.Tasks.Task ApproveAsync(PurchaseReturnRow row)
    {
        if (_busy) return;
        string question = UiKit.T($"اعتماد المرتجع {row.ReturnNumber}؟ البضاعة هتخرج من المخزون وحساب المورد هيتخصم منه {Money(row.Total)}.",
            $"Approve return {row.ReturnNumber}? The goods leave stock and the supplier's account is credited with {Money(row.Total)}.");
        if (MessageBox.Show(Window.GetWindow(this), question, UiKit.T("مرتجع مشتريات", "Purchase return"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _busy = true;
        try
        {
            await _returns.ApproveAsync(row.Id);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Show(ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private async System.Threading.Tasks.Task CancelAsync(PurchaseReturnRow row)
    {
        if (_busy) return;
        if (MessageBox.Show(Window.GetWindow(this), UiKit.T($"إلغاء المرتجع {row.ReturnNumber}؟", $"Cancel return {row.ReturnNumber}?"),
                UiKit.T("مرتجع مشتريات", "Purchase return"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _busy = true;
        try
        {
            await _returns.CancelAsync(row.Id);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Show(ex);
        }
        finally
        {
            _busy = false;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static string Money(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);

    private static TextBlock Ltr(string text)
    {
        var block = UiKit.Text(text);
        block.FlowDirection = FlowDirection.LeftToRight;
        return block;
    }

    private static Button SmallButton(string text) => new()
    {
        Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(3, 0, 3, 0), FontSize = 12
    };

    private void Show(Exception ex) =>
        MessageBox.Show(Window.GetWindow(this), ErrorMessageMapper.ToUserMessage(ex), UiKit.T("حسابات الموردين", "Supplier accounts"), MessageBoxButton.OK, MessageBoxImage.Warning);
}
