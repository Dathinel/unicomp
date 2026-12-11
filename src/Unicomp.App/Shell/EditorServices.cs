// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>Lo que la ventana ofrece a las vistas.</summary>
internal interface IShellHost
{
    /// <summary>Repinta las vistas y pone en la barra de estado el contador y, si se da, una pista.</summary>
    void Refresh(string? hint = null);

    /// <summary>Solo la pista de la barra de estado (el modo, qué hacer ahora, la GPU), sin repintar.</summary>
    void Hint(string text);

    /// <summary>Una pista contextual de una sola vez (onboarding, diseno.md §3.9); <paramref name="id"/> es el de <c>OnboardingGuide.Hints</c>.</summary>
    void ShowHint(string id);

    /// <summary>El hueco bajo el ratón en la barra de estado («Fila c · columna 12»); vacío al salir del lienzo.</summary>
    void ShowHole(string text);

    /// <summary>Lo que pide el paso «medir» de la guía en el banco: la pantalla lo enseña y «Anotar medida» lo guarda con la lectura y esa etiqueta.</summary>
    void ExpectMeasurement(string? expected, string? note, MeterFunction? function);

    /// <summary>Un aviso de la app en el InfoBar único (no se pudo abrir, ajustes dañados…) con uno o dos botones opcionales; sin botón se cierra solo.</summary>
    void Notify(NotificationSeverity severity, string title, string message, NotificationAction? action = null, NotificationAction? secondary = null);

    /// <summary>El avance de una acción larga (miniaturas, informe) en el InfoBar; <c>null</c> cuando termina.</summary>
    void ShowProgress(LongActionStatus? status);

    /// <summary>Lanza una acción por su id (los <c>Tag</c> de los menús): la vista no sabe cómo se hace.</summary>
    void Invoke(string id);

    /// <summary>Selecciona una pieza (o un cable físico, por su id) y la centra en la vista activa sin cambiar el zoom (panel Avisos).</summary>
    void Reveal(string id);

    /// <summary>Abre la pestaña Avisos con los de esa pieza desplegados (clic en su icono del 3D).</summary>
    void ShowWarnings(string reference);

    /// <summary>La dirección MJPEG local de una cámara del montaje (<c>http://127.0.0.1:8090/U7.mjpg</c>); null si esa pieza no es una cámara o el servidor está apagado.</summary>
    string? CameraUrl(string reference);

    /// <summary>La fuente de audio que oye un micrófono (id de <c>MainWindow.AudioSources</c>).</summary>
    string AudioSourceOf(string reference);

    void SetAudioSource(string reference, string kind);

    /// <summary>El menú contextual del lienzo (diseno.md §3.2) junto al puntero, con los mismos ids que el teclado.</summary>
    void ShowContextMenu(ContextTarget target, Microsoft.UI.Xaml.UIElement anchor, Windows.Foundation.Point position);
}

/// <summary>Qué había bajo el clic derecho; cada uno tiene su menú.</summary>
internal enum ContextTarget
{
    Empty,
    Component,
    Wire,
}

/// <summary>
/// Todo lo que una vista necesita, en un solo objeto. La ventana crea las vistas desde XAML y luego llama a
/// <see cref="IEditorView.Attach"/>; ninguna vista busca servicios por su cuenta. Mismo patrón que Rodaje.
/// </summary>
internal sealed class EditorServices(EditorSession session, SettingsStore settings, IShellHost shell, Views.Canvas.Thumbnails thumbnails)
{
    // dist\Unicomp\Unicomp.exe y dist\biblioteca van juntos.
    public static string LibraryDirectory { get; } = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "biblioteca"))
        ? Path.Combine(AppContext.BaseDirectory, "biblioteca") : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "biblioteca"));

    public static Rodaje.Packages.PackageLocations LibraryLocations => Services.AppDataPaths.LibraryLocations(LibraryDirectory);

    public static Unicomp.Core.Catalog.LibrarySet LoadLibrary() => Unicomp.Core.Catalog.LibrarySet.Load(LibraryLocations,
        File.Exists(CatalogPath) ? Unicomp.Core.Catalog.CatalogJson.ReadFile(CatalogPath) : null);

    public static string CatalogPath { get; } = Path.Combine(LibraryDirectory, "catalogo.json");

    // Las guías de serie se publican en dist\guias (app.ps1); en desarrollo valen las de guias\ del repositorio (dos niveles sobre el exe).
    public static string GuidesDirectory { get; } =
        new[] { Path.Combine(AppContext.BaseDirectory, "..", "guias"), Path.Combine(AppContext.BaseDirectory, "..", "..", "guias") }
            .Select(Path.GetFullPath).FirstOrDefault(Directory.Exists) ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "guias"));

    /// <summary>Única fuente de verdad: montaje, historia, selección, simulación y guía.</summary>
    public EditorSession Session { get; } = session;

    public SettingsStore Settings { get; } = settings;

    public IShellHost Shell { get; } = shell;

    /// <summary>La barra de progreso de las operaciones largas (compilar, depurar, instalar, exportar…): <c>Progress.RunAsync</c>.</summary>
    public ProgressPresenter Progress { get; } = new(shell, settings);

    /// <summary>Miniaturas de las piezas del catálogo (B2): <c>GetOrRender(definición)</c> y <c>Invalidate(glb)</c>.</summary>
    public Views.Canvas.Thumbnails Thumbnails { get; } = thumbnails;
}

/// <summary>Una vista del editor. <see cref="Attach"/> se llama una vez, en el hilo de la interfaz, tras crearla.</summary>
internal interface IEditorView
{
    void Attach(EditorServices services);
}
