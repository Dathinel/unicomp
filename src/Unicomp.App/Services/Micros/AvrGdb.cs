// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.Core.Debug;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// El gdb de los AVR (F9): <c>avr-gdb</c> de la cadena avr-gcc 16.1 de ZakKemble (GPL-3, herramienta externa que Unicomp no
/// redistribuye; ver legal.md), que el núcleo arduino:avr no trae. Se busca en <c>UNICOMP_AVR_GDB</c> y en
/// <c>.entorno\avr-gcc\*\bin\avr-gdb.exe</c> (el de <c>UNICOMP_ENTORNO</c> o el del árbol, hacia arriba desde el exe).
/// </summary>
[SupportedOSPlatform("windows")]
public static class AvrGdb
{
    public const string Exe = "avr-gdb.exe";

    /// <summary>La ruta del exe, o null si no está.</summary>
    public static string? Find(string? entorno = null, string? startFolder = null)
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_AVR_GDB") is { Length: > 0 } set && File.Exists(set)) return set;
        var roots = new List<string>();
        entorno ??= Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
        if (!string.IsNullOrWhiteSpace(entorno)) roots.Add(entorno.Trim());
        for (var dir = new DirectoryInfo(startFolder ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent) roots.Add(Path.Combine(dir.FullName, ".entorno"));
        foreach (string root in roots)
        {
            string tools = Path.Combine(root, "avr-gcc");
            if (!Directory.Exists(tools)) continue;
            string? best = Directory.EnumerateDirectories(tools).Select(d => Path.Combine(d, "bin", Exe)).Where(File.Exists)
                .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (best is not null) return best;
        }
        return null;
    }

    /// <summary>Arranca avr-gdb con MI dentro del Job Object de los micros (muere con Unicomp).</summary>
    public static (GdbMiSession Session, Process Process) Start(string exe, McuJobObject? job = null)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (string a in (string[])["--interpreter=mi3", "-nx", "-q"]) start.ArgumentList.Add(a);
        var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar avr-gdb.");
        job?.TryAssign(process);
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return (new GdbMiSession(process.StandardOutput, process.StandardInput), process);
    }
}
