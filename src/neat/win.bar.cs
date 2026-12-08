using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;

namespace neat;

/// <summary>
/// The drag area of the title bar, and the address pill's text and copy button. It only drags the
/// window (what it covers: BarShape in win.top.cs): the logo, the sidebar toggle, back / forward / reload and the pill itself sit at the top
/// of the sidebar now (win.xaml, win.pill.cs), and Holes carves the sidebar's buttons out of the
/// drag area. The system still draws minimize / maximize / close at the right end, so Windows 11
/// snap layouts keep working.
/// </summary>
public sealed partial class Win
{
    // Last click-through regions handed to the system, so identical ones are not sent again.
    private RectInt32[] _holes = Array.Empty<RectInt32>();

    // Set once the window has closed. After that AppWindow is no longer usable.
    private bool _closed;

    private void BarInit()
    {
        // The content reaches the top edge. The drag area is the element "bar", whose shape follows what
        // is on screen (BarShape in win.top.cs); the system's buttons are shown and hidden there too.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(bar);

        // System caption buttons stay, made transparent so they sit on our background.
        var t = AppWindow.TitleBar;
        t.ButtonBackgroundColor = Colors.Transparent;
        t.ButtonInactiveBackgroundColor = Colors.Transparent;

        // Buttons inside a draggable bar only receive clicks where the system
        // has been told to pass them through (see Holes).
        // A named handler, so OnClosed can take it off again (see _closed).
        bar.LayoutUpdated += BarLayout;

        Accel(VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, Area.Page, "Copy link", () => _ = CopyLink());

        // Same keys as Zen: Ctrl+T new tab; Ctrl+L, Alt+D, Ctrl+K and Ctrl+E edit the address.
        Accel(VirtualKey.T, VirtualKeyModifiers.Control, Area.Tabs, "New tab", () => ShowBar(false));
        Accel(VirtualKey.L, VirtualKeyModifiers.Control, Area.Navigation, "Search or enter address", () => ShowBar(true));
        Accel(VirtualKey.D, VirtualKeyModifiers.Menu, Area.Navigation, "Search or enter address", () => ShowBar(true));
        Accel(VirtualKey.K, VirtualKeyModifiers.Control, Area.Navigation, "Search or enter address", () => ShowBar(true));
        Accel(VirtualKey.E, VirtualKeyModifiers.Control, Area.Navigation, "Search or enter address", () => ShowBar(true));
    }

    private void BarLayout(object? sender, object e)
    {
        Holes();
    }

    /// <summary>
    /// Tells the system which rectangles of the drag area are buttons rather
    /// than window-drag area. Positions come from the buttons themselves and are
    /// scaled to physical pixels. Runs after every layout (and after every change of the
    /// sidebar's state), but only talks to the system when something actually moved.
    ///
    /// Only the sidebar reaches the drag area. While it is docked, its navigation row lies in
    /// the drag area (BarShape in win.top.cs), so its buttons are holes and the rest of the row
    /// drags the window. The address pill is below it and needs none. A floating sidebar is a hole as a whole: the system does
    /// not pass pointer events on over the drag area, and the sidebar has to know when the
    /// pointer is on it or its peek would close under the pointer.
    /// </summary>
    private void Holes()
    {
        // Layout is still reported while the window closes, when AppWindow is
        // already gone and using it would throw.
        if (_closed || root.XamlRoot is null)
            return;

        var k = root.XamlRoot.RasterizationScale;
        var all = new List<RectInt32>();

        // Out of sight (hidden, or stepping aside for the Library) the sidebar leaves no holes, or the
        // strip would have dead spots that drag nothing.
        var items = new List<FrameworkElement>();
        if (SideShown())
        {
            items.AddRange(new FrameworkElement[] { tog, back, fwd, reload });
            if (!_dock)
                items.Add(side);
        }

        foreach (var b in items)
        {
            if (b.ActualWidth <= 0 || b.ActualHeight <= 0)
                continue;

            // Position in window coordinates; null means "relative to the window content".
            var r = b.TransformToVisual(null).TransformBounds(
                new Windows.Foundation.Rect(0, 0, b.ActualWidth, b.ActualHeight));

            all.Add(new RectInt32(
                (int)Math.Round(r.X * k),
                (int)Math.Round(r.Y * k),
                (int)Math.Round(r.Width * k),
                (int)Math.Round(r.Height * k)));
        }

        var now = all.ToArray();
        if (now.SequenceEqual(_holes))
            return;

        _holes = now;
        Microsoft.UI.Input.InputNonClientPointerSource
            .GetForWindowId(AppWindow.Id)
            .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, now);
    }

    /// <summary>Shows the selected tab's site in the address pill.</summary>
    private void ShowDom(Tab tab)
    {
        // Whether this page has saved logins decides if the key button shows (win.fill.cs).
        _ = Guard(UpdateKey, "updating the key button");

        // An empty tab shows a magnifier and a dimmed hint instead of a name: the pill is where you
        // start typing. A page shows its domain, left-aligned.
        var empty = string.IsNullOrEmpty(tab.Src);
        dom.Text = empty ? "Search..." : Dom(tab.Src);
        dom.Opacity = empty ? 0.6 : 1;
        domic.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(domb, empty ? "Search or enter address (Ctrl+L)" : tab.Src);

        // Only a web address can be copied from the button (as in Zen); Ctrl+Shift+C copies any.
        Reach(copy, AdUrl.IsWeb(tab.Src));

        // The Blocker panel and its chip are about the page shown now.
        BlkRefresh();

        NavState();
    }

    /// <summary>
    /// Dims back and forward while there is nowhere to go, as Zen does. Asked again when the history
    /// changes (HistoryChanged, win.xaml.cs) and whenever the selected tab shows (ShowDom).
    /// </summary>
    private void NavState()
    {
        var canBack = false;
        var canForward = false;

        try
        {
            if (_cur?.View.CoreWebView2 is { } core)
            {
                canBack = core.CanGoBack;
                canForward = core.CanGoForward;
            }
        }
        catch (Exception)
        {
            // A web view that is going away: both stay dimmed.
        }

        Reach(back, canBack);
        Reach(fwd, canForward);
    }

    /// <summary>
    /// Makes a button usable, or dimmed and out of reach (it takes no pointer and no keyboard focus).
    /// Not IsEnabled = false: the disabled state of the default Button style draws a box behind the
    /// icon, over any background set on the button, and nothing on the button can turn that off. This
    /// leaves the button flat as Zen's are, and gives no hover while there is nowhere to go.
    /// </summary>
    private static void Reach(Button b, bool on)
    {
        b.Opacity = on ? 1 : 0.4;
        b.IsHitTestVisible = on;
        b.IsTabStop = on;
    }

    /// <summary>"https://www.example.com/a/b" becomes "example.com"; anything else is shown as it is.</summary>
    private static string Dom(string? src)
    {
        if (string.IsNullOrEmpty(src))
            return "New Tab";

        var web = Uri.TryCreate(src, UriKind.Absolute, out var u)
            && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
        if (!web)
            return src;

        var h = u!.Host;
        return h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h;
    }

    private void domb_Click(object sender, RoutedEventArgs e)
    {
        ShowBar(true);
    }

    private async void copy_Click(object sender, RoutedEventArgs e)
    {
        await CopyLink();
    }

    /// <summary>Copies the selected tab's address, and shows a check mark for a moment.</summary>
    private async Task CopyLink()
    {
        var url = _cur?.Src;
        if (string.IsNullOrEmpty(url))
            return;

        // The clipboard can be held by another program for an instant (see Copier.Text).
        if (!Copier.Text(url))
            return;

        copyic.Glyph = "\uE73E";
        await Task.Delay(1200);
        copyic.Glyph = "\uE71B";
    }
}
