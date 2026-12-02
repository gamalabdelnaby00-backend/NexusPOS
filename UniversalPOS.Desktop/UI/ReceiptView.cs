using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UniversalPOS.Application.Settings;

namespace UniversalPOS.Desktop.UI;

/// <summary>Draws a composed invoice on screen (the live preview). The printout is built from the same lines.</summary>
public static class ReceiptView
{
    /// <summary>Preview width for a paper width: the real ratio, scaled for the screen.</summary>
    public static double PreviewWidth(int paperWidthMm) => paperWidthMm <= 58 ? 230 : 310;

    /// <summary>Printable width in screen units (1/96 inch) for a paper roll: the paper minus the margins a thermal printer keeps.</summary>
    public static double PrintWidth(int paperWidthMm) => paperWidthMm <= 58 ? 200 : 280;

    /// <summary>The invoice as a visual. <paramref name="forPrint"/>: the exact printable width and no frame.</summary>
    public static Border Build(ReceiptDocument document, bool forPrint = false)
    {
        var panel = new StackPanel { FlowDirection = AppLanguage.Direction };

        foreach (var line in document.Lines)
        {
            switch (line.Kind)
            {
                case ReceiptLineKind.Logo:
                    var logo = Logo(document.LogoImage, forPrint ? PrintWidth(document.PaperWidthMm) * 0.6 : PreviewWidth(document.PaperWidthMm) * 0.5);
                    if (logo is not null) panel.Children.Add(logo);
                    break;

                case ReceiptLineKind.Title:
                    panel.Children.Add(Centered(line.Text, 18, FontWeights.Bold, new Thickness(0, 0, 0, 2)));
                    break;

                case ReceiptLineKind.Heading:
                    panel.Children.Add(Centered(line.Text, 12, FontWeights.Bold, new Thickness(0, 4, 0, 6)));
                    break;

                case ReceiptLineKind.Text:
                    panel.Children.Add(Centered(line.Text, 11, FontWeights.Normal, new Thickness(0, 1, 0, 1)));
                    break;

                case ReceiptLineKind.Footer:
                    panel.Children.Add(Centered(line.Text, 11, FontWeights.Bold, new Thickness(0, 6, 0, 0)));
                    break;

                case ReceiptLineKind.Separator:
                    panel.Children.Add(new Border
                    {
                        Height = 1, Margin = new Thickness(0, 6, 0, 6),
                        BorderBrush = Brushes.Black, BorderThickness = new Thickness(0, 1, 0, 0),
                        SnapsToDevicePixels = true,
                        Child = null
                    });
                    break;

                case ReceiptLineKind.ItemName:
                    panel.Children.Add(new TextBlock
                    {
                        Text = line.Text, FontSize = 12, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                    break;

                case ReceiptLineKind.ItemDetail:
                case ReceiptLineKind.KeyValue:
                    panel.Children.Add(Row(line.Text, line.Value, 11, FontWeights.Normal));
                    break;

                case ReceiptLineKind.Total:
                    panel.Children.Add(Row(line.Text, line.Value, 16, FontWeights.Bold));
                    break;
            }
        }

        if (forPrint)
            return new Border { Background = Brushes.White, Padding = new Thickness(4), Width = PrintWidth(document.PaperWidthMm), Child = panel };

        return new Border
        {
            Background = Brushes.White, BorderBrush = Brushes.Black, BorderThickness = new Thickness(1),
            Padding = new Thickness(14), Width = PreviewWidth(document.PaperWidthMm), Child = panel,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    private static Image? Logo(byte[]? bytes, double maxWidth)
    {
        if (bytes is not { Length: > 0 }) return null;
        try
        {
            var bitmap = new BitmapImage();
            using (var stream = new MemoryStream(bytes))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;   // read it all now, so the stream can be closed
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }
            bitmap.Freeze();
            return new Image
            {
                Source = bitmap, MaxWidth = maxWidth, MaxHeight = 90, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4)
            };
        }
        catch
        {
            return null;   // a damaged picture must never stop an invoice from printing
        }
    }

    private static TextBlock Centered(string text, double size, FontWeight weight, Thickness margin) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap, Margin = margin, Foreground = Brushes.Black
    };

    private static Grid Row(string label, string? value, double size, FontWeight weight)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new TextBlock { Text = label, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black };
        // Numbers and prices are always left-to-right, so "28.50 × 2" and "179.55 EGP" never get reordered inside Arabic text.
        var right = new TextBlock
        {
            Text = value ?? string.Empty, FontSize = size, FontWeight = weight, FlowDirection = FlowDirection.LeftToRight,
            Margin = new Thickness(10, 0, 0, 0), Foreground = Brushes.Black
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }
}
