using System.Windows;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.App.Controls;

/// <summary>Paints an iPod picture (IpodPicture.xaml) in the iPod's own colours by putting its brushes on the element holding it,
/// where they outrank the theme's keys of the same name. Null = the theme's greys again.</summary>
public static class IpodPaint
{
    public static readonly DependencyProperty ColorsProperty = DependencyProperty.RegisterAttached(
        "Colors", typeof(IpodPictureColors), typeof(IpodPaint), new PropertyMetadata(null, OnChanged));

    public static IpodPictureColors? GetColors(DependencyObject d) => (IpodPictureColors?)d.GetValue(ColorsProperty);
    public static void SetColors(DependencyObject d, IpodPictureColors? value) => d.SetValue(ColorsProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        var c = e.NewValue as IpodPictureColors;
        Set("IpodBody", c?.Body);
        Set("IpodBodyEdge", c?.Edge);
        Set("IpodScreen", c?.Screen);
        Set("IpodWheel", c?.Wheel);
        Set("IpodWheelCenter", c?.WheelCenter);

        void Set(string key, string? hex)
        {
            if (hex is null) { element.Resources.Remove(key); return; }
            var (r, g, b) = AccentPalette.Parse(hex);
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            element.Resources[key] = brush;
        }
    }
}
