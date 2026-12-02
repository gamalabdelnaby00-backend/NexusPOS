namespace UniversalPOS.Application.Settings;

public sealed record ReceiptItemData(string Name, decimal Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record ReceiptPaymentData(string MethodLabel, decimal Amount, bool IsCash);

/// <summary>The facts of one sale that an invoice is printed from.</summary>
public sealed record ReceiptData(
    /// <summary>The branch the sale was made in; null when the store has one branch (nothing is printed then).</summary>
    string? BranchName,
    string InvoiceNumber,
    DateTime LocalTime,
    string? CashierName,
    IReadOnlyList<ReceiptItemData> Items,
    decimal Subtotal,
    decimal Discount,
    /// <summary>Null (or zero tax) when tax is switched off: nothing about tax is printed then.</summary>
    string? TaxName,
    decimal TaxAmount,
    decimal Total,
    IReadOnlyList<ReceiptPaymentData> Payments,
    /// <summary>What the customer handed over in cash, when known (only at the moment of the sale). Null on reprints.</summary>
    decimal? CashTendered,
    string Currency,
    /// <summary>True when the tax is already inside the prices (shown for information, not added to the total).</summary>
    bool TaxIncluded = false);

public enum ReceiptLineKind { Logo, Title, Heading, Text, Separator, ItemName, ItemDetail, KeyValue, Total, Footer }

/// <summary>One printed line. <see cref="Value"/> is the right-hand side of a key/value, item detail or total line.</summary>
public sealed record ReceiptLine(ReceiptLineKind Kind, string Text, string? Value = null);

/// <summary>The composed invoice. <see cref="LogoImage"/> is drawn where the single <see cref="ReceiptLineKind.Logo"/> line is.</summary>
public sealed record ReceiptDocument(int PaperWidthMm, IReadOnlyList<ReceiptLine> Lines, byte[]? LogoImage = null);
