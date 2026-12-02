using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UniversalPOS.Application.SalesReturns;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// A supervisor approves, with his own name and password, something the signed-in cashier may not do alone. The cashier stays signed
/// in; the credentials are sent with that one operation, checked by the server, and never kept.
/// </summary>
public sealed class SupervisorApprovalDialog : Window
{
    private readonly TextBox _user = new();
    private readonly PasswordBox _password = new();
    private readonly TextBlock _userLabel = new(), _passwordLabel = new();
    private readonly FormValidator _form = new();

    /// <summary>The supervisor's login when the dialog was confirmed.</summary>
    public SupervisorCredentials? Credentials { get; private set; }

    /// <param name="reason">What needs the approval, in the user's language.</param>
    /// <param name="error">A previous attempt that failed (wrong name or password), shown on top.</param>
    public SupervisorApprovalDialog(string reason, string? error = null)
    {
        Title = AppLanguage.R("SupervisorApproval_SupervisorApprovalNexusPOS");
        Width = 520; SizeToContent = SizeToContent.Height; MinHeight = 340;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        _userLabel.Text = AppLanguage.R("SupervisorApproval_SupervisorUsername");
        _passwordLabel.Text = AppLanguage.R("SupervisorApproval_SupervisorPassword");
        foreach (var label in new[] { _userLabel, _passwordLabel })
        {
            label.FontSize = 13; label.FontWeight = FontWeights.SemiBold; label.Foreground = UiKit.Ink; label.Margin = new Thickness(0, 0, 0, 7);
        }

        _user.Height = 44; _user.Padding = new Thickness(12, 6, 12, 6); _user.FontSize = 14.5; _user.VerticalContentAlignment = VerticalAlignment.Center;
        _user.BorderBrush = UiKit.B("#C9D9EC"); _user.BorderThickness = new Thickness(1); _user.Background = Brushes.White; _user.FlowDirection = FlowDirection.LeftToRight;
        _password.Height = 44; _password.Padding = new Thickness(12, 6, 12, 6); _password.FontSize = 14.5; _password.VerticalContentAlignment = VerticalAlignment.Center;
        _password.BorderBrush = UiKit.B("#C9D9EC"); _password.BorderThickness = new Thickness(1); _password.Background = Brushes.White;

        var userStack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        userStack.Children.Add(_userLabel); userStack.Children.Add(_user);
        var passwordStack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        passwordStack.Children.Add(_passwordLabel); passwordStack.Children.Add(_password);
        _form.Require(_user, AppLanguage.R("SupervisorApproval_EnterTheSupervisorSUsername"), _userLabel);
        _form.Require(_password, AppLanguage.R("SupervisorApproval_EnterTheSupervisorSPassword"), _passwordLabel);

        var approve = UiKit.PrimaryButton("Check", AppLanguage.R("SupervisorApproval_Approve"));
        var cancel = UiKit.ActionButton("Cancel", AppLanguage.R("AccountEditor_Cancel"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        approve.Click += (_, _) => Confirm();
        cancel.Click += (_, _) => { DialogResult = false; };
        _password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Confirm(); } };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(approve); buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = AppLanguage.R("SupervisorApproval_SupervisorApproval"), FontSize = 22, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue });
        root.Children.Add(new TextBlock { Text = reason, FontSize = 13.5, Foreground = UiKit.Ink, Margin = new Thickness(0, 8, 0, 14), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(error))
            root.Children.Add(new TextBlock { Text = error, Foreground = UiKit.B("#B42318"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap });
        root.Children.Add(userStack);
        root.Children.Add(passwordStack);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => _user.Focus();
    }

    private void Confirm()
    {
        _form.Clear();
        if (!_form.Validate()) return;
        Credentials = new SupervisorCredentials(_user.Text.Trim(), _password.Password);
        DialogResult = true;
    }
}
