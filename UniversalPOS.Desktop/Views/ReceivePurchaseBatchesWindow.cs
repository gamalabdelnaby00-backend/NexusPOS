using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Receiving an order that has batch-stocked products: for each of those lines, the batches that arrived (number, expiry, production
/// date, quantity). The batches of a line must add up to the quantity being received.
/// </summary>
public sealed class ReceivePurchaseBatchesWindow : Window
{
    private sealed class Row
    {
        public TextBox Number { get; } = Field(120);
        public DatePicker Expiry { get; } = new() { Height = 36, Width = 130 };
        public DatePicker Production { get; } = new() { Height = 36, Width = 130 };
        public TextBox Quantity { get; } = Field(80);
    }

    private sealed record LineBlock(PurchaseOrderLine Line, List<Row> Rows, StackPanel RowsPanel);

    private readonly List<LineBlock> _blocks = new();
    private readonly TextBlock _error = new() { Foreground = UiKit.B("#C23B3B"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    /// <summary>The batches entered, once the window was closed with OK.</summary>
    public IReadOnlyList<ReceivedBatchLine>? Result { get; private set; }

    public ReceivePurchaseBatchesWindow(PurchaseOrderDetails order)
    {
        Title = UiKit.T("استلام الطلب ", "Receive order ") + order.OrderNumber;
        Width = 760;
        Height = 600;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = AppLanguage.Direction;
        Background = UiKit.PageBg;

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock
        {
            Text = UiKit.T("أصناف الطلب دي بنظام التشغيلات. اكتب رقم التشغيلة وتاريخ انتهائها وكميتها لكل صنف، ومجموع الكميات لازم يساوي الكمية المستلمة.",
                "These products are stocked by batch. Enter each batch's number, expiry date and quantity; the quantities must add up to the quantity received."),
            Foreground = UiKit.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });

        foreach (var line in order.Lines.Where(l => l.TracksBatches))
            content.Children.Add(BuildBlock(line));

        content.Children.Add(_error);

        var ok = UiKit.PrimaryButton("Check", UiKit.T("استلام الطلب", "Receive the order"));
        ok.Margin = new Thickness(0, 0, 8, 0);
        ok.Click += (_, _) => Confirm();
        var cancel = new Button { Content = UiKit.T("إلغاء", "Cancel"), Padding = new Thickness(18, 8, 18, 8) };
        cancel.Click += (_, _) => DialogResult = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
    }

    private UIElement BuildBlock(PurchaseOrderLine line)
    {
        var rowsPanel = new StackPanel();
        var block = new LineBlock(line, new List<Row>(), rowsPanel);
        _blocks.Add(block);

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = $"{line.Name}  —  " + UiKit.T("الكمية المستلمة: ", "Quantity received: ") + line.BaseQuantity.ToString("0.###", CultureInfo.InvariantCulture),
            FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 14, Margin = new Thickness(0, 0, 0, 8)
        });

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(Caption(UiKit.T("رقم التشغيلة", "Batch number"), 126));
        header.Children.Add(Caption(UiKit.T("تاريخ الانتهاء", "Expiry"), 136));
        header.Children.Add(Caption(UiKit.T("تاريخ الإنتاج", "Produced"), 136));
        header.Children.Add(Caption(UiKit.T("الكمية", "Quantity"), 86));
        panel.Children.Add(header);
        panel.Children.Add(rowsPanel);

        AddRow(block, line.BaseQuantity);   // one batch by default, holding the whole line

        var add = new Button { Content = UiKit.T("+ تشغيلة أخرى", "+ Another batch"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => AddRow(block, null);
        panel.Children.Add(add);

        var card = UiKit.Card(panel, 16);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private static void AddRow(LineBlock block, decimal? quantity)
    {
        var row = new Row();
        if (quantity is decimal q) row.Quantity.Text = q.ToString("0.###", CultureInfo.InvariantCulture);
        block.Rows.Add(row);

        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (UIElement part in new UIElement[] { row.Number, row.Expiry, row.Production, row.Quantity })
        {
            ((FrameworkElement)part).Margin = new Thickness(0, 0, 6, 0);
            line.Children.Add(part);
        }

        var remove = new Button { Content = "×", Width = 30, Height = 36 };
        remove.Click += (_, _) =>
        {
            if (block.Rows.Count <= 1) return;   // a line always has at least one batch
            block.Rows.Remove(row);
            block.RowsPanel.Children.Remove(line);
        };
        line.Children.Add(remove);
        block.RowsPanel.Children.Add(line);
    }

    private void Confirm()
    {
        var result = new List<ReceivedBatchLine>();

        foreach (var block in _blocks)
        {
            decimal total = 0m;
            foreach (var row in block.Rows)
            {
                string number = row.Number.Text.Trim();
                if (number.Length == 0) { Fail(block, UiKit.T("اكتب رقم التشغيلة.", "Enter the batch number.")); return; }
                if (row.Expiry.SelectedDate is not DateTime expiry) { Fail(block, UiKit.T("اختار تاريخ الانتهاء.", "Choose the expiry date.")); return; }
                if (expiry.Date < DateTime.Today) { Fail(block, UiKit.T("تاريخ الانتهاء فات.", "The expiry date has passed.")); return; }
                if (row.Production.SelectedDate is DateTime made && made.Date > expiry.Date) { Fail(block, UiKit.T("تاريخ الإنتاج بعد تاريخ الانتهاء.", "The production date is after the expiry date.")); return; }
                if (!TryNumber(row.Quantity.Text, out decimal quantity) || quantity <= 0m || decimal.Round(quantity, 3) != quantity)
                { Fail(block, UiKit.T("الكمية لازم تكون أكبر من صفر وحتى 3 منازل عشرية.", "The quantity must be greater than zero, with at most 3 decimal places.")); return; }

                total += quantity;
                result.Add(new ReceivedBatchLine(block.Line.ItemId, number, expiry, row.Production.SelectedDate, quantity));
            }

            if (total != block.Line.BaseQuantity)
            {
                Fail(block, UiKit.T($"مجموع كميات التشغيلات ({total:0.###}) لازم يساوي الكمية المستلمة ({block.Line.BaseQuantity:0.###}).",
                    $"The batch quantities ({total:0.###}) must add up to the quantity received ({block.Line.BaseQuantity:0.###})."));
                return;
            }
        }

        Result = result;
        DialogResult = true;
    }

    private void Fail(LineBlock block, string message) => _error.Text = $"{block.Line.Name}: {message}";

    private static bool TryNumber(string text, out decimal value)
    {
        var chars = text.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + (chars[i] - '\u0660'));
            else if (chars[i] is '\u066B' or ',' or '\u060C') chars[i] = '.';
        }

        return decimal.TryParse(new string(chars), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static TextBlock Caption(string text, double width) => new() { Text = text, Width = width, FontSize = 11, Foreground = UiKit.Muted };

    private static TextBox Field(double width) => new()
    {
        Width = width, Height = 36, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0),
        BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
    };
}
