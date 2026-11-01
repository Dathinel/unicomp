using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Gpu;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Los recursos de la GPU se liberan en Closed.")]
internal sealed partial class MainWindow : Window
{
    private const string BoardId = "Protoboard_830";
    private const float LabelDistance = 0.12f;
    private const float WireRadius = 0.0006f;
    private static readonly Vector4 NoTint = Vector4.One;
    private static readonly Vector4 SelectedTint = new(1.4f, 1.3f, 0.7f, 1f);
    private static readonly Vector4 GuideMarkColor = new(1f, 0.3f, 0.9f, 1f);
    private static readonly Vector4 GhostTint = new(0.6f, 1.4f, 0.7f, 1f);
    private readonly OrbitCamera _camera = new();
    private GpuDevice? _gpu;
    private CompositionSwapChain? _swapChain;
    private SceneRenderer? _renderer;
    private readonly Dictionary<string, GpuMesh> _meshes = [];
    private GpuMesh? _wires;
    private GpuMesh? _markers;
    private GpuMesh? _flow;
    private readonly System.Diagnostics.Stopwatch _flowClock = System.Diagnostics.Stopwatch.StartNew();
    private int _sceneRevision = -1;
    private Point _lastPointer;
    private bool _dirty = true;
    // dist\Unicomp\Unicomp.exe y dist\biblioteca van juntos.
    private readonly string _libraryDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "biblioteca"));
    private ComponentDefinition[] _components = [];
    private EditorSession? _session;
    // Autoprueba (--autoprueba): arma LED + resistencia + fuente en la Protoboard_830, simula, vuelca el segundo cuadro a dist\autoprueba.png, el esquema a dist\autoprueba.svg y sale.
    private readonly System.Diagnostics.Stopwatch? _selfTest;
    // Medición (--medir): tras el primer cuadro monta 20 piezas y 30 cables, mide y escribe dist\medir.txt (ver Measure).
    private readonly bool _measure;
    private int _framesPainted;
    private int _triangles;
    private string _selfTestReport = "";

    public MainWindow(bool selfTest, bool measure)
    {
        _selfTest = selfTest || measure ? System.Diagnostics.Stopwatch.StartNew() : null;
        _measure = measure;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        ApplyCaptionColors();
        if (Content is FrameworkElement root)
        {
            root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        }

        foreach (var (name, r, g, b) in EditorSession.WireColors)
        {
            var button = new Button
            {
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                Tag = name,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255))),
            };
            ToolTipService.SetToolTip(button, "Cable " + name);
            button.Click += OnPaletteClick;
            Palette.Children.Add(button);
        }

        SchematicPanel.Status += text => StatusText.Text = text;
        SchematicPanel.Changed += () => Refresh();
        LoadCatalog();
        Viewport.Loaded += (_, _) => StartRendering();
        Viewport.SizeChanged += (_, _) => _dirty = true;
        Viewport.CompositionScaleChanged += (_, _) => _dirty = true;
        Closed += (_, _) => { _session?.Live.Dispose(); StopRendering(); };
    }

    private void LoadCatalog()
    {
        string path = Path.Combine(_libraryDir, "catalogo.json");
        if (!File.Exists(path))
        {
            StatusText.Text = $"No está la biblioteca ({path}): génerala con build\\exportar-biblioteca.py.";
            return;
        }

        try
        {
            var catalog = CatalogJson.ReadFile(path);
            _components = catalog.Components
                .OrderBy(c => c.Category, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal).ToArray();
            _session = new EditorSession(catalog);
            SchematicPanel.Session = _session.Schematic;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            StatusText.Text = "No se pudo leer catalogo.json: " + ex.Message;
            return;
        }

        foreach (var c in _components)
        {
            CatalogList.Items.Add($"{c.Name}  ·  {c.Category}");
        }
    }

    private void OnCatalogClick(object sender, ItemClickEventArgs e)
    {
        int index = CatalogList.Items.IndexOf(e.ClickedItem);
        if (_session is null || index < 0 || index >= _components.Length)
        {
            return;
        }

        if (ShowSchematic.IsChecked == true)
        {
            string reference = _session.Views.AddComponent(_components[index].Id);
            _session.ViewsChanged();
            Refresh($"{reference} ({_components[index].Name}) añadido al esquema; arrastra desde un pin a otro para cablear.");
            return;
        }

        _session.BeginPlace(_components[index].Id);
        SyncModeButtons();
        Refresh($"Colocando {_components[index].Name}: mueve el ratón sobre la protoboard, R gira, clic clava, Esc cancela.");
    }

    private void OnPaletteClick(object sender, RoutedEventArgs e)
    {
        if (_session is null || sender is not Button { Tag: string name })
        {
            return;
        }

        _session.WireColor = name;
        Refresh($"Cable {name}.");
    }

    private void OnWireToggle(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        _session.BeginWire();
        SyncModeButtons();
        Refresh(_session.Mode == EditorMode.Wire ? "Modo cable: clic en un pin o hueco y clic en otro." : "Modo selección.");
    }

    private void OnMeasureToggle(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        _session.BeginMeasure();
        SyncModeButtons();
        Refresh(_session.Mode == EditorMode.Measure ? "Multímetro: clic en un hueco o pin para cada punta; Ω solo con la simulación en pausa." : "Modo selección.");
    }

    private void OnRunToggle(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        if (_session.Live.Running) _session.Live.Pause();
        else _session.Live.Run();
        SyncModeButtons();
        Refresh(_session.Live.Running ? "Simulando." : "Simulación en pausa.");
    }

    private void OnResetSimulation(object sender, RoutedEventArgs e)
    {
        _session?.Live.Reset();
        Refresh("Simulación reiniciada.");
    }

    private void OnFlowToggle(object sender, RoutedEventArgs e) => _dirty = true;

    /// <summary>Los botones Cable, Medir y Ejecutar reflejan el modo de la sesión.</summary>
    private void SyncModeButtons()
    {
        if (_session is null || MeasureButton is null)
        {
            return;
        }

        WireButton.IsChecked = _session.Mode == EditorMode.Wire;
        MeasureButton.IsChecked = _session.Mode == EditorMode.Measure;
        RunButton.IsChecked = _session.Live.Running;
        RunButton.Content = _session.Live.Running ? "Pausar" : "Ejecutar";
    }


    // Los atajos valen con el 3D o el esquema enfocados, pero no mientras se escribe en un cuadro de texto (el valor del esquema).
    private bool Typing(KeyboardAcceleratorInvokedEventArgs args)
    {
        if (FocusManager.GetFocusedElement(Content.XamlRoot) is not TextBox) return false;
        args.Handled = false;
        return true;
    }

    private void OnRotateKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args)) return;
        if (ShowSchematic.IsChecked == true) _session?.Schematic.RotateSelected();
        else _session?.Rotate();
        Refresh();
        args.Handled = true;
    }

    private void OnFlipKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args)) return;
        if (ShowSchematic.IsChecked == true) _session?.Schematic.FlipSelected();
        Refresh();
        args.Handled = true;
    }

    private void OnDeleteKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args)) return;
        if (ShowSchematic.IsChecked == true) _session?.Schematic.DeleteSelected();
        else _session?.DeleteSelected();
        Refresh();
        args.Handled = true;
    }

    private void OnCancelKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args)) return;
        _session?.Cancel();
        _session?.Schematic.Cancel();
        SyncModeButtons();
        Refresh("Modo selección.");
        args.Handled = true;
    }

    private void OnUndoKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (Typing(args)) return; _session?.Undo(); Refresh(); args.Handled = true; }

    private void OnRedoKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (Typing(args)) return; _session?.Redo(); Refresh(); args.Handled = true; }

    private void OnOpenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { OnOpen(this, new RoutedEventArgs()); args.Handled = true; }

    private void OnSaveKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { OnSave(this, new RoutedEventArgs()); args.Handled = true; }

    /// <summary>Ctrl+C con el 3D a la vista: la escena con fondo transparente al portapapeles como imagen (Paint, Word…).</summary>
    private async void OnCopyKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args) || _swapChain is null || ShowSchematic.IsChecked == true) return;
        args.Handled = true;
        try
        {
            int width = _swapChain.Width, height = _swapChain.Height;
            byte[] png = await EncodePngAsync(RenderScene(width, height), width, height, BitmapAlphaMode.Premultiplied);
            // El flujo no se cierra: el portapapeles lo lee cuando otra app pega.
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            StatusText.Text = $"Vista 3D copiada ({width}×{height}).";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            StatusText.Text = "No se pudo copiar la vista 3D: " + ex.Message;
        }
    }

    private void OnTopViewKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args)) return;
        _camera.TopView();
        Refresh("Vista cenital ortográfica: Exportar PNG la guarda para el informe; arrastrar vuelve a perspectiva.");
        args.Handled = true;
    }

    private void OnFrameKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Typing(args)) return;
        if (_session is not null) _camera.Frame(_session.SceneBounds());
        Refresh();
        args.Handled = true;
    }

    private void OnViewChanged(object sender, RoutedEventArgs e)
    {
        if (SchematicPanel is null || ExportSvgButton is null)
        {
            return; // Checked del 3D salta dentro de InitializeComponent, antes de que existan los demás controles.
        }

        bool schematic = ShowSchematic.IsChecked == true;
        SchematicPanel.Visibility = schematic ? Visibility.Visible : Visibility.Collapsed;
        ExportSvgButton.Visibility = SchematicPanel.Visibility;
        ExportPngButton.Visibility = schematic ? Visibility.Collapsed : Visibility.Visible;
        _session?.Cancel();
        SyncModeButtons();
        Refresh(schematic
            ? "Esquema: clic en el catálogo añade, arrastra símbolos, arrastra de pin a pin para cablear, Supr borra, rueda acerca, botón central desplaza, Ctrl+Z/Y."
            : "3D: clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.");
    }

    private async Task<string?> PickSaveAsync(string description, string extension, string suggestedName)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(description, new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private async void OnExportSvg(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        string? path = null;
        try
        {
            path = await PickSaveAsync("Esquema SVG", ".svg", "esquema");
            if (path is null)
            {
                return;
            }

            File.WriteAllText(path, SvgWriter.Write(_session.Views.Circuit, _session.Views.Schematic, _session.Views.Catalog));
            StatusText.Text = $"Esquema exportado a {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"No se pudo escribir {path}: {ex.Message}";
        }
    }

    private async void OnExportPng(object sender, RoutedEventArgs e)
    {
        if (_session is null || _swapChain is null)
        {
            return;
        }

        string? path = null;
        try
        {
            path = await PickSaveAsync("Imagen PNG", ".png", "montaje");
            if (path is null)
            {
                return;
            }

            int width = _swapChain.Width, height = _swapChain.Height;
            File.WriteAllBytes(path, await EncodePngAsync(RenderScene(width, height), width, height, BitmapAlphaMode.Premultiplied));
            StatusText.Text = $"Vista 3D exportada a {path} ({width}×{height}, fondo transparente).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"No se pudo escribir {path}: {ex.Message}";
        }
    }

    private async void OnOpen(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(UnicompFile.Extension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            using (var stream = File.OpenRead(file.Path))
            {
                _session.Load(stream);
            }

            SyncModeButtons();
            Refresh($"Abierto {file.Name}.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo abrir el montaje: " + ex.Message;
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = "montaje" };
            picker.FileTypeChoices.Add("Montaje de Unicomp", new List<string> { UnicompFile.Extension });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            byte[]? thumbnail = null;
            if (_swapChain is not null && Paint(read: true) is { } pixels)
            {
                thumbnail = await EncodePngAsync(pixels, _swapChain.Width, _swapChain.Height, maxSide: 256);
            }

            using (var stream = File.Create(file.Path))
            {
                _session.Save(stream, thumbnail);
            }

            Refresh($"Guardado {file.Name}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo guardar el montaje: " + ex.Message;
        }
    }

    private async void OnBom(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = "lista-de-materiales" };
            picker.FileTypeChoices.Add("Lista de materiales (CSV)", new List<string> { ".csv" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var bom = Core.Bom.BillOfMaterials.Build(_session.Views.Circuit, _session.Views.Layout, _session.Views.Catalog);
            File.WriteAllText(file.Path, Core.Bom.BillOfMaterials.Csv(bom), System.Text.Encoding.UTF8);
            Refresh($"Lista de materiales guardada en {file.Name}: {bom.Components.Sum(l => l.Quantity)} piezas y {bom.Wires.Sum(w => w.Count)} cables.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo guardar la lista: " + ex.Message;
        }
    }

    private async void OnOpenGuide(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            var guide = GuideJson.ReadFile(file.Path);
            foreach (var step in guide.Steps.Where(s => s.DefinitionId is not null))
            {
                _session.Views.Catalog.Get(step.DefinitionId!);
            }

            _session.OpenGuide(guide);
            Refresh($"Guía «{guide.Title}» abierta: sigue los pasos del panel de la derecha.");
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or FormatException or KeyNotFoundException)
        {
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo abrir la guía: " + ex.Message;
        }
    }

    private void OnGuideNext(object sender, RoutedEventArgs e)
    {
        if (_session is null || !_session.GuideNext())
        {
            return;
        }

        Refresh();
    }

    private void RefreshGuide()
    {
        GuideSteps.Items.Clear();
        SchematicPanel.HighlightPins = _session?.GuidePins().ToList() ?? [];
        if (_session?.Guide is not { } guide || _session.GuideProgress is not { } progress)
        {
            GuideTitle.Text = "Sin guía. Abre una de la carpeta guias.";
            GuideStatus.Text = "";
            GuideNextButton.IsEnabled = false;
            return;
        }

        GuideTitle.Text = guide.Title + (guide.Description.Length > 0 ? Environment.NewLine + guide.Description : "");
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            bool current = i == _session.GuideStep;
            string mark = progress.Done[i] ? "✓ " : current ? "→ " : "   ";
            // El paso actual en negrita, los hechos atenuados con ✓.
            GuideSteps.Items.Add(new TextBlock
            {
                Text = $"{mark}{i + 1}. {guide.Steps[i].Text}",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Opacity = progress.Done[i] && !current ? 0.6 : 1,
                Margin = new Thickness(0, 4, 0, 4),
            });
        }

        bool last = _session.GuideStep >= guide.Steps.Count - 1;
        GuideNextButton.IsEnabled = !last && progress.Done[_session.GuideStep];
        GuideNextButton.Content = last ? (progress.Complete ? "Guía completada" : "Último paso") : "Siguiente";
        GuideStatus.Text = progress.Extra.Count > 0 ? string.Join(Environment.NewLine, progress.Extra)
            : progress.Done[_session.GuideStep] ? "Paso cumplido."
            : "Pendiente: lo marcado en magenta en el 3D y en el esquema.";
    }

    /// <summary>Repinta las dos vistas y pone en la barra de estado el contador y, si se da, una pista.</summary>
    private void Refresh(string? hint = null)
    {
        _dirty = true;
        if (_session is null)
        {
            return;
        }

        SchematicPanel.Warned = _session.Warnings.Select(w => w.ComponentId).ToHashSet();
        SchematicPanel.Redraw();
        hint ??= _session.Notice;
        RefreshGuide();
        StatusText.Text = hint is null ? _session.Status + "." : $"{_session.Status}. {hint}";
        WarningList.Items.Clear();
        foreach (var w in _session.Warnings)
        {
            WarningList.Items.Add(w.Message);
        }

        WarningPanel.Visibility = _session.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateReading();
    }

    private void UpdateReading()
    {
        if (_session is null)
        {
            return;
        }

        ReadingText.Text = _session.Mode != EditorMode.Measure ? ""
            : _session.Reading is { } r ? r.Text
            : _session.ProbeB is null ? "Multímetro: falta una punta" : "Sin red";
    }

    private void ApplyCaptionColors()
    {
        bool dark = Content is FrameworkElement { ActualTheme: ElementTheme.Dark };
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
    }

    private void StartRendering()
    {
        try
        {
            _gpu = GpuDevice.Create();
            _swapChain = new CompositionSwapChain(_gpu, PixelWidth(), PixelHeight(), Viewport.CompositionScaleX, Viewport.CompositionScaleY);
            _renderer = new SceneRenderer(_gpu);
            SwapChainPanelNative.SetSwapChain(Viewport, _swapChain.NativeSwapChain);
            StatusText.Text = $"GPU: {_gpu.AdapterName}. Clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.";
            CompositionTarget.Rendering += OnRendering;
            if (_selfTest is not null && !_measure)
            {
                LoadSelfTestScene();
            }
        }
        catch (Exception ex) when (_selfTest is not null)
        {
            FailSelfTest(ex);
        }
        catch (InvalidOperationException ex)
        {
            StopRendering();
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo iniciar Direct3D: " + ex.Message;
        }
    }

    private void LoadSelfTestScene()
    {
        if (_session is null)
        {
            throw new InvalidDataException("No hay catálogo para la autoprueba.");
        }

        // Resistencia de 1 kΩ en c10-c14 y LED rojo en c20-c21, clavados por el mismo camino que el ratón.
        foreach (var (id, column) in new[] { ("Resistencia_1k", 10), ("LED_5mm_Rojo", 20) })
        {
            var ray = new Ray(_session.Board.Position(new Hole("c", column)).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
            _session.BeginPlace(id);
            _session.MoveCursor(ray);
            _session.Click(ray);
        }

        // Fuente de 12 V fuera de la protoboard, a los rieles; los rieles a la resistencia y al LED.
        var views = _session.Views;
        string supply = views.AddComponent("Fuente_12V_5A");
        views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new Hole("top+", 5)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(new Hole("top-", 5)), "negro");
        views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("e", 20)), "amarillo");
        views.Connect3D(Terminal.Of(new Hole("a", 21)), Terminal.Of(new Hole("top-", 16)), "negro");
        _session.ViewsChanged();

        int symbols = views.Schematic.Symbols.Count;
        int schematicWires = views.Schematic.Wires.Count;
        if (views.Circuit.Components.Count != 3 || views.Layout.Wires.Count != 5 || symbols != 3 || schematicWires != 3)
        {
            throw new InvalidDataException($"Autoprueba: {views.Circuit.Components.Count} componentes, {views.Layout.Wires.Count} cables 3D, {symbols} símbolos, {schematicWires} cables de esquema (se esperaban 3, 5, 3, 3).");
        }

        var warnings = CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout);
        if (warnings.Count != 0)
        {
            throw new InvalidDataException("Autoprueba: avisos inesperados: " + string.Join("; ", warnings.Select(w => w.Code)));
        }

        // Medio segundo de simulación en vivo: (12 V - 1,8 V) / 1 kΩ ≈ 10 mA y el LED encendido.
        var snapshot = _session.Live.Advance(0.5);
        string led = views.Circuit.Components.First(c => c.DefinitionId == "LED_5mm_Rojo").Reference;
        double milliamps = snapshot.Current(led) * 1000;
        if (!snapshot.Converged || milliamps < 9 || milliamps > 11 || snapshot.Leds[led].State != LedState.On)
        {
            throw new InvalidDataException($"Autoprueba: el LED da {milliamps:0.00} mA y está {snapshot.Leds[led].State} (se esperaban ≈10 mA y On).");
        }

        // Multímetro entre los rieles: la tensión de la fuente.
        _session.BeginMeasure();
        foreach (var rail in new[] { "top+", "top-" })
        {
            _session.Click(new Ray(_session.Board.Position(new Hole(rail, 10)).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY));
        }

        double volts = _session.Reading?.Volts ?? double.NaN;
        if (Math.Abs(volts - 12) > 0.05)
        {
            throw new InvalidDataException($"Autoprueba: el multímetro lee {volts:0.00} V entre rieles (se esperaban 12).");
        }

        // La guía «LED básico» describe este mismo montaje: cada paso debe estar cumplido y «Siguiente» llegar al último.
        string dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        var guide = GuideJson.ReadFile(Path.Combine(dist, "..", "guias", "led-basico.json"));
        _session.OpenGuide(guide);
        int advanced = 0;
        while (_session.GuideNext())
        {
            advanced++;
        }

        var progress = _session.GuideProgress!;
        if (!progress.Complete || advanced != guide.Steps.Count - 1 || progress.Extra.Count != 0)
        {
            throw new InvalidDataException($"Autoprueba: la guía avanzó {advanced} de {guide.Steps.Count - 1} pasos, completa {progress.Complete}, sobran {progress.Extra.Count}.");
        }

        var bom = Core.Bom.BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);
        File.WriteAllText(Path.Combine(dist, "autoprueba-bom.csv"), Core.Bom.BillOfMaterials.Csv(bom), System.Text.Encoding.UTF8);
        if (bom.Components.Count != 3 || bom.Wires.Count != 3)
        {
            throw new InvalidDataException($"Autoprueba: la lista de materiales tiene {bom.Components.Count} filas de piezas y {bom.Wires.Count} de cables (se esperaban 3 y 3).");
        }

        FlowButton.IsChecked = true;
        SyncModeButtons();
        Refresh();

        string svg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog);
        File.WriteAllText(Path.Combine(dist, "autoprueba.svg"), svg);
        _selfTestReport = $"estado: {_session.Status}\nesquema: {symbols} simbolos, {schematicWires} cables, svg {svg.Length} caracteres\nled_mA: {milliamps:0.00}\nled: {snapshot.Leds[led].State}\nmultimetro_V: {volts:0.00}\nsimulados_s: {snapshot.Time:0.000}\navisos: 0\nguia: {guide.Title}, {advanced + 1}/{guide.Steps.Count} pasos cumplidos\nbom: {bom.Components.Count} filas de piezas, {bom.Wires.Count} de cables\n";
        SchematicPanel.Redraw();
        _camera.Target = _session.Board.Position(new Hole("c", 15)).ToNumerics();
        _camera.Distance = 0.09f;
        _dirty = true;
    }

    private GpuMesh MeshFor(string id)
    {
        if (_meshes.TryGetValue(id, out var mesh))
        {
            return mesh;
        }

        var component = Array.Find(_components, c => c.Id == id) ?? throw new InvalidDataException($"El catálogo no trae {id}.");
        var triangles = TriangleMesh.FromGlb(GlbReader.Read(Path.Combine(_libraryDir, component.File!)));
        _triangles += triangles.Indices.Count / 3;
        mesh = _renderer!.Upload(triangles);
        _meshes[id] = mesh;
        return mesh;
    }

    /// <summary>
    /// PNG del cuadro; <paramref name="alpha"/> dice qué es el cuarto byte (<c>Ignore</c> para el búfer trasero, opaco;
    /// <c>Premultiplied</c> para <see cref="RenderScene"/>) y <paramref name="maxSide"/> lo reduce para que el lado mayor mida eso (miniatura).
    /// </summary>
    private static async Task<byte[]> EncodePngAsync(byte[] bgra, int width, int height, BitmapAlphaMode alpha = BitmapAlphaMode.Ignore, int maxSide = 0)
    {
        using var stream = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, alpha, (uint)width, (uint)height, 96, 96, bgra);
        if (maxSide > 0 && Math.Max(width, height) > maxSide)
        {
            double k = (double)maxSide / Math.Max(width, height);
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * k));
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * k));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();
        stream.Seek(0);
        using var memory = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(memory);
        return memory.ToArray();
    }

    private async void FinishSelfTest(byte[] bgra, int width, int height)
    {
        try
        {
            string dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
            File.WriteAllBytes(Path.Combine(dist, "autoprueba.png"), await EncodePngAsync(bgra, width, height));
            string alpha = await SelfTestOffscreenAsync(Path.Combine(dist, "autoprueba-alfa.png"));
            string report = $"gpu: {_gpu!.AdapterName}\ncuadros: {_framesPainted}\ntriangulos: {_triangles}\nms: {_selfTest!.ElapsedMilliseconds}\npng: {width}x{height}\n{alpha}{_selfTestReport}";
            File.WriteAllText(Path.Combine(dist, "autoprueba.txt"), report);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            FailSelfTest(ex);
        }
    }

    /// <summary>
    /// Render fuera de pantalla (tarea A7): la escena encuadrada a 64×64 y a 1920×1080 con fondo transparente; las esquinas
    /// quedan con alfa 0 y algo es opaco, también tras pasar por el PNG; deja el de 1080p en <paramref name="pngPath"/> y devuelve los tiempos.
    /// </summary>
    private async Task<string> SelfTestOffscreenAsync(string pngPath)
    {
        var camera = new OrbitCamera();
        camera.Frame(_session!.SceneBounds());
        const int small = 64, repeats = 10;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[] pixels = [];
        for (int i = 0; i < repeats; i++)
        {
            pixels = RenderScene(small, small, camera);
        }

        double smallMs = clock.Elapsed.TotalMilliseconds / repeats;
        CheckAlpha(pixels, small, small, "64x64");
        clock.Restart();
        pixels = RenderScene(1920, 1080, camera);
        double largeMs = clock.Elapsed.TotalMilliseconds;
        CheckAlpha(pixels, 1920, 1080, "1920x1080");
        clock.Restart();
        byte[] png = await EncodePngAsync(pixels, 1920, 1080, BitmapAlphaMode.Premultiplied);
        double pngMs = clock.Elapsed.TotalMilliseconds;
        File.WriteAllBytes(pngPath, png);

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        CheckAlpha(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight, "PNG 1920x1080");
        return $"render_64_ms: {smallMs:0.00} (media de {repeats}, con lectura a CPU)\nrender_1080p_ms: {largeMs:0.0}\npng_1080p_ms: {pngMs:0}\n";
    }

    private static void CheckAlpha(byte[] bgra, int width, int height, string what)
    {
        int opaque = 0;
        for (int i = 3; i < bgra.Length; i += 4)
        {
            if (bgra[i] == 255) opaque++;
        }

        foreach (int corner in new[] { 0, width - 1, (height - 1) * width, height * width - 1 })
        {
            if (bgra[corner * 4 + 3] != 0)
            {
                throw new InvalidDataException($"Autoprueba: {what} tiene alfa {bgra[corner * 4 + 3]} en una esquina (se esperaba 0).");
            }
        }

        if (opaque == 0)
        {
            throw new InvalidDataException($"Autoprueba: {what} no tiene ningún píxel opaco.");
        }
    }

    private static void FailSelfTest(Exception ex)
    {
        App.WriteError(ex.ToString());
        Environment.Exit(1);
    }

    /// <summary>
    /// --medir (tarea 0.2 de diseno.md): fuente, pulsador y 9 ramas de resistencia + LED (20 piezas, 30 cables) en la Protoboard_830;
    /// mide el coste por edición, el de alternar el pulsador (hoy reconstruye el simulador), los fps orbitando 5 s sin esperar al vsync
    /// (con y sin la animación de corriente) y la carga de las 131 mallas; escribe dist\medir.txt y sale.
    /// </summary>
    private void Measure(string firstFrame)
    {
        try
        {
            var session = _session ?? throw new InvalidDataException("No hay catálogo para medir.");
            var views = session.Views;
            var board = session.Board;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string supply = views.AddComponent("Fuente_12V_5A");
            // El pulsador cruza el canal girado 90° desde e32: contactos 1/3 en la columna 32 y 2/4 en la 30, columnas sin patas de las ramas.
            string button = views.AddComponent("Pulsador_6x6", anchor3D: new Hole("e", 32), rotation3D: 90);
            views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new PinRef(button, "1")), "rojo");
            views.Connect3D(Terminal.Of(new PinRef(button, "2")), Terminal.Of(board.NearestRailHole("top+", 32)), "rojo");
            views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(board.NearestRailHole("top-", 3)), "negro");
            for (int k = 0; k < 9; k++)
            {
                int b = 7 * k + 1;
                views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", b));
                views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", b + 5));
                views.Connect3D(Terminal.Of(board.NearestRailHole("top+", b)), Terminal.Of(new Hole("a", b)), "rojo");
                views.Connect3D(Terminal.Of(new Hole("e", b + 4)), Terminal.Of(new Hole("e", b + 5)), "amarillo");
                views.Connect3D(Terminal.Of(new Hole("a", b + 6)), Terminal.Of(board.NearestRailHole("top-", b + 6)), "negro");
            }

            session.ViewsChanged();
            int edits = views.Circuit.Components.Count + views.Layout.Wires.Count;
            double editMs = clock.Elapsed.TotalMilliseconds / edits;
            if (views.Circuit.Components.Count != 20 || views.Layout.Wires.Count != 30)
            {
                throw new InvalidDataException($"Medir: {views.Circuit.Components.Count} componentes y {views.Layout.Wires.Count} cables (se esperaban 20 y 30).");
            }

            const int toggles = 50;
            static int LedsOn(SimulationSnapshot s) => s.Leds.Count(l => l.Value.State == LedState.On);
            // Alternar el pulsador por el camino de la app: SetClosed (JSON de deshacer) → avisos → Live.Set → el siguiente paso rearma el MNA.
            bool closed = false;
            int onClosed = -1, onOpen = -1;
            clock.Restart();
            for (int i = 0; i < toggles; i++)
            {
                closed = !closed;
                views.SetClosed(button, closed);
                session.ViewsChanged();
                int on = LedsOn(session.Live.Advance(LiveSimulation.StepSeconds));
                if (closed) onClosed = on; else onOpen = on;
            }

            double toggleMs = clock.Elapsed.TotalMilliseconds / toggles;
            if (onClosed != 9 || onOpen != 0)
            {
                throw new InvalidDataException($"Medir: con el pulsador cerrado lucen {onClosed} LED y abierto {onOpen} (se esperaban 9 y 0).");
            }

            // Solo el rearmado del simulador (Live.Set + primer paso) y, para comparar, un paso con el simulador ya armado.
            clock.Restart();
            for (int i = 0; i < toggles; i++)
            {
                session.Live.Set(views.Circuit);
                session.Live.Advance(LiveSimulation.StepSeconds);
            }

            double rebuildMs = clock.Elapsed.TotalMilliseconds / toggles;
            clock.Restart();
            for (int i = 0; i < toggles; i++)
            {
                session.Live.Advance(LiveSimulation.StepSeconds);
            }

            double stepMs = clock.Elapsed.TotalMilliseconds / toggles;

            _camera.Frame(session.SceneBounds());
            var (fps, paintMs) = OrbitFor(5);
            FlowButton.IsChecked = true;
            var (fpsFlow, paintFlowMs) = OrbitFor(5);
            FlowButton.IsChecked = false;

            // Lo que B2 necesita en frío: leer los 131 GLB y subirlos a la GPU.
            int sceneTriangles = _triangles;
            clock.Restart();
            foreach (var c in _components)
            {
                if (c.File is not null) MeshFor(c.Id);
            }

            double meshesMs = clock.Elapsed.TotalMilliseconds;
            string report = $"gpu: {_gpu!.AdapterName}\nlienzo: {_swapChain!.Width}x{_swapChain.Height}\n" +
                $"primer_cuadro_ms: {firstFrame}\n" +
                $"escena: {views.Circuit.Components.Count} componentes, {views.Layout.Wires.Count} cables, {sceneTriangles} triangulos\n" +
                $"edicion_ms: {editMs:0.00} (media de {edits} ediciones 3D)\n" +
                $"pulsador_ms: {toggleMs:0.00} (alternar por el camino de la app, media de {toggles})\n" +
                $"rearmar_mna_ms: {rebuildMs:0.00} (Live.Set + primer paso)\npaso_ms: {stepMs:0.000} (paso de {LiveSimulation.StepSeconds * 1000} ms simulados)\n" +
                $"fps: {fps:0} (5 s orbitando sin vsync; pintar {paintMs:0.00} ms por cuadro)\n" +
                $"fps_animacion: {fpsFlow:0} (igual, con la animación de corriente; pintar {paintFlowMs:0.00} ms)\n" +
                $"mallas_ms: {meshesMs:0} ({_components.Length} GLB leídos y subidos, {_triangles} triangulos en total)\n";
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "..", "medir.txt"), report);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            FailSelfTest(ex);
        }
    }

    /// <summary>Orbita y presenta sin esperar al vsync durante los segundos dados; devuelve cuadros por segundo y ms de pintado por cuadro.</summary>
    private (double Fps, double PaintMs) OrbitFor(double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int frames = 0;
        double painting = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            _camera.Orbit(0.01f, 0);
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            Paint(read: false);
            painting += System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            _swapChain!.Present(0);
            frames++;
        }

        return (frames / clock.Elapsed.TotalSeconds, painting / frames);
    }

    private void StopRendering()
    {
        CompositionTarget.Rendering -= OnRendering;
        foreach (var mesh in _meshes.Values)
        {
            mesh.Dispose();
        }

        _meshes.Clear();
        _wires?.Dispose();
        _markers?.Dispose();
        _flow?.Dispose();
        _flow = null;
        _renderer?.Dispose();
        _swapChain?.Dispose();
        _gpu?.Dispose();
        _wires = null;
        _markers = null;
        _renderer = null;
        _swapChain = null;
        _gpu = null;
    }

    // Solo se pinta cuando algo cambió: la escena quieta no gasta GPU.
    private void OnRendering(object? sender, object e)
    {
        if (!_dirty || _swapChain is null || _renderer is null)
        {
            return;
        }

        _dirty = false;
        try
        {
            if (_selfTest is null)
            {
                Paint(read: false);
                _swapChain.Present();
                if (_session?.Live.Running == true)
                {
                    _dirty = true;
                    if (_session.Mode == EditorMode.Measure) UpdateReading();
                }

                return;
            }

            if (_measure)
            {
                // El primer cuadro es la protoboard vacía, lo que ve el usuario al abrir; lo demás se mide con el cuadro ya presentado.
                Paint(read: false);
                _swapChain.Present();
                string firstFrame;
                using (var process = System.Diagnostics.Process.GetCurrentProcess())
                {
                    firstFrame = $"{(DateTime.Now - process.StartTime).TotalMilliseconds:0} (desde el arranque del proceso; {_selfTest.ElapsedMilliseconds} desde la ventana)";
                }

                DispatcherQueue.TryEnqueue(() => Measure(firstFrame));
                return;
            }

            // El segundo cuadro se lee antes de presentarlo: con flip model, tras Present el búfer 0 ya es el siguiente.
            byte[]? pixels = Paint(read: ++_framesPainted == 2);
            _swapChain.Present();
            if (pixels is null)
            {
                _dirty = true;
            }
            else
            {
                FinishSelfTest(pixels, _swapChain.Width, _swapChain.Height);
            }
        }
        catch (Exception ex) when (_selfTest is not null)
        {
            FailSelfTest(ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo pintar la escena: " + ex.Message;
        }
    }

    /// <summary>Pinta la escena en el búfer trasero (sin presentarla) y, si se pide, la devuelve como BGRA.</summary>
    private byte[]? Paint(bool read)
    {
        _swapChain!.Resize(PixelWidth(), PixelHeight(), Viewport.CompositionScaleX, Viewport.CompositionScaleY);
        _renderer!.Begin(_swapChain, _camera);
        DrawScene();
        _renderer.End();
        return read ? _swapChain.ReadPixels() : null;
    }

    /// <summary>La escena a <paramref name="width"/>×<paramref name="height"/> con fondo transparente, BGRA premultiplicada (Exportar PNG, Ctrl+C).</summary>
    private byte[] RenderScene(int width, int height, OrbitCamera? camera = null) =>
        _renderer!.RenderToTexture(width, height, camera ?? _camera, DrawScene);

    private void DrawScene()
    {
        if (_session is not null)
        {
            RebuildDynamicMeshes();
            _renderer!.Draw(MeshFor(BoardId), Matrix4x4.CreateTranslation(0, -Breadboard.SurfaceHeight, 0), NoTint);
            var snapshot = _session.Live.Snapshot;
            foreach (var instance in _session.Instances())
            {
                var world = Matrix4x4.CreateRotationY(instance.RotationDegrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(instance.Position);
                var tint = instance.Ghost ? GhostTint : instance.Selected ? SelectedTint : NoTint;
                // El LED que conduce se aclara con su corriente (emisivo); en sobrecorriente, blanco quemado.
                if (snapshot is not null && snapshot.Leds.TryGetValue(instance.Reference, out var led) && led.State != LedState.Off)
                {
                    float glow = led.State == LedState.Overload ? 2.5f : 0.3f + 1.4f * led.Brightness;
                    tint += new Vector4(glow, glow, glow, 0);
                }

                _renderer.Draw(MeshFor(instance.DefinitionId), world, tint);
            }

            if (_wires is not null)
            {
                _renderer.Draw(_wires, Matrix4x4.Identity, NoTint);
            }

            if (_markers is not null)
            {
                _renderer.Draw(_markers, Matrix4x4.Identity, NoTint);
            }

            RebuildFlowMesh();
            if (_flow is not null)
            {
                _renderer.Draw(_flow, Matrix4x4.Identity, NoTint);
            }

            var labels = _camera.Distance < LabelDistance ? _session.PinLabels().Select(l => (l.Text, l.Position)).ToList() : [];
            _renderer.DrawLabels(labels, 0.012f);
            _renderer.DrawLabels(_session.WarningIcons().Select(w => ("AVISO", w.Position)).ToList(), 0.018f);
            if (_session.ProbeB is { } probe && _session.TerminalPosition(probe) is { } at && _session.Reading is { } reading)
            {
                // Una línea por magnitud (V, A, Ω), de abajo arriba sobre la segunda punta.
                var parts = reading.Text.Split(" · ");
                _renderer.DrawLabels(parts.Select((text, i) => (text, at + Vec3.UnitY * (0.004f + 0.009f * (parts.Length - 1 - i)))).ToList(), 0.036f);
            }
        }
    }

    /// <summary>Cables (tubos) y marcas (red bajo el ratón y extremo del cable a medias) se rehacen cuando la sesión cambia.</summary>
    private void RebuildDynamicMeshes()
    {
        if (_session!.Revision == _sceneRevision)
        {
            return;
        }

        _sceneRevision = _session.Revision;
        _wires?.Dispose();
        _markers?.Dispose();
        var tubes = _session.Wires().Select(w => (TubeMesh.Build(w.Route, WireRadius, w.Selected ? SelectedTint * WireColorOf(w.Color) : WireColorOf(w.Color)), Vec3.Zero)).ToList();
        if (_session.PendingWire() is { } pending)
        {
            tubes.Add((TubeMesh.Build(pending.Route, WireRadius, WireColorOf(pending.Color)), Vec3.Zero));
        }

        _wires = tubes.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(tubes));
        var marks = _session.HoverNet.Select(h => (Marker(_session.Board.Position(h).ToNumerics(), 0.0016f, new Vector4(0.2f, 0.9f, 1f, 1f)), Vec3.Zero)).ToList();
        if (_session.WireStart is { } start && _session.TerminalPosition(start) is { } p)
        {
            marks.Add((Marker(p, 0.0024f, new Vector4(1f, 0.6f, 0.1f, 1f)), Vec3.Zero));
        }

        // Puntas del multímetro: roja y negra.
        foreach (var (probe, color) in new[] { (_session.ProbeA, new Vector4(0.9f, 0.15f, 0.15f, 1f)), (_session.ProbeB, new Vector4(0.1f, 0.1f, 0.1f, 1f)) })
        {
            if (probe is { } t && _session.TerminalPosition(t) is { } q)
            {
                marks.Add((Marker(q, 0.0024f, color), Vec3.Zero));
            }
        }

        foreach (var g in _session.GuideMarkers())
        {
            marks.Add((Marker(g, 0.0028f, GuideMarkColor), Vec3.Zero));
        }

        _markers = marks.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(marks));
    }

    /// <summary>Animación de corriente: puntos que recorren cada cable a una velocidad según I y con color según V (azul 0 V, rojo la máxima).</summary>
    private void RebuildFlowMesh()
    {
        _flow?.Dispose();
        _flow = null;
        if (FlowButton.IsChecked != true || _session!.Live.Snapshot is null)
        {
            return;
        }

        var flows = _session.Flows().ToList();
        float vmax = MathF.Max(1f, flows.Count == 0 ? 0 : flows.Max(f => MathF.Abs(f.Volts)));
        float seconds = (float)_flowClock.Elapsed.TotalSeconds;
        var dots = new List<(TriangleMesh, Vec3)>();
        foreach (var f in flows)
        {
            if (f.Amps == 0)
            {
                continue;
            }

            float s = Math.Clamp(MathF.Abs(f.Volts) / vmax, 0, 1);
            var color = Vector4.Lerp(new Vector4(0.2f, 0.4f, 1f, 1f), new Vector4(1f, 0.25f, 0.15f, 1f), s);
            float cyclesPerSecond = Math.Clamp(MathF.Abs(f.Amps) / 0.01f, 0.1f, 3f) * 0.25f;
            float offset = MathF.Sign(f.Amps) * seconds * cyclesPerSecond;
            int count = Math.Max(2, (int)MathF.Round(f.Route.Length / 0.005f));
            for (int k = 0; k < count; k++)
            {
                float t = (float)k / count + offset;
                t -= MathF.Floor(t);
                dots.Add((Cube(f.Route.At(t).ToNumerics(), 0.0012f, color), Vec3.Zero));
            }
        }

        _flow = dots.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(dots));
    }

    private static TriangleMesh Cube(Vec3 center, float size, Vector4 color)
    {
        float h = size / 2;
        var positions = new List<Vec3>();
        var normals = new List<Vec3>();
        var indices = new List<uint>();
        Vec3[] axes = [Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ];
        for (int a = 0; a < 3; a++)
        {
            Vec3 n = axes[a], u = axes[(a + 1) % 3], v = axes[(a + 2) % 3];
            foreach (float sign in new[] { 1f, -1f })
            {
                uint b = (uint)positions.Count;
                positions.AddRange([center + (n * sign - u - v) * h, center + (n * sign + u - v) * h, center + (n * sign + u + v) * h, center + (n * sign - u + v) * h]);
                normals.AddRange([n * sign, n * sign, n * sign, n * sign]);
                indices.AddRange([b, b + 1, b + 2, b, b + 2, b + 3]);
            }
        }

        return new TriangleMesh(positions, normals, Enumerable.Repeat(color, positions.Count).ToList(), indices);
    }

    private static Vector4 WireColorOf(string name)
    {
        foreach (var (n, r, g, b) in EditorSession.WireColors)
        {
            if (n == name)
            {
                return new Vector4(r, g, b, 1f);
            }
        }

        return new Vector4(0.6f, 0.6f, 0.6f, 1f);
    }

    /// <summary>Cuadrado plano justo sobre la superficie, para marcar un hueco o un pin.</summary>
    private static TriangleMesh Marker(Vec3 center, float size, Vector4 color)
    {
        float h = size / 2;
        var y = MathF.Max(center.Y, 0) + 0.0003f;
        Vec3[] positions = [new(center.X - h, y, center.Z - h), new(center.X - h, y, center.Z + h), new(center.X + h, y, center.Z + h), new(center.X + h, y, center.Z - h)];
        return new TriangleMesh(positions, [Vec3.UnitY, Vec3.UnitY, Vec3.UnitY, Vec3.UnitY], [color, color, color, color], [0u, 1u, 2u, 0u, 2u, 3u]);
    }

    private int PixelWidth() => (int)Math.Round(Viewport.ActualWidth * Viewport.CompositionScaleX);

    private int PixelHeight() => (int)Math.Round(Viewport.ActualHeight * Viewport.CompositionScaleY);

    private Ray RayAt(Point position)
    {
        float width = (float)Math.Max(1, Viewport.ActualWidth);
        float height = (float)Math.Max(1, Viewport.ActualHeight);
        return _camera.Ray((float)position.X / width * 2 - 1, 1 - (float)position.Y / height * 2, width / height);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        _lastPointer = point.Position;
        Viewport.CapturePointer(e.Pointer);
        if (point.Properties.IsLeftButtonPressed) _session?.PressAt(RayAt(point.Position), Screen(point.Position));
    }

    private static Point2 Screen(Point p) => new((float)p.X, (float)p.Y);

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        Point position = point.Position;
        float dx = (float)(position.X - _lastPointer.X);
        float dy = (float)(position.Y - _lastPointer.Y);
        _lastPointer = position;
        if (point.Properties.IsLeftButtonPressed)
        {
            // Pulsar sobre una pieza clavada y arrastrar la mueve (la sesión decide al superar el umbral); en el vacío, orbita.
            if (_session is null || !_session.MoveTo(RayAt(position), Screen(position))) _camera.Orbit(-dx * 0.01f, dy * 0.01f);
        }
        else if (point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed)
        {
            float height = (float)Math.Max(1, Viewport.ActualHeight);
            _camera.Pan(dx / height, dy / height);
        }
        else
        {
            if (_session is not null && _session.MoveCursor(RayAt(position)))
            {
                _dirty = true;
                if (_session.HoverWarning is { } warning) StatusText.Text = warning;
            }

            return;
        }

        _dirty = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Viewport.ReleasePointerCapture(e.Pointer);
        PointerPoint point = e.GetCurrentPoint(Viewport);
        // Un clic es soltar el izquierdo sin haber arrastrado; arrastrar es orbitar, salvo que se esté moviendo una pieza.
        if (_session is null || point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased || !_session.ReleaseAt(RayAt(point.Position), Screen(point.Position)))
        {
            return;
        }

        string? notice = _session.Notice;
        if (_session.Mode == EditorMode.Move)
        {
            _session.Cancel(); // No cabía donde se soltó: la pieza se queda donde estaba.
        }

        SyncModeButtons();
        Refresh(notice ?? (_session.Selected is { } s ? $"Seleccionado {s}: arrastra para mover, R gira, Supr borra." : _session.SelectedWire is { } w ? $"Cable {w} seleccionado: Supr borra." : null));
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        _camera.Zoom(e.GetCurrentPoint(Viewport).Properties.MouseWheelDelta / 120f);
        _dirty = true;
    }
}
