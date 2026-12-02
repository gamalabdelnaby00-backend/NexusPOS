using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Create or edit a login account. Creating starts with the employee code: the employee's details are loaded from the database and
/// the account is linked to that employee. The role decides the permissions (the job title only suggests one, and the role list holds
/// only the roles the signed-in user may grant). Editing never touches the password unless a new one is typed.
/// </summary>
public sealed class AccountEditorWindow : Window
{
    private static Api.IAccountGateway Svc => Api.AccountGateways.Current;

    private readonly int? _userId;
    private bool IsEdit => _userId is not null;

    private readonly TextBox _code = NewInput();
    private readonly TextBlock _codeLabel = Label(AppLanguage.R("Shifts_EmployeeCode"));
    private readonly Button _lookup;
    private readonly TextBlock _eCode = new(), _eName = new(), _eEmail = new(), _ePhone = new(), _eJob = new(), _eBranch = new(), _eStatus = new(), _eType = new();
    private readonly Border _infoCard = new() { Visibility = Visibility.Collapsed };
    private readonly Border _accountCard = new() { Visibility = Visibility.Collapsed };

    private readonly TextBox _userName = NewInput();
    private readonly TextBlock _userNameLabel = Label(AppLanguage.R("AccountEditor_Username"));
    private readonly PasswordBox _password = NewPassword();
    private readonly TextBlock _passwordLabel = Label(AppLanguage.R("AccountEditor_Password"));
    private readonly PasswordBox _confirm = NewPassword();
    private readonly TextBlock _confirmLabel = Label(AppLanguage.R("AccountEditor_ConfirmPassword"));
    private readonly ComboBox _role, _status;
    private readonly TextBlock _roleLabel = Label(AppLanguage.R("AccountEditor_RoleDecidesThePermissions"));
    private readonly TextBlock _created = new(), _createdBy = new(), _updated = new(), _updatedBy = new(), _lastLogin = new();

    private readonly TextBlock _banner = new() { Foreground = UiKit.B("#B42318"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    private readonly Button _save;
    private readonly FormValidator _codeForm = new();
    private readonly FormValidator _form = new();

    private List<string> _roleNames = new();
    private AccountEmployeeDetails? _employee;
    private string _lookedUpCode = string.Empty;
    private bool _busy;

    /// <summary>Create a new account.</summary>
    public AccountEditorWindow() : this(null) { }

    /// <summary>Edit the account of <paramref name="userId"/> (null = create).</summary>
    public AccountEditorWindow(int? userId)
    {
        _userId = userId;
        Title = IsEdit ? AppLanguage.R("AccountEditor_EditAccountNexusPOS") : AppLanguage.R("AccountEditor_CreateAccountNexusPOS");
        Width = 760; Height = 860; MinWidth = 640; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _lookup = UiKit.ActionButton("Eye", AppLanguage.R("AccountEditor_LoadEmployee"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        _role = UiKit.Combo(Array.Empty<string>(), 260);
        _status = UiKit.Combo(new[] { AppLanguage.R("AccountEditor_Active"), AppLanguage.R("AccountEditor_Inactive") }, 200);
        _status.SelectedIndex = 0;

        _save = UiKit.PrimaryButton("Save", IsEdit ? AppLanguage.R("AccountEditor_SaveChanges") : AppLanguage.R("AccountEditor_SaveAccount"));
        _save.IsEnabled = false;   // enabled once the employee (create) or the account (edit) is loaded
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        _save.Click += async (_, _) => await SaveAsync();
        cancel.Click += (_, _) => { DialogResult = false; };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(_save); buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = Title.Split('|')[0].Trim(), FontSize = 24, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue });
        root.Children.Add(new TextBlock
        {
            Text = IsEdit
                ? AppLanguage.R("AccountEditor_EditTheLoginRoleAnd")
                : AppLanguage.R("AccountEditor_TypeTheEmployeeCodeTo"),
            FontSize = 13, Foreground = UiKit.Muted, Margin = new Thickness(0, 6, 0, 16), TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(_banner);

        if (!IsEdit) root.Children.Add(BuildCodeSection());
        BuildInfoCard();
        _infoCard.Margin = new Thickness(0, IsEdit ? 0 : 14, 0, 0);
        root.Children.Add(_infoCard);
        BuildAccountCard();
        _accountCard.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_accountCard);
        root.Children.Add(buttons);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        _lookup.Click += async (_, _) => await LookupAsync();
        _code.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await LookupAsync(); } };
        _code.LostKeyboardFocus += async (_, _) => { if (!IsEdit && _code.Text.Trim().Length > 0 && _code.Text.Trim() != _lookedUpCode) await LookupAsync(); };
        _code.TextChanged += (_, _) => { if (_employee is not null && _code.Text.Trim() != _lookedUpCode) ResetEmployee(); };

        Loaded += async (_, _) => { if (IsEdit) await LoadForEditAsync(); else _code.Focus(); };
    }

    // ------------------------------------------------------------------ layout helpers

    private static TextBox NewInput() => new()
    {
        Height = 44, Padding = new Thickness(12, 6, 12, 6), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14.5,
        BorderBrush = UiKit.B("#C9D9EC"), BorderThickness = new Thickness(1), Background = Brushes.White, FlowDirection = FlowDirection.LeftToRight
    };

    private static PasswordBox NewPassword() => new()
    {
        Height = 44, Padding = new Thickness(12, 6, 12, 6), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14.5,
        BorderBrush = UiKit.B("#C9D9EC"), BorderThickness = new Thickness(1), Background = Brushes.White
    };

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Ink, Margin = new Thickness(0, 0, 0, 7)
    };

    private static StackPanel ReadOnly(string label, TextBlock value)
    {
        value.FontSize = 13.5; value.FontWeight = FontWeights.SemiBold; value.Foreground = UiKit.Ink; value.VerticalAlignment = VerticalAlignment.Center;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        var stack = new StackPanel { Margin = new Thickness(0, 0, 10, 10) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = UiKit.Muted, Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(new Border
        {
            Height = 38, Background = UiKit.B("#F3F6FA"), BorderBrush = UiKit.B("#D3DDEA"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 0, 10, 0), Child = value
        });
        return stack;
    }

    private static StackPanel Field(TextBlock label, FrameworkElement input)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 10, 12) };
        stack.Children.Add(label);
        stack.Children.Add(input);
        return stack;
    }

    private static Border Section(string title, UIElement body)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Line, Margin = new Thickness(0, 10, 0, 12) });
        stack.Children.Add(body);
        return UiKit.Card(stack, 18);
    }

    private UIElement BuildCodeSection()
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new StackPanel { Children = { _code } };
        _lookup.Margin = new Thickness(10, 0, 0, 0);
        _lookup.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_lookup, 1);
        row.Children.Add(box); row.Children.Add(_lookup);

        _codeForm.Require(_code, AppLanguage.R("AccountEditor_EnterTheEmployeeCode"), _codeLabel);

        var stack = new StackPanel();
        stack.Children.Add(_codeLabel);
        stack.Children.Add(row);
        return Section(AppLanguage.R("Shifts_Employee"), stack);
    }

    private void BuildInfoCard()
    {
        var grid = new UniformGrid { Columns = 2 };
        grid.Children.Add(ReadOnly(AppLanguage.R("Shifts_EmployeeCode"), _eCode));
        grid.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_EmployeeName"), _eName));
        grid.Children.Add(ReadOnly(AppLanguage.R("Employees_Email"), _eEmail));
        grid.Children.Add(ReadOnly(AppLanguage.R("Employees_Phone"), _ePhone));
        grid.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_JobTitle"), _eJob));
        grid.Children.Add(ReadOnly(AppLanguage.R("Employees_Branch"), _eBranch));
        grid.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_EmployeeStatus"), _eStatus));
        grid.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_EmployeeTypeRole"), _eType));
        _infoCard.Child = Section(AppLanguage.R("Employees_EmployeeDetails"), grid);
    }

    private void BuildAccountCard()
    {
        var stack = new StackPanel();
        var userBox = Field(_userNameLabel, _userName);
        stack.Children.Add(userBox);
        // registered after the field is in its panel, so the message can be shown right under it
        _form.Require(_userName, AppLanguage.R("AccountEditor_TheUsernameIsRequired"), _userNameLabel);

        var passwords = new UniformGrid { Columns = 2 };
        var passStack = Field(_passwordLabel, _password);
        var confirmStack = Field(_confirmLabel, _confirm);
        passwords.Children.Add(passStack); passwords.Children.Add(confirmStack);
        stack.Children.Add(passwords);

        if (!IsEdit)
        {
            _form.Require(_password, AppLanguage.R("AccountEditor_ThePasswordIsRequired"), _passwordLabel);
            _form.Require(_confirm, AppLanguage.R("AccountEditor_ConfirmThePassword"), _confirmLabel);
        }
        else
        {
            // editing: a password is optional and changes only when typed
            _passwordLabel.Text = AppLanguage.R("AccountEditor_NewPasswordOptional");
            _confirmLabel.Text = AppLanguage.R("AccountEditor_ConfirmTheNewPassword");
            _form.Watch(_password).Watch(_confirm);
        }

        var roleStack = Field(_roleLabel, _role);
        _form.Require(_role, AppLanguage.R("AccountText_ChooseARole"), _roleLabel);

        var statusStack = Field(Label(AppLanguage.R("AccountEditor_AccountStatus")), _status);
        var rolesRow = new UniformGrid { Columns = 2 };
        rolesRow.Children.Add(roleStack); rolesRow.Children.Add(statusStack);
        stack.Children.Add(rolesRow);

        var meta = new UniformGrid { Columns = 2 };
        meta.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_AccountCreated"), _created));
        if (IsEdit)
        {
            meta.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_CreatedBy"), _createdBy));
            meta.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_LastModified"), _updated));
            meta.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_ModifiedBy"), _updatedBy));
            meta.Children.Add(ReadOnly(AppLanguage.R("AccountEditor_LastSignIn"), _lastLogin));
        }
        stack.Children.Add(meta);

        _accountCard.Child = Section(AppLanguage.R("AccountEditor_Account"), stack);
    }

    private void ShowBanner(string text)
    {
        _banner.Text = text;
        _banner.Visibility = Visibility.Visible;
    }

    private void FillEmployee(string code, string name, string email, string phone, string job, string branch, bool active)
    {
        _eCode.Text = code; _eName.Text = name;
        _eEmail.Text = string.IsNullOrEmpty(email) ? "-" : email;
        _ePhone.Text = string.IsNullOrEmpty(phone) ? "-" : phone;
        _eJob.Text = string.IsNullOrEmpty(job) ? "-" : job;
        _eBranch.Text = string.IsNullOrEmpty(branch) ? "-" : branch;
        _eStatus.Text = active ? AppLanguage.R("Employees_Active") : AppLanguage.R("Employees_Inactive");
        _infoCard.Visibility = Visibility.Visible;
    }

    private async Task LoadRolesAsync(string? select)
    {
        try { _roleNames = (await Svc.GetAssignableRolesAsync()).Select(r => r.Name).ToList(); }
        catch (UnauthorizedAccessException) { _roleNames = new List<string>(); }

        if (select is not null && !_roleNames.Any(r => string.Equals(r, select, StringComparison.OrdinalIgnoreCase)))
            _roleNames.Add(select);   // an account keeps showing its current role even if the editor could not grant it

        _role.Items.Clear();
        foreach (var name in _roleNames) _role.Items.Add(name);
        _role.SelectedIndex = select is null ? -1 : _roleNames.FindIndex(r => string.Equals(r, select, StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ create: the employee

    private void ResetEmployee()
    {
        _employee = null;
        _lookedUpCode = string.Empty;
        _infoCard.Visibility = Visibility.Collapsed;
        _accountCard.Visibility = Visibility.Collapsed;
        _save.IsEnabled = false;
    }

    private async Task LookupAsync()
    {
        if (_busy || IsEdit) return;
        _banner.Visibility = Visibility.Collapsed;
        string code = _code.Text.Trim();
        if (code.Length == 0) { _codeForm.Validate(); return; }

        try
        {
            _busy = true;
            var employee = await Svc.LookupEmployeeAsync(code);
            _lookedUpCode = code;
            _employee = employee;
            FillEmployee(employee.Code, employee.FullName, employee.Email, employee.Phone, employee.JobTitle, employee.BranchName, employee.IsActive);

            if (!employee.IsActive)
            {
                _accountCard.Visibility = Visibility.Collapsed; _save.IsEnabled = false;
                ShowBanner(AppLanguage.R("AccountEditor_ThisEmployeeIsNotActive"));
                return;
            }
            if (employee.HasAccount)
            {
                _accountCard.Visibility = Visibility.Collapsed; _save.IsEnabled = false;
                ShowBanner(AccountText.Error(new AccountException(AccountException.EmployeeHasAccount, "")));
                return;
            }

            await LoadRolesAsync(null);
            string? suggested = AccountRoleSuggestion.Suggest(employee.JobTitle, _roleNames);
            if (suggested is not null) _role.SelectedIndex = _roleNames.FindIndex(r => r == suggested);   // a suggestion only; the creator confirms or changes it
            _eType.Text = suggested is null ? AppLanguage.R("AccountEditor_NotSetChooseARole") : AppLanguage.T($"{suggested} (مقترح من الوظيفة)", $"{suggested} (suggested from the job title)");

            _created.Text = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
            _accountCard.Visibility = Visibility.Visible;
            _save.IsEnabled = true;
            _userName.Focus();
        }
        catch (Exception ex)
        {
            ResetEmployee();
            ShowBanner(AccountText.Error(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    // ------------------------------------------------------------------ edit: load the account

    private async Task LoadForEditAsync()
    {
        try
        {
            var details = await Svc.GetDetailsAsync(_userId!.Value);
            FillEmployee(details.EmployeeCode, details.EmployeeName, details.Email, details.Phone, details.JobTitle, details.BranchName, true);
            await LoadRolesAsync(string.IsNullOrEmpty(details.RoleName) ? null : details.RoleName);

            _eType.Text = string.IsNullOrEmpty(details.RoleName) ? "-" : details.RoleName;
            _userName.Text = details.UserName;
            _status.SelectedIndex = details.IsActive ? 0 : 1;
            _created.Text = details.CreatedAtUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
            _createdBy.Text = details.CreatedByName;
            _updated.Text = details.UpdatedAtUtc is DateTime u ? u.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-";
            _updatedBy.Text = details.UpdatedByName;
            _lastLogin.Text = details.LastLoginAtUtc is DateTime l ? l.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "-";

            _accountCard.Visibility = Visibility.Visible;
            _save.IsEnabled = true;
            _userName.Focus();
        }
        catch (Exception ex)
        {
            ShowBanner(AccountText.Error(ex));
        }
    }

    // ------------------------------------------------------------------ save

    private async Task SaveAsync()
    {
        if (_busy) return;
        _banner.Visibility = Visibility.Collapsed;
        _form.Clear();

        // the red stars and messages appear only now, for what is missing
        bool complete = _form.Validate();
        if (!complete) return;

        if (_password.Password != _confirm.Password)
        {
            _form.ShowError(_confirm, AccountText.Error(new AccountException(AccountException.PasswordMismatch, "")));
            _confirm.Focus();
            return;
        }

        string role = _roleNames[_role.SelectedIndex];
        bool active = _status.SelectedIndex == 0;

        try
        {
            _busy = true;
            _save.IsEnabled = false;

            if (IsEdit)
            {
                await Svc.UpdateAccountAsync(new UpdateAccountCommand(_userId!.Value, _userName.Text.Trim(), role, active));
                if (_password.Password.Length > 0)
                    await Svc.ResetPasswordAsync(_userId.Value, _password.Password);
            }
            else
            {
                await Svc.CreateAccountAsync(new CreateAccountCommand(_userName.Text.Trim(), _password.Password, _confirm.Password, _employee!.Id, role, active));
            }

            DialogResult = true;
        }
        catch (Exception ex)
        {
            MarkError(ex);
            _save.IsEnabled = true;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Shows a rule of the service under the field it is about; anything else goes to the banner.</summary>
    private void MarkError(Exception ex)
    {
        string message = AccountText.Error(ex);
        if (ex is AccountException account)
        {
            switch (account.Code)
            {
                case AccountException.UserNameInvalid:
                case AccountException.UserNameTaken:
                    _form.ShowError(_userName, message); _userName.Focus(); return;
                case AccountException.WeakPassword:
                    _form.ShowError(_password, message); _password.Focus(); return;
                case AccountException.PasswordMismatch:
                    _form.ShowError(_confirm, message); _confirm.Focus(); return;
                case AccountException.RoleRequired:
                case AccountException.RoleNotAllowed:
                case AccountException.RoleNotFound:
                    _form.ShowError(_role, message); return;
            }
        }
        ShowBanner(message);
    }
}
