using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using UniversalPOS.Application.Settings;
using UniversalPOS.Desktop.Api;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Entities.Settings;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// The invoice designer: the store details printed on every invoice, the logo, the paper and printer, and which lines appear.
/// The preview on the side is composed by the same code that prints the real invoice, so it always matches the printout.
/// </summary>
public sealed class InvoiceDesignerView : UserControl
{
    private readonly IReceiptTemplateGateway _gateway = ReceiptTemplateGateways.Current;
    private readonly string _cashierName;

    private readonly TextBox _store = Field(200);
    private readonly TextBox _address = Field(300);
    private readonly TextBox _branchLine = Field(100);
    private readonly TextBox _description = new()
    {
        MaxLength = 500, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, FontSize = 13,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10, 8, 10, 8),
        BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
    };
    private readonly TextBox _title = Field(100);
    private readonly TextBox _footer = Field(300);
    private readonly ComboBox _contactPlace = UiKit.Combo(new[] { UiKit.T("تحت اسم المحل", "Under the store name"), UiKit.T("أسفل الفاتورة", "At the bottom") }, 200);
    private readonly ComboBox _paper = UiKit.Combo(new[] { "58 " + UiKit.T("مم", "mm"), "80 " + UiKit.T("مم", "mm") }, 150);
    private readonly ComboBox _printer = UiKit.Combo(Array.Empty<string>(), 260);
    private readonly CheckBox _autoPrint = new();
    private readonly TextBlock _logoState = new() { Foreground = UiKit.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly Button _pickLogo;
    private readonly Button _removeLogo;
    private readonly Button _save;
    private readonly Border _preview = new() { HorizontalAlignment = HorizontalAlignment.Center };

    private readonly CheckBox _showLogo = Toggle("اللوجو", "Logo");
    private readonly CheckBox _showBranchName = Toggle("سطر الفرع", "Branch line");
    private readonly CheckBox _showAddress = Toggle("العنوان", "Address");
    private readonly CheckBox _showInvoiceNumber = Toggle("رقم الفاتورة", "Invoice number");
    private readonly CheckBox _showDateTime = Toggle("التاريخ والوقت", "Date and time");
    private readonly CheckBox _showCashier = Toggle("اسم الكاشير", "Cashier name");
    private readonly CheckBox _showItemCount = Toggle("عدد الأصناف", "Item count");
    private readonly CheckBox _showPayment = Toggle("تفاصيل الدفع", "Payment details");

    private byte[]? _logo;
    private bool _loadedOnce;
    private bool _loading = true;

    public InvoiceDesignerView(string? cashierName)
    {
        _cashierName = string.IsNullOrWhiteSpace(cashierName) ? UiKit.T("اسم الكاشير", "Cashier name") : cashierName!;

        _autoPrint.Content = UiKit.T("طباعة تلقائية بعد البيع", "Print automatically after each sale");
        _autoPrint.Margin = new Thickness(0, 12, 0, 0);

        _pickLogo = UiKit.ActionButton("Image", UiKit.T("اختيار صورة", "Choose picture"), UiKit.Soft, UiKit.Ink, UiKit.CardBorder);
        _removeLogo = UiKit.ActionButton("Delete", UiKit.T("إزالة", "Remove"), UiKit.Soft, UiKit.Ink, UiKit.CardBorder);
        _pickLogo.Click += (_, _) => PickLogo();
        _removeLogo.Click += (_, _) => { _logo = null; _showLogo.IsChecked = false; UpdateLogoState(); Refresh(); };

        _save = UiKit.PrimaryButton("Check", UiKit.T("حفظ الإعدادات", "Save settings"));
        _save.HorizontalAlignment = HorizontalAlignment.Left;
        _save.Margin = new Thickness(0, 18, 0, 0);
        _save.Click += async (_, _) => await SaveAsync();

        // Anything the owner changes redraws the preview.
        foreach (var box in new[] { _store, _address, _branchLine, _description, _title, _footer }) box.TextChanged += (_, _) => Refresh();
        _paper.SelectionChanged += (_, _) => Refresh();
        _contactPlace.SelectionChanged += (_, _) => Refresh();
        _printer.SelectionChanged += (_, _) => { UpdateAutoPrintAvailability(); Refresh(); };
        foreach (var t in Toggles())
        {
            t.Checked += (_, _) => Refresh();
            t.Unchecked += (_, _) => Refresh();
        }
        _autoPrint.Checked += (_, _) => Refresh();
        _autoPrint.Unchecked += (_, _) => Refresh();

        Content = BuildLayout();
        IsEnabled = false;   // until the saved template is loaded
        Loaded += async (_, _) => await LoadAsync();
    }

    // ------------------------------------------------------------------ layout

    private UIElement BuildLayout()
    {
        var form = new StackPanel();
        form.Children.Add(Labeled(UiKit.T("اسم المحل *", "Store name *"), _store));

        var logoRow = new StackPanel { Orientation = Orientation.Horizontal };
        logoRow.Children.Add(_pickLogo);
        logoRow.Children.Add(_removeLogo);
        logoRow.Children.Add(_logoState);
        form.Children.Add(Labeled(UiKit.T("لوجو المحل", "Store logo"), logoRow));

        form.Children.Add(Hinted(UiKit.T("سطر الفرع", "Branch line"), _branchLine,
            UiKit.T("اكتب اللي عايزه يظهر تحت اسم المحل (مثلًا اسم الفرع). لو سيبته فاضي واتباعت من فرع من أكتر من فرع، اسم الفرع بيظهر تلقائي.",
                "Write what should appear under the store name (for example the branch name). Left empty, the branch the sale was made in is printed automatically when there are several branches.")));
        form.Children.Add(Labeled(UiKit.T("العنوان", "Address"), _address));
        form.Children.Add(Labeled(UiKit.T("مكان العنوان في الفاتورة", "Where the address is printed"), _contactPlace));
        form.Children.Add(Labeled(UiKit.T("عنوان الفاتورة", "Invoice title"), _title));
        form.Children.Add(Hinted(UiKit.T("الوصف", "Description"), _description,
            UiKit.T("بيظهر تحت المطلوب. اكتب فيه رقم التليفون وأي ملاحظات، وكل سطر بتكتبه بيتطبع في سطر.",
                "Printed under the amount due. Write the phone number and any notes; every line you write prints as a line.")));
        form.Children.Add(Labeled(UiKit.T("آخر سطر في الفاتورة", "Last line on the invoice"), _footer));

        var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var paper = Labeled(UiKit.T("مقاس ورق الفاتورة", "Paper width"), _paper);
        paper.Margin = new Thickness(0, 0, 16, 0);
        Grid.SetColumn(paper, 0);
        var printer = Labeled(UiKit.T("طابعة الفاتورة", "Invoice printer"), _printer);
        Grid.SetColumn(printer, 1);
        row.Children.Add(paper);
        row.Children.Add(printer);
        form.Children.Add(row);
        form.Children.Add(_autoPrint);

        form.Children.Add(new TextBlock
        {
            Text = UiKit.T("ما يظهر في الفاتورة", "What the invoice shows"), FontWeight = FontWeights.SemiBold,
            Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 20, 0, 8)
        });
        var wrap = new WrapPanel();
        foreach (var t in Toggles()) wrap.Children.Add(t);
        form.Children.Add(wrap);

        form.Children.Add(new TextBlock
        {
            Text = UiKit.T("بيانات المحل بتتكتب مرة واحدة وتظهر على كل الفروع. اسم الفرع بيظهر تلقائيًا حسب الفرع اللي اتعملت فيه البيعة.",
                "The store details are entered once for all branches. The branch name is printed automatically from the branch the sale was made in."),
            Foreground = UiKit.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0)
        });
        form.Children.Add(_save);

        var previewStack = new StackPanel();
        previewStack.Children.Add(new TextBlock
        {
            Text = UiKit.T("معاينة الفاتورة", "Invoice preview"), FontSize = 16, FontWeight = FontWeights.Bold,
            Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 4)
        });
        previewStack.Children.Add(new TextBlock
        {
            Text = UiKit.T("الأصناف والأسعار في المعاينة للتوضيح فقط.", "The items and prices in the preview are only an illustration."),
            Foreground = UiKit.Muted, FontSize = 11, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap
        });
        previewStack.Children.Add(_preview);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        var formCard = UiKit.Card(form, 20);
        formCard.Margin = new Thickness(0, 0, 16, 0);
        var previewCard = UiKit.Card(previewStack, 20);
        Grid.SetColumn(formCard, 0);
        Grid.SetColumn(previewCard, 1);
        root.Children.Add(formCard);
        root.Children.Add(previewCard);

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root, Padding = new Thickness(0, 12, 4, 12) };
    }

    private static TextBox Field(int maxLength) => new()
    {
        MaxLength = maxLength, Height = 38, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new Thickness(10, 0, 10, 0), BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
    };

    private static CheckBox Toggle(string arabic, string english) => new()
    {
        Content = UiKit.T(arabic, english), Margin = new Thickness(0, 0, 22, 8), FontSize = 13
    };

    private static StackPanel Hinted(string label, UIElement control, string hint)
    {
        var stack = Labeled(label, control);
        stack.Children.Add(new TextBlock { Text = hint, FontSize = 11, Foreground = UiKit.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        return stack;
    }

    private static StackPanel Labeled(string label, UIElement control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 5) });
        stack.Children.Add(control);
        return stack;
    }

    private IEnumerable<CheckBox> Toggles() => new[]
    {
        _showLogo, _showBranchName, _showAddress, _showInvoiceNumber,
        _showDateTime, _showCashier, _showItemCount, _showPayment
    };

    // ------------------------------------------------------------------ logo

    private void PickLogo()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = UiKit.T("اختيار لوجو المحل", "Choose the store logo"),
            Filter = UiKit.T("صور", "Pictures") + "|*.png;*.jpg;*.jpeg;*.bmp"
        };
        if (dialog.ShowDialog() != true) return;

        string caption = UiKit.T("لوجو المحل", "Store logo");
        try
        {
            // Stored as a small PNG (at most 400 pixels wide): it is printed on a narrow roll, and it keeps the database light.
            var bitmap = LoadBitmap(dialog.FileName, 0);
            if (bitmap.PixelWidth > 400) bitmap = LoadBitmap(dialog.FileName, 400);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var bytes = stream.ToArray();

            if (bytes.Length > ReceiptTemplate.MaxLogoBytes)
            {
                AppDialogs.Warning(Window.GetWindow(this),
                    UiKit.T("الصورة كبيرة. اختار لوجو أبسط أو أصغر.", "The picture is too large. Choose a simpler or smaller logo."), caption);
                return;
            }

            _logo = bytes;
            _showLogo.IsChecked = true;
            UpdateLogoState();
            Refresh();
        }
        catch (Exception)
        {
            AppDialogs.Warning(Window.GetWindow(this), UiKit.T("تعذر فتح الصورة. اختار ملف صورة سليم.", "The picture could not be opened. Choose a valid image file."), caption);
        }
    }

    private static BitmapImage LoadBitmap(string path, int decodeWidth)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path);
        if (decodeWidth > 0) bitmap.DecodePixelWidth = decodeWidth;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>The logo can only be switched on when there is a picture.</summary>
    private void UpdateLogoState()
    {
        bool has = _logo is { Length: > 0 };
        _removeLogo.IsEnabled = has;
        _showLogo.IsEnabled = has;
        if (!has) _showLogo.IsChecked = false;
        _logoState.Text = has ? UiKit.T("تم اختيار صورة", "Picture chosen") : UiKit.T("مفيش صورة", "No picture");
    }

    // ------------------------------------------------------------------ load and save

    private async System.Threading.Tasks.Task LoadAsync()
    {
        if (_loadedOnce) return;   // Loaded fires again when the tab is shown a second time
        try
        {
            var values = await _gateway.GetAsync();
            Apply(values);
            _loadedOnce = true;
            IsEnabled = true;
        }
        catch (Exception ex)
        {
            AppDialogs.Error(Window.GetWindow(this), Message(ex), UiKit.T("إعدادات الفاتورة", "Invoice settings"));
        }
    }

    private void Apply(ReceiptTemplateValues v)
    {
        _loading = true;
        _store.Text = v.StoreName;
        _address.Text = v.StoreAddress;
        _branchLine.Text = v.BranchLine;
        _description.Text = v.Description;
        _title.Text = v.InvoiceTitle;
        _footer.Text = v.FooterLine;
        _contactPlace.SelectedIndex = v.ContactAtBottom ? 1 : 0;
        _paper.SelectedIndex = v.PaperWidthMm == 58 ? 0 : 1;
        _logo = v.LogoImage;

        _printer.Items.Clear();
        _printer.Items.Add(UiKit.T("اسأل كل مرة", "Ask every time"));
        var names = PrinterNames();
        // A printer that is saved but not installed on this machine stays visible, so saving does not silently drop it.
        if (!string.IsNullOrWhiteSpace(v.PrinterName) && !names.Contains(v.PrinterName!, StringComparer.OrdinalIgnoreCase))
            names.Add(v.PrinterName!);
        foreach (var name in names) _printer.Items.Add(name);
        _printer.SelectedIndex = string.IsNullOrWhiteSpace(v.PrinterName)
            ? 0
            : _printer.Items.IndexOf(names.First(n => string.Equals(n, v.PrinterName, StringComparison.OrdinalIgnoreCase)));

        _showLogo.IsChecked = v.ShowLogo;
        _showBranchName.IsChecked = v.ShowBranchName;
        _showAddress.IsChecked = v.ShowAddress;
        _showInvoiceNumber.IsChecked = v.ShowInvoiceNumber;
        _showDateTime.IsChecked = v.ShowDateTime;
        _showCashier.IsChecked = v.ShowCashierName;
        _showItemCount.IsChecked = v.ShowItemCount;
        _showPayment.IsChecked = v.ShowPaymentDetails;

        UpdateLogoState();
        UpdateAutoPrintAvailability();
        _autoPrint.IsChecked = v.AutoPrintAfterSale && _printer.SelectedIndex > 0;
        _loading = false;
        Refresh();
    }

    private async System.Threading.Tasks.Task SaveAsync()
    {
        var owner = Window.GetWindow(this);
        string caption = UiKit.T("إعدادات الفاتورة", "Invoice settings");

        if (string.IsNullOrWhiteSpace(_store.Text))
        {
            AppDialogs.Warning(owner, UiKit.T("اكتب اسم المحل.", "Enter the store name."), caption);
            _store.Focus();
            return;
        }

        _save.IsEnabled = false;   // one click is one save
        try
        {
            await _gateway.SaveAsync(CollectValues());
            AppDialogs.Info(owner, UiKit.T("تم حفظ إعدادات الفاتورة.", "The invoice settings were saved."), caption);
        }
        catch (Exception ex)
        {
            AppDialogs.Error(owner, Message(ex), caption);
        }
        finally
        {
            _save.IsEnabled = true;
        }
    }

    private static string Message(Exception ex) =>
        ApiMode.IsEnabled ? ApiErrors.ToUserMessage(ex) : ErrorMessageMapper.ToUserMessage(ex);

    // ------------------------------------------------------------------ form <-> values

    private string? SelectedPrinter() => _printer.SelectedIndex > 0 ? _printer.SelectedItem as string : null;

    private ReceiptTemplateValues CollectValues() => new(
        _store.Text, _title.Text, _footer.Text, _address.Text,
        _contactPlace.SelectedIndex == 1,
        _description.Text, _branchLine.Text,
        _paper.SelectedIndex == 0 ? 58 : 80,
        _showLogo.IsChecked == true && _logo is { Length: > 0 }, _logo,
        _showBranchName.IsChecked == true, _showAddress.IsChecked == true,
        _showInvoiceNumber.IsChecked == true, _showDateTime.IsChecked == true, _showCashier.IsChecked == true,
        _showItemCount.IsChecked == true, _showPayment.IsChecked == true,
        _autoPrint.IsChecked == true && SelectedPrinter() is not null, SelectedPrinter());

    /// <summary>Automatic printing needs a fixed printer: with "ask every time" there is nobody to ask.</summary>
    private void UpdateAutoPrintAvailability()
    {
        bool hasPrinter = _printer.SelectedIndex > 0;
        _autoPrint.IsEnabled = hasPrinter;
        if (!hasPrinter) _autoPrint.IsChecked = false;
    }

    private static List<string> PrinterNames()
    {
        try
        {
            using var server = new System.Printing.LocalPrintServer();
            return server.GetPrintQueues().Select(q => q.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch
        {
            return new List<string>();   // no print spooler: the owner can still choose "ask every time"
        }
    }

    // ------------------------------------------------------------------ preview

    private void Refresh()
    {
        if (_loading) return;

        // The preview never fails while the owner is typing: an empty store name only shows a placeholder.
        var values = CollectValues() with
        {
            StoreName = string.IsNullOrWhiteSpace(_store.Text) ? UiKit.T("اسم المحل", "Store name") : _store.Text
        };
        _preview.Child = ReceiptView.Build(ReceiptComposer.Compose(values, SampleSale(), UiKit.IsArabic));
    }

    private ReceiptData SampleSale()
    {
        var items = new[]
        {
            new ReceiptItemData(UiKit.T("اسم الصنف 1", "Item name 1"), 2m, 28.50m, 57.00m),
            new ReceiptItemData(UiKit.T("اسم الصنف 2", "Item name 2"), 0.75m, 120.00m, 90.00m),
            new ReceiptItemData(UiKit.T("اسم الصنف 3", "Item name 3"), 5m, 2.00m, 10.00m),
            new ReceiptItemData(UiKit.T("اسم الصنف 4", "Item name 4"), 2m, 16.00m, 32.00m)
        };
        decimal subtotal = items.Sum(i => i.LineTotal);
        decimal discount = decimal.Round(subtotal * 0.05m, 2);
        decimal total = subtotal - discount;

        return new ReceiptData(
            UiKit.T("اسم الفرع", "Branch name"), "123", DateTime.Now, _cashierName, items, subtotal, discount, null, 0m, total,
            new[] { new ReceiptPaymentData(UiKit.T("نقدي", "Cash"), total, true) }, 200m, UiKit.T("ج.م", "EGP"));
    }
}
