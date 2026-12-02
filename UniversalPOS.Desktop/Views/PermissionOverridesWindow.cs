using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Desktop.UI;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// The personal permissions of one account, on top of its role. For every permission it shows whether the role gives it, and lets a
/// user with the right grant it or deny it for this account only, with a reason that is kept. What the account really has (the role
/// plus these settings) is shown in the last column. Changes apply the next time the user signs in.
/// </summary>
public sealed class PermissionOverridesWindow : Window
{
    private static Api.IPermissionOverrideGateway Svc => Api.PermissionOverrideGateways.Current;

    private sealed class RowVm
    {
        public required PermissionOverrideRow Source { get; init; }
        public PermissionOverrideMode Mode { get; set; }
        public string Reason { get; set; } = string.Empty;

        public bool Changed => Mode != Source.Mode || (Mode != PermissionOverrideMode.Inherit && Reason.Trim() != (Source.Reason ?? string.Empty));
        public bool Effective => Mode switch
        {
            PermissionOverrideMode.Grant => true,
            PermissionOverrideMode.Deny => false,
            _ => Source.FromRoles
        };

        public TextBox? ReasonBox { get; set; }
        public TextBlock? EffectiveText { get; set; }
    }

    private readonly int _userId;
    private readonly TextBlock _header = new() { FontSize = 13.5, Foreground = UiKit.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) };
    private readonly TextBlock _banner = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    private readonly TextBox _search;
    private readonly ComboBox _moduleBox, _modeFilter;
    private readonly PagedTable<RowVm> _table;
    private readonly Button _save;

    private List<RowVm> _rows = new();
    private bool _suppress, _busy;

    public bool Changed { get; private set; }

    public PermissionOverridesWindow(int userId, string userName)
    {
        _userId = userId;
        Title = AppLanguage.T($"صلاحيات فردية: {userName} | NexusPOS", $"Personal permissions: {userName} | NexusPOS");
        Width = 1240; Height = 820; MinWidth = 980; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiKit.PageBg; FontFamily = new FontFamily("Segoe UI"); FlowDirection = AppLanguage.Direction;

        var (searchRoot, searchBox) = UiKit.SearchBox(AppLanguage.R("PermissionOverrides_SearchByPermissionNameOr"), 300);
        _search = searchBox;
        _search.TextChanged += (_, _) => ApplyFilter();
        _moduleBox = UiKit.Combo(new[] { AppLanguage.R("PermissionOverrides_AllModules") }, 180);
        _moduleBox.SelectionChanged += (_, _) => { if (!_suppress) ApplyFilter(); };
        _modeFilter = UiKit.Combo(new[] { AppLanguage.R("PermissionOverrides_AllPermissions"), AppLanguage.R("PermissionOverrides_PersonalSettingsOnly") }, 220);
        _modeFilter.SelectionChanged += (_, _) => ApplyFilter();

        var columns = new List<TableColumn<RowVm>>
        {
            new(AppLanguage.R("PermissionOverrides_Module"), 0.9, (r, _) => Cell(r.Source.Module)),
            new(AppLanguage.R("PermissionOverrides_Permission"), 2.0, (r, _) => Cell(r.Source.Name, bold: true), HorizontalAlignment.Left),
            new(AppLanguage.R("ProductAnalysis_Code"), 1.6, (r, _) => { var c = Cell(r.Source.Code); c.Foreground = UiKit.Muted; return c; }),
            new(AppLanguage.R("PermissionOverrides_FromTheRole"), 0.8, (r, _) => Cell(r.Source.FromRoles ? AppLanguage.R("PermissionOverrides_Yes") : "-")),
            new(AppLanguage.R("PermissionOverrides_PersonalSetting"), 1.4, (r, _) => ModeCell(r)),
            new(AppLanguage.R("PermissionOverrides_ReasonRequired"), 2.2, (r, _) => ReasonCell(r)),
            new(AppLanguage.R("PermissionOverrides_Effective"), 0.8, (r, _) => EffectiveCell(r)),
        };
        _table = new PagedTable<RowVm>(columns, AppLanguage.R("PermissionOverrides_Permissions"), AppLanguage.R("PermissionOverrides_NoMatchingPermissions"));

        _save = UiKit.PrimaryButton("Save", AppLanguage.R("AccountEditor_SaveChanges"));
        _save.IsEnabled = false;
        _save.Click += async (_, _) => await SaveAsync();
        var close = UiKit.ActionButton("Cancel", AppLanguage.R("MyPermissions_Close"), Brushes.White, UiKit.Ink, UiKit.B("#C9D9EC"));
        close.Margin = new Thickness(10, 0, 0, 0);
        close.Click += (_, _) => Close();

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        searchRoot.Margin = new Thickness(0, 0, 12, 0);
        _moduleBox.Margin = new Thickness(0, 0, 12, 0);
        filters.Children.Add(searchRoot); filters.Children.Add(_moduleBox); filters.Children.Add(_modeFilter);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(_save); footer.Children.Add(close);

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = AppLanguage.R("PermissionOverrides_PersonalPermissionsOfTheAccount"), FontSize = 24, FontWeight = FontWeights.Bold, Foreground = UiKit.DeepBlue });
        root.Children.Add(_header);
        root.Children.Add(_banner);
        root.Children.Add(UiKit.Card(new StackPanel { Children = { filters, _table } }, 18));
        root.Children.Add(footer);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        Loaded += async (_, _) => await LoadAsync();
        Closing += (_, e) =>
        {
            if (!_rows.Any(r => r.Changed) || _busy) return;
            var answer = AppDialogs.Show(this, AppLanguage.R("PermissionOverrides_ThereAreUnsavedChangesClose"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) e.Cancel = true;
        };
    }

    // ------------------------------------------------------------------ cells

    private static TextBlock Cell(string text, bool bold = false)
    {
        var block = UiKit.Text(text, 12.5, UiKit.Ink, bold ? FontWeights.SemiBold : FontWeights.Normal);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextAlignment = TextAlignment.Center;
        return block;
    }

    private FrameworkElement ModeCell(RowVm vm)
    {
        var combo = UiKit.Combo(new[]
        {
            AppLanguage.R("PermissionOverrides_FollowTheRole"), AppLanguage.R("PermissionOverrides_Grant"), AppLanguage.R("PermissionOverrides_Deny")
        }, 150);
        combo.SelectedIndex = (int)vm.Mode;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0) return;
            vm.Mode = (PermissionOverrideMode)combo.SelectedIndex;
            if (vm.ReasonBox is not null) vm.ReasonBox.IsEnabled = vm.Mode != PermissionOverrideMode.Inherit;
            RefreshRow(vm);
        };
        return combo;
    }

    private FrameworkElement ReasonCell(RowVm vm)
    {
        var box = new TextBox
        {
            Height = 34, MaxLength = 300, Padding = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13,
            BorderBrush = UiKit.B("#C9D9EC"), Text = vm.Reason, IsEnabled = vm.Mode != PermissionOverrideMode.Inherit
        };
        vm.ReasonBox = box;
        box.TextChanged += (_, _) =>
        {
            vm.Reason = box.Text;
            box.BorderBrush = UiKit.B("#C9D9EC");
            RefreshRow(vm);
        };
        return box;
    }

    private FrameworkElement EffectiveCell(RowVm vm)
    {
        var text = Cell(string.Empty, bold: true);
        vm.EffectiveText = text;
        UpdateEffective(vm);
        return text;
    }

    private static void UpdateEffective(RowVm vm)
    {
        if (vm.EffectiveText is null) return;
        vm.EffectiveText.Text = vm.Effective ? AppLanguage.R("PermissionOverrides_Allowed") : AppLanguage.R("PermissionOverrides_NotAllowed");
        vm.EffectiveText.Foreground = vm.Effective ? UiKit.B("#2B7A43") : UiKit.B("#C23B3B");
    }

    private void RefreshRow(RowVm vm)
    {
        UpdateEffective(vm);
        _save.IsEnabled = _rows.Any(r => r.Changed);
    }

    // ------------------------------------------------------------------ loading and saving

    private void ShowBanner(string text, bool error)
    {
        _banner.Text = text;
        _banner.Foreground = UiKit.B(error ? "#B42318" : "#19734A");
        _banner.Visibility = Visibility.Visible;
    }

    private async Task LoadAsync()
    {
        try
        {
            var access = await Svc.GetAsync(_userId);
            _header.Text = AppLanguage.T($"الحساب: {access.UserName} ({access.DisplayName})  |  الدور: {string.Join("، ", access.Roles)}",
                $"Account: {access.UserName} ({access.DisplayName})  |  Role: {string.Join(", ", access.Roles)}");

            _rows = access.Rows.Select(r => new RowVm { Source = r, Mode = r.Mode, Reason = r.Reason ?? string.Empty }).ToList();

            _suppress = true;
            _moduleBox.Items.Clear();
            _moduleBox.Items.Add(AppLanguage.R("PermissionOverrides_AllModules"));
            foreach (var module in _rows.Select(r => r.Source.Module).Distinct().OrderBy(m => m)) _moduleBox.Items.Add(module);
            _moduleBox.SelectedIndex = 0;
            _suppress = false;

            ApplyFilter();
            _save.IsEnabled = false;
        }
        catch (Exception ex)
        {
            _suppress = false;
            ShowBanner(AccountText.Error(ex), true);
        }
    }

    private void ApplyFilter()
    {
        if (_table is null) return;
        string term = _search.Text.Trim();
        string? module = _moduleBox.SelectedIndex > 0 ? _moduleBox.SelectedItem?.ToString() : null;
        bool onlyPersonal = _modeFilter.SelectedIndex == 1;

        var rows = _rows.Where(r =>
            (module is null || r.Source.Module == module) &&
            (!onlyPersonal || r.Mode != PermissionOverrideMode.Inherit) &&
            (term.Length == 0 || r.Source.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || r.Source.Code.Contains(term, StringComparison.CurrentCultureIgnoreCase)));
        _table.SetItems(rows.ToList());
    }

    private async Task SaveAsync()
    {
        if (_busy) return;
        _banner.Visibility = Visibility.Collapsed;

        var changed = _rows.Where(r => r.Changed).ToList();
        var missing = changed.Where(r => r.Mode != PermissionOverrideMode.Inherit && string.IsNullOrWhiteSpace(r.Reason)).ToList();
        if (missing.Count > 0)
        {
            foreach (var row in missing) if (row.ReasonBox is not null) row.ReasonBox.BorderBrush = UiKit.B("#C23B3B");
            ShowBanner(AppLanguage.T($"اكتب سبب التعديل لكل صلاحية تُمنح أو تُمنع (ناقص في {missing.Count} صلاحية، منها «{missing[0].Source.Name}»).",
                $"Enter a reason for every permission granted or denied (missing for {missing.Count}, for example '{missing[0].Source.Name}')."), true);
            // show the first one that is missing
            _search.Text = string.Empty; _modeFilter.SelectedIndex = 1;
            return;
        }

        try
        {
            _busy = true;
            _save.IsEnabled = false;
            int saved = await Svc.SaveAsync(_userId, changed.Select(r => new PermissionOverrideChange(r.Source.PermissionId, r.Mode, r.Reason)).ToList());
            Changed = saved > 0;
            await LoadAsync();
            ShowBanner(AppLanguage.T($"تم حفظ {saved} تعديل. تسري الصلاحيات عند تسجيل دخول المستخدم في المرة القادمة.", $"{saved} change(s) saved. They apply the next time the user signs in."), false);
        }
        catch (Exception ex)
        {
            ShowBanner(AccountText.Error(ex), true);
            _save.IsEnabled = true;
        }
        finally
        {
            _busy = false;
        }
    }
}
