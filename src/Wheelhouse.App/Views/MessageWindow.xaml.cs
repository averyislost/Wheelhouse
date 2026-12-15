using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Wheelhouse.App.Views;

/// <summary>
/// Themed replacement for MessageBox (confirmations, warnings, info). Lines containing a tab are laid out
/// as a two-column table, e.g. keyboard shortcuts.
/// </summary>
public partial class MessageWindow : Window
{
    private MessageWindow(string title, string message, string okLabel, string? cancelLabel)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        Title = title;
        Heading.Text = title;
        OkButton.Content = okLabel;
        if (cancelLabel is null)
        {
            CancelButton.Visibility = Visibility.Collapsed;
            OkButton.IsCancel = true;
        }
        else CancelButton.Content = cancelLabel;
        BuildBody(message);
    }

    /// <summary>Shows a message with one button.</summary>
    public static void Inform(Window? owner, string title, string message) =>
        Create(owner, title, message, "OK", null).ShowDialog();

    /// <summary>Asks a yes/no question; true if the person chose <paramref name="okLabel"/>.</summary>
    public static bool Ask(Window? owner, string title, string message, string okLabel = "OK", string cancelLabel = "Cancel") =>
        Create(owner, title, message, okLabel, cancelLabel).ShowDialog() == true;

    /// <summary>Asks a yes/no question with a list one click away ("Show the songs (3,790)"); true if the person chose
    /// <paramref name="okLabel"/>. The list is virtualised, so thousands of lines are fine.</summary>
    public static bool AskWithList(Window? owner, string title, string message, string okLabel, IReadOnlyList<string> items)
    {
        var w = Create(owner, title, message, okLabel, "Cancel");
        w.AddList($"Show the songs ({items.Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)})", items);
        return w.ShowDialog() == true;
    }

    /// <summary>Shows a message with a list one click away and one OK button.</summary>
    public static void InformWithList(Window? owner, string title, string message, string listHeader, IReadOnlyList<string> items)
    {
        var w = Create(owner, title, message, "OK", null);
        w.Width = 560;
        w.AddList(listHeader, items, expanded: items.Count <= 12);
        w.ShowDialog();
    }

    /// <summary>
    /// A three-way question: 1 = <paramref name="primary"/> (the accent, default button), 2 = <paramref name="second"/>,
    /// 0 = Cancel (also Esc or closing the window). <paramref name="cancelIsDefault"/>: Enter means Cancel, and Cancel
    /// has the focus. Without <paramref name="second"/> it is a two-way question. <paramref name="items"/>: a list one
    /// click away, under <paramref name="listHeader"/>.
    /// </summary>
    public static int Choose(Window? owner, string title, string message, string primary, string? second, bool cancelIsDefault = false,
        string listHeader = "", IReadOnlyList<string>? items = null)
    {
        var w = Create(owner, title, message, primary, "Cancel");
        w.Width = 540;
        if (items is not null) w.AddList(listHeader, items);
        if (second is not null)
        {
            w.SecondButton.Content = second;
            w.SecondButton.Visibility = Visibility.Visible;
        }
        if (cancelIsDefault)
        {
            w.OkButton.IsDefault = false;
            w.CancelButton.IsDefault = true;
            w.Loaded += (_, _) => w.CancelButton.Focus();
        }
        var result = w.ShowDialog();
        return result == true ? 1 : w._second ? 2 : 0;
    }

    private bool _second;

    private void OnSecond(object sender, RoutedEventArgs e)
    {
        _second = true;
        DialogResult = false;
    }

    private void AddList(string header, IReadOnlyList<string> items, bool expanded = false)
    {
        var list = new ListBox
        {
            ItemsSource = items, MaxHeight = 260, Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
        };
        list.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        list.SetResourceReference(Control.ForegroundProperty, "TextMuted");
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        var expander = new Expander { Header = header, Content = list, Margin = new Thickness(0, 0, 0, 4), IsExpanded = expanded };
        expander.SetResourceReference(Control.ForegroundProperty, "TextBrush");   // its own default is black in both themes
        Body.Children.Add(expander);
    }

    private static MessageWindow Create(Window? owner, string title, string message, string ok, string? cancel)
    {
        var w = new MessageWindow(title, message, ok, cancel);
        if (owner is { IsLoaded: true }) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return w;
    }

    private void BuildBody(string message)
    {
        Grid? table = null;
        foreach (var paragraph in message.Replace("\r\n", "\n").Split("\n\n"))
        {
            var lines = paragraph.Split('\n');
            if (lines.All(l => l.Contains('\t')))
            {
                table = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                foreach (var line in lines)
                {
                    var parts = line.Split('\t', 2);
                    var row = table.RowDefinitions.Count;
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var key = new TextBlock { Text = parts[0], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 18, 3) };
                    var desc = new TextBlock { Text = parts[1], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
                    desc.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                    Grid.SetRow(key, row);
                    Grid.SetRow(desc, row);
                    Grid.SetColumn(desc, 1);
                    table.Children.Add(key);
                    table.Children.Add(desc);
                }
                Body.Children.Add(table);
            }
            else
            {
                var text = new TextBlock { Text = paragraph, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), LineHeight = 19 };
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                Body.Children.Add(text);
            }
        }
        if (table is not null) Width = 520;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
