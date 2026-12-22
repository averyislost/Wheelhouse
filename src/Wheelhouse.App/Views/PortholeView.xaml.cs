using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Views;

/// <summary>The big porthole with the song on its glass, placed by <see cref="PortholeSceneLayout"/>.</summary>
public partial class PortholeView : UserControl
{
    private double _keepFree;

    public PortholeView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Arrange();
    }

    /// <summary>Room at the song's right for something else (full screen's controls).</summary>
    public double KeepFree
    {
        get => _keepFree;
        set
        {
            _keepFree = value;
            Arrange();
        }
    }

    private void Arrange()
    {
        if (PortholeSceneLayout.Fit(ActualWidth, ActualHeight) is not { } fit) return;
        Song.Margin = new Thickness(fit.SongX, 0, 0, fit.Height - fit.SongBottom);
        Song.Width = Math.Max(80, fit.SongWidth - KeepFree);
        Cover.Width = Cover.Height = fit.CoverSize;
        Cover.Margin = new Thickness(0, 0, 18 * fit.Unit, 0);
        CoverRoom.Visibility = fit.ShowsCover ? Visibility.Visible : Visibility.Collapsed;
        TitleText.FontSize = Math.Clamp(28 * fit.Unit, 19, 46);
        ArtistText.FontSize = Math.Clamp(18 * fit.Unit, 14, 28);
    }
}
