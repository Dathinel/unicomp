// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Malla de una pieza comercial a partir de su talla en comerciales.json (diseno-mecanica.md §2.1): prismas cerrados de revolución
/// (cilindro, anillo, hexágono con agujero), en metros y con el eje en y. El tornillo apoya la cabeza en y = 0 y la caña baja.
/// </summary>
public static partial class CommercialMesh
{
    private const int Segments = 36;
    private static readonly Vector4 Steel = new(0.62f, 0.64f, 0.67f, 1);
    private static readonly Vector4 Magnet = new(0.78f, 0.79f, 0.8f, 1);
    private static readonly Vector4 Plastic = new(0.9f, 0.9f, 0.88f, 1);
    private static readonly Vector4 Brass = new(0.78f, 0.66f, 0.36f, 1);
    private static readonly Vector4 Bamboo = new(0.82f, 0.68f, 0.45f, 1);

    [GeneratedRegex(@"^(DIN\d+)-(M[\d.]+)(?:x([\d.]+))?$")]
    private static partial Regex FastenerId();

    /// <summary>La malla del id de catálogo («DIN912-M3x10», «DIN934-M3», «DIN125-M8», «608-2Z», «S-05-03-N»); un perfil necesita su largo en mm.</summary>
    public static TriangleMesh Build(CommercialLibrary library, string definitionId, double lengthMm = 0)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(definitionId);
        if (FastenerId().Match(definitionId) is { Success: true } m)
        {
            string code = m.Groups[1].Value, size = m.Groups[2].Value;
            if (code == CommercialLibrary.Code(library.Nuts.Standard)) return Nut(library.Nuts.Sizes.Pick(s => s.Size == size, definitionId));
            if (code == CommercialLibrary.Code(library.Washers.Standard)) return Washer(library.Washers.Sizes.Pick(s => s.Size == size, definitionId));
            if (library.LockNuts is { } lockNuts && code == CommercialLibrary.Code(lockNuts.Standard)) return LockNut(lockNuts.Sizes.Pick(s => s.Size == size, definitionId), library.Nuts.Sizes.FirstOrDefault(s => s.Size == size));
            var series = library.Bolts.Pick(b => CommercialLibrary.Code(b.Standard) == code, definitionId);
            var bolt = series.Sizes.Pick(s => s.Size == size, definitionId);
            double length = m.Groups[3].Success ? double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : throw new ArgumentException($"{definitionId}: al tornillo le falta el largo (M3x10).", nameof(definitionId));
            if (!bolt.Lengths.Contains(length)) throw new ArgumentException($"{definitionId}: {length} mm no es un largo de serie de {series.Standard} {size}.", nameof(definitionId));
            return Bolt(series.Head, bolt, library.Thread(size).D, length);
        }
        if (library.Bearings.FirstOrDefault(b => b.Designation == definitionId) is { } bearing) return Bearing(bearing);
        if (library.Magnets.Discs.FirstOrDefault(d => d.Designation == definitionId) is { } disc) return Disc(disc);
        if (library.Profiles.FirstOrDefault(p => p.Id == definitionId) is { } profile) return Profile(profile, lengthMm);
        if (library.Standoffs?.Sizes.FirstOrDefault(s => s.Designation == definitionId) is { } standoff) return Standoff(standoff, library.Thread(standoff.Size).D);
        if (library.Items.FirstOrDefault(i => i.Id == definitionId) is { } item) return Item(item);
        throw new KeyNotFoundException($"comerciales.json no tiene {definitionId}.");
    }

    public static TriangleMesh Bolt(BoltHead head, BoltSize size, double d, double length)
    {
        ArgumentNullException.ThrowIfNull(size);
        var b = new Builder(Steel);
        switch (head)
        {
            case BoltHead.Hex:
                b.Ring(Hexagon(size.Key), _ => 0, 0, size.HeadHeight);
                break;
            case BoltHead.Pan:
                // Alomada: el canto recto hasta 0,6 k y la cúpula como un escalón a 0,8 dk.
                b.Ring(_ => size.HeadDiameter!.Value / 2, _ => 0, 0, 0.6 * size.HeadHeight);
                b.Ring(_ => 0.4 * size.HeadDiameter!.Value, _ => 0, 0.6 * size.HeadHeight, size.HeadHeight);
                break;
            case BoltHead.SetScrew:
                break;
            default:
                b.Ring(_ => size.HeadDiameter!.Value / 2, _ => 0, 0, size.HeadHeight);
                break;
        }

        b.Ring(_ => d / 2, _ => 0, -length, 0);
        return b.Mesh();
    }

    public static TriangleMesh Nut(NutSize size)
    {
        ArgumentNullException.ThrowIfNull(size);
        double hole = double.Parse(size.Size[1..], CultureInfo.InvariantCulture) / 2;
        return new Builder(Steel).Ring(Hexagon(size.Key), _ => hole, 0, size.Height).Mesh();
    }

    /// <summary>DIN 985: el hexágono de la tuerca normal y encima el anillo de nailon hasta su alto.</summary>
    public static TriangleMesh LockNut(NutSize size, NutSize? plain)
    {
        ArgumentNullException.ThrowIfNull(size);
        double hole = double.Parse(size.Size[1..], CultureInfo.InvariantCulture) / 2, hex = Math.Min(plain?.Height ?? 0.75 * size.Height, size.Height);
        var b = new Builder(Steel).Ring(Hexagon(size.Key), _ => hole, 0, hex);
        // El anillo de nailon aprieta: su agujero es menor que el de la rosca (y así no comparte el borde con el hexágono).
        b.Ring(_ => 0.45 * size.Key, _ => 0.9 * hole, hex, size.Height);
        return b.Mesh();
    }

    /// <summary>Separador hexagonal de latón con su agujero roscado y, si es macho-hembra, el macho bajando de y = 0.</summary>
    public static TriangleMesh Standoff(Standoff s, double d)
    {
        ArgumentNullException.ThrowIfNull(s);
        // El agujero roscado, a su diámetro interior (≈ 0,85 d).
        var b = new Builder(Brass).Ring(Hexagon(s.Key), _ => 0.425 * d, 0, s.Length);
        if (s.Male) b.Ring(_ => d / 2, _ => 0, -s.MaleLength, 0);
        return b.Mesh();
    }

    /// <summary>Un artículo sin tallas: caja o cilindro de su tamaño (el modelo de la biblioteca lo pinta la app si lo tiene).</summary>
    public static TriangleMesh Item(CommercialItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        double x = item.Size[0], z = item.Size[1], h = item.Size[2];
        if (item.Shape == ItemShape.Cylinder) return new Builder(Steel).Ring(_ => x / 2, _ => 0, 0, h).Mesh();
        // Caja: un «anillo» de 4 tramos con el radio que cae en cada esquina.
        return new Builder(Steel).Ring(a => Box(a, x / 2, z / 2), _ => 0, 0, h).Mesh();
    }

    private static double Box(double a, double hx, double hz)
    {
        double c = Math.Abs(Math.Cos(a)), s = Math.Abs(Math.Sin(a));
        return Math.Min(c > 1e-9 ? hx / c : double.MaxValue, s > 1e-9 ? hz / s : double.MaxValue);
    }

    public static TriangleMesh Washer(WasherSize size)
    {
        ArgumentNullException.ThrowIfNull(size);
        return new Builder(Steel).Ring(_ => size.Outer / 2, _ => size.Inner / 2, 0, size.Thickness).Mesh();
    }

    public static TriangleMesh Bearing(Bearing bearing)
    {
        ArgumentNullException.ThrowIfNull(bearing);
        return new Builder(Steel).Ring(_ => bearing.Outer / 2, _ => bearing.Bore / 2, 0, bearing.Width).Mesh();
    }

    public static TriangleMesh Disc(DiscMagnet disc)
    {
        ArgumentNullException.ThrowIfNull(disc);
        return new Builder(Magnet).Ring(_ => disc.Diameter / 2, _ => 0, 0, disc.Height).Mesh();
    }

    public static TriangleMesh Profile(StockProfile profile, double lengthMm)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (lengthMm <= 0) throw new ArgumentOutOfRangeException(nameof(lengthMm), $"{profile.Id}: el perfil necesita su largo.");
        double inner = profile.Shape == ProfileShape.Tube ? profile.Outer / 2 - profile.Wall : 0;
        return new Builder(ProfileColor(profile.MaterialId)).Ring(_ => profile.Outer / 2, _ => inner, 0, lengthMm).Mesh();
    }

    /// <summary>Perfil rectangular de b (en x) × h (en z) a lo largo de y, como los redondos; con pared, hueco (una pared de más lo deja macizo).</summary>
    public static TriangleMesh RectProfile(double b, double h, double wall, double lengthMm, string materialId)
    {
        ArgumentNullException.ThrowIfNull(materialId);
        if (lengthMm <= 0 || b <= 0 || h <= 0) throw new ArgumentOutOfRangeException(nameof(lengthMm), "El perfil rectangular necesita su ancho, su alto y su largo.");
        double bi = wall > 0 ? Math.Max(0, b / 2 - wall) : 0, hi = wall > 0 ? Math.Max(0, h / 2 - wall) : 0;
        if (bi <= 0 || hi <= 0) (bi, hi) = (0, 0);
        return new Builder(ProfileColor(materialId)).Box(b / 2, h / 2, bi, hi, lengthMm).Mesh();
    }

    private static Vector4 ProfileColor(string materialId) =>
        materialId.StartsWith("pvc", StringComparison.Ordinal) ? Plastic : materialId.StartsWith("bambu", StringComparison.Ordinal) ? Bamboo : Steel;

    /// <summary>Radio del hexágono de entrecaras <paramref name="key"/> en el ángulo a (vértices en 0°, 60°…): con 36 tramos cada esquina cae en un vértice.</summary>
    private static Func<double, double> Hexagon(double key) => a =>
    {
        double local = (a % (Math.PI / 3)) - Math.PI / 6;
        return key / 2 / Math.Cos(local);
    };

    private static T Pick<T>(this IEnumerable<T> items, Func<T, bool> match, string id) where T : class =>
        items.FirstOrDefault(match) ?? throw new KeyNotFoundException($"comerciales.json no tiene {id}.");

    /// <summary>Triángulos sueltos con normal plana (cada cara con sus vértices): cerrado y con las normales hacia fuera.</summary>
    private sealed class Builder(Vector4 color)
    {
        private readonly List<Vec3> _positions = [];
        private readonly List<Vec3> _normals = [];

        /// <summary>Prisma de revolución entre y0 e y1 (mm): contorno exterior r(a) y agujero h(a) (0 = macizo).</summary>
        public Builder Ring(Func<double, double> outer, Func<double, double> hole, double y0, double y1)
        {
            for (int i = 0; i < Segments; i++)
            {
                double a0 = i * 2 * Math.PI / Segments, a1 = (i + 1) * 2 * Math.PI / Segments;
                Vec3 o0 = At(outer(a0), a0, 0), o1 = At(outer(a1), a1, 0);
                Vec3 h0 = At(hole(a0), a0, 0), h1 = At(hole(a1), a1, 0);
                Vec3 up = new(0, (float)y1, 0), down = new(0, (float)y0, 0);
                Quad(o0 + down, o1 + down, o1 + up, o0 + up);
                Quad(o0 + up, o1 + up, h1 + up, h0 + up);
                Quad(h0 + down, h1 + down, o1 + down, o0 + down);
                if (hole(a0) > 0) Quad(h1 + down, h0 + down, h0 + up, h1 + up);
            }
            return this;
        }

        /// <summary>Prisma rectangular de semilados x, z entre y = 0 e y1, con un hueco de semilados hx, hz (0 = macizo): esquinas vivas.</summary>
        public Builder Box(double x, double z, double hx, double hz, double y1)
        {
            // En el mismo sentido que Ring (el ángulo crece de +x hacia −z).
            ReadOnlySpan<(int X, int Z)> corners = [(1, -1), (-1, -1), (-1, 1), (1, 1)];
            Vec3 up = new(0, (float)y1, 0);
            for (int i = 0; i < 4; i++)
            {
                var (c0, c1) = (corners[i], corners[(i + 1) % 4]);
                Vec3 o0 = new((float)(c0.X * x), 0, (float)(c0.Z * z)), o1 = new((float)(c1.X * x), 0, (float)(c1.Z * z));
                Vec3 h0 = new((float)(c0.X * hx), 0, (float)(c0.Z * hz)), h1 = new((float)(c1.X * hx), 0, (float)(c1.Z * hz));
                Quad(o0, o1, o1 + up, o0 + up);
                Quad(o0 + up, o1 + up, h1 + up, h0 + up);
                Quad(h0, h1, o1, o0);
                if (hx > 0) Quad(h1, h0, h0 + up, h1 + up);
            }
            return this;
        }

        public TriangleMesh Mesh()
        {
            var indices = Enumerable.Range(0, _positions.Count).Select(i => (uint)i).ToList();
            return new TriangleMesh(_positions.Select(p => p * 0.001f).ToList(), _normals, Enumerable.Repeat(color, _positions.Count).ToList(), indices);
        }

        private static Vec3 At(double r, double a, double y) => new((float)(r * Math.Cos(a)), (float)y, (float)(-r * Math.Sin(a)));

        /// <summary>Cuadrilátero a-b-c-d en sentido antihorario visto desde fuera; en una tapa maciza el lado del eje degenera y se salta.</summary>
        private void Quad(Vec3 a, Vec3 b, Vec3 c, Vec3 d)
        {
            Triangle(a, b, c);
            Triangle(a, c, d);
        }

        private void Triangle(Vec3 a, Vec3 b, Vec3 c)
        {
            var n = Vec3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-12f) return;
            _positions.AddRange([a, b, c]);
            var unit = Vec3.Normalize(n);
            _normals.AddRange([unit, unit, unit]);
        }
    }
}
