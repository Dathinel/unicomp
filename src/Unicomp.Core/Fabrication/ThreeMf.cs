// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Fabrication;

/// <summary>Un objeto de un 3MF: su nombre, su malla (mm) y dónde va en la cama (la matriz del item de build).</summary>
public sealed record ThreeMfObject(string Name, PartMesh Mesh, Matrix4x4 Transform, string Material = "")
{
    /// <summary>Color del material (#RRGGBB) para basematerials; vacío: gris.</summary>
    public string Color { get; init; } = "";
    /// <summary>Capa, perímetros y relleno del objeto: van a los ajustes por objeto de PrusaSlicer, Orca, Bambu Studio y Creality Print.</summary>
    public PrintSettings? Print { get; init; }
}

/// <summary>
/// 3MF del núcleo (diseno-mecanica.md §6, [S22]): zip con [Content_Types].xml, _rels/.rels y 3D/3dmodel.model en milímetros, con los
/// vértices indexados, un objeto por pieza con su nombre y su material de basematerials, y el build con la matriz de cada item.
/// Se lee lo mismo (también objetos hechos de components, como los exporta OpenSCAD o un laminador), con las matrices aplicadas.
/// </summary>
public static class ThreeMf
{
    public const string CoreNamespace = "http://schemas.microsoft.com/3dmanufacturing/core/2015/02";
    private const string ModelPath = "3D/3dmodel.model";
    private static readonly XNamespace Ns = CoreNamespace;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Write(Stream stream, IReadOnlyList<ThreeMfObject> objects, string title = "Unicomp")
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(objects);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        Entry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + "<Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/>"
            + "<Default Extension=\"config\" ContentType=\"text/xml\"/></Types>"); // los ajustes por objeto de los laminadores (Metadata/*.config)
        Entry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>");
        using var model = zip.CreateEntry(ModelPath, CompressionLevel.Optimal).Open();
        using var w = XmlWriter.Create(model, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        w.WriteStartDocument();
        w.WriteStartElement("model", CoreNamespace);
        w.WriteAttributeString("unit", "millimeter");
        w.WriteAttributeString("xml", "lang", null, "es-CO");
        Meta(w, "Title", title);
        Meta(w, "Application", "Unicomp");
        w.WriteStartElement("resources", CoreNamespace);
        var materials = objects.Select(o => o.Material).Where(m => m.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        const int materialsId = 1;
        if (materials.Count > 0)
        {
            w.WriteStartElement("basematerials", CoreNamespace);
            w.WriteAttributeString("id", materialsId.ToString(Inv));
            foreach (var m in materials)
            {
                w.WriteStartElement("base", CoreNamespace);
                w.WriteAttributeString("name", m);
                w.WriteAttributeString("displaycolor", objects.FirstOrDefault(o => o.Material == m && o.Color.Length == 7)?.Color ?? "#D9D9D2");
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            w.WriteStartElement("object", CoreNamespace);
            w.WriteAttributeString("id", (i + 2).ToString(Inv));
            w.WriteAttributeString("name", o.Name);
            w.WriteAttributeString("type", "model");
            if (o.Material.Length > 0)
            {
                w.WriteAttributeString("pid", materialsId.ToString(Inv));
                w.WriteAttributeString("pindex", materials.IndexOf(o.Material).ToString(Inv));
            }

            w.WriteStartElement("mesh", CoreNamespace);
            w.WriteStartElement("vertices", CoreNamespace);
            var p = o.Mesh.Positions;
            for (int v = 0; v < p.Length; v += 3)
            {
                w.WriteStartElement("vertex", CoreNamespace);
                w.WriteAttributeString("x", p[v].ToString("R", Inv));
                w.WriteAttributeString("y", p[v + 1].ToString("R", Inv));
                w.WriteAttributeString("z", p[v + 2].ToString("R", Inv));
                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteStartElement("triangles", CoreNamespace);
            var t = o.Mesh.Triangles;
            for (int k = 0; k < t.Length; k += 3)
            {
                w.WriteStartElement("triangle", CoreNamespace);
                w.WriteAttributeString("v1", t[k].ToString(Inv));
                w.WriteAttributeString("v2", t[k + 1].ToString(Inv));
                w.WriteAttributeString("v3", t[k + 2].ToString(Inv));
                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteStartElement("build", CoreNamespace);
        for (int i = 0; i < objects.Count; i++)
        {
            w.WriteStartElement("item", CoreNamespace);
            w.WriteAttributeString("objectid", (i + 2).ToString(Inv));
            w.WriteAttributeString("transform", Matrix(objects[i].Transform));
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndDocument();
        // El zip escribe una entrada cada vez: se cierra el modelo antes de abrir las de los laminadores.
        w.Dispose();
        model.Dispose();
        if (objects.Any(o => o.Print is not null)) SlicerSettings(zip, objects);
    }

    /// <summary>
    /// Los ajustes por objeto que leen los laminadores: Metadata/Slic3r_PE_model.config (PrusaSlicer y los que derivan de él) y
    /// Metadata/model_settings.config (Orca, Bambu Studio y Creality Print), con la capa, los perímetros y el relleno de cada pieza.
    /// </summary>
    private static void SlicerSettings(ZipArchive zip, IReadOnlyList<ThreeMfObject> objects)
    {
        var prusa = new XElement("config");
        var orca = new XElement("config");
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            string id = (i + 2).ToString(Inv);
            int last = o.Mesh.TriangleCount - 1;
            var p = new XElement("object", new XAttribute("id", id), new XAttribute("instances_count", "1"), Prusa("name", o.Name));
            var b = new XElement("object", new XAttribute("id", id), Orca("name", o.Name));
            if (o.Print is { } print)
            {
                string layer = print.LayerHeight.ToString("0.###", Inv), walls = print.Perimeters.ToString(Inv), fill = print.Infill.ToString("0.#", Inv) + "%";
                p.Add(Prusa("layer_height", layer), Prusa("perimeters", walls), Prusa("fill_density", fill));
                b.Add(Orca("layer_height", layer), Orca("wall_loops", walls), Orca("sparse_infill_density", fill));
                if (print.Brim > 0)
                {
                    p.Add(Prusa("brim_width", print.Brim.ToString("0.##", Inv)));
                    b.Add(Orca("brim_width", print.Brim.ToString("0.##", Inv)));
                }
            }
            p.Add(new XElement("volume", new XAttribute("firstid", "0"), new XAttribute("lastid", last.ToString(Inv)),
                new XElement("metadata", new XAttribute("type", "volume"), new XAttribute("key", "name"), new XAttribute("value", o.Name))));
            b.Add(new XElement("part", new XAttribute("id", "1"), new XAttribute("subtype", "normal_part"), Orca("name", o.Name)));
            prusa.Add(p);
            orca.Add(b);
        }
        Entry(zip, "Metadata/Slic3r_PE_model.config", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + prusa);
        Entry(zip, "Metadata/model_settings.config", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + orca);
    }

    private static XElement Prusa(string key, string value) => new("metadata", new XAttribute("type", "object"), new XAttribute("key", key), new XAttribute("value", value));

    private static XElement Orca(string key, string value) => new("metadata", new XAttribute("key", key), new XAttribute("value", value));

    /// <summary>
    /// Los objetos del build, cada uno con su malla ya puesta en la cama (Transform = identidad) y su nombre. Lee también los componentes en
    /// otros archivos del zip (p:path de la extensión Production, como guardan Bambu Studio, Orca y Creality Print) y los items y componentes
    /// espejados (determinante negativo: se invierte el orden de los triángulos para que las normales sigan mirando afuera).
    /// </summary>
    public static List<ThreeMfObject> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(ModelPath) ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".model", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("El 3MF no trae 3D/3dmodel.model.");
        var files = new Dictionary<string, (XElement Root, Dictionary<string, XElement> Objects, double Scale)>(StringComparer.OrdinalIgnoreCase);
        string rootPath = "/" + entry.FullName.TrimStart('/');
        var root = Load(zip, rootPath, files);
        var rootNs = root.Root.Name.Namespace;
        var result = new List<ThreeMfObject>();
        foreach (var item in root.Root.Element(rootNs + "build")?.Elements(rootNs + "item") ?? [])
        {
            string id = (string?)item.Attribute("objectid") ?? throw new InvalidDataException("Item del build sin objectid.");
            string path = PartPath(item) ?? rootPath;
            var file = Load(zip, path, files);
            var soup = new List<float>();
            // shortcut: la unidad es la del modelo raíz para todos los archivos (los laminadores escriben la misma en todos); si alguno trajera otra, habría que escalar por archivo.
            Flatten(zip, files, path, id, Parse((string?)item.Attribute("transform")) * Matrix4x4.CreateScale((float)root.Scale), soup, 0);
            var obj = file.Objects.GetValueOrDefault(id);
            string name = (string?)obj?.Attribute("name") is { Length: > 0 } n ? n : $"objeto {id}";
            result.Add(new ThreeMfObject(name, PartMesh.FromSoup([.. soup]), Matrix4x4.Identity));
        }

        return result;
    }

    /// <summary>El atributo path de la extensión Production (en cualquier espacio de nombres, como lo escriben los laminadores).</summary>
    private static string? PartPath(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "path" && a.Name.Namespace != XNamespace.None)?.Value is { Length: > 0 } p
        ? "/" + p.TrimStart('/') : null;

    private static XElement Document(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path.TrimStart('/')) ?? zip.Entries.FirstOrDefault(e => string.Equals("/" + e.FullName.TrimStart('/'), path, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"El 3MF nombra «{path}», que no está en el archivo.");
        using var s = entry.Open();
        return XDocument.Load(s).Root ?? throw new InvalidDataException($"«{path}» vacío.");
    }

    private static (XElement Root, Dictionary<string, XElement> Objects, double Scale) Load(ZipArchive zip, string path,
        Dictionary<string, (XElement Root, Dictionary<string, XElement> Objects, double Scale)> files)
    {
        if (files.TryGetValue(path, out var cached)) return cached;
        var root = Document(zip, path);
        var ns = root.Name.Namespace;
        double scale = (string?)root.Attribute("unit") switch
        {
            null or "millimeter" => 1,
            "micron" => 1e-3,
            "centimeter" => 10,
            "inch" => 25.4,
            "foot" => 304.8,
            "meter" => 1000,
            var u => throw new InvalidDataException($"Unidad del 3MF desconocida: «{u}»."),
        };
        var objects = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var o in root.Element(ns + "resources")?.Elements(ns + "object") ?? throw new InvalidDataException($"«{path}» no trae resources."))
            objects[(string?)o.Attribute("id") ?? throw new InvalidDataException("Objeto del 3MF sin id.")] = o;
        return files[path] = (root, objects, scale);
    }

    private static void Flatten(ZipArchive zip, Dictionary<string, (XElement Root, Dictionary<string, XElement> Objects, double Scale)> files, string path, string id,
        Matrix4x4 m, List<float> soup, int depth)
    {
        if (depth > 16) throw new InvalidDataException("El 3MF tiene componentes que se contienen a sí mismos.");
        var (fileRoot, objects, _) = Load(zip, path, files);
        var ns = fileRoot.Name.Namespace;
        var obj = objects.GetValueOrDefault(id) ?? throw new InvalidDataException($"El 3MF no tiene el objeto {id} en {path}.");
        if (obj.Element(ns + "mesh") is { } mesh)
        {
            var v = mesh.Element(ns + "vertices")?.Elements(ns + "vertex")
                .Select(x => Vector3.Transform(new Vector3(F(x, "x"), F(x, "y"), F(x, "z")), m)).ToList() ?? [];
            // Un espejo da la vuelta a la orientación: con v1, v3, v2 la malla sigue con las normales afuera (volumen positivo).
            ReadOnlySpan<string> order = m.GetDeterminant() < 0 ? ["v1", "v3", "v2"] : ["v1", "v2", "v3"];
            foreach (var t in mesh.Element(ns + "triangles")?.Elements(ns + "triangle") ?? [])
                foreach (string k in order)
                {
                    int i = (int?)t.Attribute(k) ?? throw new InvalidDataException("Triángulo sin sus tres vértices.");
                    if (i < 0 || i >= v.Count) throw new InvalidDataException($"Índice de vértice {i} fuera de rango en el objeto {id}.");
                    soup.Add(v[i].X);
                    soup.Add(v[i].Y);
                    soup.Add(v[i].Z);
                }
        }

        foreach (var c in obj.Element(ns + "components")?.Elements(ns + "component") ?? [])
            Flatten(zip, files, PartPath(c) ?? path, (string?)c.Attribute("objectid") ?? throw new InvalidDataException("Componente del 3MF sin objectid."), Parse((string?)c.Attribute("transform")) * m, soup, depth + 1);
    }

    private static float F(XElement e, string name) => float.Parse((string?)e.Attribute(name) ?? "0", NumberStyles.Float, Inv);

    /// <summary>«m00 m01 m02 m10 m11 m12 m20 m21 m22 m30 m31 m32» (fila por fila; la última es la traslación), como Matrix4x4 de .NET.</summary>
    public static Matrix4x4 Parse(string? transform)
    {
        if (string.IsNullOrWhiteSpace(transform)) return Matrix4x4.Identity;
        var v = transform.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, NumberStyles.Float, Inv)).ToArray();
        if (v.Length != 12) throw new InvalidDataException($"Matriz del 3MF con {v.Length} números en vez de 12.");
        return new Matrix4x4(v[0], v[1], v[2], 0, v[3], v[4], v[5], 0, v[6], v[7], v[8], 0, v[9], v[10], v[11], 1);
    }

    public static string Matrix(Matrix4x4 m) => string.Join(' ', new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43 }.Select(x => x.ToString("0.#####", Inv)));

    private static void Entry(ZipArchive zip, string path, string text)
    {
        using var s = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
        s.Write(text);
    }

    private static void Meta(XmlWriter w, string name, string value)
    {
        w.WriteStartElement("metadata", CoreNamespace);
        w.WriteAttributeString("name", name);
        w.WriteString(value);
        w.WriteEndElement();
    }
}
