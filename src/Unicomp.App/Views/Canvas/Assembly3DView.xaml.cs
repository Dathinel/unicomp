using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Onboarding;
using Unicomp.App.Services.Sound;
using Unicomp.App.Services.Thumbnails;
using Unicomp.App.Services.Settings;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.App.Services.Capture;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Windows.ApplicationModel.DataTransfer;
using Unicomp.Core.Warnings;
using Windows.Foundation;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Canvas;

/// <summary>Pinta la escena 3D (protoboard, piezas, cables, marcas y rótulos) y traduce el ratón a la sesión y a la cámara.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Los recursos de la GPU se liberan en Unloaded.")]
internal sealed partial class Assembly3DView : UserControl, IEditorView
{
    internal const string BoardId = "Protoboard_830";
    private const float LabelDistance = 0.12f;
    private const float WireRadius = 0.0006f;
    private const float BoardLabelWidth = 4 * Breadboard.Pitch;
    // Algo mayor que el rótulo de un pin (12 mm): con una docena de resistencias juntas, el de 24 mm de la lectura las tapaba.
    private const float ReferenceLabelWidth = 0.014f;
    private const float WarningIconWidth = 0.028f;
    private const float SmokeIconWidth = 0.022f;
    private static readonly Vector4 NoTint = Vector4.One;
    private static readonly Vector4 SelectedTint = new(1.4f, 1.3f, 0.7f, 1f);
    private static readonly Vector4 GhostTint = new(0.6f, 1.4f, 0.7f, 1f);
    // El LED quemado (C3) se apaga y se oscurece; la resistencia por encima de su potencia suma un brillo rojo de calor.
    private static readonly Vector4 BurntTint = new(0.3f, 0.3f, 0.3f, 1f);
    private static readonly Vector4 HeatTint = new(0.9f, 0.05f, 0.02f, 0f);
    // Comparar versiones (E2): verde lo añadido, ámbar lo cambiado, rojo fantasma lo quitado.
    private static readonly Vector4 AddedTint = new(0.5f, 1.6f, 0.6f, 1f);
    private static readonly Vector4 ChangedTint = new(1.5f, 1.15f, 0.4f, 1f);
    private static readonly Vector4 RemovedTint = new(1.6f, 0.35f, 0.35f, 1f);

    /// <summary>La comparación con una versión que se está viendo (panel Equipo), o null.</summary>
    public Views.Team.DiffOverlay? Diff { get; set; }

    /// <summary>Las chinchetas de los comentarios abiertos (§8.2), o null.</summary>
    public Func<IReadOnlyList<Unicomp.Core.Collab.CommentPin>>? CommentPins { get; set; }

    /// <summary>Piezas teñidas por la comparación en el último cuadro (añadidas, cambiadas y quitadas; la autoprueba lo mira).</summary>
    public int DiffTinted { get; private set; }

    /// <summary>Cables quitados pintados en fantasma al comparar (la autoprueba lo mira).</summary>
    public int GhostWiresPainted { get; private set; }

    private (Views.Team.DiffOverlay Diff, List<Core.Layout3D.WireRoute> Routes)? _ghosts;

    /// <summary>Las rutas de los cables quitados, calculadas una vez por comparación con el montaje de la versión.</summary>
    private List<Core.Layout3D.WireRoute> GhostWires(Views.Team.DiffOverlay diff)
    {
        if (_ghosts is { } cached && ReferenceEquals(cached.Diff.Old, diff.Old) && ReferenceEquals(cached.Diff.Marks, diff.Marks)) return cached.Routes;
        var ids = Core.Collab.ProjectDiff.GhostWires(diff.Old, diff.Marks).ToHashSet(StringComparer.Ordinal);
        List<Core.Layout3D.WireRoute> routes = [];
        if (ids.Count > 0 && Session is { } session)
        {
            var then = new EditorSession(session.Views.Catalog, Core.Serialization.AssemblyJson.Read(Core.Serialization.AssemblyJson.Write(diff.Old)));
            routes = [.. then.Wires().Where(w => ids.Contains(w.Id)).Select(w => w.Route)];
        }
        _ghosts = (diff, routes);
        return routes;
    }

    /// <summary>Chinchetas de comentarios pintadas en el último cuadro.</summary>
    public int CommentPinsPainted { get; private set; }

    private static Vector4 DiffTint(Unicomp.Core.Collab.ChangeKind kind) => kind switch
    {
        Unicomp.Core.Collab.ChangeKind.Added => AddedTint,
        Unicomp.Core.Collab.ChangeKind.Removed => RemovedTint,
        _ => ChangedTint,
    };
    private InputSystemCursor? _hand;
    private PointerGestures _gestures = new(new DragGesture());
    public bool HandMode { get => _gestures.HandMode; set => _gestures.HandMode = value; }
    private bool _cameraDrag;
    private readonly Dictionary<string, GpuMesh> _meshes = [];
    // Por modelo: el hash del GLB con el que subió su malla (la misma clave que ThumbnailCache).
    private readonly Dictionary<string, string> _meshHashes = [];
    // Por modelo: el cuerpo sin bandas y las cuatro o cinco bandas en blanco, para teñirlas con el valor propio de cada resistencia; null si el GLB no las separa.
    private readonly Dictionary<string, (GpuMesh Body, GpuMesh[] Bands)?> _banded = [];
    // Por modelo: cuántas bandas trae su GLB (5 con nodo _Banda4, película metálica al 1 %); también lo pregunta el inspector.
    private static readonly Dictionary<string, int> _bandCounts = new(StringComparer.Ordinal);
    // Por modelo y pata: el modelo sin la malla de esa pata (B9), con la caja y el color de la pata quitada para pintarla doblada como tubo.
    private readonly Dictionary<string, (GpuMesh Body, Aabb LegBox, Vector4 LegColor)> _legless = [];
    private Dictionary<string, string> _bent = [];
    private readonly System.Diagnostics.Stopwatch _flowClock = System.Diagnostics.Stopwatch.StartNew();
    private Point? _pointerPosition;
    private EditorServices? _services;
    private GpuDevice? _gpu;
    private CompositionSwapChain? _swapChain;
    private SceneRenderer? _renderer;
    private GpuMesh? _wires;
    private GpuMesh? _markers;
    private GpuMesh? _flow;
    private GpuMesh? _grid;
    private GpuMesh? _railLines;
    private BoardSet? _labeledBoard;
    private (List<(string Text, Vec3 Position)> Text, List<(string Text, Vec3 Position)> Plus, List<(string Text, Vec3 Position)> Minus) _boardLabels;
    private Hole? _shownHole;
    private string? _tipText;
    private bool _exporting;
    private int _sceneRevision = -1;
    private string _sceneLayers = "";
    private bool _dirty = true;
    private bool _rendering;

    public Assembly3DView()
    {
        InitializeComponent();
        Viewport.Loaded += (_, _) => StartRendering();
        Viewport.SizeChanged += (_, _) => OnViewportSizeChanged();
        Viewport.CompositionScaleChanged += (_, _) => _dirty = true;
        Unloaded += (_, _) => HideHover();
    }

    public OrbitCamera Camera { get; } = new();

    /// <summary>Puntos que recorren los cables con la corriente (botón Corriente).</summary>
    public bool AnimateFlow { get; set; }

    /// <summary>Si vale N, el N-ésimo cuadro pintado se lee antes de presentarlo y llega por <see cref="FrameCaptured"/> (autoprueba y medición).</summary>
    public int CaptureFrame { get; set; }

    public event Action<byte[], int, int>? FrameCaptured;

    /// <summary>Se presentó un cuadro con la simulación en marcha: la ventana refresca lo que lee de la instantánea.</summary>
    public event Action? Painted;

    /// <summary>Se presentó el primer cuadro, simulando o no (D5): el armazón de arranque se cierra aquí.</summary>
    public event Action? FirstPresented;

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
            if (!value) HideHover();
            _dirty = value;
            Hook(value && _swapChain is not null);
        }
    }

    /// <summary>Triángulos subidos a la GPU hasta ahora.</summary>
    public int Triangles { get; private set; }

    public void Attach(EditorServices services)
    {
        _services = services;
        // La cámara y la sesión deciden «clic o arrastre» con el mismo gesto.
        _gestures = new PointerGestures(services.Session.Gesture);
        // Animación (A1): de la vista del lienzo salen las cámaras nuevas, y en Mecánica las claves van a las piezas elegidas.
        services.Session.Animation.ViewCamera = Camera;
        services.Session.Animation.MechanicsSelection = () => !ShowingMechanics ? [] : [.. SelectedMechanicsParts.Append(SelectedMechanicsPart!).Where(p => p is not null).Distinct()];
        ApplyAppearance();
    }

    public void Invalidate() => _dirty = true;

    /// <summary>Tras cambiar el tema, Presentación o «Animar corriente»: fondo del lienzo, rejilla (su color va en la malla), cables (más gruesos en Presentación) y animación.</summary>
    public void ApplyAppearance()
    {
        if (_services is { } services) AnimateFlow = services.Settings.Current.AnimateFlow;
        if (_renderer is not null)
        {
            _renderer.Background = ThemeResources.Vector("CanvasColor");
        }

        _grid?.Dispose();
        _grid = null;
        _sceneRevision = -1;
        _dirty = true;
    }

    private EditorSession? Session => _services?.Session;

    private void StartRendering()
    {
        try
        {
            Program.Metrics.Milestone("lienzo_cargado");
            _gpu = StartupWarmup.TakeDevice() ?? GpuDevice.Create();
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
            _services?.Shell.Notify(NotificationSeverity.Error, "No se pudo iniciar Direct3D", Services.Notifications.ErrorText.Of(ex));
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
        HideHover();
        Hook(false);
        foreach (var mesh in _meshes.Values)
        {
            mesh.Dispose();
        }

        _meshes.Clear();
        _meshHashes.Clear();
        foreach (var parts in _banded.Values)
        {
            parts?.Body.Dispose();
            foreach (var band in parts?.Bands ?? []) band.Dispose();
        }

        _banded.Clear();
        foreach (var parts in _legless.Values)
        {
            parts.Body.Dispose();
        }

        _legless.Clear();
        ReleaseMechanicsMeshes();
        _wires?.Dispose();
        _markers?.Dispose();
        _flow?.Dispose();
        _grid?.Dispose();
        _railLines?.Dispose();
        _flow = null;
        _grid = null;
        _railLines = null;
        _labeledBoard = null;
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
        if (Session?.Animation is { Open: true } anim)
        {
            // Animación (A1): reproduciendo, cada cuadro pinta; mirando por la cámara, la vista sigue a la cámara que manda en el cabezal.
            if (anim.Transport.Playing)
            {
                anim.Tick(System.Diagnostics.Stopwatch.GetTimestamp());
                _dirty = true;
            }

            if (anim.LookThrough && _dirty && anim.CameraView(SceneCenter()) is { } look) look.ApplyTo(Camera);
        }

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
            if (FirstPresented is { } first)
            {
                FirstPresented = null;
                first();
            }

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
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or NullReferenceException)
        {
            App.WriteError(ex.ToString());
            _services?.Shell.Notify(NotificationSeverity.Error, "No se pudo pintar la escena", Services.Notifications.ErrorText.Of(ex));
        }
    }

    private Vec3 SceneCenter()
    {
        var box = Session!.SceneBounds();
        return (box.Min.ToNumerics() + box.Max.ToNumerics()) / 2;
    }

    private (Vec3 Target, float Yaw, float Pitch, float Distance, float Fov, bool Orthographic)? _freeCamera;

    /// <summary>Empieza a mirar por la cámara de la animación: guarda la vista del lienzo para devolverla al salir.</summary>
    public void BeginAnimLookThrough() => _freeCamera ??= (Camera.Target, Camera.Yaw, Camera.Pitch, Camera.Distance, Camera.FieldOfView, Camera.Orthographic);

    /// <summary>Deja de mirar por la cámara y vuelve a la vista que había (o se queda donde está si el alumno ya movió la cámara).</summary>
    public void EndAnimLookThrough(bool restore = true)
    {
        if (restore && _freeCamera is { } saved)
        {
            (Camera.Target, Camera.Yaw, Camera.Pitch, Camera.Distance, Camera.FieldOfView, Camera.Orthographic) = saved;
        }

        _freeCamera = null;
        _dirty = true;
    }

    /// <summary>El alumno movió la cámara con el ratón: deja de seguir a la de la animación (la vista se queda donde la puso).</summary>
    private void StopAnimLookThrough()
    {
        if (Session?.Animation is { LookThrough: true } anim)
        {
            anim.LookThrough = false;
            _freeCamera = null;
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
        DrawScene(Camera);
        _renderer.End();
        return read ? _swapChain!.ReadPixels() : null;
    }

    public void Present(uint syncInterval = 1) => _swapChain!.Present(syncInterval);

    /// <summary>La escena a <paramref name="width"/>×<paramref name="height"/> con fondo transparente, BGRA premultiplicada (Exportar PNG, Ctrl+C).</summary>
    public byte[] RenderScene(int width, int height, OrbitCamera? camera = null)
    {
        // Sin la rejilla: es una ayuda del lienzo y llenaría el fondo transparente.
        _exporting = true;
        try
        {
            camera ??= Camera;
            return _renderer!.RenderToTexture(width, height, camera, () => DrawScene(camera));
        }
        finally
        {
            _exporting = false;
        }
    }

    /// <summary>Lee y sube a la GPU todas las mallas del catálogo (lo que B2 necesita en frío).</summary>
    public void PreloadMeshes()
    {
        foreach (var c in Session!.Views.Catalog.Components)
        {
            if (c.File is not null) MeshFor(c.Id);
        }

        // Las subidas de vértices esperan en la cola del dispositivo hasta el primer Map: se vacía aquí con una
        // lectura mínima para que la autoprueba mida los lotes de miniaturas y no el vaciado de todo el catálogo.
        _ = _renderer!.RenderToTexture(1, 1, new OrbitCamera(), () => { });
    }

    /// <summary>Una pieza sola en tres cuartos, encuadrada por sus <see cref="ComponentDefinition.Bounds"/>, a <paramref name="size"/>² con fondo transparente (miniaturas, B2).</summary>
    public byte[] RenderComponent(ComponentDefinition definition, int size, string glbHash)
    {
        // Biblioteca regenerada con la app abierta: con la malla vieja la miniatura se guardaría bajo el hash nuevo.
        if (_meshHashes.TryGetValue(definition.Id, out var uploaded) && uploaded != glbHash && _meshes.Remove(definition.Id, out var stale))
        {
            stale.Dispose();
        }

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

        LoadedMesh loaded = (component.Id == BoardId ? StartupWarmup.TakeBoard() : null) ?? ReadMesh(component);
        Triangles += loaded.Triangles.Indices.Count / 3;
        mesh = _renderer!.Upload(loaded.Triangles);
        _meshes[component.Id] = mesh;
        _meshHashes[component.Id] = loaded.Hash;
        return mesh;
    }

    /// <summary>La malla de una pieza leída de su GLB, con el hash bajo el que se archiva su miniatura; no toca la GPU, vale en cualquier hilo.</summary>
    internal static LoadedMesh ReadMesh(ComponentDefinition component)
    {
        try
        {
            if (component.File is { } file)
            {
                byte[] glb = File.ReadAllBytes(Path.Combine(EditorServices.LibraryDirectory, file));
                return new LoadedMesh(TriangleMesh.FromGlb(GlbReader.Read(glb)), GlbHash.Of(glb));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var bounds = component.Bounds ?? new Aabb(new(-.005f, 0, -.005f), new(.005f, .01f, .005f));
        var unit = Cube(Vec3.Zero, 1, new Vector4(.5f, .65f, .8f, .35f));
        var size = bounds.Max.ToNumerics() - bounds.Min.ToNumerics();
        var center = (bounds.Max.ToNumerics() + bounds.Min.ToNumerics()) / 2;
        var box = new TriangleMesh(unit.Positions.Select(p => p * size + center).ToArray(), unit.Normals, unit.Colors, unit.Indices);
        var meshes = new List<(TriangleMesh Mesh, Vec3 Offset)> { (box, Vec3.Zero) };
        foreach (var pin in component.Pins)
            meshes.Add((Cube(pin.Position.ToNumerics(), .001f, new Vector4(1, .75f, .25f, 1)), Vec3.Zero));
        return new LoadedMesh(TriangleMesh.Combine(meshes), "respaldo-" + component.Id);
    }

    /// <summary>Cuántas bandas trae el modelo de la pieza: cinco si su GLB tiene un nodo <c>_Banda4</c> (resistencias de película metálica al 1 %), cuatro si no.</summary>
    internal static int BandCountOf(ComponentDefinition definition)
    {
        if (!_bandCounts.TryGetValue(definition.Id, out int count))
        {
            count = definition.File is { } file
                && GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, file)).Nodes.Any(n => ResistorBands.IsBandNode(n.Name, 4)) ? 5 : 4;
            _bandCounts[definition.Id] = count;
        }

        return count;
    }

    /// <summary>Cuerpo y bandas de un modelo con nodos <c>_Banda0..3</c> (las resistencias de la biblioteca; <c>_Banda4</c> en las de cinco); las bandas suben blancas y se tiñen al pintar.</summary>
    private (GpuMesh Body, GpuMesh[] Bands)? BandedMeshFor(string id)
    {
        if (_banded.TryGetValue(id, out var cached))
        {
            return cached;
        }

        (GpuMesh, GpuMesh[])? parts = null;
        var definition = Session!.Views.Catalog.Get(id);
        if (definition.File is not null && File.Exists(Path.Combine(EditorServices.LibraryDirectory, definition.File)))
        {
            var glb = GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, definition.File));
            var bands = Enumerable.Range(0, glb.Nodes.Any(n => ResistorBands.IsBandNode(n.Name, 4)) ? 5 : 4).Select(i => TriangleMesh.FromGlb(glb, n => ResistorBands.IsBandNode(n, i))).ToList();
            if (bands.All(b => b.Indices.Count > 0))
            {
                parts = (_renderer!.Upload(TriangleMesh.FromGlb(glb, n => !ResistorBands.IsBandNode(n))),
                    bands.Select(b => _renderer.Upload(new TriangleMesh(b.Positions, b.Normals, Enumerable.Repeat(Vector4.One, b.Positions.Count).ToList(), b.Indices))).ToArray());
            }
        }

        _banded[id] = parts;
        return parts;
    }

    private readonly Dictionary<string, (GpuMesh Body, GpuMesh Moving, Vec3 Pivot)?> _moving = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (GpuMesh Led, Vec3 Center)?> _boardLeds = new(StringComparer.Ordinal);

    /// <summary>El LED de la placa como malla aparte (con su centro), para pintarlo encendido encima del modelo; null si el modelo no lo tiene.</summary>
    private (GpuMesh Led, Vec3 Center)? BoardLedFor(string id)
    {
        if (_boardLeds.TryGetValue(id, out var cached))
        {
            return cached;
        }

        (GpuMesh, Vec3)? led = null;
        var definition = Session!.Views.Catalog.Get(id);
        if (definition.Electrical.Mcu?.BuiltinLed is not null && definition.File is { } file && File.Exists(Path.Combine(EditorServices.LibraryDirectory, file)))
        {
            var glb = GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, file));
            if (DeviceScene.BoardLedNode(glb) is { } node && TriangleMesh.FromGlb(glb, n => n == node) is { Positions.Count: > 0 } mesh)
            {
                led = (_renderer!.Upload(mesh), (mesh.Min + mesh.Max) / 2);
            }
        }

        _boardLeds[id] = led;
        return led;
    }

    /// <summary>LED de placa pintados encendidos en el último cuadro (D13, GP25, G2).</summary>
    public int BoardLedsPainted { get; private set; }
    private readonly Dictionary<string, (Vec3 TopLeft, Vec3 TopRight, Vec3 BottomRight, Vec3 BottomLeft)?> _screens = new(StringComparer.Ordinal);

    /// <summary>El modelo partido en lo fijo y lo que gira (el cuerno, el eje) con el punto del eje; null si la pieza no tiene parte móvil.</summary>
    private (GpuMesh Body, GpuMesh Moving, Vec3 Pivot)? MovingFor(string id)
    {
        if (_moving.TryGetValue(id, out var cached))
        {
            return cached;
        }

        (GpuMesh, GpuMesh, Vec3)? parts = null;
        var definition = Session!.Views.Catalog.Get(id);
        if (definition.File is { } file && File.Exists(Path.Combine(EditorServices.LibraryDirectory, file)))
        {
            var glb = GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, file));
            var names = DeviceScene.MovingNodes(glb);
            var moving = names.Count > 0 ? TriangleMesh.FromGlb(glb, names.Contains) : null;
            if (moving is { Positions.Count: > 0 })
            {
                var pivot = definition.Anchors?.FirstOrDefault(a => a.Name == "eje") is { } axis ? axis.Position.ToNumerics() : (moving.Min + moving.Max) / 2;
                parts = (_renderer!.Upload(TriangleMesh.FromGlb(glb, n => !names.Contains(n))), _renderer.Upload(moving), pivot);
            }
        }

        _moving[id] = parts;
        return parts;
    }

    /// <summary>Las esquinas de la pantalla de la pieza en su marco (null si no tiene).</summary>
    private (Vec3 TopLeft, Vec3 TopRight, Vec3 BottomRight, Vec3 BottomLeft)? ScreenFor(string id)
    {
        if (_screens.TryGetValue(id, out var cached))
        {
            return cached;
        }

        (Vec3, Vec3, Vec3, Vec3)? corners = null;
        var definition = Session!.Views.Catalog.Get(id);
        if (definition.File is { } file && File.Exists(Path.Combine(EditorServices.LibraryDirectory, file)))
        {
            var glb = GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, file));
            if (DeviceScene.ScreenNode(glb) is { } screen)
            {
                corners = DeviceScene.Corners(TriangleMesh.FromGlb(glb, n => n == screen));
            }
        }

        _screens[id] = corners;
        return corners;
    }

    /// <summary>Pantallas de dispositivos (LCD, OLED) pintadas en el último cuadro (la autoprueba lo comprueba).</summary>
    public int ScreensPainted { get; private set; }

    /// <summary>Lo que dicen las pantallas de texto en el último cuadro (pieza y texto).</summary>
    public IReadOnlyList<(string Component, string Text)> ScreenTexts { get; private set; } = [];

    // Las matrices con que se pintó cada pieza en el último cuadro (la autoprueba de A1 mira que lleven el giro de las claves).
    private Dictionary<string, (Matrix4x4 World, string Id)> _paintedWorlds = [];

    /// <summary>La matriz con que se pintó la pieza en el último cuadro; null si no se pintó.</summary>
    public Matrix4x4? PaintedWorld(string reference) => _paintedWorlds.TryGetValue(reference, out var w) ? w.World : null;

    /// <summary>Piezas con su parte móvil girada por su modelo en el último cuadro (servos, motores).</summary>
    public int MovingPartsPainted { get; private set; }

    /// <summary>Piezas pintadas con bandas propias en el último cuadro (la autoprueba lo comprueba).</summary>
    public int BandedPieces { get; private set; }

    /// <summary>Rótulos de referencia (R1, U1) pintados en el último cuadro.</summary>
    public int ReferenceLabelsPainted { get; private set; }

    /// <summary>Recuento del último reparto de rótulos (<see cref="SceneRenderer.OverlayStats"/>).</summary>
    public string OverlayStats => _renderer?.OverlayStats ?? "";

    /// <summary>Patas dobladas pintadas como tubo en la última escena (B9; la autoprueba lo comprueba).</summary>
    public int BentLegsPainted { get; private set; }

    /// <summary>Nubes de humo pintadas en el último cuadro (C3: una por pieza quemada; la autoprueba lo comprueba).</summary>
    public int SmokePuffs { get; private set; }

    /// <summary>Piezas teñidas de calor en el último cuadro (C3: resistencias por encima de su potencia).</summary>
    public int HeatTinted { get; private set; }

    /// <summary>Altavoces pintados sobre zumbadores con corriente en el último cuadro (C3).</summary>
    public int BuzzerMarks { get; private set; }

    /// <summary>Cima de la pieza (su caja) sobre la posición clavada: donde flotan el aviso, la humo y el altavoz; null si no está colocada.</summary>
    private static Vec3? TopOf(EditorSession session, string reference)
    {
        if (session.Views.Layout.PlacementOf(reference) is not { } p)
        {
            return null;
        }

        float top = session.Views.Catalog.Get(session.Views.Circuit.Component(reference).DefinitionId).Bounds?.Max.Y ?? 0.01f;
        return p.Position.ToNumerics() + Vec3.UnitY * (top + 0.008f);
    }

    /// <summary>Modelo sin la malla de la pata <paramref name="pin"/> (B9) y la caja y el color de esa pata para pintarla doblada; con <paramref name="separateBands"/>, tampoco lleva las bandas (van aparte, teñidas).</summary>
    private (GpuMesh Body, Aabb LegBox, Vector4 LegColor) LeglessFor(string id, string pin, bool separateBands)
    {
        string key = $"{id}|{pin}|{(separateBands ? "b" : "-")}";
        if (_legless.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var definition = Session!.Views.Catalog.Get(id);
        var glb = GlbReader.Read(Path.Combine(EditorServices.LibraryDirectory, definition.File!));
        var leg = TriangleMesh.FromGlb(glb, n => LegMesh.IsLegNode(n, pin));
        var body = TriangleMesh.FromGlb(glb, n => !LegMesh.IsLegNode(n, pin) && !(separateBands && ResistorBands.IsBandNode(n)));
        var at = definition.Pin(pin).Position;
        // Sin malla propia de la pata (otro nombre en el GLB) se supone recta de la punta al asiento, del color del cuerpo.
        var box = leg.Positions.Count > 0
            ? new Aabb(Core.Geometry.Vector3.From(leg.Min), Core.Geometry.Vector3.From(leg.Max))
            : new Aabb(new Core.Geometry.Vector3(at.X - LegMesh.Radius, at.Y, at.Z - LegMesh.Radius), new Core.Geometry.Vector3(at.X + LegMesh.Radius, definition.SeatY, at.Z + LegMesh.Radius));
        var color = leg.Colors is [var legColor, ..] ? legColor : body.Colors is [var bodyColor, ..] ? bodyColor : Vector4.One;
        var parts = (_renderer!.Upload(body), box, color);
        _legless[key] = parts;
        return parts;
    }

    /// <summary>Pinta la escena vista desde <paramref name="camera"/>: la del lienzo, o la propia de una captura (de su distancia dependen los rótulos de los pines).</summary>
    private void DrawScene(OrbitCamera camera)
    {
        if (DrawMechanics())
        {
            return;
        }

        if (Session is not { } session)
        {
            return;
        }

        RebuildDynamicMeshes();
        if (!ReferenceEquals(_labeledBoard, session.Board))
        {
            _labeledBoard = session.Board;
            _boardLabels = BoardLabels(session.Board);
            _railLines?.Dispose();
            _railLines = _renderer!.Upload(RailLines(session.Board));
        }

        if (!_exporting && _services!.Settings.Current.ShowGrid)
        {
            _renderer!.Draw(_grid ??= _renderer.Upload(GridMesh()), Matrix4x4.Identity, NoTint);
        }

        // Cada placa con la malla de su tipo, en su sitio de la mesa y con su giro.
        foreach (var board in session.Board.Boards)
        {
            _renderer!.Draw(BoardMesh(board.Kind), BoardWorld(board.Origin.ToNumerics(), board.RotationDegrees), NoTint);
        }

        // La placa que se está llevando por la mesa: su fantasma donde quedaría al soltarla, ya pegada si hay otra cerca.
        if (session.BoardGhost is { } boardGhost)
        {
            _renderer!.Draw(BoardMesh(boardGhost.Kind), BoardWorld(boardGhost.Position.ToNumerics(), boardGhost.RotationDegrees), GhostTint);
        }

        _renderer!.Draw(_railLines!, Matrix4x4.Identity, NoTint);
        var snapshot = session.Live.Snapshot;
        var banded = new HashSet<string>(StringComparer.Ordinal);
        HeatTinted = 0;
        BoardLedsPainted = 0;
        // F4: los modelos de dispositivo giran partes del GLB (cuerno del servo, eje del motor) y pintan pantallas.
        var visuals = session.Live.DeviceVisuals();
        var angles = visuals.Count == 0 ? [] : DeviceScene.Angles(visuals, snapshot?.Nodes, session.Views.Circuit,
            id => MovingFor(id) is null ? null : session.Views.Catalog.Get(id).Pins.Select(p => p.Name).ToList());
        var worlds = new Dictionary<string, (Matrix4x4 World, string Id)>(StringComparer.Ordinal);
        _paintedWorlds = worlds;
        MovingPartsPainted = 0;
        DiffTinted = 0;
        var diff = Diff;
        foreach (var instance in session.Instances())
        {
            // Con el panel de animación, el giro de las claves (Orientation) manda sobre el del montaje.
            var world = instance.World;
            Vector4? diffTint = null;
            if (diff is not null && !instance.Ghost && session.Views.Circuit.Components.Find(c => c.Reference == instance.Reference) is { } piece
                && diff.Marks.TryGetValue(piece.Uid, out var kind))
            {
                diffTint = DiffTint(kind);
                // Lo movido, entre su sitio de la versión (deslizador a la izquierda) y el de ahora.
                if (diff.Old.Circuit.ByUid(piece.Uid) is { } was && diff.Old.Layout3D.PlacementOf(was.Reference) is { } then)
                {
                    float t = (float)diff.Mix;
                    world = Core.Editor.SceneInstance.WorldOf(Vec3.Lerp(then.Position.ToNumerics(), instance.Position, t),
                        then.RotationDegrees + (instance.RotationDegrees - then.RotationDegrees) * t, instance.Orientation);
                }
            }
            if (!instance.Ghost) worlds[instance.Reference] = (world, instance.DefinitionId);
            var tint = instance.Ghost ? GhostTint : instance.Selected ? SelectedTint : NoTint;
            if (diffTint is { } dt)
            {
                tint *= dt;
                DiffTinted++;
            }
            // El LED que conduce se aclara con su corriente (emisivo); en sobrecorriente, blanco quemado; quemado (C3), apagado y oscuro.
            if (snapshot is not null && snapshot.Leds.TryGetValue(instance.Reference, out var led) && led.State != LedState.Off)
            {
                if (led.State == LedState.Burnt)
                {
                    tint *= BurntTint;
                }
                else
                {
                    float glow = led.State == LedState.Overload ? 2.5f : 0.3f + 1.4f * led.Brightness;
                    tint += new Vector4(glow, glow, glow, 0);
                }
            }

            // La resistencia por encima de su potencia (C3) se pone al rojo.
            if (snapshot is not null && snapshot.Overheated.Contains(instance.Reference))
            {
                tint += HeatTint;
                HeatTinted++;
            }

            // Una resistencia con valor propio lleva las bandas de ese valor, no las del modelo (B6); con una pata doblada (B9) el modelo va sin esa pata, que se pinta como tubo con los cables.
            var parts = instance.Ghost ? null : BandedMeshFor(instance.DefinitionId);
            var bands = parts is { } m ? session.OwnBands(instance.Reference, m.Bands.Length == 5) : null;
            if (!instance.Ghost && angles.TryGetValue(instance.Reference, out double angle) && MovingFor(instance.DefinitionId) is { } moving)
            {
                var spin = Matrix4x4.CreateTranslation(-moving.Pivot) * Matrix4x4.CreateRotationY((float)(-angle * Math.PI / 180)) * Matrix4x4.CreateTranslation(moving.Pivot);
                _renderer.Draw(moving.Body, world, tint);
                _renderer.Draw(moving.Moving, spin * world, tint);
                MovingPartsPainted++;
            }
            else if (!instance.Ghost && _bent.TryGetValue(instance.Reference, out string? bentPin))
            {
                _renderer.Draw(LeglessFor(instance.DefinitionId, bentPin, bands is not null).Body, world, tint);
            }
            else
            {
                _renderer.Draw(bands is not null ? parts!.Value.Body : MeshFor(instance.DefinitionId), world, tint);
            }

            // El LED de la placa encendido por su pin: su malla, un poco mayor y emisiva, encima del modelo.
            if (!instance.Ghost && snapshot is not null && snapshot.BoardLeds.Contains(instance.Reference) && BoardLedFor(instance.DefinitionId) is { } boardLed)
            {
                _renderer.Draw(boardLed.Led, Matrix4x4.CreateScale(1.25f, boardLed.Center) * world, tint + new Vector4(1.6f, 1.6f, 1.6f, 0));
                BoardLedsPainted++;
            }

            if (parts is { } p && bands is not null)
            {
                for (int i = 0; i < Math.Min(p.Bands.Length, bands.Count); i++)
                {
                    _renderer.Draw(p.Bands[i], world, tint * ThemeResources.Vector(ThemeResources.BandKey(bands[i]) + "Color"));
                }

                banded.Add(instance.Reference);
            }
        }

        // Lo quitado desde la versión: su pieza en rojo fantasma donde estaba.
        if (diff is not null)
        {
            foreach (var (uid, kind) in diff.Marks)
            {
                if (kind != Unicomp.Core.Collab.ChangeKind.Removed || diff.Old.Circuit.ByUid(uid) is not { } gone || diff.Old.Layout3D.PlacementOf(gone.Reference) is not { } then
                    || session.Views.Catalog.Components.All(c => c.Id != gone.DefinitionId)) continue;
                _renderer.Draw(MeshFor(gone.DefinitionId), Core.Editor.SceneInstance.WorldOf(then.Position.ToNumerics(), then.RotationDegrees, null), RemovedTint * new Vector4(1, 1, 1, (float)(0.35 + 0.65 * (1 - diff.Mix))));
                DiffTinted++;
            }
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

        // Las pantallas (LCD, OLED) después de todas las mallas: comparten el pipeline de los rótulos.
        ScreensPainted = 0;
        foreach (var (component, _, visual) in visuals)
        {
            if (visual.Framebuffer is not { } fb || !worlds.TryGetValue(component, out var placed) || ScreenFor(placed.Id) is not { } q)
            {
                continue;
            }

            _renderer.DrawImage(component, fb.Width, fb.Height, fb.Rgba, Vec3.Transform(q.TopLeft, placed.World), Vec3.Transform(q.TopRight, placed.World),
                Vec3.Transform(q.BottomRight, placed.World), Vec3.Transform(q.BottomLeft, placed.World));
            ScreensPainted++;
        }

        ScreenTexts = [.. visuals.Where(v => v.Visual.Text is not null).Select(v => (v.Component, v.Visual.Text!))];

        // Los rótulos van al final: comparten pipeline y los planos se tapan con lo ya pintado.
        _renderer.DrawBoardLabels(_boardLabels.Text, BoardLabelWidth, ThemeResources.Vector("BoardLabelColor"));
        _renderer.DrawBoardLabels(_boardLabels.Plus, BoardLabelWidth, ThemeResources.Vector("WireRedColor"));
        _renderer.DrawBoardLabels(_boardLabels.Minus, BoardLabelWidth, ThemeResources.Vector("WireBlueColor"));
        string? hovered = !_exporting && _pointerPosition is { } pointer ? session.Pick(RayAt(pointer)) : null;
        var labels = camera.Distance < LabelDistance ? LabelLayout.Pins(session, hovered, _services!.Settings.Current.ShowPinLabels).ToList() : [];
        // Rótulo con el valor propio sobre las piezas cuyo modelo no lo enseña (un cerámico a 47 nF); las resistencias ya lo dicen con las bandas.
        // Con varias placas, cada una lleva su número junto a un borde libre (el izquierdo si puede): es el prefijo de sus huecos («2:j30»).
        if (session.Board.Boards.Count > 1)
        {
            labels.AddRange(session.Board.Boards.Select(b => new OverlayLabel("Placa " + (b.Index + 1).ToString(CultureInfo.InvariantCulture),
                session.Board.TagSpot(b.Index).ToNumerics() + Vec3.UnitY * 0.002f, BoardSet.TagWidth, LabelPriority.Reference, Vec3.UnitY)));
        }

        // Con la capa de etiquetas, cada pieza lleva su referencia (R1, U1) sobre la caja, y el valor propio al lado («C1 · 47 nF»).
        if (_services!.Settings.Current.LayerVisible(AppSettings.LayerLabels))
        {
            var values = session.ValueLabels().Where(l => !banded.Contains(l.Reference)).ToDictionary(l => l.Reference, l => l.Text, StringComparer.Ordinal);
            labels.AddRange(session.ReferenceLabels().Select(l => new OverlayLabel(values.TryGetValue(l.Reference, out string? value) ? $"{l.Reference} · {value}" : l.Reference,
                l.Position, ReferenceLabelWidth, l.Reference == hovered || session.Selection.Contains(l.Reference) ? LabelPriority.Focused : LabelPriority.Reference,
                Vec3.UnitY, Reference: true)));
        }

        foreach (var group in (_services.Settings.Current.LayerVisible(AppSettings.LayerWarnings) ? session.WarningIcons() : []).GroupBy(w => w.Severity))
        {
            string key = group.Key switch { Severity.Error => "WarningError", Severity.Warning => "Warning", _ => "Info" };
            labels.AddRange(group.Select(w => new OverlayLabel(ThemeResources.Icon(key + "Glyph"), w.Position, WarningIconWidth, LabelPriority.Status,
                Icon: true, Color: ThemeResources.Vector(key + "Color"))));
        }

        // Las chinchetas de los comentarios abiertos (§8.2): sobre la pieza, en medio del cable o en el punto, del color de quien escribió.
        CommentPinsPainted = 0;
        if (_services.Settings.Current.LayerVisible(AppSettings.LayerComments) && CommentPins?.Invoke() is { Count: > 0 } pins)
        {
            var routes = session.Wires().ToDictionary(w => w.Id, w => w.Route, StringComparer.Ordinal);
            foreach (var pin in pins)
            {
                Vec3? pinAt = pin.Reference is { } r ? TopOf(session, r) + Vec3.UnitY * 0.014f
                    : pin.Wire is { } id ? session.Views.Layout.Wires.Find(w => w.Id == id || w.CircuitWireId == id) is { } w && routes.TryGetValue(w.Id, out var route) ? route.At(0.5f).ToNumerics() + Vec3.UnitY * 0.006f : null
                    : pin.Point?.ToNumerics();
                if (pinAt is not { } spot) continue;
                labels.Add(new OverlayLabel(ThemeResources.Icon("CommentGlyph"), spot, WarningIconWidth, LabelPriority.Status, Icon: true, Color: ThemeResources.TeamVector(pin.Color)));
                CommentPinsPainted++;
            }
        }

        // C3: la nube de humo sobre cada pieza quemada (billboard, sin partículas) y el altavoz que late sobre el zumbador con corriente.
        SmokePuffs = 0;
        BuzzerMarks = 0;
        if (snapshot is { } snap)
        {
            var smokes = snap.Burns.Keys.Select(r => (ThemeResources.Icon("SmokeGlyph"), TopOf(session, r))).Where(x => x.Item2 is not null).Select(x => (x.Item1, x.Item2!.Value)).ToList();
            if (smokes.Count > 0)
            {
                labels.AddRange(smokes.Select(s => new OverlayLabel(s.Item1, s.Value, SmokeIconWidth, LabelPriority.Status, Vec3.UnitY,
                    Icon: true, Color: ThemeResources.Vector("SmokeColor"))));
                SmokePuffs = smokes.Count;
            }

            var buzzing = new List<(string, Vec3)>();
            foreach (string reference in SimulationSoundModel.Buzzing(snap, session.Views.Circuit, session.Views.Catalog))
            {
                if (TopOf(session, reference) is { } top) buzzing.Add((ThemeResources.Icon("SoundGlyph"), top));
            }

            if (buzzing.Count > 0)
            {
                float pulse = 0.5f + 0.5f * MathF.Sin((float)_flowClock.Elapsed.TotalSeconds * 6);
                labels.AddRange(buzzing.Select(b => new OverlayLabel(b.Item1, b.Item2, SmokeIconWidth + 0.008f * pulse, LabelPriority.Status, Vec3.UnitY,
                    Icon: true, Color: ThemeResources.Vector("InfoColor"))));
                BuzzerMarks = buzzing.Count;
            }
        }

        BandedPieces = banded.Count;
        if (session.ProbeB is { } probe && session.TerminalPosition(probe) is { } at && session.Reading is { } reading)
        {
            // Una línea por magnitud (V, A, Ω), de abajo arriba sobre la segunda punta.
            var parts = reading.Text.Split(" · ");
            labels.AddRange(parts.Select((text, i) => new OverlayLabel(text, at + Vec3.UnitY * (0.004f + 0.009f * (parts.Length - 1 - i)),
                0.036f, LabelPriority.Status, Vec3.UnitY)));
        }
        ReferenceLabelsPainted = _renderer.DrawOverlays(labels);
    }

    /// <summary>Cables (tubos) y marcas (red bajo el ratón y extremo del cable a medias) se rehacen cuando la sesión cambia.</summary>
    private void RebuildDynamicMeshes()
    {
        var session = Session!;
        var settings = _services!.Settings.Current;
        bool showWires = settings.LayerVisible(AppSettings.LayerWires), showGuide = settings.LayerVisible(AppSettings.LayerGuide);
        // La comparación con una versión también tiñe los cables: su estado entra en la clave de la caché de tubos.
        var wireMarks = Diff?.Marks;
        string layers = $"{showWires}{showGuide}{RuntimeHelpers.GetHashCode(wireMarks)}";
        if (session.Revision == _sceneRevision && layers == _sceneLayers)
        {
            return;
        }

        _sceneRevision = session.Revision;
        _sceneLayers = layers;
        _wires?.Dispose();
        _markers?.Dispose();
        // Si algo falla al rehacerlas, que no quede una malla ya liberada para el cuadro siguiente.
        _wires = null;
        _markers = null;
        float radius = WireRadius * (settings.Presentation ? 1.6f : 1f);
        // El cable seleccionado se aclara; los de su red (o la del cable elegido en el esquema) se tiñen de NetHighlight.
        var highlight = ThemeResources.Vector("NetHighlightColor");
        var logicalOf = session.Views.Layout.Wires.Where(w => w.CircuitWireId is not null).ToDictionary(w => w.Id, w => w.CircuitWireId!, StringComparer.Ordinal);
        Vector4 ColorOf(SceneWire w)
        {
            var color = w.Selected ? SelectedTint * WireColorOf(w.Color) : w.Highlighted ? highlight : WireColorOf(w.Color);
            if (wireMarks is null) return color;
            if (wireMarks.TryGetValue(w.Id, out var kind) || logicalOf.TryGetValue(w.Id, out var logical) && wireMarks.TryGetValue(logical, out kind)) return color * DiffTint(kind);
            return color;
        }
        var tubes = (showWires ? session.Wires() : []).Select(w => (TubeMesh.Build(w.Route, radius, ColorOf(w)), Vec3.Zero)).ToList();
        // Los cables quitados desde la versión que se compara: su ruta de entonces, en rojo fantasma (§8.3).
        GhostWiresPainted = 0;
        if (Diff is { } diff && showWires)
        {
            foreach (var ghost in GhostWires(diff))
            {
                tubes.Add((TubeMesh.Build(ghost, radius, RemovedTint * new Vector4(1, 1, 1, 0.5f)), Vec3.Zero));
                GhostWiresPainted++;
            }
        }
        if (session.PendingWire() is { } pending)
        {
            tubes.Add((TubeMesh.Build(pending.Route, radius, WireColorOf(pending.Color)), Vec3.Zero));
        }

        // Patas dobladas (B9): un tubo del cuerpo al hueco por cada pata que no cae donde la trae el modelo; el modelo se pinta sin esa pata.
        _bent = [];
        foreach (var (reference, pin, _) in session.BentLegs())
        {
            var definition = session.Views.Catalog.Get(session.Views.Circuit.Component(reference).DefinitionId);
            var banded = BandedMeshFor(definition.Id);
            var parts = LeglessFor(definition.Id, pin, banded is { } m && session.OwnBands(reference, m.Bands.Length == 5) is not null);
            var route = session.LegRoute(reference, pin, parts.LegBox);
            tubes.Add((TubeMesh.Build(route, LegMesh.Radius, session.Selection.Contains(reference) ? SelectedTint * parts.LegColor : parts.LegColor), Vec3.Zero));
            _bent[reference] = pin;
        }

        BentLegsPainted = _bent.Count;
        _wires = tubes.Count == 0 ? null : _renderer!.Upload(TriangleMesh.Combine(tubes));
        // La tira bajo el ratón: verde si lo que se hace vale ahí, roja si ya está en la red de origen o el fantasma no cabe.
        var hoverColor = ThemeResources.Vector(session.HoverBlocked ? "WarningErrorColor" : "GhostColor");
        var marks = session.HoverNet.Select(h => (Marker(session.Board.Position(h).ToNumerics(), 0.0016f, hoverColor), Vec3.Zero)).ToList();
        foreach (var position in session.ConnectionMarkers())
            marks.Add((Marker(position, 0.0024f, highlight), Vec3.Zero));
        if (session.WireStart is { } start && session.TerminalPosition(start) is { } p)
        {
            marks.Add((Marker(p, 0.0024f, ThemeResources.Vector("PendingColor")), Vec3.Zero));
        }

        // Puntas del multímetro (roja y negra) y de los canales del osciloscopio (sus colores, algo más grandes para verse si coinciden).
        var probes = new List<(Terminal? Terminal, Vector4 Color, float Size)> { (session.ProbeA, ThemeResources.Vector("ProbePlusColor"), 0.0024f), (session.ProbeB, ThemeResources.Vector("ProbeMinusColor"), 0.0024f) };
        for (int ch = 0; ch < session.ScopeProbes.Length; ch++) probes.Add((session.ScopeProbes[ch], ThemeResources.Vector($"Scope{ch + 1}Color"), 0.0030f));
        foreach (var (probe, color, size) in probes)
        {
            if (probe is { } t && session.TerminalPosition(t) is { } q)
            {
                marks.Add((Marker(q, size, color), Vec3.Zero));
            }
        }

        foreach (var g in showGuide ? session.GuideMarkers() : [])
        {
            marks.Add((Marker(g, 0.0028f, ThemeResources.Vector("GuideMarkerColor")), Vec3.Zero));
        }

        // Tiradores de vértice del cable seleccionado (D3): esferas azules en sus puntos de doblez — se arrastran.
        foreach (var v in session.SelectedWireVertices())
        {
            marks.Add((Marker(v.ToNumerics(), 0.0026f, ThemeResources.Vector("InfoColor")), Vec3.Zero));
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
    private static TriangleMesh Marker(Vec3 center, float size, Vector4 color) =>
        Quad(new Vec3(center.X, MathF.Max(center.Y, 0) + 0.0003f, center.Z), size, size, color);

    /// <summary>Rectángulo horizontal centrado en <paramref name="center"/>.</summary>
    private static TriangleMesh Quad(Vec3 center, float sizeX, float sizeZ, Vector4 color)
    {
        float hx = sizeX / 2, hz = sizeZ / 2;
        Vec3[] positions = [new(center.X - hx, center.Y, center.Z - hz), new(center.X - hx, center.Y, center.Z + hz), new(center.X + hx, center.Y, center.Z + hz), new(center.X + hx, center.Y, center.Z - hz)];
        return new TriangleMesh(positions, [Vec3.UnitY, Vec3.UnitY, Vec3.UnitY, Vec3.UnitY], [color, color, color, color], [0u, 1u, 2u, 0u, 2u, 3u]);
    }

    /// <summary>La malla del tipo de placa (la 830 si la biblioteca no trae la otra).</summary>
    private GpuMesh BoardMesh(BreadboardKind kind) =>
        MeshFor(kind == BreadboardKind.Points400 && Session!.Views.Catalog.Find("Protoboard_400") is { } small ? small.Id : BoardId);

    /// <summary>Transformación de una placa con el centro en ese punto de la mesa: la superficie queda en y = 0.</summary>
    private static Matrix4x4 BoardWorld(Vec3 origin, float rotationDegrees) =>
        Matrix4x4.CreateRotationY(rotationDegrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(origin.X, -Breadboard.SurfaceHeight, origin.Z);

    /// <summary>Por cada placa: letras a–j a los dos lados de las tiras, números cada cinco columnas sobre la fila j y bajo la a (como las protoboards reales) y «+»/«−» en los extremos de cada riel.</summary>
    private static (List<(string, Vec3)> Text, List<(string, Vec3)> Plus, List<(string, Vec3)> Minus) BoardLabels(BoardSet boards)
    {
        List<(string, Vec3)> text = [], plus = [], minus = [];
        foreach (var board in boards.Boards)
        {
            Vec3 World(float x, float z) => board.ToWorld(new Core.Geometry.Vector3(x, 0, z)).ToNumerics();
            Core.Geometry.Vector3 Local(string row, int column) => board.LocalPosition(board.At(row, column));
            float left = Local("a", 1).X - 1.2f * Breadboard.Pitch;
            float right = Local("a", board.Columns).X + 1.2f * Breadboard.Pitch;
            foreach (string row in Breadboard.TerminalRows)
            {
                float z = Local(row, 1).Z;
                text.Add((row, World(left, z)));
                text.Add((row, World(right, z)));
            }

            foreach (float z in new[] { Local("j", 1).Z - 0.8f * Breadboard.Pitch, Local("a", 1).Z + 0.8f * Breadboard.Pitch })
            {
                for (int c = 1; c <= board.Columns; c = c == 1 ? 5 : c + 5)
                {
                    text.Add((c.ToString(CultureInfo.InvariantCulture), World(Local("a", c).X, z)));
                }
            }

            foreach (string row in Breadboard.RailRows)
            {
                var list = row.EndsWith('+') ? plus : minus;
                string sign = row.EndsWith('+') ? "+" : "−";
                float z = Local(row, 1).Z;
                list.Add((sign, World(Local(row, 1).X - 1.6f * Breadboard.Pitch, z)));
                list.Add((sign, World(Local(row, board.RailHoles).X + 1.6f * Breadboard.Pitch, z)));
            }
        }

        return (text, plus, minus);
    }

    /// <summary>Línea roja por fuera de cada riel + y azul por dentro de cada riel −, a lo largo de sus huecos, en cada placa.</summary>
    private static TriangleMesh RailLines(BoardSet boards)
    {
        var quads = new List<(TriangleMesh, Vec3)>();
        foreach (var board in boards.Boards)
        {
            float x0 = board.LocalPosition(board.At("top+", 1)).X - Breadboard.Pitch;
            float x1 = board.LocalPosition(board.At("top+", board.RailHoles)).X + Breadboard.Pitch;
            bool turned = Breadboard.Quarter(board.RotationDegrees) % 2 == 1;
            foreach (string row in Breadboard.RailRows)
            {
                bool plus = row.EndsWith('+');
                float z = board.LocalPosition(board.At(row, 1)).Z;
                float side = (z < 0 ? -1 : 1) * (plus ? 1 : -1);
                var center = board.ToWorld(new Core.Geometry.Vector3((x0 + x1) / 2, 0, z + side * 0.0017f)).ToNumerics() + new Vec3(0, 0.0002f, 0);
                quads.Add((Quad(center, turned ? 0.0004f : x1 - x0, turned ? x1 - x0 : 0.0004f, ThemeResources.Vector(plus ? "WireRedColor" : "WireBlueColor")), Vec3.Zero));
            }
        }

        return TriangleMesh.Combine(quads);
    }

    /// <summary>Rejilla sutil bajo la protoboard al paso de sus huecos (G la conmuta); la propia protoboard la tapa.</summary>
    private static TriangleMesh GridMesh()
    {
        const int lines = 63;
        const float thickness = 0.0003f;
        float half = lines * Breadboard.Pitch;
        float y = -Breadboard.SurfaceHeight - 0.0004f;
        var color = ThemeResources.Vector("GridColor");
        var quads = new List<(TriangleMesh, Vec3)>();
        for (int k = -lines; k <= lines; k++)
        {
            quads.Add((Quad(new Vec3(k * Breadboard.Pitch, y, 0), thickness, 2 * half, color), Vec3.Zero));
            quads.Add((Quad(new Vec3(0, y, (k + 0.5f) * Breadboard.Pitch), 2 * half, thickness, color), Vec3.Zero));
        }

        return TriangleMesh.Combine(quads);
    }

    /// <summary>Encuadra las cajas con el mismo ajuste que las capturas, sin cambiar el giro ni la elevación.</summary>
    public void Fit(IReadOnlyList<Aabb> boxes)
    {
        _keepFit = null;
        FitNow(boxes);
    }

    private void FitNow(IReadOnlyList<Aabb> boxes)
    {
        ExitLookThrough();
        CaptureCamera.Fit(Camera, boxes, (float)(Math.Max(1, Viewport.ActualWidth) / Math.Max(1, Viewport.ActualHeight)));
    }

    // Lo encuadrado con FitAndKeep: se vuelve a encuadrar si el lienzo cambia de tamaño hasta que se mueva la cámara a mano.
    private IReadOnlyList<Aabb>? _keepFit;

    /// <summary>
    /// Encuadra como <see cref="Fit"/> y lo mantiene encuadrado al cambiar el tamaño del lienzo (al abrir el contexto Pieza el panel
    /// lo estrecha después del primer encuadre) hasta que se orbite, desplace o acerque.
    /// </summary>
    public void FitAndKeep(IReadOnlyList<Aabb> boxes)
    {
        _keepFit = boxes;
        FitNow(boxes);
        _dirty = true;
    }

    /// <summary>Las 8 esquinas de la caja (metros) que caen fuera del lienzo (la autoprueba del contexto Pieza exige 0).</summary>
    internal int CornersOutside(Aabb box)
    {
        int outside = 0;
        for (int i = 0; i < 8; i++)
        {
            var s = ScreenPoint(new Vec3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z));
            if (s.X < 0 || s.Y < 0 || s.X > Viewport.ActualWidth || s.Y > Viewport.ActualHeight) outside++;
        }
        return outside;
    }

    private void OnViewportSizeChanged()
    {
        LayoutSensorFrame();
        if (_keepFit is { } keep) FitNow(keep);
        _dirty = true;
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
        HideHover();
        PointerPoint point = e.GetCurrentPoint(Viewport);
        _gestures.Press(Screen(point.Position));
        Viewport.CapturePointer(e.Pointer);
        _cameraDrag = HandMode || (!ShowingMechanics && e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift));
        if (_cameraDrag) return;
        if (ShowingMechanics) PressMechanics(point, e);
        else if (point.Properties.IsLeftButtonPressed) Session?.PressAt(RayAt(point.Position), Screen(point.Position));
    }

    /// <summary>
    /// Modo caos: pulsar en el primer punto, pasar por los demás y soltar, con el izquierdo o el derecho, por el mismo camino que
    /// el ratón (los eventos de puntero no se pueden fabricar). En la vista de Mecánica no hace nada: su arrastre pide el evento.
    /// </summary>
    internal bool ChaosDrag(IReadOnlyList<Point> path, bool right, bool extend)
    {
        if (ShowingMechanics || path.Count == 0) return false;
        HideHover();
        _gestures.Press(Screen(path[0]));
        if (!right && !HandMode) Session?.PressAt(RayAt(path[0]), Screen(path[0]));
        for (int i = 1; i < path.Count; i++)
        {
            var (gesture, dx, dy) = _gestures.Move(Screen(path[i]), !right, right, false);
            Steer(path[i], !right, gesture, dx, dy);
        }

        bool dragged = _gestures.Dragged;
        _gestures.Release();
        if (right || !HandMode) ReleaseAt(path[^1], dragged, right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased, extend);
        _dirty = true;
        return true;
    }

    /// <summary>El tamaño del visor, para que el caos elija puntos dentro.</summary>
    internal Size ViewportSize => new(Viewport.ActualWidth, Viewport.ActualHeight);

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        Point position = point.Position;
        _pointerPosition = !point.Properties.IsLeftButtonPressed && !point.Properties.IsRightButtonPressed && !point.Properties.IsMiddleButtonPressed
            && position.X >= 0 && position.Y >= 0 && position.X < Viewport.ActualWidth && position.Y < Viewport.ActualHeight ? position : null;
        bool left = point.Properties.IsLeftButtonPressed, right = point.Properties.IsRightButtonPressed, middle = point.Properties.IsMiddleButtonPressed;
        var (gesture, dx, dy) = _gestures.Move(Screen(position), left, right, middle,
            _cameraDrag || (!ShowingMechanics && e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift)));
        if (left && gesture == CameraGesture.Pan && !_cameraDrag) { Session?.Cancel(); _cameraDrag = true; }
        if (ShowingMechanics && left && !_cameraDrag && MoveMechanics(position))
        {
            _dirty = true;
            return;
        }
        if (ShowingMechanics && !left && !right && !middle) HoverMechanics(_pointerPosition);
        Steer(position, left, gesture, dx, dy);
        SyncHover();
    }

    /// <summary>El puntero en <paramref name="position"/> tras el gesto: mueve la pieza agarrada, orbita, desplaza o sigue el cursor de la sesión.</summary>
    private void Steer(Point position, bool left, CameraGesture gesture, float dx, float dy)
    {
        if (left && gesture != CameraGesture.Pan)
        {
            // Pulsar sobre una pieza clavada y arrastrar la mueve (la sesión decide al superar el umbral); en el vacío, orbita.
            if (!ShowingMechanics && Session is { } s && s.MoveTo(RayAt(position), Screen(position))) _dirty = true;
            else if (gesture == CameraGesture.Orbit) { StopAnimLookThrough(); ExitLookThrough(); Camera.Orbit(-dx * 0.01f, dy * 0.01f); _keepFit = null; _dirty = true; _services?.Shell.ShowHint(OnboardingGuide.FirstOrbit); }
        }
        else if (gesture == CameraGesture.Pan)
        {
            ExitLookThrough();
            float height = (float)Math.Max(1, Viewport.ActualHeight);
            StopAnimLookThrough();
            Camera.Pan(dx / height, dy / height);
            _keepFit = null;
            _dirty = true;
        }
        else if (!ShowingMechanics && Session is { } session && session.MoveCursor(RayAt(position)))
        {
            _dirty = true;
        }
    }

    /// <summary>La barra de estado dice el hueco bajo el ratón; el aviso bajo el ratón sale en un globo junto al puntero (y como pista), y simulando, la sonda («3,28 V · 12,40 mA») del cable o la pata (C4).</summary>
    internal void SyncHover()
    {
        if (Session is not { } session)
        {
            HideHover();
            Viewport.SetCursor(null);
            return;
        }

        // Sobre una pieza interactiva (pulsador, interruptor, potenciómetro) el puntero es una mano (C3).
        _hand ??= InputSystemCursor.Create(InputSystemCursorShape.Hand);
        Viewport.SetCursor(session.HoverInteractive is not null ? _hand : null);

        if (session.HoverHole != _shownHole)
        {
            _shownHole = session.HoverHole;
            _services!.Shell.ShowHole(_shownHole?.Describe() ?? "");
        }

        string? tip = session.HoverWarning ?? (session.HoverProbe is { } probe ? ProbeTip(session, probe) : null);
        if (tip != _tipText)
        {
            _tipText = tip;
            if (session.HoverWarning is not null) _services!.Shell.Hint(tip!);
        }

        HoverTip.Visibility = Visibility.Collapsed;
        if (tip is null || Program.Background || _pointerPosition is not { } pointer || !Active) return;
        HoverTipText.Text = tip;
        HoverTip.MaxWidth = Math.Min(320, Viewport.ActualWidth);
        HoverTip.MaxHeight = Viewport.ActualHeight;
        HoverTip.Visibility = Visibility.Visible;
        HoverTip.Measure(new Size(Viewport.ActualWidth, Viewport.ActualHeight));
        var at = HoverTipLayout.Place(Screen(pointer), new Point2((float)HoverTip.DesiredSize.Width, (float)HoverTip.DesiredSize.Height),
            new Point2((float)Viewport.ActualWidth, (float)Viewport.ActualHeight));
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(HoverTip, at.X);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(HoverTip, at.Y);
    }

    /// <summary>El globo de la sonda; sobre una entrada analógica de un micro, también lo que leería su ADC.</summary>
    private static string ProbeTip(EditorSession session, Measurement probe)
    {
        if (session.HoverPin is not { } pin || session.Definition(pin.Component) is not { } def || def.Pins.FirstOrDefault(p => p.Matches(pin.Pin)) is not { Adc: true } adcPin
            || session.Live.Adc(pin) is not { } adc)
        {
            return probe.Text;
        }

        return AdcText.Line(def, adcPin, adc) + Environment.NewLine + probe.Text;
    }

    private void HideHover()
    {
        _pointerPosition = null;
        _tipText = null;
        HoverTip.Visibility = Visibility.Collapsed;
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        HideHover();
        if (ShowingMechanics) HoverMechanics(null);
        _shownHole = null;
        _services?.Shell.ShowHole("");
        Viewport.SetCursor(null);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        bool dragged = _gestures.Dragged;
        _gestures.Release();
        // Soltar la captura dispara PointerCaptureLost: con el gesto ya cerrado, ese manejador no hace nada.
        Viewport.ReleasePointerCapture(e.Pointer);
        if (_cameraDrag) { _cameraDrag = false; return; }
        PointerPoint point = e.GetCurrentPoint(Viewport);
        if (ShowingMechanics)
        {
            ReleaseMechanicsAt(point.Position, dragged, point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased, e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control));
            return;
        }
        ReleaseAt(point.Position, dragged, point.Properties.PointerUpdateKind, e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control));
    }

    /// <summary>Soltar el botón <paramref name="kind"/> en <paramref name="position"/>: clic (seleccionar, colocar, cablear), soltar una pieza movida o el menú del clic derecho.</summary>
    private void ReleaseAt(Point position, bool dragged, PointerUpdateKind kind, bool extend)
    {
        if (Session is not { } session)
        {
            return;
        }

        // Clic derecho sin arrastre (arrastrar con él desplaza): selecciona lo que haya debajo y abre su menú.
        if (kind == PointerUpdateKind.RightButtonReleased)
        {
            if (dragged || session.Mode != EditorMode.Select)
            {
                return;
            }

            session.SelectAt(RayAt(position));
            _services!.Shell.Refresh();
            _services.Shell.ShowContextMenu(session.SelectedWire is not null ? ContextTarget.Wire : session.Selected is not null ? ContextTarget.Component : ContextTarget.Empty, Viewport, position);
            return;
        }

        // Un clic es soltar el izquierdo sin haber arrastrado; arrastrar es orbitar, salvo que se esté moviendo una pieza. Con Ctrl, el clic suma o quita de la selección.
        if (kind != PointerUpdateKind.LeftButtonReleased || !session.ReleaseAt(RayAt(position), Screen(position), extend))
        {
            return;
        }

        string? notice = session.Notice;
        if (session.Mode == EditorMode.Move)
        {
            session.Cancel(); // No cabía donde se soltó: la pieza se queda donde estaba.
        }

        if (session.ClickedWarning is { } warned)
        {
            _services!.Shell.ShowWarnings(warned);
        }

        _services!.Shell.Refresh(notice ?? (session.Selected is { } s ? $"Seleccionado {s}: arrastra para mover, R gira, Supr borra." : session.SelectedWire is { } w ? $"Cable {w} seleccionado: Supr borra." : null));
    }

    /// <summary>Windows quitó la captura sin un «botón soltado» (Alt+Tab, un diálogo) o canceló el puntero: no es un clic; la sesión aborta como con Esc (suelta el pulsador mantenido y limpia el arrastre) sin seleccionar ni colocar nada.</summary>
    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        HideHover();
        if (ShowingMechanics) ReleaseMechanics(e.GetCurrentPoint(Viewport).Position, _gestures.Dragged);
        if (!_gestures.Cancel())
        {
            return;
        }

        Session?.Cancel();
        _services?.Shell.Refresh();
        _dirty = true;
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Viewport);
        float steps = point.Properties.MouseWheelDelta / 120f;
        Ray ray = RayAt(point.Position);
        // Sobre un potenciómetro la rueda lo gira en caliente (sin rearmar la simulación) y no acerca la cámara; al pasar a otra pieza o al vacío el giro queda en un solo paso de deshacer (C3).
        if (Session is { } session)
        {
            if (session.MoveCursor(ray)) _dirty = true;
            bool cursor = e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift);
            if (session.TurnHovered(steps, cursor))
            {
                _dirty = true;
                SyncHover();
                if (session.HoverInteractive is { } turned && session.Definition(turned) is { } def)
                {
                    // El inspector sigue a la rueda: su deslizador y su rótulo enseñan el valor nuevo.
                    _services!.Shell.Refresh(def.Electrical.Sensor is { Quantity: var q } && !(cursor && def.HasCursor) && session.StimulusOf(turned) is { } value
                        ? $"{turned}: {q.Label(value)}{(def.HasCursor ? " (Mayús+rueda: el trimmer)" : "")}."
                        : $"{turned}: cursor al {session.PositionOf(turned):0.0%}.");
                }
                return;
            }
        }

        ExitLookThrough();
        // Hacia el punto de la superficie bajo el ratón; mirando al cielo, hacia el centro.
        StopAnimLookThrough();
        if (ray.HitPlaneY(0) is { } t) Camera.ZoomAt(steps, ray.At(t)); else Camera.Zoom(steps);
        _keepFit = null;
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

/// <summary>El SwapChainPanel del 3D, que además deja cambiar el cursor: <c>ProtectedCursor</c> es protected en WinUI y solo se toca desde dentro del propio elemento (C3, la mano sobre piezas interactivas).</summary>
internal sealed partial class CursorPanel : SwapChainPanel
{
    /// <summary>El cursor del sistema bajo el puntero (null: la flecha de siempre).</summary>
    public void SetCursor(InputSystemCursor? cursor) => ProtectedCursor = cursor;
}

/// <summary>Los triángulos de un GLB y su hash (<see cref="Assembly3DView.ReadMesh"/>).</summary>
internal sealed record LoadedMesh(TriangleMesh Triangles, string Hash);
