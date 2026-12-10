using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Wheelhouse.App.Controls;

/// <summary>Where a menu or drop-down list opens.</summary>
public enum PopupSpot
{
    /// <summary>WPF's own placement (leave the popup alone).</summary>
    Default,
    /// <summary>Under its title or button, lined up with its left edge (menu bar lists, drop-downs).</summary>
    Below,
    /// <summary>To the right of its row, top rows lined up (submenus such as Rating ▸).</summary>
    Beside,
    /// <summary>At the mouse pointer, opening to the right and down (right-click menus).</summary>
    AtMouse,
}

/// <summary>
/// Makes menus open to the right and down whatever the Windows "handedness" setting says.
/// <para>
/// Windows has a Tablet PC setting (left- or right-handed) that WPF reads as <see cref="SystemParameters.MenuDropAlignment"/>.
/// On many PCs it is set to right-handed, which makes WPF open every menu to the LEFT of its title, submenu or the mouse.
/// Custom placement ignores that setting, so we place the popups ourselves. When there is no room (near a screen edge)
/// WPF tries the next spot in the list we give it: flipped up and/or left.
/// </para>
/// Use <c>c:PopupPlacement.Spot="Below"</c> on a <see cref="Popup"/> or <see cref="ContextMenu"/>.
/// </summary>
public static class PopupPlacement
{
    /// <summary>
    /// Our menu popups keep an empty strip of this size on their right and bottom for the drop shadow
    /// (<c>Margin="0,0,10,10"</c> in Themes/Controls.xaml). When a menu flips up or left that strip sits between
    /// the menu and its title, so we take it off again.
    /// </summary>
    public const double ShadowRoom = 10;

    public static readonly DependencyProperty SpotProperty = DependencyProperty.RegisterAttached(
        "Spot", typeof(PopupSpot), typeof(PopupPlacement), new PropertyMetadata(PopupSpot.Default, OnSpotChanged));

    public static PopupSpot GetSpot(DependencyObject d) => (PopupSpot)d.GetValue(SpotProperty);
    public static void SetSpot(DependencyObject d, PopupSpot value) => d.SetValue(SpotProperty, value);

    /// <summary>Gap between the menu and its title, or between a submenu and its row.</summary>
    public static readonly DependencyProperty GapProperty = DependencyProperty.RegisterAttached(
        "Gap", typeof(double), typeof(PopupPlacement), new PropertyMetadata(1.0));

    public static double GetGap(DependencyObject d) => (double)d.GetValue(GapProperty);
    public static void SetGap(DependencyObject d, double value) => d.SetValue(GapProperty, value);

    /// <summary>How far a submenu moves up so its first row lines up with the row that opened it.</summary>
    public static readonly DependencyProperty LiftProperty = DependencyProperty.RegisterAttached(
        "Lift", typeof(double), typeof(PopupPlacement), new PropertyMetadata(0.0));

    public static double GetLift(DependencyObject d) => (double)d.GetValue(LiftProperty);
    public static void SetLift(DependencyObject d, double value) => d.SetValue(LiftProperty, value);

    private static void OnSpotChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var spot = (PopupSpot)e.NewValue;
        switch (d)
        {
            case Popup popup when spot != PopupSpot.Default:
                popup.Placement = PlacementMode.Custom;
                popup.CustomPopupPlacementCallback = (size, target, _) => Place(spot, size, target, popup, popup.PlacementTarget);
                break;
            case ContextMenu menu when spot != PopupSpot.Default:
                // A right-click sets the menu's Placement to MousePoint just before it opens, so we watch for that
                // and swap in our own placement each time. (Only menus that use our style get this, once each.)
                // Menus that code opens under a button (Placement = Bottom, made fresh each time) aren't watched, so
                // the watcher only holds on to the window's long-lived right-click menus.
                bool rightClickMenu = menu.Placement != PlacementMode.Bottom;
                TakeOverContextMenu(menu);
                if (rightClickMenu) PlacementWatcher.AddValueChanged(menu, OnContextMenuPlacementChanged);
                break;
        }
    }

    private static readonly System.ComponentModel.DependencyPropertyDescriptor PlacementWatcher =
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContextMenu.PlacementProperty, typeof(ContextMenu));

    private static void OnContextMenuPlacementChanged(object? sender, EventArgs e)
    {
        if (sender is ContextMenu menu && menu.Placement != PlacementMode.Custom) TakeOverContextMenu(menu);
    }

    private static void TakeOverContextMenu(ContextMenu menu)
    {
        // Code that asks for a menu under a button (Placement = Bottom) keeps that; everything else opens at the mouse.
        var spot = menu.Placement == PlacementMode.Bottom ? PopupSpot.Below : PopupSpot.AtMouse;
        menu.CustomPopupPlacementCallback = (size, target, _) => Place(spot, size, target, menu, menu.PlacementTarget);
        menu.Placement = PlacementMode.Custom;
    }

    private static CustomPopupPlacement[] Place(PopupSpot spot, Size popup, Size target, DependencyObject owner, UIElement? placementTarget)
    {
        double gap = GetGap(owner);
        // The menu's visible part, without the shadow strip.
        double w = Math.Max(0, popup.Width - ShadowRoom), h = Math.Max(0, popup.Height - ShadowRoom);

        switch (spot)
        {
            case PopupSpot.Below:
                return
                [
                    At(0, target.Height + gap),                 // under, left edges lined up
                    At(target.Width - w, target.Height + gap),  // under, right edges lined up (near the right screen edge)
                    At(0, -h - gap),                            // above (near the bottom of the screen)
                    At(target.Width - w, -h - gap),
                ];
            case PopupSpot.Beside:
            {
                double lift = GetLift(owner);
                return
                [
                    At(target.Width + gap, -lift),              // to the right
                    At(-w - gap, -lift),                        // to the left (near the right screen edge)
                    At(target.Width + gap, target.Height + lift - h), // to the right, bottom rows lined up
                    At(-w - gap, target.Height + lift - h),
                ];
            }
            default: // AtMouse
            {
                var mouse = placementTarget is not null ? Mouse.GetPosition(placementTarget) : new Point(0, 0);
                // Keyboard (Shift+F10 or the menu key) with the pointer elsewhere: open at the top-left of the target instead.
                if (placementTarget is null || mouse.X < 0 || mouse.Y < 0 || mouse.X > target.Width || mouse.Y > target.Height)
                    mouse = new Point(0, 0);
                return
                [
                    At(mouse.X, mouse.Y),          // right and down from the pointer
                    At(mouse.X - w, mouse.Y),      // left (near the right screen edge)
                    At(mouse.X, mouse.Y - h),      // up (near the bottom of the screen)
                    At(mouse.X - w, mouse.Y - h),
                ];
            }
        }
    }

    private static CustomPopupPlacement At(double x, double y) => new(new Point(x, y), PopupPrimaryAxis.None);
}
