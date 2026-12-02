using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UniversalPOS.Application.Batches;
using UniversalPOS.Application.Settings;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// Expiry and alerts: how much stock has expired or is about to (for each alert period), and the batches themselves, searchable by
/// product, batch, expiry date and status. The alert periods can be changed here by users who manage settings.
/// </summary>
public sealed class ExpiryPage : UserControl
{
    private readonly ExpiryReportService _report;
    private readonly SettingsService _settings;

    private readonly TextBox _product = Field(190);
    private readonly TextBox _batch = Field(140);
    private readonly ComboBox _status;
    private readonly ComboBox _within;
    private readonly DatePicker _from = new() { Height = 36, Width = 130 };
    private readonly DatePicker _to = new() { Height = 36, Width = 130 };
    private readonly CheckBox _allBranches = new();
    private readonly WrapPanel _summary = new();
    private readonly TextBox _alertDays = Field(130);
    private readonly PagedTable<ExpiryRow> _table;

    private IReadOnlyList<int> _alerts = new List<int> { 30, 60, 90 };
    private bool _costVisible;
    private bool _busy;
    private bool _loadingFilters = true;

    public ExpiryPage(ExpiryReportService report, SettingsService settings, bool canManageAlerts)
    {
        _report = report;
        _settings = settings;

        _status = UiKit.Combo(new[]
        {
            UiKit.T("الكل", "All"), UiKit.T("منتهية", "Expired"), UiKit.T("تنتهي قريبًا", "Expiring soon"), UiKit.T("صالحة", "Valid")
        }, 150);
        _status.SelectedIndex = 0;
        _within = UiKit.Combo(Array.Empty<string>(), 140);

        _table = new PagedTable<ExpiryRow>(Columns(), UiKit.T("تشغيلة", "batches"), UiKit.T("لا توجد تشغيلات مطابقة.", "No matching batches."));

        _allBranches.Content = UiKit.T("كل الفروع", "All branches");
        _allBranches.VerticalAlignment = VerticalAlignment.Center;
        _allBranches.Visibility = report.CanSeeAllBranches ? Visibility.Visible : Visibility.Collapsed;

        // Everything refreshes on a change of status, period, branches or on Enter / the Search button.
        _status.SelectionChanged += async (_, _) => { if (!_loadingFilters) await LoadAsync(); };
        _within.SelectionChanged += async (_, _) => { if (!_loadingFilters) await LoadAsync(); };
        _allBranches.Click += async (_, _) => await LoadAsync();
        foreach (var box in new[] { _product, _batch })
            box.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await LoadAsync(); };

        var search = UiKit.PrimaryButton("Check", UiKit.T("بحث", "Search"));
        search.Click += async (_, _) => await LoadAsync();

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        filters.Children.Add(Labeled(UiKit.T("المنتج", "Product"), _product));
        filters.Children.Add(Labeled(UiKit.T("رقم التشغيلة", "Batch number"), _batch));
        filters.Children.Add(Labeled(UiKit.T("الحالة", "Status"), _status));
        filters.Children.Add(Labeled(UiKit.T("خلال", "Within"), _within));
        filters.Children.Add(Labeled(UiKit.T("ينتهي من", "Expires from"), _from));
        filters.Children.Add(Labeled(UiKit.T("ينتهي إلى", "Expires to"), _to));
        filters.Children.Add(Labeled(" ", _allBranches));
        filters.Children.Add(Labeled(" ", search));

        var stack = new StackPanel();
        stack.Children.Add(UiKit.PageTitle("Bell", UiKit.T("الصلاحية والتنبيهات", "Expiry and alerts")));
        stack.Children.Add(_summary);

        var listPanel = new StackPanel();
        listPanel.Children.Add(filters);
        listPanel.Children.Add(_table);
        var listCard = UiKit.Card(listPanel, 18);
        listCard.Margin = new Thickness(0, 14, 0, 0);
        stack.Children.Add(listCard);

        if (canManageAlerts)
        {
            var save = new Button { Content = UiKit.T("حفظ فترات التنبيه", "Save alert periods"), Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 0) };
            save.Click += async (_, _) => await SaveAlertsAsync();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Labeled(UiKit.T("فترات التنبيه بالأيام (حتى 5، مثلًا 30,60,90)", "Alert periods in days (up to 5, e.g. 30,60,90)"), _alertDays));
            row.Children.Add(save);
            var alertsCard = UiKit.Card(row, 14);
            alertsCard.Margin = new Thickness(0, 14, 0, 0);
            stack.Children.Add(alertsCard);
        }

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += async (_, _) => await LoadAsync();
    }

    // ------------------------------------------------------------------ loading

    private ExpiryFilter CurrentFilter() => new(
        _product.Text, _batch.Text, _from.SelectedDate, _to.SelectedDate,
        _status.SelectedIndex switch { 1 => ExpiryStatusFilter.Expired, 2 => ExpiryStatusFilter.ExpiringSoon, 3 => ExpiryStatusFilter.Valid, _ => ExpiryStatusFilter.All },
        _within.SelectedIndex >= 0 && _within.SelectedIndex < _alerts.Count ? _alerts[_within.SelectedIndex] : null,
        _allBranches.IsChecked == true);

    private async System.Threading.Tasks.Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var report = await _report.GetAsync(CurrentFilter());
            _costVisible = report.CostVisible;
            ApplyAlertPeriods(report.AlertDays);
            RebuildSummary(report);
            _table.SetItems(report.Rows);
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<ExpiryRow>());
            Show(ex);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Keeps the "within" list and the settings box in step with the saved alert periods.</summary>
    private void ApplyAlertPeriods(IReadOnlyList<int> days)
    {
        if (days.SequenceEqual(_alerts) && _within.Items.Count == days.Count) return;

        _loadingFilters = true;
        int selected = _within.SelectedIndex;
        _alerts = days;
        _within.Items.Clear();
        foreach (int d in days) _within.Items.Add(d + " " + UiKit.T("يوم", "days"));
        _within.SelectedIndex = selected >= 0 && selected < days.Count ? selected : days.Count - 1;
        _alertDays.Text = string.Join(",", days);
        _loadingFilters = false;
    }

    private void RebuildSummary(ExpiryReport report)
    {
        _summary.Children.Clear();
        _summary.Children.Add(Card(UiKit.T("منتهية الصلاحية", "Expired"), report.Expired, UiKit.B("#C23B3B")));

        foreach (var bucket in report.Buckets)
        {
            var accent = bucket.WithinDays == report.Buckets.Min(b => b.WithinDays) ? UiKit.B("#E08A00") : UiKit.Blue;
            _summary.Children.Add(Card(UiKit.T($"تنتهي خلال {bucket.WithinDays} يوم", $"Expires within {bucket.WithinDays} days"), bucket.Totals, accent));
        }

        // One line per branch when the report covers more than one.
        if (report.Branches.Count > 1)
        {
            foreach (var branch in report.Branches)
            {
                string text = UiKit.T($"{branch.BranchName}: منتهية {branch.Expired.Batches} تشغيلة، قريبة {branch.Expiring.Batches}",
                    $"{branch.BranchName}: {branch.Expired.Batches} expired, {branch.Expiring.Batches} expiring");
                _summary.Children.Add(new TextBlock { Text = text, Foreground = UiKit.Muted, FontSize = 12, Margin = new Thickness(8, 6, 8, 0) });
            }
        }
    }

    private Border Card(string title, ExpiryTotals totals, System.Windows.Media.SolidColorBrush accent)
    {
        var panel = new StackPanel { MinWidth = 190 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = UiKit.Muted });
        panel.Children.Add(new TextBlock { Text = totals.Batches.ToString(CultureInfo.InvariantCulture), FontSize = 26, FontWeight = FontWeights.Bold, Foreground = accent });
        string detail = UiKit.T("تشغيلة · كمية ", "batches · quantity ") + totals.Quantity.ToString("0.###", CultureInfo.InvariantCulture);
        if (_costVisible) detail += UiKit.T(" · قيمة ", " · value ") + totals.Value.ToString("N2", CultureInfo.InvariantCulture);
        panel.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = UiKit.Muted, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight });

        var card = UiKit.Card(panel, 14);
        card.Margin = new Thickness(0, 0, 12, 0);
        return card;
    }

    private async System.Threading.Tasks.Task SaveAlertsAsync()
    {
        try
        {
            var days = ParseDays(_alertDays.Text);
            await _settings.ConfigureExpiryAlertsAsync(days);
            await LoadAsync();
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            MessageBox.Show(Window.GetWindow(this), UiKit.T("اكتب من 1 إلى 5 فترات بالأيام (كل واحدة من 1 إلى 730) مفصولة بفاصلة، مثلًا 30,60,90.",
                "Enter 1 to 5 periods in days (each from 1 to 730), separated by commas, for example 30,60,90."),
                UiKit.T("فترات التنبيه", "Alert periods"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Show(ex);
        }
    }

    private static List<int> ParseDays(string text)
    {
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + (chars[i] - '\u0660'));
            else if (chars[i] is '\u060C' or '\u061B' or ';' or ' ') chars[i] = ',';
        }

        return new string(chars).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => int.Parse(p.Trim(), CultureInfo.InvariantCulture)).ToList();
    }

    // ------------------------------------------------------------------ table

    private IReadOnlyList<TableColumn<ExpiryRow>> Columns()
    {
        var columns = new List<TableColumn<ExpiryRow>>
        {
            new(UiKit.T("المنتج", "Product"), 2.6, (r, _) => UiKit.Text(r.ProductName, 14, UiKit.Ink, FontWeights.Medium)),
            new(UiKit.T("التشغيلة", "Batch"), 1.4, (r, _) => Ltr(r.BatchNumber)),
            new(UiKit.T("الفرع", "Branch"), 1.3, (r, _) => UiKit.Text(r.BranchName)),
            new(UiKit.T("تاريخ الإنتاج", "Produced"), 1.2, (r, _) => Ltr(Date(r.ProductionDate))),
            new(UiKit.T("تاريخ الانتهاء", "Expires"), 1.2, (r, _) => Ltr(Date(r.ExpiryDate))),
            new(UiKit.T("المتبقي", "Left"), 1.3, (r, _) => Ltr(DaysLeft(r))),
            new(UiKit.T("الحالة", "Status"), 1.4, (r, _) => StatusChip(r)),
            new(UiKit.T("الكمية", "Quantity"), 1.0, (r, _) => Ltr(r.Quantity.ToString("0.###", CultureInfo.InvariantCulture))),
        };

        // The value column is added only for users who may see cost; the service sends zero costs to everyone else anyway.
        if (_report.CanSeeCost)
            columns.Add(new(UiKit.T("القيمة", "Value"), 1.2, (r, _) => Ltr(r.Value.ToString("N2", CultureInfo.InvariantCulture))));

        return columns;
    }

    private UIElement StatusChip(ExpiryRow r)
    {
        if (r.Status == BatchStatus.Expired) return UiKit.Chip(UiKit.T("منتهية", "Expired"), "red");
        if (r.Status == BatchStatus.NoExpiry) return UiKit.Chip(UiKit.T("بدون تاريخ", "No expiry"), "gray");
        if (_alerts.Count > 0 && r.DaysToExpiry <= _alerts.Min()) return UiKit.Chip(UiKit.T("قريبة جدًا", "Very soon"), "orange");
        if (_alerts.Count > 0 && r.DaysToExpiry <= _alerts.Max()) return UiKit.Chip(UiKit.T("قريبة", "Soon"), "blue");
        return UiKit.Chip(UiKit.T("صالحة", "Valid"), "green");
    }

    private static string DaysLeft(ExpiryRow r) => r.DaysToExpiry switch
    {
        null => "-",
        int d when d < 0 => UiKit.T($"منتهية من {-d} يوم", $"expired {-d} days ago"),
        int d => d.ToString(CultureInfo.InvariantCulture) + " " + UiKit.T("يوم", "days")
    };

    private static string Date(DateTime? d) => d is null ? "-" : d.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static TextBlock Ltr(string text)
    {
        var block = UiKit.Text(text);
        block.FlowDirection = FlowDirection.LeftToRight;
        return block;
    }

    private static TextBox Field(double width) => new()
    {
        Width = width, Height = 36, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0),
        BorderBrush = UiKit.CardBorder, BorderThickness = new Thickness(1)
    };

    private static StackPanel Labeled(string label, UIElement control)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 3) });
        stack.Children.Add(control);
        return stack;
    }

    private void Show(Exception ex) =>
        MessageBox.Show(Window.GetWindow(this), ErrorMessageMapper.ToUserMessage(ex), UiKit.T("الصلاحية", "Expiry"), MessageBoxButton.OK, MessageBoxImage.Warning);
}
