using System.Windows;

namespace UniversalPOS.Desktop.UI;

/// <summary>
/// The one place that shows message boxes, so every confirmation, warning and error reads the same way and follows the
/// language direction (a plain MessageBox is always left to right, even in Arabic).
/// </summary>
public static class AppDialogs
{
    private static MessageBoxOptions Options =>
        AppLanguage.IsArabic ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;

    public static MessageBoxResult Show(Window? owner, string message, string caption,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.Information,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        return owner is null
            ? MessageBox.Show(message, caption, buttons, icon, defaultResult, Options)
            : MessageBox.Show(owner, message, caption, buttons, icon, defaultResult, Options);
    }

    public static MessageBoxResult Show(string message, string caption,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.Information,
        MessageBoxResult defaultResult = MessageBoxResult.None) =>
        Show(null, message, caption, buttons, icon, defaultResult);

    /// <summary>A Yes/No question. The safe answer (No) is the default one, so Enter never confirms by accident.</summary>
    public static bool Confirm(Window? owner, string message, string caption, MessageBoxImage icon = MessageBoxImage.Question) =>
        Show(owner, message, caption, MessageBoxButton.YesNo, icon, MessageBoxResult.No) == MessageBoxResult.Yes;

    public static void Error(Window? owner, string message, string caption) =>
        Show(owner, message, caption, MessageBoxButton.OK, MessageBoxImage.Error);

    public static void Warning(Window? owner, string message, string caption) =>
        Show(owner, message, caption, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void Info(Window? owner, string message, string caption) =>
        Show(owner, message, caption, MessageBoxButton.OK, MessageBoxImage.Information);
}
