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
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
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
    private LibraryComponent[] _components = [];
    private EditorSession? _session;
    // Autoprueba (--autoprueba): clava un FC-51 en la Protoboard_830, vuelca el segundo cuadro a dist\autoprueba.png y sale.
    private readonly System.Diagnostics.Stopwatch? _selfTest;
    private int _framesPainted;
    private int _triangles;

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
            _session = new EditorSession(library.ToComponentCatalog());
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

    private void OnDeleteKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { _session?.DeleteSelected(); Refresh(); args.Handled = true; }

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

    /// <summary>Repinta y pone en la barra de estado el contador y, si se da, una pista.</summary>
    private void Refresh(string? hint = null)
    {
        _dirty = true;
        if (_session is not null)
        {
            StatusText.Text = hint is null ? _session.Status + "." : $"{_session.Status}. {hint}";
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

        var hole = _session.Board.Position(new Hole("c", 30)).ToNumerics();
        var ray = new Ray(hole + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        _session.BeginPlace("FC-51");
        _session.MoveCursor(ray);
        _session.Click(ray);
        // Un cable amarillo de c20 a c40 y la cámara cerca para que salgan también el tubo y las etiquetas de los pines.
        _session.BeginWire();
        _session.WireColor = "amarillo";
        foreach (int column in new[] { 20, 40 })
        {
            var h = _session.Board.Position(new Hole("c", column)).ToNumerics();
            _session.Click(new Ray(h + Vec3.UnitY * 0.1f, -Vec3.UnitY));
        }

        if (_session.Views.Circuit.Components.Count != 1 || _session.Views.Layout.Wires.Count != 1)
        {
            throw new InvalidDataException("La autoprueba no pudo clavar el FC-51 o tender el cable.");
        }

        _camera.Distance = 0.1f;
        _dirty = true;
    }

    private GpuMesh MeshFor(string id)
    {
        if (_meshes.TryGetValue(id, out var mesh))
        {
            return mesh;
        }

        var component = Array.Find(_components, c => c.Id == id) ?? throw new InvalidDataException($"El catálogo no trae {id}.");
        var triangles = TriangleMesh.FromGlb(GlbReader.Read(Path.Combine(_libraryDir, component.File)));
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
            string report = $"gpu: {_gpu!.AdapterName}\ncuadros: {_framesPainted}\ntriangulos: {_triangles}\nms: {_selfTest!.ElapsedMilliseconds}\npng: {width}x{height}\nestado: {_session!.Status}\n";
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
