using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Gpu;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Unicomp.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Los recursos de la GPU se liberan en Closed.")]
internal sealed partial class MainWindow : Window
{
    private readonly OrbitCamera _camera = new();
    private GpuDevice? _gpu;
    private CompositionSwapChain? _swapChain;
    private ModelRenderer? _model;
    private Point _lastPointer;
    private bool _dirty = true;
    // dist\Unicomp\Unicomp.exe y dist\biblioteca van juntos.
    private readonly string _libraryDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "biblioteca"));
    private LibraryComponent[] _components = [];
    // Montaje en edición: el esquema edita por CircuitViews; el visor 3D aún solo previsualiza un GLB.
    private CircuitViews? _views;
    // Autoprueba (--autoprueba): pinta FC-51 sobre la Protoboard_830, vuelca el segundo cuadro a dist\autoprueba.png y sale.
    private readonly System.Diagnostics.Stopwatch? _selfTest;
    private int _framesPainted;
    private int _triangles;
    private int _svgBytes;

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

        SchematicPanel.Status += text => StatusText.Text = text;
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
            var library = LibraryCatalog.Read(path);
            _components = library.Components
                .OrderBy(c => c.Category, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal).ToArray();
            _views = new CircuitViews(library.ToComponentCatalog());
            SchematicPanel.Views = _views;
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

    private void OnCatalogClicked(object sender, ItemClickEventArgs e)
    {
        int index = CatalogList.Items.IndexOf(e.ClickedItem);
        if (index < 0 || index >= _components.Length)
        {
            return;
        }

        var component = _components[index];
        if (ShowSchematic.IsChecked == true)
        {
            if (_views is null)
            {
                return;
            }

            string reference = _views.AddComponent(component.Id);
            SchematicPanel.Redraw();
            StatusText.Text = $"{reference} ({component.Name}) añadido al esquema; arrastra desde un pin a otro para cablear.";
            return;
        }

        if (_model is null)
        {
            return;
        }

        try
        {
            var mesh = TriangleMesh.FromGlb(GlbReader.Read(Path.Combine(_libraryDir, component.File)));
            _model.SetMesh(mesh);
            _dirty = true;
            var size = (mesh.Max - mesh.Min) * 1000f;
            StatusText.Text = $"{component.Name}: {mesh.Indices.Count / 3:N0} triángulos, {size.X:0.0} × {size.Y:0.0} × {size.Z:0.0} mm, {component.Bytes / 1024:N0} KB.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            App.WriteError(ex.ToString());
            StatusText.Text = $"No se pudo cargar {component.File}: {ex.Message}";
        }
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
        StatusText.Text = schematic
            ? "Esquema: clic en el catálogo añade, arrastra símbolos, arrastra de pin a pin para cablear, Supr borra, rueda acerca, botón central desplaza, Ctrl+Z/Y."
            : "Arrastra con el botón izquierdo para orbitar, la rueda acerca y el botón derecho o central desplaza.";
    }

    private void OnExportSvg(object sender, RoutedEventArgs e)
    {
        if (_views is null)
        {
            return;
        }

        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "esquema.svg"));
        try
        {
            File.WriteAllText(path, SvgWriter.Write(_views.Circuit, _views.Schematic, _views.Catalog));
            StatusText.Text = $"Esquema exportado a {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"No se pudo escribir {path}: {ex.Message}";
        }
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
            _model = new ModelRenderer(_gpu);
            SwapChainPanelNative.SetSwapChain(Viewport, _swapChain.NativeSwapChain);
            StatusText.Text = $"GPU: {_gpu.AdapterName}. Arrastra con el botón izquierdo para orbitar, la rueda acerca y el botón derecho o central desplaza.";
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
        CatalogList.SelectedIndex = Array.FindIndex(_components, c => c.Id == "FC-51");
        var board = LoadMesh("Protoboard_830");
        var module = LoadMesh("FC-51");
        // El módulo apoyado sobre la protoboard, centrado.
        var offset = (board.Min + board.Max - module.Min - module.Max) * 0.5f;
        offset.Y = board.Max.Y - module.Min.Y;
        var scene = TriangleMesh.Combine([(board, System.Numerics.Vector3.Zero), (module, offset)]);
        _triangles = scene.Indices.Count / 3;
        _model!.SetMesh(scene);
        _dirty = true;

        // Y el esquema: fuente, resistencia y LED cableados por CircuitViews, pintados en el Canvas y exportados a SVG.
        var views = _views ?? throw new InvalidDataException("No hay CircuitViews: falló el puente del catálogo.");
        string v = views.AddComponent("Fuente_12V_5A");
        string r = views.AddComponent("Resistencia_330");
        string led = views.AddComponent("LED_5mm_Rojo");
        views.Connect(new Core.Circuit.PinRef(v, "+V1"), new Core.Circuit.PinRef(r, "1"), "rojo");
        views.Connect(new Core.Circuit.PinRef(r, "2"), new Core.Circuit.PinRef(led, "A"));
        views.Connect(new Core.Circuit.PinRef(led, "K"), new Core.Circuit.PinRef(v, "-V1"), "negro");
        SchematicPanel.Redraw();
        string svg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog);
        File.WriteAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "autoprueba.svg")), svg);
        _svgBytes = svg.Length;
        if (views.Schematic.Wires.Count != 3 || views.Layout.Wires.Count != 3)
        {
            throw new InvalidDataException($"El esquema tiene {views.Schematic.Wires.Count} cables y el 3D {views.Layout.Wires.Count}; se esperaban 3 y 3.");
        }
    }

    private TriangleMesh LoadMesh(string id)
    {
        var component = Array.Find(_components, c => c.Id == id) ?? throw new InvalidDataException($"El catálogo no trae {id}.");
        return TriangleMesh.FromGlb(GlbReader.Read(Path.Combine(_libraryDir, component.File)));
    }

    private async void FinishSelfTest(byte[] bgra, int width, int height)
    {
        try
        {
            string dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
            using var stream = new InMemoryRandomAccessStream();
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
            await encoder.FlushAsync();
            stream.Seek(0);
            await using (FileStream file = File.Create(Path.Combine(dist, "autoprueba.png")))
            {
                await stream.AsStreamForRead().CopyToAsync(file);
            }

            string report = $"gpu: {_gpu!.AdapterName}\ncuadros: {_framesPainted}\ntriangulos: {_triangles}\nms: {_selfTest!.ElapsedMilliseconds}\npng: {width}x{height}\nsvg: {_svgBytes} caracteres, {_views!.Schematic.Symbols.Count} simbolos, {_views.Schematic.Wires.Count} cables\n";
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
        _model?.Dispose();
        _swapChain?.Dispose();
        _gpu?.Dispose();
        _model = null;
        _swapChain = null;
        _gpu = null;
    }

    // Solo se pinta cuando algo cambió: el modelo quieto no gasta GPU.
    private void OnRendering(object? sender, object e)
    {
        if (!_dirty || _swapChain is null || _model is null)
        {
            return;
        }

        _dirty = false;
        try
        {
            _swapChain.Resize(PixelWidth(), PixelHeight(), Viewport.CompositionScaleX, Viewport.CompositionScaleY);
            _model.Draw(_swapChain, _camera);
            if (_selfTest is null)
            {
                _swapChain.Present();
                return;
            }

            // El segundo cuadro se lee antes de presentarlo: con flip model, tras Present el búfer 0 ya es el siguiente.
            byte[]? pixels = ++_framesPainted == 2 && _triangles > 0 ? _swapChain.ReadPixels() : null;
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
    }

    private int PixelWidth() => (int)Math.Round(Viewport.ActualWidth * Viewport.CompositionScaleX);

    private int PixelHeight() => (int)Math.Round(Viewport.ActualHeight * Viewport.CompositionScaleY);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _lastPointer = e.GetCurrentPoint(Viewport).Position;
        Viewport.CapturePointer(e.Pointer);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        Point position = point.Position;
        float dx = (float)(position.X - _lastPointer.X);
        float dy = (float)(position.Y - _lastPointer.Y);
        _lastPointer = position;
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
            return;
        }

        _dirty = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) => Viewport.ReleasePointerCapture(e.Pointer);

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        _camera.Zoom(e.GetCurrentPoint(Viewport).Properties.MouseWheelDelta / 120f);
        _dirty = true;
    }
}
