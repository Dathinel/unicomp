// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Gpu;
using Unicomp.App.Services.Animation;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests;

public class AnimationPreviewRevisionTests
{
    [Fact]
    public async Task Invalid_take_reports_a_preview_message_and_closing_preserves_the_dialog_choice()
    {
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.EditAnimation("Toma sin archivo", model => model.Generated.Add(new()
        {
            Id = "toma", Kind = GeneratedKind.SimulationTake,
            Params = new() { ["at"] = "0", ["seconds"] = "1", ["file"] = "ausente.take" },
        }));
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = AnimationRenderLibrary.Directory });
        string? message = null;
        Task preview = AnimationPreview.RunAsync(() => { scene.Prepare(0); return Task.CompletedTask; }, text => message = text, CancellationToken.None);
        await preview;
        Assert.Contains("No se pudo preparar la vista previa", message!, StringComparison.Ordinal);
        Assert.Contains("falta su archivo", message!, StringComparison.Ordinal);
        await AnimationPreview.FinishAsync(preview);
        await AnimationPreview.FinishAsync(Task.FromException(new InvalidDataException("toma")));
        await AnimationPreview.FinishAsync(Task.FromException(new NotSupportedException("ya informado por UiTask")));
    }

    [Fact]
    public async Task Cancelled_preview_does_not_report_an_error()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await AnimationPreview.RunAsync(() => Task.FromCanceled(stop.Token), _ => Assert.Fail("No debe avisar al cancelar."), stop.Token);
    }
}
