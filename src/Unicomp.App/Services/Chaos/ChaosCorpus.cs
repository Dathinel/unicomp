// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Geometry;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Services.Chaos;

/// <summary>
/// El corpus hostil del modo caos (docs\caos.md): proyectos raros hechos a partir del de prueba (vacío, enorme, con cientos de
/// piezas, de una versión vieja o futura, dañado, truncado, con archivos que faltan o piezas que no existen) y una ruta larga con
/// tildes, espacios y emojis; además archivos rotos de los demás tipos que se abren (STEP, STL, WAV, señal, guía). Todo sale de la
/// semilla: la misma semilla da los mismos archivos.
/// </summary>
public static class ChaosCorpus
{
    private const string AssemblyEntry = "montaje.json";

    /// <summary>Escribe el corpus en <paramref name="folder"/> y devuelve sus rutas (archivos, y carpetas .unicompdir).</summary>
    public static IReadOnlyList<string> Generate(string folder, byte[] template, ComponentCatalog catalog, int seed)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(catalog);
        Directory.CreateDirectory(folder);
        var random = new Random(seed);
        var made = new List<string>();
        var entries = UnicompFile.ReadAll(new MemoryStream(template));
        string json = Encoding.UTF8.GetString(entries.First(e => e.Key == AssemblyEntry).Value);

        string File(string name, byte[] bytes)
        {
            string path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllBytes(path, bytes);
            made.Add(path);
            return path;
        }

        byte[] Zip(string montaje) => Zipped(entries, montaje);

        File("plantilla.unicomp", template);
        File("vacio.unicomp", []);
        File("texto.unicomp", Encoding.UTF8.GetBytes("esto no es un montaje\n"));
        File("sin-piezas.unicomp", Save(new Assembly()));
        byte[] noise = new byte[4096 + random.Next(60000)];
        random.NextBytes(noise);
        File("danado.unicomp", noise);
        File("truncado.unicomp", template[..Math.Max(1, template.Length * (20 + random.Next(60)) / 100)]);
        // El zip entero pero con un montaje.json cortado a mitad.
        File("json-cortado.unicomp", Zip(json[..Math.Max(1, json.Length * (10 + random.Next(80)) / 100)]));
        File("version-futura.unicomp", Zip(Edit(json, n => n["version"] = FormatVersion.Current + 90)));
        // Un v2: sin mecánica ni animación (llegaron en el v4 y el v5).
        File("version-vieja.unicomp", Zip(Edit(json, n => { n["version"] = 2; n.Remove("mechanics"); n.Remove("animation"); })));
        File("json-null.unicomp", Zip(Edit(json, n => n["circuit"] = null)));
        File("piezas-desconocidas.unicomp", Zip(Edit(json, n =>
        {
            if (n["circuit"]?["components"] is JsonArray components)
            {
                foreach (JsonNode? c in components.Where((_, i) => i % 2 == 0)) c!["definitionId"] = "Pieza_que_no_existe_" + random.Next(1000).ToString(CultureInfo.InvariantCulture);
            }
        })));
        File("cientos-de-piezas.unicomp", Save(Many(catalog, random, 300, 0)));
        File("enorme.unicomp", Save(Many(catalog, random, 1500, 2_000_000)));
        // Los archivos de dentro (mallas, firmware, tomas) no están: el índice habla de ellos.
        File("faltan-archivos.unicomp", UnicompZip(entries.Where((e, i) => e.Key == AssemblyEntry || i % 2 == 1)));

        string project = Path.Combine(folder, "proyecto en carpeta.unicompdir");
        UnicompFolder.FromZip(new MemoryStream(template), project);
        made.Add(project);
        string broken = Path.Combine(folder, "carpeta sin archivos.unicompdir");
        UnicompFolder.FromZip(new MemoryStream(template), broken);
        foreach (string f in Directory.EnumerateFiles(broken, "*", SearchOption.AllDirectories).Where((_, i) => i % 3 == 1).ToList()) System.IO.File.Delete(f);
        made.Add(broken);

        // Ruta larga (más de 260) con tildes, espacios y emojis.
        string deep = Path.Combine("carpeta con tildes áéíóú ñandú y espacios 🚀🔧", string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat("subcarpeta con nombre largo de verdad ñ 😀", 6)));
        File(Path.Combine(deep, "montaje con emoji 🌦️ y tildes ñ.unicomp"), template);

        // Lo que piden los otros diálogos de abrir, roto o raro.
        File("pieza-rota.step", Encoding.ASCII.GetBytes("ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\n#1=CARTESIAN_POINT('',(0.,0.,"));
        File("malla-rota.stl", noise[..Math.Min(noise.Length, 3000)]);
        File("cubo.stl", Encoding.ASCII.GetBytes("solid c\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 10 0 0\nvertex 0 10 0\nendloop\nendfacet\nendsolid c\n"));
        File("malla-vacia.obj", []);
        File("cubo.scad", Encoding.ASCII.GetBytes("cube([10,10,10]);\n"));
        File("sonido-roto.wav", Encoding.ASCII.GetBytes("RIFF\x10\0\0\0WAVEfmt "));
        File("senal.txt", Encoding.ASCII.GetBytes("0 0\n0.001 3.3\n0.002 0\nNaN 1e300\n-1 -1\n"));
        File("senal-vacia.txt", []);
        File("guia-rota.json", Encoding.UTF8.GetBytes("{\"title\": \"Guía rota\", \"steps\": [ {\"do\": "));
        File("programa.py", Encoding.UTF8.GetBytes("import machine\nwhile True:\n    pass\n"));
        return made;
    }

    private static byte[] Save(Assembly assembly)
    {
        using var stream = new MemoryStream();
        UnicompFile.Save(stream, assembly, null);
        return stream.ToArray();
    }

    private static byte[] UnicompZip(IEnumerable<KeyValuePair<string, byte[]>> entries)
    {
        using var stream = new MemoryStream();
        UnicompFile.WriteZip(stream, entries);
        return stream.ToArray();
    }

    private static byte[] Zipped(List<KeyValuePair<string, byte[]>> entries, string montaje) =>
        UnicompZip(entries.Select(e => e.Key == AssemblyEntry ? new KeyValuePair<string, byte[]>(e.Key, Encoding.UTF8.GetBytes(montaje)) : e));

    private static string Edit(string json, Action<JsonObject> edit)
    {
        var node = (JsonObject)JsonNode.Parse(json)!;
        edit(node);
        return node.ToJsonString();
    }

    /// <summary>Un montaje con <paramref name="count"/> piezas al azar del catálogo sueltas en la mesa y unas notas de <paramref name="notes"/> caracteres.</summary>
    private static Assembly Many(ComponentCatalog catalog, Random random, int count, int notes)
    {
        var assembly = new Assembly { Notes = new string('ñ', notes) };
        var definitions = catalog.Components;
        for (int i = 0; i < count && definitions.Count > 0; i++)
        {
            ComponentDefinition definition = definitions[random.Next(definitions.Count)];
            string reference = assembly.Circuit.NewReference(definition.ReferencePrefix);
            assembly.Circuit.Components.Add(new ComponentInstance(reference, definition.Id));
            assembly.Layout3D.Placements.Add(new Placement(reference, new Vector3(random.NextSingle() * 2 - 1, 0, random.NextSingle() * 2 - 1), random.Next(4) * 90));
        }

        return assembly;
    }
}
