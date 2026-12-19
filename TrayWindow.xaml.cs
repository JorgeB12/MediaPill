using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MediaPill.Helpers;
using MediaPill.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using L = MediaPill.Services.LocalizationService;
using MediaState = MediaPill.Models.MediaState;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace MediaPill;

/// <summary>Created on right click and released on dismissal. No resident menu or progress clock.</summary>
internal partial class TrayWindow : Window
{
    internal enum Page { Home, Appearance, Taskbar, Playback, Ignore, General }

    private readonly MediaService _media;
    private readonly ThemeService _theme;
    private readonly FlyoutWindow _flyout;
    private readonly Action _toggleVisibility;
    private readonly Func<Task> _install;
    private readonly Action _exit;
    private bool _showPill;
    private bool _installing;
    private UpdateInfo? _update;
    private MediaState? _shown;
    private Page _page;
    private PixelPoint? _anchor;
    private PixelRect _workArea;
    private IntPtr _hwnd;

    internal TrayWindow(MediaService media, ThemeService theme, FlyoutWindow flyout,
        bool showPill, Action toggleVisibility, Func<Task> install, Action exit)
    {
        InitializeComponent();
        _media = media;
        _theme = theme;
        _flyout = flyout;
        _showPill = showPill;
        _toggleVisibility = toggleVisibility;
        _install = install;
        _exit = exit;
        ApplyTheme(theme.Current);
        Navigate(Page.Home);
        _media.MediaChanged += OnMedia;
        _theme.ThemeChanged += OnTheme;
        // Closing an active window deactivates it, and Close() throws if called again at that point
        bool closing = false;
        Closing += (_, _) => closing = true;
        Deactivated += (_, _) =>
        {
            if (!closing) Close();
        };
        Closed += (_, _) =>
        {
            _media.MediaChanged -= OnMedia;
            _theme.ThemeChanged -= OnTheme;
            _anchor = null;
        };
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(PositionMenu, DispatcherPriority.Loaded);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PositionMenu, DispatcherPriority.Loaded);
    }

    internal void OpenAt(PixelPoint cursor)
    {
        _workArea = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        int style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GwlExStyle, style | NativeMethods.WsExToolWindow);
        SetAttribute(NativeMethods.DwmwaWindowCornerPreference, NativeMethods.DwmwcpRound);
        SetAttribute(NativeMethods.DwmwaSystemBackdropType, NativeMethods.DwmsbtTransientWindow);
        SetAttribute(NativeMethods.DwmwaUseImmersiveDarkMode, _theme.Current.IsLightTheme ? 0 : 1);
        _anchor = cursor;
        PositionMenu();
        Show();
        PositionMenu();
        NativeMethods.SetForegroundWindow(_hwnd);
        Activate();
    }

    private void SetAttribute(int key, int value) =>
        NativeMethods.DwmSetWindowAttribute(_hwnd, key, ref value, sizeof(int));

    internal static PixelPoint Place(PixelPoint cursor, PixelRect work, int width, int height, int gap)
    {
        int x = cursor.X - width / 2;
        int y = cursor.Y - height - gap;
        if (y < work.Top && cursor.Y + height + gap <= work.Bottom) y = cursor.Y + gap;
        return new PixelPoint(
            Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - width - gap)),
            Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - height - gap)));
    }

    private void PositionMenu()
    {
        if (_anchor is not { } cursor || !NativeMethods.GetWindowRect(_hwnd, out var rect)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int gap = (int)Math.Round(8 * dpi.DpiScaleY);
        MaxHeight = Math.Clamp((_workArea.Height - 2 * gap) / dpi.DpiScaleY, 1, 530);
        MaxWidth = Math.Max(1, (_workArea.Width - 2 * gap) / dpi.DpiScaleX);
        var point = Place(cursor, _workArea, rect.Right - rect.Left, rect.Bottom - rect.Top, gap);
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HwndTopMost, point.X, point.Y,
            0, 0, NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
    }

    private void OnTheme(ThemePalette palette) => Dispatcher.BeginInvoke(() => ApplyTheme(palette));

    private void ApplyTheme(ThemePalette palette)
    {
        bool light = palette.IsLightTheme;
        Resources["Ink"] = palette.TextPrimary;
        Resources["Muted"] = palette.TextSecondary;
        Resources["Hover"] = palette.ButtonHoverBg;
        Resources["Divider"] = palette.TaskbarHoverBorder;
        Resources["Surface"] = new SolidColorBrush(light
            ? Color.FromArgb(246, 247, 247, 249) : Color.FromArgb(246, 35, 35, 38));
        Resources["Card"] = light ? Brushes.White : new SolidColorBrush(Color.FromRgb(51, 51, 55));
        Resources["Accent"] = palette.Accent;
        var c = palette.Accent.Color;
        Resources["OnAccent"] = c.R * .299 + c.G * .587 + c.B * .114 > 145 ? Brushes.Black : Brushes.White;
        if (_hwnd != IntPtr.Zero) SetAttribute(NativeMethods.DwmwaUseImmersiveDarkMode, light ? 0 : 1);
    }

    private void OnMedia(MediaState state)
    {
        // The taskbar updates the shared artwork first. Ignore position-only notifications.
        Dispatcher.BeginInvoke(() =>
        {
            if (_page == Page.Home && (_shown is null || state.SourceAppId != _shown.SourceAppId ||
                state.Title != _shown.Title || state.Artist != _shown.Artist || state.IsPlaying != _shown.IsPlaying ||
                state.HasSession != _shown.HasSession || state.ThumbnailBytes != _shown.ThumbnailBytes))
                ShowMedia(state);
        }, DispatcherPriority.Loaded);
    }

    internal void ShowMedia(MediaState state)
    {
        _shown = state;
        Track.Text = !state.HasSession ? L.NoMediaPlaying :
            string.IsNullOrWhiteSpace(state.Title) ? L.NowPlaying : state.Title;
        Artist.Text = string.IsNullOrWhiteSpace(state.Artist) ? state.SourceDisplayName : state.Artist;
        Artist.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
        Player.ToolTip = state.HasSession ? L.TrackBy(Track.Text, Artist.Text) : null;
        var artwork = state.ThumbnailBytes is not null ? _flyout.FlyoutArtworkBorder.Background as ImageBrush : null;
        Cover.Background = artwork ?? (Brush)_theme.Current.ArtFallbackBg;
        Note.Visibility = artwork is null ? Visibility.Visible : Visibility.Collapsed;
        Play.Visibility = state.HasSession ? Visibility.Visible : Visibility.Collapsed;
        Play.Content = state.IsPlaying ? "\uE769" : "\uE768";
        Play.ToolTip = L.PlayPause;
        AutomationProperties.SetName(Play, L.PlayPause);
    }

    private async void Play_Click(object sender, RoutedEventArgs e) => await _media.PlayPauseAsync();

    internal void SetUpdate(UpdateInfo? update, bool installing)
    {
        if (_update == update && _installing == installing) return;
        _update = update;
        _installing = installing;
        if (_page == Page.Home) Navigate(Page.Home);
    }

    internal void Navigate(Page page)
    {
        _page = page;
        bool home = page == Page.Home;
        AppLogo.Visibility = Player.Visibility = VersionText.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        VersionText.Text = $"v{UpdateService.CurrentVersion.ToString(3)}";
        BackButton.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        BackButton.ToolTip = L.Back;
        AutomationProperties.SetName(BackButton, L.Back);
        Heading.Text = page switch
        {
            Page.Appearance => L.Appearance, Page.Taskbar => L.Taskbar, Page.Playback => L.Playback,
            Page.General => L.General, Page.Ignore => L.Ignore, _ => "MediaPill"
        };
        Scroll.ScrollToTop();
        Rows.Children.Clear();
        var s = SettingsService.Current;
        switch (page)
        {
            case Page.Home:
                ShowMedia(_media.CurrentState);
                Toggle(L.ShowPill, _showPill, on => { _toggleVisibility(); _showPill = on; }, "\uE7B3");
                Option(L.UltraLowPower, s.UltraLowPower, (x, on) => x with { UltraLowPower = on }, "\uE945")
                    .ToolTip = L.PowerDescription;
                Divider();
                Link(L.Appearance, "\uE790", Page.Appearance);
                Link(L.Taskbar, "\uE7F4", Page.Taskbar);
                Link(L.Playback, "\uE8D6", Page.Playback);
                Link(L.General, "\uE713", Page.General);
                Divider();
                if (_update is not null)
                    Command(_installing ? L.Updating : L.InstallUpdate(_update.Version.ToString(3)), "\uE896",
                        async () => { Close(); await _install(); }).IsEnabled = !_installing;
                Command(L.Exit, "\uE7E8", _exit);
                break;
            case Page.Appearance:
                Option(L.ArtworkAccent, s.ArtworkAccent, (x, on) => x with { ArtworkAccent = on });
                Option(L.ArtworkBackground, s.ArtworkBackground, (x, on) => x with { ArtworkBackground = on });
                Option(L.ShowSourceBadge, s.ShowSourceBadge, (x, on) => x with { ShowSourceBadge = on });
                Divider();
                Caption(L.Motion);
                Option(L.TrackTransitions, s.TrackTransitions, (x, on) => x with { TrackTransitions = on }).IsEnabled = !s.UltraLowPower;
                Option(L.TitleMarquee, s.TitleMarquee, (x, on) => x with { TitleMarquee = on }).IsEnabled = !s.UltraLowPower;
                if (s.UltraLowPower) Caption(L.PowerHint);
                break;
            case Page.Taskbar:
                Option(L.ShowPillProgress, s.ShowPillProgress, (x, on) => x with { ShowPillProgress = on });
                Option(L.HideWhenNoMedia, s.HideWhenNoMedia, (x, on) => x with { HideWhenNoMedia = on });
                Option(L.ShowOnAllTaskbars, s.ShowOnAllTaskbars, (x, on) => x with { ShowOnAllTaskbars = on });
                break;
            case Page.Playback:
                Caption(L.Headphones);
                var pause = Option(L.PauseOnDisconnect, s.PauseOnDisconnect, (x, on) => x with { PauseOnDisconnect = on });
                var resume = Option(L.ResumeOnReconnect, s.ResumeOnReconnect, (x, on) => x with { ResumeOnReconnect = on });
                resume.IsEnabled = s.PauseOnDisconnect;
                pause.Click += (_, _) => resume.IsEnabled = pause.IsChecked == true;
                Divider();
                Caption(L.Sources);
                Option(L.MusicOnly, s.MusicOnly, (x, on) => x with { MusicOnly = on })
                    .ToolTip = "Apple Music, Spotify, TIDAL, YouTube Music";
                Link(L.Ignore, "\uE711", Page.Ignore, s.IgnoredApps.Length == 0 ? null : s.IgnoredApps.Length.ToString());
                if (_media.IsPinned)
                    Command(L.UseAutomatic, "\uE72C", async () =>
                    {
                        await _media.UseAutomaticSelectionAsync();
                        if (IsVisible && _page == Page.Playback) Navigate(Page.Playback);
                    });
                break;
            case Page.Ignore:
                Caption(L.IgnoreHint);
                AddSourceFilters(s);
                break;
            case Page.General:
                var startup = Toggle(L.StartWithWindows, StartupService.IsEnabled(), on => StartupService.SetEnabled(on));
                startup.Click += (_, _) => startup.IsChecked = StartupService.IsEnabled();
                Option(L.CheckForUpdates, s.CheckForUpdates, (x, on) => x with { CheckForUpdates = on }).IsEnabled = !s.UltraLowPower;
                if (s.UltraLowPower) Caption(L.PowerHint);
                Divider();
                Caption(L.Language);
                LanguageChoice("Español", AppLanguage.Spanish);
                LanguageChoice("English", AppLanguage.English);
                break;
        }
        if (IsActive) FocusFirst();
    }

    private void AddSourceFilters(AppSettings settings)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var keys = KnownApps.All.Select(a => a.Key).Concat(_media.GetSourceKeys()).Concat(settings.IgnoredApps)
            .Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(comparer);
        var sources = keys.Select(key => (Key: key, Name: KnownApps.All.FirstOrDefault(a => comparer.Equals(a.Key, key))
            ?.DisplayName ?? KnownApps.GetDisplayName(key)));
        foreach (var (key, name) in sources.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Option(name, settings.IgnoredApps.Contains(key, comparer), (s, on) => s with
            {
                IgnoredApps = on ? [.. s.IgnoredApps, key] : s.IgnoredApps.Where(k => !comparer.Equals(k, key)).ToArray()
            }).ToolTip = key;
        }
    }

    private void LanguageChoice(string name, AppLanguage language) =>
        Command(name, L.CurrentLanguage == language ? "\uE73E" : " ", () =>
        {
            L.SetLanguage(language);
            Navigate(Page.General);
        });

    private void Divider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(8, 6, 8, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "Divider");
        Rows.Children.Add(line);
    }

    private void Caption(string text)
    {
        var caption = new TextBlock
        {
            Text = text, FontSize = 12, Margin = new Thickness(11, 5, 11, 4), TextWrapping = TextWrapping.Wrap
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Rows.Children.Add(caption);
    }

    private DockPanel Label(string text, string? icon, bool arrow = false, string? detail = null)
    {
        var row = new DockPanel();
        if (icon is not null)
            row.Children.Add(new TextBlock
            {
                FontFamily = (System.Windows.Media.FontFamily)Resources["Icons"], FontSize = 15, Width = 29,
                VerticalAlignment = VerticalAlignment.Center, Text = icon
            });
        if (arrow)
        {
            var chevron = new TextBlock
            {
                FontFamily = (System.Windows.Media.FontFamily)Resources["Icons"], FontSize = 10,
                Text = "\uE76C", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
            };
            chevron.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(chevron, Dock.Right);
            row.Children.Add(chevron);
        }
        if (detail is not null)
        {
            var value = new TextBlock { Text = detail, VerticalAlignment = VerticalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
        }
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        return row;
    }

    private CheckBox Option(string text, bool value, Func<AppSettings, bool, AppSettings> change, string? icon = null) =>
        Toggle(text, value, on => SettingsService.Update(s => change(s, on)), icon);

    private CheckBox Toggle(string text, bool value, Action<bool> change, string? icon = null)
    {
        var toggle = new CheckBox { Content = Label(text, icon), IsChecked = value };
        AutomationProperties.SetName(toggle, text);
        toggle.Click += (_, _) => change(toggle.IsChecked == true);
        Rows.Children.Add(toggle);
        return toggle;
    }

    private void Link(string text, string icon, Page page, string? detail = null) =>
        Command(text, icon, () => Navigate(page), true, detail);

    private Button Command(string text, string icon, Action action, bool arrow = false, string? detail = null)
    {
        var button = new Button { Content = Label(text, icon, arrow, detail) };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        Rows.Children.Add(button);
        return button;
    }

    private void FocusFirst() => Rows.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

    private void Back_Click(object sender, RoutedEventArgs e) =>
        Navigate(_page == Page.Ignore ? Page.Playback : Page.Home);

    private void OnKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key is Key.Left or Key.Back && _page != Page.Home) Back_Click(sender, e);
        else if (e.Key is Key.Up or Key.Down)
        {
            if (Keyboard.FocusedElement is UIElement focused && focused != this)
                focused.MoveFocus(new TraversalRequest(e.Key == Key.Down ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous));
            else FocusFirst();
        }
        else return;
        e.Handled = true;
    }
}
