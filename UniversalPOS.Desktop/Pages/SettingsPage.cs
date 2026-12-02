using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Pages;

/// <summary>Settings: interface language and the signed-in account. Roles and login accounts have their own sidebar items.</summary>
public sealed class SettingsPage : UserControl
{
    public SettingsPage(CurrentUserSession session, Action showMyPermissions)
    {
        var stack = new StackPanel();
        var title = UiKit.PageTitle("Settings", AppLanguage.R("Settings_Settings"));
        stack.Children.Add(title);

        // ---- language
        var language = UiKit.Combo(new[] { "العربية", "English" }, 220);
        language.SelectedIndex = UiKit.IsArabic ? 0 : 1;
        language.HorizontalAlignment = HorizontalAlignment.Left;
        bool initializing = true;
        language.SelectionChanged += (_, _) =>
        {
            if (initializing) return;
            AppearanceManager.Current.SetLanguage(language.SelectedIndex == 0 ? "ar" : "en");
        };
        initializing = false;
        stack.Children.Add(SectionCard(AppLanguage.R("Settings_Language"),
            AppLanguage.R("Settings_InterfaceLanguageAndLayoutDirection"), language));

        // ---- account
        var account = new StackPanel();
        account.Children.Add(Line(AppLanguage.R("Settings_Name"), session.DisplayName ?? string.Empty));
        account.Children.Add(Line(AppLanguage.R("Settings_Username"), session.UserName ?? string.Empty));
        account.Children.Add(Line(AppLanguage.R("Settings_Roles"), string.Join(", ", session.Roles)));
        var permissions = UiKit.ActionButton("Shield", AppLanguage.R("Settings_MyPermissions"), UiKit.Soft, UiKit.Ink, UiKit.B("#C9D9EC"));
        permissions.HorizontalAlignment = HorizontalAlignment.Left;
        permissions.Margin = new Thickness(0, 12, 0, 0);
        permissions.Click += (_, _) => showMyPermissions();
        account.Children.Add(permissions);
        stack.Children.Add(SectionCard(AppLanguage.R("Settings_MyAccount"), AppLanguage.R("Settings_TheSignedInAccount"), account));

        var general = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Padding = new Thickness(0, 0, 4, 0) };

        // The invoice designer is for the people who may change the receipt (Settings.ManageReceipt); everyone else sees the page as before.
        if (!new PermissionChecker(session).HasPermission(PermissionCodes.Settings.ManageReceipt))
        {
            Content = general;
            return;
        }

        stack.Children.Remove(title);
        var tabs = new TabControl { Margin = new Thickness(0, 8, 0, 0) };
        tabs.Items.Add(new TabItem { Header = UiKit.T("عام", "General"), Content = general });
        tabs.Items.Add(new TabItem { Header = UiKit.T("بيانات المحل والفاتورة", "Store and invoice"), Content = new InvoiceDesignerView(session.DisplayName) });

        var page = new DockPanel();
        DockPanel.SetDock(title, Dock.Top);
        page.Children.Add(title);
        page.Children.Add(tabs);
        Content = page;
    }

    private static UIElement Line(string label, string value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        row.Children.Add(new TextBlock { Text = label + ":", Width = 130, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Muted, FontSize = 13 });
        row.Children.Add(new TextBlock { Text = value, Foreground = UiKit.Ink, FontSize = 13 });
        return row;
    }

    private static Border SectionCard(string title, string description, UIElement body)
    {
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink });
        inner.Children.Add(new TextBlock { Text = description, FontSize = 12, Foreground = UiKit.Muted, Margin = new Thickness(0, 3, 0, 14) });
        inner.Children.Add(body);
        var card = UiKit.Card(inner, 20);
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }
}
