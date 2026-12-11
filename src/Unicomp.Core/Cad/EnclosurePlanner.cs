// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;

namespace Unicomp.Core.Cad;

/// <summary>Interior en el marco del montaje (metros, Y vertical); derivadas en CAD (mm, Z vertical).</summary>
public sealed record EnclosureSpec(Aabb Interior, IReadOnlyList<string> Components)
{
    private readonly IReadOnlyList<string> _components = Components ?? [];
    public IReadOnlyList<string> Components { get => _components; init => _components = value ?? []; }
    public double Wall { get; init; } = 2;
    public double Clearance { get; init; } = .3;
    public bool Metal { get; init; }
    public bool Ip { get; init; }
}

public sealed record EnclosureOperation(string Origin, string Kind, Point3d Position, Point3d Direction,
    double Width, double Height, double Diameter, string? Error = null, bool Inferred = false);

public sealed record EnclosurePlan(string Fingerprint, IReadOnlyList<EnclosureOperation> Operations, IReadOnlyList<string> Warnings)
{
    public bool Blocks => Operations.Any(o => o.Error is not null);
}

/// <summary>Lectura pura de la electrónica, sin escribir en Circuit ni Layout3D (D-001).</summary>
public static class EnclosurePlanner
{
    public static EnclosurePlan Plan(EnclosureSpec spec, Circuit.Circuit circuit, Layout3D.Layout3D layout,
        ComponentCatalog catalog, EnclosurePlan? previous = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        Validate(spec);
        var operations = new List<EnclosureOperation>();
        var warnings = new List<string>();
        var keepouts = new List<(string Origin, Aabb Box)>();
        var seed = new StringBuilder();
        seed.Append(CultureInfo.InvariantCulture, $"{spec.Interior.Min}|{spec.Interior.Max}|{spec.Wall:R}|{spec.Clearance:R}|{spec.Metal}|{spec.Ip}");
        foreach (var component in circuit.Components.OrderBy(c => c.Reference, StringComparer.Ordinal))
        {
            seed.Append(CultureInfo.InvariantCulture, $"|{component.Reference}|{component.Uid}|{component.DefinitionId}|{component.Value:R}|{component.Closed}");
            if (!spec.Components.Contains(component.Reference, StringComparer.Ordinal)) continue;
            var placement = layout.PlacementOf(component.Reference);
            var definition = catalog.Find(component.DefinitionId);
            if (placement is null || definition is null)
            {
                operations.Add(new(component.Reference + "/pieza", "missing", default, default, 0, 0, 0, "Falta la definición o la posición de la pieza."));
                continue;
            }
            seed.Append(CultureInfo.InvariantCulture, $"|{placement.Position}|{placement.RotationDegrees:R}");
            Vector3 At(Vector3 local) => local.RotateY(placement.RotationDegrees) + placement.Position;
            Vector3 Dir(Vector3 local) => local.RotateY(placement.RotationDegrees);
            foreach (var port in Ports(definition))
            {
                var position = At(port.Position);
                var direction = Dir(port.Direction);
                var hit = Wall(spec, position, direction);
                double width = Math.Max(port.W, port.PlugClearance is { Count: 2 } p ? p[0] : 0) + 2 * spec.Clearance;
                double height = Math.Max(port.H, port.PlugClearance is { Count: 2 } q ? q[1] : 0) + 2 * spec.Clearance;
                operations.Add(new(component.Reference + "/" + port.Name, port.Kind == "air" ? "vent" : "port",
                    Cad(hit?.Position ?? position), CadDirection(direction), width, height,
                    port.Shape == "circle" ? Math.Max(width, height) : 0,
                    hit is null ? $"El puerto {component.Reference}/{port.Name} ya no da a ninguna pared a menos de 15 mm y 45°." : null, port.Inferred));
                if (port.Inferred) warnings.Add($"Medidas de {component.Reference}/{port.Name} inferidas: compruébelas antes de fabricar.");
                seed.Append(CultureInfo.InvariantCulture, $"|{port}");
            }
            foreach (var hole in definition.MountingHoles ?? [])
            {
                var at = At(hole.Position);
                operations.Add(new(component.Reference + "/" + hole.Name, "mount", Cad(at), CadDirection(Dir(hole.Direction)),
                    2.2 * hole.D, (at.Y - spec.Interior.Min.Y) * 1000, hole.D, null, hole.Inferred));
            }
            foreach (var zone in definition.Keepouts ?? [])
            {
                var box = zone.Box.Placed(placement.Position.ToNumerics(), placement.RotationDegrees);
                if (spec.Metal && zone.Kind == "rf") warnings.Add($"La caja de metal bloquea la radio de {component.Reference}: {zone.Note}");
                keepouts.Add((component.Reference + "/" + zone.Name, box));
                seed.Append(CultureInfo.InvariantCulture, $"|{zone.Name}|{zone.Kind}|{box.Min}|{box.Max}");
            }
        }
        for (int i = 0; i < operations.Count; i++)
        {
            var mount = operations[i];
            if (mount.Kind != "mount") continue;
            foreach (var zone in keepouts)
                if (Inside(zone.Box, World(mount.Position)))
                    operations[i] = mount with { Error = $"La fijación invade la zona reservada {zone.Origin}." };
        }
        foreach (var wire in layout.Wires.OrderBy(w => w.Id, StringComparer.Ordinal))
        {
            var route = AutoPlace3D.Route(wire, circuit, layout, catalog);
            if (route is null || route.Points.Count < 2) continue;
            seed.Append(wire.Id);
            foreach (var point in route.Points) seed.Append(CultureInfo.InvariantCulture, $"|{point}");
            bool a = Inside(spec.Interior, route.Points[0]), b = Inside(spec.Interior, route.Points[^1]);
            if (a == b) continue;
            var points = a ? route.Points.ToArray() : route.Points.Reverse().ToArray();
            for (int i = 1; i < points.Length; i++)
            {
                if (Inside(spec.Interior, points[i])) continue;
                var delta = points[i] - points[i - 1];
                var hit = SegmentExit(spec.Interior, points[i - 1], delta);
                if (hit is { } exit)
                    operations.Add(new(wire.Id + "/salida", spec.Ip ? "PG7" : "cable", Cad(exit), CadDirection(delta), 0, 0,
                        spec.Ip ? 12.5 : EnclosurePhysics.CableDiameter([1.5])));
                break;
            }
        }
        foreach (var old in previous?.Operations ?? [])
            if (!operations.Any(o => o.Origin == old.Origin))
                operations.Add(old with { Error = $"El origen {old.Origin} desapareció: repare o quite su operación antes de fabricar." });
        foreach (var op in operations) seed.Append(CultureInfo.InvariantCulture, $"|{op}");
        return new(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToString()))), operations, warnings);
    }

    public static IReadOnlyList<ComponentPort> Ports(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Ports is { Count: > 0 } ports) return ports;
        var inferred = definition.Pins.Where(p => p.Kind is PinKind.Usb or PinKind.Jack).Select(p =>
            new ComponentPort(p.Name, p.Kind == PinKind.Usb ? "usb-micro" : "dc-jack", "rect", 8, 4, 0, p.Position, p.Direction, [12, 7], true)).ToList();
        if (inferred.Count == 0 && definition.Electrical.Model is ElectricalModel.Led or ElectricalModel.Switch)
            inferred.Add(new("frente", definition.Electrical.Model == ElectricalModel.Led ? "led" : "button", "circle", 5, 5, 0,
                definition.Bounds is { } b ? (b.Min + b.Max) * .5f : Vector3.Zero, Vector3.Up, Inferred: true));
        return inferred;
    }

    private static (Vector3 Position, double Distance)? Wall(EnclosureSpec spec, Vector3 position, Vector3 direction)
    {
        var box = spec.Interior;
        float[] p = [position.X, position.Y, position.Z], d = [direction.X, direction.Y, direction.Z];
        float[] lo = [box.Min.X, box.Min.Y, box.Min.Z], hi = [box.Max.X, box.Max.Y, box.Max.Z];
        double length = direction.Length;
        if (!double.IsFinite(length) || length < 1e-9) return null;
        int axis = Array.IndexOf(d, d.MaxBy(Math.Abs));
        if (Math.Abs(d[axis]) / length < Math.Sqrt(.5)) return null;
        double t = ((d[axis] > 0 ? hi[axis] : lo[axis]) - p[axis]) / d[axis];
        if (t * Math.Abs(d[axis]) < -spec.Wall / 1000 || t * length >= .015) return null;
        var at = position + direction * (float)t;
        return Inside(box, at, 1e-6f) ? (at, t * length) : null;
    }

    private static Vector3? SegmentExit(Aabb box, Vector3 start, Vector3 delta)
    {
        float[] p = [start.X, start.Y, start.Z], d = [delta.X, delta.Y, delta.Z];
        float[] lo = [box.Min.X, box.Min.Y, box.Min.Z], hi = [box.Max.X, box.Max.Y, box.Max.Z];
        double t = 1;
        for (int axis = 0; axis < 3; axis++)
            if (Math.Abs(d[axis]) > 1e-9) t = Math.Min(t, ((d[axis] > 0 ? hi[axis] : lo[axis]) - p[axis]) / d[axis]);
        return t is >= 0 and <= 1 ? start + delta * (float)t : null;
    }

    private static bool Inside(Aabb b, Vector3 p, float tolerance = 0) => p.X >= b.Min.X - tolerance && p.X <= b.Max.X + tolerance
        && p.Y >= b.Min.Y - tolerance && p.Y <= b.Max.Y + tolerance && p.Z >= b.Min.Z - tolerance && p.Z <= b.Max.Z + tolerance;

    private static Point3d Cad(Vector3 p) => new(p.X * 1000.0, -p.Z * 1000.0, p.Y * 1000.0);
    private static Point3d CadDirection(Vector3 p) => new(p.X, -p.Z, p.Y);
    private static Vector3 World(Point3d p) => new((float)(p.X / 1000), (float)(p.Z / 1000), (float)(-p.Y / 1000));

    private static void Validate(EnclosureSpec spec)
    {
        if (spec.Components.Any(c => c is null))
            throw new ArgumentException("La lista de componentes de la caja contiene una referencia nula.", nameof(spec));
        var b = spec.Interior;
        foreach (float v in new[] { b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z })
            if (!float.IsFinite(v)) throw new ArgumentException("La caja necesita coordenadas finitas.", nameof(spec));
        if (b.Max.X <= b.Min.X || b.Max.Y <= b.Min.Y || b.Max.Z <= b.Min.Z || !double.IsFinite(spec.Wall) || spec.Wall <= 0
            || !double.IsFinite(spec.Clearance) || spec.Clearance < 0)
            throw new ArgumentException("La caja necesita volumen y pared positivos y holgura no negativa.", nameof(spec));
    }
}
