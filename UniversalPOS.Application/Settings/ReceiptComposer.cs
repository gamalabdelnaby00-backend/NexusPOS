using System.Globalization;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Entities.Settings;

namespace UniversalPOS.Application.Settings;

/// <summary>
/// Builds the invoice lines from the designed template and the sale. The live preview in Settings and the real printout both
/// use this, so what the owner sees while designing is what gets printed. Every number is shown with digits 0-9.
/// </summary>
public static class ReceiptComposer
{
    public static ReceiptDocument Compose(ReceiptTemplate template, ReceiptData data, bool arabic) =>
        Compose((template ?? throw new ArgumentNullException(nameof(template))).ToValues(), data, arabic);

    /// <summary>Works on the values, so an invoice can be drawn from a template that is still being edited, or never configured.</summary>
    public static ReceiptDocument Compose(ReceiptTemplateValues template, ReceiptData data, bool arabic)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(data);

        var culture = NumberCulture.WithEnglishDigits(new CultureInfo(arabic ? "ar-EG" : "en-US"));
        string L(string ar, string en) => arabic ? ar : en;
        string Money(decimal v) => v.ToString("N2", culture);
        string Qty(decimal v) => v.ToString("0.###", culture);

        var lines = new List<ReceiptLine>();

        byte[]? logo = template.ShowLogo && template.LogoImage is { Length: > 0 } ? template.LogoImage : null;
        if (logo is not null)
            lines.Add(new ReceiptLine(ReceiptLineKind.Logo, string.Empty));

        if (!string.IsNullOrWhiteSpace(template.StoreName))
            lines.Add(new ReceiptLine(ReceiptLineKind.Title, template.StoreName));

        // The owner's own line wins; without one, the sale's branch name (only known when the store has several branches).
        string? branchLine = !string.IsNullOrWhiteSpace(template.BranchLine) ? template.BranchLine : data.BranchName;
        if (template.ShowBranchName && !string.IsNullOrWhiteSpace(branchLine))
            lines.Add(new ReceiptLine(ReceiptLineKind.Text, branchLine!));

        // The store's address sits under the name, or at the bottom when the owner chose so.
        var contact = new List<ReceiptLine>();
        if (template.ShowAddress && !string.IsNullOrWhiteSpace(template.StoreAddress))
            contact.Add(new ReceiptLine(ReceiptLineKind.Text, template.StoreAddress));
        if (!template.ContactAtBottom) lines.AddRange(contact);

        lines.Add(new ReceiptLine(ReceiptLineKind.Separator, string.Empty));
        lines.Add(new ReceiptLine(ReceiptLineKind.Heading,
            string.IsNullOrWhiteSpace(template.InvoiceTitle) ? L("فاتورة بيع", "Sales invoice") : template.InvoiceTitle));

        if (template.ShowInvoiceNumber)
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("رقم", "No."), data.InvoiceNumber));
        if (template.ShowDateTime)
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("التاريخ", "Date"),
                data.LocalTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
        if (template.ShowCashierName && !string.IsNullOrWhiteSpace(data.CashierName))
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("الكاشير", "Cashier"), data.CashierName!));

        lines.Add(new ReceiptLine(ReceiptLineKind.Separator, string.Empty));

        foreach (var item in data.Items)
        {
            lines.Add(new ReceiptLine(ReceiptLineKind.ItemName, item.Name));
            lines.Add(new ReceiptLine(ReceiptLineKind.ItemDetail, $"{Qty(item.Quantity)} × {Money(item.UnitPrice)}", Money(item.LineTotal)));
        }

        lines.Add(new ReceiptLine(ReceiptLineKind.Separator, string.Empty));

        if (template.ShowItemCount)
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("عدد الأصناف", "Items"), data.Items.Count.ToString(culture)));

        bool hasDiscount = data.Discount > 0m;
        bool hasTax = !string.IsNullOrWhiteSpace(data.TaxName) && data.TaxAmount > 0m;

        // The subtotal is only worth a line of its own when something is taken off or added to it.
        if (hasDiscount || (hasTax && !data.TaxIncluded))
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("الإجمالي", "Subtotal"), Money(data.Subtotal)));
        if (hasDiscount)
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("الخصم", "Discount"), "-" + Money(data.Discount)));
        if (hasTax)
        {
            // Tax that is already inside the prices is shown for information; tax added on top is part of the sum.
            string taxLabel = data.TaxIncluded ? L("شامل ", "Includes ") + data.TaxName : data.TaxName!;
            lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, taxLabel, Money(data.TaxAmount)));
        }

        lines.Add(new ReceiptLine(ReceiptLineKind.Total, L("المطلوب", "Total due"), $"{Money(data.Total)} {data.Currency}".TrimEnd()));

        if (template.ShowPaymentDetails && data.Payments.Count > 0)
        {
            lines.Add(new ReceiptLine(ReceiptLineKind.Separator, string.Empty));
            foreach (var payment in data.Payments)
            {
                // The sale records only what was due; the cash the customer handed over (and the change) exist only at the till.
                if (payment.IsCash && data.CashTendered is { } tendered && tendered > payment.Amount)
                {
                    lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, payment.MethodLabel, Money(tendered)));
                    lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, L("الباقي للعميل", "Change"), Money(tendered - payment.Amount)));
                }
                else
                {
                    lines.Add(new ReceiptLine(ReceiptLineKind.KeyValue, payment.MethodLabel, Money(payment.Amount)));
                }
            }
        }

        if (template.ContactAtBottom && contact.Count > 0)
        {
            lines.Add(new ReceiptLine(ReceiptLineKind.Separator, string.Empty));
            lines.AddRange(contact);
        }

        // The description sits under the amount due (and the payment lines): every line the owner wrote prints as a line.
        var description = (template.Description ?? string.Empty).Replace("\r", string.Empty).Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (description.Count > 0)
        {
            lines.Add(new ReceiptLine(ReceiptLineKind.Separator, string.Empty));
            foreach (var line in description) lines.Add(new ReceiptLine(ReceiptLineKind.Text, line));
        }

        if (!string.IsNullOrWhiteSpace(template.FooterLine))
            lines.Add(new ReceiptLine(ReceiptLineKind.Footer, template.FooterLine));

        return new ReceiptDocument(template.PaperWidthMm, lines, logo);
    }
}
