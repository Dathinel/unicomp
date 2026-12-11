// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Una dirección de vista en el marco de la pieza: el observador mira en <see cref="Direction"/>, <see cref="Right"/> va a la derecha del
/// papel y <see cref="Up"/> hacia arriba (Up = −Direction × Right). Un punto de la pieza cae en (p·Right, p·Up) y su profundidad, hacia el
/// observador, es −p·Direction.
/// </summary>
public readonly record struct ViewAxes(string Name, Point3d Direction, Point3d Right)
{
    public Point3d Toward => Vec.Scale(Direction, -1);

    public Point3d Up => Vec.Cross(Toward, Right);

    public (double X, double Y, double Depth) Project(Point3d p) => (Vec.Dot(p, Right), Vec.Dot(p, Up), Vec.Dot(p, Toward));

    /// <summary>
    /// Las vistas del primer diedro (ISO 5456-2, NTC 1777) con el alzado mirando el eje <paramref name="front"/> de la pieza (z, -z, x, -x,
    /// y o -y): «front» (alzado), «top» (planta, que va debajo), «left» (vista lateral izquierda, que va a la derecha) e «iso» (isométrica).
    /// </summary>
    public static IReadOnlyDictionary<string, ViewAxes> Standard(string front)
    {
        // f apunta al observador del alzado y u hacia arriba; r = u × f a la derecha.
        var (f, u) = (front ?? "z").Trim().ToLowerInvariant() switch
        {
            "-z" => (P(0, 0, -1), P(0, 1, 0)),
            "x" => (P(1, 0, 0), P(0, 1, 0)),
            "-x" => (P(-1, 0, 0), P(0, 1, 0)),
            "y" => (P(0, 1, 0), P(0, 0, -1)),
            "-y" => (P(0, -1, 0), P(0, 0, 1)),
            _ => (P(0, 0, 1), P(0, 1, 0)),
        };
        var r = Vec.Cross(u, f);
        Point3d M(double x, double y, double z) => Vec.Add(Vec.Add(Vec.Scale(r, x), Vec.Scale(u, y)), Vec.Scale(f, z));
        double s3 = 1 / Math.Sqrt(3), s2 = 1 / Math.Sqrt(2);
        return new Dictionary<string, ViewAxes>(StringComparer.Ordinal)
        {
            ["front"] = new("front", M(0, 0, -1), M(1, 0, 0)),
            ["top"] = new("top", M(0, -1, 0), M(1, 0, 0)),
            ["left"] = new("left", M(1, 0, 0), M(0, 0, 1)),
            ["iso"] = new("iso", M(-s3, -s3, -s3), M(s2, 0, -s2)),
        };
    }

    public static string Label(string view) => view switch
    {
        "front" => "Alzado",
        "top" => "Planta",
        "left" => "Vista lateral izquierda",
        "iso" => "Isométrica",
        "section" => "Sección",
        _ => view,
    };

    private static Point3d P(double x, double y, double z) => new(x, y, z);
}
