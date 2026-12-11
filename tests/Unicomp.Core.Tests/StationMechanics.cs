// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>
/// La mecánica de la estación meteorológica (Sensores, mecanica\mecanica.py v2) como montajes de Unicomp: <see cref="Mdf"/> es la caseta
/// para láser en MDF de 3 mm (mdf() con sus ranuras y dedos en T) más el faldón de cartulina, y <see cref="Cardboard"/> la de cartón con
/// plantillas 1:1 (carton()). Los dos llevan el mástil, la punta, el rotor, el abrigo, las cargas de viento y las comprobaciones de nivel 1.
/// Las medidas son las de mecanica.py; las que dependen del espesor van como expresiones en T para que sigan al material.
/// Se guardan en guias\estacion-mecanica.unicomp y guias\estacion-mecanica-carton.unicomp (<c>StationMechanicsTests</c>).
/// </summary>
internal static class StationMechanics
{
    // ============ PARÁMETROS (los de mecanica.py) ============
    public const double Kerf = 0.15, TMdf = 3.0, TCar = 3.0, DMast = 21.3, LTube = 400.0;
    public const double L = 186, W = 116, H = 70, Slope = 30, EaveL = 25, EaveG = 20, XMast = 40, TabW = 20;
    public const int Fingers = 7, RingsSocket = 4;
    public const double RRing = 25, EscU = 25, EscH = 60, EscTab = 19.7, ECap = 4, Nut = 6.5, Washer = 1.6, E49 = 1.5, MagnetL = 3, RMagnet = 25, ESpin = 7;
    public const double RDisc = 45, ConeR2 = 38, ConeH = 50, KyLength = 36, RCup = 70, DCup = 40, DSkewer = 3, RDiffuser = 22;
    public const int Plates = 7;
    public const double PlateGap = 15, DPlate = 230, PlateDrop = 20, RPlateHole = 50, RPlateSkewer = 62.5, ZTopPlate = 280;
    public const double MotorD = 20.2, MotorFlat = 15.2, SwitchW = 19, SwitchH = 13, TowerW = 60, TowerD = 50, TowerH = 150;
    public static readonly double[] EscAngles = [0, 90, 270];
    public static readonly double Tan = Math.Tan(Slope * Math.PI / 180), Cos = Math.Cos(Slope * Math.PI / 180);
    public static readonly double HT = W / 2 * Tan, SlopeLength = W / 2 / Cos, RoofL = L + 2 * EaveG, RoofA = EaveL + SlopeLength;
    public const double WindFan = 150 / 3.6, WindOutdoor = 40 / 3.6;

    /// <summary>Medida lineal en T: A + B·T (todas las de la estación lo son).</summary>
    public readonly record struct Ln(double A, double B = 0)
    {
        public static readonly Ln T = new(0, 1);
        public static implicit operator Ln(double a) => new(a);
        public static Ln operator +(Ln x, Ln y) => new(x.A + y.A, x.B + y.B);
        public static Ln operator -(Ln x, Ln y) => new(x.A - y.A, x.B - y.B);
        public static Ln operator -(Ln x) => new(-x.A, -x.B);
        public static Ln operator *(Ln x, double k) => new(x.A * k, x.B * k);
        public static Ln operator *(double k, Ln x) => new(x.A * k, x.B * k);
        public static Ln operator /(Ln x, double k) => new(x.A / k, x.B / k);
        public double At(double t) => A + B * t;

        public Expr Expr()
        {
            double a = Math.Round(A, 6), b = Math.Round(B, 6);
            if (b == 0) return Mechanics.Expr.Of(a);
            string tb = b == 1 ? "T" : b == -1 ? "-T" : $"{F(b)}*T";
            string text = a == 0 ? tb : b > 0 ? $"{F(a)}+{tb}" : $"{F(a)}{tb}";
            return Mechanics.Expr.Parse(text);
        }

        private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    }

    public readonly record struct P2(Ln X, Ln Y)
    {
        public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);
        public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);
        public static P2 operator *(P2 a, Ln k) => k.B == 0 ? new(a.X * k.A, a.Y * k.A) : a.X.B == 0 && a.Y.B == 0 ? new(k * a.X.A, k * a.Y.A) : throw new InvalidOperationException("no lineal");
        public static implicit operator P2((double X, double Y) p) => new(p.X, p.Y);
    }

    /// <summary>Lo que es una pieza de mecanica.py: corte (cerrado), corte abierto, doblez, pegante, marca y textos.</summary>
    private sealed class Piece(string name, int qty = 1, string note = "")
    {
        public string Name = name, Note = note;
        public int Qty = qty;
        public readonly List<ProfilePath> Paths = [];
        public readonly List<ProfileCircle> Circles = [];
        public readonly List<ProfileText> Texts = [];

        public void Cut(IEnumerable<P2> pts) => Paths.Add(Path(Layer.Cut, true, pts));
        public void CutOpen(IEnumerable<P2> pts) => Paths.Add(Path(Layer.Cut, false, pts));
        public void Fold(P2 a, P2 b) => Paths.Add(Path(Layer.Fold, false, [a, b]));
        public void Glue(IEnumerable<P2> pts) => Paths.Add(Path(Layer.Glue, true, pts));
        public void Mark(IEnumerable<P2> pts, bool closed = false) => Paths.Add(Path(Layer.Reference, closed, pts));
        public void Hole(double x, double y, double r, Layer layer = Layer.Cut) => Circles.Add(new ProfileCircle(layer, x, y, r));
        public void Txt(double x, double y, string t, double pt = 6, double ang = 0) => Texts.Add(new ProfileText(Layer.Engrave, x, y, Math.Round(pt * 0.3528, 4), t, ang));
        public void Txt(Ln x, Ln y, string t, double pt = 6) => Texts.Add(new ProfileText(Layer.Engrave, x.Expr(), y.Expr(), Math.Round(pt * 0.3528, 4), t));

        public void Add(Mechanics.SheetProfile p)
        {
            Paths.AddRange(p.Paths);
            Circles.AddRange(p.Circles);
        }

        public SheetProfile Profile(Layer marks) => new()
        {
            Paths = [.. Paths.Select(p => p.Layer == Layer.Reference ? p with { Layer = marks } : p)],
            Circles = [.. Circles.Select(c => c.Layer == Layer.Reference ? c with { Layer = marks } : c)],
            Texts = Texts,
        };

        private static ProfilePath Path(Layer layer, bool closed, IEnumerable<P2> pts) =>
            new(layer, closed, [.. Clean(pts, closed).Select(p => new ProfileVertex(p.X.Expr(), p.Y.Expr()))]);
    }

    /// <summary>limpiar() de mecanica.py: sin repetidos ni intermedios colineales (con T = 3, que es como lo evalúa el script).</summary>
    private static List<P2> Clean(IEnumerable<P2> pts, bool closed)
    {
        var o = new List<P2>();
        foreach (var p in pts)
            if (o.Count == 0 || Math.Abs(p.X.At(3) - o[^1].X.At(3)) + Math.Abs(p.Y.At(3) - o[^1].Y.At(3)) > 1e-6 || p.X.B != o[^1].X.B || p.Y.B != o[^1].Y.B) o.Add(p);
        if (closed && o.Count > 1 && o[0] == o[^1]) o.RemoveAt(o.Count - 1);
        return o;
    }

    private static P2 V(Ln x, Ln y) => new(x, y);

    private static List<P2> Rect(Ln x, Ln y, Ln w, Ln h) => [V(x, y), V(x + w, y), V(x + w, y + h), V(x, y + h)];

    private static List<P2> Closed(List<P2> pts) => [.. pts, pts[0]];

    /// <summary>tramo(): borde de p0 a p1 (sin p1) con pestañas [(distancia desde p0, ancho)] de profundidad prof hacia la derecha del avance.</summary>
    private static List<P2> Tramo(P2 p0, P2 p1, (Ln C, double W)[] tabs, Ln prof)
    {
        // Dirección constante (los tramos de la estación tienen dirección fija aunque su largo dependa de T).
        double dx = p1.X.At(3) - p0.X.At(3), dy = p1.Y.At(3) - p0.Y.At(3), len = Math.Sqrt(dx * dx + dy * dy);
        (double ex, double ey) = (dx / len, dy / len);
        (double nx, double ny) = (ey, -ex);
        var pts = new List<P2> { p0 };
        foreach (var (c, w) in tabs.OrderBy(t => t.C.At(3)))
        {
            var a = new P2(p0.X + (c - w / 2) * ex, p0.Y + (c - w / 2) * ey);
            var b = new P2(p0.X + (c + w / 2) * ex, p0.Y + (c + w / 2) * ey);
            pts.AddRange([a, new P2(a.X + prof * nx, a.Y + prof * ny), new P2(b.X + prof * nx, b.Y + prof * ny), b]);
        }

        return pts;
    }

    private static List<P2> Ranura(P2 c, double ang, double length, Ln width)
    {
        double ex = Math.Round(Math.Cos(ang * Math.PI / 180), 12), ey = Math.Round(Math.Sin(ang * Math.PI / 180), 12);
        double nx = -ey, ny = ex;
        P2 E(Ln k) => new(k * ex, k * ey);
        P2 N(Ln k) => new(k * nx, k * ny);
        return [c - E(length / 2) - N(width / 2), c + E(length / 2) - N(width / 2), c + E(length / 2) + N(width / 2), c - E(length / 2) + N(width / 2)];
    }

    // ============ PIEZAS DE CARTÓN (carton()) ============
    private static List<Piece> CardboardPieces()
    {
        double t = TCar;
        var P = new List<Piece>();
        double bl = XMast + 35 + L + 8, bw = W + 34, x0 = XMast + 35, y0 = 17, xm = 35, ym = 17 + W / 2;

        var p = new Piece("Base", 2, "dos capas, corrugado cruzado");
        p.Cut(Rect(0, 0, bl, bw));
        p.Hole(xm, ym, DMast / 2);
        p.Mark(Closed(Rect(x0, y0, L, W)));
        p.Hole(xm, ym, RRing, Layer.Reference);
        foreach (double ang in EscAngles)
        {
            double ex = Math.Round(Math.Cos(ang * Math.PI / 180), 12), ey = Math.Round(Math.Sin(ang * Math.PI / 180), 12);
            p.Mark([(xm + ex * RRing, ym + ey * RRing), (xm + ex * (DMast / 2 + EscU), ym + ey * (DMast / 2 + EscU))]);
        }

        p.Txt(x0 + L / 2, y0 + W / 2, "huella de la caseta", 8);
        p.Txt(xm + 15, ym - 20, "mástil", 6);
        P.Add(p);

        p = new Piece("Muro largo", 2);
        p.Cut([(0, 0), (3, -15), (L - 3, -15), (L, 0), (L + 15, 3), (L + 15, H - 3), (L, H), (0, H), (-15, H - 3), (-15, 3)]);
        p.Fold((0, 0), (L, 0));
        p.Fold((L, 0), (L, H));
        p.Fold((0, 0), (0, H));
        p.Glue([(0, 0), (3, -15), (L - 3, -15), (L, 0)]);
        p.Glue([(L, 0), (L + 15, 3), (L + 15, H - 3), (L, H)]);
        p.Glue([(0, H), (-15, H - 3), (-15, 3), (0, 0)]);
        for (int k = -2; k <= 2; k++)
        {
            double cx = L / 2 + 34 * k;
            p.CutOpen([(cx - 12, H - 6), (cx - 12, H - 14), (cx + 12, H - 14), (cx + 12, H - 6)]);
            p.Fold((cx - 12, H - 6), (cx + 12, H - 6));
        }

        p.Txt(L / 2, H / 2 - 5, "rejillas: corte en U, doblar la aleta hacia AFUERA", 6);
        P.Add(p);

        double wg = W - 2 * t, dl = t * Tan;
        foreach (string cual in new[] { "A", "B" })
        {
            p = new Piece($"Frontón {cual}", 1, cual == "A" ? "lado del mástil" : "lado del USB");
            var apex = (X: wg / 2, Y: H + HT);
            var pts = new List<P2> { (0, 0), (3, -15), (wg - 3, -15), (wg, 0) };
            foreach (var (a, b, i0, i1) in new[] { ((X: wg, Y: H + dl), apex, 3.0, 8.0), (apex, (X: 0.0, Y: H + dl), 8.0, 3.0) })
            {
                double ex = b.X - a.X, ey = b.Y - a.Y, len = Math.Sqrt(ex * ex + ey * ey);
                ex /= len;
                ey /= len;
                double nx = ey, ny = -ex;
                pts.AddRange([(a.X, a.Y), (a.X + ex * i0 + nx * 12, a.Y + ey * i0 + ny * 12), (b.X - ex * i1 + nx * 12, b.Y - ey * i1 + ny * 12)]);
                p.Fold((a.X, a.Y), (b.X, b.Y));
            }

            pts.Add((0, H + dl));
            p.Cut(pts);
            p.Fold((0, 0), (wg, 0));
            p.Glue(pts.Take(4));
            p.Hole(wg / 2, H + HT * 0.4, 6);
            if (cual == "A")
            {
                p.Hole(wg / 2, 30, 6);
                p.Txt(wg / 2, 18, "pasacables Ø12", 6);
            }
            else
            {
                p.Cut(Rect(wg / 2 - 7, 4, 14, 10));
                p.Hole(0.75 * wg, 40, 3.5);
                p.Txt(wg / 2, 20, "USB", 6);
                p.Txt(0.75 * wg, 48, "antena E01 Ø7", 5);
            }

            p.Txt(wg / 2, H + HT * 0.75, "cejas: apoyo del techo", 5);
            P.Add(p);
        }

        p = new Piece("Techo", 2, "removible, va sobre las cejas");
        p.Cut(Rect(0, 0, RoofL, RoofA));
        foreach (double xg in new[] { EaveG + t, EaveG + L - t }) p.Mark([(xg, EaveL), (xg, RoofA)]);
        p.Txt(RoofL / 2, RoofA / 2, "cara de abajo: velcro sobre las líneas (cejas de los frontones)", 6);
        P.Add(p);

        p = new Piece("Cumbrera", 1, "tapa la unión de los techos");
        p.Cut(Rect(0, 0, RoofL, 40));
        p.Fold((0, 20), (RoofL, 20));
        P.Add(p);

        p = new Piece("Anillo del mástil", RingsSocket + 3, "4 zócalo + 3 collarín del abrigo");
        p.Hole(0, 0, RRing);
        p.Hole(0, 0, DMast / 2);
        P.Add(p);

        double ar = RRing - DMast / 2, hs = RingsSocket * t;
        p = new Piece("Escuadra del mástil", 3);
        p.Cut([(ar, 0), (ar + 1, -10), (EscU - 1, -10), (EscU, 0), (0, EscH), (0, hs), (ar, hs)]);
        p.Fold((ar, 0), (EscU, 0));
        p.Glue([(ar, 0), (ar + 1, -10), (EscU - 1, -10), (EscU, 0)]);
        P.Add(p);

        p = new Piece("Disco del KY-024", 2, "dos capas pegadas");
        p.Hole(0, 0, RDisc);
        p.Hole(0, 0, 4.25);
        p.Cut(Ranura((RMagnet, 0), 0, 6, 2));
        p.Hole(0, 0, RMagnet, Layer.Reference);
        p.Txt(0, -14, "49E con cara marcada ARRIBA", 5);
        p.Txt(0, 14, "patas del 49E por la ranura", 5);
        P.Add(p);

        P.Add(Cone());
        P.Add(Template120());
        p = new Piece("Base del difusor", 1);
        p.Hole(0, 0, RDiffuser);
        p.Hole(0, 0, 4.25);
        P.Add(p);
        P.Add(PlatesTemplate());

        p = new Piece("Tira separador (cartulina)", 3 * (Plates - 1) + 3, "enrollar en el pincho");
        p.Cut(Rect(0, 0, 45, PlateGap));
        P.Add(p);

        p = new Piece("Torre del ventilador", 1);
        double[] xs = [0, TowerW, TowerW + TowerD, 2 * TowerW + TowerD, 2 * TowerW + 2 * TowerD];
        var tp = new List<P2>();
        for (int i = 0; i < 4; i++)
        {
            double xa = xs[i], xb = xs[i + 1];
            tp.AddRange([(xa, 0), (xa + 3, -12), (xb - 3, -12), (xb, 0)]);
            p.Glue([(xa, 0), (xa + 3, -12), (xb - 3, -12), (xb, 0)]);
            p.Fold((xa, 0), (xb, 0));
        }

        double xf = xs[^1];
        tp.AddRange([(xf + 12, 4), (xf + 12, TowerH - 4), (xf, TowerH), (0, TowerH)]);
        p.Glue([(xf, 0), (xf + 12, 4), (xf + 12, TowerH - 4), (xf, TowerH)]);
        p.Cut(tp);
        foreach (double xa in xs.Skip(1)) p.Fold((xa, 0), (xa, TowerH));
        p.Add(MotorProfile(TowerW / 2, TowerH - 25));
        p.Cut(Rect(xs[1] + TowerD / 2 - SwitchW / 2, 75 - SwitchH / 2, SwitchW, SwitchH));
        p.Hole(xs[2] + TowerW / 2, 15, 4);
        p.Txt(TowerW / 2, TowerH - 45, "frente: motor 130", 6);
        p.Txt(xs[1] + TowerD / 2, 92, "interruptor", 6);
        p.Txt(xs[2] + TowerW / 2, 28, "cables de la pila", 6);
        P.Add(p);

        p = new Piece("Tapa de la torre", 1);
        double aa = TowerW, bb = TowerD;
        p.Cut([(0, 0), (3, -12), (aa - 3, -12), (aa, 0), (aa + 12, 3), (aa + 12, bb - 3), (aa, bb), (aa - 3, bb + 12), (3, bb + 12), (0, bb), (-12, bb - 3), (-12, 3)]);
        p.Fold((0, 0), (aa, 0));
        p.Fold((aa, 0), (aa, bb));
        p.Fold((aa, bb), (0, bb));
        p.Fold((0, bb), (0, 0));
        p.Glue([(0, 0), (3, -12), (aa - 3, -12), (aa, 0)]);
        p.Glue([(aa, 0), (aa + 12, 3), (aa + 12, bb - 3), (aa, bb)]);
        p.Glue([(aa, bb), (aa - 3, bb + 12), (3, bb + 12), (0, bb)]);
        p.Glue([(0, bb), (-12, bb - 3), (-12, 3), (0, 0)]);
        P.Add(p);

        p = new Piece("Pie del ventilador", 2, "dos capas");
        p.Cut(Rect(0, 0, 140, 110));
        p.Mark(Closed(Rect(40, 10, TowerW, TowerD)));
        p.Mark(Closed(Rect(45, 70, 48.5, 26.5)));
        p.Txt(70, 35, "torre (frente hacia abajo de la hoja)", 6);
        p.Txt(69, 83, "pila 9 V (velcro)", 6);
        P.Add(p);
        return P;
    }

    /// <summary>perfil_motor(): Ø20,2 recortado por dos caras planas a 15,2 mm (dos arcos y dos rectas exactas).</summary>
    private static SheetProfile MotorProfile(double cx, double cy)
    {
        double r = MotorD / 2, x = MotorFlat / 2, y = Math.Sqrt(r * r - x * x);
        double sweep = Math.PI - 2 * Math.Atan2(y, x), b = Math.Tan(sweep / 4);
        return new SheetProfile
        {
            Paths = [new ProfilePath(Layer.Cut, true, [new(cx + x, cy - y), new(cx + x, cy + y, b), new(cx - x, cy + y), new(cx - x, cy - y, b)])],
        };
    }

    private static (double R1, double R2, double Ang) ConeGeometry()
    {
        double s = Math.Sqrt(ConeH * ConeH + (RDisc - ConeR2) * (RDisc - ConeR2));
        double r1 = RDisc * s / (RDisc - ConeR2);
        return (r1, r1 - s, 2 * Math.PI * RDisc / r1);
    }

    /// <summary>cono_mitad(): media corona del faldón con 6 pestañas en el arco de arriba y la solapa de 10 mm; los arcos van como arcos.</summary>
    private static Piece Cone()
    {
        var (r1, r2, ang) = ConeGeometry();
        var p = new Piece("Faldón del KY-024 (mitad)", 2, "cartulina o acetato; NO va en MDF");
        double a0 = Math.PI / 2 - ang / 4, a1 = Math.PI / 2 + ang / 4;
        (double X, double Y) Pol(double r, double a) => (r * Math.Cos(a), r * Math.Sin(a));
        var pts = new List<ProfileVertex>();
        void Add((double X, double Y) q, double bulge = 0) => pts.Add(new ProfileVertex(q.X, q.Y, bulge));
        const int tabs = 6;
        double da = (a1 - a0) / tabs, m = 2.0 / r1, sol = 10.0 / r2;
        // El orden de mecanica.py (pestañas en el radio mayor, luego el arco de radio menor de a1 a a0 y la solapa); el arco va exacto.
        for (int i = 0; i < tabs; i++)
        {
            double b0 = a0 + i * da, b1 = a0 + (i + 1) * da;
            Add(Pol(r1, b0));
            Add(Pol(r1 + 7, b0 + m));
            Add(Pol(r1 + 7, b1 - m));
            p.Fold(Pol(r1, b0), Pol(r1, b1));
            p.Glue([Pol(r1, b0), Pol(r1 + 7, b0 + m), Pol(r1 + 7, b1 - m), Pol(r1, b1)]);
        }

        Add(Pol(r1, a1));
        Add(Pol(r2, a1), Math.Tan(-(a1 - a0) / 4));
        Add(Pol(r2, a0));
        Add(Pol(r2, a0 - sol));
        Add(Pol(r1, a0 - sol));
        p.Paths.Add(new ProfilePath(Layer.Cut, true, pts));
        p.Glue([Pol(r2, a0), Pol(r2, a0 - sol), Pol(r1, a0 - sol), Pol(r1, a0)]);
        p.Fold(Pol(r2, a0), Pol(r1, a0));
        p.Txt(0, (r1 + r2) / 2, "pestañas: pegar bajo el disco", 6);
        return p;
    }

    private static Piece Template120()
    {
        const double r = 85;
        var p = new Piece("Plantilla 120° del spinner", 1, "centro sobre el rodamiento");
        p.Hole(0, 0, r);
        p.Hole(0, 0, 11);
        p.Hole(0, 0, RMagnet, Layer.Reference);
        p.Hole(0, 0, RCup, Layer.Reference);
        foreach (double ang in new[] { 90.0, 210, 330 })
        {
            double ex = Math.Cos(ang * Math.PI / 180), ey = Math.Sin(ang * Math.PI / 180);
            p.Mark([(ex * 11, ey * 11), (ex * r, ey * r)]);
            double tang = (ang + 90) * Math.PI / 180, fx = Math.Cos(tang), fy = Math.Sin(tang);
            double px = ex * RCup - ey * 4, py = ey * RCup + ex * 4, qx = px + fx * 10, qy = py + fy * 10;
            p.Mark([(px, py), (qx, qy)]);
            p.Mark([(qx - fx * 3 - fy * 1.8, qy - fy * 3 + fx * 1.8), (qx, qy), (qx - fx * 3 + fy * 1.8, qy - fy * 3 - fx * 1.8)]);
            p.Txt(ex * (RCup + 9), ey * (RCup + 9), "boca", 5);
        }

        p.Txt(0, -RMagnet - 5, "imán r 25", 5);
        p.Txt(0, RCup + 4 - 2 * RCup, "centro cazoleta r 70", 5);
        p.Txt(0, 40, "pincho sobre la línea", 5);
        return p;
    }

    private static Piece PlatesTemplate()
    {
        var p = new Piece("Plantilla de platos", 1, "marcar los 7 platos");
        p.Hole(0, 0, 75);
        p.Hole(0, 0, RPlateHole);
        p.Hole(0, 0, DMast / 2);
        foreach (double ang in new[] { 90.0, 210, 330 }) p.Hole(Math.Cos(ang * Math.PI / 180) * RPlateSkewer, Math.Sin(ang * Math.PI / 180) * RPlateSkewer, 1.6);
        p.Txt(0, -RPlateHole - 6, "hueco Ø100 solo en platos 2–7", 5);
        p.Txt(0, 18, "plato 1: solo Ø mástil", 5);
        return p;
    }

    // ============ PIEZAS DE MDF (mdf()) ============
    /// <summary>muro_mdf(): dedos en las esquinas verticales (profundidad T), pestañas abajo y, en el frontón, pestañas en los dos faldones.</summary>
    private static Piece Wall(string name, double lw, string kind, (Ln C, double W)[] bottomTabs, bool gable)
    {
        Ln t = Ln.T;
        double hs = H / Fingers;
        Ln Left(int j) => (j % 2 == 0) == (kind == "A") ? 0 : t;
        Ln Right(int j) => lw - Left(j);
        var pts = Tramo(V(Left(0), 0), V(Right(0), 0), [.. bottomTabs.Select(b => (b.C - Left(0), b.W))], t);
        for (int j = 0; j < Fingers; j++) pts.AddRange([V(Right(j), j * hs), V(Right(j), (j + 1) * hs)]);
        if (gable)
        {
            P2 apex = (lw / 2, H + HT);
            pts.AddRange(Tramo((lw, H), apex, [(SlopeLength / 2, 15)], t));
            pts.AddRange(Tramo(apex, (0, H), [(SlopeLength / 2, 15)], t));
            pts.Add((0, H));
        }

        for (int j = Fingers - 1; j >= 0; j--) pts.AddRange([V(Left(j), (j + 1) * hs), V(Left(j), j * hs)]);
        var p = new Piece(name);
        p.Cut(pts);
        return p;
    }

    private static List<Piece> MdfPieces()
    {
        Ln t = Ln.T;
        var P = new List<Piece>();
        double bl = XMast + 35 + L + 8, bw = W + 34, x0 = XMast + 35, y0 = 17, xm = 35, ym = 17 + W / 2;
        (Ln, double)[] tl = [(L / 4, TabW), (L / 2, TabW), (3 * L / 4, TabW)];
        (Ln, double)[] tg = [(W / 4, TabW), (3 * W / 4, TabW)];

        var p = new Piece("Base");
        p.Cut(Rect(0, 0, bl, bw));
        p.Hole(xm, ym, DMast / 2);
        foreach (Ln yw in new[] { (Ln)y0, y0 + W - t })
            foreach (var (c, w) in tl) p.Cut(Rect(x0 + c - w / 2, yw, w, t));
        foreach (Ln xw in new[] { (Ln)x0, x0 + L - t })
            foreach (var (c, w) in tg) p.Cut(Rect(xw, y0 + c - w / 2, t, w));
        foreach (double ang in EscAngles)
        {
            double ex = Math.Round(Math.Cos(ang * Math.PI / 180), 12), ey = Math.Round(Math.Sin(ang * Math.PI / 180), 12);
            p.Cut(Ranura((xm + ex * (DMast / 2 + EscTab), ym + ey * (DMast / 2 + EscTab)), ang, 8, t));
        }

        p.Hole(xm, ym, RRing, Layer.Reference);
        p.Txt(x0 + L / 2, y0 + W / 2, "BASE – frontón A hacia el mástil", 9);
        P.Add(p);

        foreach (int k in new[] { 1, 2 })
        {
            p = Wall($"Muro largo {k}", L, "A", tl, false);
            for (int kk = -2; kk <= 2; kk++) p.Cut(Rect(L / 2 + 34 * kk - 12, H - 14, 24, 6));
            p.Txt(L / 2, H / 2, $"MURO LARGO {k}", 8);
            P.Add(p);
        }

        foreach (string cual in new[] { "A", "B" })
        {
            p = Wall($"Frontón {cual}", W, "B", tg, true);
            p.Hole(W / 2, H + HT * 0.4, 6);
            if (cual == "A") p.Hole(W / 2, 30, 6);
            else
            {
                p.Cut(Rect(W / 2 - 7, 4, 14, 10));
                p.Hole(0.75 * W, 40, 3.5);
            }

            p.Txt(W / 2, H / 2 + 8, $"FRONTÓN {cual}", 8);
            P.Add(p);
        }

        foreach (int k in new[] { 1, 2 })
        {
            p = new Piece($"Techo {k}");
            p.Cut(Rect(0, 0, RoofL, RoofA));
            double yc = EaveL + SlopeLength / 2;
            foreach (Ln xg in new[] { (Ln)EaveG, EaveG + L - t }) p.Cut(Rect(xg, yc - 7.5, t, 15));
            p.Txt(RoofL / 2, RoofA / 2, $"TECHO {k} (alero abajo)", 8);
            P.Add(p);
        }

        p = new Piece("Anillo del mástil", RingsSocket + 3, "4 zócalo + 3 collarín del abrigo");
        p.Hole(0, 0, RRing);
        p.Hole(0, 0, DMast / 2);
        P.Add(p);

        double ar = RRing - DMast / 2;
        Ln hsT = RingsSocket * t;
        p = new Piece("Escuadra del mástil", 3);
        var ep = Tramo((ar, 0), (EscU, 0), [(EscTab - ar, 8)], t);
        ep.AddRange([(EscU, 0), (0, EscH), V(0, hsT), V(ar, hsT)]);
        p.Cut(ep);
        P.Add(p);

        p = new Piece("Disco del KY-024");
        p.Hole(0, 0, RDisc);
        p.Hole(0, 0, 4.25);
        p.Cut(Ranura((RMagnet, 0), 0, 6, 2));
        p.Hole(0, 0, RMagnet, Layer.Reference);
        p.Txt(0, -14, "49E: cara marcada ARRIBA", 5);
        P.Add(p);

        P.Add(Template120());
        p = new Piece("Base del difusor");
        p.Hole(0, 0, RDiffuser);
        p.Hole(0, 0, 4.25);
        P.Add(p);
        P.Add(PlatesTemplate());

        p = new Piece("Aro separador", 5 * 3 * (Plates - 1) + 6, "5 aros de 3 mm por separador de 15 mm");
        p.Hole(0, 0, 7);
        p.Hole(0, 0, 1.65);
        P.Add(p);

        double xf0 = 35, yf = 10;
        p = new Piece("Base del ventilador");
        p.Cut(Rect(0, 0, 140, 110));
        p.Cut(Rect(xf0 + 35 - 12, yf, 24, t));
        foreach (double u in new[] { 15.0, 55 }) p.Cut(Rect(xf0 + u - t / 2, yf + t + 45 - 10, t, 20));
        p.Mark(Closed(Rect(xf0 + 35 - 13.25, yf + t + 20, 26.5, 48.5)));
        p.Txt(70, 100, "pila 9 V entre las escuadras (velcro)", 6);
        P.Add(p);

        p = new Piece("Frente del ventilador");
        var fp = Tramo((0, 0), (70, 0), [(35, 24)], t);
        fp.AddRange([(70, 0), (70, TowerH), (0, TowerH)]);
        p.Cut(fp);
        p.Add(MotorProfile(35, TowerH - 25));
        foreach (double u in new[] { 15.0, 55 })
            foreach (double v in new[] { 40.0, 100 }) p.Cut(Rect(u - t / 2, v - 7.5, t, 15));
        p.Txt(35, 70, "FRENTE", 8);
        P.Add(p);

        foreach (var (k, name) in new[] { (0, "Escuadra del ventilador"), (1, "Escuadra con interruptor") })
        {
            p = new Piece(name);
            var sp = Tramo((0, 0), (80, 0), [(45, 20)], t);
            sp.Add((80, 0));
            sp.AddRange(Tramo((0, 140), (0, 0), [(40, 15), (100, 15)], t));
            p.Cut(sp);
            if (k == 1) p.Cut(Rect(25 - SwitchW / 2, 40 - SwitchH / 2, SwitchW, SwitchH));
            P.Add(p);
        }

        p = new Piece("Probeta de ajuste");
        p.Cut(Rect(0, 0, 80, 22));
        double[] widths = [2.8, 2.9, 3.0, 3.1, 3.2];
        for (int i = 0; i < widths.Length; i++)
        {
            p.Cut(Rect(8 + 15 * i - widths[i] / 2, 8, widths[i], 14));
            p.Txt(8 + 15 * i, 4, widths[i].ToString("0.0", CultureInfo.InvariantCulture), 5);
        }

        P.Add(p);
        return P;
    }

    // ============ ALTURAS (alturas() de mecanica.py; z = 0 en la cara de arriba de la base) ============
    public static Dictionary<string, double> Heights(double eBase, double eDisc)
    {
        var z = new Dictionary<string, double>();
        z["tubo"] = LTube - eBase;
        z["tapon"] = z["tubo"] + ECap;
        z["disco_abajo"] = z["tapon"] + 2 * Nut;
        z["disco"] = z["disco_abajo"] + eDisc;
        z["spinner"] = z["disco"] + Washer + Nut;
        z["iman"] = z["spinner"] - MagnetL;
        z["hall"] = z["disco"] + E49;
        z["gap"] = z["iman"] - z["hall"];
        z["pincho"] = z["spinner"] + ESpin + DSkewer / 2;
        z["difusor"] = z["spinner"] + ESpin + 2 * Nut;
        z["ldr"] = z["difusor"] + 3;
        z["cupula"] = z["difusor"] + 3 + DCup / 2;
        z["falda"] = z["disco_abajo"] - ConeH;
        z["tornillo"] = ECap + (z["ldr"] - z["tapon"]);
        return z;
    }

    /// <summary>
    /// El SS49E de la biblioteca (<c>Datos\SS49E.glb</c>, sensores\SS49E.glb de dist\biblioteca) en el marco de la pieza del 49E: el
    /// centro del cuerpo en el origen y la cara marcada (el +z del GLB) hacia −Y, así el eje sensible de la pieza (+Y) sale por detrás.
    /// </summary>
    internal static PartMesh Ss49e() => MechanicsImport.FromGlb(Geometry.GlbReader.Read(System.IO.Path.Combine(AppContext.BaseDirectory, "Datos", "SS49E.glb")))
        .Transformed(System.Numerics.Matrix4x4.CreateTranslation(0, -1.5f, 0) * System.Numerics.Matrix4x4.CreateRotationX(MathF.PI / 2));

    public static Assembly Mdf() => Build(cardboard: false);

    public static Assembly Cardboard() => Build(cardboard: true);

    private static Assembly Build(bool cardboard)
    {
        var m = new MechanicsModel { Kerf = Kerf };
        double t = cardboard ? TCar : TMdf, eBase = cardboard ? 2 * TCar : TMdf, eDisc = cardboard ? 2 * TCar : TMdf;
        var z = Heights(eBase, eDisc);
        string sheetMat = cardboard ? "carton-corrugado-c" : "mdf";
        var process = cardboard ? Mechanics.Process.HandCut : Mechanics.Process.Laser;
        double xm = 35, ym = 17 + W / 2, x0 = XMast + 35;
        int n = 0;
        string Id() => $"P{++n}";

        // Láminas: cada pieza de mecanica.py con su Pose (y hacia arriba; el plano xy de la base queda en x, −z del mundo).
        var poses = new Dictionary<string, Pose>();
        Vec3 X = Vec3.UnitX, Y = Vec3.UnitY;
        Pose Flat(double x, double y, double h) => MechanicsMesh.PoseOf(x, h, -y, (X, -90));
        double tableY = -eBase;
        int loose = 0;
        // Lo que no va armado (plantillas, ventilador portátil, piezas dobladas de cartón) queda plano detrás de la estación, en filas.
        Pose Loose() => Flat(-60 + 270 * (loose % 3), 300 + 260 * (loose++ / 3), tableY);
        poses["Base"] = Flat(0, 0, -t);
        poses["Muro largo"] = MechanicsMesh.PoseOf(x0, 0, -17 - t);
        poses["Muro largo 1"] = MechanicsMesh.PoseOf(x0, 0, -17 - t);
        poses["Muro largo 2"] = MechanicsMesh.PoseOf(x0, 0, -17 - W);
        poses["Frontón A"] = MechanicsMesh.PoseOf(x0, 0, cardboard ? -17 - t : -17, (Y, 90));
        poses["Frontón B"] = MechanicsMesh.PoseOf(x0 + L - t, 0, cardboard ? -17 - t : -17, (Y, 90));
        double ridgeZ = -(17 + W / 2), sin = Math.Sin(Slope * Math.PI / 180);
        poses["Techo"] = MechanicsMesh.PoseOf(x0 - EaveG, H + t / Cos * 0 - EaveL * sin, -17 + EaveL * Cos, (X, -60));
        poses["Techo 1"] = poses["Techo"];
        // Su espesor va hacia dentro (giro de +60°): se corre T hacia fuera para apoyarse como el techo 1 y no meterse 3 mm en el muro y los frontones (lo encontró C4.4).
        poses["Techo 2"] = MechanicsMesh.PoseOf(x0 - EaveG, H - EaveL * sin + t * Cos, -17 - W - EaveL * Cos - t * sin, (X, 60), (X, 0));
        poses["Disco del KY-024"] = Flat(xm, ym, z["disco_abajo"]);
        poses["Base del difusor"] = Flat(xm, ym, z["difusor"]);
        _ = ridgeZ;

        var sheets = (cardboard ? CardboardPieces() : MdfPieces()).ToList();
        if (!cardboard)
        {
            var cone = Cone();
            sheets.Add(cone);
        }

        var ids = new Dictionary<string, string>();
        foreach (var piece in sheets)
        {
            bool paper = piece.Name.StartsWith("Faldón", StringComparison.Ordinal) || piece.Name.StartsWith("Tira", StringComparison.Ordinal);
            string id = Id();
            ids[piece.Name] = id;
            var pose = poses.TryGetValue(piece.Name, out var ps) ? ps : Loose();
            m.Parts.Add(new MechPart(id, piece.Name, PartKind.Sheet, pose)
            {
                Quantity = piece.Qty,
                Group = Group(piece.Name),
                MaterialId = paper ? "cartulina" : sheetMat,
                Process = paper ? Mechanics.Process.HandCut : process,
                Thickness = "T",
                NominalThickness = paper ? 0.3 : t,
                Profile = piece.Profile(cardboard ? Layer.Reference : Layer.Engrave),
                Notes = piece.Note,
            });
        }

        // Copias en el 3D: los 7 anillos (4 del zócalo y 3 del collarín), las 3 escuadras y, en cartón, el segundo muro y el segundo techo.
        void Copies(string name, Pose first, params Pose[] more)
        {
            int k = m.Parts.FindIndex(p => p.Name == name);
            m.Parts[k] = m.Parts[k] with { Pose = first, Copies = more };
        }

        var rings = Enumerable.Range(0, RingsSocket).Select(k => Flat(xm, ym, k * t)).Concat(Enumerable.Range(1, 3).Select(k => Flat(xm, ym, ZTopPlate - k * t))).ToList();
        Copies("Anillo del mástil", rings[0], [.. rings.Skip(1)]);
        var escs = new List<Pose>();
        foreach (double ang in EscAngles)
        {
            double ex = Math.Round(Math.Cos(ang * Math.PI / 180), 9), ey = Math.Round(Math.Sin(ang * Math.PI / 180), 9), r = DMast / 2;
            // En el plano que pasa por el eje del tubo: se corre medio espesor a un lado.
            escs.Add(MechanicsMesh.PoseOf(xm + ex * r - ey * t / 2, 0, -(ym + ey * r) - ex * t / 2, (Y, ang)));
        }

        Copies("Escuadra del mástil", escs[0], [.. escs.Skip(1)]);
        if (cardboard)
        {
            Copies("Muro largo", poses["Muro largo 1"], poses["Muro largo 2"]);
            Copies("Techo", poses["Techo 1"], poses["Techo 2"]);
        }

        string esc = ids["Escuadra del mástil"];

        // Mástil, punta, rotor y abrigo (perfiles y comerciales).
        string mast = Id();
        m.Parts.Add(new MechPart(mast, "Mástil", PartKind.Stock, MechanicsMesh.PoseOf(xm, -eBase, -ym))
        { Group = "Mástil", DefinitionId = "tubo-pvc-1/2-rde13.5", MaterialId = "pvc-presion", Process = Mechanics.Process.Saw, Section = new StockSection(SectionShape.Tube, 21.34, 1.58), Length = LTube, Notes = "hueco Ø10 a 30 mm sobre la base y Ø8 a 24 mm del extremo de arriba" });
        m.Parts.Add(new MechPart(Id(), "Tapón PVC ½\"", PartKind.Stock, MechanicsMesh.PoseOf(xm, z["tubo"] - 16, -ym))
        { Group = "Mástil", MaterialId = "pvc-presion", Process = Mechanics.Process.Bought, Section = new StockSection(SectionShape.Tube, 26.7, 2.7), Length = 16 + ECap, Notes = "agujero Ø8,5 en el centro" });
        string bolt = Id();
        m.Parts.Add(new MechPart(bolt, "Tornillo M8 × 60", PartKind.Commercial, MechanicsMesh.PoseOf(xm, z["tubo"], -ym, (X, 180)))
        { Group = "Punta", DefinitionId = "DIN933-M8x60", Notes = "rosca completa, con una cara plana limada para los hilos de la LDR" });
        double[] nutAt = [z["tapon"], z["tapon"] + Nut, z["disco"] + Washer, z["spinner"] + ESpin, z["spinner"] + ESpin + Nut];
        for (int k = 0; k < nutAt.Length; k++)
            m.Parts.Add(new MechPart(Id(), $"Tuerca M8 {k + 1}", PartKind.Commercial, MechanicsMesh.PoseOf(xm, nutAt[k], -ym)) { Group = "Punta", DefinitionId = "DIN934-M8" });
        m.Parts.Add(new MechPart(Id(), "Arandela M8", PartKind.Commercial, MechanicsMesh.PoseOf(xm, z["disco"], -ym)) { Group = "Punta", DefinitionId = "DIN125-M8", Quantity = 2, Notes = "una de repuesto (sube la luz 1,6 mm)" });
        string bearing = Id();
        m.Parts.Add(new MechPart(bearing, "Rodamiento del spinner", PartKind.Commercial, MechanicsMesh.PoseOf(xm, z["spinner"], -ym)) { Group = "Rotor", DefinitionId = "608-2Z", Notes = "el del fidget spinner de 3 brazos" });
        string spinner = Id();
        m.Parts.Add(new MechPart(spinner, "Fidget spinner (brazos)", PartKind.Sheet, Flat(xm, ym, z["spinner"]))
        {
            Group = "Rotor", Process = Mechanics.Process.Bought, Thickness = "T", NominalThickness = ESpin, Notes = "de 3 brazos, con el 608 en el centro",
            Profile = new SheetProfile { Circles = [new ProfileCircle(Layer.Cut, 0, 0, 37), new ProfileCircle(Layer.Cut, 0, 0, 11)] },
        });
        string skewer = "";
        for (int k = 0; k < 3; k++)
        {
            double ang = 90 + 120 * k, ex = Math.Cos(ang * Math.PI / 180), ey = Math.Sin(ang * Math.PI / 180);
            m.Parts.Add(new MechPart(Id(), $"Imán {k + 1}", PartKind.Commercial, MechanicsMesh.PoseOf(xm + ex * RMagnet, z["iman"], -(ym + ey * RMagnet))) { Group = "Rotor", DefinitionId = "S-05-03-N", Notes = "polo norte hacia abajo" });
            string sid = Id();
            if (k == 0) skewer = sid;
            // Arranca a r = 9, fuera de la tuerca de encima del spinner (C4.4: desde el eje atravesaba el tornillo, la tuerca y los otros dos pinchos).
            m.Parts.Add(new MechPart(sid, $"Pincho del rotor {k + 1}", PartKind.Stock, MechanicsMesh.PoseOf(xm + ex * SkewerStart, z["pincho"], -(ym + ey * SkewerStart), (Vec3.UnitZ, -90), (Y, ang)))
            { Group = "Rotor", DefinitionId = "pincho-3", MaterialId = "bambu-pincho", Process = Mechanics.Process.Saw, Section = new StockSection(SectionShape.Rod, DSkewer), Length = 85, Notes = "cazoleta (media pelota Ø40) con el centro a r = 70" });
        }

        for (int k = 0; k < 3; k++)
        {
            double ang = 90 + 120 * k, ex = Math.Cos(ang * Math.PI / 180), ey = Math.Sin(ang * Math.PI / 180);
            m.Parts.Add(new MechPart(Id(), $"Pincho del abrigo {k + 1}", PartKind.Stock, MechanicsMesh.PoseOf(xm + ex * RPlateSkewer, ZTopPlate - (Plates - 1) * PlateGap - 10, -(ym + ey * RPlateSkewer)))
            { Group = "Abrigo", DefinitionId = "pincho-3", MaterialId = "bambu-pincho", Process = Mechanics.Process.Saw, Section = new StockSection(SectionShape.Rod, DSkewer), Length = 110 });
        }

        for (int k = 0; k < Plates; k++)
            m.Parts.Add(new MechPart(Id(), $"Plato {k + 1}", PartKind.Sheet, Flat(xm, ym, ZTopPlate - k * PlateGap))
            {
                Group = "Abrigo", Process = Mechanics.Process.Bought, Thickness = "T", NominalThickness = 1, Notes = k == 0 ? "plato desechable de 23 cm, boca abajo; solo el hueco del mástil" : "plato desechable de 23 cm, boca abajo; hueco Ø100",
                // Con los 3 agujeros de los pinchos del abrigo, que los atraviesan (C4.4).
                Profile = new SheetProfile { Circles = [new ProfileCircle(Layer.Cut, 0, 0, DPlate / 2), new ProfileCircle(Layer.Cut, 0, 0, k == 0 ? DMast / 2 : RPlateHole), .. PlateSkewerHoles()] },
            });

        // La cúpula del difusor (media pelota de ping-pong de Ø40, 0,4 mm de pared) apoyada en su base, sobre la LDR: con ella, un
        // tornillo más largo que el M8 × 60 se ve en las interferencias (C4.4).
        string dome = Id();
        string domeFile = $"mecanica/{dome}.stl";
        m.Meshes[domeFile] = Dome(DCup / 2, 0.4);
        m.Parts.Add(new MechPart(dome, "Cúpula del difusor", PartKind.Imported, MechanicsMesh.PoseOf(xm, z["difusor"] + eDisc, -ym))
        { Group = "Punta", Process = Mechanics.Process.Bought, MeshFile = domeFile, Notes = "media pelota de ping-pong de Ø40, boca abajo sobre la LDR" });

        // El 49E del KY-024 en la ranura del disco (r = 25 a 0°), con la cara marcada arriba y su eje sensible (+Y) hacia abajo, como el
        // campo que sale del norte de los imanes que pasan 3,6 mm por encima: es KY1 por fuera (F5), así el anemómetro sale de la física.
        // Su malla es el SS49E (TO-92S) de la biblioteca, con el centro del cuerpo en el punto del sensor.
        string hall = Id();
        string hallFile = $"mecanica/{hall}.stl";
        m.Meshes[hallFile] = Ss49e();
        m.Parts.Add(new MechPart(hall, "49E del KY-024", PartKind.Imported, MechanicsMesh.PoseOf(xm + RMagnet, z["hall"], -ym, (X, 180)))
        { Group = Group("Disco del KY-024"), Process = Mechanics.Process.Bought, MeshFile = hallFile, Device = "KY1", Notes = "sensor Hall lineal SS49E del módulo KY-024, patas por la ranura" });

        // Cargas: viento de 150 km/h del ventilador sobre lo que gira y la punta (el fondo de escala del anemómetro) y 40 km/h sobre la estación entera.
        double cupArea = Math.PI * DCup * DCup / 4, coneArea = (2 * RDisc + 2 * ConeR2) / 2 * ConeH + 2 * RDisc * eDisc, domeArea = Math.PI * DCup * DCup / 8;
        double domeY = z["difusor"] + 3 + 4 * (DCup / 2) / (3 * Math.PI);
        void Wind(string id, string name, double v, double area, double cd, double y, string? part, double x = 0) =>
            m.Loads.Add(new MechLoad(id, LoadKind.Wind, v) { Name = name, Area = Math.Round(area, 1), Cd = cd, Point = new Geometry.Vector3((float)x, (float)y, 0), Direction = new Geometry.Vector3(1, 0, 0), PartId = part });
        Wind("V1", "150 km/h en las 3 cazoletas (cóncava 1,4 + convexa 0,4 + de canto 0,4)", WindFan, cupArea, 2.2, z["pincho"], skewer);
        Wind("V2", "150 km/h en el disco y el faldón", WindFan, coneArea, 1.2, z["disco_abajo"], ids["Disco del KY-024"]);
        Wind("V3", "150 km/h en el difusor", WindFan, domeArea, 1.2, domeY, ids["Base del difusor"]);
        Wind("V4", "150 km/h de frente en una cazoleta (cóncava)", WindFan, cupArea, 1.4, z["pincho"], skewer, RCup);
        Wind("E1", "40 km/h en las cazoletas", WindOutdoor, cupArea, 2.2, z["pincho"], skewer);
        Wind("E2", "40 km/h en el disco y el faldón", WindOutdoor, coneArea, 1.2, z["disco_abajo"], ids["Disco del KY-024"]);
        Wind("E3", "40 km/h en el difusor", WindOutdoor, domeArea, 1.2, domeY, ids["Base del difusor"]);
        double plateTop = ZTopPlate, plateBottom = ZTopPlate - (Plates - 1) * PlateGap - PlateDrop;
        Wind("E4", "40 km/h en el abrigo de platos", WindOutdoor, DPlate * (plateTop - plateBottom), 1.2, (plateTop + plateBottom) / 2, null);
        Wind("E5", "40 km/h en el tubo", WindOutdoor, DMast * (z["tubo"] - EscH), 1.2, (z["tubo"] + EscH) / 2, mast);

        // Comprobaciones de nivel 1.
        double lever = EscH + eBase / 2;
        Dictionary<string, Expr> Pm(params (string K, Expr V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
        m.Checks.Add(new StressCheck("C1", CheckModel.Cantilever, "Mástil a flexión en el zócalo, 150 km/h en el rotor")
        { PartId = mast, Loads = ["V1", "V2", "V3"], Params = Pm(("x0", EscH), ("lever", Math.Round(lever, 3))), Note = "Empotrado en la punta de las escuadras (60 mm); la flecha se informa: un mástil se mece, no es una repisa." });
        m.Checks.Add(new StressCheck("C2", CheckModel.Cantilever, "Mástil a flexión en el zócalo, 40 km/h en toda la estación")
        { PartId = mast, Loads = ["E1", "E2", "E3", "E4", "E5"], Params = Pm(("x0", EscH), ("lever", Math.Round(lever, 3))), Note = "Platos con su área de frente completa (conservador)." });
        m.Checks.Add(new StressCheck("C3", CheckModel.Cantilever, "Tornillo M8 a flexión sobre el tapón, 150 km/h")
        { PartId = bolt, Loads = ["V1", "V2", "V3"], Params = Pm(("x0", Math.Round(z["tapon"], 3))), Note = "Sección de As (36,6 mm²); el disco y el faldón empujan a la altura del disco." });
        m.Checks.Add(new StressCheck("C4", CheckModel.EdgeCrush, "Zócalo: escuadra contra el tubo")
        { PartId = esc, From = "C1", Reaction = "top", Params = Pm(("length", Expr.Parse($"{EscH}-{RingsSocket}*T")), ("layers", 1)), Note = "canto de la escuadra a lo largo del tubo, con el viento en su dirección" });
        m.Checks.Add(new StressCheck("C5", CheckModel.EdgeCrush, "Base: aplastamiento del agujero del mástil")
        { PartId = ids["Base"], From = "C1", Reaction = "bottom", Params = Pm(("length", DMast), ("layers", cardboard ? 2 : 1)), Note = "canto del agujero de Ø21,3" });
        m.Checks.Add(new StressCheck("C6", CheckModel.Bearing, "Rodamiento 608 a la velocidad de 150 km/h")
        { PartId = bearing, Loads = ["V1"], Params = Pm(("radius", RCup / 1000), ("k", 2.5), ("axial", 0.6)), Note = "K = 2,5 y r = 70 mm (CALCULOS.md §6.2)" });
        m.Checks.Add(new StressCheck("C7", CheckModel.Cantilever, "Pincho del rotor a flexión, cazoleta de frente a 150 km/h")
        { PartId = skewer, Loads = ["V4"], Params = Pm(("axis", Expr.Parse("x")), ("x0", 37)), Note = "Voladizo desde la punta del brazo del spinner (r = 37) hasta la cazoleta (r = 70)." });
        m.Checks.Add(new StressCheck("C8", CheckModel.Axial, "Pincho del rotor a tracción por el giro a 150 km/h")
        { PartId = skewer, From = "C6", Params = Pm(("mass", 1.4), ("radius", RCup)), Note = "media pelota de ping-pong de 2,7 g" });

        // Uniones de pestaña y ranura del MDF (el cartón va pegado).
        if (!cardboard)
        {
            void Slot(string id, string slot, string tab, string name) =>
                m.Joints.Add(new MechJoint(id, JointKind.Slot, [ids[slot], ids[tab]]) { Name = name, Params = new Dictionary<string, Expr> { ["width"] = Expr.Parse("T") } });
            Slot("J1", "Base", "Muro largo 1", "Pestañas del muro largo 1 en la base");
            Slot("J2", "Base", "Muro largo 2", "Pestañas del muro largo 2 en la base");
            Slot("J3", "Base", "Frontón A", "Pestañas del frontón A en la base");
            Slot("J4", "Base", "Frontón B", "Pestañas del frontón B en la base");
            Slot("J5", "Techo 1", "Frontón A", "Pestaña del frontón A en el techo 1");
            Slot("J6", "Techo 2", "Frontón B", "Pestaña del frontón B en el techo 2");
            Slot("J7", "Base", "Escuadra del mástil", "Escuadras del mástil en la base");
            Slot("J8", "Muro largo 1", "Frontón A", "Dedos de la esquina muro 1 – frontón A");
            Slot("J9", "Frontón A", "Muro largo 1", "Dedos de la esquina frontón A – muro 1");
            Slot("J10", "Base del ventilador", "Frente del ventilador", "Frente del ventilador en su base");
            Slot("J11", "Base del ventilador", "Escuadra del ventilador", "Escuadras del ventilador en la base");
            Slot("J12", "Frente del ventilador", "Escuadra con interruptor", "Escuadras en el frente del ventilador");
        }

        // Ensamblaje (C4): la caseta en la mesa, el mástil encajado (o pegado) en la base, la punta atornillada al tapón, el abrigo
        // atado al mástil y el rotor en su 608, el único grado de libertad. El ventilador y las plantillas quedan donde están.
        var up = new Geometry.Vector3(0, 1, 0);
        string cap = m.Parts.First(p => p.Name.StartsWith("Tapón", StringComparison.Ordinal)).Id;
        if (cardboard) m.Joints.Add(new MechJoint("J7", JointKind.Glued, [ids["Base"], esc]) { Name = "Escuadras del mástil pegadas a la base" });
        m.Joints.Add(new MechJoint("J13", JointKind.Bolted, [cap, bolt], ["DIN933-M8x60", "DIN934-M8"], up) { Name = "Tornillo M8 en el tapón" });
        m.Joints.Add(new MechJoint("J14", JointKind.Bearing, [bearing, bolt], ["608-2Z"], up) { Name = "Rotor en el 608" });
        m.Joints.Add(new MechJoint("J15", JointKind.Glued, [m.Parts.First(p => p.Name == "Plato 1").Id, mast]) { Name = "Abrigo atado al mástil" });
        m.Mates.Add(new Mate("R1", MateKind.Fixed, MateRef.AxisY(ids["Base"])) { Name = "Base en la mesa" });
        foreach (string g in new[] { "Ventilador", "Plantillas" })
            if (m.Parts.FirstOrDefault(p => p.Group == g) is { } first) m.Mates.Add(new Mate($"R{m.Mates.Count + 1}", MateKind.Fixed, MateRef.AxisY(first.Id)) { Name = g + " sobre la mesa" });
        m.Mates.AddRange(MateProposals.FromJoints(m));
        // 150 km/h = 113,7 imanes por segundo con 3 imanes: 2274 rpm; con el KY-024 del circuito (KY1), su estímulo manda.
        m.MotionStudies.Add(new MotionStudy("E1", "Rotor con el viento del KY-024")
        {
            Motors = [new Motor("MT1", MotorKind.Rotary, MateRef.AxisY(bearing)) { Sensor = "KY1", PulsesPerTurn = 3, Speed = 2274 }],
            Duration = 0.1,
            Steps = 120,
            Plot = new MotionPlot(PlotKind.Turn, MateRef.AxisY(bearing)) { Name = "Giro del rotor" },
        });

        // Vista explosionada automática (C4.5), por el eje de cada unión, con la separación por defecto (ExplodedView.Spacing).
        var boxes = ExplodedView.Boxes(m, MechanicsLibraryTests.Commercials());
        m.Explode.AddRange(ExplodedView.Auto(m, ExplodedView.Centers(boxes), boxes: boxes));

        var a = new Assembly { Mechanics = m };
        a.Circuit.Name = cardboard ? "Estación meteorológica: mecánica de cartón" : "Estación meteorológica: mecánica en MDF";
        return a;
    }

    /// <summary>Casquete semiesférico hueco (radio exterior r, pared e) con la boca en y = 0 y el polo arriba: malla estanca de vértices compartidos.</summary>
    internal static PartMesh Dome(double r, double wall, int segments = 36, int rings = 9)
    {
        var pos = new List<float>();
        var tris = new List<uint>();
        // Anillo k de 0 (boca) a rings (polo) en cada capa; el polo es un vértice.
        uint Ring(double radius)
        {
            uint first = (uint)(pos.Count / 3);
            for (int k = 0; k < rings; k++)
            {
                double lat = Math.PI / 2 * k / rings;
                for (int s = 0; s < segments; s++)
                {
                    double lon = 2 * Math.PI * s / segments;
                    pos.AddRange([(float)(radius * Math.Cos(lat) * Math.Cos(lon)), (float)(radius * Math.Sin(lat)), (float)(radius * Math.Cos(lat) * Math.Sin(lon))]);
                }
            }
            pos.AddRange([0f, (float)radius, 0f]);
            return first;
        }
        uint outer = Ring(r), inner = Ring(r - wall);
        uint pole = (uint)(rings * segments);
        void Quad(uint a, uint b, uint c, uint d, bool flip)
        {
            if (flip) tris.AddRange([a, c, b, a, d, c]);
            else tris.AddRange([a, b, c, a, c, d]);
        }
        for (int k = 0; k < rings; k++)
            for (int s = 0; s < segments; s++)
            {
                uint s1 = (uint)((s + 1) % segments);
                uint a = (uint)(k * segments + s), b = (uint)(k * segments + s1);
                if (k == rings - 1)
                {
                    // Triángulos al polo.
                    tris.AddRange([outer + a, outer + pole, outer + b]);
                    tris.AddRange([inner + a, inner + b, inner + pole]);
                    continue;
                }
                uint c = (uint)((k + 1) * segments + s1), d = (uint)((k + 1) * segments + s);
                Quad(outer + a, outer + d, outer + c, outer + b, false);
                Quad(inner + a, inner + d, inner + c, inner + b, true);
            }
        // La boca: el anillo entre la capa de fuera y la de dentro.
        for (int s = 0; s < segments; s++)
        {
            uint a = (uint)s, b = (uint)((s + 1) % segments);
            Quad(outer + a, outer + b, inner + b, inner + a, false);
        }
        return new PartMesh([.. pos], [.. tris]);
    }

    /// <summary>Donde empiezan los pinchos del rotor (mm del eje).</summary>
    private const double SkewerStart = 9;

    private static IEnumerable<ProfileCircle> PlateSkewerHoles() => Enumerable.Range(0, 3).Select(k =>
    {
        double ang = (90 + 120 * k) * Math.PI / 180;
        return new ProfileCircle(Layer.Cut, Math.Round(Math.Cos(ang) * RPlateSkewer, 9), Math.Round(Math.Sin(ang) * RPlateSkewer, 9), DSkewer / 2);
    });

    private static string Group(string name) => name switch
    {
        _ when name.StartsWith("Base del ventilador", StringComparison.Ordinal) || name.Contains("ventilador", StringComparison.Ordinal) || name.Contains("torre", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Pie", StringComparison.Ordinal) || name.Contains("interruptor", StringComparison.Ordinal) => "Ventilador",
        _ when name.StartsWith("Muro", StringComparison.Ordinal) || name.StartsWith("Frontón", StringComparison.Ordinal) || name.StartsWith("Techo", StringComparison.Ordinal) || name.StartsWith("Cumbrera", StringComparison.Ordinal) || name == "Base" => "Caseta",
        _ when name.StartsWith("Anillo", StringComparison.Ordinal) || name.StartsWith("Escuadra del mástil", StringComparison.Ordinal) => "Mástil",
        _ when name.Contains("KY-024", StringComparison.Ordinal) || name.Contains("difusor", StringComparison.Ordinal) => "Punta",
        _ when name.Contains("platos", StringComparison.Ordinal) || name.StartsWith("Tira", StringComparison.Ordinal) || name.StartsWith("Aro", StringComparison.Ordinal) => "Abrigo",
        _ => "Plantillas",
    };
}
