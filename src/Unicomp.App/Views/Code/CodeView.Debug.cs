// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Services.Micros;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;
using Unicomp.Core.Cosim;
using Unicomp.Core.Debug;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El depurador en la pestaña Código (F3, diseno-micros-fisica.md §3.6): la barra (continuar, pausar, detener, reiniciar y los
/// pasos, con las teclas del Arduino IDE y de VS Code), los puntos de parada del margen (condicionales y con contador), la línea
/// donde está parado, y los paneles de abajo: variables (locales y globales del sketch), vigilados, pila (las dos CPU y las tareas
/// de FreeRTOS), puntos de parada (también por pin) y periféricos (GPIO, IO_MUX, RTC_IO, ADC, I2C, temporizadores y LEDC con sus
/// campos). Mientras el micro está parado el mundo también lo está: el osciloscopio y el multímetro enseñan ese instante.
/// </summary>
internal sealed partial class CodeView
{
    private readonly Button _debugButton = new() { Content = "Depurar" };
    private readonly Grid _debugBar = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(8, 4, 8, 4), ColumnSpacing = 6 };
    private readonly TextBlock _debugStatus = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly CheckBox _optimizeDebug = new() { Content = "Optimizar para depurar (-Og)", MinWidth = 0 };
    private readonly Dictionary<string, Button> _debugButtons = new(StringComparer.Ordinal);
    private readonly RadioButton _varsTab = new() { Content = "Variables", GroupName = "codigo-abajo" };
    private readonly RadioButton _watchTab = new() { Content = "Vigilados", GroupName = "codigo-abajo" };
    private readonly RadioButton _stackTab = new() { Content = "Pila", GroupName = "codigo-abajo" };
    private readonly RadioButton _breaksTab = new() { Content = "Puntos de parada", GroupName = "codigo-abajo" };
    private readonly RadioButton _periphTab = new() { Content = "Periféricos", GroupName = "codigo-abajo" };
    private readonly TreeView _varsTree = new() { SelectionMode = TreeViewSelectionMode.None };
    private readonly Grid _watchPanel = new() { Visibility = Visibility.Collapsed, RowSpacing = 4 };
    private readonly TextBox _watchBox = new() { PlaceholderText = "Expresión a vigilar (Intro): dt_previo, marcas[0], n_marcas * 2…" };
    private readonly TreeView _watchTree = new() { SelectionMode = TreeViewSelectionMode.None };
    private readonly ListView _stackList = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, Visibility = Visibility.Collapsed };
    private readonly Grid _breaksPanel = new() { Visibility = Visibility.Collapsed, RowSpacing = 4 };
    private readonly ListView _breaksList = new() { SelectionMode = ListViewSelectionMode.None };
    private readonly ComboBox _pinBox = new() { MinWidth = 90, PlaceholderText = "GPIO" };
    private readonly ComboBox _edgeBox = new() { MinWidth = 120 };
    private readonly TreeView _periphTree = new() { SelectionMode = TreeViewSelectionMode.None, Visibility = Visibility.Collapsed };
    private readonly List<string> _watches = [];
    private readonly Dictionary<(string File, int Line), (string? Condition, int Ignore)> _bpOptions = [];
    private readonly Dictionary<(string File, int Line), int> _gdbBreaks = [];
    private McuDebugSession? _debug;
    private bool _debugStarting;
    private int _refreshing;

    /// <summary>La ventana arranca la sesión: compila (con -Og si se pide), carga, rearma con el gdbstub y conecta gdb.</summary>
    public Func<string, bool, Task<McuDebugSession?>>? StartDebugging { get; set; }

    /// <summary>La sesión de depuración en curso (la autoprueba la lee); null sin depurar.</summary>
    public McuDebugSession? DebugSession => _debug;

    /// <summary>Compilando o conectando para depurar.</summary>
    public bool DebugStarting => _debugStarting;

    private static readonly (string Id, string Text, string Keys)[] s_debugButtons =
    [
        ("debug.start", "Continuar", "F5"),
        ("debug.pause", "Pausar", "F6"),
        ("debug.stop", "Detener", "Mayús+F5"),
        ("debug.restart", "Reiniciar", "Ctrl+Mayús+F5"),
        ("debug.stepOver", "Paso por encima", "F10"),
        ("debug.stepInto", "Paso por dentro", "F11"),
        ("debug.stepOut", "Salir", "Mayús+F11"),
        ("debug.runToCursor", "Hasta el cursor", "Ctrl+F10"),
    ];

    private void BuildDebug(Grid toolbarHost, StackPanel bottomTabs, Grid bottom)
    {
        ToolTipService.SetToolTip(_debugButton, "Compila, carga y depura el programa del micro (F5): puntos de parada en el margen (F9), pasos con F10, F11 y Mayús+F11");
        AutomationName(_debugButton, "Depurar");
        _debugButton.Click += (_, _) => DebugAction("debug.start");
        ToolTipService.SetToolTip(_optimizeDebug, "Compila con -Og: las variables locales se ven siempre (como «Optimizar para depurar» del Arduino IDE); el programa ocupa más");

        for (int i = 0; i < s_debugButtons.Length; i++)
        {
            var (id, text, keys) = s_debugButtons[i];
            var b = new Button { Content = text, Padding = new Thickness(8, 3, 8, 3) };
            ToolTipService.SetToolTip(b, $"{text} ({keys})");
            AutomationName(b, text);
            b.Click += (_, _) => DebugAction(id);
            _debugButtons[id] = b;
            _debugBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(b, i);
            _debugBar.Children.Add(b);
        }
        _debugBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_debugStatus, s_debugButtons.Length);
        _debugBar.Children.Add(_debugStatus);
        _debugBar.Background = ThemeResources.Brush("BarBrush");
        AutomationName(_debugStatus, "Estado del depurador");
        toolbarHost.Children.Add(_debugBar);

        foreach (var tab in new[] { _varsTab, _watchTab, _stackTab, _breaksTab, _periphTab }) bottomTabs.Children.Add(tab);
        _varsTab.Checked += (_, _) => ShowBottomPanel(4);
        _watchTab.Checked += (_, _) => ShowBottomPanel(5);
        _stackTab.Checked += (_, _) => ShowBottomPanel(6);
        _breaksTab.Checked += (_, _) => ShowBottomPanel(7);
        _periphTab.Checked += (_, _) => ShowBottomPanel(8);

        _varsTree.Visibility = Visibility.Collapsed;
        _varsTree.Expanding += (_, e) => UiRun(ExpandAsync(e.Node));
        _watchTree.Expanding += (_, e) => UiRun(ExpandAsync(e.Node));
        _periphTree.Expanding += (_, e) => UiRun(ExpandPeripheralAsync(e.Node));
        AutomationName(_varsTree, "Variables");
        AutomationName(_watchTree, "Vigilados");
        AutomationName(_stackList, "Pila de llamadas y tareas");
        AutomationName(_periphTree, "Registros de periféricos");

        _watchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || string.IsNullOrWhiteSpace(_watchBox.Text)) return;
            e.Handled = true;
            _watches.Add(_watchBox.Text.Trim());
            _watchBox.Text = "";
            UiRun(RefreshWatchesAsync());
        };
        _watchPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _watchPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _watchPanel.Children.Add(_watchBox);
        Grid.SetRow(_watchTree, 1);
        _watchPanel.Children.Add(_watchTree);
        AutomationName(_watchBox, "Expresión a vigilar");

        _stackList.ItemClick += (_, e) => { if (e.ClickedItem is FrameworkElement { Tag: DebugFrame f } && f.File is { } file && f.Line is { } l) OpenAt(file, new TextPosition(l - 1, 0)); };

        // Punto de parada por pin: «parar cuando G27 baje» (§3.6, lo propio de Unicomp).
        FillPinBox(McuFamily.Esp32);
        foreach (string edge in new[] { "baja", "sube", "cambia" }) _edgeBox.Items.Add(edge);
        _edgeBox.SelectedIndex = 0;
        var addPin = new Button { Content = "Parar cuando…" };
        addPin.Click += (_, _) => AddPinBreakpoint();
        ToolTipService.SetToolTip(addPin, "Para el micro y el mundo en el instante exacto en que el pin cambia, sea entrada o salida");
        AutomationName(_pinBox, "Pin del punto de parada");
        AutomationName(_edgeBox, "Flanco");
        var pinRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pinRow.Children.Add(new TextBlock { Text = "Por pin:", VerticalAlignment = VerticalAlignment.Center });
        pinRow.Children.Add(_pinBox);
        pinRow.Children.Add(_edgeBox);
        pinRow.Children.Add(addPin);
        pinRow.Children.Add(_optimizeDebug);
        _breaksPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _breaksPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _breaksPanel.Children.Add(pinRow);
        Grid.SetRow(_breaksList, 1);
        _breaksPanel.Children.Add(_breaksList);
        AutomationName(_breaksList, "Puntos de parada");

        foreach (var panel in new FrameworkElement[] { _varsTree, _watchPanel, _stackList, _breaksPanel, _periphTree })
        {
            Grid.SetRow(panel, 1);
            bottom.Children.Add(panel);
        }

        _editor.BreakpointToggled += line => UiRun(BreakpointToggledAsync(line));
        _editor.BreakpointMenuRequested = ShowBreakpointMenu;
        UpdateDebugBar();
    }

    /// <summary>Los paneles del depurador (4 variables, 5 vigilados, 6 pila, 7 puntos de parada, 8 periféricos).</summary>
    private void ShowDebugPanel(int panel)
    {
        _varsTree.Visibility = panel == 4 ? Visibility.Visible : Visibility.Collapsed;
        _watchPanel.Visibility = panel == 5 ? Visibility.Visible : Visibility.Collapsed;
        _stackList.Visibility = panel == 6 ? Visibility.Visible : Visibility.Collapsed;
        _breaksPanel.Visibility = panel == 7 ? Visibility.Visible : Visibility.Collapsed;
        _periphTree.Visibility = panel == 8 ? Visibility.Visible : Visibility.Collapsed;
        if (panel == 7) RefreshBreakpointList();
        if (panel == 8 && _periphTree.RootNodes.Count == 0) BuildPeripheralTree();
    }

    // ---- Acciones (teclas y barra) ----

    /// <summary>Una acción del grupo Depurar (la ventana la manda con la pestaña Código delante).</summary>
    public void DebugAction(string id)
    {
        if (IsPython(_current) && _debug is null && id is "debug.start" or "debug.toggleBreakpoint" or "debug.stepOver" or "debug.stepInto" or "debug.stepOut" or "debug.runToCursor" or "debug.pause")
        {
            // MicroPython del ESP32 no trae sys.settrace: no hay puntos de parada por línea (diseno-micros-fisica.md, Resultado de F7). F5 ejecuta el archivo.
            if (id == "debug.start") UiRun(RunOpenFileAsync());
            else _services?.Shell.Hint("MicroPython en el ESP32 no se puede depurar por líneas (el firmware no trae sys.settrace): F5 ejecuta el archivo abierto y el REPL deja probar a mano.");
            return;
        }

        var d = _debug?.Debugger;
        bool stopped = d?.State == DebugState.Stopped;
        switch (id)
        {
            case "debug.start" when _debug is null: UiRun(StartDebugAsync()); break;
            case "debug.start" when stopped: Resume(d!.ContinueAsync()); break;
            case "debug.pause" when d?.State == DebugState.Running:
                if (!_debug!.Pause()) UiRun(d.InterruptAsync());
                break;
            case "debug.stop" when _debug is not null: UiRun(StopDebugAsync()); break;
            case "debug.restart" when _debug is not null: UiRun(RestartDebugAsync()); break;
            case "debug.stepOver" when stopped: Resume(d!.StepOverAsync()); break;
            case "debug.stepInto" when stopped: Resume(d!.StepIntoAsync()); break;
            case "debug.stepOut" when stopped: Resume(d!.StepOutAsync()); break;
            case "debug.runToCursor" when stopped && _editor.File is { } f:
                Resume(d!.RunToAsync(f.Path, f.Document.LineOf(f.Editing.Selections[0].Active) + 1));
                break;
            case "debug.toggleBreakpoint" when _editor.File is { } file:
                int line = file.Document.LineOf(file.Editing.Selections[0].Active);
                if (!file.Breakpoints.Remove(line)) file.Breakpoints.Add(line);
                _editor.Invalidate();
                UiRun(BreakpointToggledAsync(line));
                break;
            case "debug.start" or "debug.pause" or "debug.stepOver" or "debug.stepInto" or "debug.stepOut" or "debug.runToCursor":
                _services?.Shell.Hint(_debug is null ? "Sin depurar: F5 (o «Depurar») compila, carga y empieza." : "El micro está corriendo: F6 lo pausa.");
                break;
        }
    }

    /// <summary>Pone un punto de parada en una línea (0 = la primera) de un archivo del sketch, con condición y veces a saltar.</summary>
    public bool SetBreakpoint(string fileName, int line, string? condition = null, int ignoreCount = 0)
    {
        if (_current?.Files.FirstOrDefault(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase)) is not { } f) return false;
        f.Breakpoints.Add(line);
        _bpOptions[(f.Path, line)] = (condition, ignoreCount);
        _editor.Invalidate();
        RefreshBreakpointList();
        return true;
    }

    private void Resume(Task task)
    {
        _debug?.Resuming();
        _editor.ExecutionLine = null;
        UiRun(task);
    }

    private async Task StartDebugAsync()
    {
        if (_current is not { } c || StartDebugging is not { } start || _debugStarting) return;
        if (IsPython(c))
        {
            DebugAction("debug.start");
            return;
        }

        _debugStarting = true;
        UpdateDebugBar();
        try
        {
            if (!await SaveFilesAsync(c)) return;
            _debug = await start(c.Reference, _optimizeDebug.IsChecked == true);
            if (_debug is null) return;
            FillPinBox(_debug.Family);
            BuildPeripheralTree();   // el mapa de la familia del micro (ESP32, 328P o 2560)
            _debug.Debugger.Changed += () => DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(OnDebugChanged));
            _gdbBreaks.Clear();
            _lastBreakError = null;
            // Los puntos de parada del margen de todos los archivos del sketch, con su condición y su contador.
            foreach (var file in c.Files)
                foreach (int line in file.Breakpoints)
                    await InsertBreakpointAsync(file.Path, line);
            _services?.Shell.Refresh($"Depurando {c.Reference}: {_gdbBreaks.Count} puntos de parada. F5 sigue, F10 y F11 avanzan, Mayús+F5 detiene." + (_lastBreakError is { } why ? " " + why : ""));
            Resume(_debug.Debugger.ContinueAsync());
        }
        finally
        {
            _debugStarting = false;
            UpdateDebugBar();
        }
    }

    private async Task StopDebugAsync()
    {
        if (_debug is not { } d) return;
        _debug = null;
        _editor.ExecutionLine = null;
        _gdbBreaks.Clear();
        await d.StopAsync();
        UpdateDebugBar();
        _services?.Shell.Refresh("Depuración detenida: el micro sigue corriendo sin el depurador.");
    }

    private async Task RestartDebugAsync()
    {
        await StopDebugAsync();
        await StartDebugAsync();
    }

    private string? _lastBreakError;

    private async Task InsertBreakpointAsync(string file, int line)
    {
        if (_debug?.Debugger is not { } d) return;
        var (condition, ignore) = _bpOptions.GetValueOrDefault((file, line));
        try
        {
            var bp = await d.AddBreakpointAsync(file, line + 1, condition, ignore);
            _gdbBreaks[(file, line)] = bp.Id;
        }
        catch (MiException e)
        {
            _lastBreakError = $"No se pudo poner el punto de parada en {Path.GetFileName(file)}:{line + 1}: {e.Message}";
            _services?.Shell.Hint(_lastBreakError);
        }
    }

    private async Task BreakpointToggledAsync(int line)
    {
        if (_editor.File is not { } f) return;
        RefreshBreakpointList();
        if (_debug is null) return;
        if (f.Breakpoints.Contains(line)) await InsertBreakpointAsync(f.Path, line);
        else if (_gdbBreaks.Remove((f.Path, line), out int id)) await _debug.Debugger.RemoveBreakpointAsync(id);
        RefreshBreakpointList();
    }

    /// <summary>Clic derecho en el margen: condición, veces a saltar o quitar (como VS Code).</summary>
    private void ShowBreakpointMenu(int line, Windows.Foundation.Point at)
    {
        if (_editor.File is not { } f) return;
        var menu = new MenuFlyout();
        bool has = f.Breakpoints.Contains(line);
        var add = new MenuFlyoutItem { Text = has ? "Quitar el punto de parada" : "Poner un punto de parada" };
        add.Click += (_, _) => { if (!f.Breakpoints.Remove(line)) f.Breakpoints.Add(line); _editor.Invalidate(); UiRun(BreakpointToggledAsync(line)); };
        var cond = new MenuFlyoutItem { Text = "Condición…" };
        cond.Click += (_, _) => AskBreakpointOption(f, line, condition: true);
        var count = new MenuFlyoutItem { Text = "Saltar las primeras veces…" };
        count.Click += (_, _) => AskBreakpointOption(f, line, condition: false);
        menu.Items.Add(add);
        menu.Items.Add(cond);
        menu.Items.Add(count);
        menu.ShowAt(_editor, new FlyoutShowOptions { Position = at });
    }

    private void AskBreakpointOption(CodeFile f, int line, bool condition)
    {
        var (cond, ignore) = _bpOptions.GetValueOrDefault((f.Path, line));
        var box = new TextBox
        {
            Text = condition ? cond ?? "" : ignore.ToString(CultureInfo.InvariantCulture),
            PlaceholderText = condition ? "Expresión de C: dt_previo > 0, n_marcas == 3…" : "Cuántas veces pasa antes de parar",
            MinWidth = 320,
        };
        AutomationName(box, condition ? "Condición del punto de parada" : "Veces a saltar");
        var flyout = new Flyout { Content = box };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            flyout.Hide();
            if (condition) cond = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
            else ignore = int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
            _bpOptions[(f.Path, line)] = (cond, ignore);
            if (f.Breakpoints.Add(line)) _editor.Invalidate();
            UiRun(ReplaceBreakpointAsync(f.Path, line));
        };
        flyout.ShowAt(_editor);
    }

    private async Task ReplaceBreakpointAsync(string file, int line)
    {
        if (_debug is not null)
        {
            if (_gdbBreaks.Remove((file, line), out int id)) await _debug.Debugger.RemoveBreakpointAsync(id);
            await InsertBreakpointAsync(file, line);
        }
        RefreshBreakpointList();
    }

    /// <summary>Los pines de la lista con los nombres de la familia del micro (G0–G39 del ESP32, D0–D13 y A0–A5 del Uno…).</summary>
    private void FillPinBox(McuFamily family)
    {
        _pinBox.Items.Clear();
        for (int g = 0; g < family.PinCount; g++) if (family.IsBoundary(g)) _pinBox.Items.Add(new ComboBoxItem { Content = family.Label(g), Tag = g });
        _pinBox.PlaceholderText = family == McuFamily.Esp32 ? "GPIO" : "Pin";
    }

    private void AddPinBreakpoint()
    {
        if (_pinBox.SelectedItem is not ComboBoxItem { Tag: int gpio }) return;
        if (_debug is null)
        {
            _services?.Shell.Hint("Los puntos de parada por pin van con la depuración en marcha: F5 la empieza.");
            return;
        }
        var bp = new PinBreakpoint(gpio, _edgeBox.SelectedIndex != 1, _edgeBox.SelectedIndex != 0);
        _services?.Shell.Hint(_debug.AddPinBreakpoint(bp) ? $"Punto de parada: cuando {bp.Describe(_debug.Family)}." : "El micro no admite puntos de parada por pin.");
        RefreshBreakpointList();
    }

    // ---- Paradas ----

    private void OnDebugChanged()
    {
        UpdateDebugBar();
        if (_debug?.Debugger is not { } d) return;
        if (d.State == DebugState.Exited)
        {
            UiRun(StopDebugAsync());
            return;
        }
        if (d.State != DebugState.Stopped || d.LastStop is not { } stop) return;
        if (stop.File is { } file && stop.Line is { } line && _current?.Folder is { } folder
            && Path.GetFullPath(file).StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
        {
            OpenAt(file, new TextPosition(line - 1, 0));
            _editor.ExecutionLine = line - 1;
        }
        else _editor.ExecutionLine = null;
        UiRun(RefreshDebugPanelsAsync());
    }

    private void UpdateDebugBar()
    {
        var d = _debug?.Debugger;
        bool on = _debug is not null;
        _debugBar.Visibility = on || _debugStarting ? Visibility.Visible : Visibility.Collapsed;
        _debugButton.IsEnabled = !_debugStarting && !on && _current?.Firmware is not null;
        bool stopped = d?.State == DebugState.Stopped, running = d?.State == DebugState.Running;
        foreach (var (id, b) in _debugButtons)
            b.IsEnabled = id switch
            {
                "debug.pause" => running,
                "debug.stop" or "debug.restart" => on,
                _ => stopped,
            };
        _debugStatus.Text = _debugStarting ? "Compilando y conectando el depurador…"
            : d is null ? ""
            : running ? $"{_debug!.Reference} corriendo"
            : stopped ? StopText(d.LastStop) : "";
    }

    /// <summary>«Parado en isrViento (estacion_meteo.ino:101): punto de parada 1 · t = 0,693 109 s, el mundo quieto».</summary>
    private string StopText(DebugStop? stop)
    {
        string text = stop?.Describe() ?? "Parado";
        if (stop is { Reason: "signal-received" } && _debug is { } s)
            text = text[..text.LastIndexOf(": ", StringComparison.Ordinal)] + ": " + (s.PauseRequested ? "pausa" : s.PinBreakpoints.Count > 0 ? "punto de parada por pin" : "pausa");   // solo el porqué: la función puede llamarse «pausar…»
        if (_services?.Session.Live.Halt is { } h) text += $" · t = {h.Seconds.ToString("0.000000", Unicomp.Core.Mechanics.SpanishNumbers.Culture)} s, el mundo quieto";
        return text;
    }

    private async Task RefreshDebugPanelsAsync()
    {
        // Una parada que llega mientras se rellenan los paneles (F10 seguido) los vuelve a rellenar al acabar, no se pierde.
        if (_debug?.Debugger is not { } d || Interlocked.Exchange(ref _refreshing, 1) != 0) { Interlocked.CompareExchange(ref _refreshing, 2, 1); return; }
        try
        {
            await d.ReleaseVarsAsync();
            int thread = d.LastStop?.ThreadId ?? 1;
            // Variables: locales del marco 0 y globales del sketch.
            _varsTree.RootNodes.Clear();
            var locals = new TreeViewNode { Content = "Locales", IsExpanded = true };
            foreach (var v in await d.LocalsAsync(thread, 0)) locals.Children.Add(VariableNode(v));
            _varsTree.RootNodes.Add(locals);
            var globals = new TreeViewNode { Content = "Globales del sketch", IsExpanded = true };
            if (_current?.Folder is { } folder)
                foreach (var v in await SketchGlobalsAsync(d, folder)) globals.Children.Add(VariableNode(v));
            _varsTree.RootNodes.Add(globals);
            await RefreshWatchesAsync();
            await RefreshStackAsync(d);
            RefreshBreakpointList();
            foreach (var node in _periphTree.RootNodes.Where(n => n.IsExpanded).ToList()) await FillPeripheralAsync(node);
            UpdateDebugBar();
        }
        catch (MiException e)
        {
            _services?.Shell.Hint("Depurador: " + e.Message);
        }
        catch (ObjectDisposedException)
        {
            // Detener cerró gdb mientras se rellenaban los paneles (la pila de FreeRTOS tarda): ya no hay nada que enseñar.
        }
        finally
        {
            if (Interlocked.Exchange(ref _refreshing, 0) == 2 && d.State == DebugState.Stopped) UiRun(RefreshDebugPanelsAsync());
        }
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _globalNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Las variables globales de los archivos del sketch (las de su carpeta), una vez por sesión; su valor, en cada parada.</summary>
    private async Task<IReadOnlyList<DebugVariable>> SketchGlobalsAsync(McuDebugger d, string folder)
    {
        if (!_globalNames.TryGetValue(folder, out var names))
        {
            names = await d.GlobalsInAsync(folder);
            _globalNames[folder] = names;
        }
        var list = new List<DebugVariable>();
        foreach (string name in names)
        {
            string? value = await d.EvaluateAsync(name);
            list.Add(new DebugVariable(name, null, value, null, 0, name));
        }
        return list;
    }

    private async Task RefreshWatchesAsync()
    {
        _watchTree.RootNodes.Clear();
        foreach (string expr in _watches)
        {
            var v = _debug?.Debugger is { State: DebugState.Stopped } d ? await d.WatchAsync(expr) : new DebugVariable(expr, null, "(sin parar)", null, 0, expr);
            _watchTree.RootNodes.Add(VariableNode(v));
        }
    }

    private static TreeViewNode VariableNode(DebugVariable v) => new TreeViewNode()
    {
        Content = $"{v.Name} = {v.Value ?? "{…}"}" + (v.Type is { } t ? $"   ({t})" : ""),
        HasUnrealizedChildren = v.Children > 0 && v.VarObject is not null,
        // El objeto de gdb para desplegarla va en el nombre del nodo; TreeViewNode no tiene Tag.
    }.WithVarObject(v.VarObject);

    private async Task ExpandAsync(TreeViewNode node)
    {
        if (!node.HasUnrealizedChildren || _debug?.Debugger is not { } d || VarObjectOf(node) is not { } varObject) return;
        node.HasUnrealizedChildren = false;
        foreach (var child in await d.ChildrenAsync(varObject)) node.Children.Add(VariableNode(child));
    }

    private async Task RefreshStackAsync(McuDebugger d)
    {
        _stackList.Items.Clear();
        foreach (var t in await d.ThreadsAsync())
        {
            _stackList.Items.Add(Header($"{t.Name}{(t.Current ? " — la que paró" : "")}"));
            foreach (var f in await d.FramesAsync(t.Id, 24)) _stackList.Items.Add(FrameRow(f, indent: 16));
        }
        _stackList.Items.Add(Header("Tareas de FreeRTOS"));
        foreach (var task in await FreeRtosTasks.ReadAsync(d))
        {
            string state = task.State switch
            {
                RtosTaskState.Running => $"corriendo en la CPU {task.RunningOnCpu}",
                RtosTaskState.Ready => "lista",
                RtosTaskState.Blocked => "bloqueada",
                RtosTaskState.Suspended => "suspendida",
                _ => "borrada",
            };
            string stack = task.StackFree is { } free && task.StackBytes is { } size ? $", pila libre {free} de {size} B" : "";
            string core = task.Core is { } c ? $", núcleo {c}" : "";
            var row = FrameRow(task.Where ?? new DebugFrame(0, 0, null, null, null), indent: 16);
            row.Text = $"{task.Name}: {state}, prioridad {task.Priority}{core}{stack}" + (task.Where is { } w ? $" — en {w.Describe()}" : "");
            _stackList.Items.Add(row);
        }
    }

    private static TextBlock Header(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };

    private static TextBlock FrameRow(DebugFrame f, double indent) =>
        new TextBlock { Text = $"#{f.Level} {f.Describe()}", Tag = f, Margin = new Thickness(indent, 0, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas") };

    private void RefreshBreakpointList()
    {
        _breaksList.Items.Clear();
        if (_current is not { } c) return;
        foreach (var f in c.Files)
            foreach (int line in f.Breakpoints)
            {
                var (cond, ignore) = _bpOptions.GetValueOrDefault((f.Path, line));
                int hits = _gdbBreaks.TryGetValue((f.Path, line), out int id) ? _debug?.Debugger.Breakpoints.FirstOrDefault(b => b.Id == id)?.Hits ?? 0 : 0;
                string extra = (cond is { } k ? $" si {k}" : "") + (ignore > 0 ? $", tras saltar {ignore}" : "") + (_debug is not null ? $" · {hits} veces" : "");
                _breaksList.Items.Add(new TextBlock { Text = $"{f.Name}:{line + 1}{extra}" });
            }
        foreach (var p in _debug?.PinBreakpoints ?? [])
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = $"Pin: cuando {p.Describe(_debug?.Family)}", VerticalAlignment = VerticalAlignment.Center });
            var remove = new Button { Content = "Quitar", Padding = new Thickness(6, 1, 6, 1) };
            remove.Click += (_, _) => { _debug?.RemovePinBreakpoint(p.Gpio); RefreshBreakpointList(); };
            row.Children.Add(remove);
            _breaksList.Items.Add(row);
        }
    }

    // ---- Periféricos ----

    private void BuildPeripheralTree()
    {
        _periphTree.RootNodes.Clear();
        foreach (var p in PeripheralMap.For(_debug?.Family ?? McuFamily.Esp32).Peripherals)
            _periphTree.RootNodes.Add(new TreeViewNode { Content = $"{p.Title}  ({p.Base})", HasUnrealizedChildren = true }.WithVarObject("periph:" + p.Name));
    }

    private async Task ExpandPeripheralAsync(TreeViewNode node)
    {
        if (!node.HasUnrealizedChildren) return;
        node.HasUnrealizedChildren = false;
        await FillPeripheralAsync(node);
    }

    /// <summary>Lee los registros legibles del periférico (en tramos contiguos) y pone cada uno con sus campos.</summary>
    private async Task FillPeripheralAsync(TreeViewNode node)
    {
        if (VarObjectOf(node) is not { } key || !key.StartsWith("periph:", StringComparison.Ordinal)) return;
        if (PeripheralMap.For(_debug?.Family ?? McuFamily.Esp32).Peripherals.FirstOrDefault(x => x.Name == key[7..]) is not { } p) return;
        node.Children.Clear();
        if (_debug?.Debugger is not { State: DebugState.Stopped } d)
        {
            node.Children.Add(new TreeViewNode { Content = "Se lee con el micro parado (un punto de parada o F6)." });
            return;
        }
        var read = new List<(uint, byte[])>();
        foreach (var (address, bytes) in PeripheralMap.ReadRanges(p))
            if (await d.ReadMemoryAsync(address, bytes) is { } data) read.Add((address, data));
        var values = PeripheralMap.Values(p, read);
        foreach (var r in p.Registers)
        {
            if (!r.Readable) { node.Children.Add(new TreeViewNode { Content = $"{r.Name}  {r.Address}  (no se lee: leerlo tiene efectos, vacía la FIFO o el dato recibido)" }); continue; }
            if (!values.TryGetValue(r.Addr, out uint v)) continue;
            var reg = new TreeViewNode { Content = $"{r.Name} = 0x{v.ToString("X" + (2 * r.Bytes), CultureInfo.InvariantCulture)}  ({r.Address})" };
            foreach (var (field, value) in PeripheralMap.Decode(r, v))
                reg.Children.Add(new TreeViewNode { Content = $"{field.Name} [{field.Lsb + field.Width - 1}:{field.Lsb}] = {value} (0x{value:X}){(field.Description.Length > 0 ? " — " + field.Description : "")}" });
            node.Children.Add(reg);
        }
    }

    private static string? VarObjectOf(TreeViewNode node) => s_varObjects.TryGetValue(node, out string? v) ? v : null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TreeViewNode, string> s_varObjects = new();

    internal static void SetVarObject(TreeViewNode node, string? varObject)
    {
        if (varObject is not null) s_varObjects.AddOrUpdate(node, varObject);
    }
}

internal static class TreeViewNodeExtensions
{
    /// <summary>Guarda junto al nodo el objeto de gdb (o la clave del periférico) que lo despliega.</summary>
    public static TreeViewNode WithVarObject(this TreeViewNode node, string? varObject)
    {
        CodeView.SetVarObject(node, varObject);
        return node;
    }
}
