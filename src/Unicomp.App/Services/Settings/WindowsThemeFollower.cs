namespace Unicomp.App.Services.Settings;

/// <summary>
/// «Seguir a Windows» y el contraste alto en caliente: Windows avisa de cada cambio de colores o de accesibilidad (varias
/// veces seguidas y desde otro hilo) y esto decide, ya en el hilo de la interfaz, si hay que volver a aplicar el tema:
/// si el contraste alto cambió (manda sobre cualquier ajuste, <see cref="Themes.Resolve"/>) o si los ajustes siguen a
/// Windows y el modo (claro u oscuro) es distinto del que se aplicó la última vez. Mismo patrón que en Rodaje.
/// </summary>
public sealed class WindowsThemeFollower
{
    private bool? _appliedLight;
    private bool _appliedHighContrast;

    /// <summary>Se aplicó el tema de los ajustes con este contraste alto de Windows y, con «Seguir a Windows», con este modo.</summary>
    public void Applied(string? themeSetting, bool windowsIsLight, bool windowsHighContrast = false)
    {
        _appliedLight = themeSetting == AppSettings.FollowWindowsTheme ? windowsIsLight : null;
        _appliedHighContrast = windowsHighContrast;
    }

    /// <summary>Tras un aviso de Windows: si hay que volver a aplicar el tema con este modo y contraste alto.</summary>
    public bool ShouldReapply(string? themeSetting, bool windowsIsLight, bool windowsHighContrast = false) =>
        windowsHighContrast != _appliedHighContrast || (themeSetting == AppSettings.FollowWindowsTheme && _appliedLight != windowsIsLight);
}
