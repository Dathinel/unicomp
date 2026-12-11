// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Lo del ensamblaje que va a «Comprobaciones» (diseno-cad.md §4.6 y D-014 regla 9): una relación que no se cumple o no se puede
/// aplicar y una interferencia entre piezas quedan en rojo y bloquean Fabricar; el resumen de grados de libertad y de holgura, en verde.
/// </summary>
public static class AssemblyChecks
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    public static List<CheckResult> From(MechanicsModel model, AssemblySolution? solution, InterferenceReport? interference)
    {
        ArgumentNullException.ThrowIfNull(model);
        var results = new List<CheckResult>();
        var names = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        string Name(string id) => names.GetValueOrDefault(id.Split('#')[0], id) + (id.Contains('#', StringComparison.Ordinal) ? id[id.IndexOf('#', StringComparison.Ordinal)..] : "");
        if (solution is not null && model.Mates.Count > 0)
        {
            foreach (var issue in solution.Issues)
            {
                var mate = model.Mates.FirstOrDefault(m => m.Id == issue.MateId);
                results.Add(new CheckResult($"relacion:{issue.MateId}", "Relación " + issue.MateId, mate?.B?.PartId ?? mate?.A.PartId, CheckStatus.Fail, 0, 0, "", 0, 1,
                    "", issue.Message, "Corrija o quite la relación (o la pieza que falta).", "resolvedor de ensamblaje (§4.6)"));
            }
            if (solution.Issues.Count == 0)
            {
                var moving = solution.Bodies.Where(b => b.Degrees > 0 && b.Degrees < 6).Select(b => $"{b.Name}: {b.Text}").ToList();
                results.Add(new CheckResult("relaciones", "Relaciones", null, CheckStatus.Pass, 0, 0, CheckResult.AssemblyUnit, 0, 1, "",
                    $"{SpanishNumbers.Count(model.Mates.Count, "relación cumplida", "relaciones cumplidas")}; {(solution.Degrees == 1 ? "queda" : "quedan")} {SpanishNumbers.Count(solution.Degrees, "grado", "grados")} de libertad" + (moving.Count > 0 ? $" ({string.Join("; ", moving)})" : ""), "", "resolvedor de ensamblaje (§4.6)"));
            }
        }
        if (interference is not null)
        {
            // shortcut: el 3D deja planas las pestañas de las láminas con dobleces (el cartón; plegar en el 3D llega con C5), así que lo que
            // choca con una de ellas va en ámbar, no en rojo. Al plegar en C5 vuelve a rojo como los demás.
            var folded = model.Parts.Where(p => p.Profile?.Paths.Any(x => x.Layer == Fabrication.Layer.Fold) == true).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            // Lo que no se puede medir (una malla abierta: se cortan pero no hay volumen) o lo que se mete dentro de una unión declarada
            // entre las dos (un pegado, un remache, un tornillo apretado: el ajuste es la unión) va en ámbar, con el motivo; lo demás, en rojo.
            var joints = model.Joints.Where(j => j.Kind != JointKind.Contact).ToList();
            string? JointOf(string a, string b) => joints.FirstOrDefault(j => j.Parts.Contains(a) && j.Parts.Contains(b)) is { } j ? (j.Name.Length > 0 ? j.Name : j.Id) : null;
            foreach (var c in interference.Interferences)
            {
                string pa = c.A.Split('#')[0], pb = c.B.Split('#')[0];
                string? flap = new[] { pa, pb }.FirstOrDefault(folded.Contains);
                string? reason = flap is not null ? $"{names.GetValueOrDefault(flap, flap)} lleva dobleces y el 3D deja sus pestañas planas"
                    : double.IsNaN(c.Volume) ? "una de las dos mallas está abierta: se cortan, pero el volumen común no se puede medir"
                    : JointOf(pa, pb) is { } joint ? $"se meten dentro de la unión «{joint}», que las junta" : null;
                results.Add(reason is null
                    ? new CheckResult($"choque:{c.A}:{c.B}", $"Choque {Name(c.A)} – {Name(c.B)}", c.A.Split('#')[0], CheckStatus.Fail, c.Volume, 0, "mm³", 0, 1,
                        string.Create(Es, $"({c.At.X:0.#}; {c.At.Y:0.#}; {c.At.Z:0.#}) mm"), c.Text(Name), "Mueva una de las dos, acórtela o abra un agujero; un ajuste a presión mete menos de 0,05 mm.", "interferencias (§4.6)")
                    : new CheckResult($"choque:{c.A}:{c.B}", $"Solape {Name(c.A)} – {Name(c.B)}", flap ?? pa, CheckStatus.Warning, double.IsNaN(c.Volume) ? 0 : c.Volume, 0, CheckResult.AssemblyUnit, 0, 1, "",
                        $"{c.Text(Name)}: {reason}", flap is not null ? "Compruebe en la plantilla que la pestaña dobla sobre la otra pieza; el 3D aún no pliega (C5)."
                            : "Compruébelo a mano: mire el solape en el 3D (o cierre la malla) y, si no es el ajuste que quiere, mueva o acorte una de las dos.", "interferencias (§4.6)"));
            }
            if (!results.Any(r => r.Id.StartsWith("choque:", StringComparison.Ordinal) && r.Blocks))
            {
                string clearance = interference.MinClearance is { } min ? "; " + min.Text(Name) : "";
                results.Add(new CheckResult("choques", "Interferencias", null, CheckStatus.Pass, 0, 0, CheckResult.AssemblyUnit, 0, 1, "",
                    $"Sin choques entre piezas ({interference.Candidates} pares cerca){clearance}", "", "interferencias (§4.6)"));
            }
        }
        return results;
    }
}
