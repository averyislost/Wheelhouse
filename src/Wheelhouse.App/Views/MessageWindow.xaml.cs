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
        var expander = new Expander
        {
            Header = $"Show the songs ({items.Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)})",
            Content = list, Margin = new Thickness(0, 0, 0, 4),
        };
        w.Body.Children.Add(expander);
        return w.ShowDialog() == true;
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
