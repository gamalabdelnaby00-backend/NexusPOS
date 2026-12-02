using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// A new purchase return: pick the supplier and the received order, say how much of each line goes back (and from which batch for
/// batch-stocked products), and give the reason. It is saved pending; approving it (here or from the list) sends the goods out.
/// </summary>
public sealed class PurchaseReturnEditorWindow : Window
{
    private sealed class LineRow
    {
        public required ReturnableLine Line { get; init; }
        public TextBox Quantity { get; } = new()
        {
            Width = 90, Height = 34, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
        };
        public ComboBox? Batch { get; set; }
        public IReadOnlyList<BatchRow> Batches { get; set; } = Array.Empty<BatchRow>();
    }

    private readonly PurchaseReturnService _service;
    private readonly IReadOnlyList<SupplierBalanceRow> _suppliers;
    private readonly ComboBox _supplier;
    private readonly ComboBox _purchase = UiKit.Combo(Array.Empty<string>(), 320);
    private readonly TextBox _reason = new()
    {
        Height = 60, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 13, MaxLength = 500, Padding = new Thickness(10, 6, 10, 6),
        BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
    };
    private readonly StackPanel _lines = new();
    private readonly TextBlock _error = new() { Foreground = UiKit.B("#C23B3B"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _save;
    private readonly List<LineRow> _rows = new();
    private IReadOnlyList<ReceivedPurchaseOption> _purchases = Array.Empty<ReceivedPurchaseOption>();
    private bool _loading;

    /// <summary>True once a return was saved, so the list behind refreshes.</summary>
    public bool Saved { get; private set; }

    public PurchaseReturnEditorWindow(PurchaseReturnService service, IReadOnlyList<SupplierBalanceRow> suppliers, int? supplierId)
    {
        _service = service;
        _suppliers = suppliers;

        Title = UiKit.T("مرتجع مشتريات جديد", "New purchase return");
        Width = 780;
        Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = AppLanguage.Direction;
        Background = UiKit.PageBg;

        _supplier = UiKit.Combo(suppliers.Select(s => s.Name).ToArray(), 320);
        _supplier.SelectionChanged += async (_, _) => await LoadPurchasesAsync();
        _purchase.SelectionChanged += async (_, _) => await LoadLinesAsync();

        _save = UiKit.PrimaryButton("Check", UiKit.T("حفظ المرتجع", "Save the return"));
        _save.Click += async (_, _) => await SaveAsync();
        var close = new Button { Content = UiKit.T("إغلاق", "Close"), Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_save);
        buttons.Children.Add(close);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(Labeled(UiKit.T("المورد", "Supplier"), _supplier));
        panel.Children.Add(Labeled(UiKit.T("الطلب المستلم", "Received order"), _purchase));
        panel.Children.Add(_lines);
        panel.Children.Add(Labeled(UiKit.T("سبب المرتجع *", "Reason *"), _reason));
        panel.Children.Add(_error);
        panel.Children.Add(buttons);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };

        Loaded += (_, _) =>
        {
            int index = supplierId is int id ? suppliers.ToList().FindIndex(s => s.SupplierId == id) : -1;
            if (index >= 0) _supplier.SelectedIndex = index;
        };
    }

    // ------------------------------------------------------------------ loading

    private async System.Threading.Tasks.Task LoadPurchasesAsync()
    {
        _purchase.Items.Clear();
        _lines.Children.Clear();
        _rows.Clear();
        if (_supplier.SelectedIndex < 0) return;

        try
        {
            _loading = true;
            _purchases = await _service.ListReceivedPurchasesAsync(_suppliers[_supplier.SelectedIndex].SupplierId);
            foreach (var p in _purchases)
                _purchase.Items.Add($"{p.Number} — {p.ReceivedAtUtc.ToLocalTime():dd/MM/yyyy} — {p.Total.ToString("N2", CultureInfo.InvariantCulture)}");
            _loading = false;

            if (_purchases.Count > 0) _purchase.SelectedIndex = 0;
            else _error.Text = UiKit.T("مفيش طلبات مستلمة للمورد ده.", "This supplier has no received orders.");
        }
        catch (Exception ex)
        {
            _loading = false;
            Fail(ex);
        }
    }

    private async System.Threading.Tasks.Task LoadLinesAsync()
    {
        if (_loading || _purchase.SelectedIndex < 0 || _purchase.SelectedIndex >= _purchases.Count) return;

        _lines.Children.Clear();
        _rows.Clear();
        _error.Text = string.Empty;

        try
        {
            var lines = await _service.GetReturnableLinesAsync(_purchases[_purchase.SelectedIndex].PurchaseId);
            foreach (var line in lines)
            {
                var row = new LineRow { Line = line };
                _rows.Add(row);

                var grid = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                grid.Children.Add(new TextBlock
                {
                    Text = line.ProductName, Width = 210, FontWeight = FontWeights.Medium, Foreground = UiKit.Ink, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                grid.Children.Add(new TextBlock
                {
                    Text = UiKit.T($"مستلم {line.ReceivedQuantity:0.###} · رجع {line.AlreadyReturned:0.###} · متاح {line.Returnable:0.###}",
                        $"received {line.ReceivedQuantity:0.###} · returned {line.AlreadyReturned:0.###} · left {line.Returnable:0.###}"),
                    Width = 230, Foreground = UiKit.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight
                });
                row.Quantity.IsEnabled = line.Returnable > 0m;
                row.Quantity.Margin = new Thickness(0, 0, 8, 0);
                grid.Children.Add(row.Quantity);

                if (line.TracksBatches && line.Returnable > 0m)
                {
                    row.Batches = await _service.ListBatchesAsync(line.ProductId);
                    row.Batch = UiKit.Combo(row.Batches.Select(b =>
                        $"{(b.IsOpening ? UiKit.T("افتتاحية", "Opening") : b.BatchNumber)} — {(b.ExpiryDate is null ? "-" : b.ExpiryDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture))} — {b.Quantity:0.###}").ToArray(), 220);
                    if (row.Batches.Count > 0) row.Batch.SelectedIndex = 0;
                    grid.Children.Add(row.Batch);
                }

                _lines.Children.Add(grid);
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    // ------------------------------------------------------------------ saving

    private async System.Threading.Tasks.Task SaveAsync()
    {
        _error.Text = string.Empty;
        if (_purchase.SelectedIndex < 0 || _purchase.SelectedIndex >= _purchases.Count)
        {
            _error.Text = UiKit.T("اختار الطلب.", "Choose the order.");
            return;
        }
        if (string.IsNullOrWhiteSpace(_reason.Text))
        {
            _error.Text = UiKit.T("اكتب سبب المرتجع.", "Enter the reason for the return.");
            return;
        }

        var requested = new List<RequestedReturnLine>();
        foreach (var row in _rows.Where(r => !string.IsNullOrWhiteSpace(r.Quantity.Text)))
        {
            if (!NumberInput.TryParse(row.Quantity.Text, out decimal quantity) || quantity <= 0m || decimal.Round(quantity, 3) != quantity)
            {
                _error.Text = row.Line.ProductName + ": " + UiKit.T("الكمية لازم تكون أكبر من صفر وحتى 3 منازل عشرية.", "the quantity must be greater than zero, with at most 3 decimal places.");
                return;
            }

            int? batchId = null;
            if (row.Line.TracksBatches)
            {
                if (row.Batch is null || row.Batch.SelectedIndex < 0)
                {
                    _error.Text = row.Line.ProductName + ": " + UiKit.T("اختار التشغيلة.", "choose the batch.");
                    return;
                }
                batchId = row.Batches[row.Batch.SelectedIndex].BatchId;
            }

            requested.Add(new RequestedReturnLine(row.Line.PurchaseItemId, quantity, batchId));
        }

        if (requested.Count == 0)
        {
            _error.Text = UiKit.T("اكتب كمية المرتجع لصنف واحد على الأقل.", "Enter the quantity to return for at least one line.");
            return;
        }

        _save.IsEnabled = false;   // one click is one return
        try
        {
            int id = await _service.CreateAsync(new CreatePurchaseReturnRequest(_purchases[_purchase.SelectedIndex].PurchaseId, _reason.Text, requested));
            Saved = true;

            if (_service.CanApprove &&
                MessageBox.Show(this, UiKit.T("تم حفظ المرتجع. تعتمده دلوقتي؟ الاعتماد بيطلّع البضاعة من المخزون ويخصم من حساب المورد.",
                        "The return was saved. Approve it now? Approving takes the goods out of stock and credits the supplier."),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                await _service.ApproveAsync(id);
            }

            Close();
        }
        catch (Exception ex)
        {
            Fail(ex);
            _save.IsEnabled = !Saved;   // after a save only the approval failed: the return exists and is approved from the list
            if (Saved) Close();
        }
    }

    private void Fail(Exception ex) => _error.Text = ErrorMessageMapper.ToUserMessage(ex);

    private static StackPanel Labeled(string label, UIElement control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(control);
        return stack;
    }
}
