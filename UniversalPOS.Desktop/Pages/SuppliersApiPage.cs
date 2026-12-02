using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UniversalPOS.Desktop.Api;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Desktop.Pages;

/// <summary>
/// The supplier directory in API mode: the same screen as <see cref="SuppliersPage"/>, but every read and every change goes through
/// the API (which checks the permission, applies the rules and writes the audit entry). No database is touched here.
/// </summary>
public sealed class SuppliersApiPage : UserControl
{
    private sealed record SupplierDto(int Id, string? Code, string Name, string? Phone, string? TaxNumber, string? Address, bool IsActive);
    private sealed record SupplierRow(int Id, string Code, string Name, string Phone, string TaxNumber, string Address, bool IsActive);

    private readonly bool _canCreate, _canEdit, _canDeactivate;
    private readonly TextBox _search;
    private readonly ComboBox _status;
    private readonly PagedTable<SupplierRow> _table;
    private readonly TextBlock _totalValue = new(), _activeValue = new(), _inactiveValue = new();
    private IReadOnlyList<SupplierRow> _all = Array.Empty<SupplierRow>();

    public SuppliersApiPage(bool canCreate, bool canEdit, bool canDeactivate)
    {
        _canCreate = canCreate; _canEdit = canEdit; _canDeactivate = canDeactivate;
        var add = UiKit.PrimaryButton("Plus", AppLanguage.R("Suppliers_AddSupplier"));
        add.Visibility = canCreate ? Visibility.Visible : Visibility.Collapsed;
        add.Click += (_, _) => AddSupplier();
        _status = UiKit.Combo(new[] { AppLanguage.R("Shifts_AllStatuses"), AppLanguage.R("Employees_Active"), AppLanguage.R("Employees_Inactive") }, 150);
        _status.SelectionChanged += (_, _) => ApplyFilter();
        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("Suppliers_SearchBySupplierNameOr"), 280);
        _search = searchBox; _search.TextChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _status.Margin = new Thickness(10, 0, 0, 0);
        searchRoot.Margin = new Thickness(10, 0, 0, 0); searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(add, 0); Grid.SetColumn(_status, 1); Grid.SetColumn(searchRoot, 2);
        toolbar.Children.Add(add); toolbar.Children.Add(_status); toolbar.Children.Add(searchRoot);

        var stats = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        for (int i = 0; i < 3; i++) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddStat(stats, 0, AppLanguage.R("Suppliers_TotalSuppliers"), _totalValue, "People", "#E8F1FF", "#1768D2");
        AddStat(stats, 1, AppLanguage.R("Suppliers_ActiveSuppliers"), _activeValue, "Check", "#E5F5EA", "#27834A");
        AddStat(stats, 2, AppLanguage.R("Suppliers_InactiveSuppliers"), _inactiveValue, "Cancel", "#FFF0E1", "#C47A20");

        var columns = new List<TableColumn<SupplierRow>>
        {
            new(AppLanguage.R("ProductAnalysis_Code"), 1.0, (s, _) => UiKit.Text(s.Code)),
            new(AppLanguage.R("Suppliers_SupplierName"), 2.0, (s, _) => UiKit.Text(s.Name, 14, UiKit.Ink, FontWeights.SemiBold), HorizontalAlignment.Left),
            new(AppLanguage.R("Employees_Phone"), 1.4, (s, _) => UiKit.Text(s.Phone)),
            new(AppLanguage.R("Suppliers_TaxNumber"), 1.5, (s, _) => UiKit.Text(s.TaxNumber)),
            new(AppLanguage.R("Suppliers_Address"), 1.8, (s, _) => UiKit.Text(s.Address), HorizontalAlignment.Left),
            new(AppLanguage.R("Employees_Status"), 1.0, (s, _) => UiKit.Chip(s.IsActive ? AppLanguage.R("Employees_Active") : AppLanguage.R("Employees_Inactive"), s.IsActive ? "green" : "gray")),
            new(AppLanguage.R("Employees_Actions"), 1.3, (s, _) => Actions(s))
        };
        _table = new PagedTable<SupplierRow>(columns, AppLanguage.R("Suppliers_Suppliers"), AppLanguage.R("Suppliers_NoSuppliersMatchYourSearch"));
        var content = new StackPanel();
        content.Children.Add(UiKit.PageTitle("Truck", AppLanguage.R("Suppliers_Suppliers_2")));
        content.Children.Add(stats);
        content.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content, Padding = new Thickness(0, 0, 4, 0) };
        Loaded += async (_, _) => await LoadRowsAsync();
    }

    private static void AddStat(Grid grid, int column, string label, TextBlock value, string icon, string bg, string fg)
    {
        var inner = new Grid(); inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(12), Background = UiKit.B(bg), Child = UiKit.Icon(icon, 23, UiKit.B(fg)), VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, Foreground = UiKit.Muted, FontSize = 12 });
        value.Text = "0"; value.FontSize = 23; value.FontWeight = FontWeights.Bold; value.Foreground = UiKit.Ink; text.Children.Add(value);
        Grid.SetColumn(text, 1); inner.Children.Add(badge); inner.Children.Add(text);
        var card = UiKit.Card(inner, 16); card.Margin = new Thickness(0, 0, column == 2 ? 0 : 12, 0); Grid.SetColumn(card, column); grid.Children.Add(card);
    }

    private FrameworkElement Actions(SupplierRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (_canEdit)
        {
            var edit = UiKit.IconButton("Edit", UiKit.B("#FDE9C8"), UiKit.B("#C27A0C"), AppLanguage.R("Suppliers_EditSupplier"));
            edit.Click += (_, _) => EditSupplier(row);
            panel.Children.Add(edit);
        }
        if (_canDeactivate)
        {
            var toggle = row.IsActive
                ? UiKit.IconButton("Cancel", UiKit.B("#FFF0E1"), UiKit.B("#C47A20"), AppLanguage.R("Suppliers_DeactivateSupplier"))
                : UiKit.IconButton("Check", UiKit.B("#D7F0DE"), UiKit.B("#2B7A43"), AppLanguage.R("Suppliers_ActivateSupplier"));
            toggle.Click += (_, _) => ToggleSupplier(row);
            panel.Children.Add(toggle);

            var delete = UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), AppLanguage.R("Suppliers_DeleteSupplier"));
            delete.Click += (_, _) => DeleteSupplier(row);
            panel.Children.Add(delete);
        }
        if (panel.Children.Count == 0) panel.Children.Add(UiKit.Text("—"));
        return panel;
    }

    private async System.Threading.Tasks.Task LoadRowsAsync()
    {
        try
        {
            var dtos = await ApiMode.Client.GetAsync<List<SupplierDto>>("api/suppliers") ?? new List<SupplierDto>();
            _all = dtos.OrderBy(x => x.Name).Select(x => new SupplierRow(x.Id, x.Code ?? "—", x.Name, x.Phone ?? "—", x.TaxNumber ?? "—", x.Address ?? "—", x.IsActive)).ToList();
            _totalValue.Text = _all.Count.ToString("N0");
            _activeValue.Text = _all.Count(x => x.IsActive).ToString("N0");
            _inactiveValue.Text = _all.Count(x => !x.IsActive).ToString("N0");
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<SupplierRow>());
            AppDialogs.Error(Window.GetWindow(this), ApiErrors.ToUserMessage(ex), AppLanguage.R("Suppliers_CouldNotLoadSuppliers"));
        }
    }

    private void ApplyFilter()
    {
        if (_table is null || _all is null) return;
        var term = _search.Text.Trim(); var status = _status.SelectedIndex;
        _table.SetItems(_all.Where(s => (status == 0 || status == 1 && s.IsActive || status == 2 && !s.IsActive) &&
            (term.Length == 0 || s.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
             s.Phone.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.TaxNumber.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList());
    }

    // The duplicate checks of the editor look at the suppliers already loaded here; the server stays the authority for everything else.
    private bool NameExists(string name, int? exceptId) =>
        _all.Any(x => x.Id != exceptId && string.Equals(x.Name, name, StringComparison.CurrentCultureIgnoreCase));

    private bool TaxNumberExists(string tax, int? exceptId) =>
        _all.Any(x => x.Id != exceptId && x.TaxNumber == tax);

    private async void AddSupplier()
    {
        var editor = new SupplierEditorWindow(NameExists, TaxNumberExists, null, null) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true || editor.CreatedSupplier is null) return;
        var s = editor.CreatedSupplier;
        try
        {
            await ApiMode.Client.PostAsync("api/suppliers", new { name = s.Name, phone = s.Phone, taxNumber = s.TaxNumber, address = s.Address, code = s.Code });
            await LoadRowsAsync();
        }
        catch (Exception ex) { AppDialogs.Error(Window.GetWindow(this), ApiErrors.ToUserMessage(ex), AppLanguage.R("Products_Error")); }
    }

    private async void EditSupplier(SupplierRow row)
    {
        // A detached copy only fills the form; the change itself is sent to the API.
        var draft = new Supplier(row.Name, row.Phone == "—" ? null : row.Phone, row.TaxNumber == "—" ? null : row.TaxNumber);
        draft.SetAddress(row.Address == "—" ? null : row.Address);
        if (row.Code != "—") draft.SetCode(row.Code);

        var editor = new SupplierEditorWindow(NameExists, TaxNumberExists, draft, row.Id) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true || editor.CreatedSupplier is null) return;
        var s = editor.CreatedSupplier;
        try
        {
            await ApiMode.Client.PutAsync($"api/suppliers/{row.Id}", new { name = s.Name, phone = s.Phone, taxNumber = s.TaxNumber, address = s.Address });
            await LoadRowsAsync();
        }
        catch (Exception ex) { AppDialogs.Error(Window.GetWindow(this), ApiErrors.ToUserMessage(ex), AppLanguage.R("Suppliers_CouldNotUpdateSupplier")); }
    }

    private async void ToggleSupplier(SupplierRow row)
    {
        try
        {
            await ApiMode.Client.PostAsync($"api/suppliers/{row.Id}/{(row.IsActive ? "deactivate" : "activate")}");
            await LoadRowsAsync();
        }
        catch (Exception ex) { AppDialogs.Error(Window.GetWindow(this), ApiErrors.ToUserMessage(ex), AppLanguage.R("Products_Error")); }
    }

    private async void DeleteSupplier(SupplierRow row)
    {
        var owner = Window.GetWindow(this);
        if (!AppDialogs.Confirm(owner, UiKit.T($"هل تريد حذف المورد «{row.Name}» نهائيًا؟", $"Delete the supplier \"{row.Name}\" permanently?"),
                AppLanguage.R("Suppliers_DeleteSupplier"), MessageBoxImage.Warning)) return;
        try
        {
            await ApiMode.Client.DeleteAsync($"api/suppliers/{row.Id}");
            await LoadRowsAsync();
        }
        catch (ApiException ex) when (ex.Code == "SupplierInUse")
        {
            // History is kept: offer the deactivation the server suggests.
            if (row.IsActive && AppDialogs.Confirm(owner, ApiErrors.ToUserMessage(ex) + Environment.NewLine + UiKit.T("هل تريد تعطيله بدلًا من حذفه؟", "Deactivate it instead?"),
                    AppLanguage.R("Suppliers_DeleteSupplier")))
                ToggleSupplier(row);
            else if (!row.IsActive)
                AppDialogs.Error(owner, ApiErrors.ToUserMessage(ex), AppLanguage.R("Products_Error"));
        }
        catch (Exception ex) { AppDialogs.Error(owner, ApiErrors.ToUserMessage(ex), AppLanguage.R("Products_Error")); }
    }
}
