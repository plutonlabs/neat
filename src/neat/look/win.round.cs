using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;

namespace neat;

/// <summary>
/// Rounds the corners of the page. The page's fill and web views live in host, inside the frame
/// (win.xaml), but a Border does not cut its content to its rounded corners: the web view is a plain
/// rectangle drawn on top, so its square corners would stick out. They are hard to see while the
/// window colour behind them is nearly as dark as the page, and show as soon as the colour gets
/// brighter (a higher opacity, a light window).
///
/// The cut is made in the composition layer, where a rounded clip can be put on any element's
/// visual, and it applies to everything drawn inside host, the web view included. The radius is the
/// frame's own CornerRadius (r_web in app.xaml), so there is one place to change it.
///
/// The clip is on host and not on the frame itself because the frame has a TranslationTransition
/// (the Library pushes the page aside, win.lib.cs), and Windows refuses ElementCompositionPreview.
/// GetElementVisual on an element that has one ("Access denied ... has the TranslationTransition
/// property in use"). Until this was moved the cut was never made at all.
///
/// The top edge of the cut can be moved down (RoundTop, used by win.top.cs): then the top of the page
/// is cut away, the window shows there, and the page's top corners are rounded at the new edge, with
/// the same radius as the bottom ones. Nothing is laid out again; the web view is only hidden.
/// The move is made frame by frame in code (CutStep), with an ease in and out, and not with a
/// composition animation: nothing then depends on which properties of the geometry can be animated.
/// </summary>
public sealed partial class Win
{
    // The rounded shape the page is cut to. Made when host is first laid out.
    private CompositionRoundedRectangleGeometry? _cut;

    // How far down from the frame's top the cut starts, in DIPs, 0 at rest: where it is going to (_cutTop),
    // where it is now (_cutNow) and where this move began (_cutFrom, at the time _cutStart).
    private float _cutTop;
    private float _cutNow;
    private float _cutFrom;
    private long _cutStart;
    private bool _cutMoving;

    // How many times the cut failed. Windows refuses the visual now and then (while the window is
    // being resized, for one), and every resize step asks again, so only the first failure is
    // written to the log; the rest would only fill it.
    private int _cutFailures;

    private void RoundInit()
    {
        // The shape follows host as the window or the sidebar changes its size.
        host.SizeChanged += (s, e) => Round();
    }

    /// <summary>
    /// Moves the top edge of the cut down to <paramref name="top"/> DIPs below the frame's top (or back
    /// to 0), over TopAnim ms with an ease in and out. The bottom edge stays where it is. Does nothing
    /// until the cut exists (RoundReady). A move that is still going on is turned round from where it is.
    /// </summary>
    private void RoundTop(float top)
    {
        if (_cut is null)
            return;

        _cutTop = top;
        _cutFrom = _cutNow;
        _cutStart = Stopwatch.GetTimestamp();

        // Each frame of the move calls CutStep until it has arrived.
        if (!_cutMoving)
        {
            _cutMoving = true;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += CutStep;
        }
    }

    /// <summary>One frame of the move: where the edge is by now, put on the geometry.</summary>
    private void CutStep(object? sender, object e)
    {
        try
        {
            if (_closed)
            {
                CutStop();
                return;
            }

            var t = (float)(Stopwatch.GetElapsedTime(_cutStart).TotalMilliseconds / TopAnim);
            if (t >= 1f)
            {
                t = 1f;
                CutStop();
            }

            // Smoothstep: slow, fast, slow, like an ease in and out.
            var k = t * t * (3f - 2f * t);
            _cutNow = _cutFrom + (_cutTop - _cutFrom) * k;
            CutApply();
        }
        catch (Exception ex)
        {
            CutStop();
            Log.Error("look", ex, "moving the page's cut failed");
        }
    }

    private void CutStop()
    {
        if (!_cutMoving)
            return;

        _cutMoving = false;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= CutStep;
    }

    /// <summary>Puts the geometry where _cutNow says: the top edge there, the bottom edge where it was.</summary>
    private void CutApply()
    {
        if (_cut is null)
            return;

        var size = host.ActualSize;
        _cut.Offset = new Vector2(0, _cutNow);
        _cut.Size = new Vector2(size.X, Math.Max(0, size.Y - _cutNow));
    }

    /// <summary>Puts the cut back at once, with no move (the top bar gave up).</summary>
    private void RoundReset()
    {
        CutStop();
        _cutTop = 0;
        _cutNow = 0;
        CutApply();
    }

    /// <summary>True once the page's cut has been made (after host's first layout).</summary>
    private bool RoundReady => _cut is not null;

    private void Round()
    {
        // This runs from layout: an exception leaving it would end the app.
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(host);

            if (_cut is null)
            {
                _cut = visual.Compositor.CreateRoundedRectangleGeometry();
                visual.Clip = visual.Compositor.CreateGeometricClip(_cut);
                Log.Write("look", "page clip made");
            }

            var r = (float)frame.CornerRadius.TopLeft;
            CutApply();
            _cut.CornerRadius = new Vector2(r, r);

            if (_cutFailures > 0)
            {
                Log.Write("look", $"page clip works again after {_cutFailures} refusals");
                _cutFailures = 0;
            }
        }
        catch (Exception ex)
        {
            // The next size change tries again, so a refusal is not the end of the rounded corners.
            if (_cutFailures++ == 0)
                Log.Error("look", ex, "page clip refused (only the first refusal is logged; the next size change tries again)");
        }
    }
}
