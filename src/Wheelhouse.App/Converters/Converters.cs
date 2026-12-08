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

/// <summary>Null or empty → Collapsed.</summary>
public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null || (value is string s && s.Length == 0) || (value is int i && i == 0) ? Visibility.Collapsed : Visibility.Visible;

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
/// The sidebar has two lists (Library, Playlists) bound to one SelectedSource. Each list only shows the selection
/// when it belongs to that list, so the other list is cleared and clicking its item again registers as a change.
/// Parameter: "Library" (Music source) or "Playlists" (everything else).
/// </summary>
public sealed class SourceForListConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not Wheelhouse.Presentation.ViewModels.SourceItem s) return null;
        var isLibrary = s.Kind == Wheelhouse.Presentation.ViewModels.SourceKind.Music;
        var wantLibrary = parameter as string == "Library";
        return isLibrary == wantLibrary ? s : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value ?? Binding.DoNothing;
}
