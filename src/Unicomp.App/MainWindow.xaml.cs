using System.Numerics;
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
    private int _sceneRevision = -1;
    private Point _lastPointer;
    private float _dragDistance;
    private bool _dirty = true;
    // dist\Unicomp\Unicomp.exe y dist\biblioteca van juntos.
    private readonly string _libraryDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "biblioteca"));
    private ComponentDefinition[] _components = [];
    private EditorSession? _session;
    // Autoprueba (--autoprueba): arma LED + resistencia + fuente en la Protoboard_830, simula, vuelca el segundo cuadro a dist\autoprueba.png, el esquema a dist\autoprueba.svg y sale.
    private readonly System.Diagnostics.Stopwatch? _selfTest;
    private int _framesPainted;
    private int _triangles;
    private string _selfTestReport = "";

    public MainWindow(bool selfTest)
    {
        _selfTest = selfTest ? System.Diagnostics.Stopwatch.StartNew() : null;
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
        SchematicPanel.Changed += () => { _session?.ViewsChanged(); Refresh(); };
        LoadCatalog();
        Viewport.Loaded += (_, _) => StartRendering();
        Viewport.SizeChanged += (_, _) => _dirty = true;
        Viewport.CompositionScaleChanged += (_, _) => _dirty = true;
        Closed += (_, _) => StopRendering();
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
            SchematicPanel.Views = _session.Views;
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
        WireButton.IsChecked = false;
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
        WireButton.IsChecked = _session.Mode == EditorMode.Wire;
        Refresh(_session.Mode == EditorMode.Wire ? "Modo cable: clic en un pin o hueco y clic en otro." : "Modo selección.");
    }

    private void OnRotateKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { _session?.Rotate(); Refresh(); args.Handled = true; }

    private void OnDeleteKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ShowSchematic.IsChecked == true) SchematicPanel.DeleteSelected();
        else _session?.DeleteSelected();
        Refresh();
        args.Handled = true;
    }

    private void OnCancelKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _session?.Cancel();
        WireButton.IsChecked = false;
        Refresh("Modo selección.");
        args.Handled = true;
    }

    private void OnUndoKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { _session?.Undo(); Refresh(); args.Handled = true; }

    private void OnRedoKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { _session?.Redo(); Refresh(); args.Handled = true; }

    private void OnOpenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { OnOpen(this, new RoutedEventArgs()); args.Handled = true; }

    private void OnSaveKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { OnSave(this, new RoutedEventArgs()); args.Handled = true; }

    private void OnViewChanged(object sender, RoutedEventArgs e)
    {
        if (SchematicPanel is null || ExportSvgButton is null)
        {
            return; // Checked del 3D salta dentro de InitializeComponent, antes de que existan los demás controles.
        }

        bool schematic = ShowSchematic.IsChecked == true;
        SchematicPanel.Visibility = schematic ? Visibility.Visible : Visibility.Collapsed;
        ExportSvgButton.Visibility = SchematicPanel.Visibility;
        _session?.Cancel();
        WireButton.IsChecked = false;
        Refresh(schematic
            ? "Esquema: clic en el catálogo añade, arrastra símbolos, arrastra de pin a pin para cablear, Supr borra, rueda acerca, botón central desplaza, Ctrl+Z/Y."
            : "3D: clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.");
    }

    private void OnExportSvg(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        // shortcut: ruta fija en dist\ en vez de FileSavePicker; se cambia cuando Daniel lo pida.
        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "esquema.svg"));
        try
        {
            File.WriteAllText(path, SvgWriter.Write(_session.Views.Circuit, _session.Views.Schematic, _session.Views.Catalog));
            StatusText.Text = $"Esquema exportado a {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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

            WireButton.IsChecked = false;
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

            // shortcut: la miniatura es el cuadro entero del visor; se reduce cuando haya galería de montajes.
            byte[]? thumbnail = null;
            if (_swapChain is not null && Paint(read: true) is { } pixels)
            {
                thumbnail = await EncodePngAsync(pixels, _swapChain.Width, _swapChain.Height);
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

        // Abrir un .unicomp cambia el CircuitViews de la sesión: el esquema pasa al nuevo.
        if (!ReferenceEquals(SchematicPanel.Views, _session.Views)) SchematicPanel.Views = _session.Views;
        RefreshGuide();
        SchematicPanel.Redraw();
        StatusText.Text = hint is null ? _session.Status + "." : $"{_session.Status}. {hint}";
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
            if (_selfTest is not null)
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

        var warnings = CircuitAnalysis.Warnings(views.Circuit, views.Catalog);
        if (warnings.Count != 0)
        {
            throw new InvalidDataException("Autoprueba: avisos inesperados: " + string.Join("; ", warnings.Select(w => w.Code)));
        }

        // (12 V - 1,8 V) / 1 kΩ ≈ 10 mA.
        var sim = CircuitAnalysis.Simulation(views.Circuit, views.Catalog);
        sim.Simulator.Step(1e-3);
        double milliamps = sim.Elements[views.Circuit.Components.First(c => c.DefinitionId == "LED_5mm_Rojo").Reference].Current * 1000;
        if (!sim.Simulator.Converged || milliamps < 9 || milliamps > 11)
        {
            throw new InvalidDataException($"Autoprueba: el LED da {milliamps:0.00} mA (se esperaban ≈10).");
        }

        string svg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog);
        File.WriteAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "autoprueba.svg")), svg);
        _selfTestReport = $"estado: {_session.Status}\nesquema: {symbols} simbolos, {schematicWires} cables, svg {svg.Length} caracteres\nled_mA: {milliamps:0.00}\navisos: 0\n";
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

    private static async Task<byte[]> EncodePngAsync(byte[] bgra, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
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
            string report = $"gpu: {_gpu!.AdapterName}\ncuadros: {_framesPainted}\ntriangulos: {_triangles}\nms: {_selfTest!.ElapsedMilliseconds}\npng: {width}x{height}\n{_selfTestReport}";
            File.WriteAllText(Path.Combine(dist, "autoprueba.txt"), report);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            FailSelfTest(ex);
        }
    }

    private static void FailSelfTest(Exception ex)
    {
        App.WriteError(ex.ToString());
        Environment.Exit(1);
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
        if (_session is not null)
        {
            RebuildDynamicMeshes();
            _renderer.Draw(MeshFor(BoardId), Matrix4x4.CreateTranslation(0, -Breadboard.SurfaceHeight, 0), NoTint);
            foreach (var instance in _session.Instances())
            {
                var world = Matrix4x4.CreateRotationY(instance.RotationDegrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(instance.Position);
                _renderer.Draw(MeshFor(instance.DefinitionId), world, instance.Ghost ? GhostTint : instance.Selected ? SelectedTint : NoTint);
            }

            if (_wires is not null)
            {
                _renderer.Draw(_wires, Matrix4x4.Identity, NoTint);
            }

            if (_markers is not null)
            {
                _renderer.Draw(_markers, Matrix4x4.Identity, NoTint);
            }

            if (_camera.Distance < LabelDistance)
            {
                _renderer.DrawLabels(_session.PinLabels().Select(l => (l.Text, l.Position)).ToList(), 0.008f);
            }
        }

        _renderer.End();
        return read ? _swapChain.ReadPixels() : null;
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
        var tubes = _session.Wires().Select(w => (TubeMesh.Build(w.Route, WireRadius, WireColorOf(w.Color)), Vec3.Zero)).ToList();
        _wires = tubes.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(tubes));
        var marks = _session.HoverNet.Select(h => (Marker(_session.Board.Position(h).ToNumerics(), 0.0016f, new Vector4(0.2f, 0.9f, 1f, 1f)), Vec3.Zero)).ToList();
        if (_session.WireStart is { } start && _session.TerminalPosition(start) is { } p)
        {
            marks.Add((Marker(p, 0.0024f, new Vector4(1f, 0.6f, 0.1f, 1f)), Vec3.Zero));
        }

        foreach (var g in _session.GuideMarkers())
        {
            marks.Add((Marker(g, 0.0028f, GuideMarkColor), Vec3.Zero));
        }

        _markers = marks.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(marks));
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
        _lastPointer = e.GetCurrentPoint(Viewport).Position;
        _dragDistance = 0;
        Viewport.CapturePointer(e.Pointer);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        Point position = point.Position;
        float dx = (float)(position.X - _lastPointer.X);
        float dy = (float)(position.Y - _lastPointer.Y);
        _lastPointer = position;
        _dragDistance += MathF.Abs(dx) + MathF.Abs(dy);
        if (point.Properties.IsLeftButtonPressed)
        {
            _camera.Orbit(-dx * 0.01f, dy * 0.01f);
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
            }

            return;
        }

        _dirty = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Viewport.ReleasePointerCapture(e.Pointer);
        PointerPoint point = e.GetCurrentPoint(Viewport);
        // Un clic es soltar el izquierdo sin haber arrastrado; arrastrar es orbitar.
        if (_session is null || _dragDistance > 4 || point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        _session.Click(RayAt(point.Position));
        WireButton.IsChecked = _session.Mode == EditorMode.Wire;
        Refresh(_session.Selected is { } s ? $"Seleccionado {s}: R gira, Supr borra." : null);
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        _camera.Zoom(e.GetCurrentPoint(Viewport).Properties.MouseWheelDelta / 120f);
        _dirty = true;
    }
}
