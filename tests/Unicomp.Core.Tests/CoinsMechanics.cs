// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>
/// El organizador de monedas (prueba de fuego 2, ronda M2.7) como montaje de Unicomp, armado desde su proyecto: las 207 piezas impresas
/// de la maqueta (maqueta_impresa/salida/stl, como van en la cama) y las 27 del carro (chasis_impreso/salida/stl_sin_membrana), cada una
/// en su sitio del ensamble (el giro y la traslación que llevan su malla de la cama a la de _cache/ens o _ensamble), con su relleno,
/// perímetros y capa; los comerciales y la ferretería del inventario; las cargas y comprobaciones de esfuerzos.py y los asientos de los
/// rodamientos. Se guarda en guias\monedas-mecanica.unicomp (<c>CoinsMechanicsTests</c>); solo se rehace con UNICOMP_REGENERAR=1.
/// </summary>
internal static class CoinsMechanics
{
    public const string File = "monedas-mecanica.unicomp";

    /// <summary>Del marco de las monedas (z arriba) al de Unicomp (y arriba): (x, y, z) → (x, z, −y).</summary>
    public static readonly Matrix4x4 ZUp = Matrix4x4.CreateRotationX(-MathF.PI / 2);

    /// <summary>El carro va al lado de la maqueta, en +x.</summary>
    public const float CarOffset = 700;

    public static GVec W(double x, double y, double z) => new((float)x, (float)z, (float)-y);

    internal static JsonElement Reference() => JsonDocument.Parse(System.IO.File.ReadAllText(Coins.Data("referencia.json"))).RootElement;

    private static readonly string[] CarBatches = ["", "chasis", "cuna", "motores y uniones", "electrónica", "remaches y pasadores"];

    public static Assembly Build(string root)
    {
        var m = new MechanicsModel();
        var reference = Reference();
        var tray = new Tray(1200);
        // ---- Maqueta: piezas impresas con su sitio del ensamble
        string cama = Path.Combine(root, "maqueta_impresa", "salida", "stl"), ens = Path.Combine(root, "maqueta_impresa", "_cache", "ens");
        foreach (var r in reference.GetProperty("maqueta").EnumerateArray())
        {
            string name = r.GetProperty("pieza").GetString()!;
            var mesh = PartMesh.FromStl(System.IO.File.ReadAllBytes(Path.Combine(cama, name + ".stl")));
            string ensPath = Path.Combine(ens, name + ".stl");
            var pose = System.IO.File.Exists(ensPath) && Match(mesh, PartMesh.FromStl(System.IO.File.ReadAllBytes(ensPath))) is { } fit
                ? PoseOf(fit, Vector3.Zero) : tray.Next(mesh);
            Add(m, name, mesh, r.GetProperty("nombre_grupo").GetString()!, r.GetProperty("cantidad").GetInt32(), Print(r), pose);
        }

        // ---- Carro: las de materiales.py (sin la pieza de prueba de la tanda 0)
        // La malla que se imprime y pesa es la de la membrana de la primera capa (exportar.py del chasis calcula los gramos con ella);
        // la de sin membrana solo sirve para hallar su sitio en _ensamble.
        string carStl = Path.Combine(root, "chasis_impreso", "salida", "stl_con_membrana"), carBare = Path.Combine(root, "chasis_impreso", "salida", "stl_sin_membrana"), carEns = Path.Combine(carBare, "_ensamble");
        foreach (var r in reference.GetProperty("carro").EnumerateArray())
        {
            string name = r.GetProperty("pieza").GetString()!;
            var mesh = PartMesh.FromStl(System.IO.File.ReadAllBytes(Path.Combine(carStl, name + ".stl")));
            var bare = PartMesh.FromStl(System.IO.File.ReadAllBytes(Path.Combine(carBare, name + ".stl")));
            string ensPath = Path.Combine(carEns, name + ".stl");
            string notes = "";
            var fit = System.IO.File.Exists(ensPath) ? Match(bare, PartMesh.FromStl(System.IO.File.ReadAllBytes(ensPath))) : null;
            // chasis.scad, orientar(): los soportes de motor se acuestan con mirror([0, 0, 1]), que los espeja. La malla de la cama de
            // «izq» es entonces la pieza del lado derecho (y al revés): va en el sitio del otro lado, con la nota.
            string other = name.Contains("_izq", StringComparison.Ordinal) ? name.Replace("_izq", "_der", StringComparison.Ordinal) : name.Replace("_der", "_izq", StringComparison.Ordinal);
            if (fit is null && other != name && System.IO.File.Exists(Path.Combine(carEns, other + ".stl"))
                && Match(bare, PartMesh.FromStl(System.IO.File.ReadAllBytes(Path.Combine(carEns, other + ".stl")))) is { } swapped)
            {
                fit = swapped;
                notes = $"La malla de {name}.stl es la pieza de {other}: chasis.scad la acuesta con mirror([0, 0, 1]) (orientar()), que la espeja. Imprimir las dos y montarlas cambiadas, o acostarla con rotate([180, 0, 0]).";
            }

            var pose = fit is { } f ? PoseOf(f, new Vector3(CarOffset, 0, 0)) : tray.Next(mesh);
            Add(m, name, mesh, "Carro: " + CarBatches[r.GetProperty("tanda").GetInt32()], r.GetProperty("cantidad").GetInt32(), Print(r), pose, notes);
        }

        Commercials(m);
        Loads(m);
        var a = new Assembly { Mechanics = m };
        a.Circuit.Name = "Organizador de monedas: mecánica";
        return a;
    }

    private static PrintSettings Print(JsonElement r) =>
        new(new GVec(0, 0, 1), r.GetProperty("relleno").GetDouble(), r.GetProperty("paredes").GetInt32(), r.GetProperty("capa").GetDouble())
        {
            // La maqueta, con el brim y la separación de su exportar.py; el carro, sin brim y con la separación de la impresora (la de su exportar.py).
            Brim = r.TryGetProperty("brim", out var b) ? b.GetDouble() : 0,
            Spacing = r.TryGetProperty("separacion", out var s) ? s.GetDouble() : null,
        };

    private static void Add(MechanicsModel m, string name, PartMesh mesh, string group, int qty, PrintSettings print, Pose pose, string notes = "")
    {
        var p = MechanicsImport.Add(m, new ImportedObject(name, mesh, false), group, "pla-fdm", print, pose, qty);
        int i = m.Parts.IndexOf(p);
        m.Parts[i] = p with { Id = Id(name), MeshFile = $"{UnicompFile.MeshFolder}{Id(name)}.stl", Notes = notes };
        m.Meshes.Remove(p.MeshFile!);
        m.Meshes[m.Parts[i].MeshFile!] = mesh;
    }

    /// <summary>El id de una pieza impresa es su nombre en el proyecto (con lo que no sea letra, cifra, _ o - cambiado por _).</summary>
    public static string Id(string name) => string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_'));

    /// <summary>Lo que se apila al lado de la maqueta: remaches y piezas sin sitio en el ensamble, en fila sobre la mesa.</summary>
    private sealed class Tray(float start)
    {
        private readonly float _start = start;
        private float _x = start, _z;

        public Pose Next(PartMesh mesh)
        {
            if (_x > _start + 400)
            {
                _x = _start;
                _z += 40;
            }

            var pose = PoseOf((Matrix4x4.Identity, new Vector3(-mesh.Min.X, -mesh.Min.Y, -mesh.Min.Z)), new Vector3(_x, 0, _z));
            _x += mesh.Size.X + 5;
            return pose;
        }
    }

    /// <summary>Pose de Unicomp de (giro, traslación) en el marco de las monedas, más un corrimiento en el de Unicomp.</summary>
    private static Pose PoseOf((Matrix4x4 R, Vector3 T) fit, Vector3 offset)
    {
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(fit.R * ZUp));
        var p = Vector3.Transform(fit.T, ZUp) + offset;
        return new Pose(new GVec(p.X, p.Y, p.Z), q.X, q.Y, q.Z, q.W);
    }

    /// <summary>
    /// El giro (uno de los 24 de ejes) y la traslación que llevan la malla de la cama a la del ensamble: las cajas tienen que medir lo mismo y
    /// los vértices de una caer sobre los de la otra (a 0,05 mm). Null si no hay (la pieza se imprime en otra orientación).
    /// </summary>
    public static (Matrix4x4 R, Vector3 T)? Match(PartMesh bed, PartMesh placed)
    {
        var grid = new HashSet<(int, int, int)>();
        for (int i = 0; i < placed.VertexCount; i++)
        {
            var v = placed.Vertex(i);
            grid.Add(((int)MathF.Round(v.X * 10), (int)MathF.Round(v.Y * 10), (int)MathF.Round(v.Z * 10)));
        }

        bool Near(Vector3 v)
        {
            int x = (int)MathF.Round(v.X * 10), y = (int)MathF.Round(v.Y * 10), z = (int)MathF.Round(v.Z * 10);
            for (int a = -1; a <= 1; a++)
                for (int b = -1; b <= 1; b++)
                    for (int c = -1; c <= 1; c++)
                        if (grid.Contains((x + a, y + b, z + c))) return true;
            return false;
        }

        var cBed = (bed.Min + bed.Max) / 2;
        var cPlaced = (placed.Min + placed.Max) / 2;
        int step = Math.Max(1, bed.VertexCount / 200);
        foreach (var r in Rotations())
        {
            var size = Vector3.Abs(Vector3.TransformNormal(bed.Size, r));
            if (Vector3.Distance(size, placed.Size) > 0.1f) continue;
            var t = cPlaced - Vector3.Transform(cBed, r);
            int hits = 0, total = 0;
            for (int i = 0; i < bed.VertexCount; i += step, total++)
                if (Near(Vector3.Transform(bed.Vertex(i), r) + t)) hits++;
            if (hits >= 0.95 * total) return (r, t);
        }

        // Impresa girada en otro ángulo: los ejes principales de la superficie dan el giro (con los 4 juegos de signos propios).
        var (eb, cb) = Principal(bed);
        var (ep, cp) = Principal(placed);
        foreach (var flip in new[] { new Vector3(1, 1, 1), new Vector3(1, -1, -1), new Vector3(-1, 1, -1), new Vector3(-1, -1, 1) })
        {
            var fb = new Matrix4x4(eb.M11 * flip.X, eb.M12 * flip.X, eb.M13 * flip.X, 0, eb.M21 * flip.Y, eb.M22 * flip.Y, eb.M23 * flip.Y, 0,
                eb.M31 * flip.Z, eb.M32 * flip.Z, eb.M33 * flip.Z, 0, 0, 0, 0, 1);
            // Filas = ejes: v_local = v · Eᵀ; v_puesta = v_local · E'.
            var r = Matrix4x4.Transpose(fb) * ep;
            if (r.GetDeterminant() < 0) continue;
            var t = cp - Vector3.Transform(cb, r);
            int hits = 0, total = 0;
            for (int i = 0; i < bed.VertexCount; i += step, total++)
                if (Near(Vector3.Transform(bed.Vertex(i), r) + t)) hits++;
            if (hits >= 0.9 * total) return (r, t);
        }

        return null;
    }

    /// <summary>Ejes principales (filas, de mayor a menor momento) y centroide de la superficie de la malla, pesada por el área de cada triángulo.</summary>
    private static (Matrix4x4 Axes, Vector3 Center) Principal(PartMesh mesh)
    {
        double area = 0;
        var c = Vector3.Zero;
        var tri = new List<(Vector3 C, double A)>();
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            Vector3 a = mesh.Vertex((int)mesh.Triangles[t]), b = mesh.Vertex((int)mesh.Triangles[t + 1]), d = mesh.Vertex((int)mesh.Triangles[t + 2]);
            double w = Vector3.Cross(b - a, d - a).Length() / 2;
            var cc = (a + b + d) / 3;
            tri.Add((cc, w));
            area += w;
            c += cc * (float)w;
        }

        c /= (float)area;
        var cov = new double[3, 3];
        foreach (var (p, w) in tri)
        {
            double[] d = [p.X - c.X, p.Y - c.Y, p.Z - c.Z];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) cov[i, j] += w * d[i] * d[j];
        }

        var v = Jacobi(cov);
        return (new Matrix4x4((float)v[0, 0], (float)v[1, 0], (float)v[2, 0], 0, (float)v[0, 1], (float)v[1, 1], (float)v[2, 1], 0,
            (float)v[0, 2], (float)v[1, 2], (float)v[2, 2], 0, 0, 0, 0, 1), c);
    }

    /// <summary>Vectores propios (columnas) de una matriz simétrica 3 × 3, ordenados de mayor a menor valor propio.</summary>
    private static double[,] Jacobi(double[,] a)
    {
        var v = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 50; sweep++)
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-12) continue;
                    double th = 0.5 * Math.Atan2(2 * a[p, q], a[q, q] - a[p, p]), cs = Math.Cos(th), sn = Math.Sin(th);
                    for (int k = 0; k < 3; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = cs * akp - sn * akq;
                        a[k, q] = sn * akp + cs * akq;
                    }

                    for (int k = 0; k < 3; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = cs * apk - sn * aqk;
                        a[q, k] = sn * apk + cs * aqk;
                    }

                    for (int k = 0; k < 3; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = cs * vkp - sn * vkq;
                        v[k, q] = sn * vkp + cs * vkq;
                    }
                }

        var order = new[] { 0, 1, 2 }.OrderByDescending(i => a[i, i]).ToArray();
        var sorted = new double[3, 3];
        for (int k = 0; k < 3; k++)
            for (int j = 0; j < 3; j++) sorted[k, j] = v[k, order[j]];
        return sorted;
    }


    private static IEnumerable<Matrix4x4> Rotations()
    {
        int[][] perms = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        foreach (var p in perms)
            for (int s = 0; s < 8; s++)
            {
                var m = new float[3, 3];
                for (int row = 0; row < 3; row++) m[row, p[row]] = (s >> row & 1) == 0 ? 1 : -1;
                var mat = new Matrix4x4(m[0, 0], m[0, 1], m[0, 2], 0, m[1, 0], m[1, 1], m[1, 2], 0, m[2, 0], m[2, 1], m[2, 2], 0, 0, 0, 0, 1);
                if (mat.GetDeterminant() > 0) yield return mat;
            }
    }

    /// <summary>Comerciales y ferretería: los de la maqueta (inventario-monedas.md §2 y la tornillería de precios.yaml) y los del carro (materiales.py).</summary>
    private static void Commercials(MechanicsModel m)
    {
        int n = 0;
        // Lo comprado va en fila delante de la maqueta (los 623, en el carro).
        void Buy(string group, string name, string? id, int qty, string notes, Pose pose = default)
        {
            if (pose.Qw == 0) pose = new Pose(W(-250 + 45 * n, -250, 0));
            m.Parts.Add(new MechPart($"C{++n}", name, PartKind.Commercial, pose)
            {
                Group = group, Quantity = qty, DefinitionId = id, Process = Process.Bought, Notes = notes,
            });
        }

        const string Maq = "Maqueta: comprados", Car = "Carro: ferretería";
        Buy(Maq, "Rodamiento 608ZZ", "608-2Z", 8, "bloques de la cinta de monedas (4), laterales de la de vasos (3) y placa fija del almacén (1)");
        Buy(Maq, "Chumacera KFL08", "KFL08", 1, "eje del rodillo motriz de la cinta de vasos");
        Buy(Maq, "Acople flexible 5 a 8", "acople-flexible-5x8", 2, "NEMA 17 → rodillo motriz de cada cinta");
        Buy(Maq, "Acople rígido 5 a 8", "acople-rigido-5x8", 1, "28BYJ-48 → eje del carrusel");
        Buy(Maq, "Resorte de la prensa", "resorte-15x38", 1, "vástago de la prensa (k 0,15-0,3 N/mm, medir)");
        Buy(Maq, "Imán del carrusel", "S-06-03-N", 1, "el proyecto pide un N35 de 6 × 3; la biblioteca tiene el N45 del mismo tamaño");
        m.Parts.Add(new MechPart($"C{++n}", "Barra de acero calibrado Ø 8", PartKind.Stock, new Pose(W(-200, 0, 0)))
        {
            Group = Maq, Quantity = 2, DefinitionId = "varilla-8", Length = 600, Process = Process.Saw,
            Notes = "ejes: rodillos de vasos 109 y 97,5, retornos A 114 y B 84,3, carrusel 76,5, vástago 79 y guías del empujador 2 × 102,5",
        });
        Buy(Maq, "Tornillo M3 × 12", "DIN912-M3x12", 8, "NEMA 17 a su jaula y a su placa, con separadores de nailon de 3 mm");
        Buy(Maq, "Tornillo M3 × 10", "DIN912-M3x10", 1, "placa del FC-51");
        Buy(Maq, "Tuerca M3", "DIN934-M3", 1, "placa del FC-51");
        Buy(Maq, "Tornillo M4 × 16", "DIN912-M4x16", 2, "brida del KFL08");
        Buy(Maq, "Tuerca M4", "DIN934-M4", 2, "brida del KFL08");
        Buy(Maq, "Tornillo M4 × 20", "DIN912-M4x20", 2, "pernos de la biela del empujador");
        Buy(Maq, "Prisionero M3 × 10", "DIN916-M3x10", 2, "tensor de la cinta de vasos");
        Buy(Maq, "Tornillo M3 × 16 autorroscante", null, 2, "empuje del tensor de la cinta de monedas (agujero de 2,6 en PLA)");
        Buy(Maq, "Tornillo M4 autorroscante corto", null, 2, "28BYJ-48 al puente del almacén");
        Buy(Maq, "Tornillo M2 × 8 autorroscante", null, 2, "placa GY-530 del VL53L0X interior");
        Buy(Maq, "Tornillo 1/4\"-20 × 12", null, 2, "rosca de trípode de las dos webcams");
        Buy(Maq, "Pasador de acero Ø 2 × 17", null, 2, "pernos del cuerno del escape de tapas");
        Buy(Maq, "Banda de caucho de 55 mm con 4 rodillos Ø 22", null, 1, "cinta de monedas");
        Buy(Maq, "Banda de caucho de 75 mm con 2 rodillos", null, 1, "cinta de vasos");
        // Carro (chasis_impreso/README.md, «Lo que hay que comprar»; materiales.ferreteria()).
        var arm = W(CarOffset, 0, 0);
        Buy(Car, "Tornillo M3 × 20", "DIN912-M3x20", 2, "ejes de los rodillos guía");
        Buy(Car, "Tuerca M3 (rodillos guía)", "DIN934-M3", 2, "ejes de los rodillos guía");
        Buy(Car, "Tornillo M3 × 10", "DIN912-M3x10", 2, "rueda loca de bola (0 si loca_tipo = \"deslizador\")");
        Buy(Car, "Tuerca M3 (rueda loca)", "DIN934-M3", 2, "rueda loca de bola");
        Buy(Car, "Arandela M3", "DIN125-M3", 6, "entre los rodamientos y el brazo de los rodillos");
        Buy(Car, "Rodamiento 623ZZ", "623-2Z", 4, "rodillos guía (2 por lado)", new Pose(arm));
        Buy(Car, "Rueda loca de bola", "rueda-loca-3/4", 1, "o el deslizador impreso");
        Buy(Car, "Bridas de 2,5 mm", null, 15, "~15: cables, TB6612, H206 y TCRT5000 de la cuna");
        Buy(Car, "Cinta PTFE de 10 a 12 mm", null, 1, "~40 cm: rieles y zapatas");
        Buy(Car, "Espuma de 10 mm", null, 2, "2 trozos en la mampara");
        Buy(Car, "Correa de velcro de 20 mm", null, 1, "pack 2S");
        Buy(Car, "Elástico pequeño", null, 1, "lengüeta");
        Buy(Car, "Pegante instantáneo", null, 1, "por si un perno a presión queda flojo");
        Buy(Car, "Pasacables de goma de 8 mm", null, 4, "opcional: agujeros de cables");
        // Asientos (§5.1, Bearing): los 623 ruedan sobre el M3 × 20 del brazo de cada rodillo guía (eje Ø 3, sin alojamiento).
        string bearing = m.Parts.Single(p => p.DefinitionId == "623-2Z").Id;
        foreach (var side in new[] { "izq", "der" })
            m.Joints.Add(new MechJoint($"J623{side}", JointKind.Bearing, [bearing, Id($"soporte_rodillo_{side}")], ["623-2Z", "DIN912-M3x20"])
            {
                Name = $"623 en el eje M3 del rodillo guía ({side})",
                Params = new Dictionary<string, Expr> { ["shaft"] = 3 },
            });
    }

    /// <summary>Cargas y comprobaciones de informes/esfuerzos.md: viga del pórtico, columnas, remaches, rosca, bajada del retorno A y calor.</summary>
    private static void Loads(MechanicsModel m)
    {
        double alm = 183 + 95 + 25 * (4.8 + 8.0 + 7.1 + 7.4 + 10.0 + 6.0), riel = 530.0 * (-32 + 170) / (39 + 170);
        (string, double, double)[] beam =
        [
            ("Almacén (horquilla de x 78)", 78.2, alm * (174 - 103.5) / (174 - 78.2)), ("Almacén (horquilla de x 174)", 174, alm * (103.5 - 78.2) / (174 - 78.2)),
            ("Tapas", 200, 184), ("Prensa", 258, 177), ("Porta del VL53L0X", 41.5, 12), ("Riel de monedas (taco de x 20)", 20, riel / 2), ("Riel de monedas (taco de x 58)", 58, riel / 2),
        ];
        int k = 0;
        foreach (var (name, x, g) in beam)
            m.Loads.Add(new MechLoad($"V{++k}", LoadKind.Mass, g / 1000, LoadDuration.Sustained) { Name = name, PartId = Id("t_P1-P2_2"), Point = W(x, 0, 392) });
        var tube = m.Parts.Single(p => p.Id == Id("t_P1-P2_2"));
        m.Checks.Add(new StressCheck("E1", CheckModel.ContinuousBeam, "Viga del pórtico P1-P2 (continua sobre P1, el puntal y P2)")
        {
            PartId = tube.Id,
            Loads = [.. m.Loads.Select(l => l.Id)],
            Params = new Dictionary<string, Expr> { ["x0"] = -50, ["x1"] = 315, ["s1"] = -50, ["s2"] = 226, ["s3"] = 315, ["sectionAxis"] = Expr.Parse("x"), ["sectionAt"] = 200 },
            Note = "informes/esfuerzos.md: 1,43 MPa y 0,29 mm en el tramo P1-puntal",
        });
        var column = m.Parts.Single(p => p.Id == Id("t_F4-P1_1"));
        float mid = Mid(m, column);
        m.Checks.Add(new StressCheck("E2", CheckModel.Euler, "Columna F4-P1 (pandeo)")
        {
            PartId = column.Id, From = "E1",
            Params = new Dictionary<string, Expr> { ["support"] = 1, ["k"] = 1, ["length"] = 400, ["sectionAxis"] = Expr.Parse("y"), ["sectionAt"] = mid },
            Note = "su reacción de la viga continua; informes/esfuerzos.md: Pcr 811 N",
        });
        var col2 = m.Parts.Single(p => p.Id == Id("t_F5-P2_1"));
        m.Checks.Add(new StressCheck("E3", CheckModel.Euler, "Columna F5-P2 (pandeo)")
        {
            PartId = col2.Id, From = "E1",
            Params = new Dictionary<string, Expr> { ["support"] = 3, ["k"] = 1, ["length"] = 400, ["sectionAxis"] = Expr.Parse("y"), ["sectionAt"] = Mid(m, col2) },
            Note = "P2 sujeta la viga hacia abajo: la columna tira",
        });

        // Banda de monedas: rodillos (x, z) en el orden del lazo, T = 20 N por ramal (config/masas.yaml).
        var r = Formulas.BeltResultants([(-110, 439), (90, 439), (11, 344), (-113, 344)], 20);
        double fbx = r[2].X * 50 / 81, fbz = r[2].Y * 50 / 81;
        m.Loads.Add(new MechLoad("B1", LoadKind.Force, Math.Sqrt(fbx * fbx + fbz * fbz), LoadDuration.Sustained)
        { Name = "Banda en el retorno B (lo que toma b_m: palanca 50/81)", PartId = Id("mon_ret_b_m"), Point = W(11, 0, 344), Direction = new GVec((float)fbx, (float)fbz, 0) });
        m.Checks.Add(new StressCheck("E4", CheckModel.PrintedRivet, "Remaches del colgante b_m del retorno B al taco_1")
        {
            PartId = Id("mon_ret_b_m"), Loads = ["B1"],
            Params = new Dictionary<string, Expr> { ["uAxis"] = Expr.Parse("x"), ["vAxis"] = Expr.Parse("y"), ["u1"] = 14, ["v1"] = 414, ["u2"] = 26, ["v2"] = 426 },
            Note = "informes/esfuerzos.md: 4,04 MPa de 5",
        });
        var drop = m.Parts.Single(p => p.Id == Id("mon_rod_mot_m"));
        var cut = MeshSection.Cut(m.MeshOf(drop)!, 1, 425.5, StrengthChecks.PoseMatrix(drop.Pose));
        double ax = r[3].X / 2, az = r[3].Y / 2;
        m.Loads.Add(new MechLoad("A1", LoadKind.Force, Math.Sqrt(ax * ax + az * az), LoadDuration.Sustained)
        { Name = "Banda en el retorno A (mitad, por bloque)", PartId = drop.Id, Point = new GVec(-113, 344, (float)cut.U0), Direction = new GVec((float)ax, (float)az, 0) });
        m.Checks.Add(new StressCheck("E5", CheckModel.MeshSection, "Bajada del retorno A (raíz en z 426)")
        {
            PartId = drop.Id, Loads = ["A1"],
            Params = new Dictionary<string, Expr> { ["axis"] = Expr.Parse("y"), ["at"] = 425.5, ["root"] = 426 },
            Note = "con su sección impresa (4 perímetros y su relleno); esfuerzos.py toma la llena y da 2,07 MPa (informes/esfuerzos.md)",
        });
        double fx = Math.Abs(r[1].X) / 2, a = 21.4 * Math.PI / 180, b = 12 * Math.PI / 180, push = fx / Math.Cos(a);
        m.Loads.Add(new MechLoad("T1", LoadKind.Force, push, LoadDuration.Sustained)
        { Name = "El 608 del tensor contra el M3 de empuje", PartId = Id("mon_rod_ten_m"), Point = W(90, 0, 439), Direction = new GVec((float)Math.Cos(a), (float)-Math.Sin(a), 0) });
        m.Checks.Add(new StressCheck("E6", CheckModel.PlasticThread, "Rosca del M3 de empuje del tensor de monedas")
        {
            PartId = Id("mon_rod_ten_m"), Loads = ["T1"],
            Params = new Dictionary<string, Expr> { ["d"] = 3, ["engagement"] = 8.6, ["ax"] = Math.Sin(b), ["ay"] = -Math.Cos(b), ["az"] = 0 },
            Note = "autorroscante M3 × 16 en un agujero de 2,6 (medir); informes/esfuerzos.md: 0,57 MPa",
        });

        // Calor (esfuerzos.py §7): potencia media y resistencia térmica de cada fuente que toca PLA.
        (string Id, string Name, double W, double Rth, string Part)[] heat =
        [
            ("H1", "NEMA 17 de la cinta de monedas (1 A por fase)", 1.5, 7, "mon_jaula_nema"),
            ("H2", "28BYJ-48 del carrusel", 0.225, 25, "alm_puente"),
            ("H3", "MG996R de la prensa (0,2 s trabado por ciclo)", 0.4, 15, "tap_pre_placa"),
            ("H4", "Tira LED del panel de luz con su resistencia en serie", 1.38, 10, "vas_panel_a"),
        ];
        foreach (var (id, name, w, rth, part) in heat)
        {
            m.Loads.Add(new MechLoad(id, LoadKind.Heat, w, LoadDuration.Sustained) { Name = name, PartId = Id(part), ThermalResistance = rth });
            m.Checks.Add(new StressCheck("C" + id, CheckModel.Heat, $"Calor: {name}") { PartId = Id(part), Loads = [id] });
        }
    }

    /// <summary>La altura del medio de una pieza en el ensamble (y de Unicomp).</summary>
    private static float Mid(MechanicsModel m, MechPart p)
    {
        var placed = m.MeshOf(p)!.Transformed(StrengthChecks.PoseMatrix(p.Pose));
        return (placed.Min.Y + placed.Max.Y) / 2;
    }

    public static string Format(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
