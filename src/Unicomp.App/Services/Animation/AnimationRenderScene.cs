// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Services.Animation;

/// <summary>Escena de la instantánea de un trabajo: sin selección, rejilla, gizmos ni simulación en marcha.</summary>
internal sealed partial class AnimationRenderScene : IDisposable
{
    private readonly EditorSession _session;
    private readonly SceneRenderer _renderer;
    private readonly string _library;
    private readonly bool _mechanics;
    private readonly bool _trails;
    private readonly Dictionary<string, Asset> _assets = new(StringComparer.Ordinal);
    private readonly Dictionary<TriangleMesh, GpuMesh> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, SimulationTake?> _takes = new(StringComparer.Ordinal);
    private readonly List<MechanicsSceneItem> _parts = [];
    private readonly List<GpuMesh> _paths = [];
    private IReadOnlyDictionary<string, Rigid>? _frames;
    private readonly OrbitCamera _camera;
    private readonly Func<TriangleMesh, GpuMesh> _upload;
    private readonly WarningIcon[] _warningIcons;

    internal sealed record Asset(GlbModel Glb, GpuMesh Full, GpuMesh? Body, GpuMesh? Moving, Vec3 Pivot);

    public AnimationRenderScene(EditorSession session, SceneRenderer renderer, AnimationExportRequest request,
        Func<TriangleMesh, GpuMesh>? upload = null, CancellationToken cancellationToken = default)
    {
        _session = session;
        _renderer = renderer;
        _library = request.Library;
        _mechanics = request.Mechanics;
        _trails = request.Trails;
        _camera = new OrbitCamera();
        _upload = upload ?? renderer.Upload;
        session.Analysis.WaitAsync(cancellationToken).GetAwaiter().GetResult();
        _warningIcons = session.WarningIcons().ToArray();
        try
        {
            session.Animation.Open = true;
            if (_mechanics)
            {
                var model = session.Views.Assembly.Mechanics;
                foreach (var definition in model.PartDefinitions)
                    foreach (var part in session.Part.Instances(definition, model))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var shown = session.Part.Shown(definition, part);
                        if (shown.Mesh is null || !shown.Fresh)
                        {
                            session.Part.Regenerate(definition, part, cancellationToken);
                            shown = session.Part.Shown(definition, part);
                        }
                        if (shown.Mesh is null) throw new InvalidDataException($"No se pudo preparar la pieza {part.Name} para renderizar.");
                        model.ModeledMeshes[part.Id] = PartMesh.FromSolidMesh(shown.Mesh);
                    }
                var (materials, commercials, error) = MechanicsPanel.Load(_library, AppDataPaths.LibraryLocations(_library));
                if (error is not null) throw new InvalidDataException(error);
                _parts = new MechanicsPanel(model, materials!, commercials!).Scene();
                foreach (var item in _parts)
                    if (model.Parts.Find(p => p.Id == item.PartId) is { } part && model.FindDefinition(part.DefinitionId) is { } definition)
                        item.Mesh.Surface = definition.Surface?.Resolve(model.Files);
                if (_parts.Count > 0) _camera.Frame(MechanicsPanel.Bounds(_parts));
            }
            else _camera.Frame(session.SceneBounds());
            if (request.Camera is { Length: 7 } c)
                new ViewPoint(new Vec3(c[0], c[1], c[2]), new Vec3(c[3], c[4], c[5]), c[6]).ApplyTo(_camera);
            if (_trails && session.Views.Assembly.Animation is { } animation)
                foreach (var trail in AnimationTrails.Build(animation, id =>
                    session.Views.Assembly.Mechanics.Parts.Find(p => p.Id == id)?.Pose.Position.ToNumerics() / 1000 ?? Vec3.Zero))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var points = trail.Points.Select(p => new Core.Geometry.Vector3(p.X, p.Y, p.Z)).ToArray();
                    _paths.Add(_upload(TubeMesh.Build(new WireRoute(WireShape.Straight, points), 0.0002f, new Vector4(0.65f, 0.65f, 0.65f, 1))));
                }
        }
        catch { Dispose(); throw; }
    }

    public OrbitCamera Prepare(long ticks)
    {
        _session.Animation.OfflineTicks = ticks;
        SimulationTake? Load(string file)
        {
            if (!_takes.TryGetValue(file, out var take)) _takes[file] = take = AnimationGenerator.LoadTake(_session, file);
            return take;
        }
        if (AnimationGenerator.TakeProblemAt(_session, ticks, Load) is { } problem) throw new InvalidDataException(problem);
        var take = AnimationGenerator.TakeAt(_session, ticks, Load);
        _session.Live.Replay = take is { } sample ? sample.Take.SnapshotAt(sample.Seconds, _session.Views.Circuit, _session.Views.Catalog) : null;
        _session.Live.ReplayVisuals = take is { } visual ? visual.Take.VisualsAt(visual.Seconds) : null;
        _frames = take is { } physics ? physics.Take.FramesAt(physics.Seconds) : null;
        if (_session.Animation.CameraView(_camera.Target) is { } view)
        {
            var forward = view.Target - view.Eye;
            Vec3 up = Math.Abs(Vec3.Normalize(forward).Y) > 0.999f ? Vec3.UnitZ : Vec3.UnitY;
            _camera.Through = (Matrix4x4.CreateLookAt(view.Eye, view.Target, up), view.Fov, 0);
        }
        else _camera.Through = null;
        _renderer.Lighting = _session.Views.Assembly.Lighting?.Resolve(_session.Views.Assembly.Mechanics.Files) ?? Unicomp.Core.Meshes.SceneLighting.Studio;
        _renderer.PrepareShadows(_camera, Draw);
        return _camera;
    }

    public void Draw()
    {
        if (_mechanics)
        {
            foreach (var item in _parts)
            {
                if (_session.Animation.PoseOf(item.PartId)?.Visible == false) continue;
                if (!_meshes.TryGetValue(item.Mesh, out var mesh)) _meshes[item.Mesh] = mesh = _upload(item.Mesh);
                var part = _session.Views.Assembly.Mechanics.Parts.Find(p => p.Id == item.PartId)!;
                var baseline = _frames is not null && _frames.TryGetValue(item.PartId, out var frame) ? frame.ToPose() : part.Pose;
                var pose = _session.Animation.PoseOf(item.PartId);
                var rotation = pose?.HasRotation == true ? pose.Rotation : new Quaternion(baseline.Qx, baseline.Qy, baseline.Qz, baseline.Qw);
                var position = pose?.LocationOver(baseline.Position.ToNumerics()) ?? baseline.Position.ToNumerics();
                Matrix4x4.Invert(MechanicsMesh.World(part.Pose), out var inverse);
                var world = item.World * inverse * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position / 1000);
                _renderer.Draw(mesh, world, Vector4.One);
            }
        }
        foreach (var path in _paths) _renderer.Draw(path, Matrix4x4.Identity, Vector4.One);
        if (!_mechanics) DrawMontage();
    }

    private void DrawMontage()
    {
        foreach (var board in _session.Board.Boards)
        {
            string id = board.Kind == BreadboardKind.Points400 && _session.Views.Catalog.Find("Protoboard_400") is not null ? "Protoboard_400" : "Protoboard_830";
            var world = Matrix4x4.CreateRotationY(board.RotationDegrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(board.Origin.X, -Breadboard.SurfaceHeight, board.Origin.Z);
            _renderer.Draw(Get(id).Full, world, Vector4.One);
        }
        var snapshot = _session.Live.Snapshot;
        _renderer.Draw(Detail("rieles", () => BoardScene.Rails(_session.Board, WireColor("rojo"), WireColor("azul"))), Matrix4x4.Identity, Vector4.One);
        var visuals = _session.Live.DeviceVisuals();
        var angles = DeviceScene.Angles(visuals, snapshot?.Nodes, _session.Views.Circuit,
            id => Get(id).Moving is null ? null : _session.Views.Catalog.Get(id).Pins.Select(p => p.Name).ToArray());
        var instances = _session.Instances().Where(i => !i.Ghost).ToArray();
        foreach (var instance in instances)
        {
            var asset = Get(instance.DefinitionId);
            var tint = Vector4.One;
            if (snapshot?.Leds.TryGetValue(instance.Reference, out var led) == true)
            {
                if (led.State == LedState.Burnt) tint *= new Vector4(0.3f, 0.3f, 0.3f, 1);
                else if (led.State != LedState.Off)
                {
                    float glow = led.State == LedState.Overload ? 2.5f : 0.3f + 1.4f * led.Brightness;
                    tint += new Vector4(glow, glow, glow, 0);
                }
            }
            if (snapshot?.Overheated.Contains(instance.Reference) == true) tint += new Vector4(0.9f, 0.05f, 0.02f, 0);
            if (asset.Moving is { } moving && angles.TryGetValue(instance.Reference, out double angle))
            {
                _renderer.Draw(asset.Body!, instance.World, tint);
                var spin = Matrix4x4.CreateTranslation(-asset.Pivot) * Matrix4x4.CreateRotationY((float)(-angle * Math.PI / 180)) * Matrix4x4.CreateTranslation(asset.Pivot);
                _renderer.Draw(moving, spin * instance.World, tint);
            }
            else DrawStaticComponent(instance, asset, tint);
            DrawBoardLed(instance, asset, tint);
        }
        foreach (var wire in _session.Wires())
        {
            using var mesh = _upload(TubeMesh.Build(wire.Route, 0.0006f, WireColor(wire.Color)));
            _renderer.Draw(mesh, Matrix4x4.Identity, Vector4.One);
        }
        DrawFlow();
        foreach (var (component, _, visual) in visuals)
        {
            if (visual.Framebuffer is not { } fb || instances.FirstOrDefault(i => i.Reference == component) is not { } instance) continue;
            var asset = Get(instance.DefinitionId);
            if (DeviceScene.ScreenNode(asset.Glb) is not { } node || DeviceScene.Corners(TriangleMesh.FromGlb(asset.Glb, n => n == node)) is not { } q) continue;
            _renderer.DrawImage(component, fb.Width, fb.Height, fb.Rgba, Vec3.Transform(q.TopLeft, instance.World), Vec3.Transform(q.TopRight, instance.World),
                Vec3.Transform(q.BottomRight, instance.World), Vec3.Transform(q.BottomLeft, instance.World));
        }
        var boardLabels = BoardScene.Labels(_session.Board);
        _renderer.DrawBoardLabels(boardLabels.Text, 4 * Breadboard.Pitch, new Vector4(0.227f, 0.227f, 0.227f, 1));
        _renderer.DrawBoardLabels(boardLabels.Plus, 4 * Breadboard.Pitch, WireColor("rojo"));
        _renderer.DrawBoardLabels(boardLabels.Minus, 4 * Breadboard.Pitch, WireColor("azul"));
        DrawLabels(instances);
    }

    internal Asset Get(string id)
    {
        if (_assets.TryGetValue(id, out var cached)) return cached;
        var definition = _session.Views.Catalog.Get(id);
        var glb = GlbReader.Read(Path.Combine(_library, definition.File ?? throw new InvalidDataException($"{id} no tiene modelo 3D.")));
        GpuMesh? full = null, body = null, rotor = null;
        try
        {
            full = _upload(TriangleMesh.FromGlb(glb));
            var names = DeviceScene.MovingNodes(glb);
            var moving = names.Count > 0 ? TriangleMesh.FromGlb(glb, names.Contains) : null;
            Vec3 pivot = Vec3.Zero;
            if (moving is { Positions.Count: > 0 })
            {
                body = _upload(TriangleMesh.FromGlb(glb, n => !names.Contains(n)));
                rotor = _upload(moving);
                pivot = definition.Anchors?.FirstOrDefault(a => a.Name == "eje") is { } axis ? axis.Position.ToNumerics() : (moving.Min + moving.Max) / 2;
            }
            return _assets[id] = new Asset(glb, full, body, rotor, pivot);
        }
        catch { full?.Dispose(); body?.Dispose(); rotor?.Dispose(); throw; }
    }

    private static Vector4 WireColor(string name)
    {
        uint rgb = name switch
        {
            "negro" => 0x1f1f1f, "amarillo" => 0xf2c733, "verde" => 0x2e9e4d, "azul" => 0x3373e6,
            "blanco" => 0xebebeb, "naranja" => 0xf07a1a, "morado" => 0x8a4fd6, "gris" => 0x8c8c8c,
            "marrón" => 0x8b5a2b, "rosa" => 0xf26fb5, "cian" => 0x2bc4d9, _ => 0xd92626,
        };
        return new Vector4(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
    }

    public void Dispose()
    {
        foreach (var asset in _assets.Values) { asset.Full.Dispose(); asset.Body?.Dispose(); asset.Moving?.Dispose(); }
        foreach (var mesh in _meshes.Values) mesh.Dispose();
        foreach (var path in _paths) path.Dispose();
        foreach (var mesh in _details.Values) mesh.Dispose();
    }
}
