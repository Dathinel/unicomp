using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Services.Micros;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Circuit;
using Unicomp.Core.Code;
using Unicomp.Core.Progress;
using Windows.System;

namespace Unicomp.App.Views.Code;

/// <summary>
/// La pestaña Código (diseno-micros-fisica.md §3.1 y §3.3, ronda F2.4): un proyecto por micro del montaje (dentro del
/// <c>.unicomp</c> o enlazado a una carpeta), sus archivos en pestañas, la placa, compilar con arduino-cli y sus diagnósticos
/// subrayados en su línea del <c>.ino</c>, el tamaño contra lo que cabe en la placa, la lista de problemas, la salida y la barra
/// de buscar y reemplazar.
/// </summary>
internal sealed partial class CodeView : UserControl, IEditorView
{
    private sealed class MicroState
    {
        public required string Reference;
        public string? Firmware;
        public string? Folder;
        public readonly List<CodeFile> Files = [];
        public int Active;
        public CompileReport? Report;
        public string Log = "";

        /// <summary>Problemas del proyecto que no son de un archivo (versiones de <c>sketch.yaml</c> que no coinciden).</summary>
        public List<CodeDiagnostic> Extra = [];
    }

    private static IReadOnlyList<BoardInfo>? _installedBoards;
    private readonly Dictionary<string, MicroState> _micros = new(StringComparer.Ordinal);
    private EditorServices? _services;
    private object? _views;
    private string _workRoot = "";
    private MicroState? _current;
    private bool _syncing;
    private bool _busy;
    private string? _signature;

    private readonly ComboBox _microBox = new() { MinWidth = 170, PlaceholderText = "Micro" };
    private readonly TextBlock _projectText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
    private readonly Button _projectButton = new() { Content = "Proyecto" };
    private readonly ComboBox _boardBox = new() { MinWidth = 210, IsEditable = true, PlaceholderText = "Placa (FQBN)" };
    // Avisos del compilador: ninguno, como el Arduino IDE de serie (comparte además la caché con «Compilar y cargar» del banco).
    private int _warnings;
    private readonly Button _verifyButton = new() { Content = "Verificar" };
    private readonly Button _uploadButton = new() { Content = "Compilar y cargar" };
    private readonly ProgressRing _progress = new() { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly StackPanel _fileTabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly CodeEditor _editor = new();
    private readonly TextBlock _emptyText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _emptyActions = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(24, 0, 24, 24) };
    private readonly Grid _findBar = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(8, 4, 8, 4), ColumnSpacing = 6 };
    private readonly TextBox _findBox = new() { PlaceholderText = "Buscar", MinWidth = 220 };
    private readonly TextBox _replaceBox = new() { PlaceholderText = "Reemplazar por", MinWidth = 220 };
    private readonly ToggleButton _caseToggle = new() { Content = "Aa" };
    private readonly ToggleButton _wordToggle = new() { Content = "Palabra" };
    private readonly ToggleButton _regexToggle = new() { Content = ".*" };
    private readonly TextBlock _findCount = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
    private readonly StackPanel _replaceRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly ListView _problems = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
    private readonly TextBox _output = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly RadioButton _problemsTab = new() { Content = "Problemas", GroupName = "codigo-abajo", IsChecked = true };
    private readonly RadioButton _outputTab = new() { Content = "Salida", GroupName = "codigo-abajo" };
    private readonly ProgressBar _programBar = new() { Width = 110, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _dataBar = new() { Width = 110, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sizeText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _statusText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _editorHost = new();
    private readonly StackPanel _empty = new() { Visibility = Visibility.Collapsed };
    private readonly List<(string File, int Line, int Column, string Text)> _projectResults = [];

    public CodeView()
    {
        Build();
    }

    /// <summary>El editor (para la autoprueba y para enchufar el LSP de F2.3).</summary>
    public CodeEditor Editor => _editor;

    /// <summary>La ventana: los diálogos de archivo y el IME la necesitan.</summary>
    public nint WindowHandle { get; set; }

    /// <summary>Los micros emulados de la ventana: la caché de compilación y cargar la imagen.</summary>
    public MicroBench? Bench { get; set; }

    /// <summary>«Compilar y cargar»: la ventana carga lo compilado en el micro y simula (Ctrl+R).</summary>
    public Func<string, IOperationReporter, Task<bool>>? LoadAndRun { get; set; }

    /// <summary>El último informe de compilación del micro que se ve (la autoprueba lo lee).</summary>
    public CompileReport? LastReport => _current?.Report;

    /// <summary>El micro que se ve.</summary>
    public string? CurrentMicro => _current?.Reference;

    /// <summary>Hay compilación en marcha.</summary>
    public bool Busy => _busy;

    public void Attach(EditorServices services)
    {
        _services = services;
        _editor.WindowHandle = () => WindowHandle;
        _editor.Formatter = FormatAsync;
        Refresh();
    }

    // ---- Construcción ----

    private void Build()
    {
        // Como el Arduino IDE: primero Verificar y Compilar y cargar, después qué micro y qué placa; el resto en Proyecto.
        var toolbar = new Grid { Padding = new Thickness(8, 6, 8, 6), ColumnSpacing = 8 };
        UIElement[] items = [_verifyButton, _uploadButton, _debugButton, _progress, _microBox, _boardBox, _projectButton];
        for (int i = 0; i < items.Length; i++)
        {
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn((FrameworkElement)items[i], i);
            toolbar.Children.Add(items[i]);
        }

        _boardBox.MaxWidth = 340;
        _boardBox.HorizontalAlignment = HorizontalAlignment.Left;
        _microBox.MinWidth = 140;
        ToolTipService.SetToolTip(_verifyButton, "Compila con arduino-cli y marca los errores en su línea (sin cargar)");
        ToolTipService.SetToolTip(_uploadButton, "Compila, carga el programa en el micro emulado y simula (Ctrl+R)");
        ToolTipService.SetToolTip(_boardBox, "La placa con que compila arduino-cli (FQBN); el micro emulado es un ESP32 clásico");
        _microBox.SelectionChanged += (_, _) => { if (!_syncing && _microBox.SelectedItem is string s) Select(s.Split(' ')[0]); };
        _boardBox.SelectionChanged += (_, _) => { if (!_syncing) SetBoard(_boardBox.SelectedItem as string); };
        _boardBox.TextSubmitted += (_, e) => { e.Handled = true; SetBoard(e.Text); };
        _boardBox.DropDownOpened += async (_, _) => await LoadBoardsAsync();
        _verifyButton.Click += (_, _) => UiRun(CompileAsync(load: false));
        _uploadButton.Click += (_, _) => UiRun(CompileAsync(load: true));
        _projectButton.Click += (_, _) => ShowProjectMenu();
        AutomationName(_microBox, "Micro del montaje");
        AutomationName(_boardBox, "Placa");
        var tabsRow = new Grid { Padding = new Thickness(8, 0, 8, 0) };
        tabsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tabsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _projectText.Foreground = ThemeResources.Brush("TextMutedBrush");
        _projectText.Margin = new Thickness(8, 0, 8, 0);
        _projectText.MaxWidth = 360;
        Grid.SetColumn(_projectText, 1);
        tabsRow.Children.Add(_projectText);
        tabsRow.Children.Add(new ScrollViewer { Content = _fileTabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var newFile = new Button { Content = "+", Padding = new Thickness(10, 2, 10, 2) };
        ToolTipService.SetToolTip(newFile, "Archivo nuevo del sketch (.h, .cpp…)");
        AutomationName(newFile, "Archivo nuevo");
        newFile.Click += (_, _) => UiRun(NewFileAsync());
        Grid.SetColumn(newFile, 2);
        tabsRow.Children.Add(newFile);

        BuildFindBar();

        _empty.Children.Add(_emptyText);
        _empty.Children.Add(_emptyActions);
        _editorHost.Children.Add(_editor);
        _editorHost.Children.Add(_empty);

        var bottomTabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(8, 2, 8, 2) };
        bottomTabs.Children.Add(_problemsTab);
        bottomTabs.Children.Add(_outputTab);
        _problemsTab.Checked += (_, _) => ShowBottom(problems: true);
        _outputTab.Checked += (_, _) => ShowBottom(problems: false);
        _problems.ItemClick += (_, e) => OpenProblem(e.ClickedItem as FrameworkElement);
        AutomationName(_problems, "Problemas");
        AutomationName(_output, "Salida de la compilación");
        var bottom = new Grid { Height = 190, BorderBrush = ThemeResources.Brush("StrokeBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        bottom.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bottom.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        bottom.Children.Add(bottomTabs);
        Grid.SetRow(_problems, 1);
        Grid.SetRow(_output, 1);
        _output.Visibility = Visibility.Collapsed;
        bottom.Children.Add(_problems);
        bottom.Children.Add(_output);
        BuildSerial(bottomTabs, bottom);
        var debugHost = new Grid();
        BuildDebug(debugHost, bottomTabs, bottom);

        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(8, 3, 8, 3), Background = ThemeResources.Brush("BarBrush") };
        status.Children.Add(_statusText);
        status.Children.Add(new TextBlock { Text = "Programa", VerticalAlignment = VerticalAlignment.Center });
        status.Children.Add(_programBar);
        status.Children.Add(new TextBlock { Text = "Globales", VerticalAlignment = VerticalAlignment.Center });
        status.Children.Add(_dataBar);
        status.Children.Add(_sizeText);
        status.Children.Add(_languageText);
        AutomationName(_programBar, "Memoria de programa usada");
        AutomationName(_dataBar, "Memoria de las variables globales usada");

        var root = new Grid { Background = ThemeResources.Brush("PanelBrush") };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = h });
        root.Children.Add(toolbar);
        Grid.SetRow(debugHost, 1);
        root.Children.Add(debugHost);
        Grid.SetRow(tabsRow, 2);
        root.Children.Add(tabsRow);
        Grid.SetRow(_editorHost, 3);
        root.Children.Add(_editorHost);
        Grid.SetRow(_findBar, 4);
        root.Children.Add(_findBar);
        Grid.SetRow(bottom, 5);
        root.Children.Add(bottom);
        Grid.SetRow(status, 6);
        root.Children.Add(status);
        Content = root;

        _editor.CaretMoved += UpdateStatus;
        _editor.FindRequested += (replace, seed) => OpenFind(replace, seed);
        _editor.FindNextRequested += backward => FindNext(backward);
        _editor.NavigateRequested += location => OpenAt(location.File, location.Start, location.End);
        _editor.EditsRequested += ApplyEditsElsewhere;
        BuildLanguage();
    }

    private static void AutomationName(DependencyObject element, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private static void UiRun(Task task) => Rodaje.App.Services.Crashes.UiTask.Run(task);

    private void ShowBottom(bool problems) => ShowBottomPanel(problems ? 0 : 1);

    // ---- Micros y proyectos ----

    /// <summary>Al cambiar el montaje (abrir, deshacer, poner un micro): los micros, su programa y la placa elegida.</summary>
    public void Refresh()
    {
        if (_services is not { } s) return;
        var session = s.Session;
        EnsureMontaje();
        var micros = MicroBench.Micros(session.Views.Circuit, session.Views.Catalog);
        // La ventana refresca a menudo (la simulación, la barra de estado): solo se rehace si cambió algo de los micros.
        string signature = string.Join('|', micros.Select(m => $"{m.Reference}={m.Firmware}@{m.Fqbn}"));
        if (signature == _signature) return;
        _signature = signature;
        _syncing = true;
        try
        {
            _microBox.Items.Clear();
            foreach (var m in micros) _microBox.Items.Add($"{m.Reference} · {session.Views.Catalog.Get(m.DefinitionId).Name}");
            foreach (string gone in _micros.Keys.Where(k => micros.All(m => m.Reference != k)).ToList()) _micros.Remove(gone);
            foreach (var m in micros)
            {
                if (_micros.TryGetValue(m.Reference, out var state) && state.Firmware != m.Firmware)
                {
                    // Cambió el programa del micro (deshacer, «Programa…» en el banco): se vuelve a abrir.
                    SaveFiles(state);
                    _micros.Remove(m.Reference);
                }
            }

            string? target = _current?.Reference is { } r && micros.Any(m => m.Reference == r) ? r : (micros.Count > 0 ? micros[0].Reference : null);
            _microBox.SelectedIndex = target is null ? -1 : micros.ToList().FindIndex(m => m.Reference == target);
            if (target is null)
            {
                _current = null;
                ShowEmpty("El montaje no tiene ningún micro. Pon un micro (un ESP32, una placa Uno, Nano o Mega, o una Pico) desde el catálogo para escribir su programa.", []);
                return;
            }
        }
        finally
        {
            _syncing = false;
        }

        Select(_microBox.SelectedItem is string sel ? sel.Split(' ')[0] : micros[0].Reference);
    }

    /// <summary>Otro montaje (abrir, nuevo): lo abierto era del anterior y su carpeta de trabajo también.</summary>
    private void EnsureMontaje()
    {
        if (_services is not { } s || ReferenceEquals(_views, s.Session.Views)) return;
        _views = s.Session.Views;
        StopLanguage();
        _micros.Clear();
        _current = null;
        _signature = null;
        _workRoot = Path.Combine(Path.GetTempPath(), "Unicomp", "codigo", Guid.NewGuid().ToString("N")[..12]);
        _editor.Show(null);
    }

    /// <summary>
    /// La línea del cursor como ancla de comentario (§8.2): la entrada del archivo dentro del montaje (<c>codigo/…</c>), su número
    /// (desde 1) y su texto, que reubica el comentario si el archivo cambia. Null si el programa no va dentro del montaje.
    /// </summary>
    public (string Entry, int Line, string Text)? CurrentLine()
    {
        if (_current is not { Firmware: { } firmware, Folder: { } folder } || !CodeWorkspace.IsEmbedded(firmware) || _editor.File is not { } file
            || file.Editing.Selections.Count == 0) return null;
        string relative = Path.GetRelativePath(folder, file.Path).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal)) return null;
        int line = file.Document.LineOf(file.Editing.Selections[0].Active);
        return (firmware.TrimEnd('/') + "/" + relative, line + 1, file.Document.GetLine(line));
    }

    /// <summary>Las chinchetas de un archivo (entrada <c>codigo/…</c> y su texto de ahora): línea desde 1 y color del autor.</summary>
    public Func<string, string, IReadOnlyList<(int Line, string Color, int Threads, string ThreadId)>>? CommentPins { get; set; }

    /// <summary>Chinchetas pintadas en el margen del archivo abierto (la autoprueba lo mira).</summary>
    public int CommentPinsShown => _editor.CommentLines.Count;

    /// <summary>Pone al día las chinchetas del margen del archivo que se ve (solo si va dentro del montaje).</summary>
    public void RefreshCommentPins()
    {
        Dictionary<int, uint> lines = [];
        if (_current is { Firmware: { } firmware, Folder: { } folder } && CodeWorkspace.IsEmbedded(firmware) && _editor.File is { } file && CommentPins is { } pins)
        {
            string relative = Path.GetRelativePath(folder, file.Path).Replace('\\', '/');
            if (!relative.StartsWith("..", StringComparison.Ordinal))
                foreach (var pin in pins(firmware.TrimEnd('/') + "/" + relative, file.Document.Text))
                    lines[pin.Line - 1] = 0xFF000000u | (uint.TryParse(pin.Color.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb) ? rgb & 0xFFFFFFu : 0x808080u);
        }
        if (lines.Count == _editor.CommentLines.Count && lines.All(l => _editor.CommentLines.TryGetValue(l.Key, out uint c) && c == l.Value)) return;
        _editor.CommentLines = lines;
        _editor.Invalidate();
    }

    /// <summary>El código del montaje cambió por fuera (restaurar una versión, E2): se suelta la carpeta de trabajo y se vuelve a sacar.</summary>
    public void Reopen()
    {
        _views = null;
        EnsureMontaje();
    }

    /// <summary>La carpeta de verdad del programa de un micro (la usan también los micros del banco para compilar).</summary>
    public string FolderOf(string firmware)
    {
        EnsureMontaje();
        return _services is { } s ? CodeProject.Folder(firmware, _workRoot, s.Session.Code) : ArduinoCli.SketchFolder(firmware);
    }

    private ComponentInstance? Micro(string reference) =>
        _services?.Session.Views.Circuit.Components.FirstOrDefault(c => c.Reference == reference);

    /// <summary>Enseña el proyecto de un micro: abre su .ino principal (y sus otros archivos) la primera vez.</summary>
    public void Select(string reference)
    {
        if (_services is not { } s || Micro(reference) is not { } micro) return;
        if (!_micros.TryGetValue(reference, out var state))
        {
            state = new MicroState { Reference = reference, Firmware = micro.Firmware };
            _micros[reference] = state;
            if (micro.Firmware is { } fw)
            {
                try
                {
                    state.Folder = CodeProject.Folder(fw, _workRoot, s.Session.Code);
                    foreach (string path in SketchFiles.CodeFiles(state.Folder)) state.Files.Add(Watch(CodeFile.Load(path), state));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    state.Files.Clear();
                    s.Shell.Hint($"No se pudo abrir el programa de {reference}: {e.Message}");
                }
            }
        }

        _current = state;
        SyncToolbar(micro);
        if (state.Firmware is null)
        {
            ShowEmpty($"{reference} todavía no tiene programa. Créalo dentro del montaje (viaja con el .unicomp) o enlaza la carpeta de un sketch que ya tengas (por ejemplo la del Arduino IDE).", [
                ("Programa nuevo", () => NewEmbedded(reference)),
                ("Abrir carpeta de sketch…", () => LinkFolder(reference)),
            ]);
            return;
        }

        if (state.Files.Count == 0)
        {
            ShowEmpty($"No encuentro el programa de {reference} en «{state.Firmware}». Enlaza su carpeta otra vez.", [("Abrir carpeta de sketch…", () => LinkFolder(reference))]);
            return;
        }

        HideEmpty();
        ShowFile(Math.Clamp(state.Active, 0, state.Files.Count - 1));
        if (IsPython(state)) EnsurePythonLanguage(state);
        else EnsureLanguage(state, MicroBench.Fqbn(micro, s.Session.Views.Catalog.Get(micro.DefinitionId)));
        foreach (var f in state.Files) f.SetDiagnostics(BoardLint.Source, []);
        ShowReport(state);
        Lint();
        RefreshSerial(force: true);
    }

    private CodeFile Watch(CodeFile file, MicroState state)
    {
        file.Document.Changed += _ =>
        {
            RebuildTabs();
            if (ReferenceEquals(_current, state)) PlanLint();
            // Las chinchetas siguen a su línea mientras se escribe (se recolocan por el texto de alrededor).
            if (ReferenceEquals(_current, state) && ReferenceEquals(_editor.File, file)) RefreshCommentPins();
            // Un programa de dentro del montaje es parte del montaje: el editor lo lleva a su sitio y el montaje queda con cambios.
            if (state.Firmware is { } fw && CodeWorkspace.IsEmbedded(fw)) KeepEmbedded(state, file);
        };
        return file;
    }

    private void KeepEmbedded(MicroState state, CodeFile file)
    {
        if (_services is not { } s || state.Folder is null || state.Firmware is null) return;
        string relative = Path.GetRelativePath(state.Folder, file.Path).Replace('\\', '/');
        s.Session.Code.SetFile(state.Firmware, relative, file.Document.ToBytes());
    }

    private void SyncToolbar(ComponentInstance micro)
    {
        if (_services is not { } s) return;
        _syncing = true;
        try
        {
            _projectText.Text = micro.Firmware is { } fw ? CodeProject.Describe(fw) : "sin programa";
            ToolTipService.SetToolTip(_projectText, micro.Firmware ?? "");
            string fqbn = MicroBench.Fqbn(micro, s.Session.Views.Catalog.Get(micro.DefinitionId));
            _boardBox.Items.Clear();
            foreach (var (name, q) in CodeProject.DefaultBoards) _boardBox.Items.Add($"{q}  ·  {name}");
            if (_installedBoards is { } boards)
                foreach (var b in boards.Where(b => CodeProject.DefaultBoards.All(d => d.Fqbn != b.Fqbn))) _boardBox.Items.Add($"{b.Fqbn}  ·  {b.Name}");
            int index = -1;
            for (int i = 0; i < _boardBox.Items.Count; i++)
                if (((string)_boardBox.Items[i]).StartsWith(fqbn + " ", StringComparison.Ordinal)) index = i;
            _boardBox.SelectedIndex = index;
            if (index < 0) _boardBox.Text = fqbn;
            bool has = micro.Firmware is not null;
            _verifyButton.IsEnabled = has && !_busy;
            _uploadButton.IsEnabled = has && !_busy;
            SyncPythonToolbar();
        }
        finally
        {
            _syncing = false;
        }
    }

    private async Task LoadBoardsAsync()
    {
        if (_installedBoards is not null || Bench?.CliTool() is not { } cli) return;
        _installedBoards = await cli.ListBoardsAsync();
        if (_current is { } c && Micro(c.Reference) is { } m) SyncToolbar(m);
    }

    private void SetBoard(string? text)
    {
        if (_services is not { } s || _current is not { } c || Micro(c.Reference) is not { } micro || string.IsNullOrWhiteSpace(text)) return;
        string fqbn = text.Split("  ·  ")[0].Trim();
        if (fqbn.Count(ch => ch == ':') < 2)
        {
            s.Shell.Hint("La placa es un FQBN de arduino-cli: «paquete:arquitectura:placa», por ejemplo esp32:esp32:nodemcu-32s.");
            return;
        }

        string fallback = ArduinoCli.Fqbn(s.Session.Views.Catalog.Get(micro.DefinitionId));
        s.Session.SetFqbn(c.Reference, fqbn == fallback ? null : fqbn);
        s.Shell.Refresh(ArduinoCli.Emulable(fqbn)
            ? $"{c.Reference} se compila para {fqbn}."
            : $"{c.Reference} se compila para {fqbn}: se verifica, pero los micros emulados son el ESP32 clásico y el ATmega328P (Uno, Nano), así que no lo correrá.");
    }

    private void NewEmbedded(string reference)
    {
        if (_services is not { } s) return;
        string firmware = CodeProject.CreateEmbedded(s.Session.Code, reference);
        s.Session.SetFirmware(reference, firmware);
        s.Shell.Refresh($"Programa nuevo de {reference} dentro del montaje: se guarda con el .unicomp.");
        Refresh();
    }

    private void LinkFolder(string reference)
    {
        if (_services is not { } s) return;
        if (FileDialogs.Open(WindowHandle, $"Sketch de {reference} (el .ino de su carpeta)", ".ino", s.Settings.Current.LastExportFolder) is not { } ino) return;
        s.Session.SetFirmware(reference, ArduinoCli.SketchFolder(ino));
        s.Shell.Refresh($"{reference} usa el sketch de «{Path.GetDirectoryName(ino)}» (enlazado: se edita en su carpeta, sin copiarlo).");
        Refresh();
    }

    private void ShowProjectMenu()
    {
        if (_current is not { } c || _services is not { } s) return;
        var menu = new MenuFlyout();
        void Item(string text, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        bool embedded = CodeWorkspace.IsEmbedded(c.Firmware);
        Item("Programa nuevo dentro del montaje", () => NewEmbedded(c.Reference));
        Item("Abrir carpeta de sketch…", () => LinkFolder(c.Reference));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Meter el sketch en el montaje", () => EmbedCurrent(c), c.Folder is not null && !embedded);
        Item("Guardar el sketch en una carpeta…", () => ExtractCurrent(c), embedded);
        Item("Abrir la carpeta en el Explorador", () => { if (c.Folder is { } f) _ = Launcher.LaunchFolderPathAsync(f); }, c.Folder is not null);
        var warnings = new MenuFlyoutSubItem { Text = "Avisos del compilador" };
        string[] levels = ["Ninguno", "Por defecto", "Más", "Todos"];
        for (int i = 0; i < levels.Length; i++)
        {
            int level = i;
            var radio = new RadioMenuFlyoutItem { Text = levels[i], GroupName = "avisos", IsChecked = i == _warnings };
            radio.Click += (_, _) => _warnings = level;
            warnings.Items.Add(radio);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(warnings);
        AddManagerItems(menu, c);
        AddMicroPythonItems(menu, c);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Guardar todo", () => SaveAll(), c.Files.Any(f => f.Document.Modified));
        Item("Quitar el programa del micro", () =>
        {
            SaveFiles(c);
            s.Session.SetFirmware(c.Reference, null);
            Refresh();
        }, c.Firmware is not null);
        menu.ShowAt(_projectButton);
    }

    private void EmbedCurrent(MicroState c)
    {
        if (_services is not { } s || c.Folder is null) return;
        SaveFiles(c);
        string firmware = CodeProject.Embed(s.Session.Code, c.Reference, c.Folder);
        s.Session.SetFirmware(c.Reference, firmware);
        s.Shell.Refresh($"El sketch de {c.Reference} va ahora dentro del montaje; la carpeta «{c.Folder}» queda como estaba.");
        Refresh();
    }

    private void ExtractCurrent(MicroState c)
    {
        if (_services is not { } s || c.Firmware is null) return;
        SaveFiles(c);
        string name = c.Firmware.TrimEnd('/')[(c.Firmware.TrimEnd('/').LastIndexOf('/') + 1)..];
        if (FileDialogs.Save(WindowHandle, "Carpeta del sketch (se crea una con este nombre)", name, ".ino", s.Settings.Current.LastExportFolder, ("Sketch de Arduino", "*.ino")) is not { } path) return;
        try
        {
            string folder = CodeProject.Extract(s.Session.Code, c.Firmware, Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            s.Session.SetFirmware(c.Reference, folder);
            s.Session.Code.Remove(c.Firmware);
            s.Shell.Refresh($"El sketch de {c.Reference} está ahora en «{folder}» (enlazado).");
            Refresh();
        }
        catch (IOException e)
        {
            s.Shell.Hint(e.Message);
        }
    }

    private void ShowEmpty(string text, IReadOnlyList<(string Label, Action Action)> actions)
    {
        _editor.Show(null);
        _editor.Visibility = Visibility.Collapsed;
        _emptyText.Text = text;
        _emptyActions.Children.Clear();
        foreach (var (label, action) in actions)
        {
            var b = new Button { Content = label };
            b.Click += (_, _) => action();
            _emptyActions.Children.Add(b);
        }

        _empty.Visibility = Visibility.Visible;
        _fileTabs.Children.Clear();
        _verifyButton.IsEnabled = _uploadButton.IsEnabled = false;
        _problems.Items.Clear();
        UpdateSize(null);
        UpdateStatus();
    }

    private void HideEmpty()
    {
        _empty.Visibility = Visibility.Collapsed;
        _editor.Visibility = Visibility.Visible;
    }

    // ---- Archivos ----

    private void ShowFile(int index)
    {
        if (_current is not { } c || index < 0 || index >= c.Files.Count) return;
        c.Active = index;
        _editor.Show(c.Files[index]);
        RefreshCommentPins();
        RebuildTabs();
        UpdateStatus();
    }

    private void RebuildTabs()
    {
        _fileTabs.Children.Clear();
        if (_current is not { } c) return;
        for (int i = 0; i < c.Files.Count; i++)
        {
            int index = i;
            var f = c.Files[i];
            int errors = f.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
            var tab = new ToggleButton
            {
                Content = f.Name + (f.Document.Modified ? " ●" : "") + (errors > 0 ? $"  ({errors})" : ""),
                IsChecked = i == c.Active,
                Padding = new Thickness(10, 3, 10, 3),
            };
            AutomationName(tab, f.Name + (f.Document.Modified ? ", sin guardar" : "") + (errors > 0 ? $", {errors} errores" : ""));
            tab.Click += (_, _) => ShowFile(index);
            _fileTabs.Children.Add(tab);
        }
    }

    private async Task NewFileAsync()
    {
        if (_current is not { Folder: { } folder } c || XamlRoot is null) return;
        var box = new TextBox { PlaceholderText = "pines.h", Text = "" };
        var error = new TextBlock { Foreground = ThemeResources.Brush("WarningErrorBrush"), TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(box);
        panel.Children.Add(error);
        var dialog = new ContentDialog { Title = "Archivo nuevo del sketch", Content = panel, PrimaryButtonText = "Crear", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (CodeProject.NewFileError(folder, box.Text.Trim()) is { } why)
            {
                error.Text = why;
                e.Cancel = true;
            }
        };
        if (await DialogGate.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        string path = Path.Combine(folder, box.Text.Trim());
        string guard = Path.GetFileNameWithoutExtension(path).ToUpperInvariant() + "_H";
        await File.WriteAllTextAsync(path, Path.GetExtension(path).ToLowerInvariant() is ".h" or ".hpp" ? $"#pragma once\r\n\r\n" : "");
        c.Files.Add(Watch(CodeFile.Load(path), c));
        OpenInLanguage(c.Files[^1]);
        if (c.Firmware is { } fw && CodeWorkspace.IsEmbedded(fw)) KeepEmbedded(c, c.Files[^1]);
        _ = guard;
        ShowFile(c.Files.Count - 1);
    }

    /// <summary>Guarda los archivos cambiados del micro que se ve (Ctrl+S en la pestaña).</summary>
    public int SaveAll()
    {
        int saved = 0;
        foreach (var state in _micros.Values) saved += SaveFiles(state);
        RebuildTabs();
        return saved;
    }

    private readonly Services.Documents.SerialWork _savingCode = new();

    public bool SavingCode => _savingCode.Busy;

    public Task<bool> DrainSavesAsync(TimeSpan maximum) => _savingCode.DrainAsync(maximum);

    /// <summary>Guardado para Shell: la E/S no retiene la interfaz y sus fallos llegan a quien espera el cierre.</summary>
    public Task SaveAllAsync()
    {
        // Conserva los archivos del documento que pidió guardar, aunque entretanto se abra otro montaje.
        var files = _micros.Values.SelectMany(state => state.Files).ToArray();
        return _savingCode.Enqueue(async () =>
        {
            foreach (var file in files.Where(f => f.Document.Modified))
            {
                await file.SaveAsync();
                SavedInLanguage(file);
            }
            // El código incrustado ya está en memoria por KeepEmbedded; no se relee el disco en la interfaz.
            RebuildTabs();
        });
    }

    /// <summary>Hay archivos de código sin guardar (en un sketch enlazado: los de dentro van ya con el montaje).</summary>
    public bool HasUnsaved => _micros.Values.Any(m => m.Files.Any(f => f.Document.Modified));

    private int SaveFiles(MicroState state)
    {
        int saved = 0;
        foreach (var f in state.Files.Where(f => f.Document.Modified))
        {
            try
            {
                f.Save();
                SavedInLanguage(f);
                saved++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _services?.Shell.Hint($"No se pudo guardar «{f.Name}»: {e.Message}");
            }
        }

        if (state.Firmware is { } fw && CodeWorkspace.IsEmbedded(fw) && state.Folder is { } folder) _services?.Session.Code.Capture(folder, fw);
        return saved;
    }

    /// <summary>Abre un archivo del proyecto en una posición (un problema de otro archivo, ir a la definición).</summary>
    public void OpenAt(string file, TextPosition start, TextPosition? end = null)
    {
        if (_current is not { } c) return;
        int index = c.Files.FindIndex(f => f.SameFile(file));
        if (index < 0)
        {
            if (!System.IO.File.Exists(file) || c.Folder is null || !Path.GetFullPath(file).StartsWith(c.Folder, StringComparison.OrdinalIgnoreCase))
            {
                _services?.Shell.Hint($"«{Path.GetFileName(file)}» no es del sketch (es del núcleo o de una biblioteca): {file}");
                return;
            }

            c.Files.Add(Watch(CodeFile.Load(file), c));
            index = c.Files.Count - 1;
            OpenInLanguage(c.Files[index]);
            if (c.Report is { } r) c.Files[index].SetDiagnostics("arduino-cli", r.Diagnostics);
        }

        ShowFile(index);
        _editor.Reveal(start, end);
    }

    private void ApplyEditsElsewhere(IReadOnlyList<CodeEdit> edits)
    {
        if (_current is not { } c) return;
        foreach (var group in edits.GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase))
        {
            var file = c.Files.FirstOrDefault(f => f.SameFile(group.Key));
            if (file is null && System.IO.File.Exists(group.Key))
            {
                file = Watch(CodeFile.Load(group.Key), c);
                c.Files.Add(file);
            }

            if (file is not null) CodeEditor.ApplyEdits(file, [.. group]);
        }

        RebuildTabs();
    }

    // ---- Compilar ----

    /// <summary>
    /// Verificar (y, con <paramref name="load"/>, cargar en el micro emulado y simular): guarda lo cambiado, compila con arduino-cli,
    /// pone los diagnósticos en sus archivos y va al primer error, y enseña el tamaño contra la placa.
    /// </summary>
    public async Task<bool> CompileAsync(bool load)
    {
        if (_services is not { } s || _current is not { } c || c.Folder is null || _busy) return false;
        if (IsPython(c))
        {
            // MicroPython no se compila: Verificar es «Ejecutar el archivo abierto» y cargar sube el firmware y los .py.
            if (load) return await LoadPythonAsync();
            return await RunOpenFileAsync();
        }

        try
        {
            // Una sola barra (fases reales, porcentaje, Cancelar) desde preparar hasta cargar el micro y arrancarlo; sin rueda.
            return await s.Progress.RunAsync($"Compilando {Path.GetFileName(c.Folder)}", load ? CompilePlans.CompileAndLoad : CompilePlans.Verify, progress => CompileCoreAsync(load, progress));
        }
        catch (OperationCanceledException)
        {
            s.Shell.Refresh("Compilación cancelada.");
            return false;
        }
    }

    private async Task<bool> CompileCoreAsync(bool load, IOperationReporter progress)
    {
        if (_services is not { } s || _current is not { } c || Micro(c.Reference) is not { } micro || c.Folder is null || _busy) return false;
        if (Bench?.CliTool(_warnings switch { 1 => "default", 2 => "more", 3 => "all", _ => "none" }) is not { } cliTool)
        {
            s.Shell.Notify(Rodaje.App.Services.NotificationSeverity.Warning, "Falta arduino-cli", "Instala el Arduino IDE 2 (lo trae dentro) o indica dónde está en Preferencias › Micros y física.");
            return false;
        }

        SaveFiles(c);
        RebuildTabs();
        string fqbn = MicroBench.Fqbn(micro, s.Session.Views.Catalog.Get(micro.DefinitionId));
        SetBusy(true, $"Compilando {Path.GetFileName(c.Folder)} para {fqbn}…");
        FirmwareBuild build;
        try
        {
            build = await cliTool.VerifyAsync(c.Folder, fqbn, progress, progress.Cancellation);
        }
        finally
        {
            SetBusy(false, null);
        }

        c.Report = build.Report;
        c.Log = build.Log;
        c.Extra = VersionWarnings(c.Folder, fqbn, build.Report);
        ShowReport(c);
        int errors = build.Report?.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) ?? 0;
        if (!build.Ok)
        {
            if (build.Report?.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } first)
                OpenAt(first.File, first.Start);
            else
                _outputTab.IsChecked = true;
            s.Shell.Refresh($"{Path.GetFileName(c.Folder)} no compiló: {(errors > 0 ? $"{errors} errores. " : "")}{build.Message}");
            return false;
        }

        AcceptLanguageBaseline(c);
        RefreshProblems();
        s.Shell.Refresh($"{Path.GetFileName(c.Folder)} compilado en {build.Elapsed.TotalSeconds:0.0} s. {build.Report?.Size?.Describe()}");
        if (!load) return true;
        if (!ArduinoCli.Emulable(fqbn))
        {
            s.Shell.Hint($"Compilado para {fqbn}: los micros emulados son el ESP32 clásico y el ATmega328P (Uno, Nano), así que no se carga.");
            return true;
        }

        return LoadAndRun is { } run && await run(c.Reference, progress);
    }

    private void SetBusy(bool busy, string? text)
    {
        // Sin rueda: el avance de compilar lo da la barra del InfoBar (diseno-progreso.md).
        _busy = busy;
        _verifyButton.IsEnabled = _uploadButton.IsEnabled = !busy && _current?.Firmware is not null;
        if (text is not null) _services?.Shell.Hint(text);
    }

    private void ShowReport(MicroState c)
    {
        var diagnostics = c.Report?.Diagnostics ?? [];
        foreach (var f in c.Files) f.SetDiagnostics("arduino-cli", diagnostics);
        _output.Text = c.Log;
        UpdateSize(c.Report?.Size);
        RefreshProblems();
    }

    /// <summary>
    /// La lista de problemas del micro que se ve: los de todas las fuentes (compilador, clangd al escribir, la tarjeta de la placa y
    /// las versiones fijadas de <c>sketch.yaml</c>), los de compilar de archivos que no están abiertos y los resultados de buscar.
    /// </summary>
    private void RefreshProblems()
    {
        _problems.Items.Clear();
        if (_current is not { } c) return;
        var all = c.Files.SelectMany(f => f.Diagnostics).ToList();
        // Lo del compilador en archivos que no están abiertos (una biblioteca, el núcleo) también sale.
        if (c.Report is { } report) all.AddRange(report.Diagnostics.Where(d => !c.Files.Any(f => f.SameFile(d.File))));
        all.AddRange(c.Extra);
        foreach (var d in all.Distinct().OrderBy(d => d.Severity).ThenBy(d => d.File, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Start))
            _problems.Items.Add(ProblemRow(d.Severity, d.File, d.Start, (d.Source is "arduino-cli" ? "" : $"[{d.Source}] ") + d.Message + (d.Context is { } ctx ? $"  ({ctx})" : "")));
        if (c.Report is { Success: false, Error: { } err } && !all.Any(d => d.Severity == DiagnosticSeverity.Error))
            _problems.Items.Add(ProblemRow(DiagnosticSeverity.Error, "", default, err));
        foreach (var (file, line, column, text) in _projectResults)
            _problems.Items.Add(ProblemRow(DiagnosticSeverity.Information, file, new TextPosition(line, column), text));
        _problemsTab.Content = $"Problemas ({all.Count(d => d.Severity <= DiagnosticSeverity.Warning)})";
        RebuildTabs();
        _editor.Invalidate();
    }

    private static StackPanel ProblemRow(DiagnosticSeverity severity, string file, TextPosition at, string text)
    {
        string where = file.Length == 0 ? "" : $"{Path.GetFileName(file)}:{at.Line + 1}:{at.Column + 1}";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Tag = (file, at) };
        string label = severity switch { DiagnosticSeverity.Error => "error", DiagnosticSeverity.Warning => "aviso", DiagnosticSeverity.Information => "resultado", _ => "nota" };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Width = 64,
            Foreground = ThemeResources.Brush(severity switch { DiagnosticSeverity.Error => "WarningErrorBrush", DiagnosticSeverity.Warning => "WarningBrush", _ => "InfoBrush" }),
        });
        row.Children.Add(new TextBlock { Text = where, MinWidth = 150, Foreground = ThemeResources.Brush("TextMutedBrush") });
        row.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        AutomationName(row, $"{label} {where} {text}");
        return row;
    }

    private void OpenProblem(FrameworkElement? row)
    {
        if (row?.Tag is (string file, TextPosition at) && file.Length > 0) OpenAt(file, at);
    }

    private void UpdateSize(SketchSize? size)
    {
        _programBar.Value = Math.Min(1, size?.ProgramFraction ?? 0);
        _dataBar.Value = Math.Min(1, size?.DataFraction ?? 0);
        string level = size?.Level switch { DiagnosticSeverity.Error => "WarningErrorBrush", DiagnosticSeverity.Warning => "WarningBrush", _ => "AccentBrush" };
        _programBar.Foreground = ThemeResources.Brush(size is { ProgramFraction: > 1 } ? "WarningErrorBrush" : size is { ProgramFraction: >= 0.9 } ? "WarningBrush" : "AccentBrush");
        _dataBar.Foreground = ThemeResources.Brush(level == "AccentBrush" ? "AccentBrush" : size is { DataFraction: >= 0.75 } ? level : "AccentBrush");
        _sizeText.Text = size is null ? "sin compilar" : $"{size.Program:N0} de {size.ProgramMax:N0} B ({size.ProgramFraction:P0}) · {size.Data:N0} de {size.DataMax:N0} B ({size.DataFraction:P0})";
        ToolTipService.SetToolTip(_sizeText, size?.Describe());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_programBar, size is null ? "" : $"{size.ProgramFraction:P0}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_dataBar, size is null ? "" : $"{size.DataFraction:P0}");
    }

    private void UpdateStatus()
    {
        if (_editor.File is not { } f)
        {
            _statusText.Text = "";
            return;
        }

        var p = f.Document.PositionOf(f.Editing.Primary.Active);
        int selected = f.Editing.Selections.Sum(s => s.Length);
        string cursors = f.Editing.Selections.Count > 1 ? $" · {f.Editing.Selections.Count} cursores" : "";
        _statusText.Text = string.Create(CultureInfo.InvariantCulture,
            $"Lín {p.Line + 1}, col {f.Editing.VisualColumn(p.Line, p.Column) + 1}{(selected > 0 ? $" ({selected} sel.)" : "")}{cursors} · UTF-8{(f.Document.Utf8Bom ? " con BOM" : "")} · {(f.Document.LineEnding == "\r\n" ? "CRLF" : "LF")} · Espacios: {f.Editing.TabSize}");
    }

    private Task<string?> FormatAsync(string text, string name)
    {
        string? exe = ClangFormat.Find(Bench?.Cli);
        if (exe is null)
        {
            _services?.Shell.Hint("Dar formato usa el clang-format del Arduino IDE 2, y no lo encuentro junto a arduino-cli.");
            return Task.FromResult<string?>(null);
        }

        return ClangFormat.FormatAsync(exe, text, name, _current?.Folder);
    }

    // ---- Buscar y reemplazar ----

    private void BuildFindBar()
    {
        foreach (var t in new[] { _caseToggle, _wordToggle, _regexToggle }) t.Click += (_, _) => UpdateSearch();
        ToolTipService.SetToolTip(_caseToggle, "Distinguir mayúsculas");
        ToolTipService.SetToolTip(_wordToggle, "Solo palabras enteras");
        ToolTipService.SetToolTip(_regexToggle, "Expresión regular (.NET; en el reemplazo, $1 y ${nombre})");
        AutomationName(_caseToggle, "Distinguir mayúsculas");
        AutomationName(_wordToggle, "Solo palabras enteras");
        AutomationName(_regexToggle, "Expresión regular");
        AutomationName(_findBox, "Buscar");
        AutomationName(_replaceBox, "Reemplazar por");
        _findBox.TextChanged += (_, _) => UpdateSearch();
        _findBox.KeyDown += (_, e) => FindKey(e, replace: false);
        _replaceBox.KeyDown += (_, e) => FindKey(e, replace: true);
        Button B(string text, string tip, Action action)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 3, 8, 3) };
            ToolTipService.SetToolTip(b, tip);
            AutomationName(b, tip);
            b.Click += (_, _) => action();
            return b;
        }

        var findRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        findRow.Children.Add(_findBox);
        findRow.Children.Add(_caseToggle);
        findRow.Children.Add(_wordToggle);
        findRow.Children.Add(_regexToggle);
        findRow.Children.Add(_findCount);
        findRow.Children.Add(B("↑", "Anterior (Mayús+F3)", () => FindNext(true)));
        findRow.Children.Add(B("↓", "Siguiente (F3)", () => FindNext(false)));
        findRow.Children.Add(B("En el proyecto", "Buscar en todos los archivos del sketch", FindInProject));
        findRow.Children.Add(B("✕", "Cerrar (Esc)", CloseFind));
        _replaceRow.Children.Add(_replaceBox);
        _replaceRow.Children.Add(B("Reemplazar", "Reemplazar esta y buscar la siguiente (Intro)", ReplaceOne));
        _replaceRow.Children.Add(B("Reemplazar todo", "Reemplazar todas en el archivo (un paso de deshacer; Ctrl+Alt+Intro)", ReplaceAll));
        var rows = new StackPanel { Spacing = 4 };
        rows.Children.Add(findRow);
        rows.Children.Add(_replaceRow);
        _findBar.Children.Add(rows);
        _findBar.Background = ThemeResources.Brush("BarBrush");
    }

    private void OpenFind(bool replace, string? seed)
    {
        _findBar.Visibility = Visibility.Visible;
        _replaceRow.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        if (seed is not null) _findBox.Text = _regexToggle.IsChecked == true ? System.Text.RegularExpressions.Regex.Escape(seed) : seed;
        _findBox.SelectAll();
        _findBox.Focus(FocusState.Programmatic);
        UpdateSearch();
    }

    private void CloseFind()
    {
        _findBar.Visibility = Visibility.Collapsed;
        _editor.Search = null;
        _editor.Focus(FocusState.Programmatic);
    }

    private SearchQuery? Query() =>
        string.IsNullOrEmpty(_findBox.Text) ? null : new SearchQuery(_findBox.Text, _regexToggle.IsChecked == true, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true);

    private void UpdateSearch()
    {
        var q = Query();
        if (q?.Error() is { } error)
        {
            _findCount.Text = "regex no válida";
            ToolTipService.SetToolTip(_findCount, error);
            _editor.Search = null;
            return;
        }

        _editor.Search = q;
        ToolTipService.SetToolTip(_findCount, null);
        if (q is null || _editor.File is not { } f)
        {
            _findCount.Text = "";
            return;
        }

        var all = TextSearch.FindAll(f.Document, q);
        int caret = f.Editing.Primary.Start;
        int index = all.FindIndex(m => m.Offset >= caret);
        _findCount.Text = all.Count == 0 ? "sin resultados" : $"{(index < 0 ? all.Count : index + 1)} de {all.Count}";
    }

    private void FindKey(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e, bool replace)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter when replace && Ctrl() && Alt(): ReplaceAll(); break;
            case VirtualKey.Enter when replace: ReplaceOne(); break;
            case VirtualKey.Enter: FindNext(Shift()); break;
            case VirtualKey.F3: FindNext(Shift()); break;
            case VirtualKey.Escape: CloseFind(); break;
            default: return;
        }

        e.Handled = true;
    }

    private static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool Ctrl() => Down(VirtualKey.Control);

    private static bool Shift() => Down(VirtualKey.Shift);

    private static bool Alt() => Down(VirtualKey.Menu);

    /// <summary>La siguiente (o anterior) coincidencia desde el cursor; la selecciona y la despliega si estaba plegada.</summary>
    public bool FindNext(bool backward)
    {
        if (_editor.File is not { } f || Query() is not { } q || q.Error() is not null) return false;
        var s = f.Editing.Primary;
        if (TextSearch.FindNext(f.Document, q, backward ? s.Start : s.End, backward) is not { } m) return false;
        _editor.Reveal(f.Document.PositionOf(m.Offset), f.Document.PositionOf(m.Offset + m.Length));
        UpdateSearch();
        return true;
    }

    private void ReplaceOne()
    {
        if (_editor.File is not { } f || Query() is not { } q || q.Error() is not null) return;
        var s = f.Editing.Primary;
        var hit = TextSearch.FindAll(f.Document, q).FirstOrDefault(m => m.Offset == s.Start && m.Length == s.Length);
        if (!s.IsEmpty && hit.Length == s.Length && hit.Offset == s.Start)
            f.Editing.ReplaceRange(s.Start, s.Length, TextSearch.Expand(f.Document, q, hit, _replaceBox.Text));
        FindNext(false);
    }

    private void ReplaceAll()
    {
        if (_editor.File is not { } f || Query() is not { } q || q.Error() is not null) return;
        var before = f.Editing.Selections.ToArray();
        int n = TextSearch.ReplaceAll(f.Document, q, _replaceBox.Text, before, before);
        f.Editing.SetSelections(before.Select(s => s with { Anchor = Math.Min(s.Anchor, f.Document.Length), Active = Math.Min(s.Active, f.Document.Length) }));
        _services?.Shell.Hint(n == 0 ? "Nada que reemplazar." : $"{n} reemplazos (Ctrl+Z los deshace de una vez).");
        UpdateSearch();
    }

    private void FindInProject()
    {
        if (_current is not { Folder: { } folder } c || Query() is not { } q || q.Error() is not null) return;
        SaveFiles(c);
        _projectResults.Clear();
        foreach (var (file, line, column, preview) in TextSearch.FindInFiles(SketchFiles.Sources(folder), q))
            _projectResults.Add((file, line, column, preview));
        ShowReport(c);
        _problemsTab.IsChecked = true;
        _services?.Shell.Hint($"{_projectResults.Count} resultados en el proyecto; clic en uno para ir.");
    }
}
