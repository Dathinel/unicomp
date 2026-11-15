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
            var series = library.Bolts.Pick(b => CommercialLibrary.Code(b.Standard) == code, definitionId);
            var bolt = series.Sizes.Pick(s => s.Size == size, definitionId);
            double length = m.Groups[3].Success ? double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : throw new ArgumentException($"{definitionId}: al tornillo le falta el largo (M3x10).", nameof(definitionId));
            if (!bolt.Lengths.Contains(length)) throw new ArgumentException($"{definitionId}: {length} mm no es un largo de serie de {series.Standard} {size}.", nameof(definitionId));
            return Bolt(series.Head, bolt, library.Thread(size).D, length);
        }
        if (library.Bearings.FirstOrDefault(b => b.Designation == definitionId) is { } bearing) return Bearing(bearing);
        if (library.Magnets.Discs.FirstOrDefault(d => d.Designation == definitionId) is { } disc) return Disc(disc);
        if (library.Profiles.FirstOrDefault(p => p.Id == definitionId) is { } profile) return Profile(profile, lengthMm);
        throw new KeyNotFoundException($"comerciales.json no tiene {definitionId}.");
    }

    public static TriangleMesh Bolt(BoltHead head, BoltSize size, double d, double length)
    {
        ArgumentNullException.ThrowIfNull(size);
        var b = new Builder(Steel);
        if (head == BoltHead.Hex) b.Ring(Hexagon(size.Key), _ => 0, 0, size.HeadHeight);
        else b.Ring(_ => size.HeadDiameter!.Value / 2, _ => 0, 0, size.HeadHeight);
        b.Ring(_ => d / 2, _ => 0, -length, 0);
        return b.Mesh();
    }

    public static TriangleMesh Nut(NutSize size)
    {
        ArgumentNullException.ThrowIfNull(size);
        double hole = double.Parse(size.Size[1..], CultureInfo.InvariantCulture) / 2;
        return new Builder(Steel).Ring(Hexagon(size.Key), _ => hole, 0, size.Height).Mesh();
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
        var color = profile.MaterialId.StartsWith("pvc", StringComparison.Ordinal) ? Plastic : profile.MaterialId.StartsWith("bambu", StringComparison.Ordinal) ? Bamboo : Steel;
        double inner = profile.Shape == ProfileShape.Tube ? profile.Outer / 2 - profile.Wall : 0;
        return new Builder(color).Ring(_ => profile.Outer / 2, _ => inner, 0, lengthMm).Mesh();
    }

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
