using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Login accounts: list, search, create (linked to an employee with a role), activate / deactivate, change role and
/// reset the password. Every action goes through <see cref="UserAccountManagementService"/>, which checks the permissions
/// and the role hierarchy and writes the audit log; the buttons only reflect what the signed-in user may do.
/// </summary>
public partial class UserAccountsWindow : Window
{
    private sealed record AccountItem(int Id, string UserName, string DisplayName, string Employee, string Roles, string Status, string LastLogin, bool IsActive);

    private readonly UserAccountManagementService _service;
    private readonly PermissionChecker _permissions;
    // the service keeps one database context, so two requests must never run at the same time
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _loadVersion;
    private bool _canCreate;

    public UserAccountsWindow(UserAccountManagementService service, PermissionChecker permissions)
    {
        InitializeComponent();
        FlowDirection = AppLanguage.Direction;

        _service = service ?? throw new ArgumentNullException(nameof(service));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));

        EmployeeCombo.SelectedValuePath = "Id";
        RoleCombo.SelectedValuePath = "Name";

        CreateButton.Click += async (_, _) => await CreateAccountAsync();
        ToggleButton.Click += async (_, _) => await ToggleAccountAsync();
        ChangeRoleButton.Click += async (_, _) => await ChangeRoleAsync();
        ResetPasswordButton.Click += async (_, _) => await ResetPasswordAsync();
        SearchInput.TextChanged += async (_, _) => await LoadAccountsAsync();

        ApplyPermissions();
        Loaded += async (_, _) => await InitializeAsync();
    }

    private static string T(string arabic, string english) => AppLanguage.T(arabic, english);

    private void ApplyPermissions()
    {
        _canCreate = _permissions.HasPermission(PermissionCodes.Users.Create);
        bool canEdit = _permissions.HasPermission(PermissionCodes.Users.Edit);
        bool canDeactivate = _permissions.HasPermission(PermissionCodes.Users.Deactivate);
        bool canReset = _permissions.HasPermission(PermissionCodes.Users.ResetPassword);

        foreach (var control in new UIElement[] { UsernameInput, PasswordInput, EmployeeCombo, CreateButton })
            control.IsEnabled = _canCreate;
        RoleCombo.IsEnabled = _canCreate || canEdit;
        ToggleButton.IsEnabled = canEdit || canDeactivate;
        ChangeRoleButton.IsEnabled = canEdit;
        ResetPasswordButton.IsEnabled = canReset;
    }

    private static string Describe(Exception ex)
    {
        // the service explains hierarchy and validation problems in Arabic; show them in the user's language
        if (ex is UnauthorizedAccessException && ex.Message.Any(c => c >= '\u0600' && c <= '\u06FF'))
            return ServiceMessages.Localize(ex.Message, AppLanguage.IsArabic);
        return ErrorMessageMapper.ToUserMessage(ex);
    }

    private async Task RunAsync(Func<Task> action)
    {
        await _gate.WaitAsync();
        try { await action(); }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ loading

    private async Task InitializeAsync()
    {
        try
        {
            await RunAsync(async () =>
            {
                try { RoleCombo.ItemsSource = await _service.GetAssignableRolesAsync(); } catch (UnauthorizedAccessException) { RoleCombo.ItemsSource = null; }
                await ReloadEmployeesAsync();
            });
            await LoadAccountsAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(AppLanguage.R("UserAccounts_CouldNotLoadAccounts") + Describe(ex), true);
        }
    }

    private async Task ReloadEmployeesAsync()
    {
        if (!_canCreate) { EmployeeCombo.ItemsSource = null; return; }
        EmployeeCombo.ItemsSource = await _service.GetAvailableEmployeesAsync();
    }

    private async Task LoadAccountsAsync()
    {
        int version = ++_loadVersion;
        try
        {
            int? selectedId = (AccountsGrid.SelectedItem as AccountItem)?.Id;
            string? query = SearchInput.Text;
            await RunAsync(async () =>
            {
                if (version != _loadVersion) return;   // a newer search is already queued
                var rows = await _service.SearchAsync(query);
                var items = rows.Select(r => new AccountItem(
                    r.Id, r.UserName, r.DisplayName, r.EmployeeName, r.Roles,
                    r.IsActive ? AppLanguage.R("Employees_Active") : AppLanguage.R("UserAccounts_Inactive"),
                    r.LastLoginAtUtc?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "-",
                    r.IsActive)).ToList();

                AccountsGrid.ItemsSource = items;
                AccountsGrid.SelectedItem = items.FirstOrDefault(i => i.Id == selectedId);
                AccountCountText.Text = T($"{items.Count:N0} حساب", $"{items.Count:N0} accounts");
            });
        }
        catch (Exception ex)
        {
            ShowStatus(AppLanguage.R("UserAccounts_CouldNotLoadAccounts") + Describe(ex), true);
        }
    }

    // ------------------------------------------------------------------ actions

    private async Task CreateAccountAsync()
    {
        string userName = UsernameInput.Text.Trim();
        if (userName.Length == 0) { ShowStatus(AppLanguage.R("UserAccounts_EnterTheUsernameFirst"), true); UsernameInput.Focus(); return; }
        if (string.IsNullOrWhiteSpace(PasswordInput.Password)) { ShowStatus(AppLanguage.R("UserAccounts_EnterThePasswordFirst"), true); PasswordInput.Focus(); return; }
        if (EmployeeCombo.SelectedValue is not int employeeId) { ShowStatus(AppLanguage.R("UserAccounts_ChooseTheEmployeeLinkedTo"), true); EmployeeCombo.Focus(); return; }
        if (RoleCombo.SelectedValue is not string role) { ShowStatus(AppLanguage.R("UserAccounts_ChooseTheUserSRole"), true); RoleCombo.Focus(); return; }

        try
        {
            CreateButton.IsEnabled = false;
            await RunAsync(() => _service.CreateAsync(userName, PasswordInput.Password, employeeId, role));
            UsernameInput.Clear(); PasswordInput.Clear(); EmployeeCombo.SelectedIndex = -1;
            await RunAsync(ReloadEmployeesAsync);
            await LoadAccountsAsync();
            ShowStatus(T($"تم إنشاء الحساب «{userName}» بنجاح.", $"Account '{userName}' was created."));
        }
        catch (Exception ex)
        {
            ShowStatus(AppLanguage.R("UserAccounts_CouldNotCreateTheAccount") + Describe(ex), true);
        }
        finally
        {
            CreateButton.IsEnabled = _canCreate;
        }
    }

    private AccountItem? RequireSelection()
    {
        if (AccountsGrid.SelectedItem is AccountItem item) return item;
        ShowStatus(AppLanguage.R("UserAccounts_SelectAnAccountFirst"), true);
        return null;
    }

    private async Task ToggleAccountAsync()
    {
        if (RequireSelection() is not { } account) return;
        string action = account.IsActive ? AppLanguage.R("Products_Deactivate") : AppLanguage.R("Products_Activate");
        if (!AppDialogs.Confirm(this, T($"هل تريد {action} الحساب «{account.UserName}»؟", $"Do you want to {action} the account '{account.UserName}'?"),
                AppLanguage.R("Suppliers_ConfirmAction"), MessageBoxImage.Warning)) return;

        try
        {
            await RunAsync(() => _service.SetActiveAsync(account.Id, !account.IsActive));
            await LoadAccountsAsync();
            ShowStatus(account.IsActive ? AppLanguage.R("UserAccounts_TheAccountWasDeactivated") : AppLanguage.R("AccountsManagement_TheAccountWasActivated"));
        }
        catch (Exception ex)
        {
            ShowStatus(AppLanguage.R("UserAccounts_CouldNotChangeTheAccount") + Describe(ex), true);
        }
    }

    private async Task ChangeRoleAsync()
    {
        if (RequireSelection() is not { } account) return;
        if (RoleCombo.SelectedValue is not string role) { ShowStatus(AppLanguage.R("UserAccounts_ChooseTheNewRole"), true); RoleCombo.Focus(); return; }
        if (!AppDialogs.Confirm(this, T($"هل تريد تغيير دور الحساب «{account.UserName}» إلى «{role}»؟", $"Change the role of '{account.UserName}' to '{role}'?"),
                AppLanguage.R("UserAccounts_ConfirmRoleChange"), MessageBoxImage.Warning)) return;

        try
        {
            await RunAsync(() => _service.ChangeRoleAsync(account.Id, role));
            await LoadAccountsAsync();
            ShowStatus(AppLanguage.R("UserAccounts_TheRoleWasChanged"));
        }
        catch (Exception ex)
        {
            ShowStatus(AppLanguage.R("UserAccounts_CouldNotChangeTheRole") + Describe(ex), true);
        }
    }

    private async Task ResetPasswordAsync()
    {
        if (RequireSelection() is not { } account) return;
        string newPassword = PasswordInput.Password;
        if (string.IsNullOrWhiteSpace(newPassword))
        {
            ShowStatus(AppLanguage.R("UserAccounts_TypeTheNewPasswordAt"), true);
            PasswordInput.Focus();
            return;
        }

        if (!AppDialogs.Confirm(this, T($"هل تريد تعيين كلمة مرور جديدة للحساب «{account.UserName}»؟", $"Set a new password for the account '{account.UserName}'?"),
                AppLanguage.R("UserAccounts_ConfirmReset"), MessageBoxImage.Warning)) return;

        try
        {
            await RunAsync(() => _service.ResetPasswordAsync(account.Id, newPassword));
            PasswordInput.Clear();
            ShowStatus(T($"تمت إعادة تعيين كلمة المرور للحساب «{account.UserName}».", $"The password of '{account.UserName}' was reset."));
        }
        catch (Exception ex)
        {
            ShowStatus(AppLanguage.R("UserAccounts_CouldNotResetThePassword") + Describe(ex), true);
        }
    }

    private void ShowStatus(string message, bool isError = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = UiKit.B(isError ? "#B42318" : "#19734A");
        if (StatusText.Parent is System.Windows.Controls.Border border)
            border.Background = UiKit.B(isError ? "#FDECEA" : "#EAF7F0");
        StatusText.Visibility = Visibility.Visible;
    }
}
