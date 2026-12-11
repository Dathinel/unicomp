// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Reflection;
using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>
/// Carga las DLL nativas desde su subcarpeta junto al ejecutable (<c>occt\</c> y <c>manifold\</c>, diseno-cad.md §2.3; <c>wasmtime\</c>).
/// Se cargan por ruta completa, así Windows encuentra sus dependencias (TK*.dll, manifold.dll) en la misma carpeta.
/// </summary>
internal static class NativeLibraries
{
    internal const string Occt = "unicomp_occt";
    internal const string Manifold = "manifoldc";
    /// <summary>Wasmtime (diseno-micros-fisica.md §4.3): la DLL de <c>build\obtener-wasmtime.ps1</c> en <c>wasmtime\</c>.</summary>
    internal const string Wasmtime = "wasmtime";
    /// <summary>El motor de física (diseno-micros-fisica.md §5.1), en <c>jolt\</c>.</summary>
    internal const string Jolt = "unicomp_jolt";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (nint Handle, string? Error)> Loaded = new(StringComparer.Ordinal);
    private static bool resolverSet;

    /// <summary>Tiempo que tardó en cargarse cada biblioteca la primera vez (para experimentos.md).</summary>
    internal static readonly Dictionary<string, TimeSpan> LoadTimes = new(StringComparer.Ordinal);

    internal static string Folder(string library) => Path.Combine(AppContext.BaseDirectory, library switch { Occt => "occt", Manifold => "manifold", Jolt => "jolt", _ => library });

    /// <summary>Carga la biblioteca si hace falta; devuelve null si está, o el motivo en español si no se pudo.</summary>
    internal static string? Ensure(string library)
    {
        lock (Gate)
        {
            if (!resolverSet)
            {
                NativeLibrary.SetDllImportResolver(typeof(NativeLibraries).Assembly, Resolve);
                resolverSet = true;
            }
            if (Loaded.TryGetValue(library, out var known)) return known.Error;
            string path = Path.Combine(Folder(library), library + ".dll");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            (nint, string?) entry = !File.Exists(path)
                ? (0, library switch
                {
                    Wasmtime => $"Falta {path}: Wasmtime no está instalado (build\\obtener-wasmtime.ps1).",
                    Jolt => $"Falta {path}: el motor de física no está instalado (build\\compilar-jolt.ps1).",
                    _ => $"Falta {path}: el kernel del CAD no está instalado (build\\compilar-occt.ps1).",
                })
                : NativeLibrary.TryLoad(path, out nint handle)
                    ? (handle, null)
                    : (0, $"No se pudo cargar {path} (¿falta una DLL de la que depende?).");
            LoadTimes[library] = clock.Elapsed;
            Loaded[library] = entry;
            return entry.Item2;
        }
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name is not (Occt or Manifold or Wasmtime or Jolt)) return 0;
        lock (Gate) return Loaded.TryGetValue(name, out var entry) ? entry.Handle : 0;
    }
}
