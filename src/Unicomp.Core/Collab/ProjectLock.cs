// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json;

namespace Unicomp.Core.Collab;

/// <summary>Quién tiene abierto el proyecto: alias, color, la instancia de Unicomp, desde cuándo y su último latido.</summary>
public sealed record ProjectLockInfo(string Alias, string Color, string Instance, DateTimeOffset Since, DateTimeOffset Heartbeat);

/// <summary>
/// Candado de carpeta compartida (§8.5): <c>equipo/abierto-por.json</c> con el alias y un latido cada 30 s. Quien abre un proyecto
/// que otra instancia tiene con el latido vivo lo abre en solo lectura («Ana lo tiene abierto desde las 10:42»); un latido de más
/// de 90 s es de una instancia que se cerró mal y se puede tomar. No es un cerrojo del sistema (OneDrive no lo respeta): avisa.
/// </summary>
public static class ProjectLock
{
    public const string FileName = "equipo/abierto-por.json";
    public static readonly TimeSpan Beat = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Stale = TimeSpan.FromSeconds(90);

    /// <summary>Toma el candado si está libre, es suyo o está caducado (null); si lo tiene otra instancia viva, devuelve quién.</summary>
    public static ProjectLockInfo? Acquire(string projectFolder, TeamIdentity? who, string instance, DateTimeOffset now) =>
        // Mirar y tomar de una vez (cerrojo de archivo): dos que llegan a la vez nunca ganan los dos; el segundo ve al primero.
        Gate(projectFolder, () =>
        {
            var current = Read(projectFolder);
            if (current is not null && current.Instance != instance && now - current.Heartbeat < Stale) return current;
            Write(projectFolder, new ProjectLockInfo(who?.Alias ?? "Sin alias", who?.Color ?? "#808080", instance,
                current?.Instance == instance ? current.Since : now, now));
            return null;
        });

    /// <summary>El latido: true si el candado sigue siendo de esta instancia (y lo renueva); false si otra lo tomó.</summary>
    public static bool Heartbeat(string projectFolder, string instance, DateTimeOffset now) => Gate(projectFolder, () =>
    {
        var current = Read(projectFolder);
        // Sin archivo (alguien lo borró) el candado ya no es de nadie: quien late lo vuelve a tomar con su identidad (Acquire).
        if (current is null || current.Instance != instance) return false;
        Write(projectFolder, current with { Heartbeat = now });
        return true;
    });

    /// <summary>
    /// Quién tiene viva la carpeta si no es esta instancia (para no guardar encima con «Guardar como» desde otro proyecto), o null.
    /// </summary>
    public static ProjectLockInfo? HeldByOther(string projectFolder, string instance, DateTimeOffset now) =>
        Read(projectFolder) is { } holder && holder.Instance != instance && now - holder.Heartbeat < Stale ? holder : null;

    /// <summary>Lo suelta al cerrar el proyecto, si es suyo.</summary>
    public static void Release(string projectFolder, string instance) => Gate(projectFolder, () =>
    {
        if (Read(projectFolder)?.Instance == instance) File.Delete(PathOf(projectFolder));
        return 0;
    });

    // Poca espera: se mira desde el hilo de la interfaz (como mucho medio segundo si otra instancia lo está tocando).
    private static T Gate<T>(string projectFolder, Func<T> body) => AtomicFile.Exclusive(PathOf(projectFolder), body, attempts: 25);

    /// <summary>Quién lo tiene, o null; un archivo dañado cuenta como libre (se reescribe al tomarlo).</summary>
    public static ProjectLockInfo? Read(string projectFolder)
    {
        string path = PathOf(projectFolder);
        if (!File.Exists(path)) return null;
        try
        {
            // Sin reintentos: se mira desde la interfaz, y un archivo sin permiso no deja de serlo esperando.
            var info = JsonSerializer.Deserialize(AtomicFile.Read(path, patient: false), CollabJsonContext.Default.ProjectLockInfo);
            return info?.Instance is null || info.Alias is null || info.Color is null ? null : info;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Ilegible (dañado o sin permiso): no se sabe de nadie; tomarlo lo reescribe si se puede.
            return null;
        }
    }

    /// <summary>Sin reintentos: se escribe desde el hilo de la interfaz y una carpeta que no deja escribir no puede congelarla.</summary>
    private static void Write(string projectFolder, ProjectLockInfo info)
    {
        try
        {
            AtomicFile.Write(PathOf(projectFolder), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(info, CollabJsonContext.Default.ProjectLockInfo) + "\n"), patient: false);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new IOException($"No se puede escribir {FileName}: {e.Message}", e);
        }
    }

    private static string PathOf(string projectFolder) => Path.Combine(projectFolder, "equipo", "abierto-por.json");
}
