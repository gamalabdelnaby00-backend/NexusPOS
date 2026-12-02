using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace UniversalPOS.Desktop.UI;

/// <summary>
/// The red * next to the label of a required field. It is not on the label when the screen opens: a screen shows it (and removes it
/// again) only after a save with that field missing. Screens that use <see cref="FormValidator"/> get this automatically; this class
/// is for screens that already have their own validation messages.
/// </summary>
public static class RequiredMark
{
    private static readonly Brush Red = UiKit.B("#C23B3B");

    public static void Show(TextBlock label)
    {
        if (label.Tag is not Run star)
        {
            star = new Run(" *") { Foreground = Red, FontWeight = FontWeights.Bold };
            label.Tag = star;
        }
        if (!label.Inlines.Contains(star)) label.Inlines.Add(star);
    }

    public static void Hide(TextBlock label)
    {
        if (label.Tag is Run star && label.Inlines.Contains(star)) label.Inlines.Remove(star);
    }
}
