// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Progress;

namespace Unicomp.Core.Tests.Progress;

/// <summary>La lógica de la barra de progreso (diseno-progreso.md): monotonía, estimación, cancelación y «sigue trabajando», con un reloj a mano.</summary>
public sealed class OperationProgressTests
{
    /// <summary>Un reloj que solo avanza cuando se le dice.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => _ticks;

        public void Advance(double seconds) => _ticks += (long)(seconds * 1000);
    }

    private static readonly ProgressPhase[] Plan =
    [
        new("preparar", "preparando", 2),
        new("compilar", "compilando", 6),
        new("enlazar", "enlazando", 10),
        new("imagen", "generando la imagen", 2),
    ];

    private static OperationProgress New(ManualTime time, IPhaseHistory? history = null) => new("Compilando", Plan, history, time);

    [Fact]
    public void The_fraction_grows_with_the_phases_and_never_goes_back()
    {
        var time = new ManualTime();
        using var progress = New(time);
        var seen = new List<double>();
        void Look() => seen.Add(progress.Snapshot().Fraction!.Value);
        Look();
        progress.Phase("preparar"); time.Advance(1); Look();
        progress.Phase("compilar"); time.Advance(3); Look();
        // Una tarea que informa mal (un avance menor que el anterior, una fase anterior) no retrocede la barra.
        progress.Advance(0.5); Look();
        progress.Advance(0.2); Look();
        progress.Phase("preparar"); Look();
        progress.Phase("enlazar"); time.Advance(1); Look();
        progress.Phase("imagen"); Look();
        progress.Finish(true);
        Look();

        Assert.Equal(seen.Order(), seen);
        Assert.Equal(1.0, seen[^1]);
        Assert.True(seen.Distinct().Count() >= 5, string.Join(" ", seen));
        Assert.All(seen.SkipLast(1), f => Assert.True(f < 1));
    }

    [Fact]
    public void It_waits_for_the_real_end_to_reach_one_hundred_percent()
    {
        var time = new ManualTime();
        using var progress = New(time);
        progress.Phase("imagen");
        time.Advance(500);
        Assert.True(progress.Snapshot().Fraction < 1);
        progress.Finish(false);
        Assert.True(progress.Snapshot().Fraction < 1);
        Assert.False(progress.Snapshot().Succeeded);
    }

    [Fact]
    public void The_estimate_comes_from_the_last_runs_and_defaults_the_first_time()
    {
        var time = new ManualTime();
        var history = new PhaseHistory();
        using (var first = New(time, history))
        {
            // La primera vez, con los valores por omisión: 2 + 6 + 10 + 2 = 20 s.
            Assert.Equal(20, first.Snapshot().Remaining!.Value.TotalSeconds, 6);
            foreach (var (key, seconds) in new[] { ("preparar", 1.0), ("compilar", 3.0), ("enlazar", 5.0), ("imagen", 1.0) })
            {
                first.Phase(key);
                time.Advance(seconds);
            }

            first.Finish(true);
        }

        Assert.Equal(1.0, history.Expected("preparar"));
        Assert.Equal(5.0, history.Expected("enlazar"));
        using var second = New(time, history);
        // Las duraciones medidas mandan: 1 + 3 + 5 + 1 = 10 s.
        Assert.Equal(10, second.Snapshot().Remaining!.Value.TotalSeconds, 6);
        second.Phase("enlazar");
        time.Advance(2);
        // Dos de los cinco segundos esperados del enlace: quedan 3 y la imagen, 1.
        Assert.Equal(4, second.Snapshot().Remaining!.Value.TotalSeconds, 6);
    }

    [Fact]
    public void The_history_keeps_only_the_last_runs_of_each_phase()
    {
        var history = new PhaseHistory();
        for (int i = 1; i <= 8; i++) history.Record("f", i);
        Assert.Equal((4 + 5 + 6 + 7 + 8) / 5.0, history.Expected("f"));
        history.Record("g", double.NaN);
        history.Record("g", -1);
        Assert.Null(history.Expected("g"));
    }

    [Fact]
    public void Cancelling_trips_the_token_and_shows_in_the_snapshot()
    {
        using var progress = New(new ManualTime());
        Assert.True(progress.Snapshot().CanCancel);
        Assert.False(progress.Cancellation.IsCancellationRequested);
        progress.Cancel();
        Assert.True(progress.Cancellation.IsCancellationRequested);
        Assert.True(progress.Snapshot().Canceled);
        progress.Finish(false);
        Assert.False(progress.Snapshot().CanCancel);
    }

    [Fact]
    public void Cancelling_the_outer_token_cancels_the_operation()
    {
        using var outer = new CancellationTokenSource();
        using var progress = new OperationProgress("x", Plan, null, new ManualTime(), outer: outer.Token);
        outer.Cancel();
        Assert.True(progress.Cancellation.IsCancellationRequested);
    }

    [Fact]
    public void After_eight_seconds_without_activity_it_says_it_is_still_working_and_activity_brings_it_back()
    {
        var time = new ManualTime();
        using var progress = New(time);
        progress.Phase("compilar");
        time.Advance(7);
        Assert.False(progress.Snapshot().Stalled);
        Assert.DoesNotContain("Sigue trabajando", progress.Snapshot().Line, StringComparison.Ordinal);
        time.Advance(5);
        var stalled = progress.Snapshot();
        Assert.True(stalled.Stalled);
        Assert.Contains("Sigue trabajando · último avance hace 12 s", stalled.Line, StringComparison.Ordinal);
        progress.Activity();
        Assert.False(progress.Snapshot().Stalled);
        time.Advance(9);
        progress.Advance(0.3);
        Assert.False(progress.Snapshot().Stalled);
    }

    [Fact]
    public void The_line_has_the_percentage_the_phase_and_the_time_left()
    {
        var time = new ManualTime();
        using var progress = New(time);
        progress.Phase("enlazar");
        time.Advance(1);
        var snapshot = progress.Snapshot();
        Assert.Matches(@"^\d+ % · enlazando · quedan ~\d+ s$", snapshot.Line);
        Assert.Equal("Paso 3 de 4: enlazando", snapshot.Step);
        Assert.Contains("Compilando", snapshot.Spoken, StringComparison.Ordinal);
        Assert.Contains("Paso 3 de 4", snapshot.Spoken, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_plan_the_progress_is_unknown_and_only_text_and_time_show()
    {
        var time = new ManualTime();
        using var progress = OperationProgress.Unknown("Depurando", "Leyendo los símbolos", time);
        time.Advance(3);
        var snapshot = progress.Snapshot();
        Assert.Null(snapshot.Fraction);
        Assert.Null(snapshot.Remaining);
        Assert.Equal("Leyendo los símbolos · 3 s", snapshot.Line);
        time.Advance(10);
        Assert.Contains("Sigue trabajando · último avance hace 13 s", progress.Snapshot().Line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_detail_replaces_the_phase_text_until_the_next_phase()
    {
        using var progress = New(new ManualTime());
        progress.Phase("compilar");
        progress.Detail("compilando sketch.ino");
        Assert.Equal("compilando sketch.ino", progress.Snapshot().PhaseText);
        progress.Phase("enlazar");
        Assert.Equal("enlazando", progress.Snapshot().PhaseText);
    }

    [Fact]
    public void Replanning_a_group_swaps_its_phases_keeps_the_ones_around_and_never_moves_the_bar_back()
    {
        var time = new ManualTime();
        var history = new PhaseHistory();
        ProgressPhase[] full = [new("completa.a", "buscando bibliotecas", 10, "compilar"), new("completa.b", "compilando", 8, "compilar")];
        ProgressPhase[] quick = [new("rapida.a", "prototipos", 1, "compilar"), new("rapida.b", "compilando", 4, "compilar"), new("rapida.c", "enlazando", 5, "compilar")];
        using var progress = new OperationProgress("Compilando", [new("preparar", "preparando", 1), .. full, new("cargar", "cargando", 1)], history, time);
        progress.Phase("preparar");
        time.Advance(2);
        double before = progress.Snapshot().Fraction!.Value;
        progress.Replan("compilar", quick);
        var after = progress.Snapshot();
        Assert.True(after.Fraction >= before);
        Assert.Equal(5, after.PhaseCount);
        Assert.Equal("preparar", after.PhaseKey);
        progress.Phase("rapida.a");
        progress.Phase("rapida.c");
        Assert.Equal("rapida.c", progress.Snapshot().PhaseKey);
        // La primera del grupo y la última siguen donde estaban: la fase de después del grupo es la de antes.
        progress.Phase("cargar");
        Assert.Equal(("cargar", 4), (progress.Snapshot().PhaseKey, progress.Snapshot().PhaseIndex));
        progress.Finish(true);
        Assert.Equal(1.0, progress.Snapshot().Fraction);
        // Solo se recuerda lo que de verdad corrió: la fase de antes del grupo y las del grupo nuevo, no las del viejo.
        Assert.NotNull(history.Expected("preparar"));
        Assert.Null(history.Expected("completa.a"));
        Assert.NotNull(history.Expected("rapida.c"));
    }

    [Fact]
    public void Replanning_another_group_does_not_cut_the_time_of_the_phase_in_course()
    {
        // Revisión ucrev4: con «preparar» abierta, rehacer el plan de «compilar» (la compilación rápida) no la vuelve a contar desde 0.
        var time = new ManualTime();
        var history = new PhaseHistory();
        ProgressPhase[] full = [new("completa.a", "buscando bibliotecas", 10, "compilar")];
        ProgressPhase[] quick = [new("rapida.a", "compilando", 4, "compilar")];
        using var progress = new OperationProgress("Compilando", [new("preparar", "preparando", 1), .. full, new("cargar", "cargando", 1)], history, time);
        progress.Phase("preparar");
        progress.Advance(0.5);
        time.Advance(2);
        double before = progress.Snapshot().Fraction!.Value;
        progress.Replan("compilar", quick);
        Assert.True(progress.Snapshot().Fraction >= before);
        time.Advance(1);
        progress.Phase("rapida.a");
        Assert.Equal(3, history.Expected("preparar")!.Value, 6);
    }

    [Theory]
    [InlineData(0.2, "1 s")]
    [InlineData(6, "6 s")]
    [InlineData(59.2, "60 s")]
    [InlineData(80, "1 min 20 s")]
    public void Seconds_are_written_short(double seconds, string expected) => Assert.Equal(expected, ProgressSnapshot.Seconds(TimeSpan.FromSeconds(seconds)));
}
