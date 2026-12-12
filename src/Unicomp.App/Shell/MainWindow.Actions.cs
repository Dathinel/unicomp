// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Microsoft.UI.Xaml.Input;
using Rodaje.App.Services.Shortcuts;
using Unicomp.App.Services.Onboarding;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Vec3 = System.Numerics.Vector3;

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

    private KeyboardShortcutHost? _keyboard;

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
        // Antes que los atajos: Esc deja un cuadro del inspector como estaba o cierra la página abierta; un dígito con el foco en el
        // lienzo y una pieza seleccionada abre el campo Valor del inspector con ese dígito (diseno.md §3.4; así 7 no es Cenital).
        _keyboard = new KeyboardShortcutHost(Root, _router, chord =>
        {
            if (chord.Key == EscapeKey && Inspector.CancelEditing())
            {
                Canvas.Focus(FocusState.Programmatic);
                return true;
            }

            if (chord.Modifiers == KeyModifiers.None && InspectorFields.DigitOf(chord.Key) is { } digit && ModalLayer.Visibility != Visibility.Visible && FocusInCanvas() && Inspector.CanType)
            {
                ShowInspectorTab();
                Inspector.BeginTyping(digit);
                return true;
            }

            if (chord.Key != EscapeKey || ModalLayer.Visibility != Visibility.Visible)
            {
                return false;
            }

            ClosePage();
            return true;
        });
        TitleBar.ShowShortcuts(Shortcuts);
        foreach (FrameworkElement element in Toolbar.Children.Concat(ViewTabs.Children).OfType<FrameworkElement>().Concat(Canvas.Sketch.ToolButtons).Concat(Canvas.Part.ToolButtons))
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

    private bool FocusInCanvas() =>
        Root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focused and not TextBox && KeyboardShortcutHost.IsInsideCanvas(focused);

    /// <summary>El panel derecho a la vista con la pestaña Inspector delante (edición directa, Cambiar valor…).</summary>
    private void ShowInspectorTab()
    {
        if (_settings.Current.RightPanelCollapsed)
        {
            _settings.Current.RightPanelCollapsed = false;
            FitSidePanels();
        }

        InspectorTab.IsChecked = true;
    }

    /// <summary>El panel derecho a la vista con la pestaña Guía delante (al abrir una guía).</summary>
    private void ShowGuideTab()
    {
        if (_settings.Current.RightPanelCollapsed)
        {
            _settings.Current.RightPanelCollapsed = false;
            FitSidePanels();
        }

        GuideTab.IsChecked = true;
    }

    /// <summary>«Ver en esquema» / «Ver en montaje»: la pieza seleccionada queda seleccionada y centrada en la otra vista.</summary>
    private void ViewSelectionIn(bool schematic)
    {
        if (Session is not { } session)
        {
            return;
        }

        string? reference = Canvas.ShowingSchematic ? session.Schematic.SelectedReference : session.Selected;
        if (reference is null)
        {
            Hint("Selecciona una pieza para verla en la otra vista.");
            return;
        }

        if (schematic)
        {
            if (Canvas.View == CanvasView.Assembly) SetView(CanvasView.Schematic);
            session.Schematic.SelectReference(reference);
            Canvas.Schematic.CenterOn(reference);
        }
        else
        {
            if (Canvas.View == CanvasView.Schematic) SetView(CanvasView.Assembly);
            session.SelectReference(reference);
            CenterAssemblyOn(reference);
        }

        Refresh($"{reference} en {(schematic ? "el esquema" : "el montaje")}.");
    }

    /// <summary>Ctrl+Inicio: la cámara (o el visor del esquema) sobre la pieza seleccionada sin cambiar el zoom.</summary>
    private void CenterSelection()
    {
        if (Session is not { } session)
        {
            return;
        }

        if (Canvas.ShowingSchematic)
        {
            if (session.Schematic.SelectedReference is { } r) Canvas.Schematic.CenterOn(r); else Hint("Selecciona un símbolo para centrarlo.");
        }
        else if (session.Selected is { } reference)
        {
            CenterAssemblyOn(reference);
            Refresh();
        }
        else
        {
            Hint("Selecciona una pieza para centrarla.");
        }
    }

    private void CenterAssemblyOn(string reference)
    {
        if (Session?.Views.Layout.PlacementOf(reference) is { } p)
        {
            Canvas.Assembly.Camera.Target = p.Position.ToNumerics();
            Canvas.Assembly.Invalidate();
        }
    }

    /// <summary>«Mostrar dónde» de la guía (diseno.md §3.5): en Esquema centra el símbolo del pin magenta; en Montaje la cámara va al centro de los puntos magenta del paso.</summary>
    private void ShowGuideMarkers(EditorSession session)
    {
        if (session.Guide is null)
        {
            Hint("No hay guía abierta.");
            return;
        }

        if (Canvas.ShowingSchematic)
        {
            if (session.GuidePins().FirstOrDefault() is { } pin) { Canvas.Schematic.CenterOn(pin.Component); Refresh("El paso marca esos pines en magenta."); }
            else Hint("Este paso no marca pines en el esquema.");
            return;
        }

        var marks = session.GuideMarkers().ToList();
        if (marks.Count == 0)
        {
            Hint("Este paso no marca nada en el montaje.");
            return;
        }

        var size = Canvas.Assembly.ViewportSize;
        Views.Guide.Logic.GuideCamera.Show(Canvas.Assembly.Camera, marks, (float)(Math.Max(1, size.Width) / Math.Max(1, size.Height)));
        Canvas.Assembly.Invalidate();
        Refresh("Cámara sobre lo marcado en magenta.");
    }

    /// <summary>Panel Avisos: la pieza (o el cable físico, por el id del aviso de color) queda seleccionada y centrada en la vista que se está mirando.</summary>
    public void Reveal(string id)
    {
        if (Session is not { } session)
        {
            return;
        }

        bool isWire = session.Views.Circuit.Components.All(c => c.Reference != id);
        if (Canvas.ShowingSchematic)
        {
            if (!isWire)
            {
                session.Schematic.SelectReference(id);
                Canvas.Schematic.CenterOn(id);
            }
        }
        else if (isWire)
        {
            session.SelectWire(id);
            if (session.Wires().FirstOrDefault(w => w.Id == id) is { } wire)
            {
                Canvas.Assembly.Camera.Target = wire.Route.At(0.5f).ToNumerics();
            }
        }
        else
        {
            session.SelectReference(id);
            CenterAssemblyOn(id);
        }

        Refresh($"{id} seleccionado desde los avisos.");
    }

    public void ShowWarnings(string reference)
    {
        WarningsTab.IsChecked = true;
        Warnings.Expand(reference);
    }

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
            Notify(NotificationSeverity.Error, "No se pudieron guardar los atajos", Services.Notifications.ErrorText.Of(ex));
        }
    }

    /// <summary>Menús, botones y vistas: la misma acción que el teclado, por el router.</summary>
    public void Invoke(string id) => _router.Invoke(id);

    private void Execute(string id)
    {
        if (_termsPending) return;
        if (Session is not { } session)
        {
            if (id == "file.exit") Close();
            else if (id == "file.library") OpenLibrary();
            else if (id == "file.preferences") UiTask.Run(ShowPreferencesAsync());
            else if (id.StartsWith("help.", StringComparison.Ordinal)) ExecuteHelp(id);
            else if (id == "file.report") Hint("Abre un montaje para hacer su informe.");
            return;
        }

        if (Canvas.SketchOpen && ExecuteSketch(session, id))
        {
            return;
        }

        if (Canvas.PartOpen && ExecutePart(session, id))
        {
            return;
        }

        if (ExecuteAnimation(id))
        {
            return;
        }

        if (ExecuteAssembly(id))
        {
            return;
        }

        if (id.StartsWith("mode.", StringComparison.Ordinal) && id != "mode.hand") Canvas.Assembly.HandMode = Canvas.Schematic.HandMode = false;
        switch (id)
        {
            case "file.new": UiTask.Run(NewAsync()); break;
            case "file.open": UiTask.Run(OpenAsync()); break;
            case "file.save" when Canvas.View == CanvasView.Code && !HasChanges:
                // En Código, Ctrl+S guarda los archivos del sketch; el montaje solo si también cambió (o lleva el programa dentro).
                UiTask.Run(SaveCodeAsync());
                break;
            case "file.save": UiTask.Run(SaveAsync(saveAs: false)); break;
            case "file.saveAs": UiTask.Run(SaveAsync(saveAs: true)); break;
            case "file.close": UiTask.Run(CloseDocumentAsync()); break;
            case "file.importStep": UiTask.Run(ImportAsync("el STEP", ".step;*.stp")); break;
            case "file.importMesh": UiTask.Run(ImportAsync("la malla", ".stl;*.3mf;*.obj;*.glb")); break;
            case "file.importScad": UiTask.Run(ImportAsync("el OpenSCAD", ".scad")); break;
            case "file.exportStep": UiTask.Run(ExportStepAsync(Core.Cad.Kernel.StepSchema.Ap214)); break;
            case "file.exportStep242": UiTask.Run(ExportStepAsync(Core.Cad.Kernel.StepSchema.Ap242)); break;
            case "file.exportObj": UiTask.Run(ExportObjAsync()); break;
            case "file.exportPng": UiTask.Run(ExportPngAsync()); break;
            case "file.exportSvg": UiTask.Run(ExportSvgAsync()); break;
            case "file.exportSchematicPng": UiTask.Run(ExportSchematicPngAsync()); break;
            case "file.exportBom": UiTask.Run(ExportBomAsync()); break;
            case "file.exportMeasurements": UiTask.Run(ExportMeasurementsAsync()); break;
            case "file.exportScopeCsv": UiTask.Run(ExportScopeCsvAsync()); break;
            case "file.exportWord": OpenReport(word: true); break;
            case "file.copyBom": CopyBom(); break;
            case "file.library": OpenLibrary(); break;
            case "file.saveOwnPart": UiTask.Run(SaveOwnPartAsync()); break;
            case "file.preferences": UiTask.Run(ShowPreferencesAsync()); break;
            case "file.exit": UiTask.Run(ConfirmCloseAsync()); break;
            case "edit.undo": session.Undo(); Refresh(); break;
            case "edit.redo": session.Redo(); Refresh(); break;
            case "edit.copy":
                if (Canvas.ShowingSchematic) Refresh(session.Schematic.Copy() ? "Copiado: Ctrl+V pega con referencias nuevas (cada vez un poco más abajo)." : "Selecciona símbolos para copiarlos (en el montaje, Ctrl+C copia la vista 3D como imagen).");
                else UiTask.Run(CopyAsync());
                break;
            case "edit.cut":
                if (Canvas.ShowingSchematic) Refresh(session.Schematic.Cut() ? "Cortado: Ctrl+V lo pega con referencias nuevas." : "Selecciona símbolos del esquema para cortarlos.");
                else Hint("Cortar actúa sobre el esquema: pasa a Esquema (Ctrl+2) y selecciona símbolos.");
                break;
            case "edit.paste":
            case "edit.duplicate":
                if (!Canvas.ShowingSchematic) { Hint("Pegar y Duplicar actúan sobre el esquema: pasa a Esquema (Ctrl+2); en el montaje llegan en una ronda posterior."); break; }
                IReadOnlyList<string> pasted = id == "edit.paste" ? session.Schematic.Paste() : session.Schematic.Duplicate();
                Refresh(pasted.Count == 0 ? (id == "edit.paste" ? "Nada que pegar: copia símbolos del esquema con Ctrl+C." : "Selecciona símbolos para duplicarlos.") : $"{(id == "edit.paste" ? "Pegado" : "Duplicado")}: {string.Join(", ", pasted)} (Ctrl+Z lo deshace).");
                break;
            case "edit.nudge": Nudge(1); break;
            case "edit.nudgeBig": Nudge((int)Core.Schematic.AutoLayoutSchematic.RowSpacing); break;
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
            case "edit.arrange":
                int arranged = session.Schematic.Arrange();
                Refresh(arranged switch
                {
                    0 => "Esquema ya ordenado: nada se pisa.",
                    1 => "Esquema ordenado: 1 símbolo o cable recolocado; el resto no se toca (Ctrl+Z lo deshace).",
                    _ => $"Esquema ordenado: {arranged} símbolos o cables recolocados; el resto no se toca (Ctrl+Z lo deshace).",
                });
                break;
            case "edit.relayout":
                session.Schematic.Relayout();
                Refresh("Esquema ordenado entero por flujo de señal; mientras no muevas nada a mano se reordena solo al cambiar el circuito (Ctrl+Z lo deshace).");
                break;
            case "edit.allPins":
                Refresh(session.Schematic.ToggleAllPins() switch
                {
                    true => "El módulo enseña solo los pines cableados.",
                    false => "El módulo enseña todos sus pines.",
                    _ => "Selecciona en el esquema un módulo, un integrado o un conector.",
                });
                break;
            case "edit.sheet": OpenSelectedSheet(); break;
            case "edit.editValue": ShowInspectorTab(); Inspector.FocusValue(); break;
            case "edit.viewInSchematic": ViewSelectionIn(schematic: true); break;
            case "edit.viewInAssembly": ViewSelectionIn(schematic: false); break;
            case "view.centerSelection": CenterSelection(); break;
            case "edit.wireShapeArc": SetWireShape(WireShape.Arc); break;
            case "edit.wireShapeBridge": SetWireShape(WireShape.Bridge); break;
            case "edit.wireShapeStraight": SetWireShape(WireShape.Straight); break;
            case "edit.straightenWire":
                if (!Canvas.ShowingSchematic && session.StraightenSelectedWire()) Refresh("Cable enderezado: vuelve a su trazado calculado.");
                else Hint("Selecciona un cable en el montaje para enderezarlo.");
                break;
            case "mode.select":
            case "mode.cancel":
                Canvas.Schematic.CancelEditing();
                session.Cancel();
                session.Schematic.Cancel();
                Refresh("Modo selección.");
                break;
            case "mode.wire":
                session.BeginWire();
                if (session.Mode == EditorMode.Wire) ShowHint(OnboardingGuide.FirstWire);
                Refresh(session.Mode == EditorMode.Wire ? "Modo cable: clic en un pin o hueco y clic en otro." : "Modo selección.");
                break;
            case "mode.hand":
                session.Cancel();
                session.Schematic.Cancel();
                Canvas.Assembly.HandMode = Canvas.Schematic.HandMode = !Canvas.Assembly.HandMode;
                Refresh(Canvas.Assembly.HandMode ? "Modo mano: arrastra para desplazar la vista." : "Modo selección.");
                break;
            case "mode.measure":
                session.BeginMeasure();
                if (session.Mode == EditorMode.Measure && _settings.Current.BenchCollapsed && _settings.Current.OpenBenchOnMeasure) ToggleBench();
                Refresh(session.Mode == EditorMode.Measure ? "Multímetro: clic en un hueco o pin para cada punta; Ω solo con la simulación en pausa." : "Modo selección.");
                break;
            case "view.assembly": SetView(CanvasView.Assembly); break;
            case "view.schematic": SetView(CanvasView.Schematic); break;
            case "view.split": SetView(CanvasView.Split); break;
            case "view.mechanics": SetView(CanvasView.Mechanics); break;
            case "view.code": SetView(CanvasView.Code); break;
            case "view.sketch": SetView(CanvasView.Mechanics, sketch: true); break;
            case "view.part": OpenPart(session); break;
            case "view.drawing":
                SetView(CanvasView.Mechanics, drawing: true);
                Canvas.Drawing.Open(Canvas.Mechanics.SelectedPart);
                break;
            case "part.new":
                session.Part.NewPart();
                SetView(CanvasView.Mechanics, part: true);
                break;
            case "view.cycle": SetView((CanvasView)(((int)Canvas.View + 1) % 5)); break;
            case "view.fit":
                if (Canvas.ShowingSchematic) Canvas.Schematic.Fit();
                else if (Canvas.View == CanvasView.Mechanics && Canvas.Assembly.MechanicsItems is { Count: > 0 } items) Canvas.Assembly.Fit([Views.Mechanics.Logic.MechanicsPanel.Bounds(items)]);
                else Canvas.Assembly.Fit(session.SceneBoxes());
                Refresh();
                break;
            case "view.zoomIn":
            case "view.zoomOut":
                float steps = id == "view.zoomIn" ? 1 : -1;
                if (Canvas.ShowingSchematic) Canvas.Schematic.ZoomBy(steps); else { Canvas.Assembly.Camera.Zoom(steps); Canvas.Assembly.Invalidate(); }
                break;
            case "view.zoom100":
                if (Canvas.ShowingSchematic) Canvas.Schematic.ZoomDefault(); else Hint("Zoom 100 % es del esquema; en el montaje, F encuadra.");
                break;
            case "view.lookThrough": ToggleLookThrough(session); break;
            case "view.top": Canvas.Assembly.ExitLookThrough(); Canvas.Assembly.Camera.TopView(); Refresh("Vista cenital ortográfica: Exportar PNG la guarda para el informe; arrastrar vuelve a perspectiva."); break;
            case "view.grid":
                _settings.Current.ShowGrid = !_settings.Current.ShowGrid;
                Canvas.Assembly.Invalidate();
                SyncModeButtons();
                Hint(_settings.Current.ShowGrid ? "Rejilla visible." : "Rejilla oculta.");
                break;
            case "view.pinLabels":
                _settings.Current.ShowPinLabels = !_settings.Current.ShowPinLabels;
                Refresh(_settings.Current.ShowPinLabels ? "Nombres de pines visibles al acercar." : "Nombres de pines ocultos.");
                break;
            case "view.layerWires": ToggleLayer(AppSettings.LayerWires, "cables"); break;
            case "view.layerLabels": ToggleLayer(AppSettings.LayerLabels, "etiquetas"); break;
            case "view.layerWarnings": ToggleLayer(AppSettings.LayerWarnings, "avisos"); break;
            case "view.layerComments": ToggleLayer(AppSettings.LayerComments, "comentarios"); break;
            case "view.layerGuide": ToggleLayer(AppSettings.LayerGuide, "marcadores de guía"); break;
            case "view.layerLive": ToggleLayer(AppSettings.LayerLive, "tensiones y corrientes"); break;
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
            case "view.team": ShowTeam(); break;
            case "view.rightPanel": _settings.Current.RightPanelCollapsed = !_settings.Current.RightPanelCollapsed; FitSidePanels(); break;
            case "view.bench": ToggleBench(); break;
            case "view.timeline": ToggleTimeline(); break;
            case "view.animLookThrough": ToggleAnimLookThrough(); break;
            case "view.searchCatalog":
                if (_settings.Current.CatalogCollapsed) { _settings.Current.CatalogCollapsed = false; FitSidePanels(); }
                Catalog.FocusSearch();
                break;
            case "sim.toggle" or "sim.reset" when session.Live.Fault is not null:
                Refresh("Detenida por corto: corrige el circuito o pulsa Reintentar.");
                break;
            case "sim.toggle" when StartNeedsCompile(session):
                UiTask.Run(CompileAndRunAsync(null));
                break;
            case "sim.toggle":
                if (session.Live.Running) session.Live.Pause(); else session.Live.Run();
                Refresh(session.Live.Running ? "Simulando." : "Simulación en pausa.");
                break;
            case "sim.retry":
                session.Live.Reset();
                session.Live.Run();
                Refresh("Simulación reintentada desde cero.");
                break;
            case "sim.goToShort": GoToShort(session); break;
            // Mayús+F5: solo pausa (nunca arranca); F6: pausa y un paso de la duración de Preferencias.
            case "sim.pause":
                session.Live.Pause();
                Refresh("Simulación en pausa: F5 sigue, F6 avanza un paso, Ctrl+F5 reinicia.");
                break;
            case "sim.step":
                session.Live.Pause();
                var stepped = session.Live.Advance(session.Live.Step);
                Refresh($"Un paso: {Measurement.Format(stepped.Time, "s")} simulados. F5 sigue o F6 da otro.");
                break;
            case "sim.reset": session.Live.Reset(); Refresh("Simulación reiniciada."); break;
            case "sim.speedReal": SetSimSpeed(1, "tiempo real (×1)"); break;
            case "sim.speedSlow": SetSimSpeed(0.1, "lenta (×0,1)"); break;
            case "sim.speedMax": SetSimSpeed(0, "lo más rápido"); break;
            case "sim.sound":
                _settings.Current.Sound = !_settings.Current.Sound;
                ApplyAudioSettings();
                Refresh(_settings.Current.Sound ? "Sonido: el zumbador suena por la salida de audio y el LED quemado chasquea." : "Sonido desactivado.");
                break;
            case "sim.noteMeasurement": Refresh(Bench.NoteMeasurement()); break;
            case "sim.meter": OpenInstrument("multimetro", "Multímetro: elige la función y pon las puntas (M) en un pin, un hueco o un cable."); break;
            case "sim.scope": OpenInstrument("osciloscopio", "Osciloscopio: «Sonda» en un canal y clic en el pin que quieres ver; F5 simula."); break;
            case "sim.generator": OpenInstrument("generador", "Generador: elige la fuente y su forma; los cambios entran sin reiniciar la simulación."); break;
            case "sim.loadSignal": LoadSignalFile(); break;
            case "sim.program": UiTask.Run(ChooseProgramAsync()); break;
            case "sim.compile" when Canvas.View == CanvasView.Code: UiTask.Run(Canvas.Code.CompileAsync(load: true)); break;
            case var debug when debug.StartsWith("debug.", StringComparison.Ordinal):
                EnsureMicros(session);
                if (Canvas.View != CanvasView.Code) SetView(CanvasView.Code);
                Canvas.Code.DebugAction(debug);
                break;
            case "sim.compile": UiTask.Run(CompileAndRunAsync(Bench.MicroTarget ?? "")); break;
            case "sim.serial": OpenInstrument("micro", "Micro: el programa del ESP32, «Compilar y cargar» (Ctrl+R) y su monitor serie; Intro manda lo escrito."); break;
            case "sim.flow":
                _settings.Current.AnimateFlow = !_settings.Current.AnimateFlow;
                Canvas.Assembly.ApplyAppearance();
                Hint(_settings.Current.AnimateFlow ? "Corriente animada." : "Corriente sin animar.");
                break;
            case "guide.open": UiTask.Run(OpenGuideAsync()); break;
            case "guide.next": if (session.GuideNext()) Refresh(); break;
            case "guide.previous": if (session.GuidePrevious()) Refresh(); break;
            case "guide.reset":
                if (session.Guide is null) Hint("No hay guía abierta.");
                else { session.GuideReset(); Refresh("Guía de vuelta al paso 1 (el montaje se queda)."); }
                break;
            case "guide.showWhere": ShowGuideMarkers(session); break;
            case "guide.validate": UiTask.Run(ValidateGuideAsync()); break;
            case "file.report": OpenReport(); break;
            default:
                if (id.StartsWith("help.", StringComparison.Ordinal)) ExecuteHelp(id);
                else Hint("Esta acción llega en una ronda posterior.");
                break;
        }
    }

    /// <summary>Las acciones de Ayuda, iguales con y sin montaje abierto.</summary>
    private void ExecuteHelp(string id)
    {
        switch (id)
        {
            case "help.userGuide": OpenUserGuide(); break;
            case "help.shortcuts": OpenShortcuts(); break;
            case "help.shortcutSheet": OpenShortcutSheet(); break;
            case "help.tour": StartTour(); break;
            case "help.hints":
                OnboardingGuide.ResetHints(_settings.Current);
                Notify(NotificationSeverity.Informational, "Pistas", "Las pistas vuelven a aparecer la primera vez que uses cada cosa.");
                break;
            case "help.updates": UiTask.Run(CheckForUpdatesAsync(manual: true)); break;
            case "help.reportBug": OpenCrashFolder(); break;
            case "help.about": OpenAbout(); break;
            default: Hint("Esta acción llega en una ronda posterior."); break;
        }
    }

    /// <summary>Simular › Velocidad (C3): el factor va a los ajustes y a la simulación en marcha sin rearmar ni tocar su reloj.</summary>
    private void SetSimSpeed(double speed, string name)
    {
        _settings.Current.SimulationSpeed = speed;
        if (Session is { } session)
        {
            session.Live.Speed = speed;
        }

        Refresh($"Velocidad de simulación: {name}.");
    }

    /// <summary>Capas (diseno.md §3.3): oculta o muestra en las dos vistas; se guarda en ajustes.</summary>
    private void ToggleLayer(string layer, string name)
    {
        bool visible = _settings.Current.ToggleLayer(layer);
        Refresh($"Capa de {name} {(visible ? "visible" : "oculta")}.");
    }

    /// <summary>Flechas (y Mayús+flechas a saltos): mueven la selección del esquema en rejilla; la dirección es la tecla que lanzó la acción.</summary>
    private void Nudge(int step)
    {
        const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
        (int dx, int dy) = _router.LastChord?.Key switch { Left => (-1, 0), Right => (1, 0), Up => (0, -1), Down => (0, 1), _ => (0, 0) };
        if (dx == 0 && dy == 0)
        {
            return;
        }

        if (!Canvas.ShowingSchematic)
        {
            Hint("Las flechas mueven la selección del esquema; en el montaje, arrastra la pieza a otro hueco.");
            return;
        }

        if (Session!.Schematic.Nudge(dx * step, dy * step)) Refresh(); else Hint("Selecciona símbolos para moverlos con las flechas.");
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

    /// <summary>Montaje, Esquema, Dividido o Mecánica (Ctrl+1/2/3/4, Ctrl+Tab cicla; <paramref name="sketch"/> abre el boceto en Mecánica): el lienzo cambia, el segmentado lo refleja y la pista explica la vista.</summary>
    private void SetView(CanvasView view, bool sketch = false, bool part = false, bool drawing = false)
    {
        Canvas.Show(view, sketch, part, drawing);
        AssemblyTab.IsChecked = view == CanvasView.Assembly;
        SchematicTab.IsChecked = view == CanvasView.Schematic;
        SplitTab.IsChecked = view == CanvasView.Split;
        MechanicsTab.IsChecked = view == CanvasView.Mechanics;
        CodeTab.IsChecked = view == CanvasView.Code;
        // En el boceto la barra de Montaje se va entera (diseno-cad.md §8.1) y sus teclas de una letra ceden a las del boceto.
        Toolbar.Visibility = Canvas.SketchOpen || Canvas.PartOpen ? Visibility.Collapsed : Visibility.Visible;
        UpdateRouterContext();
        FitSidePanels();
        ApplyTimeline();
        Session?.Cancel();
        Refresh(view switch
        {
            CanvasView.Schematic => "Esquema: clic en el catálogo añade, arrastra símbolos, arrastra de pin a pin para cablear, Supr borra, rueda acerca, botón central desplaza, Ctrl+Z/Y.",
            CanvasView.Split => "Dividido: montaje a la izquierda y esquema a la derecha; las teclas actúan sobre la última vista pulsada.",
            CanvasView.Mechanics when Canvas.SketchOpen => Session?.Sketch.Status ?? "Boceto: dibuje con L, R, C o A; D acota.",
            CanvasView.Mechanics when Canvas.DrawingOpen => "Planos: el plano de la pieza en primer diedro con su cajetín; clic en una cota para elegirla, arrástrela para moverla; Exportar pregunta lo que falte.",
            CanvasView.Mechanics when Canvas.PartOpen => "Pieza: S boceto, E extruir, Mayús+E cortar, F redondeo, H agujero; F4 va al primer error, Ctrl+B mueve la barra de retroceso, Esc vuelve a Mecánica.",
            CanvasView.Code => "Código: el programa de cada micro; Ctrl+R compila y carga, Verificar solo compila; los errores salen subrayados en su línea (F8 va al siguiente).",
            CanvasView.Mechanics => "Mecánica: arrastra una pieza libre para moverla con sus relaciones, o el vacío para orbitar; Mayús+arrastre elige por caja; J relación, I interferencias, Ctrl+Mayús+E explosiona.",
            _ => "3D: clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.",
        });
    }
}
