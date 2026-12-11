// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Devices;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Sync;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Physics;

/// <summary>Cómo se mueven dos cuerpos entre sí, traducido de sus relaciones o de su unión de fabricación.</summary>
public enum SceneJointKind
{
    Fixed, Hinge, Slider,
    /// <summary>Gira y desliza a lo largo de un eje (concéntrica sola).</summary>
    Cylindrical,
    /// <summary>Desliza sobre un plano y gira alrededor de su normal (coincidente de planos sola).</summary>
    Planar,
    /// <summary>Rótula (coincidente de puntos).</summary>
    Ball,
    Gear, RackPinion,
}

/// <summary>Un cuerpo de la física: un subensamblaje rígido o una pieza (Key es el de <see cref="AssemblySolver.BodyOf"/>).</summary>
public sealed record SceneBody(string Key, string Name, IReadOnlyList<string> Parts, int Index, BodyMotion Motion, double Mass, bool Ccd, string? MaterialId);

/// <summary>Una unión de la física entre dos cuerpos (BodyA vacío: el mundo), con las relaciones o la unión de fabricación de las que sale.</summary>
public sealed record SceneJoint(SceneJointKind Kind, string BodyA, string BodyB, int Index, IReadOnlyList<string> From);

/// <summary>Un aviso al armar la física («la paleta no tiene material: 1,5 g/cm³ y fricción 0,5»).</summary>
public sealed record PhysicsNotice(string Code, string Text);

public sealed class PhysicsSceneOptions
{
    public MaterialLibrary? Materials { get; init; }
    public CommercialLibrary? Commercials { get; init; }
    /// <summary>La malla (metros, marco de la pieza) de una pieza; null: la de <see cref="MechanicsMesh.Build"/> (las modeladas las da la sesión de piezas).</summary>
    public Func<MechPart, TriangleMesh?>? Mesh { get; init; }
    /// <summary>Dónde empieza cada pieza (mm); las que falten, en su Pose. Lo normal: los marcos resueltos de <see cref="AssemblySolver"/>.</summary>
    public IReadOnlyDictionary<string, Rigid>? Frames { get; init; }
    /// <summary>Hilos del JobSystem de Jolt (diseno-micros-fisica.md §8.1: 2).</summary>
    public int Threads { get; init; } = 2;
    /// <summary>Un suelo fijo bajo lo más bajo del ensamble: la mesa en la que está.</summary>
    public bool Floor { get; init; } = true;
    /// <summary>Por debajo de esta medida (mm) un cuerpo que se mueve lleva CCD (monedas, piezas finas: §5.5).</summary>
    public double CcdBelow { get; init; } = 5;
    /// <summary>Subpasos de colisión por paso (§5.5: 2).</summary>
    public int CollisionSteps { get; init; } = 2;
    /// <summary>Muelle del arrastre con el ratón (Hz) y su amortiguamiento (1 = crítico).</summary>
    public double DragFrequency { get; init; } = 5;
    public double DragDamping { get; init; } = 1;
}

/// <summary>
/// La física de un montaje (diseno-micros-fisica.md §5.2): cada cuerpo de <see cref="MechanicsModel"/> (un subensamblaje rígido o una
/// pieza) es un cuerpo de Jolt con su forma (casco convexo de su malla si se mueve, la malla tal cual si está fijo), su masa (la de la
/// lista de materiales, D-001) y su inercia exacta de la malla; las relaciones del ensamblaje (C4) y, donde no hay, las uniones de
/// fabricación, son uniones de Jolt; los pares de materiales dan la fricción y la restitución. Solo lee el modelo. Se usa desde el
/// hilo del mundo (<see cref="Advance"/>) y desde la interfaz (<see cref="Frames"/>, el arrastre): un candado los separa.
/// </summary>
public sealed class PhysicsScene : IPhysicsStepper, IDisposable
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    // Lo que se usa sin material (diseno-micros-fisica.md §5.2: con aviso).
    private const double DefaultDensity = 1500, DefaultFriction = 0.5;

    private readonly MechanicsModel _model;
    private readonly PhysicsSceneOptions _options;
    private readonly Lock _gate = new();
    private PhysicsWorld _world = null!;
    private readonly List<SceneBody> _bodies = [];
    private readonly List<SceneJoint> _joints = [];
    private readonly List<PhysicsNotice> _notices = [];
    // Por pieza: su cuerpo y su marco dentro de él (mm).
    private readonly Dictionary<string, (int Body, Rigid Local)> _partIn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _bodyIndex = new(StringComparer.Ordinal);
    private float[] _poses = [];
    private int _drag = -1;
    private Vec3 _dragTarget;
    private readonly List<IPhysicsDevice> _devices = [];
    private readonly ModelContext _context = new();
    private CircuitSimulation? _circuit;

    /// <summary>Lo que ve la cara física de un modelo de F4: el dispositivo de la escena con los instantes pasados al reloj del MNA.</summary>
    private sealed class ModelContext : IPhysicsContext
    {
        public IPhysicsDevice Device { get; set; } = null!;

        public double Offset { get; set; }

        public double Time { get; set; }

        public bool TryRead(string quantity, out double value) => Device.TryRead(quantity, out value);

        public void Apply(string output, double value) => Device.Apply(output, value);

        public IReadOnlyList<(double Time, bool Level)> Edges(string signal)
        {
            var edges = Device.Edges(signal);
            return edges.Count == 0 ? [] : [.. edges.Select(e => (e.Time + Offset, e.Level))];
        }
    }

    private PhysicsScene(MechanicsModel model, PhysicsSceneOptions options) => (_model, _options) = (model, options);

    /// <summary>Por qué no hay física (falta unicomp_jolt.dll); null si la hay.</summary>
    public static string? Missing => PhysicsWorld.Missing;

    public static PhysicsScene Build(MechanicsModel model, PhysicsSceneOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var scene = new PhysicsScene(model, options ?? new PhysicsSceneOptions());
        scene.Populate();
        return scene;
    }

    public PhysicsWorld World => _world;
    public IReadOnlyList<SceneBody> Bodies => _bodies;
    public IReadOnlyList<SceneJoint> Joints => _joints;
    public IReadOnlyList<PhysicsNotice> Notices => _notices;

    /// <summary>Subpasos de colisión por paso: el impulso de una unión que da Jolt es el del último.</summary>
    public int CollisionSteps => _options.CollisionSteps;

    /// <summary>La biblioteca de materiales de la escena (reflectancia de los sensores ópticos); null sin ella.</summary>
    public MaterialLibrary? Materials => _options.Materials;

    /// <summary>Antes de cada paso del MNA (de <paramref name="dt"/> desde <paramref name="time"/>, s): los sensores ponen lo que cambió dentro.</summary>
    public void BeforeCircuitStep(double time, double dt)
    {
        lock (_gate)
            foreach (var d in _devices) d.BeforeCircuitStep(time, dt);
    }

    /// <summary>Segundos simulados desde que se armó (o se reinició).</summary>
    public double Time { get; private set; }

    public long Steps { get; private set; }

    /// <summary>Tiempo de pared que llevan los pasos (para experimentos.md: µs por paso).</summary>
    public TimeSpan StepWall { get; private set; }

    /// <summary>Los actuadores y sensores acoplados (§5.3), en el orden en que se llaman en cada paso.</summary>
    public IReadOnlyList<IPhysicsDevice> Devices => _devices;

    /// <summary>El circuito simulado al que van acoplados; null sin circuito.</summary>
    public CircuitSimulation? Circuit => _circuit;

    /// <summary>Acopla un actuador o sensor: se ata a la escena ahora y cada vez que se rearma.</summary>
    public void Add(IPhysicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        lock (_gate)
        {
            _devices.Add(device);
            device.Attach(this);
            device.Couple(_circuit);
        }
    }

    public void Couple(CircuitSimulation? circuit)
    {
        lock (_gate)
        {
            // Sin circuito, los modelos de F4 que tomaron lo suyo de la física (el servo, los sensores) vuelven a su modo autónomo.
            if (circuit is null && _circuit is { } old)
                foreach (var d in _devices)
                    if (d.Component is { } component) old.Devices.PhysicsDetached(component, old.Simulator.Time);
            _circuit = circuit;
            foreach (var d in _devices) d.Couple(circuit);
        }
    }

    /// <summary>Dónde está ahora la pieza (marco del ensamble, mm); null si no está en la escena.</summary>
    public Rigid? FrameOf(string partId)
    {
        lock (_gate)
        {
            if (!_partIn.TryGetValue(partId, out var p)) return null;
            var pose = _world.Pose(p.Body);
            Span<float> f = [pose.Position.X, pose.Position.Y, pose.Position.Z, pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W];
            return p.Local.Then(BodyFrame(f));
        }
    }

    /// <summary>El índice del cuerpo de una pieza y su marco dentro de él (mm); null si no está.</summary>
    public (int Body, Rigid Local)? PartIn(string partId) => _partIn.TryGetValue(partId, out var p) ? p : null;

    public SceneBody? BodyOf(string partId) => _partIn.TryGetValue(partId, out var p) ? _bodies.Find(b => b.Index == p.Body) : null;

    /// <summary>La unión que salió de una relación (o de una unión de fabricación), o null.</summary>
    public SceneJoint? JointFrom(string id) => _joints.Find(j => j.From.Contains(id));

    public void Dispose()
    {
        lock (_gate) _world?.Dispose();
    }

    public void Restart()
    {
        lock (_gate)
        {
            _world.Dispose();
            _bodies.Clear();
            _joints.Clear();
            _notices.Clear();
            _partIn.Clear();
            _bodyIndex.Clear();
            _drag = -1;
            Time = 0;
            Steps = 0;
            StepWall = TimeSpan.Zero;
            Populate();
            foreach (var d in _devices) d.Attach(this);
        }
    }

    public void Advance(double seconds)
    {
        lock (_gate)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_drag >= 0) _world.MoveDrag(_drag, _dragTarget, seconds);
            foreach (var d in _devices) d.Before(this, seconds);
            _world.Step(seconds, _options.CollisionSteps);
            Time += seconds;
            foreach (var d in _devices) d.After(this, seconds);
            if (_circuit is { } circuit)
            {
                // El paso empezó en Time − seconds de la física, que para el MNA es su instante de ahora.
                _context.Offset = circuit.Simulator.Time - (Time - seconds);
                _context.Time = circuit.Simulator.Time;
                foreach (var d in _devices)
                    if (d.Component is { } component)
                    {
                        _context.Device = d;
                        circuit.Devices.Physics(component, _context, seconds);
                    }
            }
            Steps++;
            StepWall += System.Diagnostics.Stopwatch.GetElapsedTime(started);
        }
    }

    /// <summary>Dónde está cada pieza ahora (mm, el marco del ensamble): lo que pinta el 3D.</summary>
    public Dictionary<string, Rigid> Frames()
    {
        lock (_gate)
        {
            if (_poses.Length < _world.BodyCount * 7) _poses = new float[_world.BodyCount * 7];
            _world.ReadPoses(_poses);
            var frames = new Dictionary<string, Rigid>(_partIn.Count, StringComparer.Ordinal);
            foreach (var (id, (body, local)) in _partIn)
                frames[id] = local.Then(BodyFrame(_poses.AsSpan(body * 7, 7)));
            return frames;
        }
    }

    /// <summary>Agarra la pieza por <paramref name="pointMm"/> (mundo, mm) con un muelle hacia el ratón; false si no se mueve.</summary>
    public bool BeginDrag(string partId, Point3d pointMm)
    {
        lock (_gate)
        {
            EndDragLocked();
            if (!_partIn.TryGetValue(partId, out var p) || _bodies.Find(b => b.Index == p.Body) is not { Motion: BodyMotion.Dynamic }) return false;
            _dragTarget = Meters(pointMm);
            _drag = _world.BeginDrag(p.Body, _dragTarget, _options.DragFrequency, _options.DragDamping);
            return true;
        }
    }

    /// <summary>A dónde tira el ratón (mm); se aplica en el próximo paso.</summary>
    public void MoveDrag(Point3d targetMm)
    {
        lock (_gate) _dragTarget = Meters(targetMm);
    }

    public void EndDrag()
    {
        lock (_gate) EndDragLocked();
    }

    public bool Dragging
    {
        get { lock (_gate) return _drag >= 0; }
    }

    private void EndDragLocked()
    {
        if (_drag < 0) return;
        _world.EndDrag(_drag);
        _drag = -1;
    }

    private static Vec3 Meters(Point3d mm) => new((float)(mm.X * 1e-3), (float)(mm.Y * 1e-3), (float)(mm.Z * 1e-3));

    private static Vec3 Dir(Point3d d) => Vec3.Normalize(new Vec3((float)d.X, (float)d.Y, (float)d.Z));

    /// <summary>El marco del cuerpo (mm) de su pose de Jolt (m).</summary>
    private static Rigid BodyFrame(ReadOnlySpan<float> pose) =>
        Rigid.FromPose(new Pose(new Geometry.Vector3(pose[0] * 1000, pose[1] * 1000, pose[2] * 1000), pose[3], pose[4], pose[5], pose[6]));

    private void Note(string code, string text) => _notices.Add(new PhysicsNotice(code, text));

    /// <summary>Un aviso de quien acopla la escena (una pieza con Device que no está en el circuito).</summary>
    internal void AddNotice(string code, string text)
    {
        lock (_gate) Note(code, text);
    }

    private string PartName(string id) => _model.Parts.Find(p => p.Id == id)?.Name ?? id;

    // ---------------------------------------------------------------- Armado

    private void Populate()
    {
        var parts = _model.Parts.DistinctBy(p => p.Id).ToList();
        _world = PhysicsWorld.Create(Math.Max(16, parts.Count + 8), _options.Threads);
        var start = parts.ToDictionary(p => p.Id, p => _options.Frames is { } f && f.TryGetValue(p.Id, out var r) ? r : Rigid.FromPose(p.Pose), StringComparer.Ordinal);
        var commercials = _options.Commercials;
        var materials = _options.Materials;
        Func<MechPart, TriangleMesh?> meshOf = _options.Mesh ?? (p => commercials is null ? null : MechanicsMesh.Build(p, _model, commercials));

        // Los cuerpos fijos: relación Fija y apoyo Fijo (empotrado); un Pinned es una rótula al mundo.
        var bodyKey = parts.ToDictionary(p => p.Id, p => AssemblySolver.BodyOf(_model, p), StringComparer.Ordinal);
        var grounded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in _model.Mates.Where(m => m is { Kind: MateKind.Fixed, Suppressed: false } && bodyKey.ContainsKey(m.A.PartId))) grounded.Add(bodyKey[m.A.PartId]);
        foreach (var s in _model.Supports.Where(s => s.Kind == SupportKind.Fixed && bodyKey.ContainsKey(s.PartId))) grounded.Add(bodyKey[s.PartId]);

        // Índices de material para la tabla de pares.
        var materialIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        double lowest = double.PositiveInfinity;
        foreach (var group in parts.GroupBy(p => bodyKey[p.Id]))
        {
            var members = group.ToList();
            var reference = start[members[0].Id];
            var toBody = reference.Inverse();
            bool fixedBody = grounded.Contains(group.Key);
            var hulls = new List<Vec3[]>();
            var triangles = new List<Vec3>();
            var masses = new List<BodyMass>();
            string? material = null;
            var withMesh = new List<string>();
            bool convex = true;
            foreach (var part in members)
            {
                var mesh = meshOf(part);
                if (mesh is null || mesh.Indices.Count < 3)
                {
                    Note("FISICA_SIN_GEOMETRIA", $"«{part.Name}» no tiene geometría: no entra en la física.");
                    continue;
                }
                withMesh.Add(part.Id);
                var local = start[part.Id].Then(toBody);
                // Malla en el marco del cuerpo, en metros.
                var pts = new Vec3[mesh.Positions.Count];
                for (int i = 0; i < pts.Length; i++)
                {
                    var q = local.Apply(new Point3d(mesh.Positions[i].X * 1000.0, mesh.Positions[i].Y * 1000.0, mesh.Positions[i].Z * 1000.0));
                    pts[i] = new Vec3((float)(q.X * 1e-3), (float)(q.Y * 1e-3), (float)(q.Z * 1e-3));
                    var w = start[part.Id].Apply(new Point3d(mesh.Positions[i].X * 1000.0, mesh.Positions[i].Y * 1000.0, mesh.Positions[i].Z * 1000.0));
                    lowest = Math.Min(lowest, w.Y);
                }
                if (fixedBody)
                {
                    foreach (uint vi in mesh.Indices) triangles.Add(pts[vi]);
                    convex = convex && IsConvex(pts, mesh.Indices);
                }
                hulls.Add(Distinct(pts));

                var mat = materials is null ? null : MechanicsBom.MaterialOf(part, materials, commercials ?? EmptyCommercials) ?? CommercialMaterial(part, materials, commercials);
                material ??= mat?.Id;
                double? grams = materials is null ? null : MechanicsBom.UnitMass(_model, part, materials, commercials ?? EmptyCommercials);
                var props = BodyMass.OfMesh(pts, mesh.Indices, mat?.Density ?? DefaultDensity);
                if (mat is null && grams is null && !fixedBody)
                    Note("FISICA_SIN_MATERIAL", $"«{part.Name}» no tiene material: se simula con 1,5 g/cm³ y fricción 0,5.");
                if (props is { } mp)
                    masses.Add(grams is > 0 ? mp.WithMass(grams.Value * 1e-3) : mp);
                else if (!fixedBody)
                    Note("FISICA_MALLA_ABIERTA", $"«{part.Name}»: su malla no es cerrada; la masa y la inercia salen de su envolvente convexa.");
            }
            if (withMesh.Count == 0) continue;

            int shape;
            var motion = fixedBody ? BodyMotion.Static : BodyMotion.Dynamic;
            // Un fijo cóncavo (canaleta, embudo) va como su malla; uno convexo (una placa, una pared), como sólido: una malla no tiene
            // dentro y lo que gira rápido (una moneda) la puede cruzar de un paso a otro.
            if (fixedBody && !convex)
                shape = _world.Mesh([.. triangles], [.. Enumerable.Range(0, triangles.Count)]);
            else
            {
                var shapes = hulls.Select(h => Hull(h, group.Key)).ToArray();
                shape = shapes.Length == 1 ? shapes[0] : _world.Compound(shapes, new Vec3[shapes.Length], Enumerable.Repeat(Quat.Identity, shapes.Length).ToArray());
            }

            // Medidas del cuerpo (mm) para el CCD: lo más fino que tiene.
            var all = fixedBody ? triangles : hulls.SelectMany(h => h).ToList();
            var min = all.Aggregate(new Vec3(float.MaxValue), Vec3.Min);
            var max = all.Aggregate(new Vec3(float.MinValue), Vec3.Max);
            var size = (max - min) * 1000;
            bool ccd = !fixedBody && Math.Min(size.X, Math.Min(size.Y, size.Z)) < _options.CcdBelow;

            int matIndex = -1;
            if (material is not null && !materialIndex.TryGetValue(material, out matIndex))
            {
                matIndex = materialIndex.Count;
                materialIndex[material] = matIndex;
            }
            var mass = masses.Count > 0 ? BodyMass.Combine(masses) : (BodyMass?)null;
            var pose = reference.ToPose();
            var spec = new BodySpec(shape, motion, Meters(new Point3d(pose.Position.X, pose.Position.Y, pose.Position.Z)), Quat.Normalize(new Quat(pose.Qx, pose.Qy, pose.Qz, pose.Qw)))
            {
                Mass = mass?.Mass ?? 0,
                CenterOfMass = mass?.Center,
                Inertia = mass?.Inertia,
                Friction = DefaultFriction,
                Material = matIndex,
                Ccd = ccd,
            };
            int index = _world.AddBody(spec);
            _bodyIndex[group.Key] = index;
            foreach (var id in withMesh) _partIn[id] = (index, start[id].Then(toBody));
            string name = group.Key.StartsWith("g:", StringComparison.Ordinal) ? group.Key[2..] : members[0].Name;
            _bodies.Add(new SceneBody(group.Key, name, withMesh, index, motion, fixedBody ? 0 : _world.Mass(index).Mass, ccd, material));
        }

        Pairs(materialIndex, materials);
        if (_options.Floor && double.IsFinite(lowest)) AddFloor(lowest);
        if (_bodies.Count > 0 && !_bodies.Any(b => b.Motion == BodyMotion.Static))
            Note("FISICA_NADA_FIJO", "Nada del ensamble está fijo (relación Fija o apoyo empotrado): todo cae hasta el suelo.");

        foreach (var s in _model.Supports.Where(s => s.Kind == SupportKind.Pinned && _partIn.ContainsKey(s.PartId)))
        {
            var (body, _) = _partIn[s.PartId];
            var p = Meters(start[s.PartId].Apply(new Point3d(s.Point.X, s.Point.Y, s.Point.Z)));
            double inf = double.PositiveInfinity;
            int j = _world.SixDof(-1, body, p, Vec3.UnitX, Vec3.UnitY, [1, 1, 1, -inf, -inf, -inf], [0, 0, 0, inf, inf, inf]);
            _joints.Add(new SceneJoint(SceneJointKind.Ball, "", KeyOf(body), j, [$"apoyo:{s.PartId}"]));
        }
        foreach (var s in _model.Supports.Where(s => s.Kind == SupportKind.Roller && _partIn.ContainsKey(s.PartId)))
            Note("FISICA_APOYO", $"El apoyo deslizante de «{PartName(s.PartId)}» no pasa a la física: la pieza queda libre (o en el suelo).");

        Mates(start, bodyKey);
        StartingOverlaps(start);
    }

    private static readonly CommercialLibrary EmptyCommercials = new(1, new ThreadTable("", "", []), [], new NutSeries("", "", "", []), new WasherSeries("", "", "", []), [],
        new MagnetTable("", [], []), []);

    /// <summary>El material de un comercial por su tabla: la serie de la tornillería, el artículo, el separador o el acero de rodamiento.</summary>
    private static Material? CommercialMaterial(MechPart part, MaterialLibrary materials, CommercialLibrary? c)
    {
        if (c is null || part.Kind != PartKind.Commercial || part.DefinitionId is not { } id) return null;
        string code = id.Split('-')[0];
        string? material = c.Items.FirstOrDefault(i => i.Id == id)?.MaterialId
            ?? (c.Standoffs is { } so && so.Sizes.Any(s => s.Designation == id) ? so.MaterialId : null)
            ?? (c.Bearings.Any(b => b.Designation == id) ? "acero-100cr6" : null)
            ?? c.Bolts.FirstOrDefault(b => CommercialLibrary.Code(b.Standard) == code)?.MaterialId
            ?? (CommercialLibrary.Code(c.Nuts.Standard) == code ? c.Nuts.MaterialId : null)
            ?? (c.LockNuts is { } ln && CommercialLibrary.Code(ln.Standard) == code ? ln.MaterialId : null)
            ?? (CommercialLibrary.Code(c.Washers.Standard) == code ? c.Washers.MaterialId : null);
        return material is null ? null : materials.Find(material);
    }

    private string KeyOf(int body) => _bodies.Find(b => b.Index == body)?.Key ?? "";

    private static Vec3[] Distinct(Vec3[] points) => [.. points.Distinct()];

    /// <summary>¿Todos los vértices quedan detrás (o en) el plano de cada triángulo? Una malla cerrada con las caras hacia fuera, convexa.</summary>
    internal static bool IsConvex(Vec3[] points, IReadOnlyList<uint> indices)
    {
        const float Tolerance = 1e-5f; // 0,01 mm
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            Vec3 a = points[indices[t]], n = Vec3.Cross(points[indices[t + 1]] - a, points[indices[t + 2]] - a);
            float length = n.Length();
            if (length < 1e-12f) continue;
            n /= length;
            foreach (var p in points)
                if (Vec3.Dot(p - a, n) > Tolerance) return false;
        }
        return true;
    }

    /// <summary>El casco convexo; si Jolt no puede (demasiados vértices o casi plano), con menos puntos, y si no, la caja.</summary>
    private int Hull(Vec3[] points, string key)
    {
        try
        {
            return _world.Convex(points, ConvexRadius(points));
        }
        catch (PhysicsException)
        {
            var min = points.Aggregate(new Vec3(float.MaxValue), Vec3.Min);
            var max = points.Aggregate(new Vec3(float.MinValue), Vec3.Max);
            var half = Vec3.Max((max - min) / 2, new Vec3(1e-4f));
            Note("FISICA_CASCO", $"«{key[2..]}»: su envolvente convexa no se pudo hacer; va como su caja.");
            int box = _world.Box(half);
            return _world.Compound([box], [(min + max) / 2], [Quat.Identity]);
        }
    }

    /// <summary>Radio de redondeo de las aristas del casco: 0,2 mm o lo que quepa en la pieza más fina.</summary>
    private static double ConvexRadius(Vec3[] points)
    {
        var min = points.Aggregate(new Vec3(float.MaxValue), Vec3.Min);
        var max = points.Aggregate(new Vec3(float.MinValue), Vec3.Max);
        var size = max - min;
        return Math.Min(2e-4, Math.Min(size.X, Math.Min(size.Y, size.Z)) * 0.1);
    }

    private void AddFloor(double lowestMm)
    {
        int box = _world.Box(new Vec3(5, 0.01f, 5), 0.001);
        int floor = _world.AddBody(new BodySpec(box, BodyMotion.Static, new Vec3(0, (float)(lowestMm * 1e-3) - 0.01f, 0), Quat.Identity) { Friction = DefaultFriction });
        _bodies.Add(new SceneBody("suelo", "Suelo", [], floor, BodyMotion.Static, 0, false, null));
    }

    /// <summary>Los pares de materiales de la biblioteca entre los materiales que hay; los que faltan, en un aviso.</summary>
    private void Pairs(Dictionary<string, int> index, MaterialLibrary? materials)
    {
        if (materials is null) return;
        var ids = index.Keys.Order(StringComparer.Ordinal).ToList();
        var missing = new List<string>();
        for (int i = 0; i < ids.Count; i++)
            for (int k = i; k < ids.Count; k++)
            {
                if (materials.Pair(ids[i], ids[k]) is { } p) _world.SetPair(index[ids[i]], index[ids[k]], p.Friction, p.Restitution);
                else missing.Add($"{materials.Find(ids[i])?.Name ?? ids[i]} – {materials.Find(ids[k])?.Name ?? ids[k]}");
            }
        if (missing.Count > 0)
            Note("FISICA_PAR", $"Sin fricción medida para {string.Join("; ", missing)}: se usa 0,5 y sin rebote (añada el par en materiales.json).");
    }

    /// <summary>Las piezas que ya empiezan una dentro de otra (un tornillo en su agujero teselado) no chocan entre sí: si no, saltarían.</summary>
    private void StartingOverlaps(Dictionary<string, Rigid> start)
    {
        if (_options.Commercials is not { } commercials) return;
        InterferenceReport report;
        try
        {
            report = Interference.Check(_model, commercials, new InterferenceOptions { Frames = start, Margin = 0, Modeled = _options.Mesh });
        }
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or KernelException)
        {
            Note("FISICA_INTERFERENCIAS", "No se pudo mirar qué piezas empiezan metidas una en otra (falta Manifold): si alguna salta al simular, revise las interferencias.");
            return;
        }
        foreach (var c in report.Interferences)
        {
            string a = c.A.Split('#')[0], b = c.B.Split('#')[0];
            if (!_partIn.TryGetValue(a, out var pa) || !_partIn.TryGetValue(b, out var pb) || pa.Body == pb.Body) continue;
            _world.IgnorePair(pa.Body, pb.Body);
            Note("FISICA_SOLAPE", $"«{PartName(a)}» y «{PartName(b)}» empiezan metidas una en otra: no chocan entre sí en la física.");
        }
    }

    // ---------------------------------------------------------------- Relaciones

    /// <summary>Lo que vale una relación en el marco de partida: origen y dirección en el mundo (mm).</summary>
    private static (Point3d Origin, Point3d Direction) At(MateRef r, Dictionary<string, Rigid> start) => AssemblySolver.Eqs.Geometry(r, start[r.PartId]);

    private void Mates(Dictionary<string, Rigid> start, Dictionary<string, string> bodyKey)
    {
        var active = _model.Mates.Where(m => !m.Suppressed && m.Kind != MateKind.Fixed && m.B is not null && m.Parts.All(start.ContainsKey) && !m.A.Lost && !m.B.Lost).ToList();
        string Body(string part) => bodyKey[part];
        static (string, string) PairOf(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
        var geometric = active.Where(m => m.Kind is not (MateKind.Gear or MateKind.RackPinion or MateKind.Screw or MateKind.Cam) && Body(m.A.PartId) != Body(m.B!.PartId)).ToList();
        var mated = new HashSet<(string, string)>();
        foreach (var pair in geometric.GroupBy(m => PairOf(Body(m.A.PartId), Body(m.B!.PartId))))
        {
            if (!_bodyIndex.TryGetValue(pair.Key.Item1, out int a) || !_bodyIndex.TryGetValue(pair.Key.Item2, out int b)) continue;
            int before = _joints.Count;
            Pair(a, b, pair.Key.Item1, pair.Key.Item2, [.. pair], start);
            // Solo cuenta si salió una unión: una relación que solo orienta no anula la unión de fabricación (atornillada, pegada).
            if (_joints.Count > before) mated.Add(pair.Key);
        }

        // Uniones de fabricación entre cuerpos sin relaciones: atornillada, pegada, remachada y ranura = fija.
        foreach (var j in _model.Joints)
        {
            var bodies = j.Parts.Where(bodyKey.ContainsKey).Select(Body).Distinct().ToList();
            for (int i = 1; i < bodies.Count; i++)
            {
                var key = PairOf(bodies[0], bodies[i]);
                if (mated.Contains(key) || !_bodyIndex.TryGetValue(bodies[0], out int a) || !_bodyIndex.TryGetValue(bodies[i], out int b)) continue;
                switch (j.Kind)
                {
                    case JointKind.Bolted or JointKind.Glued or JointKind.PrintedRivet or JointKind.Slot:
                        _joints.Add(new SceneJoint(SceneJointKind.Fixed, bodies[0], bodies[i], _world.Fixed(a, b), [j.Id]));
                        mated.Add(key);
                        break;
                    case JointKind.Bearing:
                        Note("FISICA_RODAMIENTO", $"El rodamiento {Label(j)} no tiene relación concéntrica: las piezas quedan sueltas (añada la concéntrica y la coincidente del eje).");
                        break;
                }
            }
        }

        foreach (var m in active.Where(m => m.Kind is MateKind.Gear or MateKind.RackPinion or MateKind.Screw or MateKind.Cam))
            Mechanism(m, start, Body);
    }

    private static string Label(MechJoint j) => j.Name.Length > 0 ? $"«{j.Name}»" : j.Id;

    private double ValueOf(Mate m) => AssemblySolver.Eqs.Create(m, _model, _model.Parts.First(p => p.Id == m.A.PartId)).Value;

    /// <summary>Las relaciones entre dos cuerpos (a y b, con sus claves) traducidas a una unión de Jolt.</summary>
    private void Pair(int a, int b, string keyA, string keyB, List<Mate> mates, Dictionary<string, Rigid> start)
    {
        var ids = mates.Select(m => m.Id).ToList();
        string names = string.Join(", ", mates.Select(AssemblySolver.Label));
        void Add(SceneJointKind kind, int joint) => _joints.Add(new SceneJoint(kind, keyA, keyB, joint, ids));
        var main = mates.Where(m => !m.IsLimit).ToList();
        if (main.Any(m => m.Kind == MateKind.Lock))
        {
            Add(SceneJointKind.Fixed, _world.Fixed(a, b));
            return;
        }

        static bool Kinds(Mate m, MateGeometry x, MateGeometry y) => m.A.Kind == x && m.B!.Kind == y;
        var axes = main.Where(m => m.Kind == MateKind.Concentric && Kinds(m, MateGeometry.Axis, MateGeometry.Axis)).Select(m => At(m.A, start)).ToList();
        var planes = main.Where(m => m.Kind is MateKind.Coincident or MateKind.Distance && Kinds(m, MateGeometry.Plane, MateGeometry.Plane)).Select(m => At(m.A, start).Direction).ToList();
        var points = main.Where(m => m.Kind == MateKind.Coincident && Kinds(m, MateGeometry.Point, MateGeometry.Point)).Select(m => At(m.A, start).Origin).ToList();
        // Paralela, perpendicular y ángulo solo quitan giros.
        var orient = main.Where(m => m.Kind is MateKind.Parallel or MateKind.Perpendicular or MateKind.Angle).Select(m => At(m.A, start).Direction).ToList();
        var other = main.Where(m => !(m.Kind == MateKind.Concentric && Kinds(m, MateGeometry.Axis, MateGeometry.Axis))
            && !(m.Kind is MateKind.Coincident or MateKind.Distance && Kinds(m, MateGeometry.Plane, MateGeometry.Plane))
            && !(m.Kind == MateKind.Coincident && Kinds(m, MateGeometry.Point, MateGeometry.Point))
            && m.Kind is not (MateKind.Parallel or MateKind.Perpendicular or MateKind.Angle)).ToList();
        foreach (var m in other)
            Note("FISICA_RELACION", $"{AssemblySolver.Label(m)} ({AssemblySolver.KindName(m.Kind).ToLowerInvariant()}) no pasa a la física todavía: la resuelve el contacto.");

        static bool Parallel(Point3d u, Point3d v) => Math.Abs(Vec.Dot(Vec.Normalize(u), Vec.Normalize(v))) > 0.999;
        var limits = mates.Where(m => m.IsLimit).ToList();
        if (axes.Count > 0)
        {
            var (o, d) = axes[0];
            bool slideOnly = false, locked = false;
            foreach (var (o2, d2) in axes.Skip(1))
            {
                if (!Parallel(d, d2)) locked = true;
                else if (Vec.Length(Vec.Cross(Vec.Sub(o2, o), d)) > 1e-6) slideOnly = true;
            }
            bool turnLocked = slideOnly || orient.Any(n => !Parallel(n, d)) || planes.Any(n => !Parallel(n, d));
            bool slideLocked = planes.Any(n => Parallel(n, d)) || points.Count > 0;
            var normal = AssemblySolver.Perpendicular(d);
            if (locked || (turnLocked && slideLocked)) Add(SceneJointKind.Fixed, _world.Fixed(a, b));
            else if (slideLocked)
            {
                var (lo, hi) = HingeLimits(limits, start, o, d);
                Add(SceneJointKind.Hinge, _world.Hinge(a, b, Meters(o), Dir(d), Dir(normal), lo, hi));
            }
            else if (turnLocked)
            {
                var (lo, hi) = SlideLimits(limits, start, d);
                Add(SceneJointKind.Slider, _world.Slider(a, b, Meters(o), Dir(d), Dir(normal), lo, hi));
            }
            else
            {
                double inf = double.PositiveInfinity;
                Add(SceneJointKind.Cylindrical, _world.SixDof(a, b, Meters(o), Dir(d), Dir(normal), [-inf, 1, 1, -inf, 1, 1], [inf, 0, 0, inf, 0, 0]));
            }
            return;
        }
        if (planes.Count > 0)
        {
            var n0 = planes[0];
            var other2 = planes.FirstOrDefault(n => !Parallel(n, n0));
            if (other2 == default)
            {
                double inf = double.PositiveInfinity;
                bool turn = !orient.Any(n => !Parallel(n, n0));
                var mid = Midpoint(a, b);
                Add(SceneJointKind.Planar, _world.SixDof(a, b, mid, Dir(n0), Dir(AssemblySolver.Perpendicular(n0)),
                    [1, -inf, -inf, turn ? -inf : 1, 1, 1], [0, inf, inf, turn ? inf : 0, 0, 0]));
                return;
            }
            var along = Vec.Cross(n0, other2);
            if (planes.Any(n => Math.Abs(Vec.Dot(Vec.Normalize(n), Vec.Normalize(along))) > 1e-3))
            {
                Add(SceneJointKind.Fixed, _world.Fixed(a, b));
                return;
            }
            var (lo, hi) = SlideLimits(limits, start, along);
            Add(SceneJointKind.Slider, _world.Slider(a, b, Midpoint(a, b), Dir(along), Dir(n0), lo, hi));
            return;
        }
        if (points.Count > 0)
        {
            double inf = double.PositiveInfinity;
            var p0 = points[0];
            var line = points.Select(p => Vec.Sub(p, p0)).FirstOrDefault(v => Vec.Length(v) > 1e-6);
            if (line == default)
                Add(SceneJointKind.Ball, _world.SixDof(a, b, Meters(p0), Vec3.UnitX, Vec3.UnitY, [1, 1, 1, -inf, -inf, -inf], [0, 0, 0, inf, inf, inf]));
            else if (points.Any(p => Vec.Length(Vec.Cross(Vec.Sub(p, p0), line)) > 1e-6))
                Add(SceneJointKind.Fixed, _world.Fixed(a, b));
            else
                Add(SceneJointKind.Hinge, _world.Hinge(a, b, Meters(p0), Dir(line), Dir(AssemblySolver.Perpendicular(line))));
            return;
        }
        if (orient.Count > 0)
            Note("FISICA_RELACION", $"{names}: solo fijan la orientación y no pasan a la física todavía.");
    }

    private Vec3 Midpoint(int a, int b) => (_world.Pose(a).Position + _world.Pose(b).Position) / 2;

    /// <summary>
    /// Los topes de una bisagra (rad, ángulo de Jolt: 0 en la partida) de un límite de ángulo: el ángulo medido entre las caras al
    /// girar B un poco alrededor del eje da el sentido. (0, 0) si no hay límite.
    /// </summary>
    private (double Min, double Max) HingeLimits(List<Mate> limits, Dictionary<string, Rigid> start, Point3d o, Point3d axis)
    {
        var m = limits.FirstOrDefault(l => l.Kind == MateKind.AngleLimit);
        if (m is null) return (0, 0);
        var eq = AssemblySolver.Eqs.Create(m, _model, _model.Parts.First(p => p.Id == m.A.PartId));
        var da = At(m.A, start).Direction;
        var db = At(m.B!, start).Direction;
        double Angle(Point3d v) => Math.Atan2(Vec.Length(Vec.Cross(da, v)), Vec.Dot(da, v));
        const double eps = 1e-4;
        double now = Angle(db), slope = (Angle(Vec.Rotate(db, Vec.Normalize(axis), eps)) - now) / eps;
        return Bounds(eq.Min, eq.Max, now, slope, AssemblySolver.Label(m));
    }

    /// <summary>Los topes (m) de una deslizadera de un límite de distancia, con el sentido medido moviendo B un poco a lo largo del eje.</summary>
    private (double Min, double Max) SlideLimits(List<Mate> limits, Dictionary<string, Rigid> start, Point3d axis)
    {
        var m = limits.FirstOrDefault(l => l.Kind == MateKind.DistanceLimit);
        if (m is null) return (0, 0);
        var eq = AssemblySolver.Eqs.Create(m, _model, _model.Parts.First(p => p.Id == m.A.PartId));
        var (oa, da) = At(m.A, start);
        var ob = At(m.B!, start).Origin;
        double Measure(Point3d p) => m.A.Kind == MateGeometry.Plane ? Vec.Dot(Vec.Sub(p, oa), da) : Vec.Distance(p, oa);
        const double eps = 1e-3;
        double now = Measure(ob), slope = (Measure(Vec.Add(ob, Vec.Scale(Vec.Normalize(axis), eps))) - now) / eps;
        var (lo, hi) = Bounds(eq.Min, eq.Max, now, slope, AssemblySolver.Label(m));
        return (lo * 1e-3, hi * 1e-3);
    }

    private (double, double) Bounds(double min, double max, double now, double slope, string label)
    {
        if (Math.Abs(slope) < 0.1)
        {
            Note("FISICA_LIMITE", $"{label}: no se puede medir a lo largo de la unión; no pasa a la física.");
            return (0, 0);
        }
        double lo = double.IsFinite(min) ? (min - now) / slope : double.NegativeInfinity;
        double hi = double.IsFinite(max) ? (max - now) / slope : double.PositiveInfinity;
        if (lo > hi) (lo, hi) = (hi, lo);
        if (double.IsNegativeInfinity(lo) && double.IsPositiveInfinity(hi)) return (0, 0);
        // Un lado abierto: muy lejos (la API limita solo si min < max).
        return (double.IsFinite(lo) ? lo : -1e6, double.IsFinite(hi) ? hi : 1e6);
    }

    /// <summary>Engranaje y piñón-cremallera, sobre las bisagras y deslizaderas ya puestas de cada cuerpo.</summary>
    private void Mechanism(Mate m, Dictionary<string, Rigid> start, Func<string, string> body)
    {
        string ka = body(m.A.PartId), kb = body(m.B!.PartId);
        if (!_bodyIndex.TryGetValue(ka, out int a) || !_bodyIndex.TryGetValue(kb, out int b) || a == b) return;
        int JointOf(string key, SceneJointKind kind) => _joints.Find(j => j.Kind == kind && (j.BodyA == key || j.BodyB == key))?.Index ?? -1;
        double sign = m.Flip ? -1 : 1;
        double value = ValueOf(m);
        var axisA = Dir(At(m.A, start).Direction);
        var axisB = Dir(At(m.B, start).Direction);
        switch (m.Kind)
        {
            case MateKind.Gear:
                // C4: θB = −sign·(z₁/z₂)·θA. Jolt: giro₁ = −ratio·giro₂ con el cuerpo 1 = B.
                _joints.Add(new SceneJoint(SceneJointKind.Gear, kb, ka, _world.Gear(b, a, axisB, axisA, sign * value, JointOf(kb, SceneJointKind.Hinge), JointOf(ka, SceneJointKind.Hinge)), [m.Id]));
                break;
            case MateKind.RackPinion:
                // C4: avance de B = sign·r·θA (r en mm). Jolt: θ piñón = ratio·avance (rad/m).
                _joints.Add(new SceneJoint(SceneJointKind.RackPinion, ka, kb,
                    _world.RackPinion(a, b, axisA, axisB, 1000 / (sign * value), JointOf(ka, SceneJointKind.Hinge), JointOf(kb, SceneJointKind.Slider)), [m.Id]));
                break;
            default:
                Note("FISICA_RELACION", $"{AssemblySolver.Label(m)} ({AssemblySolver.KindName(m.Kind).ToLowerInvariant()}) no tiene unión en Jolt: no pasa a la física.");
                break;
        }
    }

    public override string ToString() => string.Create(Es, $"{_bodies.Count} cuerpos, {_joints.Count} uniones, {_notices.Count} avisos");
}
