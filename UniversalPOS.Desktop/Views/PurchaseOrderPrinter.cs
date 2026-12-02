using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Prints a purchase order. Every figure comes from the saved order (PurchaseOrderDetails), including the unit names and
/// prices frozen on the lines, so an old order prints exactly as it was approved.
/// </summary>
public static class PurchaseOrderPrinter
{
    public static void ShowPreview(Window? owner, PurchaseOrderDetails order)
    {
        var document = BuildDocument(order);

        var preview = new Window
        {
            Title = AppLanguage.T($"طلب شراء {order.OrderNumber}", $"Purchase order {order.OrderNumber}"),
            Width = 900, Height = 760, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = AppLanguage.Direction, Background = UiKit.PageBg
        };

        var print = UiKit.PrimaryButton("Printer", AppLanguage.R("PurchaseOrderPrinter_Print"));
        print.HorizontalAlignment = HorizontalAlignment.Left;
        print.Margin = new Thickness(14);
        print.Click += (_, _) =>
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true) return;
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;
            document.PagePadding = new Thickness(40);
            document.ColumnWidth = dialog.PrintableAreaWidth;
            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, order.OrderNumber);
        };

        var panel = new DockPanel();
        DockPanel.SetDock(print, Dock.Bottom);
        panel.Children.Add(print);
        panel.Children.Add(new FlowDocumentScrollViewer { Document = document, Margin = new Thickness(12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        preview.Content = panel;
        preview.ShowDialog();
    }

    private static FlowDocument BuildDocument(PurchaseOrderDetails o)
    {
        bool ar = AppLanguage.IsArabic;
        string T(string a, string e) => ar ? a : e;
        string Local(DateTime? utc) => utc is null ? "-" : utc.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm");

        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = 13, PagePadding = new Thickness(40),
            FlowDirection = AppLanguage.Direction, Background = Brushes.White
        };

        // ---- header: the fixed NexusPOS logo and the document title
        var header = new Table();
        header.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        header.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
        var headerRow = new TableRow();
        var logoCell = new TableCell();
        if (BrandAssets.Emblem is { } emblem)
            logoCell.Blocks.Add(new BlockUIContainer(new Image { Source = emblem, Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left }));
        logoCell.Blocks.Add(new Paragraph(new Run("NexusPOS")) { FontSize = 18, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue, Margin = new Thickness(0) });
        var titleCell = new TableCell();
        titleCell.Blocks.Add(new Paragraph(new Run(T("طلب شراء", "Purchase order"))) { FontSize = 26, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, Margin = new Thickness(0) });
        titleCell.Blocks.Add(new Paragraph(new Run(o.OrderNumber)) { FontSize = 16, TextAlignment = TextAlignment.Center, Foreground = Brushes.DimGray });
        headerRow.Cells.Add(logoCell); headerRow.Cells.Add(titleCell);
        var headerGroup = new TableRowGroup();
        headerGroup.Rows.Add(headerRow);
        header.RowGroups.Add(headerGroup);
        doc.Blocks.Add(header);

        // ---- order information
        var info = new Table { Margin = new Thickness(0, 14, 0, 14), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1) };
        for (int i = 0; i < 4; i++) info.Columns.Add(new TableColumn { Width = new GridLength(i % 2 == 0 ? 1.1 : 1.9, GridUnitType.Star) });
        var infoGroup = new TableRowGroup();
        void Pair(string l1, string v1, string l2, string v2)
        {
            var row = new TableRow();
            var texts = new[] { l1, v1, l2, v2 };
            for (int i = 0; i < texts.Length; i++)
            {
                bool isLabel = i % 2 == 0;
                row.Cells.Add(new TableCell(new Paragraph(new Run(texts[i])) { Margin = new Thickness(0), FontWeight = isLabel ? FontWeights.SemiBold : FontWeights.Normal })
                { Padding = new Thickness(6), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(0, 0, 0, 0.5) });
            }
            infoGroup.Rows.Add(row);
        }
        Pair(T("المورد", "Supplier"), o.Names.SupplierName, T("الفرع", "Branch"), o.Names.BranchName);
        Pair(T("هاتف المورد", "Supplier phone"), o.Names.SupplierPhone ?? "-", T("الرقم الضريبي", "Tax number"), o.Names.SupplierTaxNumber ?? "-");
        Pair(T("تاريخ الإنشاء", "Created"), Local(o.CreatedAtUtc), T("أنشأه", "Created by"), o.Names.CreatedByName);
        Pair(T("تاريخ الموافقة", "Approved on"), Local(o.ApprovedAtUtc), T("وافق عليه", "Approved by"), o.Names.ApprovedByName ?? "-");
        info.RowGroups.Add(infoGroup);
        doc.Blocks.Add(info);

        // ---- lines
        var table = new Table { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), CellSpacing = 0 };
        double[] widths = { 0.5, 1.2, 3, 1.3, 1, 1.2, 1.3 };
        foreach (var width in widths) table.Columns.Add(new TableColumn { Width = new GridLength(width, GridUnitType.Star) });
        var head = new TableRowGroup();
        var headRow = new TableRow { Background = Brushes.Gainsboro };
        foreach (var title in new[] { "#", T("الكود", "Code"), T("الصنف", "Product"), T("الوحدة", "Unit"), T("الكمية", "Qty"), T("سعر الوحدة", "Unit price"), T("الإجمالي", "Total") })
            headRow.Cells.Add(Cell(title, true));
        head.Rows.Add(headRow);
        table.RowGroups.Add(head);
        var body = new TableRowGroup();
        int index = 1;
        foreach (var line in o.Lines)
        {
            var row = new TableRow();
            row.Cells.Add(Cell(index++.ToString()));
            row.Cells.Add(Cell(line.Code));
            row.Cells.Add(Cell(line.Name));
            row.Cells.Add(Cell(ar ? line.UnitNameAr : line.UnitNameEn));
            row.Cells.Add(Cell(line.Quantity.ToString("0.###")));
            row.Cells.Add(Cell(line.UnitCost.ToString("N2")));
            row.Cells.Add(Cell(line.LineTotal.ToString("N2")));
            body.Rows.Add(row);
        }
        table.RowGroups.Add(body);
        doc.Blocks.Add(table);

        doc.Blocks.Add(new Paragraph(new Run(T("إجمالي الطلب: ", "Order total: ") + o.TotalAmount.ToString("N2")))
        {
            FontSize = 18, FontWeight = FontWeights.Bold, TextAlignment = ar ? TextAlignment.Left : TextAlignment.Right, Margin = new Thickness(0, 14, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(o.Notes))
            doc.Blocks.Add(new Paragraph(new Run(T("ملاحظات: ", "Notes: ") + o.Notes)) { Foreground = Brushes.DimGray });
        return doc;
    }

    private static TableCell Cell(string text, bool bold = false) =>
        new(new Paragraph(new Run(text)) { Margin = new Thickness(0), FontWeight = bold ? FontWeights.Bold : FontWeights.Normal })
        {
            Padding = new Thickness(6, 5, 6, 5), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(0.5)
        };
}
