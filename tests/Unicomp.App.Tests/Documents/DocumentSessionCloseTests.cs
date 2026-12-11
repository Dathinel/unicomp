// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Documents;

namespace Unicomp.App.Tests.Documents;

public sealed class DocumentSessionCloseTests
{
    [Theory]
    [InlineData("Guardar")]
    [InlineData("No guardar")]
    public void N7_las_dos_etapas_del_cierre_comparten_veinte_segundos(string decision)
    {
        var clock = new ManualClock();
        var budget = new CloseBudget(TimeSpan.FromSeconds(20), clock);
        // El tiempo de la pregunta y del selector de ruta no cuenta.
        clock.Advance(TimeSpan.FromMinutes(2));
        budget.Start();
        Assert.Equal(TimeSpan.FromSeconds(20), budget.Remaining);
        clock.Advance(TimeSpan.FromSeconds(19));
        budget.Start(); // Empezar otra etapa no renueva el presupuesto.
        Assert.True(budget.Remaining == TimeSpan.FromSeconds(1), $"{decision} dejó {budget.Remaining.TotalSeconds} s para drenar");
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.Zero, budget.Remaining);
    }

    [Fact]
    public void N13_el_dialogo_tras_drenar_no_consume_ni_renueva_el_presupuesto()
    {
        var clock = new ManualClock();
        var budget = new CloseBudget(TimeSpan.FromSeconds(20), clock);
        budget.Start();
        clock.Advance(TimeSpan.FromSeconds(7));
        budget.Pause();
        clock.Advance(TimeSpan.FromMinutes(3));
        budget.Start();
        Assert.Equal(TimeSpan.FromSeconds(13), budget.Remaining);
        clock.Advance(TimeSpan.FromSeconds(12));
        Assert.Equal(TimeSpan.FromSeconds(1), budget.Remaining);
    }

    [Fact]
    public async Task N8_un_guardado_que_falla_tras_el_tope_sigue_avisando()
    {
        var saving = new TaskCompletionSource<SaveOutcome>();
        var notified = new TaskCompletionSource<Exception>();
        int pending = 0, errors = 0;
        var result = await DocumentSaveWait.WaitAsync(saving.Task, TimeSpan.Zero,
            () => pending++, error => { errors++; notified.SetResult(error); });
        Assert.Null(result);
        Assert.Equal(1, pending);
        var failure = new IOException("No se pudo escribir el archivo bloqueado.");
        saving.SetException(failure);
        // La prueba observa también la tarea original, incluso cuando falla la regresión.
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => saving.Task));
        Assert.Same(notified.Task, await Task.WhenAny(notified.Task, Task.Delay(1000)));
        Assert.Same(failure, await notified.Task);
        Assert.Equal(1, errors);
    }

    [Fact]
    public async Task N8_un_fallo_inmediato_se_avisa_una_vez_sin_aviso_de_espera()
    {
        int pending = 0, errors = 0;
        Assert.Null(await DocumentSaveWait.WaitAsync(Task.FromException<SaveOutcome>(new IOException("Sin permiso")),
            TimeSpan.FromSeconds(20), () => pending++, _ => errors++));
        Assert.Equal(0, pending);
        Assert.Equal(1, errors);
        Assert.Equal(SaveOutcome.Saved, await DocumentSaveWait.WaitAsync(Task.FromResult(SaveOutcome.Saved),
            TimeSpan.FromSeconds(20), () => pending++, _ => errors++));
        Assert.Equal(0, pending);
        Assert.Equal(1, errors);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
    }
}
