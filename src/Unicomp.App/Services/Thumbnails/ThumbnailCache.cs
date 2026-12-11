// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Services.Thumbnails;

/// <summary>
/// Caché en disco de las miniaturas del catálogo (diseno.md §3.1): <c>miniaturas\&lt;id&gt;-&lt;hash del GLB&gt;.png</c>, así que un
/// GLB regenerado da una ruta nueva y la vieja se borra. Quien pide una recibe la ruta si ya existe o una tarea que se cumple
/// cuando <see cref="RenderBatch"/> la pinta; sin WinUI: la vista inyecta <paramref name="renderPng"/> (pieza y hash del GLB bajo el
/// que se archivará el PNG) y dispara los lotes entre cuadros, porque el dispositivo D3D es del hilo de la interfaz.
/// </summary>
public sealed class ThumbnailCache(string folder, string libraryDirectory, Func<ComponentDefinition, string, Task<byte[]?>> renderPng)
{
    /// <summary>Tiempo por lote: a 2 ms por miniatura (experimentos.md §6) caben unas 5 por cuadro sin bajar de 30 fps.</summary>
    public static readonly TimeSpan BatchBudget = TimeSpan.FromMilliseconds(10);

    private readonly Dictionary<string, (long Length, DateTime Written, string Hash)> _hashes = [];
    private readonly Dictionary<string, TaskCompletionSource<string?>> _pending = [];
    private readonly Queue<(ComponentDefinition Definition, string Path, string Hash)> _queue = new();

    /// <summary><c>miniaturas\</c> bajo <see cref="AppDataPaths.Root"/>.</summary>
    public static string DefaultFolder => Path.Combine(AppDataPaths.Root, "miniaturas");

    public string Folder { get; } = folder;

    /// <summary>Miniaturas pedidas y aún sin pintar.</summary>
    public int Pending => _queue.Count;

    /// <summary>Miniaturas pintadas por esta instancia (en caliente debe quedarse en 0).</summary>
    public int Rendered { get; private set; }

    /// <summary>Diagnóstico de la autoprueba: el ítem más lento del último lote y su tiempo (ms).</summary>
    public (string Id, double Ms)? SlowestItem { get; private set; }

    /// <summary>Hash del GLB de hoy de la pieza (<see cref="GlbHash"/>); <c>null</c> sin GLB.</summary>
    public string? HashFor(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.File is null)
        {
            return null;
        }

        string glb = Path.GetFullPath(Path.Combine(libraryDirectory, definition.File));
        return File.Exists(glb) ? HashOf(glb) : null;
    }

    /// <summary>Ruta del PNG que le toca a la pieza con su GLB de hoy, exista o no; <c>null</c> sin GLB.</summary>
    public string? PathFor(ComponentDefinition definition) => HashFor(definition) is { } hash ? PathOf(definition.Id, hash) : null;

    /// <summary>La ruta del PNG: ya hecha, o cuando un lote la pinte; <c>null</c> sin GLB o si no se pudo pintar.</summary>
    public Task<string?> GetOrRender(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        string? hash = HashFor(definition);
        string? path = hash is null ? null : PathOf(definition.Id, hash);
        if (path is null || File.Exists(path))
        {
            return Task.FromResult(path);
        }

        if (!_pending.TryGetValue(path, out var source))
        {
            source = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[path] = source;
            _queue.Enqueue((definition, path, hash!));
        }

        return source.Task;
    }

    /// <summary>Pinta pendientes hasta agotar <paramref name="budget"/> (al menos una); la vista lo llama en cada cuadro mientras haya <see cref="Pending"/>.</summary>
    public async Task RenderBatch(TimeSpan budget)
    {
        long start = Stopwatch.GetTimestamp();
        while (_queue.TryDequeue(out var item))
        {
            long itemStart = Stopwatch.GetTimestamp();
            string? result = null;
            try
            {
                byte[]? png = await renderPng(item.Definition, item.Hash);
                if (png is not null)
                {
                    Write(item.Definition.Id, item.Path, png);
                    Rendered++;
                    result = item.Path;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Disco lleno o carpeta sin permiso: la pieza se queda sin miniatura y la cola sigue.
            }
            finally
            {
                // Pase lo que pase la petición se resuelve y sale de _pending: si no, las siguientes heredarían una tarea colgada.
                _pending.Remove(item.Path, out var source);
                source?.TrySetResult(result);
            }

            double itemMs = Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds;
            if (SlowestItem is not { } slow || itemMs > slow.Ms)
            {
                SlowestItem = (item.Definition.Id, itemMs);
            }

            if (Stopwatch.GetElapsedTime(start) >= budget || itemMs >= budget.TotalMilliseconds)
            {
                return;
            }
        }
    }

    /// <summary>El GLB cambió (biblioteca regenerada): la próxima petición vuelve a leer su hash aunque conserve tamaño y fecha.</summary>
    public void Invalidate(string glbPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(glbPath);
        _hashes.Remove(Path.GetFullPath(glbPath));
    }

    private string PathOf(string id, string hash) => Path.Combine(Folder, $"{id}-{hash}.png");

    private void Write(string id, string path, byte[] png)
    {
        Directory.CreateDirectory(Folder);
        foreach (string old in Directory.GetFiles(Folder, id + "-*.png"))
        {
            if (old != path && Path.GetFileNameWithoutExtension(old).Length == id.Length + 1 + GlbHash.Chars)
            {
                File.Delete(old);
            }
        }

        // Un apagón deja el PNG anterior o el nuevo, nunca uno cortado.
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, png);
        File.Move(temp, path, overwrite: true);
    }

    private string HashOf(string glb)
    {
        var info = new FileInfo(glb);
        if (_hashes.TryGetValue(glb, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc)
        {
            return known.Hash;
        }

        string hash = GlbHash.Of(glb);
        _hashes[glb] = (info.Length, info.LastWriteTimeUtc, hash);
        return hash;
    }
}
