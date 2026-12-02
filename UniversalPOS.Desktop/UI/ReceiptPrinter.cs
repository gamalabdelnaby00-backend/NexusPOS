using System;
using System.Linq;
using System.Printing;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Application.DTOs.Sales;
using UniversalPOS.Application.Settings;
using UniversalPOS.Desktop.Api;
using UniversalPOS.Domain.Entities.Settings;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.UI;

/// <summary>Shows and prints a sale's invoice as designed in Settings (store name, logo, address, phone, lines, paper, printer).</summary>
public static class ReceiptPrinter
{
    /// <summary>
    /// Right after a sale (<paramref name="autoPrint"/>) the invoice is printed straight to the fixed printer when the owner turned
    /// automatic printing on; in every other case the invoice opens in a window with a Print button.
    /// </summary>
    public static async Task ShowAsync(Window owner, SaleDetailsDto details, bool autoPrint, decimal? cashTendered = null)
    {
        string caption = UiKit.T("الفاتورة", "Invoice") + " #" + details.Id;
        var values = await ReceiptTemplateGateways.Current.GetAsync();
        var document = ReceiptComposer.Compose(values, ToData(details, cashTendered), UiKit.IsArabic);

        if (autoPrint && values.AutoPrintAfterSale && !string.IsNullOrWhiteSpace(values.PrinterName))
        {
            try
            {
                Print(document, values.PrinterName, caption);
                return;
            }
            catch (Exception ex)
            {
                // The sale is already saved; if the printer is off, the cashier still gets the invoice on screen.
                AppDialogs.Warning(owner,
                    UiKit.T("تعذرت الطباعة التلقائية على الطابعة المحددة. هتظهر الفاتورة على الشاشة وتقدر تطبعها من هناك.",
                        "Automatic printing to the chosen printer failed. The invoice is shown on screen and can be printed from there.")
                    + "\n\n" + ex.Message, caption);
            }
        }

        ShowWindow(owner, document, values.PrinterName, caption);
    }

    private static ReceiptData ToData(SaleDetailsDto d, decimal? cashTendered) => new(
        d.BranchName,
        d.Id.ToString(),
        d.SaleDate,
        d.CashierName,
        d.Items.Select(i => new ReceiptItemData(i.ProductName, i.Quantity, i.UnitPrice, i.TotalPrice)).ToList(),
        d.Subtotal,
        d.DiscountAmount,
        d.TaxRate is null ? null : (string.IsNullOrWhiteSpace(d.TaxName) ? UiKit.T("ضريبة", "Tax") : d.TaxName),
        d.TaxAmount,
        d.TotalAmount,
        d.Payments.Select(p => new ReceiptPaymentData(ShiftText.MethodName(p.Method), p.Amount, p.Method == PaymentMethod.Cash)).ToList(),
        cashTendered,
        UiKit.T("ج.م", "EGP"),
        d.TaxIncluded);

    private static void ShowWindow(Window owner, ReceiptDocument document, string? printerName, string caption)
    {
        var window = new Window
        {
            Title = caption, Width = 460, Height = 700, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = AppLanguage.Direction, Background = UiKit.PageBg
        };

        var print = UiKit.PrimaryButton("Printer", UiKit.T("طباعة", "Print"));
        print.Margin = new Thickness(0, 0, 8, 0);
        var close = new Button { Content = UiKit.T("إغلاق", "Close"), Padding = new Thickness(18, 8, 18, 8) };
        close.Click += (_, _) => window.Close();
        print.Click += (_, _) =>
        {
            try { Print(document, printerName, caption); }
            catch (Exception ex) { AppDialogs.Error(window, ex.Message, caption); }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(10) };
        buttons.Children.Add(print);
        buttons.Children.Add(close);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 14, 0, 14),
            Content = ReceiptView.Build(document)
        });

        window.Content = panel;
        window.ShowDialog();
    }

    /// <summary>Prints to the fixed printer without asking, or lets the cashier choose when no printer is set.</summary>
    private static void Print(ReceiptDocument document, string? printerName, string description)
    {
        var dialog = new PrintDialog();
        if (!string.IsNullOrWhiteSpace(printerName))
        {
            using var server = new LocalPrintServer();
            dialog.PrintQueue = server.GetPrintQueue(printerName);
        }
        else if (dialog.ShowDialog() != true)
        {
            return;
        }

        var visual = ReceiptView.Build(document, forPrint: true);
        visual.Measure(new Size(visual.Width, double.PositiveInfinity));
        visual.Arrange(new Rect(new Point(0, 0), visual.DesiredSize));
        visual.UpdateLayout();
        dialog.PrintVisual(visual, description);
    }
}
