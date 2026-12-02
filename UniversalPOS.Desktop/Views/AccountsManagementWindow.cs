using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Login accounts. A button at the top creates an account from an employee code; the table shows every account with its employee,
/// who created it, when it last signed in and changed; each row can be edited, switched on or off, or deleted (a soft delete: the
/// history of the account stays). Every action is decided by <see cref="UserAccountManagementService"/>, which checks the
/// permissions and the rank of the people involved; the buttons only reflect what the signed-in user may do.
/// </summary>
public sealed class AccountsManagementWindow : Window
{
    private static Api.IAccountGateway Svc => Api.AccountGateways.Current;

    private readonly CurrentUserSession _session = App.Services.GetRequiredService<CurrentUserSession>();
    private readonly PermissionChecker _permissions = App.Services.GetRequiredService<PermissionChecker>();
    private readonly bool _canCreate, _canEdit, _canDeactivate;

    private readonly TextBox _search;
    private readonly ComboBox _statusFilter;
    private readonly PagedTable<AccountListRow> _table;
    private readonly TextBlock _message = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private IReadOnlyList<AccountListRow> _all = Array.Empty<AccountListRow>();
    private int _version;

    public AccountsManagementWindow()
    {
        Title = AppLanguage.R("AccountsManagement_LoginAccountsNexusPOS");
        Width = 1380; Height = 820; MinWidth = 1000; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _canCreate = _permissions.HasPermission(PermissionCodes.Users.Create);
        _canEdit = _permissions.HasPermission(PermissionCodes.Users.Edit);
        _canDeactivate = _permissions.HasPermission(PermissionCodes.Users.Deactivate);

        var create = UiKit.PrimaryButton("Plus", AppLanguage.R("AccountsManagement_CreateAccount"));
        create.IsEnabled = _canCreate;
        create.ToolTip = _canCreate ? null : AppLanguage.R("AccountsManagement_YouDoNotHavePermission");
        create.Click += async (_, _) => await CreateAsync();

        _statusFilter = UiKit.Combo(new[] { AppLanguage.R("Shifts_AllStatuses"), AppLanguage.R("Employees_Active"), AppLanguage.R("Employees_Inactive") }, 160);
        _statusFilter.SelectionChanged += (_, _) => ApplyFilter();

        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("AccountsManagement_SearchByCodeNameUsername"), 320);
        _search = searchBox;
        _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadAsync(); };

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _statusFilter.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.Margin = new Thickness(12, 0, 0, 0);
        searchRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_statusFilter, 1); Grid.SetColumn(searchRoot, 2);
        toolbar.Children.Add(create); toolbar.Children.Add(_statusFilter); toolbar.Children.Add(searchRoot);

        var columns = new List<TableColumn<AccountListRow>>
        {
            new(AppLanguage.R("Col_Code"), 0.8, (r, _) => Cell(r.EmployeeCode, bold: true)),
            new(AppLanguage.R("Col_Name"), 1.3, (r, _) => Cell(r.EmployeeName)),
            new(AppLanguage.R("Col_Username"), 1.2, (r, _) => Cell(r.UserName, bold: true)),
            new(AppLanguage.R("Employees_Email"), 1.4, (r, _) => Cell(string.IsNullOrEmpty(r.Email) ? "-" : r.Email)),
            new(AppLanguage.R("AccountEditor_JobTitle"), 0.9, (r, _) => Cell(string.IsNullOrEmpty(r.JobTitle) ? "-" : r.JobTitle)),
            new(AppLanguage.R("Employees_Branch"), 0.8, (r, _) => Cell(string.IsNullOrEmpty(r.BranchName) ? "-" : r.BranchName)),
            new(AppLanguage.R("Col_CreationDate"), 1.2, (r, _) => Cell(r.CreatedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm"))),
            new(AppLanguage.R("Col_Permission"), 1.1, (r, _) => Cell(string.IsNullOrEmpty(r.Roles) ? "-" : r.Roles)),
            new(AppLanguage.R("AccountEditor_CreatedBy"), 1.0, (r, _) => Cell(r.CreatedByName)),
            new(AppLanguage.R("AccountEditor_LastSignIn"), 1.1, (r, _) => Cell(r.LastLoginAtUtc is DateTime l ? l.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-")),
            new(AppLanguage.R("Employees_Status"), 0.8, (r, _) => UiKit.Chip(r.IsActive ? AppLanguage.R("Employees_Active") : AppLanguage.R("Employees_Inactive"), r.IsActive ? "green" : "gray")),
            new(AppLanguage.R("AccountEditor_LastModified"), 1.1, (r, _) => Cell(r.UpdatedAtUtc is DateTime u ? u.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-")),
            new(AppLanguage.R("Employees_Actions"), 1.1, (r, _) => ActionsCell(r)),
        };
        _table = new PagedTable<AccountListRow>(columns, AppLanguage.R("AccountsManagement_Accounts"), AppLanguage.R("AccountsManagement_NoMatchingAccounts"));

        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(UiKit.PageTitle("Account", AppLanguage.R("AccountsManagement_LoginAccounts")));
        stack.Children.Add(_message);
        stack.Children.Add(UiKit.Card(new StackPanel { Children = { toolbar, _table } }, 18));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };

        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _debounce.Stop();
    }

    // ------------------------------------------------------------------ table

    private static TextBlock Cell(string text, bool bold = false)
    {
        var block = UiKit.Text(text, 12, UiKit.Ink, bold ? FontWeights.SemiBold : FontWeights.Normal);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextAlignment = TextAlignment.Center;
        return block;
    }

    private FrameworkElement ActionsCell(AccountListRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        bool own = row.Id == _session.UserId;

        if (_canEdit)
        {
            var edit = UiKit.IconButton("Edit", UiKit.B("#FDE9C8"), UiKit.B("#C27A0C"), AppLanguage.R("AccountsManagement_EditAccount"));
            edit.Click += async (_, _) => await EditAsync(row);
            panel.Children.Add(edit);
        }

        if (_canEdit)
        {
            var access = UiKit.IconButton("Shield", UiKit.B("#E4DDF8"), UiKit.B("#6B46C1"), AppLanguage.R("AccountsManagement_PersonalPermissions"));
            access.IsEnabled = !own;     // nobody changes his own permissions
            access.Click += (_, _) => OpenAccess(row);
            panel.Children.Add(access);
        }

        if (_canEdit && (row.IsActive ? _canDeactivate : true))
        {
            var toggle = row.IsActive
                ? UiKit.IconButton("Cancel", UiKit.B("#FFF0E1"), UiKit.B("#C47A20"), AppLanguage.R("AccountsManagement_DeactivateAccount"))
                : UiKit.IconButton("Check", UiKit.B("#D7F0DE"), UiKit.B("#2B7A43"), AppLanguage.R("AccountsManagement_ActivateAccount"));
            toggle.IsEnabled = !own;     // nobody switches off his own account
            toggle.Click += async (_, _) => await ToggleAsync(row);
            panel.Children.Add(toggle);
        }

        if (_canDeactivate)
        {
            var delete = UiKit.IconButton("Delete", UiKit.B("#FBDADA"), UiKit.B("#C23B3B"), AppLanguage.R("AccountsManagement_DeleteAccount"));
            delete.IsEnabled = !own;
            delete.Click += async (_, _) => await DeleteAsync(row);
            panel.Children.Add(delete);
        }

        if (panel.Children.Count == 0) panel.Children.Add(UiKit.Text("-"));
        return panel;
    }

    // ------------------------------------------------------------------ loading

    private void ShowMessage(string text, bool error)
    {
        _message.Text = text;
        _message.Foreground = UiKit.B(error ? "#B42318" : "#19734A");
        _message.Visibility = Visibility.Visible;
    }

    private async Task LoadAsync()
    {
        int version = ++_version;
        try
        {
            var rows = await Svc.ListAsync(_search.Text);
            if (version != _version) return;
            _all = rows;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _table.SetItems(Array.Empty<AccountListRow>());
            ShowMessage(AccountText.Error(ex), true);
        }
    }

    private void ApplyFilter()
    {
        if (_table is null) return;
        var rows = _statusFilter.SelectedIndex switch
        {
            1 => _all.Where(r => r.IsActive),
            2 => _all.Where(r => !r.IsActive),
            _ => _all
        };
        _table.SetItems(rows.ToList());
    }

    // ------------------------------------------------------------------ actions

    private async Task CreateAsync()
    {
        var dialog = new AccountEditorWindow { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await LoadAsync();                       // the new account appears at once, no restart needed
            ShowMessage(AppLanguage.R("AccountsManagement_TheAccountWasCreated"), false);
        }
    }

    private void OpenAccess(AccountListRow row)
    {

        var dialog = new PermissionOverridesWindow(row.Id, row.UserName) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Changed)
            ShowMessage(AppLanguage.T($"تم تعديل الصلاحيات الفردية للحساب «{row.UserName}».", $"The personal permissions of '{row.UserName}' were changed."), false);
    }

    private async Task EditAsync(AccountListRow row)
    {
        var dialog = new AccountEditorWindow(row.Id) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            await LoadAsync();
            ShowMessage(AppLanguage.T($"تم حفظ تعديلات الحساب «{row.UserName}».", $"The account '{row.UserName}' was updated."), false);
        }
    }

    private async Task ToggleAsync(AccountListRow row)
    {
        string action = row.IsActive ? AppLanguage.R("Products_Deactivate") : AppLanguage.R("Products_Activate");
        if (!AppDialogs.Confirm(this, AppLanguage.T($"هل تريد {action} الحساب «{row.UserName}»؟", $"Do you want to {action} the account '{row.UserName}'?"),
                AppLanguage.R("Suppliers_ConfirmAction"), MessageBoxImage.Warning)) return;

        try
        {
            var details = await Svc.GetDetailsAsync(row.Id);
            await Svc.UpdateAccountAsync(new UpdateAccountCommand(row.Id, details.UserName, details.RoleName, !row.IsActive));
            await LoadAsync();
            ShowMessage(row.IsActive ? AppLanguage.R("AccountsManagement_TheAccountWasDeactivatedThe")
                                     : AppLanguage.R("AccountsManagement_TheAccountWasActivated"), false);
        }
        catch (Exception ex)
        {
            ShowMessage(AccountText.Error(ex), true);
        }
    }

    private async Task DeleteAsync(AccountListRow row)
    {
        if (!AppDialogs.Confirm(this,
                AppLanguage.T($"هل تريد حذف الحساب «{row.UserName}»؟\nسيُعطَّل ويُخفى من القائمة، وتبقى كل عملياته السابقة (فواتير، ورديات، حركات مخزون).",
                    $"Delete the account '{row.UserName}'?\nIt will be switched off and hidden; everything it did (invoices, shifts, stock movements) is kept."),
                AppLanguage.R("Suppliers_ConfirmDeletion"), MessageBoxImage.Warning)) return;

        try
        {
            await Svc.DeleteAccountAsync(row.Id);
            await LoadAsync();
            ShowMessage(AppLanguage.R("AccountsManagement_TheAccountWasDeletedIts"), false);
        }
        catch (Exception ex)
        {
            ShowMessage(AccountText.Error(ex), true);
        }
    }
}
