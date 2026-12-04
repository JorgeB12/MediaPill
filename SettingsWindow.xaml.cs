using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MediaPill.Helpers;
using MediaPill.Services;
using static MediaPill.Services.LocalizationService;
using MediaColor = System.Windows.Media.Color;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;

namespace MediaPill;

/// <summary>
/// Windows 11 style settings page. Content is built in code so it can be rebuilt instantly
/// when the UI language changes; every control writes straight to <see cref="SettingsService"/>.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly ThemeService _themeService;
    private TextBlock? _updateStatusText;
    private Button? _checkNowButton;
    private bool _checking;

    public SettingsWindow(ThemeService themeService)
    {
        InitializeComponent();
        _themeService = themeService;

        SourceInitialized += (_, _) => ApplyBackdrop();
        _themeService.ThemeChanged += OnThemeChanged;
        LanguageChanged += OnLanguageChanged;
        SettingsService.Changed += OnSettingsChanged;

        Closed += (_, _) =>
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            LanguageChanged -= OnLanguageChanged;
            SettingsService.Changed -= OnSettingsChanged;
        };

        ApplyTheme(_themeService.Current);
        Rebuild();
    }

    private void OnThemeChanged(ThemePalette palette) => Dispatcher.BeginInvoke(() =>
    {
        ApplyTheme(palette);
        ApplyBackdrop();
    });

    private void OnLanguageChanged(AppLanguage _) => Dispatcher.BeginInvoke(Rebuild);

    // Another surface (e.g. the tray's Start with Windows) may change settings while this is open
    private void OnSettingsChanged(AppSettings previous, AppSettings next) { }

    private void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = _themeService.Current.IsLightTheme ? 0 : 1;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaUseImmersiveDarkMode, ref dark, Marshal.SizeOf<int>());

        int mica = NativeMethods.DwmsbtMainWindow;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaSystemBackdropType, ref mica, Marshal.SizeOf<int>());
    }

    private void ApplyTheme(ThemePalette p)
    {
        bool light = p.IsLightTheme;
        Resources["TextPrimaryBrush"] = p.TextPrimary;
        Resources["TextSecondaryBrush"] = p.TextSecondary;
        Resources["AccentBrush"] = p.Accent;
        Resources["OnAccentBrush"] = Brush(light ? MediaColor.FromRgb(0xFF, 0xFF, 0xFF) : MediaColor.FromRgb(0x00, 0x00, 0x00));
        Resources["WindowTintBrush"] = Brush(light ? MediaColor.FromArgb(0x80, 0xF3, 0xF3, 0xF3) : MediaColor.FromArgb(0x66, 0x20, 0x20, 0x20));
        Resources["CardBrush"] = Brush(light ? MediaColor.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : MediaColor.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
        Resources["CardBorderBrush"] = Brush(light ? MediaColor.FromArgb(0x0F, 0x00, 0x00, 0x00) : MediaColor.FromArgb(0x19, 0x00, 0x00, 0x00));
        Resources["ControlBrush"] = Brush(light ? MediaColor.FromArgb(0xB3, 0xFF, 0xFF, 0xFF) : MediaColor.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
        Resources["ControlHoverBrush"] = Brush(light ? MediaColor.FromArgb(0x0A, 0x00, 0x00, 0x00) : MediaColor.FromArgb(0x15, 0xFF, 0xFF, 0xFF));
        Resources["ControlBorderBrush"] = Brush(light ? MediaColor.FromArgb(0x29, 0x00, 0x00, 0x00) : MediaColor.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    }

    private static SolidColorBrush Brush(MediaColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // ------------------------------------------------------------------ content

    private void Rebuild()
    {
        Title = T("MediaPill settings", "Configuración de MediaPill");
        CaptionText.Text = Title;

        var host = ContentHost;
        host.Children.Clear();
        var s = SettingsService.Current;

        host.Children.Add(PageTitle(T("Settings", "Configuración")));

        // General
        host.Children.Add(SectionHeader(T("General", "General")));
        host.Children.Add(Card(
            ToggleRow(T("Start with Windows", "Iniciar con Windows"),
                T("Launch MediaPill when you sign in.", "Abrir MediaPill al iniciar sesión."),
                StartupService.IsEnabled(),
                on => StartupService.SetEnabled(on)),
            ChoiceRow(T("Language", "Idioma"), null,
                new[] { ("English", AppLanguage.English), ("Español", AppLanguage.Spanish) },
                CurrentLanguage,
                SetLanguage),
            ToggleRow(T("Keyboard shortcut", "Atajo de teclado"),
                HotkeyDescription(s.HotkeyEnabled),
                s.HotkeyEnabled,
                on => SettingsService.Update(x => x with { HotkeyEnabled = on }))));

        // Taskbar pill
        host.Children.Add(SectionHeader(T("Taskbar pill", "Píldora de la barra de tareas")));
        host.Children.Add(Card(
            SliderRow(T("Width", "Ancho"), s.PillWidth),
            ToggleRow(T("Hide when nothing is playing", "Ocultar si no hay nada sonando"),
                T("Removes the idle music-note icon when no app has a media session.",
                  "Quita el icono de nota cuando ninguna app tiene una sesión multimedia."),
                s.HideWhenNoMedia,
                on => SettingsService.Update(x => x with { HideWhenNoMedia = on })),
            ToggleRow(T("Show on all taskbars", "Mostrar en todas las barras de tareas"),
                T("Adds the pill to the taskbar of every monitor.", "Añade la píldora a la barra de cada monitor."),
                s.ShowOnAllTaskbars,
                on => SettingsService.Update(x => x with { ShowOnAllTaskbars = on })),
            ChoiceRow(T("Middle click", "Clic central"), null, ClickActions(), s.MiddleClickAction,
                v => SettingsService.Update(x => x with { MiddleClickAction = v })),
            ChoiceRow(T("Right click", "Clic derecho"), null, ClickActions(), s.RightClickAction,
                v => SettingsService.Update(x => x with { RightClickAction = v }))));

        // Look & feel
        host.Children.Add(SectionHeader(T("Look and feel", "Apariencia")));
        host.Children.Add(Card(
            ToggleRow(T("Island on track change", "Isla al cambiar de canción"),
                T("Briefly shows large artwork above the pill when the song changes.",
                  "Muestra la carátula en grande sobre la píldora al cambiar de canción."),
                s.IslandOnTrackChange,
                on => SettingsService.Update(x => x with { IslandOnTrackChange = on })),
            ToggleRow(T("Artwork accent color", "Color de acento de la carátula"),
                T("Tints the progress bar with the album art's color.", "Colorea la barra de progreso con el color de la carátula."),
                s.ArtworkAccent,
                on => SettingsService.Update(x => x with { ArtworkAccent = on })),
            ToggleRow(T("Scroll long titles", "Desplazar títulos largos"),
                T("Long titles scroll while you hover the pill.", "Los títulos largos se desplazan al pasar el ratón."),
                s.TitleMarquee,
                on => SettingsService.Update(x => x with { TitleMarquee = on }))));

        // Playback
        host.Children.Add(SectionHeader(T("Playback", "Reproducción")));
        host.Children.Add(Card(
            ChoiceRow(T("Preferred app", "App preferida"),
                T("While it plays, it wins over browser tabs and other players.",
                  "Mientras suena, tiene prioridad sobre pestañas del navegador y otros reproductores."),
                new[]
                {
                    (T("None", "Ninguna"), string.Empty),
                    ("Apple Music", KnownApps.AppleMusicKey),
                    ("Spotify", "spotify")
                },
                s.PriorityApp,
                v => SettingsService.Update(x => x with { PriorityApp = v }))));

        // Updates & about
        host.Children.Add(SectionHeader(T("About", "Acerca de")));
        _updateStatusText = new TextBlock
        {
            Text = T($"Version {UpdateService.CurrentVersion.ToString(3)}", $"Versión {UpdateService.CurrentVersion.ToString(3)}"),
            Foreground = (Brush)Resources["TextSecondaryBrush"],
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _updateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _checkNowButton = FluentButton(T("Check now", "Buscar ahora"), async () => await CheckForUpdatesAsync());
        var logsButton = FluentButton(T("Open logs", "Abrir registros"), Log.OpenLogFolder);
        var releasesButton = FluentButton("GitHub", () => UpdateService.OpenInBrowser(UpdateService.ReleasesPage));

        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(_checkNowButton);
        buttons.Children.Add(logsButton);
        buttons.Children.Add(releasesButton);

        var about = new StackPanel();
        about.Children.Add(ToggleRow(T("Check for updates", "Buscar actualizaciones"),
            T("Looks for a new release on GitHub once a day.", "Busca una versión nueva en GitHub una vez al día."),
            s.CheckForUpdates,
            on => SettingsService.Update(x => x with { CheckForUpdates = on })));
        var status = new StackPanel { Margin = new Thickness(16, 0, 16, 14) };
        status.Children.Add(_updateStatusText);
        status.Children.Add(buttons);
        about.Children.Add(status);
        host.Children.Add(Card(about));
    }

    private static string HotkeyDescription(bool enabled)
    {
        if (!enabled)
        {
            return T("Opens or closes the player card from anywhere.", "Abre o cierra la tarjeta del reproductor desde cualquier sitio.");
        }

        return MainWindow.ActiveHotkeyLabel is { } label
            ? T($"{label} opens or closes the player card.", $"{label} abre o cierra la tarjeta del reproductor.")
            : T("All candidate shortcuts are taken by other apps.", "Otras apps ocupan todos los atajos posibles.");
    }

    private static (string, PillClickAction)[] ClickActions() => new[]
    {
        (T("Nothing", "Nada"), PillClickAction.None),
        (T("Play/Pause", "Reproducir"), PillClickAction.PlayPause),
        (T("Next", "Siguiente"), PillClickAction.Next),
        (T("Previous", "Anterior"), PillClickAction.Previous)
    };

    private async Task CheckForUpdatesAsync()
    {
        if (_checking || _updateStatusText is null || _checkNowButton is null) return;
        _checking = true;
        _checkNowButton.IsEnabled = false;
        _updateStatusText.Text = T("Checking…", "Buscando…");

        var update = await UpdateService.CheckAsync();
        SettingsService.Update(x => x with { LastUpdateCheck = DateTimeOffset.UtcNow });

        if (update is null)
        {
            _updateStatusText.Text = T(
                $"Version {UpdateService.CurrentVersion.ToString(3)} — you're up to date.",
                $"Versión {UpdateService.CurrentVersion.ToString(3)} — está actualizada.");
        }
        else
        {
            _updateStatusText.Text = T(
                $"Version {update.Version.ToString(3)} is available. Opening the download page…",
                $"La versión {update.Version.ToString(3)} está disponible. Abriendo la página de descarga…");
            UpdateService.OpenInBrowser(update.Url);
        }

        _checkNowButton.IsEnabled = true;
        _checking = false;
    }

    // ------------------------------------------------------------------ building blocks

    private TextBlock PageTitle(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 6, 0, 6)
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return tb;
    }

    private TextBlock SectionHeader(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(2, 18, 0, 8)
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return tb;
    }

    private Border Card(params UIElement[] rows)
    {
        var panel = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0)
            {
                var divider = new Border { Height = 1, Margin = new Thickness(0) };
                divider.SetResourceReference(Border.BackgroundProperty, "CardBorderBrush");
                panel.Children.Add(divider);
            }
            panel.Children.Add(rows[i]);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = panel,
            Margin = new Thickness(0, 0, 0, 2)
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        return card;
    }

    private Grid Row(string title, string? description, FrameworkElement control, bool stackControl = false)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12), MinHeight = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var titleBlock = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        text.Children.Add(titleBlock);

        if (!string.IsNullOrEmpty(description))
        {
            var desc = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            text.Children.Add(desc);
        }

        grid.Children.Add(text);

        if (stackControl)
        {
            // Wide controls (segmented choices) go under the text so the card never overflows
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumnSpan(text, 2);
            Grid.SetRow(control, 1);
            Grid.SetColumnSpan(control, 2);
            control.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            control.Margin = new Thickness(-2, 8, 0, 0);
        }
        else
        {
            Grid.SetColumn(control, 1);
            control.VerticalAlignment = VerticalAlignment.Center;
        }

        grid.Children.Add(control);
        return grid;
    }

    private Grid ToggleRow(string title, string? description, bool value, Action<bool> onChange)
    {
        var toggle = new System.Windows.Controls.CheckBox
        {
            IsChecked = value,
            Style = (Style)Resources["ToggleSwitchStyle"]
        };
        AutomationName(toggle, title);
        toggle.Click += (_, _) => onChange(toggle.IsChecked == true);
        return Row(title, description, toggle);
    }

    private Grid ChoiceRow<T>(string title, string? description, (string Label, T Value)[] options, T current, Action<T> onSelect)
    {
        var bar = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1)
        };
        bar.SetResourceReference(Border.BackgroundProperty, "ControlBrush");
        bar.SetResourceReference(Border.BorderBrushProperty, "ControlBorderBrush");

        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        string group = Guid.NewGuid().ToString("N");
        foreach (var (label, value) in options)
        {
            var seg = new System.Windows.Controls.RadioButton
            {
                Content = label,
                GroupName = group,
                IsChecked = EqualityComparer<T>.Default.Equals(value, current),
                Style = (Style)Resources["SegmentStyle"]
            };
            AutomationName(seg, $"{title}: {label}");
            seg.Checked += (_, _) => onSelect(value);
            panel.Children.Add(seg);
        }
        bar.Child = panel;

        return Row(title, description, bar, stackControl: true);
    }

    private Grid SliderRow(string title, double value)
    {
        var valueText = new TextBlock
        {
            Text = $"{value:0} px",
            Width = 52,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var slider = new Slider
        {
            Minimum = SettingsService.MinPillWidth,
            Maximum = SettingsService.MaxPillWidth,
            Value = value,
            Width = 170,
            SmallChange = 4,
            LargeChange = 20,
            IsSnapToTickEnabled = true,
            TickFrequency = 4,
            Style = (Style)Resources["FluentSliderStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationName(slider, title);
        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = $"{e.NewValue:0} px";
            SettingsService.Update(x => x with { PillWidth = e.NewValue });
        };

        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        panel.Children.Add(slider);
        panel.Children.Add(valueText);
        return Row(title, null, panel);
    }

    private Button FluentButton(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Style = (Style)Resources["FluentButtonStyle"],
            Margin = new Thickness(0, 0, 8, 0)
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static void AutomationName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);
}
