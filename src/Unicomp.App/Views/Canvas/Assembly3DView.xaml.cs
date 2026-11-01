using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services;
using Unicomp.App.Gpu;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Canvas;

/// <summary>Pinta la escena 3D (protoboard, piezas, cables, marcas y rótulos) y traduce el ratón a la sesión y a la cámara.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Los recursos de la GPU se liberan en Unloaded.")]
internal sealed partial class Assembly3DView : UserControl, IEditorView
{
    private const string BoardId = "Protoboard_830";
    private const float LabelDistance = 0.12f;
    private const float WireRadius = 0.0006f;
    private static readonly Vector4 NoTint = Vector4.One;
    private static readonly Vector4 SelectedTint = new(1.4f, 1.3f, 0.7f, 1f);
    private static readonly Vector4 GhostTint = new(0.6f, 1.4f, 0.7f, 1f);
    private readonly PointerGestures _gestures = new();
    private readonly Dictionary<string, GpuMesh> _meshes = [];
    private readonly System.Diagnostics.Stopwatch _flowClock = System.Diagnostics.Stopwatch.StartNew();
    private EditorServices? _services;
    private GpuDevice? _gpu;
    private CompositionSwapChain? _swapChain;
    private SceneRenderer? _renderer;
    private GpuMesh? _wires;
    private GpuMesh? _markers;
    private GpuMesh? _flow;
    private int _sceneRevision = -1;
    private bool _dirty = true;
    private bool _rendering;

    public Assembly3DView()
    {
        InitializeComponent();
        Viewport.Loaded += (_, _) => StartRendering();
        Viewport.SizeChanged += (_, _) => _dirty = true;
        Viewport.CompositionScaleChanged += (_, _) => _dirty = true;
    }

    public OrbitCamera Camera { get; } = new();

    /// <summary>Puntos que recorren los cables con la corriente (botón Corriente).</summary>
    public bool AnimateFlow { get; set; }

    /// <summary>Si vale N, el N-ésimo cuadro pintado se lee antes de presentarlo y llega por <see cref="FrameCaptured"/> (autoprueba y medición).</summary>
    public int CaptureFrame { get; set; }

    public event Action<byte[], int, int>? FrameCaptured;

    /// <summary>Se presentó un cuadro con la simulación en marcha: la ventana refresca lo que lee de la instantánea.</summary>
    public event Action? Painted;

    /// <summary>Con un manejador, cualquier error de la GPU va aquí en vez de a la barra de estado (la autoprueba sale con 1).</summary>
    public event Action<Exception>? Failed;

    /// <summary>Arrancó la GPU: la autoprueba monta su escena aquí.</summary>
    public event Action? Started;

    public bool Ready => _swapChain is not null;

    /// <summary>Tamaño del lienzo en píxeles físicos.</summary>
    public int SurfaceWidth => _swapChain?.Width ?? 0;

    public int SurfaceHeight => _swapChain?.Height ?? 0;

    public string AdapterName => _gpu?.AdapterName ?? "";

    public int FramesPainted { get; private set; }

    /// <summary>Veces que corrió <see cref="OnRendering"/>: la autoprueba comprueba que en Esquema no avanza (fallo 3 del repaso).</summary>
    public int RenderingTicks { get; private set; }

    /// <summary>
    /// A la vista y pintando. Apagado (vista Esquema), el SwapChainPanel se oculta, <c>_dirty</c> se apaga y
    /// <c>CompositionTarget.Rendering</c> se desengancha; la GPU y las mallas siguen vivas para el render fuera de pantalla.
    /// </summary>
    public bool Active
    {
        get => Viewport.Visibility == Visibility.Visible;
        set
        {
            Viewport.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            _dirty = value;
            Hook(value && _swapChain is not null);
        }
    }

    /// <summary>Triángulos subidos a la GPU hasta ahora.</summary>
    public int Triangles { get; private set; }

    public void Attach(EditorServices services)
    {
        _services = services;
        _dirty = true;
    }

    public void Invalidate() => _dirty = true;

    private EditorSession? Session => _services?.Session;

    private void StartRendering()
    {
        try
        {
            _gpu = GpuDevice.Create();
            _swapChain = new CompositionSwapChain(_gpu, PixelWidth(), PixelHeight(), Viewport.CompositionScaleX, Viewport.CompositionScaleY);
            _renderer = new SceneRenderer(_gpu) { Background = ThemeResources.Vector("CanvasColor") };
            SwapChainPanelNative.SetSwapChain(Viewport, _swapChain.NativeSwapChain);
            Hook(Active);
            _services?.Shell.Hint($"GPU: {_gpu.AdapterName}. Clic en el catálogo para colocar; arrastra para orbitar, la rueda acerca, el botón derecho desplaza.");
            Started?.Invoke();
        }
        catch (Exception ex) when (Failed is not null)
        {
            Failed(ex);
        }
        catch (InvalidOperationException ex)
        {
            StopRendering();
            App.WriteError(ex.ToString());
            _services?.Shell.Notify(NotificationSeverity.Error, "No se pudo iniciar Direct3D", ex.Message);
        }
    }

    private void Hook(bool on)
    {
        if (on == _rendering)
        {
            return;
        }

        _rendering = on;
        if (on) CompositionTarget.Rendering += OnRendering; else CompositionTarget.Rendering -= OnRendering;
    }

    public void StopRendering()
    {
        Hook(false);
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
        RenderingTicks++;
        // Recién mostrado tras Esquema, el panel aún no tiene tamaño: se espera al siguiente cuadro.
        if (!_dirty || _swapChain is null || _renderer is null || PixelWidth() == 0 || PixelHeight() == 0)
        {
            return;
        }

        _dirty = false;
        try
        {
            // El cuadro pedido se lee antes de presentarlo: con flip model, tras Present el búfer 0 ya es el siguiente.
            byte[]? pixels = Paint(read: CaptureFrame > 0 && ++FramesPainted == CaptureFrame);
            _swapChain.Present();
            if (pixels is not null)
            {
                FrameCaptured?.Invoke(pixels, _swapChain.Width, _swapChain.Height);
                return;
            }

            if (CaptureFrame > 0)
            {
                _dirty = true;
            }
            else if (Session?.Live.Running == true)
            {
                _dirty = true;
                Painted?.Invoke();
            }
        }
        catch (Exception ex) when (Failed is not null)
        {
            Failed(ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            App.WriteError(ex.ToString());
            _services?.Shell.Notify(NotificationSeverity.Error, "No se pudo pintar la escena", ex.Message);
        }
    }

    /// <summary>Pinta la escena en el búfer trasero (sin presentarla) y, si se pide, la devuelve como BGRA.</summary>
    public byte[]? Paint(bool read)
    {
        // Oculto (vista Esquema) el panel mide 0: la miniatura de Guardar se pinta al último tamaño.
        if (PixelWidth() > 0 && PixelHeight() > 0)
        {
            _swapChain!.Resize(PixelWidth(), PixelHeight(), Viewport.CompositionScaleX, Viewport.CompositionScaleY);
        }

        _renderer!.Begin(_swapChain!, Camera);
        DrawScene();
        _renderer.End();
        return read ? _swapChain!.ReadPixels() : null;
    }

    public void Present(uint syncInterval = 1) => _swapChain!.Present(syncInterval);

    /// <summary>La escena a <paramref name="width"/>×<paramref name="height"/> con fondo transparente, BGRA premultiplicada (Exportar PNG, Ctrl+C).</summary>
    public byte[] RenderScene(int width, int height, OrbitCamera? camera = null) =>
        _renderer!.RenderToTexture(width, height, camera ?? Camera, DrawScene);

    /// <summary>Lee y sube a la GPU todas las mallas del catálogo (lo que B2 necesita en frío).</summary>
    public void PreloadMeshes()
    {
        foreach (var c in Session!.Views.Catalog.Components)
        {
            if (c.File is not null) MeshFor(c.Id);
        }
    }

    /// <summary>Una pieza sola en tres cuartos, encuadrada por sus <see cref="ComponentDefinition.Bounds"/>, a <paramref name="size"/>² con fondo transparente (miniaturas, B2).</summary>
    public byte[] RenderComponent(ComponentDefinition definition, int size)
    {
        GpuMesh mesh = MeshFor(definition);
        var camera = new OrbitCamera();
        camera.Frame(definition.Bounds ?? throw new InvalidDataException($"{definition.Id} no trae sizeMm y minMm en el catálogo."));
        return _renderer!.RenderToTexture(size, size, camera, () => _renderer.Draw(mesh, Matrix4x4.Identity, NoTint));
    }

    private GpuMesh MeshFor(string id) => _meshes.TryGetValue(id, out var mesh) ? mesh : MeshFor(Session!.Views.Catalog.Get(id));

    private GpuMesh MeshFor(ComponentDefinition component)
    {
        if (_meshes.TryGetValue(component.Id, out var mesh))
        {
            return mesh;
        }

        var triangles = TriangleMesh.FromGlb(GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, component.File!)));
        Triangles += triangles.Indices.Count / 3;
        mesh = _renderer!.Upload(triangles);
        _meshes[component.Id] = mesh;
        return mesh;
    }

    private void DrawScene()
    {
        if (Session is not { } session)
        {
            return;
        }

        RebuildDynamicMeshes();
        _renderer!.Draw(MeshFor(BoardId), Matrix4x4.CreateTranslation(0, -Breadboard.SurfaceHeight, 0), NoTint);
        var snapshot = session.Live.Snapshot;
        foreach (var instance in session.Instances())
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

        var labels = Camera.Distance < LabelDistance ? session.PinLabels().Select(l => (l.Text, l.Position)).ToList() : [];
        _renderer.DrawLabels(labels, 0.012f);
        _renderer.DrawLabels(session.WarningIcons().Select(w => ("AVISO", w.Position)).ToList(), 0.018f);
        if (session.ProbeB is { } probe && session.TerminalPosition(probe) is { } at && session.Reading is { } reading)
        {
            // Una línea por magnitud (V, A, Ω), de abajo arriba sobre la segunda punta.
            var parts = reading.Text.Split(" · ");
            _renderer.DrawLabels(parts.Select((text, i) => (text, at + Vec3.UnitY * (0.004f + 0.009f * (parts.Length - 1 - i)))).ToList(), 0.036f);
        }
    }

    /// <summary>Cables (tubos) y marcas (red bajo el ratón y extremo del cable a medias) se rehacen cuando la sesión cambia.</summary>
    private void RebuildDynamicMeshes()
    {
        var session = Session!;
        if (session.Revision == _sceneRevision)
        {
            return;
        }

        _sceneRevision = session.Revision;
        _wires?.Dispose();
        _markers?.Dispose();
        var tubes = session.Wires().Select(w => (TubeMesh.Build(w.Route, WireRadius, w.Selected ? SelectedTint * WireColorOf(w.Color) : WireColorOf(w.Color)), Vec3.Zero)).ToList();
        if (session.PendingWire() is { } pending)
        {
            tubes.Add((TubeMesh.Build(pending.Route, WireRadius, WireColorOf(pending.Color)), Vec3.Zero));
        }

        _wires = tubes.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(tubes));
        var marks = session.HoverNet.Select(h => (Marker(session.Board.Position(h).ToNumerics(), 0.0016f, ThemeResources.Vector("NetHighlightColor")), Vec3.Zero)).ToList();
        if (session.WireStart is { } start && session.TerminalPosition(start) is { } p)
        {
            marks.Add((Marker(p, 0.0024f, ThemeResources.Vector("PendingColor")), Vec3.Zero));
        }

        // Puntas del multímetro: roja y negra.
        foreach (var (probe, color) in new[] { (session.ProbeA, ThemeResources.Vector("ProbePlusColor")), (session.ProbeB, ThemeResources.Vector("ProbeMinusColor")) })
        {
            if (probe is { } t && session.TerminalPosition(t) is { } q)
            {
                marks.Add((Marker(q, 0.0024f, color), Vec3.Zero));
            }
        }

        foreach (var g in session.GuideMarkers())
        {
            marks.Add((Marker(g, 0.0028f, ThemeResources.Vector("GuideMarkerColor")), Vec3.Zero));
        }

        _markers = marks.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(marks));
    }

    /// <summary>Animación de corriente: puntos que recorren cada cable a una velocidad según I y con color según V (azul 0 V, rojo la máxima).</summary>
    private void RebuildFlowMesh()
    {
        _flow?.Dispose();
        _flow = null;
        if (!AnimateFlow || Session!.Live.Snapshot is null)
        {
            return;
        }

        var flows = Session.Flows().ToList();
        float vmax = MathF.Max(1f, flows.Count == 0 ? 0 : flows.Max(f => MathF.Abs(f.Volts)));
        float seconds = (float)_flowClock.Elapsed.TotalSeconds;
        var dots = new List<(TriangleMesh, Vec3)>();
        Vector4 low = ThemeResources.Vector("FlowLowColor"), high = ThemeResources.Vector("FlowHighColor");
        foreach (var f in flows)
        {
            if (f.Amps == 0)
            {
                continue;
            }

            float s = Math.Clamp(MathF.Abs(f.Volts) / vmax, 0, 1);
            var color = Vector4.Lerp(low, high, s);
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

    private static Vector4 WireColorOf(string name) => ThemeResources.Vector(ThemeResources.WireKey(name) + "Color");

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
        return Camera.Ray((float)position.X / width * 2 - 1, 1 - (float)position.Y / height * 2, width / height);
    }

    private static Point2 Screen(Point p) => new((float)p.X, (float)p.Y);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        _gestures.Press(Screen(point.Position));
        Viewport.CapturePointer(e.Pointer);
        if (point.Properties.IsLeftButtonPressed) Session?.PressAt(RayAt(point.Position), Screen(point.Position));
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        Point position = point.Position;
        var (gesture, dx, dy) = _gestures.Move(Screen(position), point.Properties.IsLeftButtonPressed, point.Properties.IsRightButtonPressed, point.Properties.IsMiddleButtonPressed);
        if (point.Properties.IsLeftButtonPressed)
        {
            // Pulsar sobre una pieza clavada y arrastrar la mueve (la sesión decide al superar el umbral); en el vacío, orbita.
            if (Session is { } s && s.MoveTo(RayAt(position), Screen(position))) _dirty = true;
            else if (gesture == CameraGesture.Orbit) { Camera.Orbit(-dx * 0.01f, dy * 0.01f); _dirty = true; }
        }
        else if (gesture == CameraGesture.Pan)
        {
            float height = (float)Math.Max(1, Viewport.ActualHeight);
            Camera.Pan(dx / height, dy / height);
            _dirty = true;
        }
        else if (Session is { } session && session.MoveCursor(RayAt(position)))
        {
            _dirty = true;
            if (session.HoverWarning is { } warning) _services!.Shell.Hint(warning);
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Viewport.ReleasePointerCapture(e.Pointer);
        bool dragged = _gestures.Dragged;
        _gestures.Release();
        PointerPoint point = e.GetCurrentPoint(Viewport);
        if (Session is not { } session)
        {
            return;
        }

        // Clic derecho sin arrastre (arrastrar con él desplaza): selecciona lo que haya debajo y abre su menú.
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased)
        {
            if (dragged || session.Mode != EditorMode.Select)
            {
                return;
            }

            session.SelectAt(RayAt(point.Position));
            _services!.Shell.Refresh();
            _services.Shell.ShowContextMenu(session.SelectedWire is not null ? ContextTarget.Wire : session.Selected is not null ? ContextTarget.Component : ContextTarget.Empty, Viewport, point.Position);
            return;
        }

        // Un clic es soltar el izquierdo sin haber arrastrado; arrastrar es orbitar, salvo que se esté moviendo una pieza.
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased || !session.ReleaseAt(RayAt(point.Position), Screen(point.Position)))
        {
            return;
        }

        string? notice = session.Notice;
        if (session.Mode == EditorMode.Move)
        {
            session.Cancel(); // No cabía donde se soltó: la pieza se queda donde estaba.
        }

        _services!.Shell.Refresh(notice ?? (session.Selected is { } s ? $"Seleccionado {s}: arrastra para mover, R gira, Supr borra." : session.SelectedWire is { } w ? $"Cable {w} seleccionado: Supr borra." : null));
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        Camera.Zoom(e.GetCurrentPoint(Viewport).Properties.MouseWheelDelta / 120f);
        _dirty = true;
    }

    // Arrastre desde el catálogo: la sesión ya está colocando (MainWindow.OnCatalogDragStarted); el fantasma sigue al puntero.
    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (Session is not { Mode: EditorMode.Place } session)
        {
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        if (session.MoveCursor(RayAt(e.GetPosition(Viewport)))) _dirty = true;
    }

    private void OnDrop(object sender, DragEventArgs e) => DropAt(e.GetPosition(Viewport));

    /// <summary>Soltar sobre un hueco coloca por el mismo camino que el clic; si no cabe, el fantasma sigue y la barra dice por qué.</summary>
    public void DropAt(Point position)
    {
        if (Session is not { Mode: EditorMode.Place } session)
        {
            return;
        }

        var ray = RayAt(position);
        session.MoveCursor(ray);
        session.Click(ray);
        _dirty = true;
        _services!.Shell.Refresh(session.Notice ?? (session.Selected is { } s ? $"{s} colocado: arrastra para mover, R gira, Supr borra." : null));
    }

    /// <summary>Punto de pantalla (DIP, respecto al lienzo) de un punto del mundo con la cámara actual; la autoprueba suelta ahí.</summary>
    public Point ScreenPoint(Vec3 world)
    {
        float width = (float)Math.Max(1, Viewport.ActualWidth);
        float height = (float)Math.Max(1, Viewport.ActualHeight);
        var clip = Vector4.Transform(new Vector4(world, 1), Camera.View * Camera.Projection(width / height));
        return new Point((clip.X / clip.W + 1) / 2 * width, (1 - clip.Y / clip.W) / 2 * height);
    }
}
