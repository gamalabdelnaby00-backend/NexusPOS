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
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// One purchase order in full: supplier, branch, creator, lines and totals, plus (for reviewers) an analysis built from real
/// stock and sales. Reviewers can change quantities, remove a line, approve or reject. Prices are never editable here and
/// approving does not receive the goods or change stock.
/// </summary>
public sealed class PurchaseOrderDetailsWindow : Window
{
    private readonly int _purchaseId;
    // A new service (with its own short-lived DbContext) for every call, so the screen always reads what is really stored
    // after an approval / edit and never a stale tracked copy.
    private static Api.IPurchaseGateway _orders => Api.PurchaseGateways.Current;
    private static Api.IPurchaseGateway _analysis => Api.PurchaseGateways.Current;
    private readonly PermissionChecker _permissions = App.Services.GetRequiredService<PermissionChecker>();
    private readonly CurrentUserSession _session = App.Services.GetRequiredService<CurrentUserSession>();
    private readonly ContentControl _host = new();
    private bool _busy;

    /// <summary>True when something changed (approved, rejected, edited, received) so the list should refresh.</summary>
    public bool Changed { get; private set; }

    public PurchaseOrderDetailsWindow(int purchaseId)
    {
        _purchaseId = purchaseId;
        Title = AppLanguage.R("PurchaseOrderDetails_PurchaseOrderDetailsNexusPOS");
        Width = 1240; Height = 860; MinWidth = 980; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24), Child = _host } };
        Loaded += async (_, _) => await ReloadAsync();
    }

    private bool Can(string code) => _session.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase) || _permissions.HasPermission(code);

    private async Task ReloadAsync()
    {
        try
        {
            var order = await _orders.GetDetailsAsync(_purchaseId);
            PurchaseAnalysis? analysis = null;
            bool reviewer = Can(PermissionCodes.Purchases.Approve) || Can(PermissionCodes.Purchases.EditPending);
            if (reviewer && order.Status is PurchaseStatus.PendingApproval or PurchaseStatus.Approved)
            {
                try { analysis = await _analysis.AnalyzeAsync(_purchaseId); }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Purchase analysis unavailable: " + ex.Message); }
            }
            _host.Content = Build(order, analysis);
        }
        catch (Exception ex)
        {
            _host.Content = new TextBlock { Text = ErrorMessageMapper.ToUserMessage(ex), Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        }
    }

    // ------------------------------------------------------------------ view

    private UIElement Build(PurchaseOrderDetails o, PurchaseAnalysis? analysis)
    {
        bool pending = o.Status == PurchaseStatus.PendingApproval;
        var root = new StackPanel();

        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        title.Children.Add(UiKit.Icon("Doc", 30, UiKit.DeepBlue));
        title.Children.Add(new TextBlock { Text = AppLanguage.R("PurchaseOrderDetails_PurchaseOrder") + o.OrderNumber, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue, Margin = new Thickness(12, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(StatusChip(o.Status));
        root.Children.Add(title);

        root.Children.Add(InfoCard(o));
        root.Children.Add(LinesCard(o, pending && Can(PermissionCodes.Purchases.EditPending)));
        if (analysis is not null) root.Children.Add(AnalysisCard(analysis));
        root.Children.Add(Footer(o));
        return root;
    }

    private static Border StatusChip(PurchaseStatus status) => UiKit.Chip(status switch
    {
        PurchaseStatus.PendingApproval => AppLanguage.R("Purchases_WaitingForApproval"),
        PurchaseStatus.Approved => AppLanguage.R("Purchases_Approved"),
        PurchaseStatus.Rejected => AppLanguage.R("Purchases_Rejected"),
        PurchaseStatus.Received => AppLanguage.R("Purchases_Received"),
        PurchaseStatus.Cancelled => AppLanguage.R("Purchases_Cancelled"),
        _ => AppLanguage.R("Purchases_Processing")
    }, status switch
    {
        PurchaseStatus.Approved or PurchaseStatus.Received => "green",
        PurchaseStatus.Rejected or PurchaseStatus.Cancelled => "red",
        _ => "orange"
    });

    private static string Local(DateTime? utc) => utc is null ? "-" : utc.Value.ToLocalTime().ToString("yyyy/MM/dd  HH:mm");

    private UIElement InfoCard(PurchaseOrderDetails o)
    {
        var n = o.Names;
        var rows = new List<(string, string)>
        {
            (AppLanguage.R("Purchases_Supplier"), n.SupplierName),
            (AppLanguage.R("PurchaseOrderDetails_SupplierPhone"), n.SupplierPhone ?? "-"),
            (AppLanguage.R("Suppliers_TaxNumber"), n.SupplierTaxNumber ?? "-"),
            (AppLanguage.R("Employees_Branch"), n.BranchName),
            (AppLanguage.R("AccountEditor_CreatedBy"), n.CreatedByName),
            (AppLanguage.R("PurchaseOrderDetails_CreatedOn"), Local(o.CreatedAtUtc)),
            (AppLanguage.R("Purchases_ApprovedBy"), n.ApprovedByName ?? "-"),
            (AppLanguage.R("Purchases_ApprovedOn"), Local(o.ApprovedAtUtc)),
        };
        if (o.Status == PurchaseStatus.Rejected)
        {
            rows.Add((AppLanguage.R("PurchaseOrderDetails_RejectedBy"), n.RejectedByName ?? "-"));
            rows.Add((AppLanguage.R("PurchaseOrderDetails_RejectedOn"), Local(o.RejectedAtUtc)));
            rows.Add((AppLanguage.R("PurchaseOrderDetails_RejectionReason"), string.IsNullOrWhiteSpace(o.RejectionReason) ? "-" : o.RejectionReason!));
        }
        if (o.Status == PurchaseStatus.Received)
        {
            rows.Add((AppLanguage.R("PurchaseOrderDetails_ReceivedBy"), n.ReceivedByName ?? "-"));
            rows.Add((AppLanguage.R("PurchaseOrderDetails_ReceivedOn"), Local(o.ReceivedAtUtc)));
        }
        if (o.LastModifiedAtUtc is not null) rows.Add((AppLanguage.R("AccountEditor_LastModified"), Local(o.LastModifiedAtUtc)));
        if (!string.IsNullOrWhiteSpace(o.Notes)) rows.Add((AppLanguage.R("PurchaseOrderDetails_Notes"), o.Notes!));

        var grid = new Grid();
        for (int c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c % 2 == 0 ? 1.1 : 1.9, GridUnitType.Star) });
        int perRow = 2;
        for (int i = 0; i < rows.Count; i++)
        {
            int r = i / perRow, col = (i % perRow) * 2;
            while (grid.RowDefinitions.Count <= r) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Item1, Foreground = UiKit.Muted, FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 6, 8, 6) };
            var value = new TextBlock { Text = rows[i].Item2, Foreground = UiKit.Ink, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 16, 6) };
            Grid.SetRow(label, r); Grid.SetColumn(label, col);
            Grid.SetRow(value, r); Grid.SetColumn(value, col + 1);
            grid.Children.Add(label); grid.Children.Add(value);
        }
        var card = UiKit.Card(grid, 18);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private UIElement LinesCard(PurchaseOrderDetails o, bool editable)
    {
        var columns = new List<TableColumn<PurchaseOrderLine>>
        {
            new("#", 0.5, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("PurchaseOrderDetails_Code"), 1.1, (l, _) => UiKit.Text(l.Code)),
            new(AppLanguage.R("Products_Product"), 2.6, (l, _) => UiKit.Text(l.Name, 13, UiKit.Ink, FontWeights.SemiBold), HorizontalAlignment.Left),
            new(AppLanguage.R("PurchaseOrderDetails_Unit"), 1.1, (l, _) => UiKit.Text(AppLanguage.IsArabic ? l.UnitNameAr : l.UnitNameEn)),
            new(AppLanguage.R("Products_Quantity"), 0.9, (l, _) => UiKit.Text(l.Quantity.ToString("0.###"))),
            new(AppLanguage.R("PurchaseOrderDetails_UnitPrice"), 1.0, (l, _) => UiKit.Text(l.UnitCost.ToString("N2"))),
            new(AppLanguage.R("PurchaseOrderDetails_LineTotal"), 1.1, (l, _) => UiKit.Text(l.LineTotal.ToString("N2"), 13, UiKit.Ink, FontWeights.SemiBold)),
        };
        if (editable)
            columns.Add(new(AppLanguage.R("Employees_Actions"), 1.1, (l, _) => LineActions(l)));

        var table = new PagedTable<PurchaseOrderLine>(columns, AppLanguage.R("PurchaseOrderDetails_Items"), AppLanguage.R("PurchaseOrderDetails_TheOrderHasNoItems"));
        table.SetItems(o.Lines);

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = AppLanguage.R("PurchaseOrderDetails_RequestedItems"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 10) });
        stack.Children.Add(table);
        stack.Children.Add(new TextBlock
        {
            Text = AppLanguage.R("PurchaseOrderDetails_OrderTotal") + o.TotalAmount.ToString("N2"), FontSize = 19, FontWeight = FontWeights.Bold,
            Foreground = UiKit.DeepBlue, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right
        });
        var card = UiKit.Card(stack, 18);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private FrameworkElement LineActions(PurchaseOrderLine line)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var edit = UiKit.IconButton("Edit", UiKit.B("#FDE9C8"), UiKit.B("#C27A0C"), AppLanguage.R("PurchaseOrderDetails_EditQuantity"));
        edit.Click += async (_, _) => await EditQuantityAsync(line);
        var delete = UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), AppLanguage.R("PurchaseOrderDetails_RemoveItem"));
        delete.Click += async (_, _) => await RemoveAsync(line);
        panel.Children.Add(edit); panel.Children.Add(delete);
        return panel;
    }

    private UIElement AnalysisCard(PurchaseAnalysis a)
    {
        string name(PurchaseAnalysisLine l) => l.Name;
        var columns = new List<TableColumn<PurchaseAnalysisLine>>
        {
            new(AppLanguage.R("ProductAnalysis_Product"), 2.2, (l, _) => UiKit.Text(l.Name, 13, UiKit.Ink, FontWeights.SemiBold), HorizontalAlignment.Left),
            new(AppLanguage.R("PurchaseOrderDetails_CurrentStock"), 1.0, (l, _) => UiKit.Text(l.CurrentStock.ToString("0.##"))),
            new(AppLanguage.R("PurchaseOrderDetails_Minimum"), 0.9, (l, _) => UiKit.Text(l.MinStock.ToString("0.##"))),
            new(AppLanguage.T($"المباع ({a.PeriodDays} يوم)", $"Sold ({a.PeriodDays} d)"), 1.0, (l, _) => UiKit.Text(l.SoldInPeriod.ToString("0.##"))),
            new(AppLanguage.R("PurchaseOrderDetails_DailyRate"), 0.9, (l, _) => UiKit.Text(l.AverageDailySales.ToString("0.##"))),
            new(AppLanguage.R("PurchaseOrderDetails_CoversDays"), 0.9, (l, _) => UiKit.Text(l.DaysOfCover is decimal d ? d.ToString("0.#") : "-")),
            new(AppLanguage.R("PurchaseOrderDetails_RequestedBaseUnits"), 1.2, (l, _) => UiKit.Text(l.RequestedBaseQuantity.ToString("0.##"))),
            new(AppLanguage.R("PurchaseOrderDetails_SuggestedQty"), 1.1, (l, _) => UiKit.Text(l.SuggestedBaseQuantity is decimal s ? s.ToString("0.##") : AppLanguage.R("PurchaseOrderDetails_NoSalesData"), 12.5, l.SuggestedBaseQuantity is null ? UiKit.Muted : UiKit.Ink)),
            new(AppLanguage.R("PurchaseOrderDetails_Alert"), 1.4, (l, _) => AlertCell(l)),
            new(AppLanguage.R("PurchaseOrderDetails_SalesRank"), 0.9, (l, _) => UiKit.Text("#" + l.SalesRank)),
        };
        var table = new PagedTable<PurchaseAnalysisLine>(columns, AppLanguage.R("PurchaseOrderDetails_Items"), AppLanguage.R("PurchaseOrderDetails_NoData"));
        table.SetItems(a.Lines);

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = AppLanguage.R("PurchaseOrderDetails_ItemAnalysisFromRealSales"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(new TextBlock
        {
            Text = AppLanguage.R("PurchaseOrderDetails_ASuggestionIsOnlyShown"),
            Foreground = UiKit.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        stack.Children.Add(table);

        string Join(IEnumerable<PurchaseAnalysisLine> lines) => lines.Any() ? string.Join("، ", lines.Select(l => $"{name(l)} ({l.SoldInPeriod:0.##})")) : "-";
        stack.Children.Add(new TextBlock { Text = AppLanguage.R("PurchaseOrderDetails_BestSellers") + Join(a.BestSellers), Foreground = UiKit.B("#2B7A43"), FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 4) });
        stack.Children.Add(new TextBlock { Text = AppLanguage.R("PurchaseOrderDetails_SlowestSellers") + Join(a.WorstSellers), Foreground = UiKit.B("#B66A0A"), FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap });

        var card = UiKit.Card(stack, 18);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private static FrameworkElement AlertCell(PurchaseAnalysisLine l)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        if (l.BelowOrAtMinimum) panel.Children.Add(UiKit.Chip(AppLanguage.R("PurchaseOrderDetails_AtMinimum"), "red"));
        else if (l.NearStockout) panel.Children.Add(UiKit.Chip(AppLanguage.R("PurchaseOrderDetails_NearStockOut"), "orange"));
        else panel.Children.Add(UiKit.Text("-"));
        return panel;
    }

    private UIElement Footer(PurchaseOrderDetails o)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };

        if (o.Status == PurchaseStatus.PendingApproval && Can(PermissionCodes.Purchases.Approve))
        {
            var approve = UiKit.ActionButton("Check", AppLanguage.R("PurchaseOrderDetails_Approve"), UiKit.B("#1FA257"), Brushes.White);
            approve.Click += async (_, _) => await ApproveAsync(o);
            var reject = UiKit.ActionButton("Cancel", AppLanguage.R("PurchaseOrderDetails_Reject"), UiKit.B("#D64545"), Brushes.White);
            reject.Margin = new Thickness(10, 0, 0, 0);
            reject.Click += async (_, _) => await RejectAsync();
            buttons.Children.Add(approve); buttons.Children.Add(reject);
        }

        if (o.Status == PurchaseStatus.Approved && Can(PermissionCodes.Purchases.Receive))
        {
            var receive = UiKit.ActionButton("Inventory", AppLanguage.R("PurchaseOrderDetails_ReceiveGoods"), UiKit.Blue, Brushes.White);
            receive.Margin = new Thickness(10, 0, 0, 0);
            receive.Click += async (_, _) => await ReceiveAsync(o);
            buttons.Children.Add(receive);
        }

        if (o.Status is PurchaseStatus.Approved or PurchaseStatus.Received && Can(PermissionCodes.Purchases.Print))
        {
            var print = UiKit.ActionButton("Printer", AppLanguage.R("PurchaseOrderDetails_PrintOrder"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
            print.Margin = new Thickness(10, 0, 0, 0);
            print.Click += (_, _) => PurchaseOrderPrinter.ShowPreview(this, o);
            buttons.Children.Add(print);
        }

        var close = UiKit.ActionButton("Cancel", AppLanguage.R("MyPermissions_Close"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        close.Margin = new Thickness(10, 0, 0, 0);
        close.Click += (_, _) => Close();
        buttons.Children.Add(close);
        return buttons;
    }

    // ------------------------------------------------------------------ actions

    private async Task RunAsync(Func<Task> action, string? success = null)
    {
        if (_busy) return;
        _busy = true;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            await action();
            Changed = true;
            await ReloadAsync();
            if (success is not null) MessageBox.Show(success, Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (ConcurrencyConflictException)
        {
            MessageBox.Show(AppLanguage.R("PurchaseOrderDetails_ThisOrderWasChangedBy"),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Changed = true;
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ErrorMessageMapper.ToUserMessage(ex), Title, MessageBoxButton.OK, MessageBoxImage.Error);
            await ReloadAsync();
        }
        finally
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
            _busy = false;
        }
    }

    private Task EditQuantityAsync(PurchaseOrderLine line)
    {
        // Only the quantity can be changed here (no unit, no price).
        var result = PurchasePrompts.AskLine(this, line.Name, null, line.UnitCode, line.Quantity);
        if (result is not { } edited) return Task.CompletedTask;
        return RunAsync(() => Api.PurchaseGateways.Current.UpdateItemQuantityAsync(_purchaseId, line.ItemId, edited.Quantity));
    }

    private Task RemoveAsync(PurchaseOrderLine line)
    {
        var answer = MessageBox.Show(AppLanguage.T($"هل تريد حذف الصنف «{line.Name}» من الطلب؟", $"Remove '{line.Name}' from the order?"),
            AppLanguage.R("PurchaseOrderDetails_ConfirmRemoval"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return Task.CompletedTask;
        return RunAsync(() => Api.PurchaseGateways.Current.RemoveItemAsync(_purchaseId, line.ItemId));
    }

    private Task ApproveAsync(PurchaseOrderDetails o)
    {
        var answer = MessageBox.Show(
            AppLanguage.T($"هل تريد الموافقة على طلب الشراء {o.OrderNumber} بإجمالي {o.TotalAmount:N2}؟\nالموافقة لا تعني استلام البضاعة ولا تزيد المخزون.",
                          $"Approve purchase order {o.OrderNumber} with a total of {o.TotalAmount:N2}?\nApproval does not receive the goods or increase stock."),
            AppLanguage.R("PurchaseOrderDetails_ConfirmApproval"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return Task.CompletedTask;
        return RunAsync(() => Api.PurchaseGateways.Current.ApproveAsync(_purchaseId),
            AppLanguage.R("PurchaseOrderDetails_TheOrderWasApprovedStock"));
    }

    private Task RejectAsync()
    {
        string? reason = PurchasePrompts.AskText(this, AppLanguage.R("PurchaseOrderDetails_RejectPurchaseOrder"),
            AppLanguage.R("PurchaseOrderDetails_ReasonForRejectionOptional"));
        if (reason is null) return Task.CompletedTask;
        return RunAsync(() => Api.PurchaseGateways.Current.RejectAsync(_purchaseId, reason),
            AppLanguage.R("PurchaseOrderDetails_TheOrderWasRejected"));
    }

    private Task ReceiveAsync(PurchaseOrderDetails o)
    {
        // Lines of batch-stocked products arrive batch by batch: the dialog asks for them and is the confirmation too.
        if (o.Lines.Any(l => l.TracksBatches))
        {
            var dialog = new ReceivePurchaseBatchesWindow(o) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Result is null) return Task.CompletedTask;
            var entered = dialog.Result;
            return RunAsync(() => Api.PurchaseGateways.Current.ReceiveAsync(_purchaseId, entered),
                AppLanguage.R("PurchaseOrderDetails_TheGoodsWereReceivedAnd"));
        }

        var answer = MessageBox.Show(
            AppLanguage.T($"هل وصلت بضاعة الطلب {o.OrderNumber}؟ سيتم زيادة المخزون بالكميات المعتمدة.", $"Did the goods of order {o.OrderNumber} arrive? Stock will be increased by the approved quantities."),
            AppLanguage.R("PurchaseOrderDetails_ConfirmReceiving"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return Task.CompletedTask;
        return RunAsync(() => Api.PurchaseGateways.Current.ReceiveAsync(_purchaseId),
            AppLanguage.R("PurchaseOrderDetails_TheGoodsWereReceivedAnd"));
    }
}
