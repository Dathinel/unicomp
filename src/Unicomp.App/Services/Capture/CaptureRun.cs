// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Services.Capture;

/// <summary>Lo que <c>--capturar</c> hace sin WinUI: abrir el montaje o rejugar la guía y escribir los textos (medidas, avisos, resumen).</summary>
public static class CaptureRun
{
    public const string PerspectiveFile = "perspectiva.png";
    public const string TopFile = "cenital.png";
    public const string SchematicFile = "esquema.svg";
    public const string WarningsFile = "avisos.txt";
    public const string MeasurementsFile = "medidas.txt";
    public const string SummaryFile = "resumen.txt";

    /// <summary>Margen horizontal alrededor de la pieza de <c>--acercar</c>, para ver el cableado que le llega.</summary>
    public const float ZoomMargin = 0.012f;

    /// <summary>
    /// Abre el montaje o rejuega la guía entera sobre la sesión y espera a sus avisos. Devuelve lo que no fue bien al abrir
    /// (piezas que el catálogo no reconoce, guía que no se pudo terminar) o <c>null</c>; lo ilegible lanza.
    /// </summary>
    public static string? Open(EditorSession session, CaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        if (!File.Exists(options.Input))
        {
            throw new FileNotFoundException($"No existe {options.Input}.");
        }

        string? problem;
        if (options.IsGuide)
        {
            var guide = GuideJson.ReadFile(options.Input);
            // GuideJson acepta «steps» vacío: eso no es una guía, y sin pasos GuideReplay no espera al análisis antes de leer el progreso.
            if (guide.Steps.Count == 0)
            {
                throw new InvalidDataException($"No es una guía (no tiene pasos): {options.Input}");
            }

            foreach (var step in guide.Steps.Where(s => s.DefinitionId is not null))
            {
                session.Views.Catalog.Get(step.DefinitionId!);
            }

            int reached = GuideReplay.Run(session, guide);
            var progress = session.GuideProgress;
            problem = progress is not null && progress.Complete && reached == guide.Steps.Count - 1 && progress.Extra.Count == 0
                ? null
                : $"La guía «{guide.Title}» se quedó en el paso {reached + 1} de {guide.Steps.Count} (falta: {Join(progress?.Missing)}; sobra: {Join(progress?.Extra)}).";
            if (problem is not null && session.Notice is { } notice) problem += " " + notice;
        }
        else
        {
            using (var stream = File.OpenRead(options.Input))
            {
                session.Load(stream);
            }

            problem = session.Notice;
        }

        // Sin fantasma ni selección: las capturas enseñan el montaje, no el último gesto.
        session.Cancel();
        session.SelectReference(null);
        session.Analysis.Wait();
        return problem;
    }

    /// <summary>Caja de la pieza colocada con un margen alrededor; <c>null</c> si esa referencia no está en el montaje.</summary>
    public static Aabb? BoundsOf(EditorSession session, string reference)
    {
        ArgumentNullException.ThrowIfNull(session);
        var instance = session.Instances().FirstOrDefault(i => !i.Ghost && i.Reference.Equals(reference, StringComparison.OrdinalIgnoreCase));
        if (instance is null || session.Views.Catalog.Find(instance.DefinitionId)?.Bounds is not { } bounds)
        {
            return null;
        }

        var box = bounds.Placed(instance.World);
        var margin = new Vec3(ZoomMargin, 0, ZoomMargin);
        return new Aabb(Vector3.From(box.Min.ToNumerics() - margin), Vector3.From(box.Max.ToNumerics() + margin));
    }

    /// <summary>Los pines del circuito agrupados por nodo eléctrico, en orden de nodo (0 = tierra).</summary>
    public static IReadOnlyList<(int Node, IReadOnlyList<PinRef> Pins)> Nets(Circuit circuit, ComponentCatalog catalog, CircuitNodes nodes)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(nodes);
        return [.. circuit.Components
            .SelectMany(c => catalog.Get(c.DefinitionId).Pins.Select(p => new PinRef(c.Reference, p.Name)))
            .GroupBy(nodes.Node)
            .OrderBy(g => g.Key)
            .Select(g => (g.Key, (IReadOnlyList<PinRef>)[.. g]))];
    }

    /// <summary>
    /// Sin conectar: los pines del grupo son todos de la misma pieza, así que no llegan a ninguna otra (un pin al aire, o
    /// varios que la pieza une por dentro). Vale también para la tierra: la masa de la fuente sin cable es un pin suelto.
    /// </summary>
    private static bool IsLoose((int Node, IReadOnlyList<PinRef> Pins) net) => net.Pins.All(p => p.Component == net.Pins[0].Component);

    /// <summary>medidas.txt: una línea por red con su tensión y sus pines, los pines sueltos y la corriente y el estado de cada pieza.</summary>
    public static string Measurements(Circuit circuit, ComponentCatalog catalog, SimulationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var nets = Nets(circuit, catalog, snapshot.Nodes);
        var loose = nets.Where(IsLoose).SelectMany(n => n.Pins).ToList();
        List<string> lines =
        [
            $"simulados_s: {Number(snapshot.Time)}",
            $"convergio: {YesNo(snapshot.Converged)}",
            "",
            "# Redes: tensión respecto a la red 0 (tierra) y pines que la forman",
            .. nets.Where(n => !IsLoose(n) || n.Node == 0).Select(n => $"red {n.Node}: {Measurement.Format(snapshot.Voltage(n.Node), "V")} | {string.Join(", ", n.Pins)}{(IsLoose(n) ? " (sin conectar)" : "")}"),
            "",
            $"# Pines sin conectar: {loose.Count}",
            string.Join(", ", loose),
            "",
            "# Piezas: corriente y estado",
        ];
        foreach (var c in circuit.Components)
        {
            List<string> parts = [snapshot.Currents.TryGetValue(c.Reference, out double amps) ? Measurement.Format(amps, "A") : "sin corriente (sin modelo de dos terminales)"];
            if (snapshot.Leds.TryGetValue(c.Reference, out var led))
            {
                parts.Add(led.State switch { LedState.On => "LED encendido", LedState.Overload => "LED en sobrecorriente", LedState.Burnt => "LED quemado", _ => "LED apagado" });
            }

            if (snapshot.Burns.TryGetValue(c.Reference, out var burn)) parts.Add(burn.Message(c.Reference));
            if (snapshot.Overheated.Contains(c.Reference)) parts.Add("al rojo (por encima de su máximo)");
            lines.Add($"{c.Reference} ({c.DefinitionId}): {string.Join(" · ", parts)}");
        }

        return string.Join("\n", lines) + "\n";
    }

    /// <summary>avisos.txt: un aviso por línea, con severidad, código y pieza.</summary>
    public static string Warnings(IReadOnlyList<CircuitWarning> warnings)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        return warnings.Count == 0
            ? "sin avisos\n"
            : string.Join("\n", warnings.Select(w => $"{SeverityText(w.Severity)} {w.Code} {w.ComponentId}{(w.PinId is { } pin ? "." + pin : "")}: {w.Message}")) + "\n";
    }

    /// <summary>
    /// Captura sin problemas (código 0): abrió bien, la pieza de <c>--acercar</c> estaba y la simulación convergió. Sin
    /// converger las medidas no valen (con matriz singular salen todas a cero), así que es código 2 aunque se haya capturado.
    /// </summary>
    public static bool Clean(SimulationSnapshot snapshot, string? openError, string? zoomError)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return openError is null && zoomError is null && snapshot.Converged;
    }

    /// <summary>resumen.txt de una captura hecha: «correcto» solo si es <see cref="Clean"/>.</summary>
    public static string Summary(EditorSession session, CaptureOptions options, SimulationSnapshot snapshot, string? openError, string? zoomError, long milliseconds)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        var views = session.Views;
        var nets = Nets(views.Circuit, views.Catalog, snapshot.Nodes);
        List<string> lines =
        [
            $"resultado: {(Clean(snapshot, openError, zoomError) ? "correcto" : "con problemas")}",
            $"entrada: {options.Input}",
            $"tipo: {(options.IsGuide ? "guía" : "montaje")}",
            $"errores_al_abrir: {openError ?? "ninguno"}",
            $"piezas: {views.Circuit.Components.Count} ({string.Join(", ", views.Circuit.Components.Select(c => $"{c.Reference} {c.DefinitionId}"))})",
            $"piezas_sin_sitio: {(session.Unplaced.Count == 0 ? "ninguna" : string.Join(", ", session.Unplaced))}",
            $"cables: {views.Layout.Wires.Count} en el montaje, {views.Circuit.Wires.Count} en el circuito",
            $"redes: {nets.Count(n => !IsLoose(n))} que unen dos o más piezas; {nets.Where(IsLoose).Sum(n => n.Pins.Count)} pines sin conectar",
            $"avisos: {session.Warnings.Count} ({session.Warnings.Count(w => w.Severity == Severity.Error)} errores)",
            $"simulacion: {Number(snapshot.Time)} s, convergió {YesNo(snapshot.Converged)}",
        ];
        if (session.Guide is { } guide)
        {
            lines.Add($"guia: «{guide.Title}», paso {session.GuideStep + 1} de {guide.Steps.Count}, completa {YesNo(session.GuideProgress?.Complete == true)}");
        }

        if (options.ZoomTo is { } zoom)
        {
            lines.Add($"acercar: {zoomError ?? zoom}");
        }

        lines.Add($"ms: {milliseconds.ToString(CultureInfo.InvariantCulture)}");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// El motivo de un fallo para resumen.txt. Lo previsible (no existe, no se deja leer, no es una guía, pieza que no está
    /// en el catálogo) ya trae un mensaje claro y va en una línea; solo lo inesperado lleva el tipo y la pila.
    /// </summary>
    public static string Reason(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException or KeyNotFoundException
            ? ex.Message
            : ex.ToString();
    }

    /// <summary>
    /// resumen.txt de una captura que no se pudo hacer. Quita lo que hubiera de una captura anterior (o de esta, a medias):
    /// unas imágenes y medidas de otro montaje junto a un resumen de error se toman por las de este.
    /// </summary>
    public static void WriteFailure(string output, string reason)
    {
        Directory.CreateDirectory(output);
        foreach (string stale in (string[])[PerspectiveFile, TopFile, SchematicFile, WarningsFile, MeasurementsFile])
        {
            try
            {
                File.Delete(Path.Combine(output, stale));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Abierto en un visor: se queda, pero el resumen de error se escribe igual.
            }
        }

        File.WriteAllText(Path.Combine(output, SummaryFile), $"resultado: error\nmotivo: {reason}\n");
    }

    private static string Join(IReadOnlyList<string>? items) => items is { Count: > 0 } ? string.Join("; ", items) : "nada";

    private static string YesNo(bool value) => value ? "sí" : "no";

    private static string Number(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static string SeverityText(Severity severity) => severity switch { Severity.Error => "error", Severity.Warning => "aviso", _ => "nota" };
}
