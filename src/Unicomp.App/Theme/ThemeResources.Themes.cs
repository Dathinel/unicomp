// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Services.Settings;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Unicomp.App.Theme;

/// <summary>
/// El tema y el acento de los ajustes llevados a los recursos sin reiniciar (diseno.md §3.9; D-056 de Rodaje como patrón):
/// cada clave <c>*Color</c> de la paleta se reescribe (el 3D y el esquema las leen en cada cuadro), cada pincel de la
/// paleta y de <c>ControlColors.xaml</c> se recolorea en el sitio (las vistas comparten el objeto, también los menús ya
/// abiertos) y los pinceles de fábrica de WinUI que llevan el acento lo siguen. <see cref="ThemeChanged"/> avisa a la
/// ventana para el tema de WinUI de la raíz, la barra de título y el fondo del 3D.
/// </summary>
internal static partial class ThemeResources
{
    private static readonly Dictionary<SolidColorBrush, Color> Originals = [];
    private static readonly WindowsThemeFollower Follower = new();

    // Vivo mientras dure la app: si se recoge, Windows deja de avisar.
    private static UISettings? _windows;

    public static event EventHandler? ThemeChanged;

    /// <summary>El tema aplicado, ya con el acento propio si lo hay.</summary>
    public static IReadOnlyDictionary<string, uint> Current { get; private set; } = Themes.Graphite;

    /// <summary>Pinceles que cambiaron de color en la última aplicación; la autoprueba exige muchos al pasar a Claro.</summary>
    public static int LastRecolored { get; private set; }

    /// <summary>El tema de WinUI del aplicado: con paneles claros, los controles de fábrica se visten con su tema claro.</summary>
    public static ElementTheme RequestedTheme => Themes.IsLight(Current) ? ElementTheme.Light : ElementTheme.Dark;

    /// <summary>Lleva <see cref="RequestedTheme"/> a la raíz de la ventana y a lo abierto encima (menús, desplegables).</summary>
    public static void ApplyRequestedTheme(FrameworkElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.RequestedTheme = RequestedTheme;
        if (root.XamlRoot is { } xamlRoot)
        {
            foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                if (popup.Child is FrameworkElement child)
                {
                    child.RequestedTheme = RequestedTheme;
                }
            }
        }
    }

    /// <summary>Aplica el tema y el acento que dicen los ajustes (al arrancar, al guardar Preferencias, al cambiar Windows).</summary>
    public static void ApplyCurrent(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool windowsIsLight = settings.Theme == AppSettings.FollowWindowsTheme && WindowsIsLight();
        bool highContrast = WindowsHighContrast();
        Follower.Applied(settings.Theme, windowsIsLight, highContrast);
        ApplyTheme(Themes.Resolve(settings.Theme, windowsIsLight, highContrast), settings.Accent);
    }

    /// <summary>
    /// «Seguir a Windows» y el contraste alto en caliente: el aviso de Windows llega en otro hilo y pasa por la cola de la interfaz.
    /// Activar o quitar el contraste alto cambia los colores del sistema, así que llega por el mismo aviso; suscribirse a
    /// <c>AccessibilitySettings.HighContrastChanged</c> falla sin CoreWindow (0x80070490 al abrir la ventana bajo AOT).
    /// </summary>
    public static void FollowWindows(DispatcherQueue dispatcher, Func<AppSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(settings);
        _windows ??= new UISettings();
        _windows.ColorValuesChanged += (_, _) => dispatcher.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() =>
        {
            AppSettings current = settings();
            if (Follower.ShouldReapply(current.Theme, WindowsIsLight(), WindowsHighContrast()))
            {
                ApplyCurrent(current);
            }
        }));
    }

    /// <summary>Windows está en modo claro (fondo de las apps claro).</summary>
    public static bool WindowsIsLight() => ColorMath.Luminance(ToArgb(new UISettings().GetColorValue(UIColorType.Background))) > 0.5;

    /// <summary>El contraste alto de Windows está activo: manda sobre el ajuste (<see cref="Themes.Resolve"/>).</summary>
    public static bool WindowsHighContrast() => new AccessibilitySettings().HighContrast;

    public static void ApplyTheme(IReadOnlyDictionary<string, uint> theme, uint? accent)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (accent is { } wanted)
        {
            theme = Themes.WithAccent(theme, wanted);
        }

        Current = theme;
        ResourceDictionary resources = Application.Current.Resources;
        var handled = new HashSet<string>(StringComparer.Ordinal);
        int recolored = 0;
        foreach ((string key, uint argb) in theme)
        {
            resources[key] = ToColor(argb);
            string brushKey = BrushKey(key);
            handled.Add(brushKey);
            if (resources.TryGetValue(brushKey, out object? value) && value is SolidColorBrush brush)
            {
                recolored += Set(brush, argb);
            }
        }

        // Arranque con Grafito y su acento: los XAML ya traen esos colores (ControlTint devuelve el de fábrica byte a byte), así
        // que no se recorren los ~1.800 pinceles (140 ms antes del primer cuadro). Tras el primer cambio se recorren siempre.
        if (Originals.Count == 0 && ReferenceEquals(theme, Themes.Graphite))
        {
            LastRecolored = recolored;
            ThemeChanged?.Invoke(null, EventArgs.Empty);
            return;
        }

        // Los propios (ControlColors.xaml, tres veces: Default, Light y Dark) se derivan enteros. De los de fábrica de WinUI, la
        // familia del acento siempre y, con un tema claro, los grises de sus diccionarios oscuros invertidos: WinUI no vuelve a
        // resolver los ThemeResource puestos por un VisualState al cambiar el tema (título de un diálogo, pestañas, casillas),
        // así que esos pinceles se recolorean en el sitio; los de su diccionario claro ya son claros y no se tocan.
        // Por pincel y no por clave: WinUI expone el mismo objeto bajo varias claves (una entrada del tema y alias StaticResource
        // sin tema), y lo que decide es dónde nació.
        bool light = Themes.IsLight(theme);
        var brushes = new Dictionary<SolidColorBrush, (bool Own, bool StockDark)>();
        foreach ((string key, SolidColorBrush brush, bool own, bool stockDark) in AllBrushes(resources, own: false, stockDark: false))
        {
            if (!handled.Contains(key))
            {
                brushes[brush] = brushes.TryGetValue(brush, out var seen) ? (seen.Own | own, seen.StockDark | stockDark) : (own, stockDark);
            }
        }

        foreach ((SolidColorBrush brush, (bool own, bool stockDark)) in brushes)
        {
            if (!Originals.TryGetValue(brush, out Color original))
            {
                original = brush.Color;
                Originals[brush] = original;
            }

            uint o = ToArgb(original);
            recolored += Set(brush, ControlTint.Derive(o, theme, graysToo: own) ?? (light && stockDark && ColorMath.IsAchromatic(o) ? ColorMath.Invert(o) : o));
        }

        LastRecolored = recolored;
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static uint ToArgb(Color color) => ColorMath.FromArgb(color.A, color.R, color.G, color.B);

    public static Color ToColor(uint argb) => Windows.UI.Color.FromArgb(ColorMath.Alpha(argb), ColorMath.Red(argb), ColorMath.Green(argb), ColorMath.Blue(argb));

    /// <summary><c>PanelColor</c> → <c>PanelBrush</c>.</summary>
    private static string BrushKey(string colorKey) => colorKey[..^"Color".Length] + "Brush";

    private static int Set(SolidColorBrush brush, uint argb)
    {
        Color color = ToColor(argb);
        if (brush.Color == color)
        {
            return 0;
        }

        brush.Color = color;
        return 1;
    }

    private static bool IsOwn(ResourceDictionary dictionary) =>
        dictionary.Source is { } source && source.AbsolutePath.StartsWith("/Theme/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Los pinceles con su clave; <c>Own</c> marca los de los diccionarios de <c>Theme\</c> y <c>StockDark</c> los del tema
    /// oscuro de fábrica de WinUI (sus diccionarios «Default» y «Dark»).
    /// </summary>
    private static IEnumerable<(string Key, SolidColorBrush Brush, bool Own, bool StockDark)> AllBrushes(ResourceDictionary dictionary, bool own, bool stockDark)
    {
        own |= IsOwn(dictionary);
        foreach (KeyValuePair<object, object> entry in dictionary)
        {
            if (entry.Key is string key && entry.Value is SolidColorBrush brush)
            {
                yield return (key, brush, own, stockDark && !own);
            }
        }

        foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
        {
            foreach (var item in AllBrushes(merged, own, stockDark))
            {
                yield return item;
            }
        }

        foreach (KeyValuePair<object, object> entry in dictionary.ThemeDictionaries)
        {
            if (entry.Value is ResourceDictionary themed)
            {
                foreach (var item in AllBrushes(themed, own, entry.Key is "Default" or "Dark"))
                {
                    yield return item;
                }
            }
        }
    }
}
