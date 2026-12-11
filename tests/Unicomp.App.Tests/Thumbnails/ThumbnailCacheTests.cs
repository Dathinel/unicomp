// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Thumbnails;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Tests.Thumbnails;

public class ThumbnailCacheTests
{
    private static ComponentDefinition Definition(string id, string? file) =>
        new(id, id, "basicos", "R", [], new(ElectricalModel.None), new(SymbolKind.Resistor)) { File = file };

    private static ThumbnailCache Cache(TempDirectory dir, Func<ComponentDefinition, string, Task<byte[]?>>? render = null) =>
        new(dir.File("miniaturas"), dir.Path, render ?? ((_, _) => Task.FromResult<byte[]?>([1, 2, 3])));

    [Fact]
    public async Task Miss_renders_in_a_batch_and_a_new_cache_hits_the_disk()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("led.glb"), "glb v1");
        var led = Definition("LED_5mm_Rojo", "led.glb");
        var cache = Cache(dir);

        Task<string?> first = cache.GetOrRender(led);
        Assert.False(first.IsCompleted);
        Assert.Same(first, cache.GetOrRender(led));
        Assert.Equal(1, cache.Pending);
        await cache.RenderBatch(ThumbnailCache.BatchBudget);

        string path = (await first)!;
        Assert.Matches(@"^LED_5mm_Rojo-[0-9a-f]{16}\.png$", Path.GetFileName(path));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal((0, 1), (cache.Pending, cache.Rendered));

        var warm = Cache(dir, (_, _) => throw new InvalidOperationException("en caliente no se pinta"));
        Task<string?> again = warm.GetOrRender(led);
        Assert.True(again.IsCompletedSuccessfully);
        Assert.Equal(path, await again);
    }

    [Fact]
    public async Task Changed_glb_gets_a_new_png_and_the_old_one_goes_away()
    {
        using var dir = new TempDirectory();
        string glb = dir.File("led.glb");
        File.WriteAllText(glb, "glb v1");
        var led = Definition("LED_5mm_Rojo", "led.glb");
        var cache = Cache(dir);
        Task<string?> first = cache.GetOrRender(led);
        await cache.RenderBatch(ThumbnailCache.BatchBudget);
        string old = (await first)!;

        File.WriteAllText(glb, "glb v2");
        File.SetLastWriteTimeUtc(glb, DateTime.UtcNow.AddMinutes(1));
        Task<string?> second = cache.GetOrRender(led);
        Assert.False(second.IsCompleted);
        await cache.RenderBatch(ThumbnailCache.BatchBudget);
        string fresh = (await second)!;

        Assert.NotEqual(old, fresh);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Invalidate_rehashes_even_when_size_and_date_did_not_change()
    {
        using var dir = new TempDirectory();
        string glb = dir.File("led.glb");
        File.WriteAllText(glb, "glb v1");
        var led = Definition("LED_5mm_Rojo", "led.glb");
        var cache = Cache(dir);
        string first = cache.PathFor(led)!;
        DateTime written = File.GetLastWriteTimeUtc(glb);

        File.WriteAllText(glb, "glb v2");
        File.SetLastWriteTimeUtc(glb, written);
        Assert.Equal(first, cache.PathFor(led));
        cache.Invalidate(glb);
        Assert.NotEqual(first, cache.PathFor(led));
    }

    [Fact]
    public async Task Batch_stops_at_the_budget_and_null_renders_leave_no_png()
    {
        using var dir = new TempDirectory();
        var definitions = new List<ComponentDefinition>();
        for (int i = 0; i < 3; i++)
        {
            File.WriteAllText(dir.File($"p{i}.glb"), "glb " + i);
            definitions.Add(Definition("P" + i, $"p{i}.glb"));
        }

        var cache = Cache(dir, (d, _) => Task.FromResult<byte[]?>(d.Id == "P1" ? null : [9]));
        var tasks = definitions.Select(cache.GetOrRender).ToList();
        await cache.RenderBatch(TimeSpan.Zero);
        Assert.Equal(2, cache.Pending);
        await cache.RenderBatch(TimeSpan.FromMinutes(1));
        Assert.Equal(0, cache.Pending);

        string?[] paths = await Task.WhenAll(tasks);
        Assert.NotNull(paths[0]);
        Assert.Null(paths[1]);
        Assert.NotNull(paths[2]);
        Assert.Equal(2, Directory.GetFiles(dir.File("miniaturas"), "*.png").Length);
        Assert.Null(await cache.GetOrRender(Definition("sin_glb", null)));
        Assert.Null(await cache.GetOrRender(Definition("perdido", "no-existe.glb")));
    }
    [Fact]
    public async Task RenderBatch_respects_budget_with_slow_renderer()
    {
        using var dir = new TempDirectory();
        var definitions = new List<ComponentDefinition>();
        for (int i = 0; i < 3; i++)
        {
            File.WriteAllText(dir.File($"p{i}.glb"), "glb " + i);
            definitions.Add(Definition("P" + i, $"p{i}.glb"));
        }

        var cache = Cache(dir, async (_, _) =>
        {
            await Task.Delay(30);
            return [1, 2, 3];
        });

        foreach (var d in definitions)
        {
            _ = cache.GetOrRender(d);
        }

        Assert.Equal(3, cache.Pending);
        await cache.RenderBatch(TimeSpan.FromMilliseconds(10));

        Assert.Equal(1, cache.Rendered);
        Assert.Equal(2, cache.Pending);
    }

    [Fact]
    public async Task Failed_render_or_write_resolves_null_frees_the_request_and_the_queue_goes_on()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("p0.glb"), "glb 0");
        File.WriteAllText(dir.File("p1.glb"), "glb 1");
        File.WriteAllText(dir.File("miniaturas"), "un archivo donde iba la carpeta: Write no puede crearla");
        var throws = Definition("P0", "p0.glb");
        var unwritable = Definition("P1", "p1.glb");
        var cache = Cache(dir, (d, _) => d.Id == "P0" ? throw new IOException("disco lleno") : Task.FromResult<byte[]?>([9]));

        Task<string?> first = cache.GetOrRender(throws);
        Task<string?> second = cache.GetOrRender(unwritable);
        await cache.RenderBatch(TimeSpan.FromMinutes(1));

        Assert.Null(await first);
        Assert.Null(await second);
        Assert.Equal((0, 0), (cache.Pending, cache.Rendered));
        Task<string?> again = cache.GetOrRender(throws);
        Assert.NotSame(first, again);
        Assert.False(again.IsCompleted);
        Assert.Equal(1, cache.Pending);
    }

    [Fact]
    public async Task The_renderer_gets_the_content_hash_the_png_is_filed_under()
    {
        using var dir = new TempDirectory();
        string glb = dir.File("led.glb");
        File.WriteAllText(glb, "glb v1");
        var led = Definition("LED_5mm_Rojo", "led.glb");
        var given = new List<string>();
        var cache = Cache(dir, (_, hash) =>
        {
            given.Add(hash);
            return Task.FromResult<byte[]?>([1]);
        });

        Task<string?> first = cache.GetOrRender(led);
        await cache.RenderBatch(ThumbnailCache.BatchBudget);

        Assert.Equal([GlbHash.Of(File.ReadAllBytes(glb))], given);
        Assert.EndsWith($"-{given[0]}.png", await first);

        // La clave es el contenido: otra fecha no la cambia, otros bytes sí (la vista compara con el hash con el que subió la malla).
        File.SetLastWriteTimeUtc(glb, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(given[0], cache.HashFor(led));
        File.WriteAllText(glb, "glb v2");
        File.SetLastWriteTimeUtc(glb, DateTime.UtcNow.AddMinutes(2));
        Assert.NotEqual(given[0], cache.HashFor(led));
    }
}
