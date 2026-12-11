// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using System.Diagnostics;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Una carpeta temporal propia para un programa de fuera (arduino-cli): su TEMP y TMP apuntan ahí y se borra al acabar. arduino-cli
/// deja en TEMP carpetas con nombre de número que solo borra si termina bien; matado a mitad (Cancelar, el Job Object al cerrar
/// Unicomp) se quedaban en el TEMP de la persona (modo caos, semillas 101-103).
/// </summary>
public sealed partial class ProcessTemp : IDisposable
{
    private static readonly ConcurrentDictionary<ProcessTemp, byte> s_live = new();

    private ProcessTemp(string folder) => Folder = folder;

    public string Folder { get; }

    /// <summary>El proceso que la usa, si ya arrancó: <see cref="ReleaseAll"/> lo mata antes de borrarla.</summary>
    public Process? Process { get; set; }

    /// <summary>Crea la carpeta y se la da a <paramref name="start"/> como TEMP y TMP.</summary>
    public static ProcessTemp Give(ProcessStartInfo start, string prefix)
    {
        ArgumentNullException.ThrowIfNull(start);
        var temp = new ProcessTemp(Path.Combine(Path.GetTempPath(), $"unicomp-{prefix}-{Guid.NewGuid().ToString("N")[..12]}"));
        Directory.CreateDirectory(temp.Folder);
        start.Environment["TEMP"] = temp.Folder;
        start.Environment["TMP"] = temp.Folder;
        s_live[temp] = 0;
        return temp;
    }

    /// <summary>Borra la carpeta (con lo que haya dejado el programa); un archivo aún abierto se reintenta un momento.</summary>
    public void Dispose()
    {
        for (int i = 0; i < 10 && Directory.Exists(Folder); i++)
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }

        s_live.TryRemove(this, out _);
    }

    /// <summary>Al cerrar Unicomp: mata los programas que sigan con su carpeta y las borra todas.</summary>
    public static void ReleaseAll()
    {
        foreach (var temp in s_live.Keys)
        {
            try
            {
                if (temp.Process is { HasExited: false } process)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            temp.Dispose();
        }
    }
}
