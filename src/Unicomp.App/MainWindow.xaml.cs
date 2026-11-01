using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Gpu;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Windows.Foundation;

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

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        ApplyCaptionColors();
        if (Content is FrameworkElement root)
        {
            root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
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
            _components = LibraryCatalog.Read(path).Components
                .OrderBy(c => c.Category, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal).ToArray();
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

    private void OnCatalogSelected(object sender, SelectionChangedEventArgs e)
    {
        int index = CatalogList.SelectedIndex;
        if (_model is null || index < 0 || index >= _components.Length)
        {
            return;
        }

        var component = _components[index];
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
        }
        catch (InvalidOperationException ex)
        {
            StopRendering();
            App.WriteError(ex.ToString());
            StatusText.Text = "No se pudo iniciar Direct3D: " + ex.Message;
        }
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
        _swapChain.Resize(PixelWidth(), PixelHeight(), Viewport.CompositionScaleX, Viewport.CompositionScaleY);
        _model.Draw(_swapChain, _camera);
        _swapChain.Present();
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
