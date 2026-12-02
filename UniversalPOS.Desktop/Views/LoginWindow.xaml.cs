using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Desktop.Startup;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Desktop.Views;

public partial class LoginWindow : Window
{
    private sealed record LoginPreferences(string UserName);

    private static readonly string PreferencesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "login-preferences.json");

    private readonly LoginService _loginService;
    private readonly CurrentUserSession _session;
    private readonly System.ComponentModel.PropertyChangedEventHandler _languageChanged;
    private bool _isLoggingIn;
    private bool _syncingPassword;

    public LoginWindow(
        LoginService loginService,
        CurrentUserSession session)
    {
        InitializeComponent();

        _loginService = loginService;
        _session = session;

        // Make the culture match the saved language before anything is drawn, so the first paint is already correct.
        LocalizationManager.Current.SetLanguage(AppearanceManager.Current.Language);

        ApplyTexts();
        _languageChanged = (_, _) => ApplyTexts();
        LocalizationManager.Current.PropertyChanged += _languageChanged;
        Closed += (_, _) => LocalizationManager.Current.PropertyChanged -= _languageChanged;

        bool remembered = LoadRememberedUser();

        Loaded += (_, _) =>
        {
            AppearanceManager.Current.ApplyToOpenWindows();
            if (remembered) PasswordInput.Focus();
            else UserNameTextBox.Focus();
        };
    }

    // The saved preference is the source of truth for the language (the thread culture follows it).
    private static bool IsArabic => AppLanguage.IsArabic;

    private static string T(string arabic, string english) => IsArabic ? arabic : english;

    private void ApplyTexts()
    {
        Title = AppLanguage.R("Login_NexusPOSSignIn");
        WelcomeText.Text = AppLanguage.R("Login_WelcomeBackToNexusPOS");
        UserNameHint.Text = AppLanguage.R("Login_UsernameOrEmail");
        PasswordHint.Text = AppLanguage.R("AccountEditor_Password");
        RememberCheckBox.Content = AppLanguage.R("Login_RememberMe");
        ForgotPasswordText.Text = AppLanguage.R("Login_ForgotYourPassword");
        TaglineText.Text = AppLanguage.R("Login_SmartManagementForMoreSales");
        TogglePasswordButton.ToolTip = AppLanguage.R("Login_ShowHidePassword");
        if (!_isLoggingIn) LoginButton.Content = AppLanguage.R("Main_SignIn");

        // Only the card and the language menu follow the reading direction; the frame around them stays fixed.
        var direction = IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        LoginCard.FlowDirection = direction;
        LanguageMenu.FlowDirection = direction;

        LanguageNameText.Text = IsArabic ? "العربية" : "English";
        ArabicCheck.Visibility = IsArabic ? Visibility.Visible : Visibility.Hidden;
        EnglishCheck.Visibility = IsArabic ? Visibility.Hidden : Visibility.Visible;
    }

    // ------------------------------------------------------------------ language

    private void LanguageButton_Click(object sender, RoutedEventArgs e) =>
        LanguagePopup.IsOpen = !LanguagePopup.IsOpen;

    private void LanguageOption_Click(object sender, RoutedEventArgs e)
    {
        LanguagePopup.IsOpen = false;

        if (sender is Button button && button.Tag is string languageCode)
            AppearanceManager.Current.SetLanguage(languageCode);
    }

    // ------------------------------------------------------------------ fields

    private string GetPassword() =>
        PasswordVisibleBox.Visibility == Visibility.Visible ? PasswordVisibleBox.Text : PasswordInput.Password;

    private void ClearPassword()
    {
        _syncingPassword = true;
        PasswordInput.Clear();
        PasswordVisibleBox.Clear();
        _syncingPassword = false;
        PasswordHint.Visibility = Visibility.Visible;
    }

    private void UserNameTextBox_TextChanged(object sender, TextChangedEventArgs e) =>
        UserNameHint.Visibility = string.IsNullOrEmpty(UserNameTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword) return;
        PasswordHint.Visibility = string.IsNullOrEmpty(GetPassword()) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PasswordVisibleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingPassword) return;
        PasswordHint.Visibility = string.IsNullOrEmpty(GetPassword()) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TogglePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        _syncingPassword = true;
        try
        {
            if (PasswordVisibleBox.Visibility != Visibility.Visible)
            {
                PasswordVisibleBox.Text = PasswordInput.Password;
                PasswordVisibleBox.Visibility = Visibility.Visible;
                PasswordInput.Visibility = Visibility.Collapsed;
                EyeIcon.Data = (Geometry)FindResource("LIcon.Eye");
                PasswordVisibleBox.Focus();
                PasswordVisibleBox.CaretIndex = PasswordVisibleBox.Text.Length;
            }
            else
            {
                PasswordInput.Password = PasswordVisibleBox.Text;
                PasswordVisibleBox.Visibility = Visibility.Collapsed;
                PasswordInput.Visibility = Visibility.Visible;
                EyeIcon.Data = (Geometry)FindResource("LIcon.EyeOff");
                PasswordInput.Focus();
            }
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void ForgotPassword_Click(object sender, MouseButtonEventArgs e)
    {
        // There is no self-service reset: passwords are changed by an administrator.
        MessageBox.Show(
            AppLanguage.R("Login_ToResetYourPasswordPlease"),
            AppLanguage.R("Login_ForgotYourPassword"),
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ------------------------------------------------------------------ remember me (user name only, never the password)

    private bool LoadRememberedUser()
    {
        try
        {
            if (!File.Exists(PreferencesPath)) return false;

            var preferences = JsonSerializer.Deserialize<LoginPreferences>(File.ReadAllText(PreferencesPath));
            if (preferences is null || string.IsNullOrWhiteSpace(preferences.UserName)) return false;

            UserNameTextBox.Text = preferences.UserName;
            RememberCheckBox.IsChecked = true;
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Could not read the saved login preferences: {0}", ex.Message);
            return false;
        }
    }

    private void SaveOrClearRememberedUser(string userName)
    {
        try
        {
            if (RememberCheckBox.IsChecked == true)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
                File.WriteAllText(PreferencesPath, JsonSerializer.Serialize(new LoginPreferences(userName)));
            }
            else if (File.Exists(PreferencesPath))
            {
                File.Delete(PreferencesPath);
            }
        }
        catch (Exception ex)
        {
            // Failing to remember the user must never block the sign-in.
            Trace.TraceWarning("Could not save the login preferences: {0}", ex.Message);
        }
    }

    // ------------------------------------------------------------------ sign in

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoggingIn)
            return;

        ClearError();

        string typedUserName = UserNameTextBox.Text.Trim();
        string password = GetPassword();

        if (string.IsNullOrWhiteSpace(typedUserName))
        {
            ShowError("من فضلك أدخل اسم المستخدم أو البريد الإلكتروني.", "Please enter your username or email.");
            UserNameTextBox.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            ShowError("من فضلك أدخل كلمة المرور.", "Please enter your password.");
            if (PasswordVisibleBox.Visibility == Visibility.Visible) PasswordVisibleBox.Focus();
            else PasswordInput.Focus();
            return;
        }

        _isLoggingIn = true;
        LoginButton.IsEnabled = false;
        LoginButton.Content = AppLanguage.R("Login_SigningIn");
        Mouse.OverrideCursor = Cursors.Wait;

        try
        {
            // The database is initialised once per run (connect, migrate, seed). Wait for the real outcome instead of
            // guessing: a failure is reported with its true cause and retried once before the user is asked to act.
            var startup = StartupInitializer.Current;
            if (!Api.ApiMode.IsEnabled && startup.State is StartupState.NotStarted or StartupState.Running)
            {
                ShowStatus("جارٍ تجهيز قاعدة البيانات...", "Preparing the database...");
                await startup.Completion;
            }

            if (!Api.ApiMode.IsEnabled && startup.State == StartupState.Failed)
            {
                ShowStatus("جارٍ إعادة محاولة الاتصال بقاعدة البيانات...", "Retrying the database connection...");
                await startup.RetryAsync();
            }

            if (!Api.ApiMode.IsEnabled && startup.State == StartupState.Failed)
            {
                SetMessage(DatabaseErrorClassifier.ToUserMessage(startup.Failure!), isError: true);
                return;
            }

            ClearError();

            // An e-mail address is resolved to the user name of the account linked to that employee.
            string userName = typedUserName;
            if (typedUserName.Contains('@') && !Api.ApiMode.IsEnabled)   // signing in with an e-mail needs the database; in API mode use the user name
                userName = await ResolveUserNameByEmailAsync(typedUserName) ?? typedUserName;

            var (success, failure, lockedUntilUtc) = await SignInAsync(userName, password);

            if (!success)
            {
                if (failure == LoginFailure.LockedOut)
                {
                    int minutes = Math.Max(1, (int)Math.Ceiling(((lockedUntilUtc ?? DateTime.UtcNow) - DateTime.UtcNow).TotalMinutes));
                    ShowError($"تم قفل الحساب مؤقتًا بعد محاولات فاشلة متعددة. حاول بعد {minutes} دقيقة.",
                              $"The account is temporarily locked after repeated failed attempts. Try again in {minutes} minute(s).");
                }
                else
                {
                    ShowError(LocalizationManager.Current["InvalidCredentials"], "Invalid username or password.");
                }

                ClearPassword();
                if (PasswordVisibleBox.Visibility == Visibility.Visible) PasswordVisibleBox.Focus();
                else PasswordInput.Focus();
                return;
            }

            SaveOrClearRememberedUser(typedUserName);

            // Pick the first screen from the user's role and permissions.
            Window nextWindow;

            switch (StartScreenResolver.Resolve(_session))
            {
                case StartScreen.OpenShift:
                    // a cashier goes straight to the main window, which opens Sales first; the shift is started (or resumed) there
                    nextWindow = App.Services.GetRequiredService<MainWindow>();
                    break;

                case StartScreen.Main:
                    nextWindow = App.Services.GetRequiredService<MainWindow>();
                    break;

                default:
                    _session.SignOut();

                    ShowError(
                        "لا توجد شاشة بداية مناسبة لصلاحيات هذا المستخدم.",
                        "No supported start screen is available for this user.");

                    ClearPassword();
                    return;
            }

            // Show the next window only after a successful sign-in.
            System.Windows.Application.Current.MainWindow = nextWindow;
            nextWindow.Show();
            Close();
        }
        catch (Exception ex)
        {
            // Only genuine connectivity problems are described as such; anything else is reported as unexpected,
            // with a reference to the full details in the log file.
            string reference = AppLog.Error("Sign-in failed", ex);
            SetMessage(DatabaseErrorClassifier.ToUserMessage(ex, reference), isError: true);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _isLoggingIn = false;

            if (IsVisible)
            {
                LoginButton.Content = AppLanguage.R("Main_SignIn");
                LoginButton.IsEnabled = true;
            }
        }
    }

    /// <summary>A fresh service graph per attempt (no stale tracked data); one retry when the failure is transient.</summary>
    private static async Task<(bool Success, LoginFailure Failure, DateTime? LockedUntilUtc)> SignInAsync(string userName, string password)
    {
        if (Api.ApiMode.IsEnabled)
        {
            // The server checks the password, the lockout and the permissions; the session is filled from its answers.
            return await Api.ApiAuth.SignInAsync(userName, password, App.Services.GetRequiredService<CurrentUserSession>());
        }

        try
        {
            return await TrySignInAsync(userName, password);
        }
        catch (Exception ex) when (DatabaseErrorClassifier.IsTransient(ex))
        {
            AppLog.Error("Sign-in hit a transient database error; retrying once", ex);
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            return await TrySignInAsync(userName, password);
        }
    }

    private static async Task<(bool Success, LoginFailure Failure, DateTime? LockedUntilUtc)> TrySignInAsync(string userName, string password)
    {
        var service = App.Services.GetRequiredService<LoginService>();
        bool ok = await service.ExecuteAsync(userName, password);
        return (ok, service.LastFailure, service.LockedUntilUtc);
    }

    private static async Task<string?> ResolveUserNameByEmailAsync(string email)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await (from user in db.Users.AsNoTracking()
                      join employee in db.Employees.AsNoTracking() on user.EmployeeId equals (int?)employee.Id
                      where employee.Email == email
                      select user.UserName).FirstOrDefaultAsync();
    }

    private void ShowError(string arabicMessage, string englishMessage) =>
        SetMessage(IsArabic ? arabicMessage : englishMessage, isError: true);

    private void ShowStatus(string arabicMessage, string englishMessage) =>
        SetMessage(IsArabic ? arabicMessage : englishMessage, isError: false);

    private void SetMessage(string text, bool isError)
    {
        ErrorText.Text = text;
        ErrorText.Foreground = isError ? Brushes.Firebrick : (Brush)new BrushConverter().ConvertFromString("#0B4FB3")!;
        ErrorBorder.Background = (Brush)new BrushConverter().ConvertFromString(isError ? "#FFF0F0" : "#EAF3FF")!;
        ErrorBorder.BorderBrush = (Brush)new BrushConverter().ConvertFromString(isError ? "#FFD0D0" : "#BBD3F2")!;
        ErrorBorder.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorBorder.Visibility = Visibility.Collapsed;
    }
}
