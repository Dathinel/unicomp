// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Thumbnails;
using Unicomp.App.Shell;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Views.Canvas;

/// <summary>
/// Miniaturas del catálogo: cada pieza sola en tres cuartos, 64×64 con fondo transparente, pintadas por
/// <see cref="Assembly3DView.RenderComponent"/> en lotes de <see cref="ThumbnailCache.BatchBudget"/> por tic de
/// <c>CompositionTarget.Rendering</c> (sin hilos de fondo: el dispositivo es del hilo de la interfaz) y guardadas por <see cref="ThumbnailCache"/>.
/// </summary>
internal sealed class Thumbnails
{
    public const int Size = 64;

    private readonly Assembly3DView _view;
    private readonly Dictionary<string, ImageSource> _sources = [];
    private bool _ticking;
    private bool _busy;

    public Thumbnails(Assembly3DView view, string folder)
    {
        _view = view;
        Cache = new ThumbnailCache(folder, EditorServices.LibraryDirectory, RenderPngAsync);
    }

    public ThumbnailCache Cache { get; }

    /// <summary>La miniatura de la pieza: de la caché, o pintada en los próximos cuadros; <c>null</c> sin GLB o si no se pudo pintar.</summary>
    public async Task<ImageSource?> GetOrRender(ComponentDefinition definition)
    {
        Task<string?> pending = Cache.GetOrRender(definition);
        if (Cache.Pending > 0)
        {
            Hook(true);
        }

        if (await pending is not { } path)
        {
            return null;
        }

        // XAML lee y decodifica el PNG por su cuenta cuando un Image lo muestra (sin flujo gestionado que guardar vivo).
        if (!_sources.TryGetValue(path, out var source))
        {
            _sources[path] = source = new BitmapImage(new Uri(path));
        }

        return source;
    }

    /// <summary>El GLB cambió: la próxima petición de esa pieza se pinta de nuevo.</summary>
    public void Invalidate(string glbPath) => Cache.Invalidate(glbPath);

    private Task<byte[]?> RenderPngAsync(ComponentDefinition definition, string glbHash)
    {
        try
        {
            // PngWriter y no PngImage: el BitmapEncoder de WinRT, llamado decenas de veces seguidas entre cuadros bajo Native AOT,
            // mataba la app con un error «stowed» (0xC000027B) sin excepción gestionada; el PNG propio es síncrono y no toca WinRT.
            return Task.FromResult<byte[]?>(PngWriter.Encode(_view.RenderComponent(definition, Size, glbHash), Size, Size));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // Un GLB roto deja su pieza sin miniatura, no para la cola.
            App.WriteError(ex.ToString());
            return Task.FromResult<byte[]?>(null);
        }
    }

    private void Hook(bool on)
    {
        if (on == _ticking)
        {
            return;
        }

        _ticking = on;
        if (on) CompositionTarget.Rendering += OnRendering; else CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        if (_busy || !_view.Ready)
        {
            return;
        }

        _busy = true;
        UiTask.Run(async () =>
        {
            try
            {
                await Cache.RenderBatch(ThumbnailCache.BatchBudget);
            }
            finally
            {
                _busy = false;
                if (Cache.Pending == 0) Hook(false);
            }
        });
    }
}
