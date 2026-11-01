using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rodaje.App.Services.Crashes;
using Unicomp.Core.Editor;
using Windows.System;

namespace Unicomp.App.Shell;

/// <summary>Las acciones por id: menús, botones y teclado invocan el mismo <see cref="Invoke"/>. A5 lo sustituye por el registro de atajos.</summary>
internal sealed partial class MainWindow
{
    // Teclas de fábrica (diseno.md §3.9) de lo que ya existe; A5 trae la tabla completa y el rebind.
    private static readonly (VirtualKey Key, VirtualKeyModifiers Modifiers, string Id)[] FactoryKeys =
    [
        (VirtualKey.N, VirtualKeyModifiers.Control, "file.new"), (VirtualKey.O, VirtualKeyModifiers.Control, "file.open"),
        (VirtualKey.S, VirtualKeyModifiers.Control, "file.save"), (VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "file.saveAs"),
        (VirtualKey.Z, VirtualKeyModifiers.Control, "edit.undo"), (VirtualKey.Y, VirtualKeyModifiers.Control, "edit.redo"),
        (VirtualKey.C, VirtualKeyModifiers.Control, "edit.copy"), (VirtualKey.Delete, VirtualKeyModifiers.None, "edit.delete"),
        (VirtualKey.R, VirtualKeyModifiers.None, "edit.rotate"), (VirtualKey.V, VirtualKeyModifiers.None, "edit.flip"),
        (VirtualKey.S, VirtualKeyModifiers.None, "mode.select"), (VirtualKey.W, VirtualKeyModifiers.None, "mode.wire"),
        (VirtualKey.M, VirtualKeyModifiers.None, "mode.measure"), (VirtualKey.Escape, VirtualKeyModifiers.None, "mode.cancel"),
        (VirtualKey.Number1, VirtualKeyModifiers.Control, "view.assembly"), (VirtualKey.Number2, VirtualKeyModifiers.Control, "view.schematic"),
        (VirtualKey.F, VirtualKeyModifiers.None, "view.fit"), (VirtualKey.Number7, VirtualKeyModifiers.None, "view.top"),
        (VirtualKey.F7, VirtualKeyModifiers.None, "view.catalog"), (VirtualKey.F8, VirtualKeyModifiers.None, "view.rightPanel"),
        (VirtualKey.F9, VirtualKeyModifiers.None, "view.bench"),
        (VirtualKey.F5, VirtualKeyModifiers.None, "sim.toggle"), (VirtualKey.F5, VirtualKeyModifiers.Control, "sim.reset"),
        (VirtualKey.I, VirtualKeyModifiers.None, "sim.flow"), (VirtualKey.Right, VirtualKeyModifiers.Control, "guide.next"),
    ];

    private void SetUpShortcuts()
    {
        foreach (var (key, modifiers, id) in FactoryKeys)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, e) => e.Handled = InvokeFromKeyboard(id);
            Root.KeyboardAccelerators.Add(accelerator);
        }
    }

    /// <summary>Mientras se escribe en un cuadro de texto solo pasan las de Archivo; con una página abierta, Esc la cierra y Archivo sigue.</summary>
    private bool InvokeFromKeyboard(string id)
    {
        bool file = id.StartsWith("file.", StringComparison.Ordinal);
        if (!file && FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox)
        {
            return false;
        }

        if (ModalLayer.Visibility == Visibility.Visible)
        {
            if (id == "mode.cancel") ClosePage();
            else if (file) Invoke(id);
            return true;
        }

        Invoke(id);
        return true;
    }

    public void Invoke(string id)
    {
        if (Session is not { } session)
        {
            if (id == "file.exit") Close();
            else if (id == "help.about") OpenAbout();
            return;
        }

        switch (id)
        {
            case "file.new": UiTask.Run(NewAsync()); break;
            case "file.open": UiTask.Run(OpenAsync()); break;
            case "file.save": UiTask.Run(SaveAsync(saveAs: false)); break;
            case "file.saveAs": UiTask.Run(SaveAsync(saveAs: true)); break;
            case "file.exportPng": UiTask.Run(ExportPngAsync()); break;
            case "file.exportSvg": UiTask.Run(ExportSvgAsync()); break;
            case "file.exportBom": UiTask.Run(ExportBomAsync()); break;
            case "file.exit": Close(); break;
            case "edit.undo": session.Undo(); Refresh(); break;
            case "edit.redo": session.Redo(); Refresh(); break;
            case "edit.copy": UiTask.Run(CopyAsync()); break;
            case "edit.delete":
                if (Canvas.ShowingSchematic) session.Schematic.DeleteSelected(); else session.DeleteSelected();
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
            case "mode.select":
            case "mode.cancel":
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
                if (session.Mode == EditorMode.Measure && _settings.Current.BenchCollapsed) ToggleBench();
                Refresh(session.Mode == EditorMode.Measure ? "Multímetro: clic en un hueco o pin para cada punta; Ω solo con la simulación en pausa." : "Modo selección.");
                break;
            case "view.assembly": SetView(schematic: false); break;
            case "view.schematic": SetView(schematic: true); break;
            case "view.fit": Canvas.Assembly.Camera.Frame(session.SceneBounds()); Refresh(); break;
            case "view.top": Canvas.Assembly.Camera.TopView(); Refresh("Vista cenital ortográfica: Exportar PNG la guarda para el informe; arrastrar vuelve a perspectiva."); break;
            case "view.catalog": _settings.Current.CatalogCollapsed = !_settings.Current.CatalogCollapsed; FitSidePanels(); break;
            case "view.rightPanel": _settings.Current.RightPanelCollapsed = !_settings.Current.RightPanelCollapsed; FitSidePanels(); break;
            case "view.bench": ToggleBench(); break;
            case "sim.toggle":
                if (session.Live.Running) session.Live.Pause(); else session.Live.Run();
                Refresh(session.Live.Running ? "Simulando." : "Simulación en pausa.");
                break;
            case "sim.reset": session.Live.Reset(); Refresh("Simulación reiniciada."); break;
            case "sim.flow":
                Canvas.Assembly.AnimateFlow = !Canvas.Assembly.AnimateFlow;
                FlowButton.IsChecked = Canvas.Assembly.AnimateFlow;
                Canvas.Assembly.Invalidate();
                break;
            case "guide.open": UiTask.Run(OpenGuideAsync()); break;
            case "guide.next": if (session.GuideNext()) Refresh(); break;
            case "help.about": OpenAbout(); break;
            default: Notify("Esta acción llega en una ronda posterior."); break;
        }
    }

    private void SetView(bool schematic)
    {
        Canvas.ShowingSchematic = schematic;
        AssemblyTab.IsChecked = !schematic;
        SchematicTab.IsChecked = schematic;
        Session?.Cancel();
        Refresh(schematic
            ? "Esquema: clic en el catálogo añade, arrastra símbolos, arrastra de pin a pin para cablear, Supr borra, rueda acerca, botón central desplaza, Ctrl+Z/Y."
            : "3D: clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.");
    }
}
