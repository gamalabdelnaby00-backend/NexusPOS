using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// Read-only list of the permissions of the signed-in user, grouped by area. Granted permissions are highlighted and the
/// ones the user does not have are shown dimmed. Nothing here can change the user's permissions.
/// </summary>
public sealed class MyPermissionsWindow : Window
{
    private sealed record Group(string Arabic, string English, string[] Modules);

    // Areas shown to the user. A module that is not listed here is placed in "Other" so no real permission is hidden.
    private static readonly Group[] Groups =
    {
        new("المبيعات", "Sales", new[] { "Sales", "Returns" }),
        new("المشتريات", "Purchases", new[] { "Purchases", "SupplierPayments", "SupplierBalances" }),
        new("المنتجات", "Products", new[] { "Products", "Categories", "Units" }),
        new("المخزون", "Inventory", new[] { "Inventory" }),
        new("الموردون", "Suppliers", new[] { "Suppliers" }),
        new("الموظفون", "Employees", new[] { "Employees" }),
        new("الورديات والنقدية", "Shifts & cash", new[] { "Shifts", "CashMovements", "Expenses" }),
        new("التقارير", "Reports", new[] { "Reports" }),
        new("الإعدادات", "Settings", new[] { "Settings", "Terminals", "Branches", "Backups", "AuditLogs" }),
        new("إدارة المستخدمين", "User management", new[] { "Users", "Roles", "Permissions" }),
    };

    private readonly HashSet<string> _granted;
    private readonly bool _isAdmin;

    public MyPermissionsWindow(CurrentUserSession session)
    {
        bool ar = AppLanguage.IsArabic;
        Title = AppLanguage.R("MyPermissions_MyPermissionsNexusPOS");
        Width = 980; Height = 760; MinWidth = 720; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg;
        FontFamily = new FontFamily("Segoe UI");
        FlowDirection = AppLanguage.Direction;

        _isAdmin = session.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase);
        _granted = new HashSet<string>(session.Permissions, StringComparer.OrdinalIgnoreCase);

        var all = PermissionCodes.All;
        int total = all.Count;
        int grantedCount = all.Count(p => IsGranted(p.Code));

        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- header card
        var header = new StackPanel();
        header.Children.Add(UiKit.PageTitle("Shield", AppLanguage.R("Settings_MyPermissions")));
        var info = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        info.Children.Add(Pill(AppLanguage.R("MyPermissions_User") + ": " + (session.DisplayName ?? session.UserName ?? ""), "#E6F0FD", "#0B4FB3"));
        info.Children.Add(Pill(AppLanguage.R("MyPermissions_Role") + ": " + string.Join(" / ", session.Roles), "#E6F0FD", "#0B4FB3"));
        info.Children.Add(Pill(AppLanguage.T($"الصلاحيات الممنوحة: {grantedCount} من {total}", $"Granted: {grantedCount} of {total}"), "#DDF3E3", "#2B7A43"));
        header.Children.Add(info);
        if (_isAdmin)
        {
            header.Children.Add(new TextBlock
            {
                Text = AppLanguage.R("MyPermissions_TheAdminAccountHasEvery"),
                Foreground = UiKit.Muted, FontSize = 13, Margin = new Thickness(0, 0, 0, 10)
            });
        }
        root.Children.Add(header);

        // ---- groups
        var list = new StackPanel();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Groups)
        {
            var items = all.Where(p => group.Modules.Contains(p.Module, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var item in items) placed.Add(item.Code);
            if (items.Count > 0) list.Children.Add(GroupCard(ar ? group.Arabic : group.English, items));
        }
        var others = all.Where(p => !placed.Contains(p.Code)).ToList();
        if (others.Count > 0) list.Children.Add(GroupCard(AppLanguage.R("Reports_Other"), others));

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Padding = new Thickness(0, 0, 6, 0) };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // ---- footer
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(new TextBlock
        {
            Text = AppLanguage.R("MyPermissions_ViewOnlyPermissionsAreChanged"),
            Foreground = UiKit.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0)
        });
        var close = UiKit.PrimaryButton("Check", AppLanguage.R("MyPermissions_Close"));
        close.Click += (_, _) => Close();
        footer.Children.Add(close);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
    }

    private bool IsGranted(string code) => _isAdmin || _granted.Contains(code);

    private static Border Pill(string text, string background, string foreground) => new()
    {
        Background = UiKit.B(background), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0),
        Child = new TextBlock { Text = text, Foreground = UiKit.B(foreground), FontWeight = FontWeights.SemiBold, FontSize = 13 }
    };

    private Border GroupCard(string title, IReadOnlyList<(string Code, string Name, string Module)> items)
    {
        int granted = items.Count(i => IsGranted(i.Code));

        var panel = new WrapPanel();
        // Granted permissions first, then the ones the user does not have.
        foreach (var item in items.OrderByDescending(i => IsGranted(i.Code)).ThenBy(i => i.Code))
            panel.Children.Add(PermissionChip(item.Code, item.Name, IsGranted(item.Code)));

        var head = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Ink, HorizontalAlignment = HorizontalAlignment.Left });
        head.Children.Add(new TextBlock
        {
            Text = $"{granted} / {items.Count}", Foreground = granted == 0 ? UiKit.Muted : UiKit.B("#2B7A43"), FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right
        });

        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(panel);
        var card = UiKit.Card(stack, 16);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private static Border PermissionChip(string code, string arabicName, bool granted)
    {
        string text = AppLanguage.IsArabic ? arabicName : EnglishName(code);
        var fg = granted ? UiKit.B("#1F6B3A") : UiKit.B("#8A98AD");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(UiKit.Icon(granted ? "Check" : "Cancel", 15, fg));
        row.Children.Add(new TextBlock { Text = text, Foreground = fg, FontSize = 12.5, FontWeight = granted ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(7, 0, 0, 0) });

        return new Border
        {
            Background = UiKit.B(granted ? "#E3F5E8" : "#F3F6FA"),
            BorderBrush = UiKit.B(granted ? "#BFE5C9" : "#E1E8F2"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 0, 8, 8),
            ToolTip = granted ? AppLanguage.R("MyPermissions_Granted") : AppLanguage.R("MyPermissions_NotGranted"),
            Child = row
        };
    }

    /// <summary>"Sales.RegisterPayment" becomes "Register payment" (the module is already the card title).</summary>
    private static string EnglishName(string code)
    {
        string action = code[(code.IndexOf('.') + 1)..];
        string words = Regex.Replace(action, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
        return char.ToUpperInvariant(words[0]) + words[1..];
    }
}
