using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Wheelhouse.App.Converters;

/// <summary>true → Visible, false → Collapsed. Pass "Invert" as the parameter to flip it.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is true;
        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase)) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v == Visibility.Visible;
}

/// <summary>For a group of radio buttons: only choosing one is passed on. The one that loses its mark says nothing, or it could undo the choice.</summary>
public sealed class PickedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? true : Binding.DoNothing;
}

/// <summary>Null or empty → Collapsed.</summary>
public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null || (value is string s && s.Length == 0) || (value is int i && i == 0) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A picture's bytes (a CD's cover, JPEG or PNG) → the image, or nothing when there is none or it can't be shown.</summary>
public sealed class CoverImageConverter : IValueConverter
{
    /// <summary>Twice the size it is shown at, for high-DPI screens.</summary>
    private const int DecodeWidth = 344;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes) return null;
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = DecodeWidth;
            image.StreamSource = new System.IO.MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        // As in ArtworkCache: a damaged picture can fail in many ways (some as COM errors), and none of them matter here.
        catch (Exception e)
        {
            Services.Log.Error("Showing a CD's cover", e);
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A number equal to the one in the parameter → true (ticks the chosen Sleep Timer menu item).</summary>
public sealed class EqualsParameterConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int n && int.TryParse(parameter as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && n == p;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>"#RRGGBB" → a frozen SolidColorBrush (the colour dots in View ▸ Accent Colour); anything else → transparent.</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string hex) return System.Windows.Media.Brushes.Transparent;
        try
        {
            var (r, g, b) = Wheelhouse.Presentation.Services.AccentPalette.Parse(hex);
            var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return System.Windows.Media.Brushes.Transparent;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A size (ActualHeight or ActualWidth) → a CornerRadius of half of it, so a button is a pill or circle at
/// any height. Use with a Binding to the element's own ActualHeight.</summary>
public sealed class HalfHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var half = value is double d && double.IsFinite(d) && d > 0 ? d / 2 : 0;
        return targetType == typeof(double) ? half : new CornerRadius(half);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Star rating (int or int?) + star number in the parameter → "★" or "☆".</summary>
public sealed class StarGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var stars = value is int n ? n : 0;
        var which = int.TryParse(parameter as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : 1;
        return stars >= which ? "★" : "☆";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A share (0-1, from the view model) → a star-sized GridLength, for the iPod capacity bar's columns.</summary>
public sealed class ShareToStarConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new GridLength(value is double v && !double.IsNaN(v) ? Math.Max(0, v) : 0, GridUnitType.Star);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A Sync Overview line's level (0 = top) → its left margin; the top lines get a little more height.</summary>
public sealed class DepthToMarginConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int depth and > 0 ? new Thickness(depth * 24, 0, 0, 0) : new Thickness(0, 5, 0, 5);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>The iPod page's width → how many picker lists side by side (IpodPageLayout.PickerColumns).</summary>
public sealed class PickerColumnsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Wheelhouse.Presentation.ViewModels.IpodPageLayout.PickerColumns(value is double w ? w : double.NaN);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>The On This iPod tab's width → whether the songs go under the playlists (IpodPageLayout.ContentsStacked).</summary>
public sealed class ContentsStackedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Wheelhouse.Presentation.ViewModels.IpodPageLayout.ContentsStacked(value is double w ? w : double.NaN);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>The iPod page's width → whether the header's buttons go under the name (IpodPageLayout.HeaderButtonsBelow).</summary>
public sealed class HeaderButtonsBelowConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Wheelhouse.Presentation.ViewModels.IpodPageLayout.HeaderButtonsBelow(value is double w ? w : double.NaN);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A width in pixels from a 0-1 fraction and a total (MultiBinding: fraction, total).</summary>
public sealed class FractionConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not double f || values[1] is not double total) return 0.0;
        return Math.Max(0, Math.Min(1, f)) * total;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Keeps scroll bar thumbs at least <see cref="MinThumb"/> pixels long. WPF's Track ignores the thumb's MinHeight,
/// so in long, virtualised lists the thumb shrinks to a dot. Inputs: ViewportSize, Minimum, Maximum, track length.
/// Returns a (possibly enlarged) viewport size for the Track; value-to-position mapping stays correct.
/// </summary>
public sealed class ScrollViewportConverter : IMultiValueConverter
{
    public double MinThumb { get; set; } = 36;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 4 || values[0] is not double viewport || values[1] is not double min ||
            values[2] is not double max || values[3] is not double track || double.IsNaN(viewport))
            return values.Length > 0 && values[0] is double v0 ? v0 : 0d;
        var range = max - min;
        if (range <= 0 || track <= MinThumb * 2) return viewport;
        // thumb = track * vp / (range + vp)  →  vp needed for thumb == MinThumb
        var needed = MinThumb * range / (track - MinThumb);
        return Math.Max(viewport, needed);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The sidebar has three lists (Library, Devices, Playlists) bound to one SelectedSource. Each list only shows the
/// selection when it belongs to that list (<c>SourceItem.Group</c>), so the other lists are cleared and clicking an
/// item again registers as a change. Parameter: "Library", "Devices" or "Playlists".
/// </summary>
public sealed class SourceForListConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Wheelhouse.Presentation.ViewModels.SourceItem s && s.Group == (string?)parameter ? s : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value ?? Binding.DoNothing;
}
