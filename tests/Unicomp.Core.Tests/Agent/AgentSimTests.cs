// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Agent;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests.Agent;

public class AgentSimTests
{
    [Fact]
    public void SetProbes_ignores_alternation_and_scope_arming()
    {
        using var f = new AgentFixture();
        var a = Terminal.Of(new PinRef("R1", "1"));
        var b = Terminal.Of(new PinRef("R1", "2"));
        f.Session.Probe(b);
        f.Session.ArmScope(1);
        int revision = f.Session.Revision;
        f.Session.SetProbes(a, b);
        Assert.Equal(a, f.Session.ProbeA);
        Assert.Equal(b, f.Session.ProbeB);
        Assert.Null(f.Session.ProbeWire);
        Assert.Null(f.Session.ScopeProbes[1]);
        Assert.Equal(1, f.Session.ScopeArm);
        Assert.Equal(revision + 1, f.Session.Revision);
        f.Session.SetProbes(null, null);
        Assert.Null(f.Session.ProbeA);
        Assert.Null(f.Session.ProbeB);
    }

    [Theory]
    [InlineData(61)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Sim_advance_enforces_the_host_limit(double seconds)
    {
        using var f = new AgentFixture();
        Assert.Equal("limit", AgentFixture.Code(f.Send("sim.advance", $$"""{"seconds":{{seconds}}}""")));
        Assert.Null(f.Session.Live.Snapshot);
    }

    [Fact]
    public void Sim_advance_honors_the_reduced_host_limit()
    {
        using var f = new AgentFixture(maxAdvanceSeconds: 2);
        Assert.Equal("limit", AgentFixture.Code(f.Send("sim.advance", """{"seconds":2.01}""")));
        Assert.Null(f.Session.Live.Snapshot);
    }

    [Fact]
    public void Sim_advance_returns_the_short_circuit_message()
    {
        using var f = new AgentFixture();
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.add", """{"definition":"Fuente_12V_5A","reference":"V1","free":[0.2,0,0]}""")));
        Assert.Equal("ok", AgentFixture.Code(f.Send("wire.connect", """{"a":"V1.+V1","b":"V1.-V1"}""")));
        var result = f.Send("sim.advance", """{"seconds":0.01}""").GetProperty("result");
        Assert.Equal(f.Session.Live.Fault!.Message, result.GetProperty("fault").GetString());
        Assert.False(f.Session.Live.Running);
    }

    [Fact]
    public void Led_scenario_measures_voltage_and_current_then_undoes_everything()
    {
        using var f = new AgentFixture();
        string before = f.Fingerprint();
        void Ok(string order, string args = "{}") => Assert.Equal("ok", AgentFixture.Code(f.Send(order, args)));
        Ok("component.add", """{"definition":"Fuente_12V_5A","reference":"V1","value":5,"free":[0.2,0,0]}""");
        Ok("component.add", """{"definition":"Resistencia_330","reference":"R1","free":[0.3,0,0]}""");
        Ok("component.add", """{"definition":"LED_5mm_Rojo","reference":"D1","free":[0.4,0,0]}""");
        string supplyPlus = "+V1";
        string supplyMinus = "-V1";
        Ok("wire.connect", $$"""{"a":"V1.{{supplyPlus}}","b":"R1.1"}""");
        Ok("wire.connect", """{"a":"R1.2","b":"D1.A"}""");
        Ok("wire.connect", $$"""{"a":"D1.K","b":"V1.{{supplyMinus}}"}""");
        var advance = f.Send("sim.advance", """{"seconds":0.01}""").GetProperty("result");
        Assert.InRange(advance.GetProperty("time").GetDouble(), 0.009, 0.011);
        Assert.True(advance.GetProperty("converged").GetBoolean());
        Assert.False(f.Session.Live.Running);
        var volts = f.Send("meter.read", """{"function":"voltsDc","a":"D1.A","b":"D1.K"}""").GetProperty("result");
        Assert.InRange(volts.GetProperty("value").GetDouble(), 1.4, 2.5);
        Assert.NotEmpty(volts.GetProperty("text").GetString()!);
        Ok("measurement.note", """{"label":"LED en marcha"}""");
        Assert.Equal("LED en marcha", Assert.Single(f.Session.Views.Assembly.Measurements).Note);
        var amps = f.Send("meter.read", """{"function":"amps","a":"R1.1"}""").GetProperty("result");
        Assert.InRange(Math.Abs(amps.GetProperty("value").GetDouble()), 0.005, 0.015);
        Assert.Null(f.Session.ProbeB);
        var pins = f.Send("sim.read", """{"pins":["D1.A","D1.K"]}""").GetProperty("result").GetProperty("voltages");
        Assert.InRange(pins.GetProperty("D1.A").GetDouble() - pins.GetProperty("D1.K").GetDouble(), 1.4, 2.5);
        Ok("sim.reset");
        Assert.True(f.Session.Live.Snapshot is null || f.Session.Live.Snapshot.Time == 0);
        Ok("edit.undo", """{"count":100}""");
        Assert.Equal(before, f.Fingerprint());
    }
}
