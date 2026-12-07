using Microsoft.UI.Xaml;

namespace neat;

/// <summary>
/// The address pill at the top of the sidebar (win.xaml), as in Zen: a compact pill that shows only
/// the site's domain, left-aligned. Clicking the domain opens the command bar (win.cmd.cs). On the right
/// sit the Blocker badge, which is always there (win.blk.cs), and a group of three small buttons (pillhot)
/// that only show while the pointer is on the sidebar: copy link, the key for a saved login
/// (win.fill.cs) and the bookmark star. The domain's text is set by ShowDom (win.bar.cs).
/// </summary>
public sealed partial class Win
{
    private const int PillFade = 150;   // ms the small buttons take to fade in and out

    private bool _pillHot;              // the pointer is on the sidebar
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pillTimer;

    private void PillInit()
    {
        // Fires once, after a fade out, to give the group's room back to the domain.
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(PillFade);
        t.IsRepeating = false;
        t.Tick += (s, e) =>
        {
            if (!_pillHot)
                pillhot.Visibility = Visibility.Collapsed;
        };
        _pillTimer = t;

        PillIcons(false);

        // The fade is switched on only after the first state is set, so nothing fades at startup
        // (the same as the sidebar's own animations, see SideInit).
        pillhot.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(PillFade) };
    }

    /// <summary>
    /// Shows or hides the pill's small buttons: the pointer being on the sidebar shows them. As in Zen
    /// they take no room while hidden (Collapsed, after the fade out), so the domain can be as long as
    /// the pill allows. Hidden ones also take no clicks. The key button's own Visibility (only on a page
    /// with a saved login, UpdateKey in win.fill.cs) is left alone: it is inside the group.
    /// </summary>
    private void PillIcons(bool on)
    {
        _pillHot = on;

        if (on)
        {
            _pillTimer?.Stop();
            pillhot.Visibility = Visibility.Visible;
            pillhot.IsHitTestVisible = true;

            // After this layout, so that the group is seen at 0 first and then fades in.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_pillHot && !_closed)
                    pillhot.Opacity = 1;
            });
        }
        else
        {
            pillhot.Opacity = 0;
            pillhot.IsHitTestVisible = false;
            _pillTimer?.Start();
        }
    }
}
