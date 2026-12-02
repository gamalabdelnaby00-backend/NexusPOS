using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;

namespace UniversalPOS.Desktop.Views;

/// <summary>
/// A module screen (employees, products, purchases, reports, ...) shown in its own window, not inside the main window.
/// The window owns one DI scope (one DbContext) for the page it hosts; the scope is released when the window closes.
/// The main window keeps one instance per module and re-activates it instead of opening a duplicate.
/// </summary>
public sealed class ModuleWindow : Window
{
    private readonly Func<IServiceScope, UIElement> _buildPage;
    private readonly Func<string> _title;
    private IServiceScope? _scope;

    public string Key { get; }

    public ModuleWindow(string key, Func<string> title, Func<IServiceScope, UIElement> buildPage)
    {
        Key = key;
        _title = title;
        _buildPage = buildPage;
        Width = 1280; Height = 780; MinWidth = 900; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF1, 0xFA));
        Icon = System.Windows.Application.Current.MainWindow?.Icon;
        Build();
        Loaded += (_, _) => ApplyThemeIfDark();
        Closed += (_, _) => { _scope?.Dispose(); _scope = null; };
    }

    /// <summary>Rebuilds the page after a language change (the text of the screens is created in code).</summary>
    public void Refresh()
    {
        Build();
        ApplyThemeIfDark();
    }

    private void Build()
    {
        Title = _title();
        FlowDirection = AppLanguage.Direction;   // the saved language, the same source every other window uses
        var old = _scope;
        _scope = null;
        try
        {
            _scope = App.Services.CreateScope();
            Content = new Border { Padding = new Thickness(24, 20, 24, 16), FlowDirection = AppLanguage.Direction, Child = _buildPage(_scope) };
        }
        catch (Exception ex)
        {
            Content = new TextBlock
            {
                Text = ErrorMessageMapper.ToUserMessage(ex), Foreground = Brushes.Firebrick, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24)
            };
        }
        finally
        {
            old?.Dispose();   // release the previous page's DbContext after the new page replaced it
        }
    }

    private void ApplyThemeIfDark()
    {
        if (!AppearanceManager.Current.IsDark)
        {
            // Back to light: the window itself keeps no dark colour from an earlier dark pass.
            Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF1, 0xFA));
            return;
        }
        Dispatcher.BeginInvoke(new Action(() => AppearanceManager.Current.ApplyThemeTo(this)), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
