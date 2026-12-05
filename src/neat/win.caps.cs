using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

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

    private bool _caps;         // the spike is on
    private bool _capsShown;    // the caption buttons are shown now
    private int _capsDwell;     // ms the pointer has been where it asks for a change
    private bool _capsSawEdge;  // XAML has reported the pointer in the top band since the last switch
    private bool _capsSawZone;  // XAML has reported the pointer over the button zone since the last switch
    private DispatcherQueueTimer? _capsTimer;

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
            if (_caps && !_closed && e.DidSizeChange)
                Log.Write("bar", "caps: window size changed; " + CapsInfo());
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

        Log.Write("bar", $"caps: {(shown ? "show" : "hide")} took {Environment.TickCount64 - started} ms; before [{before}] right after [{CapsInfo()}]");

        // Layout runs after this call returns; a shift of the client area shows in the numbers then.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_closed)
                Log.Write("bar", "caps: after layout [" + CapsInfo() + "]");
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
            if (!CapsPointer(out var x, out var y))
                return;

            var k = root.XamlRoot?.RasterizationScale ?? 1;
            var band = CapsEdge;
            if (_capsShown)
                band = Math.Max(CapsBand, AppWindow.TitleBar.Height / k);

            // Negative numbers are above or left of the window, beyond its right or bottom is outside too.
            var inside = x >= CapsSkip && x <= root.ActualWidth && y >= 0 && y <= band;

            // Hidden: the pointer asks for a change by being inside. Shown: by being outside.
            var asks = _capsShown ? !inside : inside;
            _capsDwell = asks ? _capsDwell + CapsTick : 0;
            if (_capsDwell < CapsDelay)
                return;

            _capsDwell = 0;
            Log.Write("bar", $"caps: pointer {(inside ? "rests on the top band" : "is away from the top band")} at {x:0},{y:0} (band {band:0})");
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
            return $"option={tb.PreferredHeightOption} height={tb.Height} left={tb.LeftInset} right={tb.RightInset}"
                + $" client={c.Width}x{c.Height} root={root.ActualWidth:0}x{root.ActualHeight:0} page={frame.ActualWidth:0}x{frame.ActualHeight:0}";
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

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CapsPoint p);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hwnd, ref CapsPoint p);

    /// <summary>The pointer's place in the window's content, in DIPs from its top-left corner.</summary>
    private bool CapsPointer(out double x, out double y)
    {
        x = 0;
        y = 0;

        if (root.XamlRoot is null || !GetCursorPos(out var p))
            return false;

        if (!ScreenToClient(WinRT.Interop.WindowNative.GetWindowHandle(this), ref p))
            return false;

        var k = root.XamlRoot.RasterizationScale;
        x = p.X / k;
        y = p.Y / k;
        return true;
    }
}
