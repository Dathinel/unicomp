// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;

namespace Unicomp.Core.Code.MicroPython;

/// <summary>
/// El REPL del micro emulado: la UART0 del micro de <c>reference</c> en la simulación en vivo. Lo que el micro escribe
/// llega por <see cref="LiveSimulation.UartOutput"/> (bytes crudos, no el texto del monitor) y lo que se le manda entra a la
/// velocidad de la línea. El reloj es el tiempo simulado. Con <c>drive</c> el enlace hace avanzar la simulación él mismo
/// (pruebas y autoprueba); sin él la simulación corre en su hilo y el enlace solo espera.
/// </summary>
public sealed class SimulationReplLink : IReplLink, IDisposable
{
    private readonly LiveSimulation _live;
    private readonly string _reference;
    private readonly double _step;
    private readonly bool _drive;
    private readonly ConcurrentQueue<byte> _received = new();
    private readonly UartBytes _handler;

    public SimulationReplLink(LiveSimulation live, string reference, bool drive = true, double step = 0.02)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentException.ThrowIfNullOrEmpty(reference);
        _live = live;
        _reference = reference;
        _drive = drive;
        _step = step;
        _handler = (r, uart, bytes) =>
        {
            if (uart != 0 || r != _reference) return;
            foreach (byte b in bytes) _received.Enqueue(b);
        };
        live.UartOutput += _handler;
    }

    public double Now => _live.Snapshot?.Time ?? 0;

    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (!_live.SendSerial(_reference, bytes.ToArray())) throw new ReplException($"El micro {_reference} no se está emulando.");
    }

    public int Read(Span<byte> buffer)
    {
        int n = 0;
        while (n < buffer.Length && _received.TryDequeue(out byte b)) buffer[n++] = b;
        return n;
    }

    public void Idle()
    {
        if (_drive) _live.Advance(_step);
        else Thread.Sleep(5);
    }

    public void Dispose() => _live.UartOutput -= _handler;
}
