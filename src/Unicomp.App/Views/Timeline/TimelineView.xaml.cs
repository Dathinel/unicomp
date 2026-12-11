// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.Core.Timing;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Timeline.Logic;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;

namespace Unicomp.App.Views.Timeline;

/// <summary>
/// El panel de animación (ronda A1): cabecera con la barra de tiempo, regla con marcadores y la Hoja de claves o las Curvas. Todo lo que
/// hace son llamadas a <see cref="AnimationSession"/> (Core); aquí solo se dibuja y se traduce el ratón. Las teclas llegan por los
/// atajos <c>anim.*</c> con el contexto <c>anim</c> cuando uno de sus lienzos tiene el foco.
/// </summary>
internal sealed partial class TimelineView : UserControl, IEditorView
{
    /// <summary>Las acciones de animación con comentarios abiertos y cuántos (§8.2), o null.</summary>
    public Func<IReadOnlyDictionary<string, int>>? CommentPins { get; set; }

    /// <summary>Chinchetas de comentarios pintadas en las filas en el último repintado (la autoprueba lo mira).</summary>
    public int CommentBadges { get; private set; }

    private const double RowHeight = 22;
    private const double RulerHeight = 28;
    private const double KeyRadius = 5;
    private const double HitRadius = 8;

    private static readonly (string Label, Rational Rate)[] Rates =
    [
        ("24", Rational.Fps24), ("23,976", Rational.Ntsc24), ("25", Rational.Fps25), ("29,97", Rational.Ntsc30),
        ("30", Rational.Fps30), ("50", Rational.Fps50), ("59,94", Rational.Ntsc60), ("60", Rational.Fps60),
    ];

    private readonly TimeAxis _axis = new();
    private readonly ValueAxis _values = new();
    private EditorServices? _services;
    private DispatcherQueueTimer? _timer;
    private bool _updating;
    private bool _fitted;
    private bool _valuesFitted;
    private (int Version, int Selection, bool Curves, double Width, double Height, double Start, double Zoom, double Min, double Max, int Hidden, long? Marker)? _drawn;

    public TimelineView()
    {
        InitializeComponent();
        foreach (var (label, rate) in Rates) RateBox.Items.Add(new ComboBoxItem { Content = label, Tag = rate });
        // Los eventos se enganchan aquí y no en el XAML: durante InitializeComponent saltarían antes de que exista lo que tocan.
        WireKeyboard();
        RateBox.SelectionChanged += OnRateChanged;
        DurationBox.ValueChanged += OnDurationChanged;
        foreach (var surface in new[] { Ruler, KeyCanvas, CurveCanvas })
        {
            surface.SizeChanged += (_, e) =>
            {
                surface.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
                Redraw(force: true);
            };
        }
    }

    private AnimationSession? Anim => _services?.Session.Animation;

    /// <summary>Pinta de nuevo el lienzo 3D (al recorrer el tiempo no hace falta repintar nada más); lo pone la ventana.</summary>
    public Action? Repaint { get; set; }

    /// <summary>Corre tras cada tic del panel (unas 30 veces por segundo con el panel abierto): la ventana pinta ahí la toma del cabezal (A2).</summary>
    public Action? Ticked { get; set; }

    /// <summary>Se está grabando una toma: el botón «● Grabar toma» se queda pulsado y en rojo.</summary>
    public bool Recording { get; set; }

    /// <summary>Encuadra el eje del tiempo en todo el rango (tras generar una animación más larga que la vista).</summary>
    public void FitAll()
    {
        _fitted = false;
        Tick(force: true);
    }

    /// <summary>La hoja de claves o Curvas, la que se ve.</summary>
    public bool ShowingCurves => Anim?.ShowCurves == true;

    public void Attach(EditorServices services)
    {
        _services = services;
        _timer?.Stop();
        _timer = Shell.UiTimers.Create(DispatcherQueue);
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.IsRepeating = true;
        _timer.Tick += Shell.UiTimers.Guarded(() => Tick());
    }

    /// <summary>Abre o cierra el panel: la escena enseña la pose animada mientras está abierto.</summary>
    public void SetOpen(bool open)
    {
        if (Anim is not { } anim) return;
        Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        anim.Open = open;
        if (open)
        {
            _timer?.Start();
            Tick(force: true);
        }
        else
        {
            _timer?.Stop();
            if (anim.Transport.Playing) anim.TogglePlay(Stopwatch.GetTimestamp());
            anim.AutoKey = false;
        }
    }

    // --- Refresco ---

    /// <summary>Un tic del temporizador: el cabezal, el texto y los botones siguen al estado; los lienzos se rehacen solo si algo cambió.</summary>
    public void Tick(bool force = false)
    {
        if (Anim is not { } anim || !anim.Open) return;
        _updating = true;
        try
        {
            var t = anim.Transport;
            long shown = anim.EvaluatedTicks;
            TimeText.Text = $"Cuadro {new Time(shown).ToFrames(t.Rate)} · {(shown / (double)Time.TicksPerSecond).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')} s";
            PlayButton.Content = ThemeResources.Icon(t.Playing ? "PauseIcon" : "PlayIcon");
            LoopButton.IsChecked = t.Loop;
            TrailsButton.IsChecked = anim.ShowTrails;
            AutoKeyButton.IsChecked = anim.AutoKey;
            if (anim.AutoKey) AutoKeyButton.Foreground = ThemeResources.Brush("WarningErrorBrush"); else AutoKeyButton.ClearValue(ForegroundProperty);
            LookThroughButton.IsChecked = anim.LookThrough;
            RecordButton.IsChecked = Recording;
            if (Recording) RecordButton.Foreground = ThemeResources.Brush("WarningErrorBrush"); else RecordButton.ClearValue(ForegroundProperty);
            if (RateBox.SelectedItem is not ComboBoxItem { Tag: Rational current } || !current.Equals(t.Rate))
                RateBox.SelectedIndex = Array.FindIndex(Rates, r => r.Rate.Equals(t.Rate));
            double seconds = (t.Range.End - t.Range.Start) / (double)Time.TicksPerSecond;
            if ((double.IsNaN(DurationBox.Value) || Math.Abs(DurationBox.Value - seconds) > 1e-6) && DurationBox.FocusState == FocusState.Unfocused) DurationBox.Value = Math.Round(seconds, 3);
            StatusText.Text = anim.Notice ?? t.Report ?? (anim.Selection.Count > 0 ? $"{anim.Selection.Count} {(anim.Selection.Count == 1 ? "clave elegida" : "claves elegidas")}" : anim.CameraAtCursor is { } cam ? $"Cámara: {cam.Name}" : "");
        }
        finally
        {
            _updating = false;
        }

        if (!_fitted && KeyCanvas.ActualWidth > 0 && anim.Model is not null) FitTime();
        Redraw(force);
        UpdatePlayhead();
        Ticked?.Invoke();
    }

    private void FitTime()
    {
        if (Anim is not { } anim) return;
        double width = (ShowingCurves ? CurveCanvas : KeyCanvas).ActualWidth;
        if (width <= 0) return;
        _axis.Fit(anim.Transport.Range.Start, anim.Transport.Range.End, width);
        _fitted = true;
    }

    // --- Cabecera ---

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _services?.Shell.Invoke(id);
    }

    private void OnViewTabChecked(object sender, RoutedEventArgs e)
    {
        if (_updating || Anim is not { } anim || sender is not FrameworkElement { Tag: string tag }) return;
        anim.ShowCurves = tag == "curves";
        ApplyViewMode();
    }

    private void ApplyViewMode()
    {
        bool curves = ShowingCurves;
        RowsScroll.Visibility = curves ? Visibility.Collapsed : Visibility.Visible;
        CurveBody.Visibility = curves ? Visibility.Visible : Visibility.Collapsed;
        RowsTitle.Text = curves ? "Canales (clic: ver u ocultar)" : "Objetos y canales";
        (curves ? CurvesTab : DopeTab).IsChecked = true;
        _valuesFitted = false;
        Redraw(force: true);
    }

    private void OnRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Anim is not { } anim || RateBox.SelectedItem is not ComboBoxItem { Tag: Rational rate } || anim.Transport.Rate.Equals(rate)) return;
        anim.SetFrameRate(rate);
        Changed();
    }

    private void OnDurationChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_updating || Anim is not { } anim || double.IsNaN(args.NewValue)) return;
        anim.SetDuration(args.NewValue);
        _fitted = false;
        Changed();
    }

    private void OnInterpolationClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) SetInterpolation(tag);
    }

    private void OnHandleTypeClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) SetHandleType(tag);
    }

    private void OnExtrapolationClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || Anim is not { } anim) return;
        anim.SetExtrapolationOfSelection(tag switch { "Linear" => Extrapolation.Linear, "Cycle" => Extrapolation.Cycle, _ => Extrapolation.Constant });
        Changed();
    }

    private void SetInterpolation(string name)
    {
        KeyInterpolation? interp = name switch
        {
            "Constant" => KeyInterpolation.Constant,
            "Linear" => KeyInterpolation.Linear,
            "Bezier" => KeyInterpolation.Bezier,
            "EaseIn" => KeyInterpolation.EaseIn,
            "EaseOut" => KeyInterpolation.EaseOut,
            "EaseInOut" => KeyInterpolation.EaseInOut,
            "Bounce" => KeyInterpolation.Bounce,
            "Elastic" => KeyInterpolation.Elastic,
            _ => null,
        };
        if (interp is { } value && Anim is { } anim)
        {
            anim.SetInterpolation(value);
            Changed();
        }
    }

    private void SetHandleType(string name)
    {
        HandleType? type = name switch
        {
            "AutoClamped" => HandleType.AutoClamped,
            "Auto" => HandleType.Auto,
            "Vector" => HandleType.Vector,
            "Aligned" => HandleType.Aligned,
            "Free" => HandleType.Free,
            _ => null,
        };
        if (type is { } value && Anim is { } anim)
        {
            anim.SetHandleType(value);
            Changed();
        }
    }

    /// <summary>La lista de cámaras se arma al abrir el menú: añadir desde la vista, ligar al marcador, cada cámara (la elegida va marcada) y quitar.</summary>
    private void OnCamerasOpening(object? sender, object e)
    {
        if (Anim is not { } anim) return;
        CamerasMenu.Items.Clear();
        CamerasMenu.Items.Add(MenuItem("Añadir una cámara desde la vista", "anim.addCamera"));
        CamerasMenu.Items.Add(MenuItem("Ligar la cámara elegida al marcador del cuadro (Ctrl+B)", "anim.bindCamera"));
        var model = anim.Model;
        if (model is not null && model.Cameras.Count > 0)
        {
            CamerasMenu.Items.Add(new MenuFlyoutSeparator());
            for (int i = 0; i < model.Cameras.Count; i++)
            {
                var camera = model.Cameras[i];
                var item = new ToggleMenuFlyoutItem { Text = camera.Name, IsChecked = camera.Id == anim.ActiveCameraId };
                string id = camera.Id;
                item.Click += (_, _) =>
                {
                    anim.ActiveCameraId = anim.ActiveCameraId == id ? null : id;
                    Tick(force: true);
                };
                CamerasMenu.Items.Add(item);
            }

            if (anim.ActiveCameraId is { } chosen)
            {
                CamerasMenu.Items.Add(new MenuFlyoutSeparator());
                var remove = new MenuFlyoutItem { Text = "Quitar la cámara elegida" };
                remove.Click += (_, _) =>
                {
                    anim.RemoveCamera(chosen);
                    Changed();
                };
                CamerasMenu.Items.Add(remove);
            }
        }
    }

    private MenuFlyoutItem MenuItem(string text, string id)
    {
        var item = new MenuFlyoutItem { Text = text, Tag = id };
        item.Click += OnActionClick;
        return item;
    }

    // --- Acciones (las llama la ventana con los ids anim.*) ---

    /// <summary>Ejecuta una acción de animación; devuelve si la reconoce.</summary>
    public bool Execute(string id)
    {
        if (Anim is not { } anim) return false;
        var t = anim.Transport;
        switch (id)
        {
            case "anim.play": anim.TogglePlay(Stopwatch.GetTimestamp()); Navigated(); break;
            case "anim.stepBack": anim.StepFrames(-1); Navigated(); break;
            case "anim.stepForward": anim.StepFrames(1); Navigated(); break;
            case "anim.start": anim.GoToStart(); Navigated(); break;
            case "anim.end": anim.GoToEnd(); Navigated(); break;
            case "anim.prevKey": anim.JumpToKey(next: false); Navigated(); break;
            case "anim.nextKey": anim.JumpToKey(next: true); Navigated(); break;
            case "anim.insertKey": anim.InsertKey(KeyKind.LocationRotation); Changed(); break;
            case "anim.insertLocation": anim.InsertKey(KeyKind.Location); Changed(); break;
            case "anim.insertRotation": anim.InsertKey(KeyKind.Rotation); Changed(); break;
            case "anim.insertVisible": anim.InsertKey(KeyKind.Visible); Changed(); break;
            case "anim.insertHidden": anim.InsertKey(KeyKind.Hidden); Changed(); break;
            case "anim.deleteKeyHere": anim.DeleteKeys(atCursor: true); Changed(); break;
            case "anim.deleteSelected": anim.DeleteKeys(); Changed(); break;
            case "anim.selectAll": anim.SelectAllKeys(); Navigated(); break;
            case "anim.marker": anim.ToggleMarker(); Changed(); break;
            case "anim.bindCamera": anim.BindCameraToMarker(); Changed(); break;
            case "anim.copyKeys": SayCopied(anim.Copy()); break;
            case "anim.pasteKeys": anim.Paste(); Changed(); break;
            case "anim.toggleView": anim.ShowCurves = !anim.ShowCurves; ApplyViewMode(); break;
            case "anim.autokey": anim.AutoKey = !anim.AutoKey; Tick(force: true); _services!.Shell.Refresh(anim.AutoKey ? "Autoclave: mover o girar una pieza inserta clave en el cuadro actual." : "Autoclave apagado."); break;
            case "anim.loop": t.Loop = !t.Loop; Tick(force: true); break;
            case "anim.addCamera": anim.AddCameraFromView(); Changed(); break;
            case "anim.scaleDouble": anim.ScaleSelected(2); Changed(); break;
            case "anim.scaleHalf": anim.ScaleSelected(0.5); Changed(); break;
            case "anim.interpolation": ShowMenu(InterpolationChoices, SetInterpolation); break;
            case "anim.handleType": ShowMenu(HandleChoices, SetHandleType); break;
            default: return false;
        }

        return true;
    }

    private static readonly (string Text, string Tag)[] InterpolationChoices =
    [
        ("Constante", "Constant"), ("Lineal", "Linear"), ("Bézier", "Bezier"), ("Entrada suave", "EaseIn"), ("Salida suave", "EaseOut"),
        ("Entrada y salida suaves", "EaseInOut"), ("Rebote", "Bounce"), ("Elástico", "Elastic"),
    ];

    private static readonly (string Text, string Tag)[] HandleChoices =
    [
        ("Automático limitado", "AutoClamped"), ("Automático", "Auto"), ("Vectorial", "Vector"), ("Alineado", "Aligned"), ("Libre", "Free"),
    ];

    private void ShowMenu((string Text, string Tag)[] choices, Action<string> pick)
    {
        var menu = new MenuFlyout();
        for (int i = 0; i < choices.Length; i++)
        {
            string tag = choices[i].Tag;
            var item = new MenuFlyoutItem { Text = choices[i].Text };
            item.Click += (_, _) => pick(tag);
            menu.Items.Add(item);
        }

        menu.ShowAt(ShowingCurves ? CurveCanvas : KeyCanvas, _lastPointer);
    }

    private void SayCopied(int count) => _services?.Shell.Hint(count == 0 ? "No hay claves elegidas que copiar." : $"{count} claves copiadas: Ctrl+V las pega en el cuadro actual.");

    /// <summary>Solo se movió el cabezal o la selección: se repinta el 3D y el panel, sin tocar el documento.</summary>
    private void Navigated()
    {
        Tick(force: true);
        Repaint?.Invoke();
    }

    /// <summary>Cambió la animación (un paso de deshacer): la ventana repinta todo y el panel rehace sus lienzos.</summary>
    private void Changed()
    {
        _services?.Shell.Refresh(Anim?.Notice);
        Tick(force: true);
    }
}
