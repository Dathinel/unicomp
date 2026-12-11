// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Bench.Logic;

/// <summary>Los textos de la pestaña Micro del banco (F1.6): programa, estado, puerto TCP y lo que enseña el monitor serie.</summary>
public static class SerialMonitorText
{
    /// <summary>Lo más que enseña el monitor: las últimas líneas (el resto sigue guardado en la simulación).</summary>
    public const int ShownChars = 16 * 1024;

    public static string Program(string? sketch, int micros) =>
        micros == 0 ? "El montaje no tiene ningún ESP32."
        : sketch is null ? "Sin programa: elige su sketch (.ino)."
        : $"Programa: {Path.GetFileName(sketch.TrimEnd('\\', '/'))}";

    /// <summary>El estado de la compilación y, con el micro en marcha, dónde se llega a su 3333 desde el PC.</summary>
    public static string Status(string? status, int? port, bool running)
    {
        string tcp = port is { } p && running ? $"TCP 127.0.0.1:{p} → 3333 del micro" : "";
        return string.Join(" · ", new[] { status ?? "", tcp }.Where(s => s.Length > 0));
    }

    /// <summary>Desde cuánto sin latido se avisa de que el micro no responde (el plazo para darlo por colgado es de 5 s).</summary>
    public static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(1);

    /// <summary>«U1 no responde…» si lleva más de <see cref="SilentAfter"/> sin latir con una corrida suelta; null si va bien.</summary>
    public static string? Silent(string micro, TimeSpan silence) =>
        silence < SilentAfter ? null : $"{micro} no responde (sin latido hace {silence.TotalSeconds:0} s): «Cerrarlo» lo cierra";

    public static string Tab(string? micro, string serial) =>
        micro is null ? "Micro" : serial.Length == 0 ? $"Micro · {micro}" : $"Micro · {micro} · {serial.Count(c => c == '\n')} líneas";

    /// <summary>La cola del texto, desde el principio de una línea.</summary>
    public static string Shown(string serial)
    {
        ArgumentNullException.ThrowIfNull(serial);
        if (serial.Length <= ShownChars) return serial;
        int start = serial.Length - ShownChars;
        int line = serial.IndexOf('\n', start);
        return line >= 0 && line + 1 < serial.Length ? serial[(line + 1)..] : serial[start..];
    }
}
