using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UniversalPOS.Application.Batches;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// Batches and expiry: which products are stocked by batch, and the batches of a product in this branch (number, dates, quantity,
/// status). Turning batch tracking on or off for a product is done here too.
/// </summary>
public sealed class BatchesPage : UserControl
{
    private readonly BatchTrackingService _service;
    private readonly BatchReceiptService _receipts;
    private readonly bool _canSeeCost;
    private readonly TextBox _search;
    private readonly PagedTable<BatchProductRow> _products;
    private readonly PagedTable<BatchRow> _batches;
    private readonly TextBlock _batchesTitle;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private int? _selectedProductId;
    private bool _busy;

    public BatchesPage(BatchTrackingService service, BatchReceiptService receipts, bool canSeeCost)
    {
        _service = service;
        _receipts = receipts;
        _canSeeCost = canSeeCost;

        var (searchRoot, searchBox) = UiKit.SearchBox(UiKit.T("ابحث باسم المنتج أو الكود أو الباركود", "Search by product name, code or barcode"));
        _search = searchBox;
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        searchRoot.Margin = new Thickness(0, 0, 0, 14);
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadProductsAsync(); };
        _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };

        _products = new PagedTable<BatchProductRow>(ProductColumns(), UiKit.T("منتج", "products"), UiKit.T("لا توجد منتجات مطابقة.", "No matching products."));
        _batchesTitle = new TextBlock
        {
            Text = UiKit.T("اختار منتجًا لعرض تشغيلاته.", "Choose a product to see its batches."),
            FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 12)
        };
        _batches = new PagedTable<BatchRow>(BatchColumns(), UiKit.T("تشغيلة", "batches"),
            UiKit.T("لا توجد تشغيلات بكمية في هذا الفرع.", "No batch holds stock in this branch."));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Inventory", UiKit.T("التشغيلات والصلاحية", "Batches and expiry")));

        var productsPanel = new StackPanel();
        productsPanel.Children.Add(searchRoot);
        productsPanel.Children.Add(_products);
        stack.Children.Add(UiKit.Card(productsPanel, 18));

        var batchesPanel = new StackPanel();
        batchesPanel.Children.Add(_batchesTitle);
        batchesPanel.Children.Add(_batches);
        var batchesCard = UiKit.Card(batchesPanel, 18);
        batchesCard.Margin = new Thickness(0, 16, 0, 0);
        stack.Children.Add(batchesCard);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += async (_, _) => await LoadProductsAsync();
    }

    // ------------------------------------------------------------------ columns

    private IReadOnlyList<TableColumn<BatchProductRow>> ProductColumns() => new List<TableColumn<BatchProductRow>>
    {
        new("#", 0.5, (_, i) => UiKit.Text(i.ToString())),
        new(UiKit.T("الكود", "Code"), 1.2, (r, _) => Ltr(r.Code)),
        new(UiKit.T("المنتج", "Product"), 2.6, (r, _) => UiKit.Text(r.Name, 14, UiKit.Ink, FontWeights.Medium)),
        new(UiKit.T("نظام التخزين", "Stocking"), 1.6, (r, _) =>
            UiKit.Chip(r.TracksBatches ? UiKit.T("بالتشغيلات", "By batch") : UiKit.T("عادي", "Plain"), r.TracksBatches ? "blue" : "gray")),
        new(UiKit.T("الرصيد", "Stock"), 1.0, (r, _) => Ltr(r.StockQuantity.ToString("0.###", CultureInfo.InvariantCulture))),
        new(UiKit.T("في التشغيلات", "In batches"), 1.1, (r, _) =>
            Ltr(r.TracksBatches ? r.BatchedQuantity.ToString("0.###", CultureInfo.InvariantCulture) : "-")),
        new(UiKit.T("بدون تشغيلة", "No batch"), 1.1, (r, _) =>
            Ltr(r.TracksBatches ? Math.Max(0m, r.StockQuantity - r.BatchedQuantity).ToString("0.###", CultureInfo.InvariantCulture) : "-")),
        new(UiKit.T("إجراءات", "Actions"), 3.6, (r, _) => Actions(r)),
    };

    private IReadOnlyList<TableColumn<BatchRow>> BatchColumns()
    {
        var columns = new List<TableColumn<BatchRow>>
        {
            new(UiKit.T("رقم التشغيلة", "Batch number"), 1.8, (r, _) => r.IsOpening
                ? UiKit.Chip(UiKit.T("افتتاحية", "Opening"), "gray")
                : Ltr(r.BatchNumber)),
            new(UiKit.T("تاريخ الإنتاج", "Produced"), 1.3, (r, _) => Ltr(Date(r.ProductionDate))),
            new(UiKit.T("تاريخ الانتهاء", "Expires"), 1.3, (r, _) => Ltr(Date(r.ExpiryDate))),
            new(UiKit.T("الحالة", "Status"), 1.3, (r, _) => StatusChip(r)),
            new(UiKit.T("الكمية", "Quantity"), 1.0, (r, _) => Ltr(r.Quantity.ToString("0.###", CultureInfo.InvariantCulture))),
        };

        if (_canSeeCost)
        {
            columns.Add(new(UiKit.T("التكلفة", "Cost"), 1.1, (r, _) => Ltr(r.UnitCost.ToString("N2", CultureInfo.InvariantCulture))));
            columns.Add(new(UiKit.T("القيمة", "Value"), 1.2, (r, _) => Ltr((r.UnitCost * r.Quantity).ToString("N2", CultureInfo.InvariantCulture))));
        }

        return columns;
    }

    private static string Date(DateTime? d) => d is null ? "-" : d.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static TextBlock Ltr(string text)
    {
        var block = UiKit.Text(text);
        block.FlowDirection = FlowDirection.LeftToRight;
        return block;
    }

    private static UIElement StatusChip(BatchRow row) => BatchExpiry.StatusOf(row.ExpiryDate, DateTime.Today) switch
    {
        BatchStatus.Expired => UiKit.Chip(UiKit.T("منتهية", "Expired"), "red"),
        BatchStatus.Valid => UiKit.Chip(UiKit.T("صالحة", "Valid"), "green"),
        _ => UiKit.Chip(UiKit.T("بدون تاريخ", "No expiry"), "gray")
    };

    private UIElement Actions(BatchProductRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

        var show = SmallButton(UiKit.T("عرض التشغيلات", "Show batches"));
        show.Click += async (_, _) => await ShowBatchesAsync(row);
        panel.Children.Add(show);

        if (row.TracksBatches && _receipts.CanReceive)
        {
            var receive = SmallButton(UiKit.T("استلام تشغيلة", "Receive batch"));
            receive.Click += async (_, _) => await ReceiveAsync(row);
            panel.Children.Add(receive);
        }

        if (_service.CanChangeTracking)
        {
            var toggle = SmallButton(row.TracksBatches ? UiKit.T("إيقاف التتبع", "Turn off") : UiKit.T("تفعيل التتبع", "Turn on"));
            toggle.Click += async (_, _) => await ToggleAsync(row);
            panel.Children.Add(toggle);
        }

        return panel;
    }

    private static Button SmallButton(string text) => new()
    {
        Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(3, 0, 3, 0), FontSize = 12
    };

    // ------------------------------------------------------------------ loading and actions

    private async System.Threading.Tasks.Task LoadProductsAsync()
    {
        try
        {
            _products.SetItems(await _service.ListProductsAsync(_search.Text));
        }
        catch (Exception ex)
        {
            _products.SetItems(Array.Empty<BatchProductRow>());
            Show(ex);
        }
    }

    private async System.Threading.Tasks.Task ShowBatchesAsync(BatchProductRow row)
    {
        try
        {
            _selectedProductId = row.ProductId;
            _batchesTitle.Text = UiKit.T("تشغيلات: ", "Batches of: ") + row.Name;
            _batches.SetItems(row.TracksBatches ? await _service.ListBatchesAsync(row.ProductId) : Array.Empty<BatchRow>());
        }
        catch (Exception ex)
        {
            Show(ex);
        }
    }

    private async System.Threading.Tasks.Task ReceiveAsync(BatchProductRow row)
    {
        if (_busy) return;

        var dialog = new ReceiveBatchWindow(row) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Result is null)
            return;

        _busy = true;
        try
        {
            await _receipts.ReceiveAsync(dialog.Result);
            await LoadProductsAsync();
            await ShowBatchesAsync(row);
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

    private async System.Threading.Tasks.Task ToggleAsync(BatchProductRow row)
    {
        if (_busy) return;   // one click is one change

        bool enable = !row.TracksBatches;
        string question = enable
            ? UiKit.T($"تفعيل نظام التشغيلات للمنتج «{row.Name}»؟\nالرصيد الحالي هيتسجّل كتشغيلة افتتاحية بدون تاريخ صلاحية، وتقدر تضيف باقي التشغيلات عند الاستلام.",
                $"Turn on batch stocking for \"{row.Name}\"?\nThe current stock becomes an opening batch with no expiry date; other batches are added when stock is received.")
            : UiKit.T($"إيقاف نظام التشغيلات للمنتج «{row.Name}»؟", $"Turn off batch stocking for \"{row.Name}\"?");

        if (MessageBox.Show(Window.GetWindow(this), question, UiKit.T("التشغيلات", "Batches"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _busy = true;
        try
        {
            await _service.SetTrackingAsync(row.ProductId, enable);
            await LoadProductsAsync();
            if (_selectedProductId == row.ProductId)
                await ShowBatchesAsync(row with { TracksBatches = enable });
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

    private void Show(Exception ex) =>
        MessageBox.Show(Window.GetWindow(this), ErrorMessageMapper.ToUserMessage(ex), UiKit.T("التشغيلات", "Batches"), MessageBoxButton.OK, MessageBoxImage.Warning);
}
