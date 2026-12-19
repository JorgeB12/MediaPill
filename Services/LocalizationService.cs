using System.Globalization;
using Microsoft.Win32;

namespace MediaPill.Services;

public enum AppLanguage
{
    English,
    Spanish
}

public static class LocalizationService
{
    private const string SettingsKeyPath = @"Software\MediaPill";
    private const string LanguageValueName = "Language";

    private static AppLanguage _currentLanguage = LoadInitialLanguage();

    public static AppLanguage CurrentLanguage => _currentLanguage;

    public static event Action<AppLanguage>? LanguageChanged;

    private static AppLanguage LoadInitialLanguage()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsKeyPath, writable: false);
            var saved = key?.GetValue(LanguageValueName) as string;
            if (string.Equals(saved, "es", StringComparison.OrdinalIgnoreCase))
            {
                return AppLanguage.Spanish;
            }
            if (string.Equals(saved, "en", StringComparison.OrdinalIgnoreCase))
            {
                return AppLanguage.English;
            }
        }
        catch
        {
            // Fall back to system UI language below
        }

        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("es", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.Spanish
            : AppLanguage.English;
    }

    public static void SetLanguage(AppLanguage language)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SettingsKeyPath, writable: true);
            key?.SetValue(LanguageValueName, language == AppLanguage.Spanish ? "es" : "en", RegistryValueKind.String);
        }
        catch
        {
            // Continue applying in-memory even if registry write fails
        }

        if (_currentLanguage == language) return;

        _currentLanguage = language;
        LanguageChanged?.Invoke(_currentLanguage);
    }

    private static bool IsSpanish => _currentLanguage == AppLanguage.Spanish;

    public static string ShowPill => IsSpanish ? "Mostrar píldora" : "Show pill";
    public static string Appearance => IsSpanish ? "Apariencia" : "Appearance";
    public static string Taskbar => IsSpanish ? "Barra de tareas" : "Taskbar";
    public static string Playback => IsSpanish ? "Reproducción" : "Playback";
    public static string Headphones => IsSpanish ? "Auriculares" : "Headphones";
    public static string General => "General";
    public static string Motion => IsSpanish ? "Movimiento" : "Motion";
    public static string PowerHint => IsSpanish ? "Desactiva el consumo ultrabajo para cambiar estas opciones." : "Turn off ultra low power to change these options.";
    public static string PowerDescription => IsSpanish ? "Sin animaciones, progreso continuo ni búsqueda automática de actualizaciones." : "Disables motion, continuous progress and automatic update checks.";
    public static string IgnoreHint => IsSpanish ? "Activa las apps que quieres excluir de la píldora." : "Turn on the apps you want to exclude from the pill.";
    public static string UseAutomatic => IsSpanish ? "Volver a la selección automática" : "Return to automatic selection";
    public static string StartWithWindows => IsSpanish ? "Iniciar con Windows" : "Start with Windows";
    public static string Language => IsSpanish ? "Idioma" : "Language";
    public static string UltraLowPower => IsSpanish ? "Consumo ultrabajo" : "Ultra low power";
    public static string TrackTransitions => IsSpanish ? "Transiciones entre canciones" : "Track transitions";
    public static string ArtworkBackground => IsSpanish ? "Fondo de la carátula" : "Artwork gradient";
    public static string ShowSourceBadge => IsSpanish ? "Icono del reproductor" : "Player icon";
    public static string Sources => IsSpanish ? "Fuentes multimedia" : "Media sources";
    public static string Automatic => IsSpanish ? "Selección automática" : "Automatic selection";
    public static string MusicOnly => IsSpanish ? "Solo apps de música" : "Music apps only";
    public static string Ignore => IsSpanish ? "Ignorar aplicaciones" : "Ignore apps";
    public static string PauseOnDisconnect => IsSpanish ? "Pausar al desconectar auriculares" : "Pause on headphone disconnect";
    public static string ResumeOnReconnect => IsSpanish ? "Reanudar al reconectar (5 min)" : "Resume on reconnect (5 min)";
    public static string Output => IsSpanish ? "Salida de audio" : "Audio output";
    public static string SoundSettings => IsSpanish ? "Configuración de sonido" : "Sound settings";
    public static string Back => IsSpanish ? "Volver" : "Back";
    public static string NoOutputs => IsSpanish ? "Sin salidas disponibles" : "No outputs available";
    public static string SwitchFailed => IsSpanish ? "No se pudo cambiar la salida" : "Couldn't switch output";

    public static string ArtworkAccent => IsSpanish ? "Color de la carátula" : "Color from artwork";
    public static string TitleMarquee => IsSpanish ? "Desplazar títulos largos" : "Scroll long titles";
    public static string ShowOnAllTaskbars => IsSpanish ? "Mostrar en todos los monitores" : "Show on all monitors";
    public static string HideWhenNoMedia => IsSpanish ? "Ocultar cuando no hay música" : "Hide when no media";
    public static string ShowPillProgress => IsSpanish ? "Barra de progreso en la píldora" : "Progress bar on the pill";
    public static string CheckForUpdates => IsSpanish ? "Buscar actualizaciones al iniciar" : "Check for updates at startup";
    public static string UpdateAvailableTitle => IsSpanish ? "Actualización disponible" : "Update available";
    public static string UpdateAvailableBody(string version) =>
        IsSpanish ? $"MediaPill {version} está disponible. Haz clic para instalarla." : $"MediaPill {version} is available. Click to install it.";
    public static string UpdateAvailableDownloadBody(string version) =>
        IsSpanish ? $"MediaPill {version} está disponible. Haz clic para descargarla." : $"MediaPill {version} is available. Click to download it.";
    public static string InstallUpdate(string version) =>
        IsSpanish ? $"Instalar MediaPill {version}" : $"Install MediaPill {version}";
    public static string Updating => IsSpanish ? "Actualizando MediaPill…" : "Updating MediaPill…";
    public static string UpdatedTitle => IsSpanish ? "MediaPill actualizado" : "MediaPill updated";
    public static string UpdatedBody(string version) =>
        IsSpanish ? $"Ahora tienes la versión {version}." : $"You're now on version {version}.";
    public static string UpdateFailedTitle => IsSpanish ? "No se pudo actualizar" : "Couldn't update";
    public static string UpdateFailedBody =>
        IsSpanish ? "Se abrió la página de descarga para instalarla a mano." : "The download page was opened so you can install it manually.";
    public static string TrackBy(string title, string artist) =>
        string.IsNullOrWhiteSpace(artist) ? title : (IsSpanish ? $"{title} de {artist}" : $"{title} by {artist}");
    public static string Exit => IsSpanish ? "Salir de MediaPill" : "Quit MediaPill";

    public static string NoMediaPlaying => IsSpanish ? "Sin reproducción" : "No media playing";
    public static string NowPlaying => IsSpanish ? "Reproduciendo" : "Now Playing";

    public static string PlayPause => IsSpanish ? "Reproducir / Pausar" : "Play / Pause";
    public static string Previous => IsSpanish ? "Anterior" : "Previous";
    public static string Next => IsSpanish ? "Siguiente" : "Next";
    public static string PreviousSession => IsSpanish ? "Sesión anterior" : "Previous session";
    public static string NextSession => IsSpanish ? "Siguiente sesión" : "Next session";

    public static string Shuffle => IsSpanish ? "Aleatorio" : "Shuffle";
    public static string RepeatOff => IsSpanish ? "Repetir: no" : "Repeat: off";
    public static string RepeatAll => IsSpanish ? "Repetir: todo" : "Repeat: all";
    public static string RepeatOne => IsSpanish ? "Repetir: una" : "Repeat: one";

    public static string VolumeLevel(int percent) =>
        IsSpanish ? $"Volumen {percent}%" : $"Volume {percent}%";

    public static string SwitchToApp(string appName) =>
        IsSpanish ? $"Ir a {appName}" : $"Switch to {appName}";
}
