using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace neat;

/// <summary>
/// Sidebar behaviour. The sidebar is one element with three states:
///   docked  - beside the page, the page shrinks to make room;
///   hidden  - gone, the page fills the window;
///   peeking - hidden, but floating over the page while the pointer rests on
///             the left edge (or on the sidebar itself).
/// Ctrl+S flips docked/hidden and the choice is remembered in settings.json.
/// The sidebar is a layer of the window itself and reaches its top edge: its first row is the
/// navigation row (logo, toggle, back, forward, reload), then the address pill (win.pill.cs).
/// </summary>
public sealed partial class Win
{
    private const double SideW = 198;   // column reserved while docked (panel + the two 6px margins)

    // Zen's top row, from the measurements read from its CSS (zen-sidebar-measurements): 36px high, with
    // 2.5px above it (docked: no padding at the top and a 2.5px margin on the row). The sidebar's own
    // border is 1px, so this much padding puts the row's top 2.5px below the top of the window, as in Zen,
    // and the 28px buttons in it (4px above and below) have their middle at 20.5.
    private const double NavTop = 1.5;
    private const double PanelW = 186;   // panel width, docked or floating: Zen's default sidebar width (SideW minus the two 6px margins)
    private const double Bite = 4;      // how far the floating panel bites into the 6px window border (top, left, bottom)
    private const int Wait = 350;       // ms the pointer may be away before a peek closes
    private const int Slide = 200;      // ms the panel takes to slide in from / out to the left edge
    private const int Fade = 120;       // ms of its fade; shorter than the slide so the panel turns solid early

    // Docked, the sidebar is just the window gradient (no panel). Floating over
    // a page it needs an opaque panel and an edge, or the page would show through.
    private readonly SolidColorBrush _clear = new(Colors.Transparent);
    private readonly SolidColorBrush _edge = new(ColorHelper.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

    // Used only if the window background is not a gradient (so there is nothing to copy).
    private readonly SolidColorBrush _solid = new(ColorHelper.FromArgb(0xFF, 0x26, 0x23, 0x2D));

    // The floating panel's brush: the window gradient, re-mapped so a given spot
    // on the panel has exactly the colour the window has at that spot.
    private readonly LinearGradientBrush _pan = new() { MappingMode = BrushMappingMode.Absolute };

    // Corner radius of the sidebar panel, read once from app.xaml.
    private double _rs;

    private bool _dock = true;
    private bool _peek;
    private bool _inSide;
    private bool _inHot;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;

    private void SideInit()
    {
        _rs = side.CornerRadius.TopLeft;

        _dock = App.Cfg.Cur.Dock;
        Layout();

        // The panel's colours depend on the window size, so keep them in step.
        root.SizeChanged += (s, e) =>
        {
            if (!_dock)
                SidePaint();
        };

        // Animations are switched on only after the first Layout(), so the
        // window does not play a slide or a fade at startup.
        side.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Fade) };
        side.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Slide) };

        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(Wait);
        t.IsRepeating = false;
        _timer = t;
        t.Tick += (s, e) =>
        {
            t.Stop();

            // Stay open while the pointer is on the sidebar or the left edge, or while the colour
            // menu or the Blocker panel (which is opened from the sidebar) is open.
            if (_peek && !_inSide && !_inHot && !_fly && !_blkOpen)
                Peek(false);
        };

        list.ContainerContentChanging += OnRow;

        // These work while focus is in the sidebar or the title bar. Whether
        // they also fire with focus inside a web page is what W5 will find out.
        Accel(VirtualKey.S, VirtualKeyModifiers.Control, Area.Window, "Toggle sidebar", () => SetDock(!_dock));
        Accel(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, Area.Window, "Show sidebar over the page", () => Peek(!_peek));

        PillInit();
    }

    /// <summary>Whether the sidebar is on screen: docked or peeking, and not stepping aside for the Library.</summary>
    private bool SideShown() => (_dock || _peek) && !_lib;

    /// <summary>
    /// Registers a shortcut for the window and adds it to the shared table (see win.keys.cs).
    /// The group and name are how the Shortcuts page in settings lists it.
    /// </summary>
    private void Accel(VirtualKey key, VirtualKeyModifiers mod, Area area, string name, Action act)
    {
        _cmds.Add(new Cmd(key, mod, act, area, name));

        var k = new KeyboardAccelerator { Key = key, Modifiers = mod };
        k.Invoked += (s, e) =>
        {
            e.Handled = true;
            act();
        };
        root.KeyboardAccelerators.Add(k);
    }

    /// <summary>Applies the current state to every piece of the window that depends on it.</summary>
    private void Layout()
    {
        // While the Library is open the sidebar steps aside, whatever its state: it slides out
        // like a hidden one does, and comes back when the Library closes (see win.lib.cs).
        var shown = SideShown();

        // Column 0 only reserves room for a docked sidebar; a peeking one
        // floats over the page and takes none. The Library does not touch it: it moves the
        // page with a translation, so the page keeps its size.
        col0.Width = new GridLength(_dock ? SideW : 0);

        // No hot zone while the Library is open, or the sidebar would float up over it.
        hot.Visibility = _dock || _lib ? Visibility.Collapsed : Visibility.Visible;

        // Hidden, the panel waits outside the left edge (the window cuts it
        // off), so showing it slides it in from the border and hiding it
        // slides it back. SideW is enough to clear it in both layouts.
        side.Translation = new Vector3(shown ? 0 : (float)-SideW, 0, 0);
        side.Opacity = shown ? 1 : 0;
        side.IsHitTestVisible = shown;

        // Out of sight, the pointer is not on it, whatever the last pointer event said.
        if (!shown)
            PillIcons(false);

        if (_dock)
        {
            // No panel: the window gradient shows straight through. The sidebar starts at the very
            // top of the window and its navigation row (36px, Zen's top row) is NavTop below the border,
            // so that it sits where Zen's does. The row lies in the drag area (TopNav in win.top.cs): the
            // empty part of it drags the window, and its buttons are carved out in Holes (win.bar.cs).
            // The content is 5px from the panel's edge on the other sides, as in Zen (its toolbox padding).
            side.Width = PanelW;
            side.Margin = new Thickness(6, 0, 6, 6);
            side.Padding = new Thickness(5, NavTop, 5, 5);
            side.CornerRadius = new CornerRadius(_rs);
            side.Background = _clear;
            side.BorderBrush = _clear;
        }
        else
        {
            // A drawer at the left edge, like Arc's. It floats over the page and bites
            // Bite pixels into the 6px border on its top, left and bottom edges, so it does
            // not sit a full border away from the window the way the docked layout does, and
            // does not touch the edge either: 6 - Bite pixels are left on those three sides.
            // All four corners are rounded. The page starts below the title bar strip, so
            // the top corners sit on the window gradient and no notch of page shows through.
            //
            // The panel grows by exactly what it bites (to the left, up and down), and the
            // padding grows with it, so the right edge and the content stay where they are
            // when docked: 6 + 5 from the left and from the bottom. From the top the
            // navigation row is 6 + 5 down as well: it has a panel edge above it now, so
            // it is not flush with the window the way the docked one is.
            side.Width = PanelW + Bite;
            side.Margin = new Thickness(6 - Bite, 6 - Bite, 0, 6 - Bite);
            side.Padding = new Thickness(5 + Bite, 5 + Bite, 5, 5 + Bite);
            side.CornerRadius = new CornerRadius(_rs);
            SidePaint();
            side.BorderBrush = _edge;
        }

        // With no sidebar beside it the page gets a margin on the left too.
        frame.Margin = new Thickness(_dock ? 0 : 6, 0, 6, 6);

        // A floating panel hides the window's grain, so it carries its own (see win.grain.cs).
        SideGrain();

        // Over the blur it also carries the window's layers (look/win.sidewash.cs).
        SideWash();

        // The Library's panel, and the page being pushed aside for it (win.lib.cs).
        LibLayout();

        // The Blocker panel stays at the page's corner, wherever the page starts now (win.blk.cs).
        BlkPlace();

        // What the drag area covers (win.top.cs) and which parts of the sidebar are click-through
        // (win.bar.cs) depend on its state. A change of state does not always cause a layout, so
        // neither is left to the layout event alone.
        BarShape();
        Holes();
    }

    /// <summary>
    /// The floating panel's background: the window gradient, opaque. A brush
    /// normally stretches over the element it paints, which would give the
    /// narrow panel a different colour than the window has at the same spot. So
    /// the colours are copied and the gradient line is expressed in the window's
    /// coordinates, shifted to where the panel sits.
    /// </summary>
    private Brush PeekBrush()
    {
        if (root.Background is not LinearGradientBrush g || root.ActualWidth <= 0 || root.ActualHeight <= 0)
            return _solid;

        // The window's own stops may be translucent (the system blur shows through them).
        // The panel floats over the page, so it takes the solid version of the same colours.
        var solid = App.Look.OpaqueStops();
        _pan.GradientStops.Clear();
        for (var i = 0; i < g.GradientStops.Count && i < solid.Length; i++)
            _pan.GradientStops.Add(new GradientStop { Color = solid[i], Offset = g.GradientStops[i].Offset });

        // Where the panel's top-left corner sits in the window: the sidebar is a layer of the
        // window and starts at its top-left corner, so this is just its margin.
        var x = side.Margin.Left;
        var y = side.Margin.Top;

        var w = root.ActualWidth;
        var h = root.ActualHeight;
        _pan.StartPoint = new Windows.Foundation.Point(g.StartPoint.X * w - x, g.StartPoint.Y * h - y);
        _pan.EndPoint = new Windows.Foundation.Point(g.EndPoint.X * w - x, g.EndPoint.Y * h - y);

        return _pan;
    }

    private void SetDock(bool on)
    {
        _dock = on;
        _peek = false;

        App.Cfg.Cur.Dock = on;
        App.Cfg.Save();

        Layout();
    }

    /// <summary>Floats the sidebar over the page, or puts it away again. Does nothing while docked.</summary>
    private void Peek(bool on)
    {
        // While the Library is open the sidebar stays out of the way.
        if (_lib || _dock || _peek == on)
            return;

        _peek = on;
        Layout();
    }

    /// <summary>Starts the countdown that closes a peek once the pointer is away.</summary>
    private void Leave()
    {
        if (_peek)
            _timer?.Start();
    }

    private void tog_Click(object sender, RoutedEventArgs e)
    {
        SetDock(!_dock);
    }

    private void hot_In(object sender, PointerRoutedEventArgs e)
    {
        _inHot = true;
        _timer?.Stop();
        Peek(true);
    }

    private void hot_Out(object sender, PointerRoutedEventArgs e)
    {
        _inHot = false;
        Leave();
    }

    private void side_In(object sender, PointerRoutedEventArgs e)
    {
        _inSide = true;
        _timer?.Stop();
        PillIcons(true);
    }

    private void side_Out(object sender, PointerRoutedEventArgs e)
    {
        _inSide = false;
        PillIcons(false);
        Leave();
    }

    // ---- tab rows ----

    /// <summary>
    /// Gives every tab row the same soft, rounded look. The 2px on the sides put a tab's highlight just
    /// inside the edges of the pill above it, as in Zen (7px from the panel's edge: 5 of padding and 2 of
    /// margin).
    /// </summary>
    private void OnRow(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (e.ItemContainer is not ListViewItem row)
            return;

        row.CornerRadius = new CornerRadius(8);
        row.Margin = new Thickness(2, 1, 2, 1);
        row.Padding = new Thickness(8, 0, 4, 0);
        row.MinHeight = 0;
    }

    private void row_In(object sender, PointerRoutedEventArgs e)
    {
        Cross(sender, Visibility.Visible);
    }

    private void row_Out(object sender, PointerRoutedEventArgs e)
    {
        Cross(sender, Visibility.Collapsed);
    }

    /// <summary>Shows or hides a row's close button.</summary>
    private static void Cross(object row, Visibility v)
    {
        if (row is not Grid g)
            return;

        foreach (var b in g.Children.OfType<Button>())
            b.Visibility = v;
    }
}
