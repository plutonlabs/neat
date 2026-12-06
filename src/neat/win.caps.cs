using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace neat;

/// <summary>
/// The system caption buttons (minimize / maximize / close) and when they are visible.
///
/// This is a spike (step 1 of putting the address bar in the sidebar and turning the title bar into a
/// hidden overlay, as in Zen). It changes no layout and, until F9 is pressed, no behaviour. It exists to
/// answer one question before anything is built on it: can the caption buttons be shown and hidden at
/// run time by switching AppWindowTitleBar.PreferredHeightOption between Collapsed and Standard
/// (option A), or not (then option B, buttons of our own, or C, buttons always shown)?
///
/// F9 turns the spike on and off. While it is on:
///   - the caption buttons are hidden (option Collapsed);
///   - the pointer resting on the top edge of the page column for <see cref="CapsDelay"/> ms shows them
///     (option Standard);
///   - the pointer being away from the top band for the same time hides them again.
///
/// The pointer is looked at with a timer (GetCursorPos) rather than with pointer events, on purpose: the
/// system owns the title bar area, and XAML may not be told about the pointer over it at all. The log
/// (tag "bar") says whether XAML hears the pointer in the top band and over the button zone, so the two
/// ways can be compared. Every switch logs the title bar's numbers before, right after and after layout,
/// so a flicker or a shift of the client area shows up in the log.
///
/// Version 2: the pointer test now counts the pixels of a restored window's resize border at the top
/// (they are the window's, not the content's, and v1 missed them), the pointer is not read for 300 ms after
/// a switch, and the log says much more: the window's state, its rectangle and where its client area
/// starts (so a shift on a switch shows), and every time the pointer starts or stops asking for a switch.
///
/// F9 only works while focus is in the window's own controls (the sidebar, the bar), not inside a page,
/// and it is not in the shortcut table (win.keys.cs) so it does not show on the Shortcuts page.
/// </summary>
public sealed partial class Win
{
    // How far down from the window's top the pointer must be to count as "on the top edge", in DIPs.
    private const double CapsEdge = 6;

    // The part of the edge that does not count: the sidebar's column. The strip will only cover the page.
    private const double CapsSkip = SideW;

    // Height of the band that keeps the buttons shown, used when the system does not report one.
    private const double CapsBand = 32;

    // Width of the zone at the right where the system draws the buttons, only used for the log.
    private const double CapsZone = 150;

    private const int CapsDelay = 200;   // ms the pointer must rest before the buttons show, and be away before they hide
    private const int CapsTick = 50;     // ms between looks at the pointer
    private const int CapsCool = 300;    // ms after a switch in which the pointer is not read
    private const int CapsSampleMax = 300;   // how many pointer samples are written to the log in all

    private bool _caps;         // the spike is on
    private bool _capsShown;    // the caption buttons are shown now
    private int _capsDwell;     // ms the pointer has been where it asks for a change
    private int _capsCool;      // ms left of the pause after a switch
    private bool _capsAsking;   // the pointer is where it asks for a change
    private int _capsTicks;     // looks at the pointer so far
    private int _capsSamples;   // pointer samples written to the log so far
    private bool _capsSawEdge;  // XAML has reported the pointer in the top band since the last switch
    private bool _capsSawZone;  // XAML has reported the pointer over the button zone since the last switch
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _capsTimer;

    private void CapsInit()
    {
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(CapsTick);
        t.IsRepeating = true;
        t.Tick += (s, e) => CapsLook();
        _capsTimer = t;

        // Registered here and not through Accel(): it is temporary, and Accel() would list it on the
        // Shortcuts page in settings.
        var k = new KeyboardAccelerator { Key = VirtualKey.F9 };
        k.Invoked += (s, e) =>
        {
            e.Handled = true;
            CapsSpike(!_caps);
        };
        root.KeyboardAccelerators.Add(k);

        // Only listens; says whether XAML ever hears the pointer where the system draws the title bar.
        root.PointerMoved += (s, e) => CapsMoved(e);

        // A shift of the client area would show up here as a size change.
        AppWindow.Changed += (s, e) =>
        {
            if (_caps && !_closed && (e.DidSizeChange || e.DidPresenterChange))
                Log.Write("bar", $"caps: window {(e.DidPresenterChange ? "presenter" : "size")} changed; " + CapsInfo());
        };
    }

    /// <summary>Turns the spike on (buttons hidden, pointer watched) or off (buttons back, timer stopped).</summary>
    private void CapsSpike(bool on)
    {
        if (_closed || _caps == on)
            return;

        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            Log.Write("bar", "caps: title bar customization is not supported here, spike not started");
            return;
        }

        _caps = on;
        _capsDwell = 0;

        if (on)
        {
            Log.Write("bar", "caps: spike on; " + CapsInfo());
            Log.Write("bar", "caps: geometry " + CapsGeometry());
            CapsShow(false);
            _capsTimer?.Start();
        }
        else
        {
            _capsTimer?.Stop();
            CapsShow(true);
            Log.Write("bar", "caps: spike off");
        }
    }

    /// <summary>Shows or hides the caption buttons, and logs what the title bar looks like around it.</summary>
    private void CapsShow(bool shown)
    {
        var before = CapsInfo();
        var started = Environment.TickCount64;

        AppWindow.TitleBar.PreferredHeightOption = shown ? TitleBarHeightOption.Standard : TitleBarHeightOption.Collapsed;
        _capsShown = shown;
        _capsSawEdge = false;
        _capsSawZone = false;
        _capsAsking = false;
        _capsDwell = 0;
        _capsCool = CapsCool;

        Log.Write("bar", $"caps: {(shown ? "show" : "hide")} took {Environment.TickCount64 - started} ms; before [{before}] right after [{CapsInfo()}]");

        // Layout runs after this call returns; a shift of the client area shows in the numbers then.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_closed)
                Log.Write("bar", "caps: after layout [" + CapsInfo() + "] geometry " + CapsGeometry());
        });
    }

    /// <summary>
    /// Looks at the pointer. Hidden: it must rest on the top edge of the page column. Shown: it must stay
    /// within the band the buttons are in. Either way it has to stay that way for CapsDelay ms before
    /// anything changes, so a pointer that only passes by does not make the buttons flash.
    /// </summary>
    private void CapsLook()
    {
        if (_closed || !_caps)
        {
            _capsTimer?.Stop();
            return;
        }

        try
        {
            _capsTicks++;

            // Right after a switch the title bar settles (a restored window may move its client area by a
            // few pixels). The pointer is not read meanwhile, so a shift cannot flip the switch back.
            if (_capsCool > 0)
            {
                _capsCool -= CapsTick;
                return;
            }

            if (!CapsPointer(out var x, out var y, out var top))
                return;

            var k = root.XamlRoot?.RasterizationScale ?? 1;
            var band = CapsEdge;
            if (_capsShown)
                band = Math.Max(CapsBand, AppWindow.TitleBar.Height / k);

            // The pointer is over the window when it is inside it sideways and not above its top edge.
            // y can be negative at the very top of a restored window: the pixels of its resize border
            // belong to the window, not to its content, and they count as the edge.
            var over = x >= 0 && x <= root.ActualWidth && top >= 0;
            var inside = over && x >= CapsSkip && y <= band;

            // Hidden: the pointer asks for a change by being inside. Shown: by being outside.
            var asks = _capsShown ? !inside : inside;

            if (asks && !_capsAsking)
                Log.Write("bar", $"caps: pointer starts asking to {(_capsShown ? "hide" : "show")} at x={x:0} y={y:0} top={top:0} (band {band:0})");
            else if (!asks && _capsAsking && _capsDwell < CapsDelay)
                Log.Write("bar", $"caps: pointer stopped asking after {_capsDwell} ms at x={x:0} y={y:0} top={top:0} (band {band:0})");
            _capsAsking = asks;

            // A few samples while the pointer is near the top, to see where it really is.
            if (over && top <= 40 && _capsTicks % 10 == 0 && _capsSamples < CapsSampleMax)
            {
                _capsSamples++;
                Log.Write("bar", $"caps: sample x={x:0} y={y:0} top={top:0} band={band:0} inside={inside} asks={asks} dwell={_capsDwell} buttons={(_capsShown ? "shown" : "hidden")}");
            }

            _capsDwell = asks ? _capsDwell + CapsTick : 0;
            if (_capsDwell < CapsDelay)
                return;

            Log.Write("bar", $"caps: pointer {(inside ? "rests on the top band" : "is away from the top band")} at x={x:0} y={y:0} top={top:0} (band {band:0})");
            CapsShow(!_capsShown);
        }
        catch (Exception ex)
        {
            // A timer tick that throws would end the app; the spike is only a test.
            Log.Error("bar", ex, "caps: looking at the pointer failed, spike stopped");
            _caps = false;
            _capsTimer?.Stop();
        }
    }

    /// <summary>Notes the first time XAML hears the pointer in the top band and over the button zone.</summary>
    private void CapsMoved(PointerRoutedEventArgs e)
    {
        if (!_caps || _closed)
            return;

        var p = e.GetCurrentPoint(root).Position;

        if (!_capsSawEdge && p.Y <= CapsEdge)
        {
            _capsSawEdge = true;
            Log.Write("bar", $"caps: XAML hears the pointer in the top band at {p.X:0},{p.Y:0} (buttons {(_capsShown ? "shown" : "hidden")})");
        }

        if (!_capsSawZone && p.Y <= CapsBand && p.X >= root.ActualWidth - CapsZone)
        {
            _capsSawZone = true;
            Log.Write("bar", $"caps: XAML hears the pointer over the button zone at {p.X:0},{p.Y:0} (buttons {(_capsShown ? "shown" : "hidden")})");
        }
    }

    /// <summary>The numbers worth comparing before and after a switch, on one line.</summary>
    private string CapsInfo()
    {
        try
        {
            var tb = AppWindow.TitleBar;
            var c = AppWindow.ClientSize;
            var state = AppWindow.Presenter is OverlappedPresenter op ? op.State.ToString() : AppWindow.Presenter.Kind.ToString();
            return $"state={state} option={tb.PreferredHeightOption} height={tb.Height} left={tb.LeftInset} right={tb.RightInset}"
                + $" client={c.Width}x{c.Height} root={root.ActualWidth:0}x{root.ActualHeight:0} page={frame.ActualWidth:0}x{frame.ActualHeight:0}";
        }
        catch (Exception ex)
        {
            return "unavailable: " + ex.GetType().Name;
        }
    }

    /// <summary>
    /// Where the window is on the screen and where its content starts inside it, in physical pixels.
    /// topGap is how far below the window's top edge the content begins: if it changes when the buttons
    /// show or hide, the content moved.
    /// </summary>
    private string CapsGeometry()
    {
        try
        {
            var h = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (!GetWindowRect(h, out var r))
                return "window rectangle unavailable";

            var o = new CapsPoint();
            if (!ClientToScreen(h, ref o))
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
    private struct CapsPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CapsRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CapsPoint p);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hwnd, ref CapsPoint p);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref CapsPoint p);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out CapsRect r);

    /// <summary>
    /// The pointer's place in the window's content, in DIPs from its top-left corner (x, y; y is negative
    /// over the top resize border of a restored window), and how far it is below the window's own top
    /// edge (top; negative above the window).
    /// </summary>
    private bool CapsPointer(out double x, out double y, out double top)
    {
        x = 0;
        y = 0;
        top = 0;

        if (root.XamlRoot is null || !GetCursorPos(out var screen))
            return false;

        var h = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!GetWindowRect(h, out var r))
            return false;

        var p = screen;
        if (!ScreenToClient(h, ref p))
            return false;

        var k = root.XamlRoot.RasterizationScale;
        x = p.X / k;
        y = p.Y / k;
        top = (screen.Y - r.Top) / k;
        return true;
    }
}
