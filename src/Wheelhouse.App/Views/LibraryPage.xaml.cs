using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.App.Controls;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.App.Views;

/// <summary>The Artists, Albums and Genres pages. Layout, mouse and keys only: <see cref="LibraryPageViewModel"/> holds the logic.</summary>
public partial class LibraryPage : UserControl
{
    private readonly TypeAhead _typeAhead = new();
    private LibraryPageViewModel? _page;
    private Point _pressPoint;
    private object? _pressed;      // the tile or song row a drag may start from
    private bool _clickOnRelease;  // a press on a selected song: the click waits, so a drag keeps the selection

    public LibraryPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Switch(DataContext as LibraryPageViewModel);
        Rows.SizeChanged += (_, e) => _page?.SetWidth(e.NewSize.Width);
        Rows.ViewChanged += (_, _) => { if (_page is not null && IsVisible) _page.ScrollOffset = Rows.VerticalOffset; };
        Rows.PreviewMouseLeftButtonDown += OnPress;
        Rows.PreviewMouseMove += OnMove;
        Rows.PreviewMouseLeftButtonUp += OnRelease;
        ContextMenuOpening += OnContextMenuOpening;
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.XButton1 || _page is null) return;
            _page.Back();
            e.Handled = true;
        };
        PreviewKeyDown += OnKeyDown;
        PreviewTextInput += OnTextInput;
    }

    /// <summary>Asks the window for the menu of a song (a <see cref="SongRow"/>) or a tile.</summary>
    public event EventHandler<(ContextMenu Menu, object Target)>? MenuOpening;
    /// <summary>Asks the window to start dragging a song row's selection, or a tile.</summary>
    public event EventHandler<object>? DragStarting;

    private void Switch(LibraryPageViewModel? page)
    {
        if (_page is not null)
        {
            _page.RowsChanged -= OnRowsChanged;
            _page.ShowRowRequested -= OnShowRow;
        }
        _page = page;
        if (page is null) return;
        page.RowsChanged += OnRowsChanged;
        page.ShowRowRequested += OnShowRow;
        var offset = page.ScrollOffset;
        page.SetWidth(Rows.ActualWidth);
        Rows.Reset(page.Rows, offset);
    }

    private void OnRowsChanged(object? sender, RowsUpdate update) => Rows.Apply(update);
    private void OnShowRow(object? sender, int row) => Rows.ShowRow(row);

    // ---------- Mouse ----------

    /// <summary>The tile or song row under a mouse event's source; null on the stars (a click there only rates) or in a gap.</summary>
    private object? Hit(object? source)
    {
        for (var node = source as DependencyObject; node is not null && !ReferenceEquals(node, Rows); node = ParentOf(node))
        {
            if (node is StarRating) return null;
            if (node is FrameworkElement { DataContext: LibraryTile or SongRow } element) return element.DataContext;
        }
        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        Focus();
        _pressed = null;
        _clickOnRelease = false;
        if (_page is null || Hit(e.OriginalSource) is not { } hit) return;
        _pressPoint = e.GetPosition(this);
        _pressed = hit;
        if (hit is not SongRow song) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.ClickCount == 2)
        {
            _pressed = null;
            _page.PlaySong(song);
            e.Handled = true;
        }
        else if (song.IsSelected && !ctrl && !shift) _clickOnRelease = true;   // a drag of the selection must keep it
        else _page.ClickSong(song, ctrl, shift);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_pressed is not { } pressed || e.LeftButton != MouseButtonState.Pressed || _page is null) return;
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(now.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressed = null;
        _clickOnRelease = false;
        if (pressed is SongRow song) _page.SelectForMenu(song);
        DragStarting?.Invoke(this, pressed);
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        var pressed = _pressed;
        _pressed = null;
        if (_page is null || pressed is null || !ReferenceEquals(Hit(e.OriginalSource), pressed)) return;
        // Tiles act on release, so that dragging one doesn't open it.
        if (pressed is LibraryTile tile) _page.Toggle(tile);
        else if (pressed is SongRow song && _clickOnRelease)
            _page.ClickSong(song, (Keyboard.Modifiers & ModifierKeys.Control) != 0, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        _clickOnRelease = false;
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_page is null || ContextMenu is not { } menu) return;
        // The menu key has no place (CursorLeft < 0): it is for the tile under the keyboard cursor, or the first selected song.
        var target = e.CursorLeft < 0
            ? _page.SelectedSongRows.FirstOrDefault() ?? (object?)_page.CursorTile
            : Hit(e.OriginalSource);
        menu.Items.Clear();
        if (target is null)
        {
            e.Handled = true;
            return;
        }
        if (target is SongRow song) _page.SelectForMenu(song);
        MenuOpening?.Invoke(this, (menu, target));
        if (menu.Items.Count == 0) e.Handled = true;
    }

    // ---------- Keys ----------

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_page is null || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        switch (e.Key)
        {
            case Key.Left: _page.Move(PageMove.Left); break;
            case Key.Right: _page.Move(PageMove.Right); break;
            case Key.Up: _page.Move(PageMove.Up); break;
            case Key.Down: _page.Move(PageMove.Down); break;
            case Key.Enter: _page.Activate(); break;
            case Key.Escape:
                if (!_page.Escape()) return;
                break;
            case Key.PageUp: Scroller.PageUp(); break;
            case Key.PageDown: Scroller.PageDown(); break;
            case Key.Home: Scroller.ScrollToHome(); break;
            case Key.End: Scroller.ScrollToEnd(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_page is null || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0 || Keyboard.FocusedElement is TextBox) return;
        if (_typeAhead.Add(e.Text, DateTime.UtcNow) is not { } prefix) return;
        e.Handled = true;
        _page.JumpTo(prefix);
    }
}

/// <summary>Places the tiles of one line.</summary>
public sealed class TilesLine : Panel
{
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(TileLayout), typeof(TilesLine),
        new FrameworkPropertyMetadata(default(TileLayout), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));
    public TileLayout Layout { get => (TileLayout)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement tile in InternalChildren) tile.Measure(new Size(Layout.TileWidth, double.PositiveInfinity));
        return new Size(available.Width, TileRows.TileTop + Layout.TileWidth + TileRows.TileText);
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new Rect(Layout.LeftOf(i), TileRows.TileTop, Layout.TileWidth, Math.Max(0, final.Height - TileRows.TileTop)));
        return final;
    }
}
