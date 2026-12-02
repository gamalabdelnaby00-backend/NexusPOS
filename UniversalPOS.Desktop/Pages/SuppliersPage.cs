using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;
using UniversalPOS.Desktop.Views;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Supplier directory using the shared NexusPOS UI kit and real database records.</summary>
public sealed class SuppliersPage : UserControl
{
    private sealed record SupplierRow(int Id, string Code, string Name, string Phone, string TaxNumber, string Address, bool IsActive);
    private readonly AppDbContext _db;
    private readonly bool _canCreate, _canEdit, _canDeactivate;
    private readonly TextBox _search;
    private readonly ComboBox _status;
    private readonly PagedTable<SupplierRow> _table;
    private readonly TextBlock _totalValue, _activeValue, _inactiveValue;
    private IReadOnlyList<SupplierRow> _all = Array.Empty<SupplierRow>();

    public SuppliersPage(AppDbContext db, bool canCreate, bool canEdit, bool canDeactivate)
    {
        _db = db; _canCreate = canCreate; _canEdit = canEdit; _canDeactivate = canDeactivate;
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

        _totalValue = new TextBlock(); _activeValue = new TextBlock(); _inactiveValue = new TextBlock();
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
        Loaded += (_, _) => LoadRows();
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
            edit.Click += (_, _) => EditSupplier(row.Id);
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

    private void LoadRows()
    {
        try
        {
            var rows = _db.Suppliers.AsNoTracking().OrderBy(x => x.Name).Select(x => new SupplierRow(x.Id, x.Code ?? "—", x.Name, x.Phone ?? "—", x.TaxNumber ?? "—", x.Address ?? "—", x.IsActive)).ToList();
            _all = rows;
            _totalValue.Text = rows.Count.ToString("N0"); _activeValue.Text = rows.Count(x => x.IsActive).ToString("N0"); _inactiveValue.Text = rows.Count(x => !x.IsActive).ToString("N0");
            ApplyFilter();
        }
        catch (Exception ex) { _table.SetItems(Array.Empty<SupplierRow>()); AppDialogs.Error(Window.GetWindow(this), ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Suppliers_CouldNotLoadSuppliers")); }
    }

    private void ApplyFilter()
    {
        if (_table is null || _all is null) return;
        var term = _search.Text.Trim(); var status = _status.SelectedIndex;
        _table.SetItems(_all.Where(s => (status == 0 || status == 1 && s.IsActive || status == 2 && !s.IsActive) && (term.Length == 0 || s.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.Phone.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.TaxNumber.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList());
    }

    private async void AddSupplier()
    {
        var editor = new SupplierEditorWindow(_db) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true || editor.CreatedSupplier is null) return;
        try
        {
            await CatalogFactory.SuppliersFor(_db).AddSupplierAsync(editor.CreatedSupplier);   // permission, code and audit entry are the service's job
            LoadRows();
        }
        catch (UnauthorizedAccessException ex) { _db.ChangeTracker.Clear(); AppDialogs.Error(Window.GetWindow(this), CatalogFactory.ToUserMessage(ex), AppLanguage.R("Products_Error")); }
        catch (DbUpdateException ex) { _db.ChangeTracker.Clear(); AppDialogs.Error(Window.GetWindow(this), AppLanguage.R("Suppliers_CouldNotSaveSupplierCheck") + Environment.NewLine + ex.GetBaseException().Message, AppLanguage.R("Products_Error")); }
        catch (Exception ex) { AppDialogs.Error(Window.GetWindow(this), ErrorMessageMapper.ToUserMessage(ex), AppLanguage.R("Products_Error")); }
    }

    private async void EditSupplier(int id)
    {
        var supplier = _db.Suppliers.FirstOrDefault(x => x.Id == id); if (supplier is null) { LoadRows(); return; }
        var editor = new SupplierEditorWindow(_db, supplier) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;
        try { await CatalogFactory.SuppliersFor(_db).SaveSupplierChangesAsync(id); LoadRows(); }
        catch (Exception ex) { _db.ChangeTracker.Clear(); AppDialogs.Error(Window.GetWindow(this), CatalogFactory.ToUserMessage(ex), AppLanguage.R("Suppliers_CouldNotUpdateSupplier")); }
    }

    private async void ToggleSupplier(SupplierRow row)
    {
        var action = row.IsActive ? AppLanguage.R("Products_Deactivate") : AppLanguage.R("Products_Activate");
        if (!AppDialogs.Confirm(Window.GetWindow(this), UiKit.T($"هل تريد {action} المورد «{row.Name}»؟", $"Do you want to {action} supplier '{row.Name}'?"),
                AppLanguage.R("Suppliers_ConfirmAction"), MessageBoxImage.Warning)) return;
        try { await CatalogFactory.SuppliersFor(_db).SetSupplierActiveAsync(row.Id, !row.IsActive); LoadRows(); }
        catch (Exception ex) { AppDialogs.Error(Window.GetWindow(this), CatalogFactory.ToUserMessage(ex), AppLanguage.R("Products_Error")); }
    }

    /// <summary>
    /// Deletes a supplier that nothing refers to. A supplier that has purchase orders or is the preferred supplier of a product
    /// keeps that history, so it cannot be deleted; the user is offered to deactivate it instead.
    /// </summary>
    private async void DeleteSupplier(SupplierRow row)
    {
        var owner = Window.GetWindow(this);
        try
        {
            var supplier = _db.Suppliers.FirstOrDefault(x => x.Id == row.Id);
            if (supplier is null) { LoadRows(); return; }

            bool inUse = _db.Purchases.AsNoTracking().Any(p => p.SupplierId == row.Id)
                      || _db.Products.AsNoTracking().Any(p => p.PreferredSupplierId == row.Id);

            if (inUse)
            {
                if (!supplier.IsActive)
                {
                    AppDialogs.Info(owner, UiKit.T($"لا يمكن حذف المورد «{row.Name}» لأنه مرتبط بطلبات شراء أو بمنتجات. وهو معطّل بالفعل.",
                        $"Supplier '{row.Name}' cannot be deleted because purchase orders or products refer to it. It is already inactive."), AppLanguage.R("Suppliers_CannotDelete"));
                    return;
                }

                if (AppDialogs.Confirm(owner, UiKit.T($"لا يمكن حذف المورد «{row.Name}» لأنه مرتبط بطلبات شراء أو بمنتجات، حفاظًا على سجلاتها.\n\nهل تريد تعطيله بدلًا من حذفه؟",
                        $"Supplier '{row.Name}' cannot be deleted because purchase orders or products refer to it, and that history must be kept.\n\nDeactivate it instead?"),
                        AppLanguage.R("Suppliers_CannotDelete"), MessageBoxImage.Warning))
                {
                    await CatalogFactory.SuppliersFor(_db).SetSupplierActiveAsync(row.Id, false);
                    LoadRows();
                }
                return;
            }

            if (!AppDialogs.Confirm(owner, UiKit.T($"هل تريد حذف المورد «{row.Name}» نهائيًا؟\nلا يمكن التراجع عن هذه العملية.",
                    $"Delete supplier '{row.Name}' permanently?\nThis cannot be undone."), AppLanguage.R("Suppliers_ConfirmDeletion"), MessageBoxImage.Warning)) return;

            await CatalogFactory.SuppliersFor(_db).DeleteSupplierAsync(row.Id);
            LoadRows();
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            AppDialogs.Warning(owner, AppLanguage.R("Suppliers_TheSupplierCannotBeDeleted"), AppLanguage.R("Suppliers_CannotDelete"));
            LoadRows();
        }
        catch (Exception ex)
        {
            AppDialogs.Error(owner, CatalogFactory.ToUserMessage(ex), AppLanguage.R("Products_Error"));
        }
    }
}
