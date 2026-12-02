using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Settings;
using UniversalPOS.Domain.Entities.Settings;
using Xunit;

namespace UniversalPOS.Tests;

public sealed class ReceiptTemplateTests
{
    private static ReceiptTemplateValues Values(string store = "Store", bool autoPrint = false, string? printer = null,
        bool showLogo = false, byte[]? logo = null, int paper = 80, string address = "Shubra", bool contactAtBottom = false,
        string description = "", string branchLine = "") =>
        new(store, "", "Thank you", address, contactAtBottom, description, branchLine, paper, showLogo, logo,
            true, true, true, true, true, true, true, autoPrint, printer);

    private sealed class FakeTemplateRepository : UniversalPOS.Application.Abstractions.Repositories.IReceiptTemplateRepository
    {
        public ReceiptTemplate Template { get; } = ReceiptTemplate.CreateDefault();
        public Task<ReceiptTemplate> GetAsync() => Task.FromResult(Template);
        public Task SaveChangesAsync() => Task.CompletedTask;
    }

    private static (ReceiptTemplateService service, FakeTemplateRepository repo, FakeAuditLogRepository audit) Build(params string[] permissions)
    {
        var session = new CurrentUserSession();
        session.SignIn(7, "user", "User", new[] { "Cashier" }, permissions);
        var repo = new FakeTemplateRepository();
        var audit = new FakeAuditLogRepository();
        return (new ReceiptTemplateService(repo, audit, new FakeUnitOfWork(), session, new PermissionChecker(session)), repo, audit);
    }

    // ------------------------------------------------------------ template rules

    [Fact]
    public void Configure_StoreNameIsRequired() =>
        Assert.Throws<ArgumentException>(() => ReceiptTemplate.CreateDefault().Configure(Values(store: "  "), 1));

    [Fact]
    public void Configure_PaperWidthMustBeSupported() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReceiptTemplate.CreateDefault().Configure(Values(paper: 70), 1));

    [Fact]
    public void Configure_AutoPrintNeedsAFixedPrinter() =>
        Assert.Throws<InvalidOperationException>(() => ReceiptTemplate.CreateDefault().Configure(Values(autoPrint: true), 1));

    [Fact]
    public void Configure_AutoPrintWithPrinter_IsAccepted()
    {
        var t = ReceiptTemplate.CreateDefault();
        t.Configure(Values(autoPrint: true, printer: "EPSON TM-T20"), 1);
        Assert.True(t.AutoPrintAfterSale);
        Assert.Equal("EPSON TM-T20", t.PrinterName);
    }

    [Fact]
    public void Configure_LogoPictureHasASizeLimit() =>
        Assert.Throws<ArgumentException>(() => ReceiptTemplate.CreateDefault()
            .Configure(Values(showLogo: true, logo: new byte[ReceiptTemplate.MaxLogoBytes + 1]), 1));

    [Fact]
    public void Configure_LogoOnNeedsAnImage() =>
        Assert.Throws<InvalidOperationException>(() => ReceiptTemplate.CreateDefault().Configure(Values(showLogo: true), 1));

    [Fact]
    public void Configure_DescriptionAndBranchLineHaveLimits()
    {
        Assert.Throws<ArgumentException>(() => ReceiptTemplate.CreateDefault().Configure(Values(description: new string('x', 501)), 1));
        Assert.Throws<ArgumentException>(() => ReceiptTemplate.CreateDefault().Configure(Values(branchLine: new string('x', 101)), 1));
    }

    [Fact]
    public void Configure_DescriptionKeepsItsLines()
    {
        var t = ReceiptTemplate.CreateDefault();
        t.Configure(Values(description: "Tel 0100\r\nOpen daily"), 1);
        Assert.Equal("Tel 0100\nOpen daily", t.Description);
    }

    // ------------------------------------------------------------ service

    [Fact]
    public Task Save_WithoutPermission_IsDenied() =>
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => Build("Settings.View").service.SaveAsync(Values()));

    [Fact]
    public async Task Save_WithPermission_StoresValuesAndAudits()
    {
        var (service, repo, audit) = Build(PermissionCodes.Settings.ManageReceipt);
        await service.SaveAsync(Values(store: "Al Sheikh"));

        Assert.Equal("Al Sheikh", repo.Template.StoreName);
        Assert.Equal(7, repo.Template.UpdatedByUserId);
        Assert.Single(audit.Entries, e => e.Action == "Settings.Receipt");
    }

    [Fact]
    public async Task Read_IsAllowedForAnySignedInUser()
    {
        var (service, _, _) = Build();
        Assert.NotNull(await service.GetAsync());
    }

    // ------------------------------------------------------------ composer

    private static ReceiptTemplate Designed(string description = "", string branchLine = "", bool contactAtBottom = false)
    {
        var t = ReceiptTemplate.CreateDefault();
        t.Configure(Values(store: "Al Sheikh", description: description, branchLine: branchLine, contactAtBottom: contactAtBottom), 1);
        return t;
    }

    private static ReceiptData Sale(decimal discount = 0m, string? taxName = null, decimal tax = 0m, decimal? tendered = null,
        string? branch = "Main")
    {
        decimal subtotal = 189.00m;
        decimal total = subtotal - discount + tax;
        return new ReceiptData(branch, "123", new DateTime(2026, 10, 30, 17, 47, 0), "Ahmed",
            new[]
            {
                new ReceiptItemData("Item 1", 2m, 28.50m, 57.00m),
                new ReceiptItemData("Item 2", 0.75m, 120.00m, 90.00m),
                new ReceiptItemData("Item 3", 5m, 2.00m, 10.00m),
                new ReceiptItemData("Item 4", 2m, 16.00m, 32.00m),
            },
            subtotal, discount, taxName, tax, total, new[] { new ReceiptPaymentData("Cash", total, true) }, tendered, "EGP");
    }

    private static int IndexOf(ReceiptDocument doc, Func<ReceiptLine, bool> match) => doc.Lines.ToList().FindIndex(l => match(l));

    [Fact]
    public void Compose_NoDiscountNoTax_HasOnlyTheTotal()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(), arabic: false);
        Assert.DoesNotContain(doc.Lines, l => l.Text is "Discount" or "Subtotal");
        Assert.Contains(doc.Lines, l => l.Kind == ReceiptLineKind.Total && l.Value!.StartsWith("189.00"));
    }

    [Fact]
    public void Compose_DiscountShowsSubtotalDiscountAndTotal()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(discount: 9.45m), arabic: false);
        Assert.Contains(doc.Lines, l => l.Text == "Subtotal" && l.Value == "189.00");
        Assert.Contains(doc.Lines, l => l.Text == "Discount" && l.Value == "-9.45");
        Assert.Contains(doc.Lines, l => l.Kind == ReceiptLineKind.Total && l.Value!.StartsWith("179.55"));
    }

    [Fact]
    public void Compose_TaxOff_PrintsNothingAboutTax()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(taxName: null, tax: 0m), arabic: false);
        Assert.DoesNotContain(doc.Lines, l => l.Text.Contains("Tax", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Compose_IncludedTax_IsShownForInformationAndNotAddedToTheSum()
    {
        var data = Sale(taxName: "VAT 14%", tax: 23.00m) with { Total = 189.00m, Payments = new[] { new ReceiptPaymentData("Cash", 189.00m, true) }, TaxIncluded = true };
        var doc = ReceiptComposer.Compose(Designed(), data, arabic: false);

        Assert.Contains(doc.Lines, l => l.Text == "Includes VAT 14%" && l.Value == "23.00");
        Assert.DoesNotContain(doc.Lines, l => l.Text == "Subtotal");
        Assert.Contains(doc.Lines, l => l.Kind == ReceiptLineKind.Total && l.Value!.StartsWith("189.00"));
    }

    [Fact]
    public void Compose_TaxAddedOnTop_ShowsSubtotalTaxAndTotal()
    {
        var data = Sale(taxName: "VAT 14%", tax: 26.46m) with { Total = 215.46m, Payments = new[] { new ReceiptPaymentData("Cash", 215.46m, true) } };
        var doc = ReceiptComposer.Compose(Designed(), data, arabic: false);

        Assert.Contains(doc.Lines, l => l.Text == "Subtotal" && l.Value == "189.00");
        Assert.Contains(doc.Lines, l => l.Text == "VAT 14%" && l.Value == "26.46");
        Assert.Contains(doc.Lines, l => l.Kind == ReceiptLineKind.Total && l.Value!.StartsWith("215.46"));
    }

    [Fact]
    public void Compose_CashTendered_ShowsChangeFromTheAmountDue()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(discount: 9.45m, tendered: 200m), arabic: false);
        Assert.Contains(doc.Lines, l => l.Text == "Cash" && l.Value == "200.00");
        Assert.Contains(doc.Lines, l => l.Text == "Change" && l.Value == "20.45");
    }

    [Fact]
    public void Compose_PaidExactly_HasNoChangeLine()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(discount: 9.45m, tendered: 179.55m), arabic: false);
        Assert.DoesNotContain(doc.Lines, l => l.Text == "Change");
    }

    [Fact]
    public void Compose_Reprint_WithoutTendered_HasNoChangeLine()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(discount: 9.45m), arabic: false);
        Assert.DoesNotContain(doc.Lines, l => l.Text == "Change");
    }

    [Fact]
    public void Compose_UsesEnglishDigitsAndADateThatCannotBeReordered()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(), arabic: true);
        var text = string.Join(" ", doc.Lines.Select(l => l.Text + " " + l.Value));

        Assert.DoesNotContain(text, c => c is >= '\u0660' and <= '\u0669');
        // Day first, 24-hour clock, no Arabic letters in the value: it reads the same in a right-to-left line.
        Assert.Contains(doc.Lines, l => l.Value == "30/10/2026 17:47");
    }

    [Fact]
    public void Compose_HiddenFields_AreNotPrinted()
    {
        var t = ReceiptTemplate.CreateDefault();
        t.Configure(new ReceiptTemplateValues("Store", "", "", "Shubra", false, "", "", 80, false, null,
            false, false, false, false, false, false, false, false, null), 1);
        var doc = ReceiptComposer.Compose(t, Sale(), arabic: false);

        Assert.DoesNotContain(doc.Lines, l => l.Text is "Main" or "Shubra" or "No." or "Date" or "Cashier" or "Items");
    }

    // ------------------------------------------------------------ layout

    [Fact]
    public void Compose_ItemCount_IsAboveTheTotalsAndBelowTheItems()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(discount: 9.45m), arabic: false);

        int lastItem = doc.Lines.ToList().FindLastIndex(l => l.Kind == ReceiptLineKind.ItemDetail);
        int count = IndexOf(doc, l => l.Text == "Items");
        int subtotal = IndexOf(doc, l => l.Text == "Subtotal");
        int total = IndexOf(doc, l => l.Kind == ReceiptLineKind.Total);

        Assert.Equal("4", doc.Lines[count].Value);
        Assert.True(lastItem < count && count < subtotal && subtotal < total);
    }

    [Fact]
    public void Compose_Description_IsUnderTheTotalAndBeforeTheFooter_OneLinePerLine()
    {
        var doc = ReceiptComposer.Compose(Designed(description: "Tel 0100 000 0000\n\n  Open daily  "), Sale(), arabic: false);

        int total = IndexOf(doc, l => l.Kind == ReceiptLineKind.Total);
        int tel = IndexOf(doc, l => l.Text == "Tel 0100 000 0000");
        int open = IndexOf(doc, l => l.Text == "Open daily");
        int footer = IndexOf(doc, l => l.Kind == ReceiptLineKind.Footer);

        Assert.True(total < tel && tel < open && open < footer);
    }

    [Fact]
    public void Compose_NoDescription_AddsNothing()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(), arabic: false);
        // Without a description the only thing after the total block is the footer.
        Assert.Equal(ReceiptLineKind.Footer, doc.Lines[^1].Kind);
        Assert.DoesNotContain(doc.Lines, l => l.Kind == ReceiptLineKind.Text && l.Text == "");
    }

    [Fact]
    public void Compose_Address_IsUnderTheNameByDefault()
    {
        var doc = ReceiptComposer.Compose(Designed(), Sale(), arabic: false);
        int name = IndexOf(doc, l => l.Kind == ReceiptLineKind.Title);
        int address = IndexOf(doc, l => l.Text == "Shubra");
        int total = IndexOf(doc, l => l.Kind == ReceiptLineKind.Total);

        Assert.True(name < address && address < total);
    }

    [Fact]
    public void Compose_AddressAtBottom_MovesBelowTheTotal()
    {
        var doc = ReceiptComposer.Compose(Designed(contactAtBottom: true), Sale(), arabic: false);
        int total = IndexOf(doc, l => l.Kind == ReceiptLineKind.Total);
        int address = IndexOf(doc, l => l.Text == "Shubra");
        int footer = IndexOf(doc, l => l.Kind == ReceiptLineKind.Footer);

        Assert.True(total < address && address < footer);
    }

    // ------------------------------------------------------------ branch line and logo

    [Fact]
    public void Compose_BranchLine_TheOwnersTextWinsOverTheBranchName()
    {
        var doc = ReceiptComposer.Compose(Designed(branchLine: "Open 24 hours"), Sale(branch: "Maadi"), arabic: false);
        Assert.Contains(doc.Lines, l => l.Text == "Open 24 hours");
        Assert.DoesNotContain(doc.Lines, l => l.Text == "Maadi");
    }

    [Fact]
    public void Compose_BranchLine_EmptyFallsBackToTheSalesBranch_WhenThereIsOne()
    {
        var template = Designed();
        Assert.Contains(ReceiptComposer.Compose(template, Sale(branch: "Maadi"), arabic: false).Lines, l => l.Text == "Maadi");
        Assert.DoesNotContain(ReceiptComposer.Compose(template, Sale(branch: null), arabic: false).Lines, l => l.Text == "Main");
    }

    [Fact]
    public void Compose_Logo_IsCarriedOnlyWhenSwitchedOn()
    {
        var picture = new byte[] { 1, 2, 3 };
        var on = ReceiptTemplate.CreateDefault();
        on.Configure(Values(showLogo: true, logo: picture), 1);
        var off = ReceiptTemplate.CreateDefault();
        off.Configure(Values(showLogo: false, logo: picture), 1);

        var withLogo = ReceiptComposer.Compose(on, Sale(), arabic: false);
        Assert.Equal(picture, withLogo.LogoImage);
        Assert.Equal(ReceiptLineKind.Logo, withLogo.Lines[0].Kind);

        var without = ReceiptComposer.Compose(off, Sale(), arabic: false);
        Assert.Null(without.LogoImage);
        Assert.DoesNotContain(without.Lines, l => l.Kind == ReceiptLineKind.Logo);
    }
}
