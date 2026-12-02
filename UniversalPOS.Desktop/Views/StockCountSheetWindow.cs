using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// One stock count. The system balance of every product is the one frozen when the count started, so sales made while
/// counting never change the comparison. The counted quantity is typed in any unit of the product (box, strip, unit...)
/// and converted to the base unit; the difference (counted - system) shows as shortage or surplus. Saving keeps the count
/// open as a draft; approving creates stock movements for the differences only, one time.
/// </summary>
public sealed class StockCountSheetWindow : Window
{
    private static Api.IStockCountGateway Svc => Api.StockCountGateways.Current;

    private sealed class LineVm
    {
        public int ItemId { get; init; }
        public string Code { get; init; } = "";
        public string Barcode { get; init; } = "";
        public string Name { get; init; } = "";
        public string Category { get; init; } = "";
        public decimal System { get; init; }
        public IReadOnlyList<StockCountUnitOption> Units { get; init; } = Array.Empty<StockCountUnitOption>();
        public string UnitCode { get; set; } = "";
        public decimal? Quantity { get; set; }          // null = not counted
        public bool Invalid { get; set; }               // the typed text is not a valid quantity

        public TextBox? QtyBox { get; set; }            // the cells of the page being shown (rebuilt on every page change)
        public TextBlock? DiffBlock { get; set; }

        public StockCountUnitOption Unit => Units.FirstOrDefault(u => u.Code == UnitCode) ?? BaseUnit;
        public StockCountUnitOption BaseUnit => Units.FirstOrDefault(u => u.Factor == 1m) ?? Units[0];
        public string UnitName(StockCountUnitOption u) => AppLanguage.IsArabic ? u.NameAr : u.NameEn;
        public decimal Counted => Quantity is decimal q ? decimal.Round(q * Unit.Factor, 3, MidpointRounding.AwayFromZero) : 0m;
        public decimal Difference => Quantity is null ? 0m : Counted - System;
    }

    private readonly int _countId;
    private readonly List<LineVm> _lines = new();
    private List<LineVm> _filtered = new();
    private StockCountDetails? _details;
    private bool _readOnly = true;
    private bool _canApprove;
    private bool _dirty;
    private bool _busy;
    private bool _closingConfirmed;

    private readonly TextBlock _numberText = new(), _employeeText = new(), _branchText = new(), _startedText = new();
    private readonly Border _statusHost = new();
    private readonly TextBlock _banner = new() { Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10), Visibility = Visibility.Collapsed };
    private readonly TextBlock _summary = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBox _search;
    private readonly ComboBox _categoryFilter;
    private readonly ComboBox _stateFilter;
    private readonly PagedTable<LineVm> _table;
    private readonly Button _saveButton, _approveButton, _cancelCountButton;
    private List<string> _categoryNames = new();

    /// <summary>True when the count was saved, approved or cancelled here, so the balances behind it must be reloaded.</summary>
    public bool Changed { get; private set; }

    public StockCountSheetWindow(int countId)
    {
        _countId = countId;
        Title = AppLanguage.R("StockCountSheet_StockCountNexusPOS");
        Width = 1280; Height = 840; MinWidth = 1000; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("StockCountSheet_SearchByProductNameCode"), 320);
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();
        _search.KeyDown += (_, e) =>
        {
            // A scanned barcode ends with Enter: jump to the quantity of the first match.
            if (e.Key == Key.Enter && _filtered.Count > 0 && _filtered[0].QtyBox is { IsEnabled: true } box)
            {
                box.Focus(); box.SelectAll(); e.Handled = true;
            }
        };

        _categoryFilter = UiKit.Combo(new[] { AppLanguage.R("ProductAnalysis_AllCategories") }, 190);
        _categoryFilter.SelectionChanged += (_, _) => ApplyFilter();
        _stateFilter = UiKit.Combo(new[]
        {
            AppLanguage.R("StockCountSheet_AllProducts"), AppLanguage.R("StockCountSheet_NotCountedYet"), AppLanguage.R("StockCountSheet_Counted"),
            AppLanguage.R("StockCountSheet_WithShortage"), AppLanguage.R("StockCountSheet_WithSurplus"), AppLanguage.R("StockCountSheet_Matching")
        }, 170);
        _stateFilter.SelectionChanged += (_, _) => ApplyFilter();

        var columns = new List<TableColumn<LineVm>>
        {
            new("#", 0.45, (_, index) => UiKit.Text(index.ToString())),
            new(AppLanguage.R("ProductAnalysis_Code"), 1.0, (l, _) => UiKit.Text(l.Code, 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("ProductAnalysis_Product"), 2.2, (l, _) => UiKit.Text(l.Name), HorizontalAlignment.Left),
            new(AppLanguage.R("ProductAnalysis_Category"), 1.2, (l, _) => UiKit.Text(string.IsNullOrEmpty(l.Category) ? "-" : l.Category)),
            new(AppLanguage.R("StockCountSheet_SystemBalanceAtCountStart"), 1.7,
                (l, _) => UiKit.Text($"{l.System:0.###} {l.UnitName(l.BaseUnit)}", 13, UiKit.Ink, FontWeights.SemiBold)),
            new(AppLanguage.R("StockCountSheet_CountUnit"), 1.3, (l, _) => UnitCell(l)),
            new(AppLanguage.R("StockCountSheet_CountedQty"), 1.2, (l, _) => QuantityCell(l)),
            new(AppLanguage.R("Shifts_Difference"), 1.5, (l, _) => DifferenceCell(l)),
            new(AppLanguage.R("StockCountSheet_Action"), 0.7, (l, _) => ClearCell(l)),
        };
        _table = new PagedTable<LineVm>(columns, AppLanguage.R("ProductAnalysis_Products"), AppLanguage.R("ProductAnalysis_NoMatchingProducts"));

        _saveButton = UiKit.ActionButton("Save", AppLanguage.R("StockCountSheet_SaveDraft"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        _saveButton.Click += async (_, _) => await SaveAsync();
        _approveButton = UiKit.PrimaryButton("Check", AppLanguage.R("StockCountSheet_ApproveTheCount"));
        _approveButton.Click += async (_, _) => await ApproveAsync();
        _cancelCountButton = UiKit.ActionButton("Delete", AppLanguage.R("StockCountSheet_CancelTheCount"), UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), UiKit.B("#F5B9B9"));
        _cancelCountButton.Click += async (_, _) => await CancelCountAsync();
        var close = UiKit.ActionButton("Cancel", AppLanguage.R("MyPermissions_Close"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        close.Click += (_, _) => Close();
        foreach (var button in new[] { _saveButton, _approveButton, _cancelCountButton }) { button.IsEnabled = false; button.Margin = new Thickness(10, 0, 0, 0); }
        close.Margin = new Thickness(10, 0, 0, 0);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        searchRoot.HorizontalAlignment = HorizontalAlignment.Left;
        _categoryFilter.Margin = new Thickness(12, 0, 0, 0);
        _stateFilter.Margin = new Thickness(12, 0, 0, 0);
        toolbar.Children.Add(searchRoot); toolbar.Children.Add(_categoryFilter); toolbar.Children.Add(_stateFilter);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        footer.Children.Add(_cancelCountButton); footer.Children.Add(_saveButton); footer.Children.Add(_approveButton); footer.Children.Add(close);

        var root = new StackPanel();
        root.Children.Add(BuildTitle());
        root.Children.Add(_banner);
        root.Children.Add(BuildHeaderCard());
        root.Children.Add(UiKit.Card(new StackPanel { Children = { _summary, toolbar, _table } }, 18));
        root.Children.Add(footer);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24), Child = root } };

        Loaded += async (_, _) => await LoadAsync();
        Closing += OnClosing;
    }

    // ------------------------------------------------------------------ layout

    private UIElement BuildTitle()
    {
        var title = UiKit.PageTitle("Inventory", AppLanguage.R("StockCountSheet_StockCount"));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(title);
        _statusHost.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_statusHost, 1);
        grid.Children.Add(_statusHost);
        return grid;
    }

    private UIElement BuildHeaderCard()
    {
        foreach (var block in new[] { _numberText, _employeeText, _branchText, _startedText })
        {
            block.FontSize = 13; block.Foreground = UiKit.Ink; block.VerticalAlignment = VerticalAlignment.Center;
        }
        _numberText.FontWeight = FontWeights.SemiBold;

        var grid = new Grid();
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var fields = new (string Label, TextBlock Value)[]
        {
            (AppLanguage.R("StockCountSheet_CountNumber"), _numberText),
            (AppLanguage.R("StockCountSheet_CountedBy"), _employeeText),
            (AppLanguage.R("Employees_Branch"), _branchText),
            (AppLanguage.R("StockCountSheet_StartedOn"), _startedText),
        };
        for (int i = 0; i < fields.Length; i++)
        {
            var cell = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 8, 0, i == fields.Length - 1 ? 0 : 8, 0) };
            cell.Children.Add(new TextBlock { Text = fields[i].Label, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, FontSize = 13, Margin = new Thickness(0, 0, 0, 6) });
            cell.Children.Add(new Border
            {
                Height = 42, Background = UiKit.B("#F3F6FA"), BorderBrush = UiKit.B("#D3DDEA"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0), Child = fields[i].Value
            });
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        var card = UiKit.Card(grid, 18);
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }

    // ------------------------------------------------------------------ table cells

    private FrameworkElement UnitCell(LineVm line)
    {
        var combo = UiKit.Combo(line.Units.Select(line.UnitName), 110);
        combo.SelectedIndex = Math.Max(0, line.Units.ToList().FindIndex(u => u.Code == line.UnitCode));
        combo.IsEnabled = !_readOnly;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex >= line.Units.Count) return;
            line.UnitCode = line.Units[combo.SelectedIndex].Code;
            if (line.Quantity is not null) _dirty = true;
            RefreshRow(line);
        };
        return combo;
    }

    private FrameworkElement QuantityCell(LineVm line)
    {
        var box = new TextBox
        {
            Width = 112, Height = 38, FontSize = 14, FontWeight = FontWeights.SemiBold, Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight, IsEnabled = !_readOnly, BorderBrush = UiKit.B("#C9D9EC"),
            ToolTip = AppLanguage.R("StockCountSheet_LeaveEmptyIfThisProduct"),
            Text = line.Quantity is decimal q ? q.ToString("0.###", CultureInfo.InvariantCulture) : ""
        };
        line.QtyBox = box;
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        box.TextChanged += (_, _) =>
        {
            line.Invalid = !TryParseQuantity(box.Text, out decimal? value);
            line.Quantity = line.Invalid ? null : value;
            box.BorderBrush = line.Invalid ? Brushes.Firebrick : UiKit.B("#C9D9EC");
            _dirty = true;
            RefreshRow(line);
        };
        return box;
    }

    private FrameworkElement DifferenceCell(LineVm line)
    {
        var block = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        line.DiffBlock = block;
        UpdateDifference(line);
        return block;
    }

    private FrameworkElement ClearCell(LineVm line)
    {
        var clear = UiKit.IconButton("Cancel", UiKit.B("#E9EEF5"), UiKit.B("#5A6B82"), AppLanguage.R("StockCountSheet_ClearTheCountOfThis"));
        clear.IsEnabled = !_readOnly;
        clear.Click += (_, _) => { if (line.QtyBox is not null) line.QtyBox.Text = ""; };   // the text change clears the quantity
        return clear;
    }

    private void UpdateDifference(LineVm line)
    {
        if (line.DiffBlock is null) return;
        string unit = line.UnitName(line.BaseUnit);
        if (line.Invalid)
        {
            line.DiffBlock.Text = AppLanguage.R("StockCountSheet_InvalidQuantity");
            line.DiffBlock.Foreground = Brushes.Firebrick;
        }
        else if (line.Quantity is null)
        {
            line.DiffBlock.Text = "—";
            line.DiffBlock.Foreground = UiKit.Muted;
        }
        else if (line.Difference < 0m)
        {
            line.DiffBlock.Text = AppLanguage.T($"عجز {-line.Difference:0.###} {unit}", $"Shortage {-line.Difference:0.###} {unit}");
            line.DiffBlock.Foreground = UiKit.B("#C23B3B");
        }
        else if (line.Difference > 0m)
        {
            line.DiffBlock.Text = AppLanguage.T($"زيادة {line.Difference:0.###} {unit}", $"Surplus {line.Difference:0.###} {unit}");
            line.DiffBlock.Foreground = UiKit.B("#B66A0A");
        }
        else
        {
            line.DiffBlock.Text = AppLanguage.R("StockCountSheet_Matching_2");
            line.DiffBlock.Foreground = UiKit.B("#2B7A43");
        }
    }

    private void RefreshRow(LineVm line)
    {
        UpdateDifference(line);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int counted = _lines.Count(l => l.Quantity is not null);
        decimal shortage = _lines.Where(l => l.Quantity is not null && l.Difference < 0m).Sum(l => -l.Difference);
        decimal surplus = _lines.Where(l => l.Quantity is not null && l.Difference > 0m).Sum(l => l.Difference);
        int differing = _lines.Count(l => l.Quantity is not null && l.Difference != 0m);

        _summary.Text = AppLanguage.T(
            $"تم عدّ {counted:N0} من {_lines.Count:N0} منتج  |  منتجات بها فروق: {differing:N0}  |  إجمالي العجز: {shortage:0.###}  |  إجمالي الزيادة: {surplus:0.###}  (بوحدات التخزين الأساسية)",
            $"Counted {counted:N0} of {_lines.Count:N0} products  |  With differences: {differing:N0}  |  Total shortage: {shortage:0.###}  |  Total surplus: {surplus:0.###}  (in base units)");
    }

    // ------------------------------------------------------------------ loading and filtering

    private async Task LoadAsync()
    {
        try
        {
            _banner.Visibility = Visibility.Collapsed;
            var svc = Svc;
            _canApprove = svc.CanApprove;
            var details = await svc.GetAsync(_countId);
            _details = details;

            _numberText.Text = details.CountNumber;
            _employeeText.Text = string.IsNullOrEmpty(details.CountedByName) ? "-" : details.CountedByName;
            _branchText.Text = string.IsNullOrEmpty(details.BranchName) ? "-" : details.BranchName;
            _startedText.Text = details.StartedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
            _statusHost.Child = UiKit.Chip(StockCountText.Status(details.Status), StockCountText.StatusKind(details.Status));
            Title = AppLanguage.T($"الجرد {details.CountNumber} | NexusPOS", $"Stock count {details.CountNumber} | NexusPOS");

            bool open = details.Status == StockAdjustmentStatus.Draft;
            _readOnly = !(open && svc.CanCount);

            _lines.Clear();
            foreach (var l in details.Lines)
            {
                _lines.Add(new LineVm
                {
                    ItemId = l.ItemId, Code = l.Code, Barcode = l.Barcode, Name = l.Name, Category = l.CategoryName, System = l.SystemQuantity,
                    Units = l.Units, UnitCode = l.UnitCode, Quantity = l.IsCounted ? l.EnteredQuantity : null
                });
            }

            _categoryNames = _lines.Select(l => l.Category).Where(c => !string.IsNullOrEmpty(c)).Distinct().OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
            _categoryFilter.Items.Clear();
            _categoryFilter.Items.Add(AppLanguage.R("ProductAnalysis_AllCategories"));
            foreach (var name in _categoryNames) _categoryFilter.Items.Add(name);
            _categoryFilter.SelectedIndex = 0;

            _saveButton.Visibility = _readOnly ? Visibility.Collapsed : Visibility.Visible;
            _cancelCountButton.Visibility = _readOnly ? Visibility.Collapsed : Visibility.Visible;
            _approveButton.Visibility = open && _canApprove ? Visibility.Visible : Visibility.Collapsed;
            SetBusy(false);

            _dirty = false;
            UpdateSummary();
            ApplyFilter();
            if (!_readOnly) _search.Focus();
        }
        catch (Exception ex)
        {
            ShowBanner(StockCountText.Error(ex));
            _readOnly = true;
            SetBusy(true);
        }
    }

    private void ApplyFilter()
    {
        if (_table is null) return;
        string term = _search.Text.Trim();
        string? category = _categoryFilter.SelectedIndex > 0 && _categoryFilter.SelectedIndex <= _categoryNames.Count
            ? _categoryNames[_categoryFilter.SelectedIndex - 1] : null;
        int state = _stateFilter.SelectedIndex;

        _filtered = _lines.Where(l =>
            (category is null || string.Equals(l.Category, category, StringComparison.CurrentCultureIgnoreCase)) &&
            (term.Length == 0 ||
             l.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             l.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             l.Barcode.Contains(term, StringComparison.CurrentCultureIgnoreCase)) &&
            state switch
            {
                1 => l.Quantity is null,
                2 => l.Quantity is not null,
                3 => l.Quantity is not null && l.Difference < 0m,
                4 => l.Quantity is not null && l.Difference > 0m,
                5 => l.Quantity is not null && l.Difference == 0m,
                _ => true
            }).ToList();
        _table.SetItems(_filtered);
    }

    // ------------------------------------------------------------------ actions

    private void SetBusy(bool busy)
    {
        _busy = busy;
        bool open = _details?.Status == StockAdjustmentStatus.Draft;
        _saveButton.IsEnabled = !busy && !_readOnly;
        _cancelCountButton.IsEnabled = !busy && !_readOnly;
        _approveButton.IsEnabled = !busy && open && _canApprove;
    }

    private void ShowBanner(string text)
    {
        _banner.Text = text;
        _banner.Visibility = Visibility.Visible;
    }

    private bool HasInvalidInput()
    {
        var bad = _lines.FirstOrDefault(l => l.Invalid);
        if (bad is null) return false;
        ShowBanner(AppLanguage.T($"الكمية غير صحيحة للمنتج «{bad.Name}»: أرقام فقط، غير سالبة، وبحد أقصى 3 منازل عشرية.",
            $"Invalid quantity for '{bad.Name}': numbers only, not negative, at most 3 decimal places."));
        bad.QtyBox?.Focus();
        return true;
    }

    private List<StockCountEntry> BuildEntries() =>
        _lines.Select(l => new StockCountEntry(l.ItemId, l.Quantity, l.Quantity is null ? null : l.UnitCode)).ToList();

    private async Task<bool> SaveAsync()
    {
        if (_busy || _readOnly) return false;
        _banner.Visibility = Visibility.Collapsed;
        if (HasInvalidInput()) return false;

        try
        {
            SetBusy(true);
            await Svc.SaveEntriesAsync(_countId, BuildEntries());
            _dirty = false;
            Changed = true;
            AppDialogs.Show(this, AppLanguage.R("StockCountSheet_TheCountWasSavedAs"),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            ShowBanner(StockCountText.Error(ex));
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ApproveAsync()
    {
        if (_busy) return;
        _banner.Visibility = Visibility.Collapsed;
        if (!_readOnly && HasInvalidInput()) return;

        int counted = _lines.Count(l => l.Quantity is not null);
        if (!_readOnly && counted == 0)
        {
            ShowBanner(AppLanguage.R("StockCountSheet_EnterTheCountedQuantityOf"));
            return;
        }

        int notCounted = _lines.Count - counted;
        string message = _readOnly
            ? AppLanguage.R("StockCountSheet_TheCountWillBeApproved")
            : AppLanguage.T(
                $"سيتم اعتماد الجرد وتسوية المخزون للمنتجات التي بها فروق ({_lines.Count(l => l.Quantity is not null && l.Difference != 0m):N0} منتج).\nالمنتجات التي لم تُعدّ ({notCounted:N0}) لن يتغير رصيدها.",
                $"The count will be approved and stock adjusted for the products with differences ({_lines.Count(l => l.Quantity is not null && l.Difference != 0m):N0}).\nProducts not counted ({notCounted:N0}) keep their balance.");
        message += AppLanguage.R("StockCountSheet_ThisCannotBeUndoneContinue");

        var answer = AppDialogs.Show(this, message, AppLanguage.R("StockCountSheet_ApproveTheCount"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            SetBusy(true);
            var result = await Svc.ApproveAsync(_countId, _readOnly ? null : BuildEntries());
            Changed = true;
            _dirty = false;
            AppDialogs.Show(this,
                AppLanguage.T($"تم اعتماد الجرد وتحديث المخزون.\nمنتجات تمت تسويتها: {result.AdjustedProducts:N0}\nإجمالي العجز: {result.ShortageTotal:0.###}  |  إجمالي الزيادة: {result.SurplusTotal:0.###}",
                    $"The count was approved and stock updated.\nProducts adjusted: {result.AdjustedProducts:N0}\nTotal shortage: {result.ShortageTotal:0.###}  |  Total surplus: {result.SurplusTotal:0.###}"),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            _closingConfirmed = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ShowBanner(StockCountText.Error(ex));
            SetBusy(false);
        }
    }

    private async Task CancelCountAsync()
    {
        if (_busy || _readOnly) return;
        var answer = AppDialogs.Show(this,
            AppLanguage.R("StockCountSheet_ThisCountWillBeCancelled"),
            AppLanguage.R("StockCountSheet_CancelTheCount"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            SetBusy(true);
            await Svc.CancelAsync(_countId);
            Changed = true;
            _dirty = false;
            _closingConfirmed = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ShowBanner(StockCountText.Error(ex));
            SetBusy(false);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closingConfirmed || !_dirty || _readOnly) return;

        var answer = AppDialogs.Show(this,
            AppLanguage.R("StockCountSheet_ThereAreUnsavedQuantitiesSave"),
            Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
        if (answer == MessageBoxResult.No) return;

        // Yes: save first, then close for real once the save went through.
        e.Cancel = true;
        _ = SaveThenCloseAsync();
    }

    private async Task SaveThenCloseAsync()
    {
        if (await SaveAsync())
        {
            _closingConfirmed = true;
            Close();
        }
    }

    // ------------------------------------------------------------------ typed quantities

    /// <summary>Empty text means "not counted". Accepts Arabic-Indic digits and a comma or Arabic decimal separator.</summary>
    private static bool TryParseQuantity(string? text, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;

        var normalized = new StringBuilder();
        foreach (char c in text.Trim())
        {
            normalized.Append(c switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
                '\u066B' or ',' or '\u060C' => '.',
                _ => c
            });
        }

        if (decimal.TryParse(normalized.ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal parsed)
            && parsed >= 0m && decimal.Round(parsed, 3) == parsed)
        {
            value = parsed;
            return true;
        }

        return false;
    }
}
