// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>Un dato que falta antes de exportar un plano (diseno-mecanica.md §7.5) y el valor que se propone.</summary>
public sealed record DrawingQuestion(string Field, string Label, string Proposed, IReadOnlyList<string>? Choices = null);

/// <summary>
/// El diálogo «antes de exportar» (§7.5, M3.7): pide solo lo que falta o no se ha confirmado. Material y acabado (si faltan), espesor real
/// (de una lámina) y cantidad (hasta confirmarlos); el kerf para el láser; relleno, perímetros y orientación para FDM; la tolerancia general
/// y los campos obligatorios del cajetín (título, número y el alias de quien dibujó). Lo que se responde va a la pieza o al montaje, que
/// es la única verdad (D-001, D-018): el plano solo guarda que se confirmó. Con todo lleno no pregunta.
/// </summary>
public static class DrawingQuestions
{
    public const string Material = "material", Thickness = "thickness", Finish = "finish", Quantity = "quantity", Tolerance = "tolerance",
        Title = "title", Number = "number", Author = "author", Kerf = "kerf", Infill = "infill", Perimeters = "perimeters", Orientation = "orientation";

    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    /// <summary>Las orientaciones de impresión: el eje de la pieza que queda hacia arriba en la cama.</summary>
    public static readonly IReadOnlyList<(string Text, Vector3 Up)> Orientations =
        [("+z", new(0, 0, 1)), ("−z", new(0, 0, -1)), ("+x", new(1, 0, 0)), ("−x", new(-1, 0, 0)), ("+y", new(0, 1, 0)), ("−y", new(0, -1, 0))];

    /// <summary>La impresión de una pieza FDM: la suya o, sin ajustes propios, <see cref="PrintSettings.Default"/>.</summary>
    public static PrintSettings PrintOf(MechPart part) => part.Print ?? PrintSettings.Default;

    public static List<DrawingQuestion> Missing(MechanicsModel model, DrawingSheet sheet, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(materials);
        var q = new List<DrawingQuestion>();
        var part = model.Parts.FirstOrDefault(p => p.Id == sheet.PartId);
        var lib = materials.With(model.Materials);
        bool Open(string field) => !sheet.Confirmed.Contains(field);
        if (part is not null)
        {
            bool made = part.Kind != PartKind.Commercial;
            if (made && MechanicsBom.MaterialOf(part, lib, commercials) is null)
                q.Add(new DrawingQuestion(Material, "Material", "", [.. lib.Materials.Select(m => m.Id)]));
            if (part.Kind == PartKind.Sheet && Open(Thickness))
                q.Add(new DrawingQuestion(Thickness, "Espesor real medido (mm)", Num(StrengthChecks.RealThickness(model, part))));
            if (part.Finish.Trim().Length == 0)
                q.Add(new DrawingQuestion(Finish, "Acabado", part.Process switch { Process.Fdm => "Tal como sale de la impresora", Process.Laser => "Bordes de corte láser", _ => "" }));
            if (Open(Quantity))
                q.Add(new DrawingQuestion(Quantity, "Cantidad", part.Quantity.ToString(CultureInfo.InvariantCulture)));
            if (made && part.Process == Process.Laser && Open(Kerf))
                q.Add(new DrawingQuestion(Kerf, "Kerf del láser (mm, del montaje)", Num(model.Kerf)));
            if (made && part.Process == Process.Fdm)
            {
                var print = PrintOf(part);
                if (Open(Infill)) q.Add(new DrawingQuestion(Infill, "Relleno (%)", Num(print.Infill)));
                if (Open(Perimeters)) q.Add(new DrawingQuestion(Perimeters, "Perímetros", print.Perimeters.ToString(CultureInfo.InvariantCulture)));
                if (Open(Orientation))
                    q.Add(new DrawingQuestion(Orientation, "Orientación (eje de la pieza hacia arriba en la cama)", OrientationText(print.BuildDirection) ?? "", [.. Orientations.Select(o => o.Text)]));
            }
        }
        if (GeneralTolerance.ClassOf(sheet.GeneralTolerance) is null)
            q.Add(new DrawingQuestion(Tolerance, "Tolerancia general", GeneralTolerance.ClassOf(model.GeneralTolerance) is not null ? model.GeneralTolerance : "ISO 2768-m",
                ["ISO 2768-f", "ISO 2768-m", "ISO 2768-c", "ISO 2768-v"]));
        if (sheet.Fields.Title.Trim().Length == 0) q.Add(new DrawingQuestion(Title, "Título", part?.Name ?? (sheet.Group is { } g ? "Conjunto " + g : "Conjunto")));
        if (sheet.Fields.Number.Trim().Length == 0) q.Add(new DrawingQuestion(Number, "Número de plano", "UC-" + (part?.Id ?? sheet.Id)));
        // El alias nunca se propone desde el perfil del equipo (§7.4): lo escribe el alumno.
        if (sheet.Fields.Author.Trim().Length == 0) q.Add(new DrawingQuestion(Author, "Dibujó (alias)", ""));
        return q;
    }

    private static string Num(double v) => v.ToString("0.###", Es);

    private static string? OrientationText(Vector3 up)
    {
        foreach (var (text, axis) in Orientations)
            if (Math.Abs(up.X - axis.X) < 1e-4 && Math.Abs(up.Y - axis.Y) < 1e-4 && Math.Abs(up.Z - axis.Z) < 1e-4) return text;
        return null;
    }

    private static bool TryNumber(string v, out double x) =>
        double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out x) && double.IsFinite(x);

    /// <summary>
    /// Aplica las respuestas: material, espesor real, acabado, cantidad e impresión van a la pieza; el kerf, al montaje; la tolerancia y
    /// el cajetín, al plano. Cada campo aceptado queda confirmado en el plano. Devuelve los errores de lo que no se entendió.
    /// </summary>
    public static List<string> Apply(MechanicsModel model, string sheetId, IReadOnlyDictionary<string, string> answers, MaterialLibrary materials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(materials);
        var errors = new List<string>();
        int si = model.Sheets.FindIndex(s => s.Id == sheetId);
        if (si < 0) return ["El plano ya no está."];
        var sheet = model.Sheets[si];
        int pi = model.Parts.FindIndex(p => p.Id == sheet.PartId);
        var lib = materials.With(model.Materials);
        var confirmed = sheet.Confirmed.ToList();
        void Part(Func<MechPart, MechPart> change) => model.Parts[pi] = change(model.Parts[pi]);
        foreach (var (field, raw) in answers)
        {
            string v = raw.Trim();
            if (v.Length == 0) continue;
            bool ok = true;
            switch (field)
            {
                case Material when pi >= 0:
                    if (lib.Find(v) is null) ok = Error($"No hay material «{v}» en la biblioteca.");
                    else Part(p => p with { MaterialId = v });
                    break;
                case Finish when pi >= 0:
                    Part(p => p with { Finish = v });
                    break;
                case Thickness when pi >= 0:
                    if (TryNumber(v, out double t) && t > 0 && t < 1000)
                    {
                        // Si coincide con lo que ya da la pieza (una expresión «T+0.2», p. ej.), la expresión se queda.
                        if (Math.Abs(t - StrengthChecks.RealThickness(model, model.Parts[pi])) > 1e-9)
                            Part(p => p with { Thickness = Math.Abs(t - p.NominalThickness) < 1e-9 ? null : t.ToString("0.####", CultureInfo.InvariantCulture) });
                    }
                    else ok = Error($"Espesor «{v}»: escriba un número en mm.");
                    break;
                case Quantity when pi >= 0:
                    if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is > 0 and <= 100000)
                    {
                        int copies = model.Parts[pi].Copies?.Count ?? 0;
                        if (copies > n - 1) ok = Error($"Cantidad {n}: la pieza tiene {copies + 1} copias colocadas en el ensamble; quite las que sobran primero.");
                        else Part(p => p with { Quantity = n });
                    }
                    else ok = Error($"Cantidad «{v}»: escriba un entero mayor que 0.");
                    break;
                case Kerf:
                    if (TryNumber(v, out double k) && k is >= 0 and < 2) model.Kerf = k;
                    else ok = Error($"Kerf «{v}»: escriba los mm que quema el láser (de 0 a 2).");
                    break;
                case Infill when pi >= 0:
                    if (TryNumber(v, out double f) && f is >= 0 and <= 100) Part(p => p with { Print = PrintOf(p) with { Infill = f } });
                    else ok = Error($"Relleno «{v}»: escriba un porcentaje de 0 a 100.");
                    break;
                case Perimeters when pi >= 0:
                    if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int per) && per is >= 1 and <= 50) Part(p => p with { Print = PrintOf(p) with { Perimeters = per } });
                    else ok = Error($"Perímetros «{v}»: escriba un entero de 1 a 50.");
                    break;
                case Orientation when pi >= 0:
                    string key = v.Replace('-', '−');
                    if (Orientations.FirstOrDefault(o => o.Text == key) is { Text: not null } o) Part(p => p with { Print = PrintOf(p) with { BuildDirection = o.Up } });
                    else ok = Error($"Orientación «{v}»: elija +z, −z, +x, −x, +y o −y.");
                    break;
                case Tolerance:
                    if (GeneralTolerance.ClassOf(v) is null) ok = Error($"Tolerancia «{v}»: use ISO 2768-f, -m, -c o -v.");
                    else sheet = sheet with { GeneralTolerance = v };
                    break;
                case Title: sheet = sheet with { Fields = sheet.Fields with { Title = v } }; break;
                case Number: sheet = sheet with { Fields = sheet.Fields with { Number = v } }; break;
                case Author: sheet = sheet with { Fields = sheet.Fields with { Author = v } }; break;
                default: ok = false; break;
            }
            if (ok && !confirmed.Contains(field)) confirmed.Add(field);
        }
        model.Sheets[si] = sheet with { Confirmed = confirmed };
        return errors;

        bool Error(string message)
        {
            errors.Add(message);
            return false;
        }
    }

    /// <summary>
    /// Lo que impide exportar (§8, último punto): un campo obligatorio vacío, un dato sin confirmar, una cota huérfana o una tolerancia
    /// que no vale para su cota. No hay forma de saltárselo.
    /// </summary>
    public static List<string> Blockers(MechanicsModel model, DrawingSheet sheet, MaterialLibrary materials, CommercialLibrary commercials, DrawingPage? page)
    {
        var list = Missing(model, sheet, materials, commercials).Select(q => $"Falta «{q.Label}».").ToList();
        if (sheet.Problem() is { } problem) list.Add("El plano no vale: " + problem);
        if (page is null) return list;
        list.AddRange(page.Orphans);
        foreach (var d in page.Dimensions.Where(d => !d.Orphan && !ToleranceText.IsValid(d.Tolerance, d.Value)))
            list.Add($"La tolerancia «{d.Tolerance}» de la cota {d.Text()} ({ViewAxes.Label(d.View)}) no vale para {d.Value.ToString("0.##", Es)} mm: cámbiela o quítela.");
        return list;
    }
}
