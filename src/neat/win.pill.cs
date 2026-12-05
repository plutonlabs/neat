using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace neat;

/// <summary>
/// The address pill at the top of the sidebar (win.xaml), as in Zen: a compact pill that shows only
/// the site's domain. Clicking the domain opens the command bar (win.cmd.cs). On the right sit the
/// Blocker badge, which is always there (win.blk.cs), and three small buttons that only show while the
/// pointer is on the sidebar: copy link, the key for a saved login (win.fill.cs) and the bookmark star.
/// The domain's text is set by ShowDom (win.bar.cs).
/// </summary>
public sealed partial class Win
{
    private const int PillFade = 150;   // ms the pill's small buttons take to fade in and out

    private void PillInit()
    {
        PillIcons(false);

        // The fade is switched on only after the first state is set, so nothing fades at startup
        // (the same as the sidebar's own animations, see SideInit).
        foreach (var b in new[] { copy, keybtn, star })
            b.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(PillFade) };
    }

    /// <summary>
    /// Shows or hides the pill's small buttons: the pointer being on the sidebar shows them. Hidden
    /// ones are also taken out of reach, as Zen does with its own: they take no clicks and no keyboard
    /// focus, so nothing can press a button that is not there. The key button's own Visibility (only on
    /// a page with a saved login, UpdateKey in win.fill.cs) is left alone.
    /// </summary>
    private void PillIcons(bool on)
    {
        foreach (var b in new[] { copy, keybtn, star })
        {
            b.Opacity = on ? 1 : 0;
            b.IsHitTestVisible = on;
            b.IsTabStop = on;
        }
    }
}
