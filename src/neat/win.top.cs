using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace neat;

/// <summary>
/// The top of the window, as in Zen. At rest the title bar is only a thin strip (<see cref="TopRest"/>
/// DIPs): the page starts below it and the system's minimize / maximize / close buttons are not shown.
/// When the pointer rests on the top edge for <see cref="TopDelay"/> ms, the top of the page is cut
/// away and, once that has finished, the buttons appear in the room it leaves. Once the pointer has been
/// away for the same time it all goes back: the buttons go at once and the page's top comes back, so the
/// buttons are never over the page. The page does not move or resize while this happens, it is only cut.
///
/// The "bar" has no background of its own. What shows where the page was cut is the window itself:
/// the gradient, the grain and the margin round the page, the same layers that are behind the sidebar
/// (look/win.wash.cs, look/win.grain.cs). So the bar cannot differ in colour or grain from the window.
/// The cut is the page's own rounded clip (look/win.round.cs), whose top edge is moved down to the bottom
/// of the bar over TopAnim ms with an ease in and out (RoundTop): the page then has rounded top corners under the bar,
/// of the same radius as its bottom ones, as in Zen.
///
/// The buttons are drawn by the system, and XAML cannot show or hide them. They are shown and hidden by
/// switching AppWindowTitleBar.PreferredHeightOption between Standard and Collapsed (tested in the
/// spike this replaces).
///
/// The pointer is looked at with a timer (GetCursorPos) and not with pointer events: the system owns the
/// title bar area and XAML is not told about the pointer over it. The pixels of a restored window's top
/// resize border belong to the window and count as the top edge.
///
/// The drag area follows what is on screen (BarShape): the sidebar's navigation row while the sidebar is
/// docked, the whole top while the bar is shown, otherwise the resting strip.
///
/// Where the title bar cannot be customised (IsCustomizationSupported), or the cut cannot be made, none
/// of this runs and the title bar stays the 32px row it was.
/// </summary>
public sealed partial class Win
{
    /// <summary>Height of the strip at the top of the window when nothing is shown, in DIPs.</summary>
    private const double TopRest = 8;

    // The old title bar row, kept where the title bar cannot be customised.
    private const double TopLegacy = 32;

    // Height of the bar when it is shown, in DIPs: the page is cut away down to here. The system's buttons
    // (32 DIPs high) are at the top of it, and the sidebar's navigation row is centred in it (NavTop in
    // win.side.cs puts its middle at BarH / 2), so the row sits a few pixels below the middle of the buttons,
    // as it does in Zen. A taller bar from the system (Tall is 48) wins.
    private const double BarH = 40;

    // The part of the drag area over a docked sidebar: its navigation row (30px) and the room around it.
    private const double TopNav = 36;

    // The bar's height now, in DIPs. The page is cut from the top of the window down to here.
    private double _topH = BarH;

    // The part at the right where the system draws the buttons, and the flyout it hangs below the maximize
    // button (snap layouts): a pointer that went down from the buttons into it must not close the bar.
    private const double TopZone = 150;
    private const double TopFly = 340;
    private const double TopFlyH = 280;

    private const int TopDelay = 200;   // ms the pointer must rest before the bar shows, and be away before it hides
    private const int TopTick = 50;     // ms between looks at the pointer
    private const int TopCool = 300;    // ms after a switch in which the pointer is not read
    private const int TopAnim = 150;    // ms the page's top edge takes to go down and to come back
    private const int TopSettle = 150;  // ms after the buttons come or go in which the pointer is not read

    private bool _topOn;                // the title bar can be customised and this is running
    private bool _topShown;             // the bar is out (the page's top is cut, or on its way)
    private bool _topBtn;               // the system's buttons are shown: only once the bar is out
    private bool _topActive = true;     // the window is the active one
    private bool _topAsking;            // the pointer is where it asks for a change
    private bool _topOnBtn;             // the pointer has been on the buttons and is still on them or the flyout below
    private int _topDwell;              // ms the pointer has been where it asks for a change
    private int _topCoolLeft;           // ms left of the pause after a switch
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _topTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _topBtnTimer;   // fires once, when the bar has come out

    private void TopInit()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            Log.Write("bar", "top: title bar customization is not supported here, the title bar stays a 32px row");
            toprow.Height = new GridLength(TopLegacy);
            BarShape();
            return;
        }

        _topOn = true;
        toprow.Height = new GridLength(TopRest);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        BarShape();

        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(TopTick);
        t.IsRepeating = true;
        t.Tick += (s, e) => TopLook();
        _topTimer = t;
        t.Start();

        // Fires once, TopAnim ms after the bar began to come out, to bring the buttons.
        var b = DispatcherQueue.CreateTimer();
        b.Interval = TimeSpan.FromMilliseconds(TopAnim);
        b.IsRepeating = false;
        b.Tick += (s, e) => TopButtons(true);
        _topBtnTimer = b;

        // An inactive window does not show the bar, and puts it away (Zen does the same).
        Activated += (s, e) => TopActive(e.WindowActivationState != WindowActivationState.Deactivated);

        // Maximizing or restoring moves the top edge: the pointer is not trusted for a moment.
        AppWindow.Changed += (s, e) =>
        {
            if (_closed || !_topOn || !(e.DidPresenterChange || e.DidSizeChange))
                return;

            _topAsking = false;
            _topDwell = 0;
            _topCoolLeft = TopCool;

            if (e.DidPresenterChange)
                Log.Write("bar", "top: window state changed; " + TopInfo());
        };

        Log.Write("bar", "top: on; " + TopInfo());
        Log.Write("bar", "top: geometry " + TopGeometry());
    }

    /// <summary>
    /// Goes back to the title bar as it was: buttons always shown, a 32px row. Used when something the
    /// hidden bar needs does not work, so that the window is never left without its buttons.
    /// </summary>
    private void TopGiveUp(Exception? ex, string why)
    {
        if (ex is not null)
            Log.Error("bar", ex, "top: " + why + "; the title bar stays as it was");
        else
            Log.Write("bar", "top: " + why + "; the title bar stays as it was");

        _topOn = false;
        _topTimer?.Stop();
        _topBtnTimer?.Stop();

        // Each step alone, so that one that fails cannot keep the others from happening: above all, the
        // window must get its buttons back.
        try
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        }
        catch (Exception)
        {
            // Nothing more can be done for the buttons.
        }

        try
        {
            // The page's top must not stay cut away.
            RoundReset();
        }
        catch (Exception)
        {
            // The page keeps its top as it is.
        }

        try
        {
            toprow.Height = new GridLength(TopLegacy);
            BarShape();
        }
        catch (Exception)
        {
            // The row keeps its height.
        }
    }

    /// <summary>Stops the timer. Called when the window closes (see _closed).</summary>
    private void TopStop()
    {
        _topTimer?.Stop();
        _topBtnTimer?.Stop();
    }

    private void TopActive(bool on)
    {
        if (_closed || !_topOn)
            return;

        _topActive = on;
        _topAsking = false;
        _topDwell = 0;
        _topCoolLeft = TopCool;

        if (!on)
            TopShow(false);
    }

    /// <summary>
    /// Full screen has no title bar: the bar is put away, the strip goes (the page gets the whole
    /// window) and nothing is watched until the window is normal again.
    /// </summary>
    private void TopFull()
    {
        if (_closed || !_topOn)
            return;

        _topAsking = false;
        _topDwell = 0;
        _topCoolLeft = TopCool;

        if (_full)
        {
            TopShow(false);
            toprow.Height = new GridLength(0);
        }
        else
        {
            toprow.Height = new GridLength(TopRest);

            // Leaving full screen may bring the system's own title bar back.
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
            _topBtn = false;
        }

        BarShape();
    }

    /// <summary>
    /// The drag area is the element "bar" (SetTitleBar in BarInit); what it covers follows what is on
    /// screen. The sidebar's navigation row, while the sidebar is docked: the buttons in it are carved out
    /// in Holes (win.bar.cs). The whole top, while the bar is shown. Otherwise the resting strip.
    /// </summary>
    private void BarShape()
    {
        if (_closed)
            return;

        var docked = _dock && SideShown();

        if (!_topOn)
        {
            // The old title bar: a row across the window.
            bar.HorizontalAlignment = HorizontalAlignment.Stretch;
            bar.Width = double.NaN;
            bar.Height = TopLegacy;
        }
        else if (_topShown)
        {
            bar.HorizontalAlignment = HorizontalAlignment.Stretch;
            bar.Width = double.NaN;
            bar.Height = _topH;
        }
        else if (docked)
        {
            bar.HorizontalAlignment = HorizontalAlignment.Left;
            bar.Width = SideW;
            bar.Height = TopNav;
        }
        else
        {
            bar.HorizontalAlignment = HorizontalAlignment.Stretch;
            bar.Width = double.NaN;
            bar.Height = TopRest;
        }
    }

    /// <summary>
    /// Looks at the pointer. Hidden: it must rest on the top edge, right of a docked sidebar. Shown: it must
    /// stay in the bar, or in the flyout the system hangs below the maximize button. Either way it has to
    /// stay so for TopDelay ms before anything changes, so a pointer that only passes by does not make the
    /// bar flash.
    /// </summary>
    private void TopLook()
    {
        if (_closed)
        {
            _topTimer?.Stop();
            return;
        }

        if (!_topOn || !_topActive || _full)
            return;

        try
        {
            // Right after a switch the title bar settles (a restored window may move its content by a few
            // pixels). The pointer is not read meanwhile, so a shift cannot flip the switch back.
            if (_topCoolLeft > 0)
            {
                _topCoolLeft -= TopTick;
                return;
            }

            if (!TopPointer(out var x, out var y, out var top))
                return;

            var k = root.XamlRoot?.RasterizationScale ?? 1;
            var w = root.ActualWidth;
            var left = _dock && SideShown() ? SideW : 0;

            // The pointer is over the window when it is inside it sideways and not above its top edge.
            // y can be negative at the very top of a restored window: the pixels of its resize border
            // belong to the window, not to its content, and they count as the edge.
            var over = x >= 0 && x <= w && top >= 0;

            bool inside;
            double band;
            if (_topShown)
            {
                band = Math.Max(_topH, AppWindow.TitleBar.Height / k);

                var onBtn = over && x >= w - TopZone && y <= band;
                var inFly = over && _topOnBtn && x >= w - TopFly && y <= band + TopFlyH;
                _topOnBtn = onBtn || inFly;

                inside = over && ((x >= left && y <= band) || inFly);
            }
            else
            {
                band = TopRest;
                _topOnBtn = false;
                inside = over && x >= left && y <= band;
            }

            // Hidden: the pointer asks for a change by being inside. Shown: by being outside.
            var asks = _topShown ? !inside : inside;

            if (asks && !_topAsking)
                Log.Write("bar", $"top: pointer starts asking to {(_topShown ? "hide" : "show")} at x={x:0} y={y:0} top={top:0} (band {band:0})");
            else if (!asks && _topAsking && _topDwell < TopDelay)
                Log.Write("bar", $"top: pointer stopped asking after {_topDwell} ms at x={x:0} y={y:0} top={top:0} (band {band:0})");
            _topAsking = asks;

            _topDwell = asks ? _topDwell + TopTick : 0;
            if (_topDwell < TopDelay)
                return;

            Log.Write("bar", $"top: pointer {(inside ? "rests on the top edge" : "is away from the bar")} at x={x:0} y={y:0} top={top:0} (band {band:0})");
            TopShow(!_topShown);
        }
        catch (Exception ex)
        {
            // A timer tick that throws would end the app. Better a window without the hidden bar.
            TopGiveUp(ex, "looking at the pointer failed");
        }
    }

    /// <summary>
    /// Shows or hides the bar. Showing: the page's top goes down first, and the system's buttons come when
    /// it has finished (TopButtons, from a timer). Hiding: the buttons go at once and the page's top comes
    /// back, so the buttons are never over the page.
    /// </summary>
    private void TopShow(bool on)
    {
        if (_closed || !_topOn || _topShown == on)
            return;

        // Without the cut there would be buttons over the page and nothing behind them. It is made after
        // the frame's first layout, which is long before the pointer can have rested on the edge.
        if (!RoundReady)
        {
            if (on)
                Log.Write("bar", "top: the page's cut is not ready, the bar is not shown");
            return;
        }

        _topShown = on;
        _topAsking = false;
        _topOnBtn = false;
        _topDwell = 0;
        _topCoolLeft = TopCool;

        if (on)
        {
            TopSlide(true);
            _topBtnTimer?.Start();
        }
        else
        {
            _topBtnTimer?.Stop();
            TopButtons(false);
            TopSlide(false);
        }

        BarShape();
        Log.Write("bar", $"top: {(on ? "show" : "hide")}; " + TopInfo());
    }

    /// <summary>Shows or hides the system's three buttons, and logs what the title bar looks like around it.</summary>
    private void TopButtons(bool on)
    {
        if (_closed || !_topOn || _topBtn == on)
            return;

        // The pointer may have left before the bar was out; then the buttons never come.
        if (on && !_topShown)
            return;

        AppWindow.TitleBar.PreferredHeightOption = on ? TitleBarHeightOption.Standard : TitleBarHeightOption.Collapsed;
        _topBtn = on;

        // The title bar settles after this (a restored window may move its content by a few pixels).
        _topCoolLeft = Math.Max(_topCoolLeft, TopSettle);

        Log.Write("bar", $"top: buttons {(on ? "shown" : "hidden")}; " + TopInfo());

        // Layout runs after this call returns. The system says what height its buttons really have, and a
        // shift of the content shows in the numbers then.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_closed || !_topOn)
                return;

            if (on && _topShown)
            {
                var h = AppWindow.TitleBar.Height / (root.XamlRoot?.RasterizationScale ?? 1);
                if (h > _topH + 0.5)
                {
                    Log.Write("bar", $"top: the system's bar is {h:0.#} DIPs high, taller than {_topH:0.#}");
                    _topH = h;
                    BarShape();
                    TopSlide(true);
                }
            }

            Log.Write("bar", "top: after layout [" + TopInfo() + "] geometry " + TopGeometry());
        });
    }

    /// <summary>
    /// Moves the top edge of the page's cut down to the bar's bottom edge (the page starts TopRest below
    /// the top of the window, so that much of the bar is already clear of it) or back to nothing.
    /// </summary>
    private void TopSlide(bool on)
    {
        try
        {
            RoundTop(on ? (float)Math.Max(0, _topH - TopRest) : 0f);
        }
        catch (Exception ex)
        {
            TopGiveUp(ex, "moving the page's cut failed");
        }
    }

    /// <summary>The numbers worth looking at in the log, on one line.</summary>
    private string TopInfo()
    {
        try
        {
            var tb = AppWindow.TitleBar;
            var c = AppWindow.ClientSize;
            var state = AppWindow.Presenter is OverlappedPresenter op ? op.State.ToString() : AppWindow.Presenter.Kind.ToString();
            return $"state={state} option={tb.PreferredHeightOption} bar={_topShown} buttons={_topBtn} height={tb.Height} left={tb.LeftInset} right={tb.RightInset}"
                + $" client={c.Width}x{c.Height} root={root.ActualWidth:0}x{root.ActualHeight:0} page={frame.ActualWidth:0}x{frame.ActualHeight:0}";
        }
        catch (Exception ex)
        {
            return "unavailable: " + ex.GetType().Name;
        }
    }

    /// <summary>
    /// Where the window is on the screen and where its content starts inside it, in physical pixels.
    /// topGap is how far below the window's top edge the content begins: if it changes when the bar
    /// shows or hides, the content moved.
    /// </summary>
    private string TopGeometry()
    {
        try
        {
            var h = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (!TopWindowRect(h, out var r))
                return "window rectangle unavailable";

            var o = new TopPoint();
            if (!TopClientToScreen(h, ref o))
                return "client origin unavailable";

            return $"window=({r.Left},{r.Top})-({r.Right},{r.Bottom}) clientOrigin=({o.X},{o.Y}) topGap={o.Y - r.Top} leftGap={o.X - r.Left}";
        }
        catch (Exception ex)
        {
            return "unavailable: " + ex.GetType().Name;
        }
    }

    // ---- the pointer, in window coordinates ----

    [StructLayout(LayoutKind.Sequential)]
    private struct TopPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TopRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // The names are Top... so they cannot meet the spike's, should its file still be in the project.
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")]
    private static extern bool TopCursor(out TopPoint p);

    [DllImport("user32.dll", EntryPoint = "ScreenToClient")]
    private static extern bool TopScreenToClient(IntPtr hwnd, ref TopPoint p);

    [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
    private static extern bool TopClientToScreen(IntPtr hwnd, ref TopPoint p);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool TopWindowRect(IntPtr hwnd, out TopRect r);

    /// <summary>
    /// The pointer's place in the window's content, in DIPs from its top-left corner (x, y; y is negative
    /// over the top resize border of a restored window), and how far it is below the window's own top
    /// edge (top; negative above the window).
    /// </summary>
    private bool TopPointer(out double x, out double y, out double top)
    {
        x = 0;
        y = 0;
        top = 0;

        if (root.XamlRoot is null || !TopCursor(out var screen))
            return false;

        var h = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!TopWindowRect(h, out var r))
            return false;

        var p = screen;
        if (!TopScreenToClient(h, ref p))
            return false;

        var k = root.XamlRoot.RasterizationScale;
        x = p.X / k;
        y = p.Y / k;
        top = (screen.Y - r.Top) / k;
        return true;
    }
}
