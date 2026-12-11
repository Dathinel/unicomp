// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Services.Animation;

internal sealed partial class AnimationRenderScene
{
    private readonly Dictionary<string, GpuMesh> _details = new(StringComparer.Ordinal);

    private GpuMesh Detail(string key, Func<TriangleMesh> build)
    {
        if (!_details.TryGetValue(key, out var mesh)) _details[key] = mesh = _upload(build());
        return mesh;
    }

    private void DrawStaticComponent(SceneInstance instance, Asset asset, Vector4 tint)
    {
        var glb = asset.Glb;
        int bandCount = glb.Nodes.Any(n => ResistorBands.IsBandNode(n.Name, 4)) ? 5 : 4;
        var bands = _session.OwnBands(instance.Reference, bandCount == 5);
        if (!Enumerable.Range(0, bandCount).All(i => glb.Nodes.Any(n => ResistorBands.IsBandNode(n.Name, i)))) bands = null;
        var bent = _session.BentLegs().Where(l => l.Reference == instance.Reference).Select(l => l.Pin).ToArray();
        if (bands is null && bent.Length == 0) { _renderer.Draw(asset.Full, instance.World, tint); return; }
        string key = instance.DefinitionId + ":" + string.Join(',', bent) + (bands is null ? "" : ":bandas");
        var body = Detail(key, () => TriangleMesh.FromGlb(glb, n => !(bands is not null && ResistorBands.IsBandNode(n)) && !bent.Any(p => LegMesh.IsLegNode(n, p))));
        _renderer.Draw(body, instance.World, tint);
        if (bands is not null)
            for (int i = 0; i < bands.Count; i++)
            {
                var band = Detail(instance.DefinitionId + ":banda:" + i, () =>
                {
                    var mesh = TriangleMesh.FromGlb(glb, n => ResistorBands.IsBandNode(n, i));
                    return new TriangleMesh(mesh.Positions, mesh.Normals, Enumerable.Repeat(Vector4.One, mesh.Positions.Count).ToList(), mesh.Indices);
                });
                _renderer.Draw(band, instance.World, tint * BandTint(bands[i]));
            }
        foreach (string pin in bent)
        {
            var definition = _session.Views.Catalog.Get(instance.DefinitionId);
            var leg = TriangleMesh.FromGlb(glb, n => LegMesh.IsLegNode(n, pin));
            var at = definition.Pin(pin).Position;
            var box = leg.Positions.Count > 0 ? new Aabb(Core.Geometry.Vector3.From(leg.Min), Core.Geometry.Vector3.From(leg.Max))
                : new Aabb(new(at.X - LegMesh.Radius, at.Y, at.Z - LegMesh.Radius), new(at.X + LegMesh.Radius, definition.SeatY, at.Z + LegMesh.Radius));
            var route = _session.LegRoute(instance.Reference, pin, box);
            using var mesh = _upload(TubeMesh.Build(route, LegMesh.Radius, leg.Colors is [var legColor, ..] ? legColor : Vector4.One));
            var placement = _session.Views.Layout.PlacementOf(instance.Reference)!;
            Matrix4x4.Invert(SceneInstance.WorldOf(placement.Position.ToNumerics(), placement.RotationDegrees, null), out var inverse);
            _renderer.Draw(mesh, inverse * instance.World, tint);
        }
    }

    private void DrawBoardLed(SceneInstance instance, Asset asset, Vector4 tint)
    {
        if (_session.Live.Snapshot?.BoardLeds.Contains(instance.Reference) != true || DeviceScene.BoardLedNode(asset.Glb) is not { } node) return;
        var mesh = TriangleMesh.FromGlb(asset.Glb, n => n == node);
        if (mesh.Positions.Count == 0) return;
        var led = Detail(instance.DefinitionId + ":led", () => mesh);
        _renderer.Draw(led, Matrix4x4.CreateScale(1.25f, (mesh.Min + mesh.Max) / 2) * instance.World, tint + new Vector4(1.6f, 1.6f, 1.6f, 0));
    }

    private void DrawFlow()
    {
        var flows = _session.Flows().ToList();
        float vmax = MathF.Max(1, flows.Count == 0 ? 0 : flows.Max(f => MathF.Abs(f.Volts)));
        float seconds = (float)(_session.Animation.EvaluatedTicks / (double)Rodaje.Core.Timing.Time.TicksPerSecond);
        foreach (var flow in flows)
        {
            if (flow.Amps == 0) continue;
            var color = Vector4.Lerp(new(0.2f, 0.4f, 1, 1), new(1, 0.251f, 0.149f, 1), Math.Clamp(MathF.Abs(flow.Volts) / vmax, 0, 1));
            float offset = MathF.Sign(flow.Amps) * seconds * Math.Clamp(MathF.Abs(flow.Amps) / 0.01f, 0.1f, 3) * 0.25f;
            int count = Math.Max(2, (int)MathF.Round(flow.Route.Length / 0.005f));
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count + offset; t -= MathF.Floor(t);
                var point = flow.Route.At(t);
                using var dot = _upload(TubeMesh.Build(new WireRoute(WireShape.Straight, [point, new(point.X, point.Y + 0.0012f, point.Z)]), 0.0006f, color));
                _renderer.Draw(dot, Matrix4x4.Identity, Vector4.One);
            }
        }
    }

    private void DrawLabels(IReadOnlyList<SceneInstance> instances)
    {
        var visible = instances.ToDictionary(i => i.Reference, StringComparer.Ordinal);
        Vec3 Position(string reference, Vec3 original)
        {
            var placement = _session.Views.Layout.PlacementOf(reference)!;
            Matrix4x4.Invert(SceneInstance.WorldOf(placement.Position.ToNumerics(), placement.RotationDegrees, null), out var inverse);
            return Vec3.Transform(original, inverse * visible[reference].World);
        }
        var values = _session.ValueLabels().ToDictionary(v => v.Reference, v => v.Text, StringComparer.Ordinal);
        var labels = _session.ReferenceLabels().Where(l => visible.ContainsKey(l.Reference)).Select(l => new OverlayLabel(values.TryGetValue(l.Reference, out var value) ? $"{l.Reference} · {value}" : l.Reference,
            Position(l.Reference, l.Position), 0.014f, LabelPriority.Reference, Vec3.UnitY, Reference: true)).ToList();
        var warnings = _warningIcons.Concat(_session.WarningIcons(_session.Live.Replay?.Warnings ?? [])).DistinctBy(w => w.Reference);
        labels.AddRange(warnings.Where(w => visible.ContainsKey(w.Reference)).Select(w => new OverlayLabel("!", Position(w.Reference, w.Position), 0.012f, LabelPriority.Status, Vec3.UnitY)));
        _renderer.DrawOverlays(labels);
    }

    private static Vector4 BandTint(BandColor band)
    {
        uint rgb = band switch
        {
            BandColor.Black => 0x1A1A1A, BandColor.Brown => 0x7B4B1F, BandColor.Red => 0xD12F2F, BandColor.Orange => 0xF07E1A,
            BandColor.Yellow => 0xF2D21B, BandColor.Green => 0x2F9E44, BandColor.Blue => 0x2F6FD6, BandColor.Violet => 0x8A3FC2,
            BandColor.Gray => 0x8C8C8C, BandColor.White => 0xF2F2F2, BandColor.Gold => 0xC9A227, _ => 0xBFC4C9,
        };
        return new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
    }
}
