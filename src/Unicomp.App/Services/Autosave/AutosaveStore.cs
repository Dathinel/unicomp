// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Services.Autosave;

/// <summary>
/// Copias de seguridad del montaje abierto en <c>autoguardado\</c> bajo <see cref="AppDataPaths.Root"/> (diseno.md §3.8):
/// una por documento, con escritura atómica. La ventana la escribe con su temporizador si hubo cambios, la borra al
/// guardar o al descartar y, al abrir un archivo, ofrece la copia más nueva; mientras la oferta espera, esa copia se
/// aparta (<see cref="Hold"/>) para que el temporizador no la pise. Sin WinUI: las pruebas la compilan.
/// </summary>
public sealed class AutosaveStore(string folder)
{
    public const string FolderName = "autoguardado";
    private const string UnsavedName = "montaje-sin-guardar";
    private const string HeldSuffix = "-pendiente";

    public static string DefaultFolder => Path.Combine(AppDataPaths.Root, FolderName);

    public string Folder { get; } = Path.GetFullPath(folder);

    /// <summary>Minutos de los ajustes → periodo del temporizador, acotado a 1-30 como <c>AppSettings.Normalize</c>.</summary>
    public static TimeSpan Interval(int minutes) => TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 30));

    /// <summary>
    /// La copia del documento: su nombre más un hash corto de la ruta completa, para que dos <c>montaje.unicomp</c> de
    /// carpetas distintas no se pisen; sin ruta, la del montaje que nunca se guardó.
    /// </summary>
    public string PathFor(string? documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath))
        {
            return Path.Combine(Folder, UnsavedName + UnicompFile.Extension);
        }

        string full = Path.GetFullPath(documentPath);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant())))[..8];
        return Path.Combine(Folder, $"{Path.GetFileNameWithoutExtension(full)}-{hash}{UnicompFile.Extension}");
    }

    /// <summary>La copia apartada por <see cref="Hold"/>: la misma ruta con <c>-pendiente</c> antes de la extensión.</summary>
    public string HeldPathFor(string? documentPath)
    {
        string copy = PathFor(documentPath);
        return copy[..^UnicompFile.Extension.Length] + HeldSuffix + UnicompFile.Extension;
    }

    /// <summary>Escribe la copia sin dejarla a medias (temporal y reemplazo).</summary>
    public void Write(string? documentPath, Action<Stream> save) => AppDataPaths.WriteAtomic(PathFor(documentPath), save);

    /// <summary>
    /// Cuándo se escribió la copia más nueva (viva o apartada) si hay algo que recuperar: más nueva que el documento (o el
    /// documento nunca se guardó); <c>null</c> si no.
    /// </summary>
    public DateTime? NewerCopy(string? documentPath)
    {
        DateTime? written = null;
        foreach (string copy in new[] { PathFor(documentPath), HeldPathFor(documentPath) })
        {
            if (File.Exists(copy) && File.GetLastWriteTime(copy) is var time && (written is null || time > written))
            {
                written = time;
            }
        }

        return written is { } w && (documentPath is null || DocumentTime(documentPath) is not { } saved || w > saved) ? w : null;
    }

    /// <summary>Cuándo se guardó el documento: el archivo, o el último archivo que cambió en un proyecto en carpeta.</summary>
    private static DateTime? DocumentTime(string path) =>
        Directory.Exists(path) ? Core.Serialization.UnicompFolder.LastWriteTime(path) : File.Exists(path) ? File.GetLastWriteTime(path) : null;

    /// <summary>Al ofrecer la copia: se aparta para que el temporizador siga escribiendo la viva sin pisarla hasta Recuperar o Descartar.</summary>
    public void Hold(string? documentPath)
    {
        try
        {
            string copy = PathFor(documentPath);
            if (File.Exists(copy))
            {
                File.Move(copy, HeldPathFor(documentPath), overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sin apartar, la oferta sigue con la copia viva; como mucho el temporizador la renueva.
        }
    }

    /// <summary>Recuperar: la apartada vuelve a ser la copia viva (sigue valiendo si la app cae antes del siguiente autoguardado) y devuelve su ruta para leerla.</summary>
    public string Restore(string? documentPath)
    {
        string copy = PathFor(documentPath), held = HeldPathFor(documentPath);
        if (File.Exists(held))
        {
            File.Move(held, copy, overwrite: true);
        }

        return copy;
    }

    /// <summary>Descartar la oferta: solo la apartada; la viva, con lo editado desde que se abrió, se queda.</summary>
    public void DiscardHeld(string? documentPath) => Delete(HeldPathFor(documentPath));

    /// <summary>Guardado o «No guardar»: la viva y la apartada.</summary>
    public void Discard(string? documentPath)
    {
        Delete(PathFor(documentPath));
        Delete(HeldPathFor(documentPath));
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Una copia que no se deja borrar se volverá a ofrecer; no hay que parar lo que la persona hacía.
        }
    }
}
