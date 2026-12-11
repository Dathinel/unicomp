// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;

namespace Unicomp.Core.Fabrication;

/// <summary>
/// PDF 1.4 escrito a mano (diseno-mecanica.md §6): catálogo, páginas, un flujo de contenido por página con m l c re S f w d RG rg
/// y W n (recorte), Helvetica base-14 con WinAnsiEncoding (tildes y ñ) y xref con desplazamientos exactos. Las coordenadas de la API
/// están en mm con el origen abajo a la izquierda; el PDF las guarda en puntos (1 mm = 72/25,4 pt), así que la escala es 1:1 exacta.
/// </summary>
public sealed class PdfWriter
{
    public const double PointsPerMm = 72 / 25.4;

    private readonly List<(double W, double H, StringBuilder Content)> _pages = [];
    private StringBuilder? _c;

    /// <summary>Empieza una página de ancho × alto mm.</summary>
    public PdfWriter Page(double widthMm, double heightMm)
    {
        _c = new StringBuilder();
        _pages.Add((widthMm, heightMm, _c));
        return this;
    }

    private StringBuilder C => _c ?? throw new InvalidOperationException("Primero una página.");

    public PdfWriter Stroke(double r, double g, double b, double widthMm, double[]? dashMm = null)
    {
        C.Append(N(r)).Append(' ').Append(N(g)).Append(' ').Append(N(b)).Append(" RG ").Append(N(widthMm * PointsPerMm)).Append(" w ");
        C.Append('[').Append(string.Join(' ', (dashMm ?? []).Select(d => N(d * PointsPerMm)))).Append("] 0 d\n");
        return this;
    }

    public PdfWriter Fill(double r, double g, double b)
    {
        C.Append(N(r)).Append(' ').Append(N(g)).Append(' ').Append(N(b)).Append(" rg\n");
        return this;
    }

    public PdfWriter Line(double x0, double y0, double x1, double y1)
    {
        C.Append(P(x0, y0)).Append(" m ").Append(P(x1, y1)).Append(" l S\n");
        return this;
    }

    public PdfWriter Rect(double x, double y, double w, double h, bool fill)
    {
        C.Append(P(x, y)).Append(' ').Append(N(w * PointsPerMm)).Append(' ').Append(N(h * PointsPerMm)).Append(fill ? " re f\n" : " re S\n");
        return this;
    }

    /// <summary>Recorta lo que sigue al rectángulo (hasta <see cref="Restore"/>).</summary>
    public PdfWriter Clip(double x, double y, double w, double h)
    {
        C.Append("q ").Append(P(x, y)).Append(' ').Append(N(w * PointsPerMm)).Append(' ').Append(N(h * PointsPerMm)).Append(" re W n\n");
        return this;
    }

    public PdfWriter Restore()
    {
        C.Append("Q\n");
        return this;
    }

    /// <summary>Polilínea con arcos como curvas de Bézier (≤ 90° cada una, k = 4/3·tan(θ/4); 0,5523 en el cuarto de vuelta).</summary>
    public PdfWriter Path(Polyline p, Pt offset, bool fill)
    {
        ArgumentNullException.ThrowIfNull(p);
        var v0 = p.Vertices[0];
        C.Append(P(v0.X + offset.X, v0.Y + offset.Y)).Append(" m");
        for (int i = 0; i < p.SegmentCount; i++)
        {
            var (a, b) = p.Segment(i);
            if (a.Bulge == 0)
            {
                C.Append(' ').Append(P(b.X + offset.X, b.Y + offset.Y)).Append(" l");
                continue;
            }

            var (c, r) = Geometry2D.Arc(a.P, b.P, a.Bulge);
            double start = Math.Atan2(a.Y - c.Y, a.X - c.X), sweep = Geometry2D.Sweep(a.Bulge);
            int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
            double step = sweep / n, k = 4.0 / 3 * Math.Tan(step / 4);
            for (int j = 0; j < n; j++)
            {
                double t0 = start + j * step, t1 = t0 + step;
                Pt p0 = new(c.X + r * Math.Cos(t0), c.Y + r * Math.Sin(t0)), p3 = new(c.X + r * Math.Cos(t1), c.Y + r * Math.Sin(t1));
                Pt p1 = p0 + new Pt(-Math.Sin(t0), Math.Cos(t0)) * (k * r), p2 = p3 - new Pt(-Math.Sin(t1), Math.Cos(t1)) * (k * r);
                C.Append(' ').Append(P(p1.X + offset.X, p1.Y + offset.Y)).Append(' ').Append(P(p2.X + offset.X, p2.Y + offset.Y))
                 .Append(' ').Append(P(p3.X + offset.X, p3.Y + offset.Y)).Append(" c");
            }
        }

        C.Append(fill ? (p.Closed ? " h f\n" : " f\n") : (p.Closed ? " h S\n" : " S\n"));
        return this;
    }

    public PdfWriter Circle(double cx, double cy, double r) =>
        Path(new Polyline(Layer.Cut, [new Vertex(cx + r, cy, 1), new Vertex(cx - r, cy, 1)], true), default, false);

    /// <summary>Texto en Helvetica de <paramref name="sizeMm"/> mm de cuerpo; anchor 0 izquierda, 0,5 centro, 1 derecha; centrado en vertical si middle.</summary>
    public PdfWriter Text(double x, double y, double sizeMm, string text, double anchor = 0, double angleDegrees = 0, bool bold = false, bool middle = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        double size = sizeMm * PointsPerMm;
        double width = Width(text) * size, dx = -anchor * width, dy = middle ? -0.35 * size : 0;
        double a = angleDegrees * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
        double tx = x * PointsPerMm + dx * cos - dy * sin, ty = y * PointsPerMm + dx * sin + dy * cos;
        C.Append("BT /").Append(bold ? "F2 " : "F1 ").Append(N(size)).Append(" Tf ")
         .Append(N(cos)).Append(' ').Append(N(sin)).Append(' ').Append(N(-sin)).Append(' ').Append(N(cos)).Append(' ').Append(N(tx)).Append(' ').Append(N(ty))
         .Append(" Tm (").Append(Escape(text)).Append(") Tj ET\n");
        return this;
    }

    /// <summary>Ancho del texto en Helvetica en unidades del cuerpo (1 = alto de letra).</summary>
    public static double Width(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        double w = 0;
        foreach (char c in text) w += Glyph(c);
        return w / 1000;
    }

    public byte[] ToBytes()
    {
        // Objetos: 1 catálogo, 2 páginas, 3 Helvetica, 4 Helvetica-Bold, y por página su objeto y su contenido.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [" + string.Join(' ', _pages.Select((_, i) => $"{5 + 2 * i} 0 R")) + "] /Count " + _pages.Count.ToString(CultureInfo.InvariantCulture) + " >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        };
        foreach (var (w, h, content) in _pages)
        {
            int self = objects.Count + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(w * PointsPerMm)} {N(h * PointsPerMm)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {self + 1} 0 R >>");
            byte[] body = Latin(content.ToString());
            objects.Add($"<< /Length {body.Length.ToString(CultureInfo.InvariantCulture)} >>\nstream\n{content}endstream");
        }

        using var ms = new MemoryStream();
        void Put(string s) => ms.Write(Latin(s));
        Put("%PDF-1.4\n%âãÏÓ\n");
        var offsets = new long[objects.Count];
        for (int i = 0; i < objects.Count; i++)
        {
            offsets[i] = ms.Position;
            Put($"{(i + 1).ToString(CultureInfo.InvariantCulture)} 0 obj\n{objects[i]}\nendobj\n");
        }

        long xref = ms.Position;
        var sb = new StringBuilder();
        sb.Append("xref\n0 ").Append((objects.Count + 1).ToString(CultureInfo.InvariantCulture)).Append("\n0000000000 65535 f \n");
        foreach (long o in offsets) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append((objects.Count + 1).ToString(CultureInfo.InvariantCulture)).Append(" /Root 1 0 R >>\nstartxref\n")
          .Append(xref.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");
        Put(sb.ToString());
        return ms.ToArray();
    }

    private static string P(double xMm, double yMm) => N(xMm * PointsPerMm) + " " + N(yMm * PointsPerMm);

    private static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Cada carácter ya es su byte de WinAnsi (ver <see cref="WinAnsi"/>): se escribe tal cual.</summary>
    private static byte[] Latin(string s)
    {
        var b = new byte[s.Length];
        for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
        return b;
    }

    private static string Escape(string text)
    {
        var sb = new StringBuilder();
        foreach (char ch in text)
        {
            char c = WinAnsi(ch);
            if (c is '(' or ')' or '\\') sb.Append('\\');
            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>El carácter de WinAnsiEncoding (como char de 0 a 255) que dibuja <paramref name="c"/>, o «?».</summary>
    internal static char WinAnsi(char c) => c switch
    {
        >= ' ' and <= '~' => c,
        >= ' ' and <= 'ÿ' => c,
        '–' => '\u0096',
        '—' => '\u0097',
        '‘' => '\u0091',
        '’' => '\u0092',
        '“' => '\u0093',
        '”' => '\u0094',
        '•' => '\u0095',
        '…' => '\u0085',
        '€' => '\u0080',
        _ => '?',
    };

    // Anchos de Helvetica (AFM de Adobe) de ' ' a '~', en milésimas del cuerpo.
    private static readonly short[] Ascii =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    private static double Glyph(char c)
    {
        if (c >= ' ' && c <= '~') return Ascii[c - ' '];
        return c switch
        {
            '×' => 584,
            '°' => 400,
            'Ø' or 'Ó' or 'Ö' => 778,
            'Ú' or 'Ñ' => 722,
            'Á' or 'É' => 667,
            'Í' or 'í' => 278,
            '–' => 556,
            '—' => 1000,
            '½' => 834,
            '²' or '³' => 333,
            '·' => 278,
            _ => char.IsLetter(c) ? 556 : 500,
        };
    }
}
