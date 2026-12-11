// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Progress;

/// <summary>
/// Una fase de una operación larga: su clave (para guardar cuánto tardó), su texto («enlazando») y lo que tarda la primera vez. Las que
/// comparten <paramref name="Group"/> se pueden cambiar a la vez por otras (<see cref="IOperationReporter.Replan"/>): la compilación
/// rápida y la completa tienen fases distintas y no se sabe cuál toca hasta que empieza.
/// </summary>
public sealed record ProgressPhase(string Key, string Text, double DefaultSeconds, string? Group = null);

/// <summary>Cuánto tardó cada fase en las últimas ejecuciones: de ahí salen el porcentaje y el «quedan ~6 s» (diseno-progreso.md).</summary>
public interface IPhaseHistory
{
    /// <summary>Lo que se espera que dure la fase (media de las últimas), o null si nunca se midió.</summary>
    double? Expected(string key);

    /// <summary>Una fase que acabó bien tardó esto.</summary>
    void Record(string key, double seconds);
}

/// <summary>Las últimas ejecuciones de cada fase, en memoria; la App las guarda en los ajustes (<c>PhaseDurations</c>).</summary>
public sealed class PhaseHistory(IDictionary<string, List<double>>? store = null) : IPhaseHistory
{
    /// <summary>Cuántas ejecuciones se recuerdan por fase.</summary>
    public const int Remembered = 5;

    private readonly IDictionary<string, List<double>> _store = store ?? new Dictionary<string, List<double>>(StringComparer.Ordinal);

    /// <summary>Se llama tras cada <see cref="Record"/>: quien guarda los ajustes se entera.</summary>
    public event Action? Changed;

    public double? Expected(string key)
    {
        lock (_store) return _store.TryGetValue(key, out var runs) && runs.Count > 0 ? runs.Average() : null;
    }

    public void Record(string key, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return;
        lock (_store)
        {
            if (!_store.TryGetValue(key, out var runs)) _store[key] = runs = [];
            runs.Add(seconds);
            if (runs.Count > Remembered) runs.RemoveRange(0, runs.Count - Remembered);
        }

        Changed?.Invoke();
    }
}

/// <summary>Lo que una tarea larga cuenta de sí misma. Sin dependencias de la interfaz; quien no quiere informar recibe <see cref="SilentReporter.Instance"/>.</summary>
public interface IOperationReporter
{
    /// <summary>Se cancela al pedirlo la persona (o quien la lanzó): la tarea debe pasarlo a lo que espera.</summary>
    CancellationToken Cancellation { get; }

    /// <summary>Empieza la fase de esa clave del plan: las anteriores que no acabaron se dan por hechas.</summary>
    void Phase(string key);

    /// <summary>Cuánto lleva la fase en curso, de 0 a 1, si la tarea lo sabe (una descarga: bytes recibidos).</summary>
    void Advance(double fractionInPhase);

    /// <summary>Hay actividad (una línea del compilador, un fragmento descargado): sigue viva aunque no sepa cuánto falta.</summary>
    void Activity();

    /// <summary>Un detalle de la fase en curso («descargando esp32… 4 de 12 MB»); cambiar de fase lo quita. Cuenta como actividad.</summary>
    void Detail(string text);

    /// <summary>Cambia las fases de ese grupo por otras (la compilación rápida sustituye a la completa y al revés); el porcentaje no retrocede.</summary>
    void Replan(string group, IReadOnlyList<ProgressPhase> phases);
}

/// <summary>Un reportero que no hace nada: para llamar a una tarea que informa sin que nadie mire.</summary>
public sealed class SilentReporter : IOperationReporter
{
    public static readonly SilentReporter Instance = new();

    private SilentReporter() { }

    public CancellationToken Cancellation => CancellationToken.None;

    public void Phase(string key) { }

    public void Advance(double fractionInPhase) { }

    public void Activity() { }

    public void Detail(string text) { }

    public void Replan(string group, IReadOnlyList<ProgressPhase> phases) { }
}

/// <summary>Una foto del avance, lista para pintar: lo mismo la barra del InfoBar, el texto del Narrador y las pruebas.</summary>
public sealed record ProgressSnapshot(
    string Title, string PhaseKey, string PhaseText, int PhaseIndex, int PhaseCount, double? Fraction, TimeSpan Elapsed, TimeSpan? Remaining,
    TimeSpan SinceActivity, bool Stalled, bool Finished, bool Succeeded, bool Canceled, bool CanCancel)
{
    /// <summary>«37 %» o vacío si no se sabe.</summary>
    public string Percent => Fraction is { } f ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(f * 100):0} %") : "";

    /// <summary>«Paso 3 de 6: enlazando…», o solo la fase si el plan es de una.</summary>
    public string Step => PhaseCount > 1 ? $"Paso {PhaseIndex + 1} de {PhaseCount}: {PhaseText}" : PhaseText;

    /// <summary>
    /// La línea de la barra: «37 % · Enlazando… · quedan ~6 s»; si pasan más de unos segundos sin avance, «37 % · Sigue trabajando ·
    /// último avance hace 12 s» (así se distingue de un cuelgue). Sin porcentaje, la fase y lo que lleva.
    /// </summary>
    public string Line
    {
        get
        {
            var parts = new List<string>();
            if (Fraction is not null) parts.Add(Percent);
            if (Stalled)
            {
                parts.Add("Sigue trabajando");
                parts.Add($"último avance hace {Seconds(SinceActivity)}");
            }
            else
            {
                parts.Add(PhaseText);
                if (Remaining is { } left) parts.Add($"quedan ~{Seconds(left)}");
                else if (Fraction is null) parts.Add($"{Seconds(Elapsed)}");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>Lo que lee el Narrador: el título, el porcentaje y el paso.</summary>
    public string Spoken => string.Join(", ", new[] { Title, Fraction is null ? "" : Percent, Step, Stalled ? $"sin avance desde hace {Seconds(SinceActivity)}" : "" }.Where(p => p.Length > 0));

    /// <summary>«6 s», «1 min 20 s».</summary>
    public static string Seconds(TimeSpan time)
    {
        int s = (int)Math.Ceiling(time.TotalSeconds);
        return s <= 60 ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, s)} s") : string.Create(CultureInfo.InvariantCulture, $"{s / 60} min {s % 60} s");
    }
}

/// <summary>
/// El avance de una operación larga (diseno-progreso.md): un plan de fases con lo que suele tardar cada una (de las últimas ejecuciones
/// guardadas, o un valor por omisión la primera vez), el porcentaje que sale de ahí y nunca retrocede, el tiempo que queda, la última
/// actividad (más de <see cref="StallAfter"/> sin avance es «Sigue trabajando») y la cancelación. Sin plan, el avance es desconocido y solo
/// cuentan el texto y el tiempo. Se puede leer desde cualquier hilo.
/// </summary>
public sealed class OperationProgress : IOperationReporter, IDisposable
{
    /// <summary>Sin avance durante este tiempo, el texto cambia a «Sigue trabajando».</summary>
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromSeconds(8);

    private readonly object _gate = new();
    private List<ProgressPhase> _plan;
    private readonly IPhaseHistory? _history;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _cancel;
    private readonly long _start;
    private readonly string _unknownText;
    private int _phase = -1;
    // Hay una fase empezada (tras Replan, no: la siguiente que llegue es la primera del grupo nuevo).
    private bool _open;
    private long _phaseStart, _lastActivity;
    private double? _inPhase;
    private double _fraction;
    private bool _finished, _succeeded, _canceled;
    private long _end;

    public OperationProgress(string title, IReadOnlyList<ProgressPhase> plan, IPhaseHistory? history = null, TimeProvider? time = null, bool canCancel = true, CancellationToken outer = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Title = title;
        _plan = [.. plan];
        _history = history;
        _time = time ?? TimeProvider.System;
        CanCancel = canCancel;
        _unknownText = "Trabajando…";
        _cancel = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _start = _phaseStart = _lastActivity = _time.GetTimestamp();
    }

    /// <summary>Una operación sin plan: no se sabe cuánto falta, solo el texto de lo que hace y el tiempo.</summary>
    public static OperationProgress Unknown(string title, string text, TimeProvider? time = null, bool canCancel = true, CancellationToken outer = default)
    {
        var progress = new OperationProgress(title, [], null, time, canCancel, outer);
        progress.Detail(text);
        return progress;
    }

    public string Title { get; }

    public bool CanCancel { get; }

    public CancellationToken Cancellation => _cancel.Token;

    public TimeSpan StallAfter { get; init; } = DefaultStallAfter;

    /// <summary>Cambió algo (una fase, un avance, el fin): quien pinta lee <see cref="Snapshot"/>. Puede venir de cualquier hilo.</summary>
    public event Action? Changed;

    private string _text = "";

    /// <summary>El texto de una operación sin plan, o un detalle de la fase en curso («Descargando esp32… 4 de 12 MB»); cambiar de fase lo quita.</summary>
    public void Detail(string text)
    {
        lock (_gate)
        {
            _text = text;
            _lastActivity = _time.GetTimestamp();
        }

        Changed?.Invoke();
    }

    public void Phase(string key)
    {
        lock (_gate)
        {
            int next = -1;
            for (int i = Math.Max(_phase, 0); i < _plan.Count; i++)
                if (_plan[i].Key == key) { next = i; break; }
            long now = _time.GetTimestamp();
            _lastActivity = now;
            if (next >= 0 && next != _phase)
            {
                // Lo que se deja atrás tardó lo que tardó la fase en curso; las saltadas no se miden.
                if (_open && !_finished) _history?.Record(_plan[_phase].Key, _time.GetElapsedTime(_phaseStart, now).TotalSeconds);
                (_phase, _phaseStart, _inPhase, _text, _open) = (next, now, null, "", true);
            }
        }

        Changed?.Invoke();
    }

    public void Advance(double fractionInPhase)
    {
        lock (_gate)
        {
            _inPhase = Math.Clamp(double.IsFinite(fractionInPhase) ? fractionInPhase : 0, _inPhase ?? 0, 1);
            _lastActivity = _time.GetTimestamp();
        }

        Changed?.Invoke();
    }

    public void Activity()
    {
        lock (_gate) _lastActivity = _time.GetTimestamp();
        Changed?.Invoke();
    }

    public void Replan(string group, IReadOnlyList<ProgressPhase> phases)
    {
        ArgumentNullException.ThrowIfNull(phases);
        lock (_gate)
        {
            int first = _plan.FindIndex(p => p.Group == group), count = _plan.Count(p => p.Group == group);
            if (first < 0) return;
            _plan.RemoveRange(first, count);
            _plan.InsertRange(first, phases);
            // Dentro del grupo cambiado, la siguiente fase que llegue es la primera del nuevo; después de él, el mismo sitio.
            bool inGroup = _phase >= first && _phase < first + count;
            if (_phase >= first)
            {
                if (inGroup) (_phase, _open) = (first - 1, false);
                else _phase += phases.Count - count;
            }

            long now = _time.GetTimestamp();
            _lastActivity = now;
            // Solo se vuelve a medir si la fase en curso era del grupo cambiado: otra («preparar») sigue contando desde que empezó.
            if (inGroup) (_phaseStart, _inPhase) = (now, null);
        }

        Changed?.Invoke();
    }

    /// <summary>Pide cancelar (el botón Cancelar): lo espera <see cref="Cancellation"/>.</summary>
    public void Cancel()
    {
        lock (_gate) _canceled = true;
        _cancel.Cancel();
        Changed?.Invoke();
    }

    /// <summary>La operación acabó: bien (100 %, y la última fase cuenta para las estimaciones) o no (se queda donde estaba).</summary>
    public void Finish(bool succeeded)
    {
        lock (_gate)
        {
            if (_finished) return;
            _end = _time.GetTimestamp();
            if (succeeded && _open) _history?.Record(_plan[_phase].Key, _time.GetElapsedTime(_phaseStart, _end).TotalSeconds);
            (_finished, _succeeded) = (true, succeeded);
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        Finish(false);
        _cancel.Dispose();
    }

    public ProgressSnapshot Snapshot()
    {
        lock (_gate)
        {
            long now = _finished ? _end : _time.GetTimestamp();
            var elapsed = _time.GetElapsedTime(_start, now);
            var since = _time.GetElapsedTime(_lastActivity, now);
            // La fase que corre o, si no hay ninguna empezada (al principio o tras cambiar el grupo), la que toca.
            int index = _plan.Count == 0 ? 0 : Math.Min(_open ? _phase : _phase + 1, _plan.Count - 1);
            string text = _text.Length > 0 ? _text : _plan.Count == 0 ? _unknownText : _plan[index].Text;
            double? fraction = null;
            TimeSpan? remaining = null;
            if (_plan.Count > 0)
            {
                var expected = _plan.Select(p => Math.Max(0.1, _history?.Expected(p.Key) ?? p.DefaultSeconds)).ToArray();
                double total = expected.Sum();
                double inPhaseTime = _time.GetElapsedTime(_phaseStart, now).TotalSeconds;
                double inside = _inPhase ?? Math.Min(inPhaseTime / expected[index], 0.9);
                double done = expected.Take(index).Sum();
                // Nunca retrocede y no llega a 100 % hasta que acaba de verdad.
                double raw = _finished ? (_succeeded ? 1 : _fraction) : Math.Min((done + inside * expected[index]) / total, 0.99);
                _fraction = Math.Max(_fraction, raw);
                fraction = _fraction;
                if (!_finished)
                {
                    double current = expected[index] * (1 - inside);
                    bool overrun = _inPhase is null && inPhaseTime > expected[index];
                    remaining = overrun ? null : TimeSpan.FromSeconds(current + expected.Skip(index + 1).Sum());
                }
            }

            return new ProgressSnapshot(Title, _plan.Count == 0 || !_open ? "" : _plan[_phase].Key, text, index, Math.Max(_plan.Count, 1), fraction, elapsed, remaining, since,
                !_finished && since >= StallAfter, _finished, _succeeded, _canceled, CanCancel && !_finished);
        }
    }
}
