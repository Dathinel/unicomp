// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Rodaje.App.Shell;
using Unicomp.App.Services.Documents;
using Unicomp.App.Services.Micros;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Sound;
using Unicomp.App.Services.Thumbnails;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.App.Views.Warnings.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Windows.Graphics;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Shell;

/// <summary>
/// La ventana: arma la disposición de diseno.md §2, une las vistas con <see cref="EditorServices"/> y despacha las
/// acciones por id (<c>MainWindow.Actions.cs</c>); archivos en <c>.Files.cs</c>, páginas en <c>.Pages.cs</c>,
/// autoprueba y medición en <c>.SelfTest.cs</c>.
/// </summary>
internal sealed partial class MainWindow : Window, IShellHost, IDisposable
{
    public const string IconFileName = "unicomp.ico";

    private readonly SettingsStore _settings;
    private readonly nint _hwnd;
    // Pitidos de la simulación (C3) y los LEDs quemados ya avisados, para no repetir el InfoBar hasta rearmar.
    private readonly SimulationSounds _sounds = new();
    private readonly HashSet<string> _burnsSeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _liveWarningsSeen = new(StringComparer.Ordinal);
    private ShortCircuit? _shortSeen;
    private EditorServices? _services;
    private TitleBarDragRegion.Rect? _dragRegion;
    private bool _closed;
    private bool _firstFrame;
    // En Esquema el 3D no pinta: este temporizador refresca las lecturas de la simulación en su lugar.
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _liveReadoutTimer;
    private bool _allowClose;
    // --autoprueba, --medir o --capturar: ni recorrido ni pistas ni red (taparían las capturas y romperían la autoprueba).
    private readonly bool _automated;

    public MainWindow(SettingsStore settings, bool selfTest, bool measure, Services.Capture.CaptureOptions? capture = null, Services.Chaos.ChaosOptions? chaos = null)
    {
        _settings = settings;
        _automated = selfTest || measure || capture is not null || chaos is not null
            || Environment.GetCommandLineArgs().Contains("--escenario", StringComparer.OrdinalIgnoreCase);
        _termsPending = Services.Onboarding.MicrosoftTerms.ShouldAsk(settings.Current, _automated || Program.Background);
        InitializeComponent();
        InteractionHost.IsEnabled = !_termsPending;
        Program.Metrics.Milestone("ventana_componentes");
        SetUpNotifications();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SetUpTitleBar();
        SetUpShortcuts();
        RestoreLayout();
        Program.Metrics.Milestone("ventana_xaml");
        // D5: la ventana se pone donde está el armazón y queda oculta para DWM hasta su primer cuadro.
        StartupSplash.PlaceOver(AppWindow, _hwnd);
        Canvas.Assembly.FirstPresented += OnFirstFrame;
        if (_settings.Current.DefaultView == CanvasView.Schematic)
        {
            // Arrancando en Esquema el lienzo 3D no pinta: vale el segundo tic de XAML (el primero ya está compuesto).
            int ticks = 0;
            EventHandler<object>? tick = null;
            tick = (_, _) =>
            {
                if (++ticks == 2)
                {
                    CompositionTarget.Rendering -= tick;
                    OnFirstFrame();
                }
            };
            CompositionTarget.Rendering += tick;
        }

        // Por si WinUI no pintara mientras está oculta: a los 3 s se muestra igual.
        var failsafe = UiTimers.Create(DispatcherQueue);
        failsafe.Interval = TimeSpan.FromSeconds(3);
        failsafe.IsRepeating = false;
        failsafe.Tick += UiTimers.Guarded(() => OnFirstFrame());
        failsafe.Start();

        ThemeResources.ApplyRequestedTheme(Root);
        ThemeResources.ThemeChanged += OnThemeChanged;
        ThemeResources.FollowWindows(DispatcherQueue, () => _settings.Current);
        SizeChanged += (_, _) => ApplyUiScale();
        Root.Loaded += (_, _) => ApplyUiScale();
        FillPalette();
        TitleBar.ActionInvoked += Invoke;
        Catalog.Picked += OnCatalogPicked;
        Catalog.DragStarted += OnCatalogDragStarted;
        Catalog.SheetRequested += OpenSheet;
        Canvas.Assembly.Painted += RefreshLiveReadout;
        _liveReadoutTimer = UiTimers.Create(DispatcherQueue);
        _liveReadoutTimer.Interval = LiveReadout.Interval;
        _liveReadoutTimer.Tick += UiTimers.Guarded(() => { SyncLiveReadoutTimer(); RefreshLiveReadout(); });
        SetUpCameraAudio();
        CatalogSplitter.Resized += (_, size) => _settings.Current.CatalogWidth = size;
        RightSplitter.Resized += (_, size) => _settings.Current.RightPanelWidth = size;
        CatalogSplitter.DoubleClicked += (_, _) => { _settings.Current.CatalogWidth = AppSettings.DefaultCatalogWidth; FitSidePanels(); };
        RightSplitter.DoubleClicked += (_, _) => { _settings.Current.RightPanelWidth = AppSettings.DefaultRightPanelWidth; FitSidePanels(); };
        BenchSplitter.Resized += (_, size) => OnBenchResized(size);
        BenchSplitter.DoubleClicked += (_, _) => ToggleBench();
        SetUpTimeline();
        Root.SizeChanged += (_, e) => { FitSidePanels(e.NewSize.Width); ApplyBenchShare(); UpdateDragRegion(); };
        Closed += (_, _) => { _closed = true; UiTimers.StopAll(); ThemeResources.ThemeChanged -= OnThemeChanged; Dispose(); };
        AppWindow.Closing += OnClosing;
        LoadCatalog();
        SetUpSelfTest(selfTest, measure);
        SetUpCapture(capture);
        SetUpChaos(chaos);
        SetView(_settings.Current.DefaultView);
        ShowRecentFiles();
        SetUpAutosave();
        if (!_termsPending) OfferStartPages();
    }

    private void OfferStartPages()
    {
        if (_automated || Program.Background) return;
        if (_settings.Current.ShowStartPage) OpenStart();
        OfferRecovery();
        UiTask.Run(OfferTourAsync());
    }

    /// <summary>El primer cuadro ya está presentado (o venció el tope): la ventana se muestra y después corre lo que no hacía falta para pintarlo.</summary>
    private void OnFirstFrame()
    {
        if (_firstFrame || _closed)
        {
            return;
        }

        _firstFrame = true;
        StartupSplash.Reveal(_hwnd);
        // En baja prioridad: XAML compone este cuadro antes de que el catálogo ocupe el hilo.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Unicomp.App.Shell.UiTimers.Guard(() => UiTask.Run(FinishStartupAsync())));
    }

    /// <summary>Lo que el primer cuadro no necesita (experimentos.md §9): las 150 celdas del catálogo con el hash de sus GLB, el menú de guías y el aviso de versión.</summary>
    private async Task FinishStartupAsync()
    {
        bool startDeferred = _termsPending;
        if (_closed || !await AcceptMicrosoftTermsAsync())
        {
            return;
        }

        if (_services is { } services)
        {
            Catalog.Attach(services);
        }

        ShowInstalledGuides();
        Program.Metrics.Milestone("catalogo_listo");
        StartUpdateCheck();
        ApplyAgentGate();
        if (startDeferred) OfferStartPages();
    }

    /// <summary>La ventana suelta lo que tiene hilo propio (pitidos C3, simulación, autoguardado) y el renderizador; la llama <c>Closed</c>.</summary>
    public void Dispose()
    {
        _renderQueue?.Dispose();
        _autosaveTimer?.Stop();
        _liveReadoutTimer.Stop();
        DisposeCameraAudio();
        _agentGate?.Dispose();
        _sounds.Dispose();
        ChaosMark("simulación");
        _services?.Session.Live.Dispose();
        // Tras soltar la simulación: los micros salen solos (guardan su NVS y borran su eFuse) antes de que el Job Object los mate.
        ChaosMark("micros");
        _micros?.Dispose();
        _serialBridge?.Dispose();
        ChaosMark("lenguaje");
        Canvas.Code.ShutdownLanguage();
        ArduinoLanguageServer.ShutdownAll();
        if (OperatingSystem.IsWindows()) ArduinoDaemon.CloseAll();
        ProcessTemp.ReleaseAll();
        _lockTimer?.Stop();
        ChaosMark("equipo");
        Team.Closed();
        ReleaseLock();
        ChaosMark("render");
        Canvas.Part.Dispose();
        Canvas.Assembly.StopRendering();
        ChaosMark("ventana soltada");
    }

    private EditorSession? Session => _services?.Session;

    /// <summary>Lo que se espera al cerrar a que acaben el guardado y lo del equipo; si se pasa, se avisa y la ventana sigue abierta.</summary>
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(20);

    /// <summary>La X, Alt+F4 y Archivo › Salir: pregunta por los cambios sin guardar y cierra (Window.Close() no pasa por AppWindow.Closing).</summary>
    private async Task ConfirmCloseAsync()
    {
        if (_confirmingClose || DialogGate.IsOpen) return;
        _confirmingClose = true;
        var closing = new CloseBudget(CloseWait);
        try
        {
            do
            {
                if (_document?.Busy == true || Team.Busy)
                {
                    Hint("Terminando de guardar antes de cerrar…");
                    var drained = await Task.WhenAll(_document?.DrainAsync(closing.Remaining) ?? Task.FromResult(true),
                        Team.DrainAsync(closing.Remaining));
                    if (drained.Any(done => !done))
                    {
                        NotifyStillSaving();
                        return;
                    }
                }
                // Terminar una escritura puede cambiar la marca guardada tras un deshacer: se comprueba después de drenar.
                if (DialogGate.IsOpen || !await AskSaveChangesAsync(closing)) return;
            }
            while (_document?.Busy == true || Team.Busy);

            _allowClose = true;
            Close();
        }
        finally { _confirmingClose = false; }
    }

    private bool _confirmingClose;

    private void NotifyStillSaving() => Notify(NotificationSeverity.Warning, "Aún se está guardando",
        "El guardado (o un comentario o una versión) sigue esperando a otra instancia en la carpeta compartida. La ventana no se cierra para no dejar la carpeta a medias: vuelve a cerrar en un momento.");

    /// <summary>
    /// Los paquetes <c>component</c> instalados en <c>&lt;datos&gt;\complementos\paquetes</c> (diseno-micros-fisica.md §4.3): sus
    /// modelos entran en el registro de dispositivos y sus fichas en el catálogo. Uno roto se avisa y no impide los demás; los
    /// instalados desde una carpeta local no están firmados y también se avisa.
    /// </summary>
    private ComponentCatalog WithComponentPackages(ComponentCatalog catalog)
    {
        var loaded = Unicomp.Core.Devices.Packages.ComponentPackages.LoadFolder(Path.Combine(Services.AppDataPaths.Root, "complementos", "paquetes"), skipContentPackages: true);
        var errors = loaded.Errors.ToList();
        catalog = Unicomp.Core.Devices.Packages.ComponentPackages.Install(catalog, loaded.Packages, errors);
        if (errors.Count > 0)
        {
            Notify(NotificationSeverity.Warning, "Paquetes de componentes", string.Join(Environment.NewLine, errors));
        }

        if (loaded.Packages.Count > 0)
        {
            Notify(NotificationSeverity.Informational, "Paquetes de componentes sin firmar", $"Instalados desde la carpeta local: {string.Join(", ", loaded.Packages.Select(p => $"{p.Manifest.Name} {p.Manifest.Version}"))}. Sus modelos Wasm corren aislados y con combustible.");
        }

        return catalog;
    }

    private void LoadCatalog()
    {
        string path = EditorServices.CatalogPath;
        if (!File.Exists(path) && !Directory.Exists(EditorServices.LibraryDirectory))
        {
            Notify(NotificationSeverity.Error, "No está la biblioteca", $"Falta {path}: génerala con build\\exportar-biblioteca.py.");
            return;
        }

        try
        {
            var library = EditorServices.LoadLibrary();
            var catalog = WithComponentPackages(library.Catalog);
            if (library.Errors.Count > 0) Notify(NotificationSeverity.Warning, "Biblioteca", string.Join(Environment.NewLine, library.Errors));
            _services = new EditorServices(new EditorSession(catalog), _settings, this, new Views.Canvas.Thumbnails(Canvas.Assembly, ThumbnailCache.DefaultFolder));
            _document = new DocumentSession(_services.Session, _autosave);
            Canvas.Code.SaveSession = _document;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Notify(NotificationSeverity.Error, "No se pudo leer catalogo.json", Services.Notifications.ErrorText.Of(ex));
            return;
        }

        // El catálogo se adjunta tras el primer cuadro (FinishStartupAsync).
        foreach (IEditorView view in new IEditorView[] { Canvas, Inspector, Guide, Warnings, Connections, Bench, Timeline, Team })
        {
            view.Attach(_services);
        }

        Inspector.PickSave = name => PickSaveAsync("Transacciones del bus (CSV)", ".csv", name, _settings.Current.LastExportFolder);
        Canvas.Mechanics.PickSave = name => PickSaveAsync("Plantillas y archivos de corte", ".pdf", name, _settings.Current.LastOpenFolder);
        Canvas.Mechanics.OpenAssembly = OpenFile;
        Canvas.Drawing.PickSave = name => PickSaveAsync("Plano en PDF (y DXF al lado)", ".pdf", name, _settings.Current.LastExportFolder);
        Canvas.Mechanics.PickImport = () => PickOpenAsync(".step;*.stp;*.stl;*.3mf;*.obj;*.glb;*.scad", _settings.Current.LastOpenFolder);
        Canvas.Mechanics.OpenScadPreference = () => _settings.Current.OpenScad;
        AttachTeam();

        // Los avisos y la guía se calculan en otro hilo; cuando llegan, se repinta lo que depende de ellos.
        _services.Session.Analyzed += () => DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(RefreshAnalysis));
        ApplySimulationSettings();
    }

    /// <summary>Repinta las dos vistas, los paneles y la barra de estado; <paramref name="hint"/> es la pista del momento.</summary>
    public void Refresh(string? hint = null)
    {
        Canvas.Assembly.Invalidate();
        if (Session is not { } session)
        {
            return;
        }

        RefreshAnalysis();
        UiTask.Run(session.Analysis); // Si el cálculo de avisos falla, llega al informe de fallos en vez de perderse.
        Inspector.Refresh(Canvas.ShowingSchematic);
        Connections.Refresh();
        SyncLock();
        Team.Refresh();
        Bench.Refresh();
        SyncAutoKeyFrame();
        CountText.Text = Canvas.SketchOpen ? session.Sketch.Status : session.Status;
        Canvas.Sketch.Redraw();
        HintText.Text = hint ?? session.Notice ?? "";
        TitleBar.SetDocument(DocumentName, HasChanges);
        TitleBar.SetHistory(session.Views.History.CanUndo, session.Views.History.CanRedo);
        UndoButton.IsEnabled = session.Views.History.CanUndo;
        RedoButton.IsEnabled = session.Views.History.CanRedo;
        ToolTipService.SetToolTip(UndoButton, session.Views.History.UndoLabel is { } undo ? $"Deshacer «{undo}» ({Shortcuts.GetKeyText("edit.undo")})" : Shortcuts.Describe("edit.undo"));
        ToolTipService.SetToolTip(RedoButton, session.Views.History.RedoLabel is { } redo ? $"Rehacer «{redo}» ({Shortcuts.GetKeyText("edit.redo")})" : Shortcuts.Describe("edit.redo"));
        FlipButton.IsEnabled = Canvas.ShowingSchematic;
        if (Canvas.View == CanvasView.Mechanics) Canvas.Mechanics.Refresh();
        if (Canvas.View == CanvasView.Code)
        {
            Canvas.Code.Refresh();
            Canvas.Code.RefreshCommentPins();
        }
        Canvas.Part.CancelBlenderIfPartChanged(session.Part.Definition?.Id);
        if (Canvas.PartOpen) Canvas.Part.Refresh();
        // Ctrl+Z, la pieza editada en otro contexto o abrir otro archivo: el plano se recompone con el montaje de ahora (D-001).
        if (Canvas.DrawingOpen) Canvas.Drawing.RefreshIfChanged();
        SyncModeButtons();
        NotifyUnplaced(session);
        MaybeShowHints(session);
    }

    /// <summary>Lo que depende de los avisos y del progreso de la guía (C1: llegan de <see cref="EditorSession.Analyzed"/>, fuera del hilo): el borde rojo y los pines resaltados del esquema, la pestaña Guía, la lista de avisos y sus contadores en la pestaña y en la barra de estado.</summary>
    private void RefreshAnalysis()
    {
        if (_closed || Session is not { } session)
        {
            return;
        }

        Canvas.Schematic.Warned = session.AllWarnings.Select(w => w.ComponentId).ToHashSet();
        var guided = session.GuidePins().ToList();
        // Lo que la guía pide o lleva una punta del multímetro se enseña aunque la caja compacta lo escondiera.
        session.Views.Reveal(guided.Concat(new[] { session.ProbeA?.Pin, session.ProbeB?.Pin }.OfType<Unicomp.Core.Circuit.PinRef>()));
        Canvas.Schematic.HighlightPins = guided;
        Canvas.Schematic.Redraw();
        Guide.Refresh();
        int warnings = Warnings.Refresh();
        WarningsTab.Content = WarningList.TabText(warnings);
        WarningCountText.Text = WarningList.StatusText(warnings);
        Canvas.Assembly.Invalidate();
    }

    /// <summary>Los botones Seleccionar, Cable (con su color), Medir y Simular reflejan el modo de la sesión.</summary>
    private void SyncModeButtons()
    {
        if (Session is not { } session)
        {
            return;
        }

        if (session.Mode != EditorMode.Select) Canvas.Assembly.HandMode = Canvas.Schematic.HandMode = false;
        Canvas.Schematic.HandMode = Canvas.Assembly.HandMode;
        SelectButton.IsChecked = !Canvas.Assembly.HandMode && session.Mode is not (EditorMode.Wire or EditorMode.Measure);
        foreach (ToggleButton toggle in Toolbar.Children.OfType<ToggleButton>())
        {
            if (Equals(toggle.Tag, "mode.hand")) toggle.IsChecked = Canvas.Assembly.HandMode;
            if (Equals(toggle.Tag, "view.pinLabels")) toggle.IsChecked = _settings.Current.ShowPinLabels;
        }
        GridButton.IsChecked = _settings.Current.ShowGrid;
        WireButton.IsChecked = session.Mode == EditorMode.Wire;
        MeasureButton.IsChecked = session.Mode == EditorMode.Measure;
        // La muestra lleva borde: el cable negro se vería sobre la barra oscura solo así, no tiñendo el glifo.
        WireSwatch.Background = ThemeResources.Brush(ThemeResources.WireKey(session.WireColor) + "Brush");
        ToolTipService.SetToolTip(WireColorButton, $"Cable {session.WireColor}, forma {ShapeName(session.NewWireShape)}");
        foreach (ToggleButton toggle in Shapes.Children.OfType<ToggleButton>())
        {
            toggle.IsChecked = Equals(toggle.Tag, session.NewWireShape);
        }

        TitleBar.SetSimulating(session.Live.Running);
        SyncLiveReadoutTimer();
        UpdateSimulationText();
    }

    private void RefreshLiveReadout()
    {
        Canvas.Schematic.RedrawLive();
        Bench.Refresh();
        SyncSerialBridge();
        if (Canvas.View == CanvasView.Code) Canvas.Code.RefreshSerial();
        Inspector.RefreshLive();
        Guide.RefreshLive();
        UpdateSimulationText();
    }

    private void SyncLiveReadoutTimer()
    {
        if (LiveReadout.NeedsTimer(Session?.Live.Running == true, Canvas.Assembly.Active)) _liveReadoutTimer.Start(); else _liveReadoutTimer.Stop();
    }

    /// <summary>Preferencias › Simulación a la simulación en vivo (al cargar el catálogo y tras Guardar): paso del integrador y factor de velocidad (C3).</summary>
    private void ApplySimulationSettings()
    {
        if (Session is { } session)
        {
            session.Live.Step = Math.Max(1e-6, _settings.Current.SimulationStepMicros * 1e-6);
            session.Live.Speed = _settings.Current.SimulationSpeed;
            ApplyAudioSettings();
            // Los micros con firmware corren en su módulo; la carpeta de Preferencias se lee al abrir cada uno.
            EnsureMicros(session);
        }
    }

    /// <summary>La barra de estado (diseno.md §3.7): «● Simulando 1,24 s ×1» en acento (en aviso si un tramo pasa de 16 ms), «■ En pausa» con el tiempo guardado; además dispara el aviso del LED quemado y el pitido del zumbador.</summary>
    private void UpdateSimulationText()
    {
        if (Session is not { } session)
        {
            SimulationText.Text = "";
            _sounds.Buzz(false);
            return;
        }

        var snapshot = session.Live.Snapshot;
        NotifyBurns(session, snapshot);
        NotifyLiveWarnings(snapshot);
        NotifyShort(session);
        // El zumbador suena simulando; el pitido de continuidad del multímetro, también en pausa (el óhmetro mide sin alimentación).
        // Con la salida WASAPI (F6) el zumbador suena por el motor de audio, con su onda; el pitido de Console.Beep queda para el multímetro y sin ella.
        _sounds.Buzz(_settings.Current.Sound && (Bench.Beeping || session.Live.Audio is null && session.Live.Running && snapshot is not null && SimulationSoundModel.Buzzing(snapshot, session.Views.Circuit, session.Views.Catalog).Count != 0));
        if (session.Live.Fault is { } fault)
        {
            SimulationText.Text = $"⛔ Detenida por corto en {fault.Culprit} a los {Measurement.Format(fault.Time, "s")}";
            SimulationText.Foreground = ThemeResources.Brush("WarningErrorBrush");
        }
        else if (session.Live.Running)
        {
            // Si el último paso no convergió lo dice con un aviso, no solo con NaN en los números (A5).
            // Con micros emulados manda su velocidad medida (§2.4.5): «×0,15» en color de atención y quién limita en la ayuda.
            var cosim = session.Live.CosimSpeed;
            bool measured = cosim is { Ratio: > 0 };
            SimulationText.Text = snapshot is { Converged: false }
                ? $"⚠ Simulando {snapshot.Time:0.00} s: no converge"
                : $"● Simulando {snapshot?.Time ?? 0:0.00} s {(measured ? cosim!.Text : SpeedText(session.Live.Speed))}{(session.Live.Slow && !measured ? " (lento)" : "")}";
            SimulationText.Foreground = ThemeResources.Brush(snapshot is { Converged: false } || (measured ? cosim!.Attention : session.Live.Slow) ? "WarningBrush" : "AccentBrush");
            ToolTipService.SetToolTip(SimulationText, measured ? cosim!.Advice : null);
            if (measured && cosim!.SleeplessMicro is { } slow) NotifySlowFirmware(slow, cosim.Text);
        }
        else
        {
            SimulationText.Text = snapshot is null ? "" : $"■ En pausa {snapshot.Time:0.00} s";
            SimulationText.Foreground = ThemeResources.Brush("TextMutedBrush");
        }
    }

    /// <summary>El corto que detuvo la marcha (D-013): un aviso con «Ir al corto» y «Reintentar», una vez por corto; la barra enseña los dos botones mientras dura.</summary>
    private void NotifyShort(EditorSession session)
    {
        var fault = session.Live.Fault;
        var shown = fault is null ? Visibility.Collapsed : Visibility.Visible;
        ShortGoButton.Visibility = shown;
        ShortRetryButton.Visibility = shown;
        if (fault is null || ReferenceEquals(fault, _shortSeen))
        {
            _shortSeen = fault;
            return;
        }

        _shortSeen = fault;
        Notify(NotificationSeverity.Error, "Simulación detenida por corto", fault.Message,
            new NotificationAction("Ir al corto", () => GoToShort(session)), new NotificationAction("Reintentar", () => Invoke("sim.retry")));
        // El hilo de la simulación ya paró: el temporizador se apaga y las dos vistas pintan el camino del corto.
        Refresh();
    }

    /// <summary>Encuadra la pieza o el cable que cierra el corto; el camino ya está resaltado en las dos vistas.</summary>
    private void GoToShort(EditorSession session)
    {
        if (session.Live.Fault is { } fault)
        {
            Reveal(session.Views.Circuit.Components.Any(c => c.Reference == fault.Culprit) ? fault.Culprit : fault.Path[0].Component);
        }
    }

    private static string SpeedText(double speed) => speed switch { >= 1 => "×1", <= 0 => "×máx", _ => $"×{speed:0.##}" };

    /// <summary>Un InfoBar «LED quemado» por LED con las cifras del quemado (corriente, máxima y resistencia que faltaba) y «Ver …» que la centra; no se repite hasta que Reiniciar rearma la simulación.</summary>
    private void NotifyBurns(EditorSession session, SimulationSnapshot? snapshot)
    {
        _burnsSeen.RemoveWhere(r => snapshot is null || !snapshot.Burns.ContainsKey(r));
        if (snapshot is null)
        {
            return;
        }

        foreach (var (reference, burn) in snapshot.Burns)
        {
            if (!_burnsSeen.Add(reference))
            {
                continue;
            }

            if (_settings.Current.Sound)
            {
                _sounds.Pop();
            }

            Notify(NotificationSeverity.Warning, "LED quemado", burn.Message(reference) + "; quedó abierto hasta Reiniciar (Ctrl+F5).", new NotificationAction($"Ver {reference}", () => Reveal(reference)));
        }
    }

    /// <summary>Un InfoBar por pin que en marcha pasa de su tensión máxima; no se repite hasta que Reiniciar rearma la simulación.</summary>
    private void NotifyLiveWarnings(SimulationSnapshot? snapshot)
    {
        var current = snapshot?.Warnings.Select(w => $"{w.Code}.{w.ComponentId}.{w.PinId}").ToHashSet(StringComparer.Ordinal) ?? [];
        // Los avisos de la marcha entran en la lista, en los contadores y en el icono sobre la pieza como los estáticos.
        bool changed = _liveWarningsSeen.RemoveWhere(k => !current.Contains(k)) > 0;
        foreach (var w in snapshot?.Warnings ?? [])
        {
            if (_liveWarningsSeen.Add($"{w.Code}.{w.ComponentId}.{w.PinId}"))
            {
                changed = true;
                string title = w.Code switch { "SOBRECORRIENTE_SALIDA" => "Límite de corriente en marcha", "SOBRETENSION_PIN" => "Sobretensión en marcha", _ => $"{w.ComponentId} pasa de su límite" };
                Notify(NotificationSeverity.Error, title, w.Message + "; queda marcado hasta Reiniciar (Ctrl+F5).", new NotificationAction($"Ver {w.ComponentId}", () => Reveal(w.ComponentId)));
            }
        }

        if (changed)
        {
            RefreshAnalysis();
        }
    }

    private static string ShapeName(WireShape? shape) => shape is { } s ? WireRoute.Display(s) : "automática";

    /// <summary>
    /// El desplegable junto al botón Cable: los 12 colores de <see cref="WireColors"/> y la forma de los cables nuevos (automática,
    /// arco, puente o recto); el elegido se pinta en la muestra. Color del menú contextual del cable usa la misma paleta sobre el
    /// cable seleccionado (Forma va por las acciones <c>edit.wireShape*</c>).
    /// </summary>
    private void FillPalette()
    {
        MenuFlyoutSubItem colorMenu = ContextMenu("WireMenu").Items.OfType<MenuFlyoutSubItem>().First(i => i.Text == "Color");
        foreach (string name in WireColors.Names)
        {
            var button = new Button { Width = 26, Height = 26, Margin = new Thickness(2), Padding = new Thickness(0), Tag = name, Background = ThemeResources.Brush(ThemeResources.WireKey(name) + "Brush") };
            ToolTipService.SetToolTip(button, "Cable " + name);
            AutomationProperties.SetName(button, "Cable " + name);
            button.Click += (s, _) =>
            {
                WireColorButton.Flyout.Hide();
                if (Session is { } session) { session.WireColor = name; Refresh($"Cable {name}."); }
            };
            Palette.Children.Add(button);
            var item = new MenuFlyoutItem { Text = name, Tag = name };
            item.Click += (_, _) =>
            {
                if (Session is { SelectedWire: { } wire } session && !Canvas.ShowingSchematic)
                {
                    session.Views.SetWireColor(wire, name);
                    session.ViewsChanged();
                    Refresh($"Cable {wire} {name}.");
                }
            };
            colorMenu.Items.Add(item);
        }

        foreach ((WireShape? shape, string label) in new (WireShape?, string)[] { (null, "Automática"), (WireShape.Arc, "Arco (en mazo si es largo)"), (WireShape.Bridge, "Puente"), (WireShape.Straight, "Recto") })
        {
            var toggle = new ToggleButton { Content = label, Tag = shape };
            ToolTipService.SetToolTip(toggle, shape is null ? "Cables nuevos: puente si unen dos huecos a 5 o menos, arco si no" : $"Cables nuevos en {ShapeName(shape)}");
            AutomationProperties.SetName(toggle, "Forma " + ShapeName(shape));
            toggle.Click += (_, _) =>
            {
                if (Session is { } session) { session.NewWireShape = shape; Refresh($"Cables nuevos: forma {ShapeName(shape)}."); }
            };
            Shapes.Children.Add(toggle);
        }
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            Invoke(id);
        }
    }

    private void OnRightTabChecked(object sender, RoutedEventArgs e)
    {
        string tab = (string)((RadioButton)sender).Tag;
        Inspector.Visibility = tab == "inspector" ? Visibility.Visible : Visibility.Collapsed;
        Guide.Visibility = tab == "guia" ? Visibility.Visible : Visibility.Collapsed;
        Warnings.Visibility = tab == "avisos" ? Visibility.Visible : Visibility.Collapsed;
        Connections.Visibility = tab == "conexiones" ? Visibility.Visible : Visibility.Collapsed;
        Team.Visibility = tab == "equipo" ? Visibility.Visible : Visibility.Collapsed;
        Team.Refresh(force: true);
        _settings.Current.RightPanelTab = tab;
    }

    /// <summary>
    /// La barra de título propia. La región de arrastre no se deja a <c>SetTitleBar</c>: se calcula en píxeles con
    /// <see cref="TitleBarDragRegion"/> (con la escala de la interfaz) al cambiar el tamaño de la ventana o de la barra.
    /// </summary>
    private void SetUpTitleBar()
    {
        AppWindowTitleBar bar = AppWindow.TitleBar;
        bar.ExtendsContentIntoTitleBar = true;
        bar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, IconFileName));
        bar.ButtonBackgroundColor = ThemeResources.Color("TransparentColor");
        bar.ButtonInactiveBackgroundColor = ThemeResources.Color("TransparentColor");
        ApplyTitleBarColors();
        TitleBar.DragRegion.Loaded += (_, _) => UpdateDragRegion();
        TitleBar.DragRegion.SizeChanged += (_, _) => UpdateDragRegion();
    }

    // Los botones de la ventana (minimizar, maximizar, cerrar) siguen al tema, también cuando cambia en caliente.
    private void ApplyTitleBarColors()
    {
        AppWindowTitleBar bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = ThemeResources.SolidColor("TextBrush");
        bar.ButtonHoverForegroundColor = ThemeResources.SolidColor("TextBrush");
        bar.ButtonHoverBackgroundColor = ThemeResources.SolidColor("ControlHoverBrush");
        bar.ButtonPressedBackgroundColor = ThemeResources.SolidColor("ControlPressedBrush");
        bar.ButtonInactiveForegroundColor = ThemeResources.SolidColor("TextMutedBrush");
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        ThemeResources.ApplyRequestedTheme(Root);
        DialogGate.ApplyTheme();
        ApplyTitleBarColors();
        Canvas.Assembly.ApplyAppearance();
        Canvas.Schematic.Redraw();
    }

    private void UpdateDragRegion()
    {
        // Antes de cargarse en el árbol, TransformToVisual lanza E_UNEXPECTED; Loaded lo repite.
        if (_closed || !TitleBar.DragRegion.IsLoaded)
        {
            return;
        }

        uint dpi = GetDpiForWindow((TerraFX.Interop.Windows.HWND)_hwnd);
        Windows.Foundation.Point origin = TitleBar.DragRegion.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
        AppWindowTitleBar bar = AppWindow.TitleBar;
        _dragRegion = TitleBarDragRegion.Compute(origin.X, origin.Y, TitleBar.DragRegion.ActualWidth, TitleBar.DragRegion.ActualHeight,
            _settings.Current.UiScale / 100.0, Math.Max(1u, dpi) / 96.0, AppWindow.ClientSize.Width, bar.LeftInset, bar.RightInset);
        bar.SetDragRectangles(_dragRegion is { } r ? [new RectInt32(r.X, r.Y, r.Width, r.Height)] : []);
    }

    /// <summary>
    /// Escala de la interfaz (Preferencias, Ver › Escala): la raíz se dibuja escalada y mide el tamaño de la ventana
    /// dividido por la escala, así todo se recoloca de verdad. Los diálogos y menús flotantes quedan al 100 % (patrón de Rodaje).
    /// </summary>
    private void ApplyUiScale()
    {
        double scale = _settings.Current.UiScale / 100.0;
        if (scale == 1 && Root.RenderTransform is null)
        {
            UpdateDragRegion();
            return;
        }

        uint dpi = GetDpiForWindow((TerraFX.Interop.Windows.HWND)_hwnd);
        double width = AppWindow.ClientSize.Width * 96.0 / Math.Max(1u, dpi);
        double height = AppWindow.ClientSize.Height * 96.0 / Math.Max(1u, dpi);
        if (scale == 1 || width <= 0 || height <= 0)
        {
            Root.RenderTransform = null;
            Root.Width = double.NaN;
            Root.Height = double.NaN;
            Root.HorizontalAlignment = HorizontalAlignment.Stretch;
            Root.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            Root.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
            Root.HorizontalAlignment = HorizontalAlignment.Left;
            Root.VerticalAlignment = VerticalAlignment.Top;
            Root.Width = width / scale;
            Root.Height = height / scale;
        }

        // La barra no cambia de tamaño al escalar (la raíz mide lo mismo dividido por la escala): la región se recalcula aquí.
        UpdateDragRegion();
    }

    private void RestoreLayout()
    {
        AppSettings s = _settings.Current;
        CatalogColumn.Width = new GridLength(s.CatalogWidth);
        RightColumn.Width = new GridLength(s.RightPanelWidth);
        foreach (var tab in RightTabs.Children.OfType<RadioButton>())
        {
            tab.IsChecked = (string)tab.Tag == s.RightPanelTab;
        }

        if (!RightTabs.Children.OfType<RadioButton>().Any(t => t.IsChecked == true))
        {
            RightTabs.Children.OfType<RadioButton>().First().IsChecked = true;
        }
    }

    /// <summary>Con la ventana estrecha ceden el catálogo y luego el panel derecho (<see cref="SidePanelLayout"/>); F7/F8 los pliegan del todo.</summary>
    private void FitSidePanels(double? width = null)
    {
        double w = width ?? Root.ActualWidth;
        if (w <= 0)
        {
            return;
        }

        AppSettings s = _settings.Current;
        // El boceto lleva su propio panel: catálogo e inspector no pintan nada ahí.
        bool sketch = Canvas.SketchOpen;
        var (catalog, right) = SidePanelLayout.Fit(w, s.CatalogCollapsed || sketch ? 0 : s.CatalogWidth, s.RightPanelCollapsed || sketch ? 0 : s.RightPanelWidth);
        Catalog.Visibility = CatalogSplitter.Visibility = catalog > 0 ? Visibility.Visible : Visibility.Collapsed;
        RightPanel.Visibility = RightSplitter.Visibility = right > 0 ? Visibility.Visible : Visibility.Collapsed;
        CatalogSplitterColumn.Width = new GridLength(catalog > 0 ? SidePanelLayout.Splitter : 0);
        RightSplitterColumn.Width = new GridLength(right > 0 ? SidePanelLayout.Splitter : 0);
        CatalogColumn.Width = new GridLength(catalog);
        RightColumn.Width = new GridLength(right);
    }

    /// <summary>El alto del banco sale de su proporción del alto de la ventana (<see cref="BenchLayout"/>); cerrado, desaparece con su separador.</summary>
    private void ApplyBenchShare()
    {
        if (Root.ActualHeight <= 0)
        {
            return;
        }

        bool collapsed = _settings.Current.BenchCollapsed;
        Bench.Visibility = BenchSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        double others = 0;
        for (int i = 0; i < Root.RowDefinitions.Count; i++)
        {
            if (i != 3 && i != 5)
            {
                others += Root.RowDefinitions[i].ActualHeight;
            }
        }

        BenchRow.Height = new GridLength(collapsed ? 0 : BenchLayout.Height(_settings.Current.BenchShare, Root.ActualHeight, others));
    }

    private void ToggleBench()
    {
        _settings.Current.BenchCollapsed = !_settings.Current.BenchCollapsed;
        ApplyBenchShare();
        if (_settings.Current.BenchCollapsed)
        {
            Hint("Banco cerrado: Ver › Banco (Ctrl+B) lo vuelve a abrir.");
        }
    }

    /// <summary>Se soltó el separador del banco: hasta abajo lo cierra del todo y conserva la proporción para reabrirlo igual.</summary>
    private void OnBenchResized(double height)
    {
        (bool closed, double share) = BenchLayout.AfterDrag(height, Root.ActualHeight, _settings.Current.BenchShare);
        _settings.Current.BenchShare = share;
        if (closed == _settings.Current.BenchCollapsed)
        {
            ApplyBenchShare();
        }
        else
        {
            ToggleBench();
        }
    }

    private void OnCatalogPicked(ComponentDefinition component)
    {
        if (Session is not { } session)
        {
            return;
        }

        if (Canvas.ShowingSchematic)
        {
            string reference = session.Views.AddComponent(component.Id);
            session.ViewsChanged();
            Refresh($"{reference} ({component.Name}) añadido al esquema; arrastra desde un pin a otro para cablear.");
            return;
        }

        session.BeginPlace(component.Id);
        Refresh($"Colocando {component.Name}: mueve el ratón sobre la protoboard, R gira, clic clava, Esc cancela.");
    }

    /// <summary>Arrastre desde el catálogo: el fantasma sigue al puntero y soltarlo sobre un hueco clava (3D) o añade al esquema.</summary>
    private void OnCatalogDragStarted(ComponentDefinition component)
    {
        if (Session is not { } session)
        {
            return;
        }

        session.BeginPlace(component.Id);
        Refresh($"Suelta {component.Name} sobre un hueco de la protoboard o sobre el esquema; Esc cancela.");
    }
}
