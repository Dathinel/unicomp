// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Windows.System;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Mechanics.Logic;

/// <summary>Una fila del árbol de operaciones: la operación (o la barra de retroceso si FeatureId es null), su sangría y su estado.</summary>
internal sealed record PartTreeRow(string? FeatureId, string Text, FeatureStatus Status, int Depth, string? Message);

internal enum PartFieldKind { Expression, Choice, Reference }

/// <summary>Un campo del inspector: parámetro (expresión), opción de una lista o referencia (consulta topológica elegida de una lista).</summary>
internal sealed record PartField(string Key, string Label, PartFieldKind Kind, string Value, IReadOnlyList<(string Value, string Text)> Choices, string Hint = "");

/// <summary>
/// Lo que enseña el contexto Pieza (diseno-cad.md §4.2 y §8.1, ronda C2.9), sin WinUI para poder probarlo: el árbol con el
/// origen, los bocetos colgando de la operación que los usa y la barra de retroceso; el inspector de cada tipo de operación;
/// la línea de estado y la malla para el 3D.
/// </summary>
internal static class PartPanel
{
    internal static string? MeshShortcut(VirtualKey key, bool control) => (key, control) switch
    {
        (VirtualKey.B, true) => "bevel", (VirtualKey.R, true) => "loop",
        (VirtualKey.G, false) => "move", (VirtualKey.R, false) => "rotate", (VirtualKey.S, false) => "scale",
        (VirtualKey.E, false) => "extrude", (VirtualKey.I, false) => "inset", _ => null,
    };

    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    private static readonly IReadOnlyList<(string, string)> NoChoices = [];

    public static List<PartTreeRow> Tree(PartDefinition part, PartResult? result)
    {
        ArgumentNullException.ThrowIfNull(part);
        var rows = new List<PartTreeRow> { new("origin", "Origen (planos XY, XZ, YZ; ejes X, Y, Z)", FeatureStatus.Ok, 0, null) };
        var consumed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in part.Features)
            foreach (var s in UsedSketches(f))
                consumed.TryAdd(s, f.Id);
        int rollback = part.Rollback ?? part.Features.Count;
        for (int i = 0; i <= part.Features.Count; i++)
        {
            if (i == rollback) rows.Add(new PartTreeRow(null, "── barra de retroceso ──", FeatureStatus.Ok, 0, null));
            if (i == part.Features.Count) break;
            var f = part.Features[i];
            if (f.Kind == FeatureKinds.Sketch && consumed.ContainsKey(f.Id)) continue;
            rows.Add(Row(f, result, 0));
            foreach (var child in part.Features.Where(x => x.Kind == FeatureKinds.Sketch && consumed.TryGetValue(x.Id, out var by) && by == f.Id))
                rows.Add(Row(child, result, 1));
        }
        return rows;
    }

    /// <summary>Los bocetos que la operación consume (perfil, trayectoria y secciones): cuelgan de ella en el árbol.</summary>
    private static IEnumerable<string> UsedSketches(Feature f)
    {
        foreach (var key in new[] { "sketch", "path", "guide" })
            if (f.Param(key) is { Length: > 0 } s) yield return s;
        foreach (var s in Sections(f)) yield return s;
    }

    private static List<string> Sections(Feature f) => [.. (f.Param("sections") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static PartTreeRow Row(Feature f, PartResult? result, int depth)
    {
        var r = result?.Of(f.Id);
        var status = r?.Status ?? FeatureStatus.Ok;
        string state = status switch
        {
            FeatureStatus.Error => " — en rojo",
            FeatureStatus.Warning => " — revisar",
            FeatureStatus.Suppressed => " (suprimida)",
            FeatureStatus.RolledBack => " (detrás de la barra)",
            FeatureStatus.Blocked => " (en espera)",
            _ => "",
        };
        string folder = f.Folder.Length > 0 ? f.Folder + " / " : "";
        return new PartTreeRow(f.Id, $"{folder}{(f.Name.Length > 0 ? f.Name : FeatureKinds.Label(f.Kind))}{Summary(f)}{state}", status, depth, r?.Message ?? (f.Note.Length > 0 ? f.Note : null));
    }

    /// <summary>« · 20 mm», « · M3 avellanado»: lo que dice la fila además del nombre.</summary>
    private static string Summary(Feature f) => f.Kind switch
    {
        FeatureKinds.Extrude => $" · {(f.Param("op") == "cut" ? "corte " : "")}{End(f.Param("end"), f.Param("distance"))}",
        FeatureKinds.Revolve => $" · {f.Param("angle") ?? "360"}°",
        FeatureKinds.Fillet => $" · r {f.Param("radius") ?? "1"}",
        FeatureKinds.Chamfer => $" · {f.Param("distance") ?? "1"}",
        FeatureKinds.Shell => $" · pared {f.Param("thickness") ?? "2"}",
        FeatureKinds.Hole => $" · {f.Param("size") ?? "M3"} {HoleType(f.Param("type"))}",
        FeatureKinds.LinearPattern or FeatureKinds.CircularPattern => $" · ×{f.Param("count") ?? "2"}",
        FeatureKinds.Sweep => f.Param("mode") == "helix" ? $" · helicoidal, paso {f.Param("pitch") ?? "5"}" : f.Param("op") == "cut" ? " · corte" : "",
        FeatureKinds.Loft => $" · {Sections(f).Count.ToString(Es)} secciones{(f.Param("ruled") == "true" ? ", reglado" : "")}",
        FeatureKinds.Thread => $" · {(f.Param("size") is { Length: > 0 } z && z != "auto" ? z : "métrica de la cara")} {(f.Param("mode") == "modeled" ? "modelada" : "cosmética")}",
        FeatureKinds.Combine => f.Param("op") switch { "cut" => " · restar", "intersect" => " · intersecar", _ => " · sumar" },
        FeatureKinds.Split => f.Param("keep") switch { "below" => " · conservar abajo", "above" => " · conservar arriba", _ => " · dos cuerpos" },
        FeatureKinds.MoveBody => f.Param("copy") == "true" ? " · copia" : "",
        FeatureKinds.Box => $" · {f.Param("length") ?? "100"} × {f.Param("width") ?? "60"} × {f.Param("height") ?? "40"}{(f.Param("top") == "gable" ? ", tejado" : "")}",
        FeatureKinds.LivingHinge => $" · cortes de {f.Param("cutLength") ?? "20"} cada {f.Param("pitch") ?? "2"}",
        FeatureKinds.BaseFlange => $" · R {f.Param("radius") ?? "de la tabla"}",
        FeatureKinds.EdgeFlange => $" · {f.Param("length") ?? "20"} a {f.Param("angle") ?? "90"}°{(f.RefList("edges").Count > 1 ? $", {f.RefList("edges").Count.ToString(Es)} aristas" : "")}",
        FeatureKinds.Hem => $" · {(f.Param("type") == "open" ? "abierto" : "cerrado")} de {f.Param("length") ?? "6"}",
        FeatureKinds.SketchBend => $" · {f.Param("angle") ?? "90"}°",
        FeatureKinds.Clearance => $" · {f.Param("amount") ?? "holgura_ajuste"}",
        _ => "",
    };

    private static string End(string? end, string? distance) => end switch
    {
        "throughAll" => "por todo",
        "upToNext" => "hasta el siguiente",
        "upToFace" => "hasta cara",
        "upToVertex" => "hasta vértice",
        "midplane" => $"{distance ?? "10"} plano medio",
        _ => distance ?? "10",
    };

    private static string HoleType(string? t) => t switch
    {
        "counterbore" => "con caja",
        "countersink" => "avellanado",
        "tapped" => "roscado",
        "nutTrap" => "con tuerca",
        "heatInsert" => "inserto",
        "selfTapping" => "autorroscante",
        _ => "pasante",
    };

    /// <summary>«Caja: 7 operaciones, todo bien (85 ms)» o «1 en rojo: F4 va a ella».</summary>
    public static string Status(PartDefinition part, PartResult? result)
    {
        ArgumentNullException.ThrowIfNull(part);
        string n = $"{part.Name}: {part.Features.Count.ToString(Es)} operaciones";
        if (result is null) return n + ", regenerando…";
        int red = result.Features.Count(f => f.Status == FeatureStatus.Error);
        int amber = result.Features.Count(f => f.Status == FeatureStatus.Warning);
        if (red > 0) return $"{n}, {red.ToString(Es)} en rojo: F4 va a la primera. No se fabrica hasta arreglarla.";
        if (amber > 0) return $"{n}, {amber.ToString(Es)} en ámbar: una referencia se reasignó por parecido; compruébela.";
        return string.Create(Es, $"{n}, todo bien ({result.Rebuilt} recalculadas en {result.Elapsed.TotalMilliseconds:0} ms).");
    }

    // --- Inspector ---

    private static IReadOnlyList<(string, string)> Options(params string[] pairs) => [.. Enumerable.Range(0, pairs.Length / 2).Select(i => (pairs[2 * i], pairs[2 * i + 1]))];

    private static readonly IReadOnlyList<(string, string)> YesNo = Options("false", "no", "true", "sí");
    private static readonly IReadOnlyList<(string, string)> Threads = Options("cosmetic", "cosmética (solo en el plano)", "modeled", "modelada (ISO 68-1)");
    private static readonly IReadOnlyList<(string, string)> Ops = Options("add", "sumar", "cut", "cortar", "intersect", "intersecar", "newBody", "cuerpo nuevo");
    private static readonly IReadOnlyList<(string, string)> Ends = Options("blind", "ciega", "midplane", "plano medio", "throughAll", "por todo", "upToNext", "hasta el siguiente", "upToFace", "hasta cara", "upToVertex", "hasta vértice");

    /// <summary>Los campos del inspector para la operación, con sus valores actuales.</summary>
    public static List<PartField> Fields(PartDefinition part, Feature f, NamedShape? body, Func<NamedShape, IEnumerable<(TopoRef Ref, string Text)>>? faces = null, IReadOnlyList<(TopoRef Ref, string Text)>? bodies = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(f);
        var list = new List<PartField>();
        int at = part.IndexOf(f.Id);
        var before = part.Features.Take(at < 0 ? part.Features.Count : at).ToList();
        IReadOnlyList<(string, string)> sketches = [.. before.Where(x => x.Kind == FeatureKinds.Sketch).Select(x => (x.Id, x.Name))];
        IReadOnlyList<(string, string)> tools = [.. before.Where(x => FeatureKinds.HasTool(x.Kind)).Select(x => (x.Id, x.Name))];
        IReadOnlyList<(string, string)> points = [.. before.Where(x => x.Kind == FeatureKinds.Point).Select(x => ($"{x.Id}/point", x.Name))];
        var planes = new List<(string, string)> { ("origin/xy", "Plano XY (planta)"), ("origin/xz", "Plano XZ (alzado)"), ("origin/yz", "Plano YZ (perfil)") };
        planes.AddRange(before.Where(x => x.Kind == FeatureKinds.Plane).Select(x => ($"{x.Id}/plane", x.Name)));
        var axes = new List<(string, string)> { ("origin/x", "Eje X"), ("origin/y", "Eje Y"), ("origin/z", "Eje Z") };
        axes.AddRange(before.Where(x => x.Kind == FeatureKinds.Axis).Select(x => ($"{x.Id}/axis", x.Name)));
        var faceList = body is not null && faces is not null ? faces(body).ToList() : [];
        // Las láminas de una caja o de la chapa como planos de boceto: su cara de arriba con los ejes de la lámina.
        IReadOnlyList<(string, string)> panelChoices = body is null ? [] : [.. body.Names.Where(n => n.Role == "sheet-top" && n.Entity is not null).DistinctBy(n => n.Entity)
            .Select(n => (Key(new TopoRef { Feature = n.Feature, Role = "sheet-panel", Entity = n.Entity }), $"Lámina {n.Entity} (sus ejes)"))];
        IReadOnlyList<(string, string)> faceChoices = [.. faceList.Select(x => (Key(x.Ref), x.Text))];
        IReadOnlyList<(string, string)> bodyChoices = [.. (bodies ?? []).Select(x => (Key(x.Ref), x.Text))];

        void Expr(string key, string label, string fallback, string hint = "") => list.Add(new PartField(key, label, PartFieldKind.Expression, f.Param(key) ?? fallback, NoChoices, hint));
        void Choice(string key, string label, IReadOnlyList<(string, string)> choices, string fallback) => list.Add(new PartField(key, label, PartFieldKind.Choice, f.Param(key) ?? fallback, choices));
        void Ref(string key, string label, IReadOnlyList<(string, string)> choices)
        {
            string value = f.Ref(key) is { } r ? Key(r) : "";
            // Lo elegido con el ratón (o un cuerpo por otra de sus caras) puede no estar en la lista: se enseña igual, no como vacío.
            if (value.Length > 0 && choices.Count > 0 && !choices.Any(c => c.Item1 == value)) choices = [(value, "elegido: " + value), .. choices];
            // «—» vacía la referencia (WithRefChoice); sin ella no se vuelve a «vacío: todos» ni se deja una cara por un plano.
            if (choices.Count > 0) choices = [("", "—"), .. choices];
            int n = f.RefList(key).Count;
            if (n > 1) label += string.Create(Es, $" ({n} elegidos)");
            list.Add(new PartField(key, label, PartFieldKind.Reference, value, choices));
        }

        switch (f.Kind)
        {
            case FeatureKinds.Sketch:
                Ref("plane", "Plano o cara", [.. planes, .. panelChoices, .. faceChoices]);
                Choice("flip", "Darle la vuelta", YesNo, "false");
                break;
            case FeatureKinds.Box:
                Expr("length", "Largo L, en X (mm)", "100");
                Expr("width", "Ancho W, en Y (mm)", "60");
                Expr("height", "Alto H (mm)", "40");
                Choice("measure", "Medidas", Options("outer", "exteriores", "inner", "interiores"), "outer");
                Expr("thickness", "Espesor (vacío: T del material)", "", "T");
                Expr("fingers", "Dedos en las esquinas (impar; vacío: por ancho)", "");
                Expr("fingerWidth", "Ancho objetivo del dedo (vacío: 2,5 T)", "", "2.5*T");
                Expr("clearance", "Holgura de encaje de las ranuras (0 a 0,2 mm)", "0");
                Choice("bottom", "Fondo", Options("fingers", "con dedos", "plate", "base con lengüetas pasantes", "none", "sin fondo"), "fingers");
                if (f.Param("bottom") == "plate")
                {
                    Expr("plateLeft", "Base: margen izquierdo (mm)", "10");
                    Expr("plateRight", "Base: margen derecho (mm)", "10");
                    Expr("plateFront", "Base: margen delantero (mm)", "10");
                    Expr("plateBack", "Base: margen trasero (mm)", "10");
                    Expr("tabsLong", "Lengüetas en los lados largos", "3");
                    Expr("tabsShort", "Lengüetas en los lados cortos", "2");
                    Expr("tabWidth", "Ancho de la lengüeta (mm)", "20");
                }
                Choice("top", "Tapa", Options("open", "abierta", "fingers", "con dedos", "gable", "tejado a dos aguas"), "open");
                if (f.Param("top") == "gable")
                {
                    Expr("slope", "Pendiente del tejado (°)", "30");
                    Expr("eaveSide", "Alero sobre los lados largos (mm)", "20");
                    Expr("eaveGable", "Alero sobre los frontones (mm)", "15");
                    Expr("roofTab", "Pestaña de los techos (mm)", "15");
                }
                Expr("names", "Nombres (front=…;back=…;left=…;right=…;bottom=…)", "");
                Choice("labels", "Grabar el nombre en cada lámina", YesNo, "false");
                break;
            case FeatureKinds.LivingHinge:
                Choice("sketch", "Boceto con el rectángulo (en una lámina)", sketches, "");
                Choice("direction", "Cortes a lo", Options("long", "largo", "short", "ancho"), "long");
                Expr("cutLength", "Largo del corte (mm)", "20");
                Expr("gap", "Puente entre cortes (mm)", "3");
                Expr("pitch", "Paso entre filas (mm)", "2");
                Expr("slotWidth", "Ancho del corte (vacío: el kerf)", "");
                Expr("strain", "Deformación admisible de la lama (para el radio)", "0.015");
                break;
            case FeatureKinds.BaseFlange:
                Choice("sketch", "Boceto (contorno cerrado)", sketches, "");
                Expr("thickness", "Espesor (vacío: T del material)", "", "T");
                Expr("radius", "Radio interior de los dobleces (vacío: el mínimo del material)", "");
                Expr("kFactor", "Factor K (vacío: el de la tabla)", "");
                Choice("reverse", "Al revés", YesNo, "false");
                Expr("name", "Nombre del desarrollo", "");
                break;
            case FeatureKinds.EdgeFlange:
            case FeatureKinds.Hem:
                Ref("edges", "Aristas de la chapa (elíjalas en el 3D)", NoChoices);
                if (f.Kind == FeatureKinds.Hem)
                {
                    Choice("type", "Tipo", Options("closed", "cerrado", "open", "abierto"), "closed");
                    Expr("gap", "Hueco (mm)", "");
                    Expr("length", "Largo total (mm)", "6");
                }
                else
                {
                    Expr("length", "Largo (mm)", "20");
                    Choice("lengthRef", "Medido", Options("outer", "por fuera (arista viva)", "inner", "por dentro", "tangent", "desde el doblez"), "outer");
                    Expr("angle", "Ángulo (°)", "90");
                    Expr("radius", "Radio interior (vacío: el de la chapa)", "");
                    Expr("kFactor", "Factor K (vacío: el de la chapa)", "");
                }
                Choice("flip", "Doblar al otro lado", YesNo, "false");
                Expr("offset1", "Retranqueo al principio (mm)", "0");
                Expr("offset2", "Retranqueo al final (mm)", "0");
                Choice("relief", "Alivio", Options("rect", "rectangular", "none", "ninguno"), "rect");
                Expr("reliefWidth", "Ancho del alivio (vacío: T)", "");
                Expr("reliefDepth", "Fondo del alivio (vacío: R + T)", "");
                break;
            case FeatureKinds.SketchBend:
                Choice("sketch", "Boceto con la línea (en la chapa)", sketches, "");
                Expr("angle", "Ángulo (°)", "90");
                Expr("radius", "Radio interior (vacío: el de la chapa)", "");
                Expr("kFactor", "Factor K (vacío: el de la chapa)", "");
                Choice("fixed", "Se queda quieto el lado", Options("larger", "mayor", "smaller", "menor"), "larger");
                Choice("flip", "Doblar hacia abajo", YesNo, "false");
                break;
            case FeatureKinds.Extrude:
                Choice("sketch", "Boceto", sketches, "");
                Choice("op", "Operación", Ops, "add");
                Choice("end", "Hasta", Ends, "blind");
                Expr("distance", "Distancia (mm)", "10", "ancho/2 + T");
                Choice("reverse", "Al revés", YesNo, "false");
                Ref("upTo", "Cara o vértice de destino", faceChoices);
                Choice("end2", "Segunda dirección", Options("none", "ninguna", "blind", "ciega", "throughAll", "por todo", "upToNext", "hasta el siguiente"), "none");
                Expr("distance2", "Distancia 2 (mm)", "10");
                Expr("draft", "Ángulo de salida (°)", "0");
                Expr("thin", "Lámina fina: espesor (mm)", "");
                Choice("thinSide", "Lado de la lámina", Options("inside", "dentro", "outside", "fuera", "mid", "centrada", "left", "izquierda", "right", "derecha"), "inside");
                Expr("regions", "Contornos (0, 1…; vacío: todos)", "");
                break;
            case FeatureKinds.Revolve:
                Choice("sketch", "Boceto", sketches, "");
                Ref("axis", "Eje", axes);
                Choice("op", "Operación", Ops, "add");
                Expr("angle", "Ángulo (°)", "360");
                Expr("angle2", "Ángulo al otro lado (°)", "");
                Choice("symmetric", "Simétrica", YesNo, "false");
                break;
            case FeatureKinds.Fillet:
                Ref("faces", "Todas las aristas de la cara", faceChoices);
                Ref("edges", "Aristas sueltas (elíjalas en el 3D)", NoChoices);
                Expr("radius", "Radio (mm)", "1");
                Expr("radius2", "Radio al final (variable)", "");
                Choice("tangentChain", "Seguir la cadena tangente", Options("true", "sí", "false", "no"), "true");
                break;
            case FeatureKinds.Chamfer:
                Ref("faces", "Todas las aristas de la cara", faceChoices);
                Ref("edges", "Aristas sueltas (elíjalas en el 3D)", NoChoices);
                Choice("mode", "Tipo", Options("distance", "distancia", "twoDistances", "dos distancias", "distanceAngle", "distancia y ángulo"), "distance");
                Expr("distance", "Distancia (mm)", "1");
                Expr("distance2", "Segunda distancia (mm)", "");
                Expr("angle", "Ángulo (°)", "45");
                break;
            case FeatureKinds.Shell:
                Ref("faces", "Cara abierta", faceChoices);
                Expr("thickness", "Pared (mm)", "2");
                Choice("outward", "Hacia fuera", YesNo, "false");
                break;
            case FeatureKinds.Clearance:
                Ref("faces", "Caras que se apartan (elíjalas en el 3D)", faceChoices);
                Expr("amount", "Holgura (mm; + quita material)", "holgura_ajuste", "holgura_ajuste, holgura_apriete, holgura_rosca o mm");
                break;
            case FeatureKinds.Draft:
                Ref("faces", "Cara", faceChoices);
                Ref("neutral", "Plano neutro", [.. planes, .. faceChoices]);
                Expr("angle", "Ángulo (°)", "1");
                Choice("reverse", "Al revés", YesNo, "false");
                Choice("sides", "Lados del plano neutro", Options("one", "uno", "both", "los dos (línea de partición)"), "one");
                break;
            case FeatureKinds.Hole:
                Choice("sketch", "Boceto con los centros", sketches, "");
                Choice("size", "Métrica", [.. HoleTable.Default.Rows.Select(r => (r.Size, r.Size))], "M3");
                Choice("type", "Tipo", Options("clearance", "pasante", "counterbore", "con caja (ISO 4762)", "countersink", "avellanado (ISO 10642)", "tapped", "roscado", "nutTrap", "tuerca cautiva", "heatInsert", "inserto térmico", "selfTapping", "autorroscante"), "clearance");
                Choice("fit", "Ajuste (ISO 273)", Options("fine", "fino", "medium", "medio", "coarse", "basto"), "medium");
                Choice("end", "Profundidad", Options("throughAll", "pasante", "blind", "ciega"), "throughAll");
                Expr("depth", "Profundidad (mm)", "10");
                Choice("thread", "Rosca (si es roscado)", Threads, "cosmetic");
                Expr("threadDepth", "Profundidad de rosca (mm; vacío: la de la broca − 1,5 P)", "");
                Choice("leftHand", "Rosca a izquierdas", YesNo, "false");
                Expr("clearance", "Holgura radial de la rosca (mm; impresa: holgura_rosca)", "");
                Expr("nutClearance", "Holgura de la tuerca (mm; impresa: 2*holgura_ajuste)", "");
                break;
            case FeatureKinds.Sweep:
                Choice("sketch", "Perfil (boceto cerrado)", sketches, "");
                Choice("op", "Operación", Ops, "add");
                Choice("mode", "Trayectoria", Options("path", "un boceto o aristas", "helix", "hélice (muelle, rosca)"), "path");
                // Solo los campos del modo elegido: los de hélice no hacen nada en una trayectoria, ni al revés.
                if (f.Param("mode") == "helix")
                {
                    Ref("axis", "Eje de la hélice", axes);
                    Expr("pitch", "Paso de la hélice (mm)", "5");
                    Choice("helixEnd", "Largo de la hélice por", Options("turns", "vueltas", "height", "alto"), "turns");
                    if (f.Param("helixEnd") == "height") Expr("height", "Alto (mm)", "25");
                    else Expr("turns", "Vueltas", "5");
                    Choice("leftHand", "A izquierdas", YesNo, "false");
                    Expr("taper", "Conicidad (°)", "");
                    Choice("reverse", "Hélice al revés", YesNo, "false");
                    Expr("endScale", "Escala al final (1: perfil constante)", "1");
                    break;
                }
                Choice("path", "Boceto de la trayectoria", sketches, "");
                Ref("pathEdges", "O aristas de la pieza (elíjalas en el 3D)", NoChoices);
                Choice("orientation", "Orientación del perfil", Options("follow", "sigue la trayectoria", "frenet", "Frenet", "binormal", "binormal fija"), "follow");
                if (f.Param("orientation") == "binormal") Ref("binormal", "Binormal fija", axes);
                Choice("transition", "Esquinas vivas", Options("transformed", "transformadas", "round", "redondas", "right", "en ángulo recto"), "transformed");
                Expr("endScale", "Escala al final (1: perfil constante)", "1");
                Expr("twist", "Torsión a lo largo (°)", "");
                Choice("guide", "Curva guía (boceto)", [("", "—"), .. sketches], "");
                Ref("guideEdges", "O aristas guía (elíjalas en el 3D)", NoChoices);
                Choice("guideMode", "La guía", Options("orient", "orienta el perfil", "border", "va por su borde (lo escala)"), "orient");
                break;
            case FeatureKinds.Loft:
            {
                var chosen = Sections(f);
                IReadOnlyList<(string, string)> withNone = [("", "—"), .. sketches];
                for (int i = 0; i <= chosen.Count; i++)
                    list.Add(new PartField($"sections#{i.ToString(CultureInfo.InvariantCulture)}", i < chosen.Count ? $"Sección {(i + 1).ToString(Es)}" : "Añadir sección", PartFieldKind.Choice, i < chosen.Count ? chosen[i] : "", withNone));
                Choice("op", "Operación", Ops, "add");
                Choice("ruled", "Reglado (caras rectas entre secciones)", YesNo, "false");
                Ref("startPoint", "Punto al principio", points);
                Ref("endPoint", "Punto al final", points);
                break;
            }
            case FeatureKinds.Thread:
                Ref("face", "Cara cilíndrica (eje o agujero)", faceChoices);
                Choice("mode", "Tipo", Threads, "cosmetic");
                Choice("size", "Métrica", [("auto", "la de la cara"), .. HoleTable.Default.Rows.Select(r => (r.Size, $"{r.Size} × {r.Pitch.ToString(Es)}")), ("custom", "a mano")], "auto");
                Expr("diameter", "Diámetro nominal (mm, a mano)", "");
                Expr("pitch", "Paso (mm, a mano)", "");
                Expr("length", "Largo (mm; vacío: toda la cara)", "");
                Expr("offset", "Desfase desde el extremo (mm)", "");
                Choice("reverse", "Desde el otro extremo", YesNo, "false");
                Choice("leftHand", "A izquierdas", YesNo, "false");
                Expr("clearance", "Holgura radial (mm, impresa en FDM)", "");
                break;
            case FeatureKinds.Combine:
                Choice("op", "Combinación", Options("add", "sumar", "cut", "restar", "intersect", "intersecar"), "add");
                Ref("target", "Cuerpo principal", bodyChoices);
                Ref("bodies", "Cuerpos que combina (vacío: los demás)", bodyChoices);
                Choice("keepTools", "Conservar los cuerpos que combina", YesNo, "false");
                break;
            case FeatureKinds.Split:
                Ref("plane", "Plano de corte", [.. planes, .. faceChoices]);
                Ref("face", "O una cara (su superficie; manda sobre el plano)", faceChoices);
                Expr("offset", "Desfase del plano (mm)", "");
                Choice("flip", "Darle la vuelta", YesNo, "false");
                Choice("keep", "Conservar", Options("both", "los dos lados", "below", "el de abajo", "above", "el de arriba"), "both");
                Ref("bodies", "Cuerpos que parte (vacío: todos)", bodyChoices);
                break;
            case FeatureKinds.MoveBody:
                Ref("bodies", "Cuerpos (vacío: todos)", bodyChoices);
                Expr("dx", "Mover en X (mm)", "0");
                Expr("dy", "Mover en Y (mm)", "0");
                Expr("dz", "Mover en Z (mm)", "0");
                Ref("axis", "Eje de giro", axes);
                Expr("angle", "Giro (°)", "");
                Choice("copy", "Copiar (deja el original)", YesNo, "false");
                break;
            case FeatureKinds.LinearPattern:
                Choice("features", "Operación a repetir", tools, "");
                Ref("direction", "Dirección", axes);
                Expr("count", "Copias", "2");
                Expr("spacing", "Separación (mm)", "10");
                Ref("direction2", "Segunda dirección", axes);
                Expr("count2", "Copias en la segunda", "1");
                Expr("spacing2", "Separación en la segunda (mm)", "10");
                Expr("skip", "Saltar (números de copia)", "");
                break;
            case FeatureKinds.CircularPattern:
                Choice("features", "Operación a repetir", tools, "");
                Ref("axis", "Eje", axes);
                Expr("count", "Copias", "4");
                Expr("angle", "Ángulo total (°)", "360");
                Expr("skip", "Saltar (números de copia)", "");
                break;
            case FeatureKinds.Mirror:
                Choice("features", "Operación a repetir", tools, "");
                Choice("body", "Todo el cuerpo", YesNo, "false");
                Ref("plane", "Plano de simetría", [.. planes, .. faceChoices]);
                break;
            case FeatureKinds.Rib:
                Choice("sketch", "Boceto con la línea", sketches, "");
                Expr("thickness", "Espesor (mm)", "3");
                Choice("side", "Lado", Options("mid", "centrado", "left", "izquierda", "right", "derecha"), "mid");
                Choice("direction", "Dirección", Options("parallel", "paralela al boceto", "normal", "normal al boceto"), "parallel");
                Choice("flip", "Material al otro lado", YesNo, "false");
                break;
            case FeatureKinds.Plane:
                Choice("mode", "Tipo", Options("offset", "desfase", "angle", "en ángulo", "midplane", "plano medio", "threePoints", "por tres puntos", "tangent", "tangente"), "offset");
                Ref("plane", "Plano de partida", [.. planes, .. faceChoices]);
                Ref("points", "Tres puntos (vértices en el 3D)", NoChoices);
                Ref("planes", "Dos planos (plano medio)", [.. planes, .. faceChoices]);
                Ref("face", "Cara cilíndrica (tangente)", faceChoices);
                Expr("distance", "Distancia (mm)", "10");
                Expr("angle", "Ángulo (°)", "45");
                Choice("flip", "Darle la vuelta", YesNo, "false");
                break;
            case FeatureKinds.Axis:
                Choice("mode", "Tipo", Options("edge", "arista o cara", "twoPoints", "dos puntos", "twoPlanes", "dos planos"), "edge");
                Ref("ref", "Arista o cara cilíndrica (en el 3D)", faceChoices);
                Ref("points", "Dos puntos (vértices en el 3D)", NoChoices);
                Ref("planes", "Dos planos", [.. planes, .. faceChoices]);
                break;
            case FeatureKinds.Point:
                Choice("mode", "Tipo", Options("coordinates", "coordenadas", "ref", "en la pieza", "center", "centro de arco"), "coordinates");
                Ref("ref", "Vértice, arista o cara (en el 3D)", faceChoices);
                Expr("x", "X (mm)", "0");
                Expr("y", "Y (mm)", "0");
                Expr("z", "Z (mm)", "0");
                break;
        }
        return list;
    }

    /// <summary>
    /// Qué se elige en el 3D para esa referencia y si es una lista (cada clic suma, y volver a pulsar lo mismo lo quita):
    /// aristas sueltas, vértices de un plano o un eje, la cara o el vértice de «hasta», la arista del eje o el vértice del punto.
    /// </summary>
    public static (PickKind Kind, bool Multi) PickFor(Feature f, string key)
    {
        ArgumentNullException.ThrowIfNull(f);
        return key switch
        {
            "edges" => (PickKind.Edge, true),
            "points" => (PickKind.Vertex, true),
            "faces" => (PickKind.Face, true),
            "planes" => (PickKind.Face, true),
            "upTo" => (f.Param("end") == "upToVertex" ? PickKind.Vertex : PickKind.Face, false),
            "pathEdges" or "guideEdges" => (PickKind.Edge, true),
            "bodies" => (PickKind.Face, true),
            "binormal" => (PickKind.Edge, false),
            "startPoint" or "endPoint" => (PickKind.Vertex, false),
            "upTo2" => (f.Param("end2") == "upToVertex" ? PickKind.Vertex : PickKind.Face, false),
            "ref" => (f.Kind == FeatureKinds.Point ? PickKind.Vertex : PickKind.Edge, false),
            _ => (PickKind.Face, false),
        };
    }

    /// <summary>La lista de referencias tras elegir <paramref name="picked"/>: si es una lista, la suma o la quita; si no, la sustituye.</summary>
    public static TopoRef[] WithPicked(Feature f, string key, TopoRef picked, bool multi)
    {
        ArgumentNullException.ThrowIfNull(f);
        ArgumentNullException.ThrowIfNull(picked);
        if (!multi) return [picked];
        var list = f.RefList(key).ToList();
        int at = list.FindIndex(r => Key(r) == Key(picked));
        if (at >= 0) list.RemoveAt(at);
        else list.Add(picked);
        return [.. list];
    }

    /// <summary>
    /// La operación tras elegir <paramref name="value"/> en el desplegable de una referencia: «—» (vacío) la quita; en una lista
    /// (cuerpos, caras) la suma o la quita como un clic en el 3D; si no, la sustituye. null si la clave no es de ninguna referencia.
    /// </summary>
    public static Feature? WithRefChoice(Feature f, string key, string value, IEnumerable<(TopoRef Ref, string Text)> known)
    {
        ArgumentNullException.ThrowIfNull(f);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0) return f.WithoutRef(key);
        if (FromKey(value, known) is not { } r) return null;
        var (_, multi) = PickFor(f, key);
        return f.WithRefs(key, WithPicked(f, key, r, multi));
    }

    /// <summary>El rayo del visor (metros, y arriba) en el marco de la pieza (mm, z arriba), deshaciendo la pose de la instancia.</summary>
    public static (Point3d Origin, Point3d Direction) ToPart(Ray ray, Pose pose)
    {
        Matrix4x4.Invert(MechanicsMesh.World(pose), out var inverse);
        var o = System.Numerics.Vector3.Transform(ray.Origin, inverse);
        var d = System.Numerics.Vector3.TransformNormal(ray.Direction, inverse);
        return (new Point3d(o.X * 1000, -o.Z * 1000, o.Y * 1000), new Point3d(d.X, -d.Z, d.Y));
    }

    /// <summary>
    /// El parámetro que cambia un campo del inspector: el de su clave o, en las secciones de un recubrimiento
    /// (<c>sections#2</c>), la lista entera con esa sección cambiada, añadida o quitada («—»).
    /// </summary>
    public static (string Key, string Value) ParamFor(Feature f, string fieldKey, string value)
    {
        ArgumentNullException.ThrowIfNull(f);
        ArgumentNullException.ThrowIfNull(fieldKey);
        ArgumentNullException.ThrowIfNull(value);
        if (!fieldKey.StartsWith("sections#", StringComparison.Ordinal)) return (fieldKey, value);
        int i = int.Parse(fieldKey["sections#".Length..], CultureInfo.InvariantCulture);
        var list = Sections(f);
        if (value.Length == 0)
        {
            if (i < list.Count) list.RemoveAt(i);
        }
        else if (i < list.Count) list[i] = value;
        else list.Add(value);
        return ("sections", string.Join(",", list));
    }

    /// <summary>
    /// Los bocetos de un barrido nuevo por lo que dibujan, no por el orden en que se hicieron: perfil, el elegido o el último con un
    /// contorno cerrado; trayectoria, el último de los demás que sea una sola cadena (abierta, o cerrada sin agujeros).
    /// </summary>
    public static (string? Profile, string? Path) SweepSketches(PartDefinition part, string? selected)
    {
        ArgumentNullException.ThrowIfNull(part);
        var shapes = part.Active.Where(f => f.Kind == FeatureKinds.Sketch && f.Sketch is not null).Reverse().Select(f => (f.Id, Shape: SketchProfiles.Build(f.Sketch!))).ToList();
        string? profile = shapes.Any(s => s.Id == selected && s.Shape.Regions.Count > 0) ? selected : shapes.FirstOrDefault(s => s.Shape.Regions.Count > 0).Id;
        string? path = shapes.FirstOrDefault(s => s.Id != profile && s.Shape is { Chains.Count: 1, Regions.Count: 0 } or { Chains.Count: 0, Regions: [{ Holes.Count: 0 }] }).Id;
        return (profile, path);
    }

    /// <summary>Las operaciones que eligen cuerpos: solo para ellas se listan (y solo si hay más de uno).</summary>
    public static bool ChoosesBodies(Feature f) => f is not null && f.Kind is FeatureKinds.Combine or FeatureKinds.Split or FeatureKinds.MoveBody;

    /// <summary>
    /// Los cuerpos de una pieza de varios cuerpos, cada uno por su primera cara y su caja, para elegirlos en el inspector. La caja y
    /// no el volumen: integrar un sólido con caras B-spline (una rosca modelada) en el hilo de la interfaz la bloquea.
    /// </summary>
    public static IEnumerable<(TopoRef Ref, string Text)> NamedBodies(PartRegenerator regenerator, PartDefinition part, NamedShape body)
    {
        ArgumentNullException.ThrowIfNull(regenerator);
        ArgumentNullException.ThrowIfNull(body);
        var k = regenerator.Kernel;
        int n = k.Count(body.Shape, SubshapeKind.Solid);
        if (n < 2) yield break;
        for (int i = 1; i <= n; i++)
        {
            var faces = k.Adjacent(body.Shape, SubshapeKind.Solid, i, SubshapeKind.Face);
            if (faces.Length == 0) continue;
            var size = k.SubshapeBounds(body.Shape, SubshapeKind.Solid, i).Size;
            yield return (TopoRef.OfBody(regenerator.FaceRef(body, faces[0])), string.Create(Es, $"Cuerpo {i} · {Describe(body.Names[faces[0] - 1], part)} ({size.X:0.#} × {size.Y:0.#} × {size.Z:0.#} mm)"));
        }
    }

    /// <summary>La clave de lista de una referencia: «origin/xy», «F3/plane» o el nombre de la cara.</summary>
    public static string Key(TopoRef r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return r.Faces is { Count: > 0 } ? r.ToString() : $"{r.Feature}/{r.Role}{(r.Entity is null ? "" : "/" + r.Entity)}{(r.Instance > 0 ? "#" + r.Instance.ToString(CultureInfo.InvariantCulture) : "")}";
    }

    /// <summary>La referencia de una clave de lista (origen, operación de referencia o una de las caras ofrecidas).</summary>
    public static TopoRef? FromKey(string key, IEnumerable<(TopoRef Ref, string Text)> faces)
    {
        ArgumentNullException.ThrowIfNull(faces);
        foreach (var (r, _) in faces) if (Key(r) == key) return r;
        var parts = key.Split('/');
        return parts.Length switch
        {
            2 => new TopoRef { Feature = parts[0], Role = parts[1] },
            3 when parts[1] == "sheet-panel" => new TopoRef { Feature = parts[0], Role = parts[1], Entity = parts[2] },
            _ => null,
        };
    }

    /// <summary>Las caras planas y cilíndricas del cuerpo con su nombre legible, para elegirlas en el inspector.</summary>
    public static IEnumerable<(TopoRef Ref, string Text)> NamedFaces(PartRegenerator regenerator, PartDefinition part, NamedShape body)
    {
        ArgumentNullException.ThrowIfNull(regenerator);
        ArgumentNullException.ThrowIfNull(body);
        for (int i = 1; i <= body.Names.Length; i++)
        {
            var info = regenerator.Kernel.Face(body.Shape, i);
            if (info.Type is not (SurfaceType.Plane or SurfaceType.Cylinder)) continue;
            yield return (regenerator.FaceRef(body, i), string.Create(Es, $"{Describe(body.Names[i - 1], part)} ({(info.Type == SurfaceType.Plane ? "plana" : "cilíndrica")}, {info.Area:0} mm²)"));
        }
    }

    /// <summary>«Extrusión 1 · tapa final», «Extrusión 1 · lado S1.L2», «Patrón lineal 1 · copia 2».</summary>
    public static string Describe(TopoName n, PartDefinition part)
    {
        ArgumentNullException.ThrowIfNull(part);
        string feature = part.Find(n.Feature)?.Name ?? n.Feature;
        string role = n.Role switch
        {
            "cap-start" => "tapa inicial",
            "cap-end" => "tapa final",
            "side" => "lado " + n.Entity,
            "fillet" => "redondeo",
            "chamfer" => "chaflán",
            "shell-inner" => "cara interior",
            "hole" => "agujero " + n.Entity,
            "copy" => "copia " + n.Instance.ToString(CultureInfo.InvariantCulture),
            "split" => (n.Entity == "below" ? "corte (abajo)" : "corte (arriba)") + (n.Instance > 0 ? $" del cuerpo {(n.Instance + 1).ToString(CultureInfo.InvariantCulture)}" : ""),
            "thread" => "rosca " + n.Entity,
            "sheet-top" => "lámina " + n.Entity + " (arriba)",
            "sheet-bottom" => "lámina " + n.Entity + " (abajo)",
            "sheet-edge" => "canto " + n.Entity,
            "sheet-bend" => "doblez " + n.Entity,
            "hinge" => "bisagra viva",
            "flat" => "desarrollo",
            _ => n.Role,
        };
        return $"{feature} · {role}";
    }

    // --- 3D ---

    private static readonly Vector4 Printed = new(0.42f, 0.62f, 0.86f, 1);

    /// <summary>0xRRGGBB como color del visor.</summary>
    public static Vector4 Rgb(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);

    /// <summary>El color de la pieza (su Appearance, «#RRGGBB»), o null para el de serie.</summary>
    public static Vector4? Appearance(Unicomp.Core.Cad.PartDefinition part) =>
        Unicomp.Core.Cad.FaceColorMap.ParseHex(part?.Appearance) is { } rgb ? Rgb(rgb) : null;

    /// <summary>
    /// La teselación del kernel (mm, z arriba como en el CAD) como malla del visor (metros, y arriba como el resto de la escena:
    /// el plano XY del CAD es el suelo).
    /// </summary>
    public static TriangleMesh ToMesh(SolidMesh mesh, Vector4? color = null, IReadOnlyList<int>? faceColors = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var c = color ?? Printed;
        var positions = new Vec3[mesh.VertexCount];
        var normals = new Vec3[mesh.VertexCount];
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            positions[i] = new Vec3(mesh.Positions[3 * i], mesh.Positions[3 * i + 2], -mesh.Positions[3 * i + 1]) * 0.001f;
            normals[i] = new Vec3(mesh.Normals[3 * i], mesh.Normals[3 * i + 2], -mesh.Normals[3 * i + 1]);
        }
        var colors = Enumerable.Repeat(c, mesh.VertexCount).ToArray();
        // Colores de cara de un STEP (C8.1): los vértices son de una sola cara, así que se tiñen por el triángulo que los usa.
        if (faceColors is not null)
            for (int t = 0; t < mesh.TriangleCount; t++)
                if (mesh.TriangleFaces[t] - 1 is int f && f >= 0 && f < faceColors.Count && faceColors[f] >= 0)
                    for (int k = 0; k < 3; k++) colors[mesh.Indices[3 * t + k]] = Rgb(faceColors[f]);
        var result = new TriangleMesh(positions, normals, colors, [.. mesh.Indices.Select(i => (uint)i)]);
        // Las caras del kernel para el búfer de identificadores (resaltar y elegir con el ratón, relaciones exactas).
        Canvas.Logic.IdBuffer.Register(result, [.. mesh.TriangleFaces.Select(f => f - 1)]);
        return result;
    }
}
