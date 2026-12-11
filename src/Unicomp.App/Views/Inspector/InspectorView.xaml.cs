// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Windows.System;

namespace Unicomp.App.Views.Inspector;

/// <summary>
/// Inspector (diseno.md §3.4). Muestra la selección de la vista activa (3D o esquema) y edita por los comandos de
/// <see cref="Unicomp.Core.Sync.CircuitViews"/>, así cada cambio es un paso de deshacer; con varias piezas, lo común y un solo paso.
/// </summary>
internal sealed partial class InspectorView : UserControl, IEditorView
{
    private const int BandCount = 5;
    private readonly Dictionary<TextBox, string> _shown = [];
    private readonly Border[] _bands = new Border[BandCount];
    private EditorServices? _services;
    private bool _schematic;
    private bool _filling;
    // Placa a la que se refieren el tipo, los rieles y los botones Mover y Quitar.
    private int _board;
    private IReadOnlyList<string> _references = [];
    private IReadOnlyList<ComponentDefinition> _models = [];
    private string? _wire;
    // El deslizador se está arrastrando: el estímulo va en caliente y el paso de deshacer llega al soltar.
    private bool _sliding;

    public InspectorView()
    {
        InitializeComponent();
        for (int i = 0; i < BandCount; i++)
        {
            _bands[i] = new Border { Width = 14, Height = 22, BorderThickness = new Thickness(1), BorderBrush = ThemeResources.Brush("StrokeBrush"), CornerRadius = (CornerRadius)Application.Current.Resources["UnicompCornerRadius"] };
            BandsPanel.Children.Add(_bands[i]);
        }

        foreach (var kind in Enum.GetValues<BreadboardKind>())
        {
            BoardBox.Items.Add("Protoboard de " + kind.ToString()["Points".Length..] + " puntos");
        }

        Bind(NameBox, text => { Views.SetName(text.Trim()); Changed("Nombre del montaje guardado."); });
        Bind(StudentBox, text => { Views.SetInfo(student: text.Trim()); Changed("Datos del montaje guardados."); });
        Bind(SubjectBox, text => { Views.SetInfo(subject: text.Trim()); Changed("Datos del montaje guardados."); });
        Bind(AssemblyNotesBox, text => { Views.SetInfo(notes: text.Trim()); Changed("Notas del montaje guardadas."); });
        Bind(ReferenceBox, Rename);
        Bind(ValueBox, ApplyValue);
        Bind(NotesBox, text =>
        {
            if (_references.Count == 1) Views.SetNotes(_references[0], text); else Views.SetNotes(_references, text);
            Changed("Notas guardadas.");
        });
    }

    private EditorSession Session => _services!.Session;

    private Unicomp.Core.Sync.CircuitViews Views => Session.Views;

    /// <summary>Hay un campo Valor a la vista: teclear un dígito con el foco en el lienzo empieza a editarlo.</summary>
    public bool CanType => ValueSection.Visibility == Visibility.Visible && ValueBox.Visibility == Visibility.Visible;

    public string ValueText => ValueBox.Text;

    public string BandNames => BandsText.Text;

    /// <summary>Separación de patas que enseña el campo (huecos); NaN si no hay campo.</summary>
    public double LegSpanValue => LegSpanPanel.Visibility == Visibility.Visible ? LegSpanBox.Value : double.NaN;

    /// <summary>Como teclear la separación en el campo (autoprueba).</summary>
    public void CommitLegSpan(int span) => LegSpanBox.Value = span;

    public void Attach(EditorServices services)
    {
        _services = services;
        foreach (var section in new[] { AssemblySection, IdentitySection, ValueSection, StimulusSection, PlacementSection, LiveSection, MediaSection, BehaviorSection, NotesSection, WireSection })
        {
            section.Remember(services.Settings.Current);
        }

        foreach (string name in WireColors.Names)
        {
            var button = new Button { Width = 26, Height = 26, Margin = new Thickness(2), Padding = new Thickness(0), Tag = name, Background = ThemeResources.Brush(ThemeResources.WireKey(name) + "Brush") };
            ToolTipService.SetToolTip(button, "Cable " + name);
            AutomationProperties.SetName(button, "Cable " + name);
            button.Click += (_, _) =>
            {
                if (_wire is { } wire && !_schematic)
                {
                    Views.SetWireColor(wire, name);
                    Changed($"Cable {wire} {name}.");
                }
            };
            WirePalette.Children.Add(button);
        }

        foreach (var slider in new[] { SensorSlider, CursorSlider })
        {
            slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _sliding = true), true);
            slider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => EndSlide()), true);
            slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndSlide()), true);
        }

        foreach (WireShape shape in new[] { WireShape.Arc, WireShape.Bridge, WireShape.Straight })
        {
            var toggle = new ToggleButton { Content = WireRoute.Display(shape), Tag = shape };
            AutomationProperties.SetName(toggle, "Forma " + WireRoute.Display(shape));
            toggle.Click += (_, _) =>
            {
                if (_wire is { } wire && !_schematic)
                {
                    Views.SetWireShape(wire, shape);
                    Changed($"Cable {wire} en {WireRoute.Display(shape)}.");
                }
            };
            WireShapes.Children.Add(toggle);
        }
    }

    /// <summary>Rehace el panel según lo seleccionado en la vista activa (<paramref name="schematic"/>: el esquema manda).</summary>
    public void Refresh(bool schematic)
    {
        if (_services is null)
        {
            return;
        }

        _schematic = schematic;
        _references = schematic ? Session.Schematic.Selection : Session.Selection;
        _wire = schematic ? Session.Schematic.SelectedWire : Session.SelectedWire;
        _filling = true;
        try
        {
            bool pieces = _references.Count > 0;
            bool wire = !pieces && _wire is not null;
            Show(AssemblySection, !pieces && !wire);
            Show(IdentitySection, pieces);
            Show(ValueSection, pieces);
            Show(StimulusSection, false);
            Show(MediaSection, false);
            Show(PlacementSection, pieces && _references.Count == 1);
            Show(LiveSection, pieces && _references.Count == 1 && (Session.Live.Running || Session.Live.Snapshot is not null));
            Show(NotesSection, pieces);
            Show(WireSection, wire);
            Show(BehaviorSection, false);
            _behaviorReference = null;
            if (pieces) FillPieces();
            else if (wire) FillWire();
            else FillAssembly();
        }
        finally
        {
            _filling = false;
        }
    }

    private void FillAssembly()
    {
        var a = Views.Assembly;
        ShowText(NameBox, Views.Circuit.Name);
        ShowText(StudentBox, a.Student ?? "");
        ShowText(SubjectBox, a.Subject ?? "");
        ShowText(AssemblyNotesBox, a.Notes ?? "");
        var boards = Views.Layout.Boards;
        _board = Math.Clamp(_board, 0, Math.Max(0, boards.Count - 1));
        if (BoardIndexBox.Items.Count != boards.Count)
        {
            BoardIndexBox.Items.Clear();
            for (int i = 0; i < boards.Count; i++)
            {
                BoardIndexBox.Items.Add("Placa " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        BoardIndexBox.SelectedIndex = boards.Count > 0 ? _board : -1;
        Show(BoardIndexBox, boards.Count > 1);
        Show(RemoveBoardButton, boards.Count > 1);
        Show(MoveBoardButton, boards.Count > 0 && !_schematic);
        BoardBox.SelectedIndex = boards.Count > 0 ? (int)boards[_board].Kind : -1;
        SplitRailsBox.IsChecked = boards.Count > 0 && boards[_board].SplitRails;
        SummaryText.Text = Session.Status;
        // Sin sitio tras esquema → montaje (B10): un botón por pieza, como el del InfoBar; en el esquema no hay fantasma que llevar.
        IReadOnlyList<string> unplaced = _schematic ? [] : Session.Unplaced;
        Show(UnplacedLabel, unplaced.Count > 0);
        Show(UnplacedPanel, unplaced.Count > 0);
        UnplacedPanel.Children.Clear();
        foreach (string reference in unplaced)
        {
            var button = new Button { Content = $"Colocar {reference}", HorizontalAlignment = HorizontalAlignment.Left };
            button.Click += (_, _) => Place(reference);
            UnplacedPanel.Children.Add(button);
        }
    }

    /// <summary>«Colocar R7» de la lista de piezas sin sitio: la lleva como fantasma hasta el clic que la clava (B10).</summary>
    private void Place(string reference)
    {
        if (_services is not null && Session.BeginMove(reference))
        {
            _services.Shell.Refresh(InspectorFields.PlacingHint(reference));
        }
    }

    private void FillPieces()
    {
        var circuit = Views.Circuit;
        var catalog = Views.Catalog;
        var pieces = _references.Select(r => (Instance: circuit.Component(r), Definition: catalog.Get(circuit.Component(r).DefinitionId))).ToList();
        bool single = pieces.Count == 1;
        SelectionText.Text = InspectorFields.Describe(_references);
        ReferenceBox.IsEnabled = single;
        ShowText(ReferenceBox, single ? _references[0] : "");
        TypeText.Text = string.Join(" · ", pieces.Select(p => p.Definition.Name).Distinct());

        string value = InspectorFields.Common(pieces.Select(p => SymbolShapes.ValueText(p.Definition, p.Instance.Value)));
        ShowText(ValueBox, value);
        ValueBox.Visibility = InspectorFields.ShareMagnitude(pieces.Select(p => p.Definition)) ? Visibility.Visible : Visibility.Collapsed;
        var bands = single ? ResistorBands.Of(pieces[0].Definition, pieces[0].Instance.Value, Canvas.Assembly3DView.BandCountOf(pieces[0].Definition) == 5) : null;
        BandsPanel.Visibility = BandsText.Visibility = bands is null ? Visibility.Collapsed : Visibility.Visible;
        if (bands is not null)
        {
            for (int i = 0; i < BandCount; i++)
            {
                _bands[i].Visibility = i < bands.Count ? Visibility.Visible : Visibility.Collapsed;
                if (i < bands.Count)
                {
                    _bands[i].Background = ThemeResources.Brush(ThemeResources.BandKey(bands[i]) + "Brush");
                }
            }

            BandsText.Text = string.Join(" · ", bands.Select(ResistorBands.Name));
        }

        _models = single ? InspectorFields.Models(catalog, pieces[0].Definition) : [];
        ModelBox.Items.Clear();
        foreach (var model in _models)
        {
            ModelBox.Items.Add(model.Name);
        }

        ModelBox.SelectedIndex = single ? _models.ToList().FindIndex(m => m.Id == pieces[0].Definition.Id) : -1;
        ModelLabel.Visibility = ModelBox.Visibility = _models.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ValueSection.Visibility = ValueBox.Visibility == Visibility.Visible || _models.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ShowText(NotesBox, InspectorFields.Common(pieces.Select(p => p.Instance.Notes)));
        Show(FineRotateButton, false);
        var card = single ? pieces[0].Definition.Electrical.Mcu : null;
        Show(CardSection, card is not null);
        Show(McuSection, card is not null);
        if (card is not null) RefreshMcu(_references[0]);
        if (card is not null)
        {
            CardText.Text = Logic.BoardCardText.Describe(card);
            CardMissingText.Text = Logic.BoardCardText.NotEmulated(card);
        }

        if (!single)
        {
            return;
        }

        string reference = _references[0];
        FillStimulus(reference, pieces[0].Definition);
        FillMedia(reference, pieces[0].Definition);
        FillBehavior(reference, pieces[0].Definition.Id);
        var placement = Views.Layout.PlacementOf(reference);
        var symbol = Views.Assembly.Schematic.SymbolOf(reference);
        int? legSpan = Session.LegSpanOf(reference);
        Show(LegSpanPanel, legSpan is not null);
        LegSpanBox.Value = legSpan ?? double.NaN;
        Show(FineRotateButton, !_schematic && placement is { Anchor: null });
        PlacementText.Text = (placement is { Anchor: { } hole } p ? $"Montaje: {hole.Describe()}, {p.RotationDegrees:0}°" : placement is { } loose ? $"Montaje: suelta en la mesa, {loose.RotationDegrees:0}°" : "Montaje: sin colocar")
            + Environment.NewLine + (symbol is { } s ? $"Esquema: ({s.Position.X:0}, {s.Position.Y:0}), {s.Rotation * 90}°{(s.Mirrored ? ", volteado" : "")}" : "Esquema: sin símbolo");
        FlipButton.IsEnabled = _schematic && symbol is not null;
        ViewInSchematicButton.Visibility = _schematic ? Visibility.Collapsed : Visibility.Visible;
        ViewInAssemblyButton.Visibility = _schematic ? Visibility.Visible : Visibility.Collapsed;
        RefreshLive();
    }

    /// <summary>«Cerrarlo» del micro emulado: la ventana mata su proceso (true si lo había).</summary>
    public Func<string, bool>? KillMicro { get; set; }

    private void OnMcuKillClick(object sender, RoutedEventArgs e)
    {
        if (_references.Count == 1 && KillMicro?.Invoke(_references[0]) == true) McuText.Text = $"{_references[0]}: cerrado; el circuito sigue con sus pines al aire.";
    }

    /// <summary>La tarjeta del micro emulado (§2.4.5): en marcha, parado por el depurador, caído o sin emular (en gris).</summary>
    private void RefreshMcu(string reference)
    {
        var status = Session.Live.McuStatus.FirstOrDefault(s => s.Reference == reference);
        McuText.Text = Logic.McuCardText.Describe(reference, status, Session.Live.Halt);
        McuText.Foreground = ThemeResources.Brush(status is { Live: true } ? "TextBrush" : "TextMutedBrush");
        McuKillButton.Visibility = status is { Live: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Lectura en vivo de la pieza seleccionada: V por pin, I, P y el LED, con la barra frente a <c>ElectricalSpec.MaxCurrent</c>; la ventana la llama en cada cuadro simulado.</summary>
    public void RefreshLive()
    {
        RefreshBehavior();
        if (_services is null || LiveSection.Visibility != Visibility.Visible || _references.Count != 1 || Session.Live.Snapshot is not { } snapshot)
        {
            return;
        }

        string reference = _references[0];
        if (Views.Circuit.Components.All(c => c.Reference != reference))
        {
            return;
        }

        if (McuSection.Visibility == Visibility.Visible) RefreshMcu(reference);

        var def = Views.Catalog.Get(Views.Circuit.Component(reference).DefinitionId);
        var volts = def.Pins.Select(p => (p.Name, Volts: snapshot.Voltage(new PinRef(reference, p.Name)))).ToList();
        double amps = snapshot.Current(reference);
        var lines = volts.Select(v => $"{v.Name}: {(v.Volts is { } x ? Measurement.Format(x, "V") : "sin red")}").ToList();
        if (def.Electrical.Model == ElectricalModel.Microcontroller)
        {
            // Un micro tiene decenas de pines: solo los cableados, y los analógicos con lo que leería su ADC.
            var wired = Views.Circuit.Wires.SelectMany(w => new[] { w.A, w.B }).Where(p => p.Component == reference)
                .Select(p => def.Pins.FirstOrDefault(d => d.Matches(p.Pin))).OfType<PinDefinition>().Distinct().ToList();
            lines = [.. wired.Select(p => p.Adc && Session.Live.Adc(new PinRef(reference, p.Name)) is { } adc
                ? AdcText.Line(def, p, adc)
                : $"{p.Name}: {(snapshot.Voltage(new PinRef(reference, p.Name)) is { } x ? Measurement.Format(x, "V") : "sin red")}")];
        }
        lines.Add("I: " + Measurement.Format(amps, "A"));
        if (volts.Count == 2 && volts[0].Volts is { } a && volts[1].Volts is { } b)
        {
            lines.Add("P: " + Measurement.Format(Math.Abs((a - b) * amps), "W"));
        }

        if (snapshot.Leds.TryGetValue(reference, out var led))
        {
            lines.Add(led.State switch { LedState.On => "LED encendido", LedState.Overload => "LED en sobrecorriente", _ => "LED apagado" });
        }

        LiveText.Text = string.Join(Environment.NewLine, lines);
        bool limited = def.Electrical.MaxCurrent > 0;
        CurrentBar.Visibility = CurrentBarText.Visibility = limited ? Visibility.Visible : Visibility.Collapsed;
        if (limited)
        {
            CurrentBar.Value = Math.Clamp(Math.Abs(amps) / def.Electrical.MaxCurrent, 0, 1);
            CurrentBarText.Text = $"{Measurement.Format(Math.Abs(amps), "A")} de {Measurement.Format(def.Electrical.MaxCurrent, "A")} máximos";
        }
    }

    /// <summary>La sección Cámara y audio (F6): la dirección MJPEG de una webcam y la fuente de audio de un micrófono.</summary>
    private void FillMedia(string reference, ComponentDefinition def)
    {
        var card = def.Electrical.Camera;
        bool microphone = def.Electrical.Behavior == "microphone";
        Show(MediaSection, card is not null || microphone);
        Show(CameraPanel, card is not null);
        Show(AudioPanel, microphone);
        if (card is not null)
        {
            var spec = card.ToSpec();
            CameraInfoText.Text = $"{spec.Width}×{spec.Height} a {spec.Fps:0} fps · focal {spec.FocalMm:0.##} mm · campo {spec.HorizontalFovDegrees:0.#}° · JPEG {spec.JpegQuality}";
            string? url = _services!.Shell.CameraUrl(reference);
            CameraUrlBox.Text = url ?? "";
            CameraHintText.Text = url is null
                ? "El servidor de cámaras está apagado (Preferencias) o esta pieza aún no está colocada."
                : $"cv2.VideoCapture(\"{url}\") la abre sin instalar nada; {url[..^5]}.json da su matriz de cámara. Solo escucha en 127.0.0.1 y solo pinta si alguien mira.";
            CameraCopyButton.IsEnabled = CameraLookButton.IsEnabled = url is not null;
        }

        if (microphone)
        {
            if (AudioSourceBox.Items.Count == 0)
                foreach (var (_, label) in MainWindow.AudioSources) AudioSourceBox.Items.Add(label);
            AudioSourceBox.SelectedIndex = Array.FindIndex(MainWindow.AudioSources, a => a.Id == _services!.Shell.AudioSourceOf(reference));
            AudioHintText.Text = "Sin fuente, oye un tono de 1 kHz con el nivel del Estímulo. Sale como tensión sobre VCC/2 (6,3 mV/Pa por la ganancia de 25).";
        }
    }

    private void OnCameraCopyClick(object sender, RoutedEventArgs e)
    {
        if (CameraUrlBox.Text.Length == 0) return;
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(CameraUrlBox.Text);
        Shell.SystemAccess.SetClipboard(data);
        _services?.Shell.Hint("Dirección de la cámara copiada.");
    }

    private void OnCameraLookClick(object sender, RoutedEventArgs e) => _services?.Shell.Invoke("view.lookThrough");

    private void OnAudioSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _services is null || _references.Count != 1 || AudioSourceBox.SelectedIndex < 0) return;
        string id = MainWindow.AudioSources[AudioSourceBox.SelectedIndex].Id;
        if (id != _services.Shell.AudioSourceOf(_references[0])) _services.Shell.SetAudioSource(_references[0], id);
    }

    /// <summary>La sección Estímulo de una pieza: la magnitud del sensor con su deslizador (logarítmico para la luz) y el cursor si lo tiene.</summary>
    private void FillStimulus(string reference, ComponentDefinition def)
    {
        var sensor = def.Electrical.Sensor;
        Show(StimulusSection, sensor is not null || def.HasCursor);
        Show(SensorPanel, sensor is not null);
        Show(CursorPanel, def.HasCursor);
        if (sensor is { Quantity: var q } && Session.StimulusOf(reference) is { } value)
        {
            SensorText.Text = q.Label(value);
            SensorSlider.Value = SensorDial.ToDial(q, value) * 1000;
            SensorBox.Minimum = q.Min;
            SensorBox.Maximum = q.Max;
            SensorBox.Value = value;
            SensorRangeText.Text = $"De {q.Label(q.Min)[(q.Name.Length + 1)..]} a {q.Label(q.Max)[(q.Name.Length + 1)..]}{(SensorDial.IsLogarithmic(q) ? " · escala logarítmica" : "")}";
        }

        double position = Session.PositionOf(reference);
        CursorText.Text = CursorLabel(position);
        CursorSlider.Value = position * 1000;
        StimulusHint.Text = sensor is not null && def.HasCursor
            ? "En el montaje, la rueda sobre la pieza cambia el estímulo y Mayús+rueda gira el trimmer; nada de esto reinicia la simulación."
            : "En el montaje, la rueda sobre la pieza hace lo mismo; nada de esto reinicia la simulación.";
    }

    private static string CursorLabel(double position) => $"Cursor al {(position * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',')} %";

    private string? SingleReference => _references.Count == 1 ? _references[0] : null;

    private void OnSensorSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_filling || _services is null || SingleReference is not { } reference || Views.Catalog.Get(Views.Circuit.Component(reference).DefinitionId).Electrical.Sensor is not { Quantity: var q }) return;
        SetStimulus(reference, q, SensorDial.FromDial(q, e.NewValue / 1000));
    }

    private void OnSensorBoxChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_filling || _services is null || double.IsNaN(e.NewValue) || SingleReference is not { } reference || Views.Catalog.Get(Views.Circuit.Component(reference).DefinitionId).Electrical.Sensor is not { Quantity: var q }) return;
        _sliding = false;
        SetStimulus(reference, q, e.NewValue);
    }

    /// <summary>Arrastrando, solo en caliente y con el rótulo al día; con teclado o con el número, también el paso de deshacer.</summary>
    private void SetStimulus(string reference, SensorQuantity q, double value)
    {
        Session.SetStimulus(reference, value, commit: !_sliding);
        string label = q.Label(Session.StimulusOf(reference) ?? value);
        SensorText.Text = label;
        if (_sliding) _services!.Shell.Hint($"{reference}: {label}");
        else _services!.Shell.Refresh($"{reference}: {label}.");
    }

    private void OnCursorSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_filling || _services is null || SingleReference is not { } reference) return;
        Session.TurnTo(reference, e.NewValue / 1000, commit: !_sliding);
        CursorText.Text = CursorLabel(Session.PositionOf(reference));
        if (_sliding) _services.Shell.Hint($"{reference}: {CursorText.Text}");
        else _services.Shell.Refresh($"{reference}: {CursorText.Text}.");
    }

    private void EndSlide()
    {
        if (!_sliding) return;
        _sliding = false;
        bool committed = Session.CommitStimulus() | Session.CommitTurn();
        if (committed) _services?.Shell.Refresh(Session.Views.History.UndoLabel is { } label ? $"Hecho: {label}." : null);
    }

    private void FillWire()
    {
        string id = _wire!;
        bool physical = !_schematic;
        WireColorLabel.Visibility = WirePalette.Visibility = WireShapeLabel.Visibility = WireShapes.Visibility = physical ? Visibility.Visible : Visibility.Collapsed;
        if (!physical)
        {
            var w = Views.Circuit.Wires.FirstOrDefault(x => x.Id == id);
            WireText.Text = w is null ? $"Cable {id}" : $"Cable {id}: {w.A} — {w.B}";
            WireNetText.Text = "";
            return;
        }

        var wire = Views.Layout.Wires.FirstOrDefault(x => x.Id == id);
        if (wire is null)
        {
            WireText.Text = $"Cable {id}";
            return;
        }

        string color = wire.Color ?? WireColors.Default;
        var route = AutoPlace3D.Route(wire, Views.Circuit, Views.Layout, Views.Catalog);
        WireText.Text = $"Cable {id}: {wire.A} → {wire.B}" + (route is null ? "" : $" · {InspectorFields.Length(route.Length)}");
        foreach (var button in WirePalette.Children.OfType<Button>())
        {
            button.BorderThickness = new Thickness((string)button.Tag == color ? 2 : 0);
            button.BorderBrush = ThemeResources.Brush("SelectionBrush");
        }

        foreach (var toggle in WireShapes.Children.OfType<ToggleButton>())
        {
            toggle.IsChecked = (WireShape)toggle.Tag == wire.Shape;
        }

        var pins = AutoPlace3D.Nets(Views.Circuit, Views.Layout, Views.Catalog).PinsOf(wire.A).Select(p => p.ToString()).ToList();
        WireNetText.Text = pins.Count == 0 ? "No une ningún pin." : "Une: " + string.Join(", ", pins);
    }

    /// <summary>Edición directa (diseno.md §3.4): el campo Valor arranca con el dígito tecleado y recibe el foco; Intro aplica, Esc cancela.</summary>
    public void BeginTyping(char digit)
    {
        ValueBox.Text = digit.ToString();
        ValueBox.Focus(FocusState.Keyboard);
        ValueBox.Select(ValueBox.Text.Length, 0);
    }

    /// <summary>Editar › Cambiar valor…: el foco al campo Valor con el texto seleccionado.</summary>
    public void FocusValue()
    {
        if (!CanType)
        {
            _services?.Shell.Hint("Selecciona una pieza con valor para cambiarlo.");
            return;
        }

        ValueBox.Focus(FocusState.Keyboard);
        ValueBox.SelectAll();
    }

    /// <summary>Esc en un cuadro del inspector: deja el texto como estaba. Devuelve si había una edición a medias (la ventana devuelve el foco al lienzo).</summary>
    public bool CancelEditing()
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not TextBox box || !_shown.TryGetValue(box, out string? shown))
        {
            return false;
        }

        box.Text = shown;
        return true;
    }

    /// <summary>Como teclear el texto en Valor y pulsar Intro (autoprueba).</summary>
    public void CommitValue(string text)
    {
        ValueBox.Text = text;
        Commit(ValueBox, ApplyValue);
    }

    private void ApplyValue(string text)
    {
        if (_references.Count == 0)
        {
            return;
        }

        if (SymbolShapes.ParseValue(text) is not { } value)
        {
            _services!.Shell.Hint($"«{text}» no es un valor; se deja el de antes.");
            Refresh(_schematic);
            return;
        }

        string? before = _references.Count == 1 ? Views.Circuit.Component(_references[0]).DefinitionId : null;
        bool applied = _references.Count == 1 ? Views.SetValue(_references[0], value) : Views.SetValue(_references, value);
        if (!applied)
        {
            Changed(Views.Notice!);
            Refresh(_schematic);
            return;
        }
        var def = Views.Catalog.Get(Views.Circuit.Component(_references[0]).DefinitionId);
        string shown = SymbolShapes.ValueText(def, Views.Circuit.Component(_references[0]).Value);
        Changed(Views.Notice ?? (_references.Count == 1
            ? $"{_references[0]} = {shown}{(def.Id == before ? "" : $" (ahora {def.Name})")}."
            : $"{_references.Count} piezas a {shown}."));
    }

    private void Rename(string text)
    {
        if (_references.Count != 1)
        {
            return;
        }

        string reference = _references[0];
        if (!Views.SetReference(reference, text))
        {
            _services!.Shell.Hint(string.IsNullOrWhiteSpace(text) ? "La referencia no puede quedar vacía." : $"Ya hay una pieza llamada «{text.Trim()}».");
            ShowText(ReferenceBox, reference);
            return;
        }

        // La selección va por referencia: tras renombrar hay que volver a elegir la pieza con su nombre nuevo.
        string renamed = text.Trim();
        Session.ViewsChanged();
        Session.SelectReference(renamed);
        Session.Schematic.SelectReference(renamed);
        _services!.Shell.Refresh($"{reference} ahora se llama {renamed}.");
    }

    private void Changed(string hint)
    {
        Session.ViewsChanged();
        _services!.Shell.Refresh(hint);
    }

    private void OnModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _references.Count != 1 || ModelBox.SelectedIndex < 0 || ModelBox.SelectedIndex >= _models.Count)
        {
            return;
        }

        var model = _models[ModelBox.SelectedIndex];
        string reference = _references[0];
        if (model.Id == Views.Circuit.Component(reference).DefinitionId)
        {
            return;
        }

        try
        {
            if (!Views.ReplaceDefinition(reference, model.Id))
            {
                Changed(Views.Notice!);
                Refresh(_schematic);
                return;
            }
        }
        catch (ArgumentException ex)
        {
            _services!.Shell.Hint(ex.Message);
            Refresh(_schematic);
            return;
        }

        Changed(Views.Notice ?? $"{reference} ahora es {model.Name}.");
    }

    /// <summary>Separación de patas (B9): un paso de deshacer si cabe; si no, la barra dice por qué y el campo vuelve a lo que había.</summary>
    private void OnLegSpanChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_filling || _services is null || _references.Count != 1 || double.IsNaN(e.NewValue))
        {
            return;
        }

        string reference = _references[0];
        int span = (int)Math.Round(e.NewValue);
        if (span == Session.LegSpanOf(reference))
        {
            return;
        }

        if (!Session.SetLegSpan(reference, span))
        {
            _services.Shell.Hint(Session.Notice ?? $"{reference} no admite separación de patas.");
            Refresh(_schematic);
            return;
        }

        Changed($"{reference}: patas a {span} huecos.");
    }

    private void OnBoardChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || BoardBox.SelectedIndex < 0 || _services is null)
        {
            return;
        }

        ApplyBoard();
    }

    /// <summary>Giro fino de una pieza suelta en la mesa (las clavadas solo giran cuartos de vuelta).</summary>
    private void OnFineRotateClick(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        Session.Rotate(15);
        _services.Shell.Refresh(Session.Notice ?? "Girada 15°.");
    }

    private void OnBoardIndexChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || BoardIndexBox.SelectedIndex < 0 || _services is null)
        {
            return;
        }

        _board = BoardIndexBox.SelectedIndex;
        _services.Shell.Refresh($"Placa {_board + 1}: sus huecos se escriben «{new Hole("j", 30, _board)}».");
    }

    /// <summary>Otra protoboard del tipo elegido, pegada a la última (un paso de deshacer).</summary>
    private void OnAddBoardClick(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        _board = Session.AddBoard(Enum.GetValues<BreadboardKind>()[Math.Max(0, BoardBox.SelectedIndex)]);
        _services.Shell.Refresh($"Protoboard {_board + 1} añadida: sus huecos se escriben «{new Hole("j", 30, _board)}». «Mover» la lleva a otro sitio.");
    }

    private void OnMoveBoardClick(object sender, RoutedEventArgs e)
    {
        if (_services is not null && Session.BeginMoveBoard(_board))
        {
            _services.Shell.Refresh($"Lleva la protoboard {_board + 1} con el ratón y haz clic para soltarla: R la gira y cerca de otra se pega. Esc cancela.");
        }
    }

    private void OnRemoveBoardClick(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        int index = _board;
        _services.Shell.Refresh(Session.RemoveBoard(index) ? $"Protoboard {index + 1} quitada." : Session.Notice ?? "No se pudo quitar la protoboard.");
    }

    private void OnSplitRailsClick(object sender, RoutedEventArgs e)
    {
        if (!_filling && _services is not null)
        {
            ApplyBoard();
        }
    }

    /// <summary>Tipo de protoboard y rieles partidos (D-005): un paso de deshacer; lo que quede fuera avisa.</summary>
    private void ApplyBoard()
    {
        var kind = Enum.GetValues<BreadboardKind>()[Math.Max(0, BoardBox.SelectedIndex)];
        bool split = SplitRailsBox.IsChecked == true;
        var boards = Views.Layout.Boards;
        if (_board < boards.Count && kind == boards[_board].Kind && split == boards[_board].SplitRails)
        {
            return;
        }

        Changed(Views.SetBoard(kind, split, _board) ? split ? "Rieles partidos por la mitad: cada riel son dos redes." : "Rieles enteros." : Views.Notice!);
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            _services?.Shell.Invoke(id);
        }
    }

    // Cada cuadro de texto: Intro aplica (salvo los de varias líneas, que aplican al perder el foco); el texto mostrado se recuerda para que Esc lo devuelva y para no aplicar lo que no cambió.
    private void Bind(TextBox box, Action<string> apply)
    {
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && !box.AcceptsReturn)
            {
                Commit(box, apply);
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => Commit(box, apply);
    }

    private void Commit(TextBox box, Action<string> apply)
    {
        if (_services is null || !_shown.TryGetValue(box, out string? shown) || shown == box.Text)
        {
            return;
        }

        _shown[box] = box.Text;
        apply(box.Text);
    }

    private void ShowText(TextBox box, string text)
    {
        (text, bool editable) = box == AssemblyNotesBox || box == NotesBox ? InspectorFields.NotesForBox(text) : (text, true);
        _shown[box] = text;
        box.IsReadOnly = !editable;
        // Ponerlo de nuevo igual vuelve a maquetarlo entero, en cada Refresh.
        if (box.Text != text) box.Text = text;
    }

    private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
}
