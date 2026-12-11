// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;
using Unicomp.Core.Geometry;
using Unicomp.Core.Sync;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>
/// Lo que el 3D toma de los modelos de dispositivo (F4): qué parte del GLB gira (el cuerno del servo, el eje del motor) y cuánto,
/// y dónde va la imagen de una pantalla (el área del LCD, los píxeles del OLED). Sin GPU: lo usan la vista y sus pruebas.
/// </summary>
internal static class DeviceScene
{
    /// <summary>Los nodos que giran: el primero acabado en <c>_cuerno</c> (servo) o <c>_eje</c> (motor) y todo lo que cuelga de él.</summary>
    public static HashSet<string> MovingNodes(GlbModel glb)
    {
        ArgumentNullException.ThrowIfNull(glb);
        var names = new HashSet<string>(StringComparer.Ordinal);
        int root = -1;
        for (int i = 0; i < glb.Nodes.Count && root < 0; i++)
            if (glb.Nodes[i].Name.EndsWith("_cuerno", StringComparison.Ordinal)) root = i;
        for (int i = 0; i < glb.Nodes.Count && root < 0; i++)
            if (glb.Nodes[i].Name.EndsWith("_eje", StringComparison.Ordinal) && !glb.Nodes[i].Name.StartsWith("ancla", StringComparison.Ordinal)) root = i;
        if (root < 0) return names;
        var stack = new Stack<int>([root]);
        while (stack.Count > 0)
        {
            var node = glb.Nodes[stack.Pop()];
            names.Add(node.Name);
            foreach (int c in node.Children) stack.Push(c);
        }
        return names;
    }

    /// <summary>
    /// El nodo del LED de la placa (<c>…_LED_L</c> del Uno, <c>…_LED_GP25</c> de la Pico, <c>LED_GPIO2</c> del NodeMCU-32S): el primero
    /// con «led» en el nombre que no sea el de alimentación ni su base.
    /// </summary>
    public static string? BoardLedNode(GlbModel glb)
    {
        ArgumentNullException.ThrowIfNull(glb);
        return glb.Nodes.Select(n => n.Name).FirstOrDefault(n => n.Contains("led", StringComparison.OrdinalIgnoreCase)
            && !n.Contains("power", StringComparison.OrdinalIgnoreCase) && !n.EndsWith("_base", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>El nodo de la pantalla: el área visible del LCD (<c>…_Area</c>) o los píxeles del OLED (<c>…_Pixeles</c>).</summary>
    public static string? ScreenNode(GlbModel glb)
    {
        ArgumentNullException.ThrowIfNull(glb);
        return glb.Nodes.Select(n => n.Name).FirstOrDefault(n => n.EndsWith("_Area", StringComparison.Ordinal) || n.EndsWith("_Pixeles", StringComparison.Ordinal));
    }

    /// <summary>
    /// Las esquinas de la imagen sobre la cara de arriba de la malla de la pantalla (las pantallas de la biblioteca miran a +Y),
    /// levantadas <paramref name="lift"/> m: arriba de la imagen hacia −Z, como la vista cenital.
    /// </summary>
    public static (Vector3 TopLeft, Vector3 TopRight, Vector3 BottomRight, Vector3 BottomLeft)? Corners(TriangleMesh screen, float lift = 0.0002f)
    {
        ArgumentNullException.ThrowIfNull(screen);
        if (screen.Positions.Count == 0) return null;
        var (min, max) = (screen.Min, screen.Max);
        float y = max.Y + lift;
        return (new(min.X, y, min.Z), new(max.X, y, min.Z), new(max.X, y, max.Z), new(min.X, y, max.Z));
    }

    /// <summary>
    /// El giro (grados) de la parte móvil de cada pieza: <c>angle</c> de su propio modelo (en un servo, desde el centro de su
    /// recorrido) o <c>angle@PIN</c> de un driver, que va a la pieza conectada a ese pin y que tenga parte móvil (<paramref name="movingPins"/>
    /// da los pines de una pieza con parte móvil, null si no la tiene).
    /// </summary>
    public static Dictionary<string, double> Angles(IEnumerable<(string Component, string Device, DeviceVisual Visual)> visuals, CircuitNodes? nodes,
        Circuit circuit, Func<string, IReadOnlyList<string>?> movingPins)
    {
        ArgumentNullException.ThrowIfNull(visuals);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(movingPins);
        var angles = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (component, device, visual) in visuals)
            foreach (var (key, value) in visual.Values)
            {
                if (key == "angle")
                    angles[component] = device.StartsWith("servo", StringComparison.Ordinal) ? value - 90 : value;
                else if (key.StartsWith("angle@", StringComparison.Ordinal) && nodes is not null && nodes.TryNode(new PinRef(component, key[6..]), out int node) && node > 0)
                {
                    foreach (var other in circuit.Components)
                    {
                        if (other.Reference == component || movingPins(other.DefinitionId) is not { } pins) continue;
                        if (pins.Any(p => nodes.TryNode(new PinRef(other.Reference, p), out int n) && n == node)) angles[other.Reference] = value;
                    }
                }
            }
        return angles;
    }
}
