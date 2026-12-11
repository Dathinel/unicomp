// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.App.Services.Capture;

/// <summary>
/// Argumentos de <c>--capturar &lt;montaje.unicomp|guia.json&gt; &lt;carpeta&gt; [--vista az,el] [--acercar ref] [--simular s]</c>:
/// la vista en grados (giro horizontal y elevación), la pieza a encuadrar y los segundos simulados antes de medir.
/// </summary>
public sealed record CaptureOptions(string Input, string Output, float? Azimuth = null, float? Elevation = null, string? ZoomTo = null, double Seconds = 0.5)
{
    public const string Flag = "--capturar";
    public const string Usage = "Uso: Unicomp.exe --capturar <montaje.unicomp|guia.json> <carpeta-de-salida> [--vista <az,el en grados>] [--acercar <referencia>] [--simular <segundos>]";
    public const double MaxSeconds = 60;

    public bool IsGuide => Input.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>null</c> sin <see cref="Flag"/>. Con él, las opciones; si algo no vale, <paramref name="error"/> lo dice (y las
    /// opciones llegan igual cuando al menos se sabe la carpeta donde dejar el motivo). Con argumentos que sobran o una
    /// entrada que no es montaje ni guía no se sabe: lo probable es que una ruta con espacios llegara partida.
    /// </summary>
    public static CaptureOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        error = null;
        int at = IndexOf(args, Flag);
        if (at < 0)
        {
            // «--capturar,a,b» en un solo argumento (comillas mal puestas): es un error, no una orden de abrir la ventana a la vista.
            if (args.Any(a => a.StartsWith(Flag, StringComparison.OrdinalIgnoreCase))) error = Usage;
            return null;
        }

        // Una ruta vacía (variable sin valor en el script que llama) haría lanzar a GetFullPath.
        if (at + 2 >= args.Count || IsOption(args[at + 1]) || IsOption(args[at + 2])
            || string.IsNullOrWhiteSpace(args[at + 1]) || string.IsNullOrWhiteSpace(args[at + 2]))
        {
            error = Usage;
            return null;
        }

        var options = new CaptureOptions(Path.GetFullPath(args[at + 1]), Path.GetFullPath(args[at + 2]));
        if (!options.IsGuide && !options.Input.EndsWith(".unicomp", StringComparison.OrdinalIgnoreCase))
        {
            // Sin opciones: si la entrada no vale, la «carpeta» puede ser otro trozo de una ruta partida, y no se escribe en ella.
            error = $"La entrada debe ser un montaje .unicomp o una guía .json: {options.Input}";
            return null;
        }

        HashSet<int> used = [at, at + 1, at + 2];
        if (Value(args, "--vista", used, ref error) is { } view)
        {
            string[] parts = view.Split(',');
            if (parts.Length == 2 && Number(parts[0]) is { } azimuth && Number(parts[1]) is { } elevation)
            {
                options = options with { Azimuth = (float)azimuth, Elevation = (float)Math.Clamp(elevation, -89, 89) };
            }
            else
            {
                error = $"--vista espera «giro,elevación» en grados (p. ej. 35,30) y llegó «{view}».";
            }
        }

        if (Value(args, "--acercar", used, ref error) is { } reference)
        {
            options = options with { ZoomTo = reference };
        }

        if (Value(args, "--simular", used, ref error) is { } seconds)
        {
            if (Number(seconds.Replace(',', '.')) is { } s && s >= 0 && s <= MaxSeconds)
            {
                options = options with { Seconds = s };
            }
            else
            {
                error = $"--simular espera segundos entre 0 y {MaxSeconds} y llegó «{seconds}».";
            }
        }

        // Lo que nadie leyó (una ruta con espacios partida, «--simula 5»): capturar a medias o en otra carpeta es peor que no capturar.
        for (int i = 0; i < args.Count; i++)
        {
            if (!used.Contains(i) && !args[i].Equals("--visible", StringComparison.OrdinalIgnoreCase))
            {
                error = $"No se entiende «{args[i]}». {Usage}";
                return null;
            }
        }

        return options;
    }

    private static bool IsOption(string arg) => arg.StartsWith("--", StringComparison.Ordinal);

    private static int IndexOf(IReadOnlyList<string> args, string name)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    private static string? Value(IReadOnlyList<string> args, string name, HashSet<int> used, ref string? error)
    {
        int at = IndexOf(args, name);
        if (at < 0)
        {
            return null;
        }

        used.Add(at);
        if (at + 1 < args.Count && !IsOption(args[at + 1]))
        {
            used.Add(at + 1);
            return args[at + 1];
        }

        error = $"{name} necesita un valor. {Usage}";
        return null;
    }

    private static double? Number(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
}
