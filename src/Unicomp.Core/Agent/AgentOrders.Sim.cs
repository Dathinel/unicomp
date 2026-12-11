// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Agent;

public static partial class AgentOrders
{
    /// <summary>Con un micro con programa, simular arrancaría su emulador (un proceso): fuera de la 1.0.</summary>
    private static void NoMicros(AgentCall call)
    {
        if (call.Session.Live.Micros?.Emulated(call.Session.Views.Circuit, call.Session.Views.Catalog).Count > 0)
            throw new AgentException("invalid_state", "El montaje tiene un micro con programa cargado: la simulación con micros no está en la API 1.0.");
    }

    private static void SimAdvance(AgentCall call, AgentDispatcher dispatcher)
    {
        NoMicros(call);
        double seconds = call.Number("seconds");
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > call.Host.MaxAdvanceSeconds) throw new AgentException("limit", $"«seconds» debe ser mayor que cero y no pasar de {call.Host.MaxAdvanceSeconds}.");
        call.Session.Live.Pause();
        var snapshot = call.Session.Live.Advance(seconds);
        call.Result.WriteNumber("time", snapshot.Time);
        call.Result.WriteBoolean("converged", snapshot.Converged);
        if (snapshot.Fault is { } fault) call.Result.WriteString("fault", fault.Message);
    }

    private static PinRef PinOf(AgentCall call, string text)
    {
        var terminal = TerminalOf(call.Session, text);
        if (terminal.Pin is not { } pin) throw new AgentException("bad_args", "Indica un pin como «R1.1»." );
        var definition = call.Session.Definition(pin.Component)!;
        if (!definition.Pins.Any(p => p.Matches(pin.Pin))) throw AgentException.NotFound("pin", text);
        return new PinRef(pin.Component, definition.Pin(pin.Pin).Name);
    }

    private static void SimRead(AgentCall call, AgentDispatcher dispatcher)
    {
        var pins = call.Args.GetProperty("pins").EnumerateArray().Select(p => p.ValueKind == JsonValueKind.String ? p.GetString()! : throw new AgentException("bad_args", "«pins» debe contener textos.")).ToArray();
        var parsed = pins.Select(p => PinOf(call, p)).ToArray();
        call.Result.WriteStartObject("voltages");
        for (int i = 0; i < pins.Length; i++)
        {
            if (call.Session.Live.Snapshot?.Voltage(parsed[i]) is { } voltage) call.Result.WriteNumber(pins[i], voltage);
            else call.Result.WriteNull(pins[i]);
        }
        call.Result.WriteEndObject();
    }

    private static void MeterRead(AgentCall call, AgentDispatcher dispatcher)
    {
        MeterFunction function = call.Text("function") switch
        {
            "voltsDc" => MeterFunction.VoltsDc,
            "voltsAc" => MeterFunction.VoltsAc,
            "amps" => MeterFunction.Amps,
            "ohms" => MeterFunction.Ohms,
            "continuity" => MeterFunction.Continuity,
            "frequency" => MeterFunction.Frequency,
            _ => throw new AgentException("bad_args", "Función de multímetro desconocida."),
        };
        Unicomp.Core.Nets.Terminal Terminal(string text) => text.Contains('.', StringComparison.Ordinal) ? Unicomp.Core.Nets.Terminal.Of(PinOf(call, text)) : TerminalOf(call.Session, text);
        var a = Terminal(call.Text("a"));
        var b = call.TextOrNull("b") is { } text ? Terminal(text) : (Unicomp.Core.Nets.Terminal?)null;
        NoMicros(call);
        call.Session.SetProbes(a, b);
        var reading = call.Session.Meter(function);
        if (reading?.Value is { } value && double.IsFinite(value)) call.Result.WriteNumber("value", value);
        else call.Result.WriteNull("value");
        call.Result.WriteString("text", reading?.Text ?? MeterReading.NoReading);
    }

    private static void MeasurementNote(AgentCall call, AgentDispatcher dispatcher)
    {
        var session = call.Session;
        if (session.ProbeA is not { } a || session.ProbeB is not { } b || session.Reading is not { } reading)
            throw new AgentException("invalid_state", "Coloca las dos puntas antes de anotar la medida.");
        session.Views.AddMeasurement(new NotedMeasurement(a, b, reading, call.Text("label")));
    }
}
