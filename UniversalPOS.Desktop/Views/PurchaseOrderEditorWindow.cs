using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// New purchase order. The supplier is picked from a searchable list, products are added by code / barcode, and every price
/// comes from the product (it cannot be typed here). Saving creates an order that WAITS FOR APPROVAL: nothing is received
/// and the stock does not change.
/// </summary>
public sealed class PurchaseOrderEditorWindow : Window
{
    private sealed class LineVm
    {
        public int ProductId { get; init; }
        public string Code { get; init; } = "";
        public string Name { get; init; } = "";
        public string Category { get; init; } = "";
        public string Manufacturer { get; init; } = "";
        public IReadOnlyList<PurchaseUnitOption> Units { get; init; } = Array.Empty<PurchaseUnitOption>();
        public string UnitCode { get; set; } = "";
        public decimal Quantity { get; set; }
        public PurchaseUnitOption Unit => Units.First(u => u.Code == UnitCode);
        public string UnitName => AppLanguage.IsArabic ? Unit.NameAr : Unit.NameEn;
        public decimal UnitCost => Unit.UnitCost;
        public decimal LineTotal => decimal.Round(UnitCost * Quantity, 2, MidpointRounding.AwayFromZero);
    }

    private readonly Api.IPurchaseGateway _service;
    private readonly List<LineVm> _lines = new();
    private readonly DispatcherTimer _supplierTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private readonly ComboBox _supplierBox = new();
    private readonly TextBlock _supplierError = ErrorText();
    private readonly TextBlock _creatorText = new(), _branchText = new(), _dateText = new();
    private readonly TextBox _codeBox = new();
    private readonly TextBlock _codeHint = new();
    private readonly Border _foundPanel = new();
    private readonly TextBlock _foundName = new(), _foundMeta = new(), _foundPrice = new();
    private readonly ComboBox _unitBox = new();
    private readonly TextBox _quantityBox = new();
    private readonly TextBlock _lookupError = ErrorText();
    private readonly TextBox _notesBox = new();
    private readonly TextBlock _totalText = new();
    private readonly TextBlock _banner = ErrorText();
    private readonly Button _saveButton;
    private PagedTable<LineVm>? _table;

    private SupplierOption? _supplier;
    private PurchaseProductInfo? _found;
    private string _lastSupplierQuery = "";
    private bool _busy;

    public PurchaseOrderEditorWindow()
    {
        _service = Api.PurchaseGateways.Current;
        Title = AppLanguage.R("PurchaseOrderEditor_NewPurchaseOrderNexusPOS");
        Width = 1180; Height = 820; MinWidth = 960; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _saveButton = UiKit.PrimaryButton("Save", AppLanguage.R("PurchaseOrderEditor_SavePurchaseOrder"));
        _saveButton.Click += async (_, _) => await SaveAsync();
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        cancel.Click += (_, _) => Close();

        var root = new StackPanel();
        root.Children.Add(UiKit.PageTitle("Cart", AppLanguage.R("Purchases_NewPurchaseOrder")));
        root.Children.Add(_banner);
        root.Children.Add(BuildHeaderCard());
        root.Children.Add(BuildAddLineCard());
        root.Children.Add(BuildLinesCard());

        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _totalText.FontSize = 20; _totalText.FontWeight = FontWeights.Bold; _totalText.Foreground = UiKit.DeepBlue;
        _totalText.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_totalText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_saveButton); buttons.Children.Add(cancel);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);
        root.Children.Add(footer);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24), Child = root } };
        RefreshLines();

        _supplierTimer.Tick += async (_, _) => { _supplierTimer.Stop(); await SearchSuppliersAsync(); };
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => _supplierTimer.Stop();
    }

    private static TextBlock ErrorText() => new()
    {
        Foreground = Brushes.Firebrick, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 6), Visibility = Visibility.Collapsed
    };

    private static void Show(TextBlock block, string? text)
    {
        block.Text = text ?? "";
        block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 0, 0, 6)
    };

    private static Border ReadOnlyField(TextBlock value) => new()
    {
        Height = 42, Background = UiKit.B("#F3F6FA"), BorderBrush = UiKit.B("#D3DDEA"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 0, 12, 0), Child = value
    };

    // ------------------------------------------------------------------ layout

    private UIElement BuildHeaderCard()
    {
        foreach (var block in new[] { _creatorText, _branchText, _dateText })
        {
            block.FontSize = 13; block.Foreground = UiKit.Ink; block.VerticalAlignment = VerticalAlignment.Center;
        }

        _supplierBox.IsEditable = true; _supplierBox.StaysOpenOnEdit = true; _supplierBox.IsTextSearchEnabled = false;
        _supplierBox.DisplayMemberPath = "Name"; _supplierBox.Height = 42; _supplierBox.FontSize = 13;
        _supplierBox.SelectionChanged += (_, _) => { if (_supplierBox.SelectedItem is SupplierOption s) { _supplier = s; Show(_supplierError, null); } };
        _supplierBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => OnSupplierTextChanged()));

        var grid = new Grid();
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        UIElement Cell(string label, UIElement field, int column)
        {
            var stack = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 12, 0, 0, 0) };
            stack.Children.Add(Label(label));
            stack.Children.Add(field);
            Grid.SetColumn(stack, column);
            return stack;
        }

        var supplierStack = new StackPanel();
        supplierStack.Children.Add(_supplierBox);
        supplierStack.Children.Add(_supplierError);
        var orderNumber = new TextBlock { Text = AppLanguage.R("PurchaseOrderEditor_GeneratedAutomaticallyOnSave"), Foreground = UiKit.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

        grid.Children.Add(Cell(AppLanguage.R("Purchases_Supplier"), supplierStack, 0));
        grid.Children.Add(Cell(AppLanguage.R("PurchaseOrderEditor_OrderNumber"), ReadOnlyField(orderNumber), 1));
        grid.Children.Add(Cell(AppLanguage.R("Shifts_Employee"), ReadOnlyField(_creatorText), 2));
        grid.Children.Add(Cell(AppLanguage.R("Employees_Branch"), ReadOnlyField(_branchText), 3));

        var second = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Orientation = Orientation.Horizontal };
        var dateStack = new StackPanel { Width = 280 };
        dateStack.Children.Add(Label(AppLanguage.R("PurchaseOrderEditor_CreatedOn")));
        dateStack.Children.Add(ReadOnlyField(_dateText));
        second.Children.Add(dateStack);
        var notesStack = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Width = 560 };
        notesStack.Children.Add(Label(AppLanguage.R("CloseShift_NotesOptional")));
        _notesBox.Height = 42; _notesBox.MaxLength = 500; _notesBox.FontSize = 13; _notesBox.VerticalContentAlignment = VerticalAlignment.Center; _notesBox.Padding = new Thickness(10, 0, 10, 0);
        notesStack.Children.Add(_notesBox);
        second.Children.Add(notesStack);

        var stackAll = new StackPanel();
        stackAll.Children.Add(grid);
        stackAll.Children.Add(second);
        var card = UiKit.Card(stackAll, 18);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private UIElement BuildAddLineCard()
    {
        var search = UiKit.SearchBox(AppLanguage.R("PurchaseOrderEditor_EnterProductCodeOrBarcode"), 320);
        // SearchBox builds its own TextBox; reuse it as the code box.
        var codeBox = search.Box;
        codeBox.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await LookupAsync(codeBox.Text); } };
        search.Root.Width = 420;
        search.Root.HorizontalAlignment = HorizontalAlignment.Left;

        var findButton = UiKit.ActionButton("Search", AppLanguage.R("PurchaseOrderEditor_Find"), UiKit.Blue, Brushes.White);
        findButton.Margin = new Thickness(10, 0, 0, 0);
        findButton.Click += async (_, _) => await LookupAsync(codeBox.Text);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(search.Root);
        row.Children.Add(findButton);

        // the details of the product that was found
        _foundName.FontSize = 15; _foundName.FontWeight = FontWeights.Bold; _foundName.Foreground = UiKit.Ink;
        _foundMeta.FontSize = 12.5; _foundMeta.Foreground = UiKit.Muted; _foundMeta.TextWrapping = TextWrapping.Wrap;
        _foundPrice.FontSize = 13; _foundPrice.FontWeight = FontWeights.SemiBold; _foundPrice.Foreground = UiKit.DeepBlue;

        _unitBox.Width = 200; _unitBox.Height = 40; _unitBox.FontSize = 13; _unitBox.DisplayMemberPath = "Display";
        _unitBox.SelectionChanged += (_, _) => UpdateFoundPrice();
        _quantityBox.Width = 120; _quantityBox.Height = 40; _quantityBox.FontSize = 14; _quantityBox.VerticalContentAlignment = VerticalAlignment.Center; _quantityBox.Padding = new Thickness(8, 0, 8, 0);
        _quantityBox.Text = "1";
        _quantityBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; AddFoundLine(); } };
        var addButton = UiKit.PrimaryButton("Plus", AppLanguage.R("PurchaseOrderEditor_AddToOrder"));
        addButton.Click += (_, _) => AddFoundLine();

        var entry = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        entry.Children.Add(LabeledBox(AppLanguage.R("PurchaseOrderEditor_PurchaseUnit"), _unitBox));
        entry.Children.Add(LabeledBox(AppLanguage.R("Products_Quantity"), _quantityBox));
        entry.Children.Add(new Border { Margin = new Thickness(12, 24, 0, 0), Child = _foundPrice });
        var addHost = new Border { Margin = new Thickness(14, 24, 0, 0), Child = addButton };
        entry.Children.Add(addHost);

        var foundStack = new StackPanel();
        foundStack.Children.Add(_foundName);
        foundStack.Children.Add(_foundMeta);
        foundStack.Children.Add(entry);
        _foundPanel.Child = foundStack;
        _foundPanel.Margin = new Thickness(0, 12, 0, 0);
        _foundPanel.Padding = new Thickness(14);
        _foundPanel.Background = UiKit.B("#F4F8FE");
        _foundPanel.BorderBrush = UiKit.B("#D2E2F5");
        _foundPanel.BorderThickness = new Thickness(1);
        _foundPanel.CornerRadius = new CornerRadius(10);
        _foundPanel.Visibility = Visibility.Collapsed;

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = AppLanguage.R("PurchaseOrderEditor_AddItems"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 10) });
        stack.Children.Add(row);
        stack.Children.Add(_lookupError);
        stack.Children.Add(_foundPanel);
        _codeBox.Text = ""; // placeholder field kept for focus handling
        _codeFocus = codeBox;
        var card = UiKit.Card(stack, 18);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private TextBox? _codeFocus;

    private static UIElement LabeledBox(string label, UIElement field)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        stack.Children.Add(Label(label));
        stack.Children.Add(field);
        return stack;
    }

    private UIElement BuildLinesCard()
    {
        var columns = new List<TableColumn<LineVm>>
        {
            new("#", 0.5, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("PurchaseOrderDetails_Code"), 1.1, (l, _) => UiKit.Text(l.Code)),
            new(AppLanguage.R("Products_Product"), 2.2, (l, _) => UiKit.Text(l.Name, 13, UiKit.Ink, FontWeights.SemiBold), HorizontalAlignment.Left),
            new(AppLanguage.R("ProductAnalysis_Category"), 1.2, (l, _) => UiKit.Text(l.Category)),
            new(AppLanguage.R("PurchaseOrderEditor_Brand"), 1.3, (l, _) => UiKit.Text(string.IsNullOrEmpty(l.Manufacturer) ? "-" : l.Manufacturer)),
            new(AppLanguage.R("PurchaseOrderEditor_Unit"), 1.1, (l, _) => UiKit.Text(l.UnitName)),
            new(AppLanguage.R("Products_Quantity"), 0.9, (l, _) => UiKit.Text(l.Quantity.ToString("0.###"))),
            new(AppLanguage.R("PurchaseOrderDetails_UnitPrice"), 1.0, (l, _) => UiKit.Text(l.UnitCost.ToString("N2"))),
            new(AppLanguage.R("PurchaseOrderDetails_LineTotal"), 1.1, (l, _) => UiKit.Text(l.LineTotal.ToString("N2"), 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("Employees_Actions"), 1.2, (l, _) => ActionsCell(l)),
        };
        _table = new PagedTable<LineVm>(columns, AppLanguage.R("PurchaseOrderDetails_Items"), AppLanguage.R("PurchaseOrderEditor_NoItemsAddedYet"));
        return _table;
    }

    private FrameworkElement ActionsCell(LineVm line)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var edit = UiKit.IconButton("Edit", UiKit.B("#FDE9C8"), UiKit.B("#C27A0C"), AppLanguage.R("PurchaseOrderEditor_EditQuantityOrUnit"));
        edit.Click += (_, _) => EditLine(line);
        var delete = UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), AppLanguage.R("PurchaseOrderEditor_Remove"));
        delete.Click += (_, _) => DeleteLine(line);
        panel.Children.Add(edit); panel.Children.Add(delete);
        return panel;
    }

    // ------------------------------------------------------------------ data

    private async Task InitializeAsync()
    {
        try
        {
            var creator = await _service.GetCreatorContextAsync();
            _creatorText.Text = creator.DisplayName;
            _branchText.Text = creator.BranchName;
            _dateText.Text = DateTime.Now.ToString("yyyy/MM/dd  HH:mm");
            await SearchSuppliersAsync();
            _codeFocus?.Focus();
        }
        catch (Exception ex)
        {
            Show(_banner, ErrorMessageMapper.ToUserMessage(ex));
            _saveButton.IsEnabled = false;
        }
    }

    private void OnSupplierTextChanged()
    {
        string text = _supplierBox.Text ?? "";
        if (_supplier is not null && !string.Equals(_supplier.Name, text, StringComparison.Ordinal)) _supplier = null;   // the typed text no longer matches the choice
        if (_supplier is not null) return;
        if (text == _lastSupplierQuery) return;
        _supplierTimer.Stop();
        _supplierTimer.Start();
    }

    private async Task SearchSuppliersAsync()
    {
        try
        {
            string text = _supplierBox.Text ?? "";
            _lastSupplierQuery = text;
            var suppliers = await _service.SearchSuppliersAsync(text);

            // Replacing the items would clear what the user is typing, so put it back.
            _supplierBox.ItemsSource = suppliers;
            _supplierBox.Text = text;
            if (_supplierBox.Template.FindName("PART_EditableTextBox", _supplierBox) is TextBox editor)
                editor.CaretIndex = text.Length;
            if (_supplier is null && text.Length > 0 && suppliers.Count > 0 && _supplierBox.IsKeyboardFocusWithin)
                _supplierBox.IsDropDownOpen = true;
        }
        catch (Exception ex)
        {
            Show(_banner, ErrorMessageMapper.ToUserMessage(ex));
        }
    }

    private async Task LookupAsync(string code)
    {
        Show(_lookupError, null);
        _foundPanel.Visibility = Visibility.Collapsed;
        _found = null;
        try
        {
            var lookup = await _service.FindProductAsync(code);
            if (lookup.Product is null)
            {
                Show(_lookupError, LookupMessage(lookup.ErrorKey));
                return;
            }

            _found = lookup.Product;
            _foundName.Text = $"{_found.Name}  ({_found.Code})";
            _foundMeta.Text = string.Join("   •   ", new[]
            {
                AppLanguage.R("ProductAnalysis_Category") + ": " + _found.CategoryName,
                AppLanguage.R("PurchaseOrderEditor_Brand_2") + ": " + (string.IsNullOrEmpty(_found.Manufacturer) ? "-" : _found.Manufacturer),
                AppLanguage.R("PurchaseOrderEditor_LinkedSupplier") + ": " + (string.IsNullOrEmpty(_found.PreferredSupplierName) ? "-" : _found.PreferredSupplierName)
            });

            _unitBox.Items.Clear();
            foreach (var unit in _found.Units) _unitBox.Items.Add(new UnitItem(unit));
            _unitBox.SelectedItem = _unitBox.Items.Cast<UnitItem>().First(u => u.Option.Code == _found.DefaultUnitCode);
            _quantityBox.Text = "1";
            _foundPanel.Visibility = Visibility.Visible;
            _quantityBox.Focus(); _quantityBox.SelectAll();
        }
        catch (Exception ex)
        {
            Show(_lookupError, ErrorMessageMapper.ToUserMessage(ex));
        }
    }

    private sealed record UnitItem(PurchaseUnitOption Option)
    {
        public string Display => (AppLanguage.IsArabic ? Option.NameAr : Option.NameEn) +
                                 (Option.Factor == 1m ? "" : $"  (×{Option.Factor:0.##})");
    }

    private void UpdateFoundPrice()
    {
        if (_unitBox.SelectedItem is UnitItem item)
            _foundPrice.Text = AppLanguage.R("PurchaseOrderEditor_UnitPrice") + item.Option.UnitCost.ToString("N2");
    }

    private static string LookupMessage(string? key) => key switch
    {
        "CodeRequired" => AppLanguage.R("PurchaseOrderEditor_EnterAProductCodeOr"),
        "ProductNotFound" => AppLanguage.R("PurchaseOrderEditor_ThisProductDoesNotExist"),
        "ProductInactive" => AppLanguage.R("PurchaseOrderEditor_ThisProductIsInactiveAnd"),
        "NoPurchaseUnit" => AppLanguage.R("PurchaseOrderEditor_NoPurchaseUnitIsAllowed"),
        "NoCost" => AppLanguage.R("PurchaseOrderEditor_ThisProductHasNoPurchase"),
        _ => AppLanguage.R("PurchaseOrderEditor_CouldNotLoadTheProduct")
    };

    // ------------------------------------------------------------------ lines

    private void AddFoundLine()
    {
        if (_found is null || _unitBox.SelectedItem is not UnitItem unit) return;
        if (!PurchasePrompts.TryParseQuantity(_quantityBox.Text, out var quantity))
        {
            Show(_lookupError, AppLanguage.R("PurchaseOrderEditor_EnterAQuantityGreaterThan"));
            return;
        }

        Show(_lookupError, null);
        var existing = _lines.FirstOrDefault(l => l.ProductId == _found.ProductId && l.UnitCode == unit.Option.Code);
        if (existing is not null) existing.Quantity += quantity;
        else
        {
            _lines.Add(new LineVm
            {
                ProductId = _found.ProductId, Code = _found.Code, Name = _found.Name, Category = _found.CategoryName,
                Manufacturer = _found.Manufacturer ?? "", Units = _found.Units, UnitCode = unit.Option.Code, Quantity = quantity
            });
        }

        _found = null;
        _foundPanel.Visibility = Visibility.Collapsed;
        RefreshLines();
        _codeFocus?.Clear();
        _codeFocus?.Focus();
    }

    private void EditLine(LineVm line)
    {
        var result = PurchasePrompts.AskLine(this, line.Name, line.Units, line.UnitCode, line.Quantity);
        if (result is not { } edited) return;

        // Changing the unit may merge with another line of the same product and unit.
        var other = _lines.FirstOrDefault(l => !ReferenceEquals(l, line) && l.ProductId == line.ProductId && l.UnitCode == edited.UnitCode);
        if (other is not null)
        {
            other.Quantity += edited.Quantity;
            _lines.Remove(line);
        }
        else
        {
            line.UnitCode = edited.UnitCode;
            line.Quantity = edited.Quantity;
        }
        RefreshLines();
    }

    private void DeleteLine(LineVm line)
    {
        var answer = MessageBox.Show(
            AppLanguage.T($"هل تريد حذف الصنف «{line.Name}» من الطلب؟", $"Remove '{line.Name}' from the order?"),
            AppLanguage.R("PurchaseOrderDetails_ConfirmRemoval"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _lines.Remove(line);
        RefreshLines();
    }

    private void RefreshLines()
    {
        _table?.SetItems(_lines.ToList());
        _totalText.Text = AppLanguage.R("PurchaseOrderDetails_OrderTotal") + _lines.Sum(l => l.LineTotal).ToString("N2");
    }

    // ------------------------------------------------------------------ save

    private async Task SaveAsync()
    {
        if (_busy) return;
        Show(_banner, null);
        Show(_supplierError, null);

        if (_supplier is null)
        {
            Show(_supplierError, "* " + AppLanguage.R("PurchaseOrderEditor_ChooseASupplierFromThe"));
            return;
        }
        if (_lines.Count == 0)
        {
            Show(_banner, AppLanguage.R("PurchaseOrderEditor_AddAtLeastOneItem"));
            return;
        }

        _busy = true;
        _saveButton.IsEnabled = false;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var request = new CreatePurchaseOrderRequest(_supplier.Id,
                _lines.Select(l => new PurchaseOrderLineRequest(l.ProductId, l.UnitCode, l.Quantity)).ToList(), _notesBox.Text);
            var result = await _service.CreateAsync(request);

            if (!result.Success)
            {
                Show(_banner, string.Join(Environment.NewLine, result.Errors.Select(e => ErrorMessage(e.Key, e.Value))));
                return;
            }

            MessageBox.Show(
                AppLanguage.T($"تم حفظ طلب الشراء رقم {result.OrderNumber} وهو الآن بانتظار الموافقة. لم يتم استلام البضاعة ولم يتغير المخزون.",
                              $"Purchase order {result.OrderNumber} was saved and is waiting for approval. Nothing was received and stock did not change."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Show(_banner, ErrorMessageMapper.ToUserMessage(ex));
        }
        finally
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
            _busy = false;
            _saveButton.IsEnabled = true;
        }
    }

    private string ErrorMessage(string key, string code)
    {
        string text = code switch
        {
            "Required" => AppLanguage.R("PurchaseOrderEditor_ChooseTheSupplier"),
            "InvalidSupplier" => AppLanguage.R("PurchaseOrderEditor_TheSupplierDoesNotExist"),
            "NoLines" => AppLanguage.R("PurchaseOrderEditor_AddAtLeastOneItem"),
            "NoBranch" => AppLanguage.R("PurchaseOrderEditor_YourAccountHasNoBranch"),
            "QuantityInvalid" => AppLanguage.R("PurchaseOrderEditor_TheQuantityMustBeGreater"),
            "ProductNotFound" => AppLanguage.R("PurchaseOrderEditor_TheProductDoesNotExist"),
            "ProductInactive" => AppLanguage.R("PurchaseOrderEditor_TheProductIsInactive"),
            "UnitNotAllowed" => AppLanguage.R("PurchaseOrderEditor_ThisPurchaseUnitIsNot"),
            "NoCost" => AppLanguage.R("PurchaseOrderEditor_ThisProductHasNoPurchase_2"),
            _ => AppLanguage.R("PurchaseOrderEditor_InvalidValue")
        };

        // "Lines[2]" -> name the product so the user knows which row is wrong
        if (key.StartsWith("Lines[", StringComparison.Ordinal) && int.TryParse(key[6..^1], out int index) && index >= 0 && index < _lines.Count)
            return $"{_lines[index].Name}: {text}";
        return text;
    }
}
