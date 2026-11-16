using System.Globalization;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>Un dato que falta antes de exportar un plano (diseno-mecanica.md §7.5) y el valor que se propone.</summary>
public sealed record DrawingQuestion(string Field, string Label, string Proposed, IReadOnlyList<string>? Choices = null);

/// <summary>
/// El diálogo «antes de exportar» (§7.5, M3.7): pide solo lo que falta. Material, espesor real (de una lámina), acabado, cantidad,
/// tolerancia general y los campos obligatorios del cajetín (título, número y el alias de quien dibujó). Con todo lleno no pregunta.
/// </summary>
public static class DrawingQuestions
{
    public const string Material = "material", Thickness = "thickness", Finish = "finish", Quantity = "quantity", Tolerance = "tolerance",
        Title = "title", Number = "number", Author = "author";

    public static List<DrawingQuestion> Missing(MechanicsModel model, DrawingSheet sheet, MaterialLibrary materials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(materials);
        var q = new List<DrawingQuestion>();
        var part = model.Parts.FirstOrDefault(p => p.Id == sheet.PartId);
        var lib = materials.With(model.Materials);
        if (part is not null)
        {
            if (part.Kind != PartKind.Commercial && lib.Find(part.MaterialId ?? "") is null)
                q.Add(new DrawingQuestion(Material, "Material", "", [.. lib.Materials.Select(m => m.Id)]));
            if (part.Kind == PartKind.Sheet && sheet.MeasuredThickness is null)
                q.Add(new DrawingQuestion(Thickness, "Espesor real medido (mm)", part.NominalThickness.ToString("0.###", SpanishNumbers.Culture)));
            if (part.Finish.Trim().Length == 0)
                q.Add(new DrawingQuestion(Finish, "Acabado", part.Process switch { Process.Fdm => "Tal como sale de la impresora", Process.Laser => "Bordes de corte láser", _ => "" }));
            if (sheet.Quantity is null)
                q.Add(new DrawingQuestion(Quantity, "Cantidad", part.Quantity.ToString(CultureInfo.InvariantCulture)));
        }
        if (GeneralTolerance.ClassOf(sheet.GeneralTolerance) is null)
            q.Add(new DrawingQuestion(Tolerance, "Tolerancia general", model.GeneralTolerance.Length > 0 ? model.GeneralTolerance : "ISO 2768-m",
                ["ISO 2768-f", "ISO 2768-m", "ISO 2768-c", "ISO 2768-v"]));
        if (sheet.Fields.Title.Trim().Length == 0) q.Add(new DrawingQuestion(Title, "Título", part?.Name ?? ""));
        if (sheet.Fields.Number.Trim().Length == 0) q.Add(new DrawingQuestion(Number, "Número de plano", "UC-" + (part?.Id ?? sheet.Id)));
        // El alias nunca se propone desde el perfil del equipo (§7.4): lo escribe el alumno.
        if (sheet.Fields.Author.Trim().Length == 0) q.Add(new DrawingQuestion(Author, "Dibujó (alias)", ""));
        return q;
    }

    /// <summary>Aplica las respuestas: material, acabado van a la pieza; lo demás, al plano. Devuelve los errores de lo que no se entendió.</summary>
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
        foreach (var (field, raw) in answers)
        {
            string v = raw.Trim();
            if (v.Length == 0) continue;
            switch (field)
            {
                case Material when pi >= 0:
                    if (lib.Find(v) is null) errors.Add($"No hay material «{v}» en la biblioteca.");
                    else model.Parts[pi] = model.Parts[pi] with { MaterialId = v };
                    break;
                case Finish when pi >= 0:
                    model.Parts[pi] = model.Parts[pi] with { Finish = v };
                    break;
                case Thickness:
                    if (double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && t > 0 && t < 1000) sheet = sheet with { MeasuredThickness = t };
                    else errors.Add($"Espesor «{v}»: escriba un número en mm.");
                    break;
                case Quantity:
                    if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0) sheet = sheet with { Quantity = n };
                    else errors.Add($"Cantidad «{v}»: escriba un entero mayor que 0.");
                    break;
                case Tolerance:
                    if (GeneralTolerance.ClassOf(v) is null) errors.Add($"Tolerancia «{v}»: use ISO 2768-f, -m, -c o -v.");
                    else sheet = sheet with { GeneralTolerance = v };
                    break;
                case Title: sheet = sheet with { Fields = sheet.Fields with { Title = v } }; break;
                case Number: sheet = sheet with { Fields = sheet.Fields with { Number = v } }; break;
                case Author: sheet = sheet with { Fields = sheet.Fields with { Author = v } }; break;
            }
        }
        model.Sheets[si] = sheet;
        return errors;
    }

    /// <summary>
    /// Lo que impide exportar (§8, último punto): un campo obligatorio vacío o una cota huérfana. No hay forma de saltárselo.
    /// </summary>
    public static List<string> Blockers(MechanicsModel model, DrawingSheet sheet, MaterialLibrary materials, DrawingPage? page)
    {
        var list = Missing(model, sheet, materials).Select(q => $"Falta «{q.Label}».").ToList();
        if (page is not null) list.AddRange(page.Orphans);
        return list;
    }
}
