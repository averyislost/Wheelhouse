using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Wheelhouse.App.Views;

/// <summary>The iPod's page in the main content area. Layout only: <c>IpodPageViewModel</c> holds all the logic.</summary>
public partial class IpodPage : UserControl
{
    /// <summary>The person has clicked or typed on this page since it was shown.</summary>
    private bool _touched;

    public IpodPage()
    {
        InitializeComponent();
        // A page (or another iPod's page) always opens at the top, with the header and picture in view.
        DataContextChanged += (_, _) => ShowTop();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) ShowTop();
        };
        PreviewMouseDown += (_, _) => _touched = true;
        PreviewKeyDown += (_, _) => _touched = true;
    }

    private void ShowTop()
    {
        _touched = false;
        PageScroll.ScrollToTop();
    }

    /// <summary>
    /// Until the person clicks or types here, a control taking focus by itself (WPF scrolls a focused control into
    /// view) mustn't scroll the page away from its top. After that, Tab and clicks scroll as usual.
    /// </summary>
    private void OnContentRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (!_touched) e.Handled = true;
    }
}
