using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UniversalPOS.Desktop.UI;

/// <summary>
/// The one source of the NexusPOS logo. The emblem and the window icon never change with the language or the theme;
/// the same files are used for the executable icon (csproj ApplicationIcon), every window icon and the sidebar.
/// </summary>
public static class BrandAssets
{
    private static ImageSource? _emblem;
    private static ImageSource? _windowIcon;

    /// <summary>The N emblem (transparent PNG) used inside the application, e.g. the sidebar.</summary>
    public static ImageSource? Emblem => _emblem ??= Load("pack://application:,,,/Assets/Images/nexuspos-emblem.png");

    /// <summary>Multi-size icon used for title bars and the Windows taskbar.</summary>
    public static ImageSource? WindowIcon => _windowIcon ??= Load("pack://application:,,,/Assets/Icons/NexusPOS.ico");

    public static void ApplyTo(Window window)
    {
        if (window.Icon is null && WindowIcon is { } icon) window.Icon = icon;
    }

    private static ImageSource? Load(string uri)
    {
        try
        {
            var frame = BitmapFrame.Create(new Uri(uri, UriKind.Absolute));
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;   // a missing resource must never stop the application
        }
    }
}
