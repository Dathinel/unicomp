// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Printing;

/// <summary>Una zona de la probeta y cómo se lee: qué se mira, qué valor de la calibración da y los valores que prueba (en el orden en que están, desde la marca de la esquina).</summary>
public sealed record CouponSection(string Name, string Where, string HowToRead, string Setting, IReadOnlyList<double> Values, string Unit);

/// <summary>
/// La probeta de calibración de la impresora (diseno-cad.md §9, ronda C7): una pieza modelada del CAD, en PLA e impresa, con rampas de
/// voladizo, puentes, paredes finas, pasadores impresos dentro de sus agujeros (holgura de un ajuste que gira), agujeros para un M8 a
/// presión (apriete) y tuercas M8 con la rosca modelada a varias holguras. Cada zona es un cuerpo apoyado en la cama, sin soportes. Lo que
/// se lee de ella va a <see cref="PrinterSettings"/> con <see cref="Apply"/>; la guía completa, en docs/guia/calibracion-impresora.md.
/// </summary>
public static class CalibrationCoupon
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly double[] OverhangAngles = [30, 35, 40, 45, 50, 55, 60, 65, 70];
    public static readonly double[] BridgeSpans = [5, 10, 15, 20, 25, 30];
    public static readonly double[] Walls = [0.4, 0.6, 0.8, 1.2, 1.6];
    public static readonly double[] SlidingFits = [0.1, 0.15, 0.2, 0.25, 0.3, 0.4];
    public static readonly double[] PressFits = [0, 0.05, 0.1, 0.15, 0.2];
    public static readonly double[] ThreadClearances = [0.1, 0.15, 0.2, 0.3]; // M8: P/4 = 0,31 como mucho

    public const string Name = "Probeta de calibración";

    /// <summary>Las zonas y cómo leerlas, en el orden de la pieza (desde la marca triangular de la esquina, de izquierda a derecha).</summary>
    public static IReadOnlyList<CouponSection> Guide { get; } =
    [
        new("Voladizos", "fila de atrás: nueve rampas que cuelgan hacia la derecha",
            "La mayor inclinación que sale lisa, sin hilos caídos ni bordes rizados.", "Voladizo máximo (°)", OverhangAngles, "°"),
        new("Puentes", "segunda fila: seis arcos en Π",
            "El tramo más largo cuyo techo no cuelga más de 1 mm en el centro.", "Puente máximo (mm)", BridgeSpans, "mm"),
        new("Paredes", "tercera fila: cinco láminas de 8 mm de alto",
            "La primera que sale entera y sin huecos (solo informa: la boquilla se apunta a mano).", "Boquilla (mm)", Walls, "mm"),
        new("Ajuste que gira", "cuarta fila: seis bloques con un pasador Ø6 impreso dentro",
            "Empuje cada pasador con el dedo: la menor holgura cuyo pasador gira y sale sin herramienta.", "Holgura (mm)", SlidingFits, "mm"),
        new("Ajuste a presión", "quinta fila: barra con cinco agujeros para un M8",
            "Meta un tornillo M8 o una varilla de 8 mm apretando con la mano: el agujero más estrecho en que entra sin martillo y no se cae.", "Apriete (mm)", PressFits, "mm"),
        new("Rosca", "fila de delante: cuatro tuercas M8 impresas",
            "Enrosque un tornillo M8 a mano: la menor holgura en que entra hasta el fondo sin forzar.", "Holgura de rosca (mm)", ThreadClearances, "mm"),
    ];

    /// <summary>Lo que se apuntó de la probeta en la impresora: fija la fecha de calibración (aaaa-mm-dd).</summary>
    public static PrinterSettings Apply(PrinterSettings printer, double overhangAngle, double maxBridge, double slidingFit, double pressFit, double threadClearance, double nozzle, string date)
    {
        ArgumentNullException.ThrowIfNull(printer);
        if (overhangAngle is < 20 or > 80) throw new ArgumentOutOfRangeException(nameof(overhangAngle), "El voladizo va de 20 a 80°.");
        if (maxBridge is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maxBridge), "El puente va de 1 a 100 mm.");
        if (slidingFit is < 0 or > 1 || pressFit is < -0.2 or > 0.5 || threadClearance is < 0 or > 0.6) throw new ArgumentOutOfRangeException(nameof(slidingFit), "Holguras fuera de lo que da una impresora FDM.");
        if (nozzle is < 0.1 or > 1.2) throw new ArgumentOutOfRangeException(nameof(nozzle), "La boquilla va de 0,1 a 1,2 mm.");
        return printer with
        {
            OverhangAngle = overhangAngle, MaxBridge = maxBridge, SlidingFit = slidingFit, PressFit = pressFit,
            ThreadClearance = threadClearance, Nozzle = nozzle, Calibrated = date,
        };
    }

    /// <summary>Añade la probeta al montaje como pieza modelada impresa en PLA (y su instancia); devuelve el id de la PartDefinition.</summary>
    public static string AddTo(MechanicsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        string id = model.AddModeledPart(Name, "pla-fdm", 0);
        var part = model.FindDefinition(id)!;
        part.Process = Process.Fdm;
        Build(part);
        int i = model.Parts.FindIndex(p => p.DefinitionId == id);
        model.Parts[i] = model.Parts[i] with
        {
            Process = Process.Fdm, Group = "Calibración", Print = new PrintSettings(new Geometry.Vector3(0, 0, 1), 20, 3, 0.2),
            Notes = "Imprimir sin soportes ni borde; leer con docs/guia/calibracion-impresora.md y apuntar en Mecánica › Impresión 3D › Calibración.",
        };
        return id;
    }

    /// <summary>El árbol de la probeta (z arriba, sobre z = 0; y hacia delante negativa).</summary>
    public static void Build(PartDefinition part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var b = new Builder(part);

        // Marca de la esquina (un triángulo de 6 mm, 1 mm de alto): de aquí se cuentan las zonas.
        string mark = b.Sketch(TopoRef.Origin("xy"), d => d.Polygon((-10, 2), (-4, 2), (-10, 8)));
        b.Extrude(mark, 1);

        // Voladizos: perfil en el alzado (x, z), pie de 4 mm y cara que cuelga a α de la vertical, 8 de alto; extruido 6 hacia −y.
        double x = 0;
        string ramps = b.Sketch(TopoRef.Origin("xz"), d =>
        {
            foreach (double a in OverhangAngles)
            {
                double reach = 8 * Math.Tan(a * Math.PI / 180);
                d.Polygon((x, 0), (x + 4, 0), (x + 4 + reach, 8), (x, 8));
                x += 4 + reach + 3;
            }
        });
        b.Extrude(ramps, 6);

        // Puentes: Π de pilares 4 × 6 y techo de 1,5 en un plano a 14 mm (y = −14), extruidos 6.
        string bridgePlane = b.Plane(TopoRef.Origin("xz"), 14);
        x = 0;
        string bridges = b.Sketch(TopoRef.OfFeature(bridgePlane, "plane"), d =>
        {
            foreach (double l in BridgeSpans)
            {
                d.Polygon((x, 0), (x + 4, 0), (x + 4, 6), (x + 4 + l, 6), (x + 4 + l, 0), (x + 8 + l, 0), (x + 8 + l, 7.5), (x, 7.5));
                x += 8 + l + 3;
            }
        });
        b.Extrude(bridges, 6);

        // Paredes finas de 10 mm de largo y 8 de alto, en y = −28 a −38.
        x = 0;
        string walls = b.Sketch(TopoRef.Origin("xy"), d =>
        {
            foreach (double t in Walls)
            {
                d.Polygon((x, -38), (x + t, -38), (x + t, -28), (x, -28));
                x += t + 5;
            }
        });
        b.Extrude(walls, 8);

        // Ajuste que gira: bloques 14 × 14 × 6 con un agujero de Ø6 + 2c y, dentro, un pasador Ø6 de 9 de alto (cuerpos sueltos).
        x = 0;
        string blocks = b.Sketch(TopoRef.Origin("xy"), d =>
        {
            foreach (double c in SlidingFits)
            {
                d.Polygon((x, -58), (x + 14, -58), (x + 14, -44), (x, -44));
                d.Circle(x + 7, -51, 3 + c);
                x += 17;
            }
        });
        b.Extrude(blocks, 6);
        x = 0;
        string pins = b.Sketch(TopoRef.Origin("xy"), d =>
        {
            foreach (double _ in SlidingFits)
            {
                d.Circle(x + 7, -51, 3);
                x += 17;
            }
        });
        b.Extrude(pins, 9);

        // Ajuste a presión: barra 85 × 14 × 8 con agujeros de Ø8 + 2a.
        string bar = b.Sketch(TopoRef.Origin("xy"), d =>
        {
            d.Polygon((0, -78), (85, -78), (85, -64), (0, -64));
            for (int k = 0; k < PressFits.Length; k++) d.Circle(10 + 16 * k, -71, 4 + PressFits[k]);
        });
        b.Extrude(bar, 8);

        // Rosca: tuercas Ø18 × 10 con un M8 roscado y modelado por todo, cada una con su holgura radial.
        string nuts = b.Sketch(TopoRef.Origin("xy"), d =>
        {
            for (int k = 0; k < ThreadClearances.Length; k++) d.Circle(10 + 22 * k, -95, 9);
        });
        b.Extrude(nuts, 10);
        string top = b.Plane(TopoRef.Origin("xy"), 10);
        for (int k = 0; k < ThreadClearances.Length; k++)
        {
            int n = k;
            string centre = b.Sketch(TopoRef.OfFeature(top, "plane"), d => d.Point(10 + 22 * n, -95));
            b.Add(FeatureKinds.Hole, $"Rosca M8 holgura {ThreadClearances[k].ToString("0.##", SpanishNumbers.Culture)}", ("sketch", centre), ("size", "M8"), ("type", "tapped"), ("thread", "modeled"),
                ("end", "throughAll"), ("clearance", ThreadClearances[k].ToString(Inv)));
        }
    }

    /// <summary>Escribe operaciones y bocetos sin restricciones (la geometría queda donde se pone).</summary>
    private sealed class Builder(PartDefinition part)
    {
        private int _sketches = part.Features.Count(f => f.Sketch is not null);

        public string Add(string kind, string? name, params (string Key, string Value)[] ps)
        {
            string id = part.NewFeatureId();
            var p = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in ps) p[k] = v;
            part.Insert(new Feature(id, kind) { Name = name ?? part.NewFeatureName(kind), Params = p });
            return id;
        }

        public string Sketch(TopoRef plane, Action<Draw> draw)
        {
            _sketches++;
            var sketch = new Sketch { Id = "S" + _sketches.ToString(Inv), Name = "Boceto " + _sketches.ToString(Inv) };
            draw(new Draw(sketch));
            string id = part.NewFeatureId();
            part.Insert(new Feature(id, FeatureKinds.Sketch) { Name = sketch.Name, Sketch = sketch }.WithRefs("plane", plane));
            return id;
        }

        public string Extrude(string sketch, double distance) =>
            Add(FeatureKinds.Extrude, null, ("sketch", sketch), ("distance", distance.ToString(Inv)));

        public string Plane(TopoRef from, double distance)
        {
            string id = Add(FeatureKinds.Plane, null, ("mode", "offset"), ("distance", distance.ToString(Inv)));
            int i = part.IndexOf(id);
            part.Features[i] = part.Features[i].WithRefs("plane", from);
            return id;
        }
    }

    private sealed class Draw(Sketch s)
    {
        public string Point(double x, double y, string? owner = null)
        {
            string id = s.NewId("P");
            s.Entities.Add(new SketchEntity(id, SketchEntityKind.Point) { X = x, Y = y, Owner = owner });
            return id;
        }

        public void Polygon(params (double X, double Y)[] pts)
        {
            for (int i = 0; i < pts.Length; i++)
            {
                var (ax, ay) = pts[i];
                var (bx, by) = pts[(i + 1) % pts.Length];
                string id = s.NewId("L");
                s.Entities.Add(new SketchEntity(id, SketchEntityKind.Line));
                string a = Point(ax, ay, id), b = Point(bx, by, id);
                int k = s.Entities.FindIndex(e => e.Id == id);
                s.Entities[k] = s.Entities[k] with { A = a, B = b };
            }
        }

        public void Circle(double cx, double cy, double r)
        {
            string id = s.NewId("C");
            s.Entities.Add(new SketchEntity(id, SketchEntityKind.Circle) { Radius = r });
            string c = Point(cx, cy, id);
            int k = s.Entities.FindIndex(e => e.Id == id);
            s.Entities[k] = s.Entities[k] with { A = c };
        }
    }
}
