// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Documents;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;

namespace Unicomp.App.Tests.Documents;

public sealed class DocumentSessionReview9Tests
{
    [Fact]
    public async Task N10_la_escritura_lenta_devuelve_el_control_al_hilo_que_guarda()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var file = new CodeFile("enlazado.ino", new CodeDocument(), write: (_, _) =>
        {
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(5));
        });
        var saving = Task.Run(async () =>
        {
            var pending = file.SaveAsync();
            returned.SetResult();
            await pending;
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Same(returned.Task, await Task.WhenAny(returned.Task, Task.Delay(500)));
        }
        finally { release.Set(); await saving; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task N10_el_codigo_lento_comparte_el_tope_y_su_fallo_tardio_se_observa(bool onlyCode)
    {
        var code = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int notices = 0, documents = 0;
        var saving = DocumentSavePipeline.RunAsync(async () =>
        {
            await code.Task;
            if (!onlyCode) documents++;
            return SaveOutcome.Saved;
        }, new CloseBudget(TimeSpan.FromMilliseconds(50)), () => notices++, e => error.SetResult(e));
        try
        {
            Assert.Same(saving, await Task.WhenAny(saving, Task.Delay(500)));
            Assert.Null(await saving);
            Assert.Equal(1, notices);
            Assert.Equal(0, documents);
            var failure = new IOException("La carpeta enlazada no responde.");
            code.SetException(failure);
            Assert.Same(failure, await error.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            code.TrySetResult();
            try { await saving; } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData(-60)]
    [InlineData(60)]
    public async Task N11_el_drenaje_ignora_saltos_del_reloj_civil(int seconds)
    {
        var clock = new JumpClock();
        var queue = new SerialWork(clock);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t1 = queue.Enqueue(() => first.Task);
        var drain = queue.DrainAsync(seconds < 0 ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5));
        var t2 = queue.Enqueue(() => second.Task);
        clock.Jump(seconds, seconds < 0 ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromMilliseconds(20));
        first.SetResult();
        try
        {
            if (seconds < 0)
            {
                Assert.Same(drain, await Task.WhenAny(drain, Task.Delay(600)));
                Assert.False(await drain);
            }
            else
            {
                await t1;
                await Task.Delay(50);
                second.SetResult();
                Assert.True(await drain);
            }
        }
        finally { second.TrySetResult(); await Task.WhenAll(t1, t2, drain); }
    }

    [Fact]
    public async Task N10_editar_durante_la_escritura_no_marca_el_texto_nuevo_como_guardado()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[]? written = null;
        var document = new CodeDocument();
        document.Insert(0, "antes");
        var file = new CodeFile("enlazado.ino", document, write: (_, bytes) =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(5));
            written = bytes;
        });
        var saving = file.SaveAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            document.Insert(document.Length, " después");
        }
        finally { release.Set(); await saving; }
        Assert.Equal("antes", System.Text.Encoding.UTF8.GetString(written!));
        Assert.True(document.Modified);
        await file.SaveAsync();
        Assert.Equal("antes después", System.Text.Encoding.UTF8.GetString(written!));
        Assert.False(document.Modified);
    }

    [Fact]
    public async Task N10_el_montaje_recibe_solo_el_presupuesto_que_dejo_el_codigo()
    {
        var clock = new JumpClock();
        var budget = new CloseBudget(TimeSpan.FromSeconds(20), clock);
        var result = await DocumentSavePipeline.RunAsync(() =>
        {
            clock.Jump(0, TimeSpan.FromSeconds(19));
            Assert.Equal(TimeSpan.FromSeconds(1), budget.Remaining);
            return Task.FromResult(SaveOutcome.Saved);
        }, budget, () => Assert.Fail("No debe vencer la espera"), e => Assert.Fail(e.Message));
        Assert.Equal(SaveOutcome.Saved, result);
    }

    private sealed class JumpClock : TimeProvider
    {
        private long _ticks;
        private DateTimeOffset _utc = DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => _utc;
        public void Jump(int seconds, TimeSpan elapsed) { _utc += TimeSpan.FromSeconds(seconds); _ticks += elapsed.Ticks; }
    }
}
