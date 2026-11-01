using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Shortcuts;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;

namespace Unicomp.App.Shell;

/// <summary>
/// Las acciones por id: menús, botones, vistas y teclado pasan por el mismo <see cref="ShortcutRouter"/>, que emite
/// <c>Invoked</c> y llama a <see cref="Execute"/>. Las teclas salen de <see cref="ShortcutCatalog"/> (diseno.md §3.9) más
/// los cambios de la persona en <c>atajos.json</c>; <see cref="KeyboardShortcutHost"/> las escucha en la raíz.
/// </summary>
internal sealed partial class MainWindow
{
    private const int EscapeKey = 0x1B;

    private readonly ShortcutRouter _router = new(ShortcutCatalog.CreateRegistry());
    private readonly ShortcutStore _shortcutStore = new(ShortcutStore.DefaultPath);

    private ShortcutRegistry Shortcuts => _router.Registry;

    private void SetUpShortcuts()
    {
        foreach (ShortcutAction action in Shortcuts.Actions)
        {
            _router.Bind(action.Id, () => Execute(action.Id));
        }

        if (_shortcutStore.Load(Shortcuts) is { } warning)
        {
            Notify(NotificationSeverity.Warning, "Atajos", warning);
        }

        Shortcuts.Changed += (_, _) => SaveShortcuts();
        // Esc cierra la página abierta antes de contar como atajo; el resto lo decide el router según el foco.
        _ = new KeyboardShortcutHost(Root, _router, chord =>
        {
            if (chord.Key != EscapeKey || ModalLayer.Visibility != Visibility.Visible)
            {
                return false;
            }

            ClosePage();
            return true;
        });
        TitleBar.ShowShortcuts(Shortcuts);
        foreach (FrameworkElement element in Toolbar.Children.Concat(ViewTabs.Children).OfType<FrameworkElement>())
        {
            if (element.Tag is string id && Shortcuts.Find(id) is not null)
            {
                ToolTipService.SetToolTip(element, Shortcuts.Describe(id));
            }
        }

        foreach (string key in new[] { "ComponentMenu", "WireMenu", "EmptyMenu" })
        {
            foreach (MenuFlyoutItem item in ContextMenu(key).Items.OfType<MenuFlyoutItem>())
            {
                item.KeyboardAcceleratorTextOverride = Shortcuts.GetKeyText((string)item.Tag);
            }
        }
    }

    private MenuFlyout ContextMenu(string key) => WinRT.CastExtensions.As<MenuFlyout>(Root.Resources[key]);

    public void ShowContextMenu(ContextTarget target, UIElement anchor, Windows.Foundation.Point position)
    {
        MenuFlyout menu = ContextMenu(target switch { ContextTarget.Component => "ComponentMenu", ContextTarget.Wire => "WireMenu", _ => "EmptyMenu" });
        // Color y forma son del cable físico: en Esquema el seleccionado es el lógico.
        foreach (MenuFlyoutSubItem sub in menu.Items.OfType<MenuFlyoutSubItem>())
        {
            sub.Visibility = Canvas.ShowingSchematic ? Visibility.Collapsed : Visibility.Visible;
        }

        menu.ShowAt(anchor, new FlyoutShowOptions { Position = position });
    }

    private void SaveShortcuts()
    {
        try
        {
            _shortcutStore.Save(Shortcuts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Error, "No se pudieron guardar los atajos", ex.Message);
        }
    }

    /// <summary>Menús, botones y vistas: la misma acción que el teclado, por el router.</summary>
    public void Invoke(string id) => _router.Invoke(id);

    private void Execute(string id)
    {
        if (Session is not { } session)
        {
            if (id == "file.exit") Close();
            else if (id == "file.preferences") UiTask.Run(ShowPreferencesAsync());
            else if (id == "help.about") OpenAbout();
            else if (id == "help.shortcuts") OpenShortcuts();
            return;
        }

        switch (id)
        {
            case "file.new": UiTask.Run(NewAsync()); break;
            case "file.open": UiTask.Run(OpenAsync()); break;
            case "file.save": UiTask.Run(SaveAsync(saveAs: false)); break;
            case "file.saveAs": UiTask.Run(SaveAsync(saveAs: true)); break;
            case "file.close": UiTask.Run(CloseDocumentAsync()); break;
            case "file.exportPng": UiTask.Run(ExportPngAsync()); break;
            case "file.exportSvg": UiTask.Run(ExportSvgAsync()); break;
            case "file.exportBom": UiTask.Run(ExportBomAsync()); break;
            case "file.preferences": UiTask.Run(ShowPreferencesAsync()); break;
            case "file.exit": UiTask.Run(ConfirmCloseAsync()); break;
            case "edit.undo": session.Undo(); Refresh(); break;
            case "edit.redo": session.Redo(); Refresh(); break;
            case "edit.copy": UiTask.Run(CopyAsync()); break;
            case "edit.delete":
                if (Canvas.ShowingSchematic) session.Schematic.DeleteSelected(); else session.DeleteSelected();
                Refresh();
                break;
            case "edit.selectAll":
                if (Canvas.ShowingSchematic) session.Schematic.SelectAll(); else session.SelectAll();
                Refresh();
                break;
            case "edit.rotate":
                if (Canvas.ShowingSchematic) session.Schematic.RotateSelected(); else session.Rotate();
                Refresh();
                break;
            case "edit.flip":
                if (Canvas.ShowingSchematic) session.Schematic.FlipSelected();
                Refresh();
                break;
            case "edit.sheet": OpenSelectedSheet(); break;
            case "edit.wireShapeArc": SetWireShape(WireShape.Arc); break;
            case "edit.wireShapeBridge": SetWireShape(WireShape.Bridge); break;
            case "edit.wireShapeStraight": SetWireShape(WireShape.Straight); break;
            case "mode.select":
            case "mode.cancel":
                Canvas.Schematic.CancelEditing();
                session.Cancel();
                session.Schematic.Cancel();
                Refresh("Modo selección.");
                break;
            case "mode.wire":
                session.BeginWire();
                Refresh(session.Mode == EditorMode.Wire ? "Modo cable: clic en un pin o hueco y clic en otro." : "Modo selección.");
                break;
            case "mode.measure":
                session.BeginMeasure();
                if (session.Mode == EditorMode.Measure && _settings.Current.BenchCollapsed && _settings.Current.OpenBenchOnMeasure) ToggleBench();
                Refresh(session.Mode == EditorMode.Measure ? "Multímetro: clic en un hueco o pin para cada punta; Ω solo con la simulación en pausa." : "Modo selección.");
                break;
            case "view.assembly": SetView(CanvasView.Assembly); break;
            case "view.schematic": SetView(CanvasView.Schematic); break;
            case "view.split": SetView(CanvasView.Split); break;
            case "view.cycle": SetView((CanvasView)(((int)Canvas.View + 1) % 3)); break;
            case "view.fit":
                if (Canvas.ShowingSchematic) Canvas.Schematic.Fit(); else Canvas.Assembly.Camera.Frame(session.SceneBounds());
                Refresh();
                break;
            case "view.top": Canvas.Assembly.Camera.TopView(); Refresh("Vista cenital ortográfica: Exportar PNG la guarda para el informe; arrastrar vuelve a perspectiva."); break;
            case "view.grid":
                _settings.Current.ShowGrid = !_settings.Current.ShowGrid;
                Canvas.Assembly.Invalidate();
                SyncModeButtons();
                Hint(_settings.Current.ShowGrid ? "Rejilla visible." : "Rejilla oculta.");
                break;
            case "view.presentation":
                _settings.Current.Presentation = !_settings.Current.Presentation;
                ApplyAppearance();
                Hint(_settings.Current.Presentation ? "Modo Presentación: trazos y texto más grandes (Ctrl+Mayús+P lo quita)." : "Modo Presentación desactivado.");
                break;
            case "view.scale90": SetScale(90); break;
            case "view.scale100": SetScale(100); break;
            case "view.scale110": SetScale(110); break;
            case "view.scale125": SetScale(125); break;
            case "view.catalog": _settings.Current.CatalogCollapsed = !_settings.Current.CatalogCollapsed; FitSidePanels(); break;
            case "view.rightPanel": _settings.Current.RightPanelCollapsed = !_settings.Current.RightPanelCollapsed; FitSidePanels(); break;
            case "view.bench": ToggleBench(); break;
            case "view.searchCatalog":
                if (_settings.Current.CatalogCollapsed) { _settings.Current.CatalogCollapsed = false; FitSidePanels(); }
                Catalog.FocusSearch();
                break;
            case "sim.toggle":
                if (session.Live.Running) session.Live.Pause(); else session.Live.Run();
                Refresh(session.Live.Running ? "Simulando." : "Simulación en pausa.");
                break;
            case "sim.reset": session.Live.Reset(); Refresh("Simulación reiniciada."); break;
            case "sim.flow":
                Canvas.Assembly.AnimateFlow = !Canvas.Assembly.AnimateFlow;
                Canvas.Assembly.Invalidate();
                break;
            case "guide.open": UiTask.Run(OpenGuideAsync()); break;
            case "guide.next": if (session.GuideNext()) Refresh(); break;
            case "help.shortcuts": OpenShortcuts(); break;
            case "help.about": OpenAbout(); break;
            default: Hint("Esta acción llega en una ronda posterior."); break;
        }
    }

    /// <summary>Con un cable seleccionado en Montaje cambia su trazado (un paso de deshacer); si no, fija la forma de los cables nuevos.</summary>
    private void SetWireShape(WireShape shape)
    {
        EditorSession session = Session!;
        if (session.SelectedWire is { } wire && !Canvas.ShowingSchematic)
        {
            session.Views.SetWireShape(wire, shape);
            session.ViewsChanged();
            Refresh($"Cable {wire} en {WireRoute.Display(shape)}.");
            return;
        }

        session.NewWireShape = shape;
        Refresh($"Cables nuevos en {WireRoute.Display(shape)}.");
    }

    /// <summary>Montaje, Esquema o Dividido (Ctrl+1/2/3, Ctrl+Tab cicla): el lienzo cambia, el segmentado lo refleja y la pista explica la vista.</summary>
    private void SetView(CanvasView view)
    {
        Canvas.Show(view);
        AssemblyTab.IsChecked = view == CanvasView.Assembly;
        SchematicTab.IsChecked = view == CanvasView.Schematic;
        SplitTab.IsChecked = view == CanvasView.Split;
        Session?.Cancel();
        Refresh(view switch
        {
            CanvasView.Schematic => "Esquema: clic en el catálogo añade, arrastra símbolos, arrastra de pin a pin para cablear, Supr borra, rueda acerca, botón central desplaza, Ctrl+Z/Y.",
            CanvasView.Split => "Dividido: montaje a la izquierda y esquema a la derecha; las teclas actúan sobre la última vista pulsada.",
            _ => "3D: clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.",
        });
    }
}
