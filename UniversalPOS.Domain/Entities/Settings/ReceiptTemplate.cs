namespace UniversalPOS.Domain.Entities.Settings;

/// <summary>Everything the invoice designer can change, as one value set (used to save the template).</summary>
public sealed record ReceiptTemplateValues(
    string StoreName,
    string InvoiceTitle,
    string FooterLine,
    string StoreAddress,
    bool ContactAtBottom,
    string Description,
    string BranchLine,
    int PaperWidthMm,
    bool ShowLogo,
    byte[]? LogoImage,
    bool ShowBranchName,
    bool ShowAddress,
    bool ShowInvoiceNumber,
    bool ShowDateTime,
    bool ShowCashierName,
    bool ShowItemCount,
    bool ShowPaymentDetails,
    bool AutoPrintAfterSale,
    string? PrinterName);

/// <summary>
/// How the sales invoice looks and what it shows (a single row). The store name, logo, address, branch line, description,
/// title and footer are entered once in the settings. The branch line is free text; when it is left empty the branch the sale
/// was made in is printed instead, and only if the store has more than one branch.
/// </summary>
public sealed class ReceiptTemplate
{
    public static readonly int[] AllowedPaperWidthsMm = { 58, 80 };
    public const int MaxLogoBytes = 200_000;

    private ReceiptTemplate() { } // EF Core

    public static ReceiptTemplate CreateDefault() => new();

    public int Id { get; private set; }

    public string StoreName { get; private set; } = string.Empty;
    public string InvoiceTitle { get; private set; } = string.Empty;
    public string FooterLine { get; private set; } = string.Empty;
    public string StoreAddress { get; private set; } = string.Empty;
    /// <summary>False: the address is printed under the store name; true: at the bottom, above the description.</summary>
    public bool ContactAtBottom { get; private set; }
    /// <summary>Free text printed under the amount due, one printed line per line written (phone, notes, anything).</summary>
    public string Description { get; private set; } = string.Empty;
    /// <summary>Free text printed under the store name where the branch name goes; empty means the sale's own branch name.</summary>
    public string BranchLine { get; private set; } = string.Empty;
    public int PaperWidthMm { get; private set; } = 80;

    public bool ShowLogo { get; private set; }
    /// <summary>The logo picture (a small PNG or JPEG); only printed when <see cref="ShowLogo"/> is on.</summary>
    public byte[]? LogoImage { get; private set; }

    public bool ShowBranchName { get; private set; } = true;
    public bool ShowAddress { get; private set; } = true;
    public bool ShowInvoiceNumber { get; private set; } = true;
    public bool ShowDateTime { get; private set; } = true;
    public bool ShowCashierName { get; private set; } = true;
    public bool ShowItemCount { get; private set; } = true;
    public bool ShowPaymentDetails { get; private set; } = true;

    /// <summary>Print right after the sale without asking. Needs a fixed printer, because there is nobody to ask.</summary>
    public bool AutoPrintAfterSale { get; private set; }
    /// <summary>The printer to use; empty means the cashier chooses every time.</summary>
    public string? PrinterName { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; } = DateTime.UtcNow;
    public int? UpdatedByUserId { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public void Configure(ReceiptTemplateValues v, int updatedByUserId)
    {
        ArgumentNullException.ThrowIfNull(v);
        if (updatedByUserId <= 0) throw new ArgumentOutOfRangeException(nameof(updatedByUserId));

        string storeName = (v.StoreName ?? string.Empty).Trim();
        string title = (v.InvoiceTitle ?? string.Empty).Trim();
        string footer = (v.FooterLine ?? string.Empty).Trim();
        string address = (v.StoreAddress ?? string.Empty).Trim();
        string branchLine = (v.BranchLine ?? string.Empty).Trim();
        string description = (v.Description ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        byte[]? logo = v.LogoImage is { Length: > 0 } ? v.LogoImage : null;
        string? printer = string.IsNullOrWhiteSpace(v.PrinterName) ? null : v.PrinterName.Trim();

        if (storeName.Length == 0) throw new ArgumentException("Store name is required.", nameof(v));
        if (storeName.Length > 200) throw new ArgumentException("Store name is too long.", nameof(v));
        if (title.Length > 100) throw new ArgumentException("Invoice title is too long.", nameof(v));
        if (footer.Length > 300) throw new ArgumentException("Footer line is too long.", nameof(v));
        if (address.Length > 300) throw new ArgumentException("Address is too long.", nameof(v));
        if (branchLine.Length > 100) throw new ArgumentException("Branch line is too long.", nameof(v));
        if (description.Length > 500) throw new ArgumentException("Description is too long.", nameof(v));
        if (logo is { Length: > MaxLogoBytes }) throw new ArgumentException("The logo picture is too large.", nameof(v));
        if (printer is { Length: > 200 }) throw new ArgumentException("Printer name is too long.", nameof(v));
        if (Array.IndexOf(AllowedPaperWidthsMm, v.PaperWidthMm) < 0)
            throw new ArgumentOutOfRangeException(nameof(v), "Paper width must be 58 or 80 mm.");
        if (v.ShowLogo && logo is null)
            throw new InvalidOperationException("Choose a logo image before turning the logo on.");
        if (v.AutoPrintAfterSale && printer is null)
            throw new InvalidOperationException("Automatic printing needs a fixed printer.");

        StoreName = storeName;
        InvoiceTitle = title;
        FooterLine = footer;
        StoreAddress = address;
        ContactAtBottom = v.ContactAtBottom;
        Description = description;
        BranchLine = branchLine;
        PaperWidthMm = v.PaperWidthMm;
        ShowLogo = v.ShowLogo;
        LogoImage = logo;
        ShowBranchName = v.ShowBranchName;
        ShowAddress = v.ShowAddress;
        ShowInvoiceNumber = v.ShowInvoiceNumber;
        ShowDateTime = v.ShowDateTime;
        ShowCashierName = v.ShowCashierName;
        ShowItemCount = v.ShowItemCount;
        ShowPaymentDetails = v.ShowPaymentDetails;
        AutoPrintAfterSale = v.AutoPrintAfterSale;
        PrinterName = printer;
        UpdatedByUserId = updatedByUserId;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public ReceiptTemplateValues ToValues() => new(StoreName, InvoiceTitle, FooterLine, StoreAddress, ContactAtBottom,
        Description, BranchLine, PaperWidthMm, ShowLogo, LogoImage, ShowBranchName, ShowAddress, ShowInvoiceNumber,
        ShowDateTime, ShowCashierName, ShowItemCount, ShowPaymentDetails, AutoPrintAfterSale, PrinterName);
}
