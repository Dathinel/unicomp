// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Camera;

/// <summary>Una cámara colocada en el montaje: su referencia (U7), su óptica y dónde mira.</summary>
public sealed record CameraSource(string Reference, CameraSpec Spec, CameraPose Pose);

/// <summary>Lo que ven las cámaras del montaje en un instante: las mallas con su matriz y las cámaras. Inmutable: lo arma el hilo de la interfaz y lo pinta el de las cámaras.</summary>
public sealed record CameraScene(IReadOnlyList<RenderItem> Items, IReadOnlyList<CameraSource> Cameras);

/// <summary>Una pieza colocada del montaje, sin saber de WinUI: lo que hace falta para pintarla desde una cámara.</summary>
public readonly record struct PlacedPiece(string Reference, string DefinitionId, Vec3 Position, float RotationDegrees, Quaternion? Orientation = null);

/// <summary>
/// Arma la <see cref="CameraScene"/> del montaje de circuito (§6.1): cada pieza con su malla del GLB en su sitio (giro sobre Y y posición, como
/// la dibuja el 3D), las placas bajo ellas y, por cada pieza con el bloque <c>camera</c> del catálogo, su <see cref="CameraSource"/> con la
/// pose de su óptica. Las mallas se leen una vez y se guardan (sin GPU: la cámara pinta en CPU). Una pieza sin GLB se salta.
/// </summary>
public sealed class CameraSceneBuilder(ComponentCatalog catalog, Func<ComponentDefinition, TriangleMesh?> loadMesh)
{
    private readonly Dictionary<string, TriangleMesh?> _meshes = new(StringComparer.Ordinal);

    /// <summary>Los GLB de la carpeta de la biblioteca.</summary>
    public static Func<ComponentDefinition, TriangleMesh?> FromLibrary(string folder) => definition =>
    {
        if (definition.File is null) return null;
        string path = Path.Combine(folder, definition.File);
        return File.Exists(path) ? TriangleMesh.FromGlb(GlbReader.Read(File.ReadAllBytes(path))) : null;
    };

    private TriangleMesh? MeshOf(string id)
    {
        if (_meshes.TryGetValue(id, out var cached)) return cached;
        var definition = catalog.Find(id);
        TriangleMesh? mesh = null;
        try
        {
            mesh = definition is null ? null : loadMesh(definition);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Un GLB que no se lee es una pieza que la cámara no ve, no un fallo de la simulación.
        }

        return _meshes[id] = mesh;
    }

    /// <summary>¿Alguna de estas piezas es una cámara? (para no armar nada en un montaje sin ellas).</summary>
    public bool HasCamera(IEnumerable<PlacedPiece> pieces) => pieces.Any(p => catalog.Find(p.DefinitionId)?.Electrical.Camera is not null);

    public CameraScene Build(IEnumerable<PlacedPiece> pieces, IEnumerable<(string DefinitionId, Matrix4x4 World)> boards)
    {
        var items = new List<RenderItem>();
        foreach (var (id, world) in boards)
            if (MeshOf(id) is { } board) items.Add(new RenderItem(board, world, Vector4.One));
        var cameras = new List<CameraSource>();
        foreach (var piece in pieces)
        {
            var world = Editor.SceneInstance.WorldOf(piece.Position, piece.RotationDegrees, piece.Orientation);
            if (MeshOf(piece.DefinitionId) is { } mesh) items.Add(new RenderItem(mesh, world, Vector4.One));
            if (catalog.Find(piece.DefinitionId) is not { Electrical.Camera: { } card } definition) continue;
            var lens = definition.Pivots?.FirstOrDefault(p => p.Name == card.Lens)?.Position;
            if (lens is null) continue;
            cameras.Add(new CameraSource(piece.Reference, card.ToSpec(), CameraPose.OfPart(world, new Vec3(lens.Value.X, lens.Value.Y, lens.Value.Z), card.ForwardVector(), card.UpVector())));
        }

        return new CameraScene(items, cameras);
    }
}

/// <summary>
/// Las cámaras virtuales del montaje por MJPEG local (§6.2, F6): un servidor en <c>127.0.0.1</c> y un hilo que pinta, de cada cámara que alguien
/// esté mirando, un cuadro nuevo a sus fps. Pinta sobre la última <see cref="CameraScene"/> que entregó la interfaz (<see cref="Update"/>); sin
/// espectadores no gasta nada. El ritmo es el del tiempo <b>virtual</b> mientras la simulación corre (a ×0,2 llegan 6 cuadros por segundo
/// de pared, como con una webcam lenta) y el de pared en reposo.
/// </summary>
public sealed class CameraService : IDisposable
{
    private readonly int _port;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, VirtualCamera> _cameras = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private MjpegServer? _server;
    private Thread? _thread;
    private CameraScene _scene = new([], []);
    private double _lastWall = -1;

    public CameraService(int port = MjpegServer.DefaultPort) => _port = port;

    /// <summary>El tiempo virtual de la simulación en marcha (s); null si no corre: entonces manda el reloj de pared.</summary>
    public Func<double?>? VirtualClock { get; set; }

    /// <summary>Submuestreo con el que se pinta el flujo: 2 mide el marcador a 0,2 mm (1, a 0,5 mm) y cuesta un 60 % más de tiempo de pintado.</summary>
    public int Supersample { get; set; } = 2;

    /// <summary>El puerto en el que escucha; null hasta que hay una cámara.</summary>
    public int? Port => _server?.Port;

    /// <summary>La dirección del flujo de una cámara del montaje (null si no hay).</summary>
    public string? Url(string reference) => _server is { } s && Has(reference) ? s.Url(reference) : null;

    public bool Has(string reference)
    {
        lock (_gate) return _cameras.ContainsKey(reference);
    }

    public IReadOnlyList<string> References
    {
        get { lock (_gate) return [.. _cameras.Keys]; }
    }

    /// <summary>Hay clientes pidiendo cuadros: la interfaz solo arma la escena cuando alguien mira.</summary>
    public bool Watching
    {
        get { lock (_gate) return _cameras.Values.Any(c => c.Feed.Watchers > 0); }
    }

    public long Frames(string reference)
    {
        lock (_gate) return _cameras.TryGetValue(reference, out var camera) ? camera.Frames : 0;
    }

    /// <summary>
    /// La escena de ahora: da de alta las cámaras nuevas (abre el servidor con la primera) y da de baja las que ya no están, cerrando sus
    /// flujos; sin cámaras el servidor se apaga y suelta el puerto. No lanza: lo que no se puede publicar (un puerto que no abre, un
    /// nombre vacío) queda en <see cref="LastError"/>, porque lo llama el temporizador de la interfaz.
    /// </summary>
    public void Update(CameraScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        MjpegServer? closing = null;
        lock (_gate)
        {
            _scene = scene;
            foreach (string gone in _cameras.Keys.Except(scene.Cameras.Select(c => c.Reference)).ToList())
            {
                _cameras.Remove(gone);
                _server?.Remove(gone);
            }

            foreach (var source in scene.Cameras)
            {
                try
                {
                    if (_cameras.TryGetValue(source.Reference, out var existing) && existing.Spec == Specialized(source.Spec)) continue;
                    _server ??= new MjpegServer(_port);
                    string reference = source.Reference;
                    var camera = new VirtualCamera(reference, Specialized(source.Spec), () => ViewOf(reference));
                    _server.Set(reference, camera.Feed, camera.Spec.InfoJson(reference));
                    _cameras[reference] = camera;
                    LastError = null;
                }
                catch (Exception e) when (e is ArgumentException or System.Net.Sockets.SocketException or InvalidOperationException or ObjectDisposedException)
                {
                    LastError = $"La cámara «{source.Reference}» no se pudo publicar: {e.Message}";
                }
            }

            if (_cameras.Count == 0 && _server is not null)
            {
                closing = _server;
                _server = null;
            }
            else if (_cameras.Count > 0 && _thread is null)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "Cámaras virtuales", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
        }

        closing?.Dispose();
    }

    /// <summary>Por qué la última <see cref="Update"/> no pudo publicar una cámara (null si fue bien).</summary>
    public string? LastError { get; private set; }

    /// <summary>La simulación se rearmó: el reloj virtual vuelve a 0 y cada cámara espera su primer cuadro.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            foreach (var camera in _cameras.Values) camera.Reset();
            _lastWall = -1;
        }
    }

    /// <summary>Saca un cuadro ahora de la cámara (para la autoprueba y los <c>.jpg</c> sueltos); false si esa cámara no está.</summary>
    public bool CaptureNow(string reference)
    {
        VirtualCamera? camera;
        lock (_gate) _cameras.TryGetValue(reference, out camera);
        return camera?.Capture() == true;
    }

    private CameraSpec Specialized(CameraSpec spec) => spec with { Supersample = Supersample };

    private (IReadOnlyList<RenderItem> Items, CameraPose Pose)? ViewOf(string reference)
    {
        CameraScene scene;
        lock (_gate) scene = _scene;
        var source = scene.Cameras.FirstOrDefault(c => c.Reference == reference);
        return source is null ? null : (scene.Items, source.Pose);
    }

    private void Loop()
    {
        var wall = System.Diagnostics.Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested)
        {
            Thread.Sleep(5);
            VirtualCamera[] cameras;
            lock (_gate) cameras = [.. _cameras.Values.Where(c => c.Feed.Watchers > 0)];
            if (cameras.Length == 0) continue;
            double now = VirtualClock?.Invoke() ?? wall.Elapsed.TotalSeconds;
            // Un reloj que retrocede (se rearmó la simulación) o pasa de virtual a pared no debe dejar la cámara esperando a un futuro lejano.
            if (_lastWall >= 0 && now + 1e-9 < _lastWall) Reset();
            _lastWall = now;
            foreach (var camera in cameras)
            {
                if (!camera.Due(now)) continue;
                try
                {
                    camera.Capture();
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or IndexOutOfRangeException or OutOfMemoryException)
                {
                    // Una escena imposible de pintar deja la cámara sin cuadro nuevo, no tumba la App.
                    System.Diagnostics.Trace.WriteLine($"Unicomp: la cámara {camera.Name} no pudo pintar: {e.Message}");
                }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(3000);
        _server?.Dispose();
        _stop.Dispose();
    }
}
