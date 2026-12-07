using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using Windows.System;

namespace neat;

public sealed partial class Win : Window
{
    private readonly ObservableCollection<Tab> _tabs = new();
    private Tab? _cur;

    public Win()
    {
        InitializeComponent();

        Title = "NEAT Browser";

        var geo = App.Cfg.Cur.Geo;
        AppWindow.Resize(new SizeInt32(geo.W, geo.H));
        Closed += OnClosed;

        // The system blur has to be on before the first Paint (look/win.paint.cs), because
        // that decides whether the window colour is translucent (see look/backdrop.cs).
        Backdrop.Apply(this);

        BarInit();
        TopInit();

        list.ItemsSource = _tabs;
        SideInit();
        KeysInit();
        PaintInit();
        RoundInit();
        LibInit();
        BlkInit();
        FpInit();
        ExtInit();
        CwsInit();

        // The first tab opens once the window is up.
        root.Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (App.Cfg.Cur.Geo.Max && AppWindow.Presenter is OverlappedPresenter p)
            p.Maximize();

        // Watches for the UI thread getting stuck (see Heartbeat in web/log.cs).
        // The queue is taken here, on the UI thread, and used from the timer's thread.
        var ui = DispatcherQueue;
        Heartbeat.Start(a => ui.TryEnqueue(() => a()));

        var tab = await StartTabs();

        var core = tab.View.CoreWebView2;
        if (core is not null)
        {
            var ver = core.Environment.BrowserVersionString;
            WebVer = ver;   // for the settings window's About page (win.opts.cs)
            var src = Env.UsesFixed ? "bundled runtime" : "system runtime";
            Log.Write("webview", $"WebView2 {ver} ({src}), extensions {(Ext.Can ? "on" : "off")}");
        }
    }

    /// <summary>Remembers the window size (and whether it was maximized) for next time.</summary>
    private void OnClosed(object sender, WindowEventArgs e)
    {
        // A normal exit leaves this line; a crash does not.
        Log.Write("app", "window closed normally");
        Heartbeat.Stop();

        // The open tabs are kept for the next start before anything is taken apart.
        SaveSession();

        // Logins that were held in memory are let go.
        ForgetLogins();

        // A closed window must stop repainting itself when the colour changes.
        App.Look.Changed -= Paint;

        // XAML keeps raising LayoutUpdated while the window is torn down, but
        // Holes() needs AppWindow, which is gone by then. The exception it threw
        // was unhandled, so Windows fail-fasted the process on every normal exit
        // (0xc000027b) and wrote a crash dump. Stop it from running at all.
        _closed = true;
        bar.LayoutUpdated -= BarLayout;
        BlkStop();
        FpStop();
        ExtStop();
        CwsStop();
        TopStop();

        if (AppWindow.Presenter is not OverlappedPresenter p)
            return;

        var geo = App.Cfg.Cur.Geo;
        geo.Max = p.State == OverlappedPresenterState.Maximized;

        // Only a normal window has a size worth keeping; a maximized or
        // minimized one would save the wrong numbers.
        if (p.State == OverlappedPresenterState.Restored)
        {
            geo.W = AppWindow.Size.Width;
            geo.H = AppWindow.Size.Height;
        }

        App.Cfg.Save();
    }

    // ---- tabs ----

    /// <summary>Opens a new tab, selects it and starts loading the address.</summary>
    private async Task<Tab> Open(string? url, int at = -1)
    {
        // The address is worked out now, so the tab can be kept in the session while it starts.
        var to = App.Find.Resolve(url ?? App.Cfg.Cur.Home);

        var tab = new Tab(new WebView2()) { Asked = to };
        host.Children.Add(tab.View);

        // Clicking into the page puts the Blocker panel away (it is a small popup, not a window).
        tab.View.GotFocus += (s, e) => BlkShow(false);

        // A reopened tab goes back where it was; any other goes at the end.
        if (at >= 0 && at <= _tabs.Count)
            _tabs.Insert(at, tab);
        else
            _tabs.Add(tab);
        Log.Tabs = _tabs.Count;
        Log.Write("tab", $"open, tabs now {_tabs.Count}");
        Pick(tab);

        try
        {
            await Env.Start(tab.View);
        }
        catch (Exception ex)
        {
            // No debugger in the loop yet, so show failures on screen.
            tab.Title = "WebView2 failed: " + ex.Message;
            Log.Error("webview", ex, "EnsureCoreWebView2Async failed");
            return tab;
        }

        var core = tab.View.CoreWebView2;

        // The tab can be closed while its web view is still starting up. Then
        // there is no CoreWebView2 left to hook, and hooking it would throw.
        if (core is null)
        {
            Log.Write("tab", "web view was closed before it finished starting");
            return tab;
        }

        Hook(tab, core);
        HookPass(tab, core);
        AdsHook(tab, core);
        CwsHook(tab, core);
        await FpHook(tab, core);

        // Must be in place before the first page loads. Without it only the
        // shortcuts for the window's own controls work, so a failure here
        // is logged and browsing carries on.
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Js());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[keys] script failed: " + ex.Message);
        }

        // The script of the save-password bubble (win.pass.cs), in place for the same reason.
        await AddPassScript(core);

        // The script of the "Add to NEAT" button of the Chrome Web Store (win.cws.cs), the same.
        await AddCwsScript(core);

        // The first pages must not load before the blocker is ready (a few seconds at most).
        if (to is not null && !App.Ads.Ready)
        {
            await App.Ads.WhenReady(TimeSpan.FromSeconds(5));

            // The tab may have been closed while waiting.
            if (!_tabs.Contains(tab) || tab.View.CoreWebView2 is null)
                return tab;
        }

        if (to is not null)
            core.Navigate(to);

        return tab;
    }

    /// <summary>Keeps a tab's sidebar row and the address box in step with its page.</summary>
    private void Hook(Tab tab, CoreWebView2 core)
    {
        // A web view process (renderer, GPU or the whole browser) that dies
        // is written to crash.log. Nothing else reacts to it yet.
        core.ProcessFailed += (s, e) => Log.Write("webview",
            $"process failed: {e.ProcessFailedKind}, reason {e.Reason}, exit code {e.ExitCode}, {e.ProcessDescription}; tabs {_tabs.Count}");

        core.WebMessageReceived += (s, e) => OnMessage(tab, e);

        core.DocumentTitleChanged += (s, e) =>
        {
            var title = core.DocumentTitle;
            tab.Title = string.IsNullOrEmpty(title) ? core.Source : title;
        };

        core.SourceChanged += (s, e) =>
        {
            tab.Src = core.Source;
            SessionDirty();
            if (tab == _cur)
            {
                ShowDom(tab);
                _ = Star();
            }
        };

        // Whether back and forward lead anywhere changes with the history.
        core.HistoryChanged += (s, e) =>
        {
            if (tab == _cur)
                NavState();
        };

        // Every page that finishes loading is recorded in history.
        core.NavigationCompleted += async (s, e) =>
        {
            var url = core.Source;
            var web = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (!e.IsSuccess || !web)
                return;

            await Log.Timed("history.add", () => App.Hist.Add(url, core.DocumentTitle, tab.IconSrc));
        };

        core.FaviconChanged += (s, e) => tab.SetIcon(core.FaviconUri);

        // Links that ask for a new window (target=_blank, ctrl+click) become new tabs.
        core.NewWindowRequested += (s, e) =>
        {
            e.Handled = true;
            if (AdsBlockPopup(tab, e.Uri))
                return;

            Log.Write("tab", $"page asked for a new window, tabs now {_tabs.Count}");
            _ = Open(e.Uri);
        };

        // window.close() from the page closes its tab. Deferred, because the
        // view must not be torn down from inside its own event.
        core.WindowCloseRequested += (s, e) =>
            DispatcherQueue.TryEnqueue(() => Shut(tab));

        // Downloads belong to the app, not to WebView2's own bubble (win.dl.cs).
        core.DownloadStarting += (s, e) => OnDownload(tab, e);
    }

    /// <summary>Makes a tab the visible one.</summary>
    private void Pick(Tab tab)
    {
        _cur = tab;

        if (list.SelectedItem != tab)
            list.SelectedItem = tab;

        foreach (var t in _tabs)
            t.View.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;

        ShowDom(tab);
        _ = Star();
        SessionDirty();

        // A question about a login, and the key at a field, belong to the tab they were for.
        HideBubble();
        HideField();
    }

    /// <summary>Closes a tab. Closing the last one closes the window.</summary>
    private void Shut(Tab tab)
    {
        var i = _tabs.IndexOf(tab);
        if (i < 0)
            return;

        if (_tabs.Count == 1)
        {
            Close();
            return;
        }

        // Ctrl+Shift+T brings it back (win.sess.cs).
        Remember(tab, i);

        // A login that was waiting to find out how it went, and a user name kept for it, are not
        // used for a closed tab.
        _capture.Forget(tab);
        _cardCapture.Forget(tab);
        _loginFrame.Remove(tab);
        _cardFrame.Remove(tab);
        _cardOrigin.Remove(tab);

        // An extension this tab was adding from the Chrome Web Store is given up (win.cws.cs).
        CwsTabClosed(tab);

        host.Children.Remove(tab.View);
        _tabs.RemoveAt(i);
        Log.Tabs = _tabs.Count;
        Log.Write("tab", $"close, tabs now {_tabs.Count}");
        SessionDirty();
        tab.View.Close();

        if (tab == _cur)
            Pick(_tabs[Math.Min(i, _tabs.Count - 1)]);
    }

    private void list_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (list.SelectedItem is Tab tab && tab != _cur)
            Pick(tab);
    }

    private void shut_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.DataContext is Tab tab)
            Shut(tab);
    }

    // ---- navigation buttons (always act on the selected tab) ----

    private void back_Click(object sender, RoutedEventArgs e)
    {
        Back();
    }

    // Back, Forward and Reload go through CoreWebView2 and do nothing while it does not
    // exist yet. A tab's web view takes a second or two to start, and the WebView2 control
    // throws if it is asked to navigate before that. Such a throw inside a click handler
    // is an unhandled exception in XAML, which ends the whole app.
    private void Back()
    {
        if (_cur?.View.CoreWebView2 is { CanGoBack: true } core)
            core.GoBack();
    }

    private void fwd_Click(object sender, RoutedEventArgs e)
    {
        Fwd();
    }

    private void Fwd()
    {
        if (_cur?.View.CoreWebView2 is { CanGoForward: true } core)
            core.GoForward();
    }

    private void reload_Click(object sender, RoutedEventArgs e)
    {
        Reload();
    }

    /// <summary>Reloads the selected tab. Nothing happens while its web view is still starting.</summary>
    private void Reload()
    {
        var core = _cur?.View.CoreWebView2;
        if (core is null)
            return;

        try
        {
            core.Reload();
        }
        catch (Exception ex)
        {
            // A reload that fails is not worth ending the app for; crash.log gets the details.
            Log.Error("webview", ex, "reload failed");
        }
    }

    // ---- bookmarks and stats ----

    /// <summary>Shows a filled star when the selected tab's page is bookmarked.</summary>
    private async Task Star()
    {
        var url = _cur?.Src;
        var on = false;

        try
        {
            on = !string.IsNullOrEmpty(url) && await Log.TimedValue("bookmarks.has", () => App.Marks.Has(url!));
        }
        catch (Exception)
        {
            // Treated as "not bookmarked".
        }

        // The user may have switched tabs while the lookup ran.
        if (url == _cur?.Src)
            staric.Glyph = on ? "\uE735" : "\uE734";
    }

    private async void star_Click(object sender, RoutedEventArgs e)
    {
        await ToggleMark();
    }

    /// <summary>Bookmarks the selected tab's page, or removes the bookmark if it already has one.</summary>
    private async Task ToggleMark()
    {
        var tab = _cur;
        if (tab is null || string.IsNullOrEmpty(tab.Src))
            return;

        try
        {
            if (await App.Marks.Has(tab.Src))
                await App.Marks.Remove(tab.Src);
            else
                await App.Marks.Add(tab.Src, tab.Title, tab.IconSrc);
        }
        catch (Exception ex)
        {
            Log.Error("bookmarks", ex, "toggle bookmark failed");
            return;
        }

        await Star();
    }
}
