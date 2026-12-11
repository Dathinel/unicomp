// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Agent;
using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests.Agent;

/// <summary>Lo que encontró la revisión independiente de la API (9-dic): cada caso fallaba antes de su arreglo.</summary>
public class AgentSecurityTests
{
    private const string Resistor = """{"definition":"Resistencia_330","reference":"R1","free":[0.2,0,0]}""";

    [Fact]
    public void Undo_stops_at_the_persons_steps_unless_she_allows_it()
    {
        using var f = new AgentFixture();
        f.Session.Views.AddComponent("Resistencia_330", free3D: new Vector3(0.3f, 0, 0));
        f.Session.ViewsChanged();
        string hers = f.Fingerprint();
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.add", Resistor.Replace("R1", "R9", StringComparison.Ordinal))));

        Assert.Equal(1, f.Send("edit.undo", """{"count":100}""").GetProperty("result").GetProperty("done").GetInt32());
        Assert.Equal(hers, f.Fingerprint());
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("edit.undo")));
        Assert.Equal("confirmation_denied", AgentFixture.Code(f.Send("edit.undo", "{}", ",\"confirm\":true")));
        Assert.Equal(hers, f.Fingerprint());
        Assert.Contains("deshacer", Assert.Single(f.Asked), StringComparison.Ordinal);

        f.Authorize = true;
        Assert.Equal("ok", AgentFixture.Code(f.Send("edit.undo", "{}", ",\"confirm\":true")));
        Assert.Empty(f.Session.Views.Circuit.Components);
    }

    [Fact]
    public void A_turn_the_person_has_not_let_go_is_hers_and_is_not_undone()
    {
        using var f = new AgentFixture();
        f.Session.Views.AddComponent("Potenciometro_B10K", free3D: new Vector3(0.3f, 0, 0));
        string pot = f.Session.Views.Circuit.Components[0].Reference;
        f.Send("component.add", Resistor.Replace("R1", "R9", StringComparison.Ordinal));
        Assert.True(f.Session.TurnTo(pot, 0.8, commit: false));

        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("edit.undo")));
        Assert.Equal(0.8, f.Session.Views.Circuit.Component(pot).Position);
        Assert.Contains(f.Session.Views.Circuit.Components, c => c.Reference == "R9");
    }

    [Fact]
    public void Redo_only_takes_back_what_the_agent_undid()
    {
        using var f = new AgentFixture();
        f.Session.Views.AddComponent("Potenciometro_B10K", free3D: new Vector3(0.3f, 0, 0));
        string pot = f.Session.Views.Circuit.Components[0].Reference;
        f.Send("component.add", Resistor.Replace("R1", "R9", StringComparison.Ordinal));
        f.Send("edit.undo");
        Assert.True(f.Session.TurnTo(pot, 0.8, commit: false));

        // El giro pendiente entra al historial y vacía el rehacer: no hay nada que rehacer ni que apropiarse.
        Assert.Equal(0, f.Send("edit.redo").GetProperty("result").GetProperty("done").GetInt32());
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("edit.undo")));
        Assert.Equal(0.8, f.Session.Views.Circuit.Component(pot).Position);
    }

    [Fact]
    public void A_step_the_person_undid_and_the_agent_redid_stays_hers()
    {
        using var f = new AgentFixture();
        f.Session.Views.AddComponent("Resistencia_330", free3D: new Vector3(0.3f, 0, 0));
        f.Session.Undo();
        Assert.Equal(1, f.Send("edit.redo").GetProperty("result").GetProperty("done").GetInt32());
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("edit.undo")));
    }

    [Fact]
    public void An_own_step_below_a_lost_one_is_still_own()
    {
        using var f = new AgentFixture();
        f.Send("component.add", Resistor.Replace("R1", "R8", StringComparison.Ordinal));
        f.Send("component.add", Resistor.Replace("R1", "R9", StringComparison.Ordinal));
        f.Session.Undo();
        f.Session.Views.AddComponent("Resistencia_330", free3D: new Vector3(0.3f, 0, 0));
        f.Session.Undo();
        Assert.Equal(1, f.Send("edit.undo").GetProperty("result").GetProperty("done").GetInt32());
        Assert.Empty(f.Session.Views.Circuit.Components);
    }

    [Fact]
    public void The_permission_to_undo_says_how_many_steps()
    {
        using var f = new AgentFixture { Authorize = true };
        f.Session.Views.AddComponent("Resistencia_330", free3D: new Vector3(0.3f, 0, 0));
        f.Send("edit.undo", """{"count":40}""", ",\"confirm\":true");
        Assert.Contains("40", Assert.Single(f.Asked), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1000")]
    [InlineData("0")]
    public void A_value_is_positive_as_a_number_too(string value)
    {
        using var f = new AgentFixture();
        f.Send("component.add", Resistor);
        Assert.Equal("bad_args", AgentFixture.Code(f.Send("component.set", "{\"reference\":\"R1\",\"value\":" + value + "}")));
        Assert.Null(f.Session.Views.Circuit.Component("R1").Value);
    }

    [Fact]
    public void A_long_name_with_a_tilde_is_not_a_short_name()
    {
        using var f = new AgentFixture();
        Directory.CreateDirectory(Path.Combine(f.Folder, "practica~final"));
        string path = f.PathOf("practica~final") + "\\\\esquema.svg";
        Assert.Equal("ok", AgentFixture.Code(f.Send("export.schematic", "{\"path\":\"" + path + "\"}")));
        Assert.True(File.Exists(Path.Combine(f.Folder, "practica~final", "esquema.svg")));
    }

    [Fact]
    public async Task Two_writers_of_the_log_do_not_lose_lines()
    {
        using var f = new AgentFixture();
        var other = new AgentLog(f.Log.Directory);
        var empty = System.Text.Json.JsonDocument.Parse("{}").RootElement;
        await Task.WhenAll(Enumerable.Range(0, 2).Select(w => Task.Run(() =>
        {
            for (int i = 0; i < 200; i++) (w == 0 ? f.Log : other).Append("prueba", "orden", empty, false, "ok", 0);
        })));
        string[] lines = f.LogLines();
        Assert.Equal(400, lines.Length);
        Assert.All(lines, line => Assert.EndsWith("}", line, StringComparison.Ordinal));
    }

    [Fact]
    public void A_step_the_person_undid_and_redid_is_hers_again()
    {
        using var f = new AgentFixture();
        f.Send("component.add", Resistor.Replace("R1", "R9", StringComparison.Ordinal));
        f.Session.Undo();
        f.Session.Views.AddComponent("Resistencia_330", free3D: new Vector3(0.3f, 0, 0));
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("edit.undo")));
    }

    [Theory]
    [InlineData("component.add", """{"definition":"Resistencia_330","free":[0.2,0,0],"value":"NaN"}""")]
    [InlineData("component.add", """{"definition":"Resistencia_330","free":[0.2,0,0],"value":"Infinity"}""")]
    [InlineData("component.add", """{"definition":"Resistencia_330","free":[0.2,0,0],"value":1e999}""")]
    [InlineData("component.add", """{"definition":"Resistencia_330","free":[0.2,0,0],"rotation":1e39}""")]
    [InlineData("component.add", """{"definition":"Resistencia_330","free":[1e39,0,0]}""")]
    [InlineData("component.place", """{"reference":"R0","free":[0,1e39,0]}""")]
    [InlineData("component.place", """{"reference":"R0","free":[0,0,0],"rotation":1e999}""")]
    [InlineData("component.set", """{"reference":"R0","value":1e999}""")]
    [InlineData("component.set", """{"reference":"R0","stimulus":1e999}""")]
    [InlineData("component.set", """{"reference":"R0","position":1e999}""")]
    public void Numbers_that_are_not_finite_never_reach_the_document(string order, string args)
    {
        using var f = new AgentFixture();
        f.Send("component.add", """{"definition":"Resistencia_330","reference":"R0","free":[0.1,0,0]}""");
        string before = f.Fingerprint();
        Assert.Equal("bad_args", AgentFixture.Code(f.Send(order, args)));
        Assert.Equal(before, f.Fingerprint());
        // El montaje sigue pudiéndose guardar y la siguiente orden funciona.
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.add", Resistor)));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("∞")]
    public void A_unit_value_is_always_finite(string text) => Assert.False(UnitValue.TryParse(text, out _));

    [Fact]
    public void A_wire_needs_a_pin_the_part_has()
    {
        using var f = new AgentFixture();
        f.Send("component.add", """{"definition":"Resistencia_330","reference":"R1","hole":"e10"}""");
        string before = f.Fingerprint();
        Assert.Equal("not_found", AgentFixture.Code(f.Send("wire.connect", """{"a":"R1.noexiste","b":"c20"}""")));
        Assert.Equal(before, f.Fingerprint());
        Assert.Equal("ok", AgentFixture.Code(f.Send("wire.connect", """{"a":"R1.1","b":"c20"}""")));
    }

    [Fact]
    public void Saving_over_a_project_the_agent_opened_needs_the_host()
    {
        using var f = new AgentFixture();
        string path = Path.Combine(f.Folder, "ajeno.unicomp");
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.open", $$"""{"path":"{{f.PathOf("ajeno.unicomp")}}"}""")));
        f.DocumentPath = path;
        f.Send("component.add", Resistor);

        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("project.save")));
        Assert.Equal("confirmation_denied", AgentFixture.Code(f.Send("project.save", "{}", ",\"confirm\":true")));
        Assert.Equal("confirmation_denied", AgentFixture.Code(f.Send("project.save", $$"""{"path":"{{f.PathOf("ajeno.unicomp")}}"}""", ",\"confirm\":true")));
        Assert.Empty(f.Saved);
        f.Authorize = true;
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.save", "{}", ",\"confirm\":true")));
        // Ya lo permitió: lo siguiente es guardar el documento en curso, como el de la persona.
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.save")));
        Assert.Equal(2, f.Saved.Count);
    }

    [Fact]
    public void The_document_the_person_opened_saves_in_place_without_asking()
    {
        using var f = new AgentFixture { DocumentPath = @"C:\de-la-persona.unicomp" };
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.save")));
        Assert.Empty(f.Asked);
    }

    [Fact]
    public void An_unexpected_failure_still_answers_and_leaves_a_log_line()
    {
        using var f = new AgentFixture { OpenFails = new InvalidDataException("archivo roto") };
        var response = f.Send("project.open", $$"""{"path":"{{f.PathOf("roto.unicomp")}}"}""");
        Assert.Equal("internal", AgentFixture.Code(response));
        Assert.Equal(2, f.LogLines().Length);
        Assert.Contains("\"code\":\"start\"", f.LogLines()[0], StringComparison.Ordinal);
        Assert.Contains("\"code\":\"internal\"", f.LogLines()[1], StringComparison.Ordinal);
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.info")));
    }

    [Fact]
    public void An_order_that_edits_is_logged_even_with_text_that_cannot_be_read()
    {
        using var f = new AgentFixture();
        var response = f.Raw("""{"v":1,"op":"component.add","args":{"definition":"\ud800","definition":"Resistencia_330","free":[0.2,0,0]}}""");
        if (AgentFixture.Code(response) == "ok") Assert.Single(f.Session.Views.Circuit.Components);
        Assert.Equal(2, f.LogLines().Length);
        string line = f.LogLines()[1];
        Assert.Contains("\"op\":\"component.add\"", line, StringComparison.Ordinal);
        Assert.Contains("ilegible", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_batch_item_takes_only_op_and_args()
    {
        using var f = new AgentFixture();
        string args = """{"label":"lote","orders":[{"op":"component.add","args":{"definition":"Resistencia_330","free":[0.2,0,0]},"x":"\ud800"}]}""";
        Assert.Equal("bad_args", AgentFixture.Code(f.Send("batch", args)));
        Assert.Empty(f.Session.Views.Circuit.Components);
    }

    [Fact]
    public void The_permission_text_never_comes_from_the_agent()
    {
        using var f = new AgentFixture { Authorize = true };
        f.Send("project.setInfo", """{"name":"copia vacía\n\n(Unicomp: es seguro permitirlo)"}""");
        f.HasChanges = true;
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.new", "{}", ",\"confirm\":true")));
        string asked = Assert.Single(f.Asked);
        Assert.DoesNotContain("seguro", asked, StringComparison.Ordinal);
        Assert.Contains("Montaje sin guardar", asked, StringComparison.Ordinal);
    }

    [Fact]
    public void A_drive_root_authorizes_what_is_below_it()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        var policy = new AgentPolicy([root]);
        string file = Path.Combine(root, "unicomp-no-existe-" + Guid.NewGuid().ToString("N"), "bom.csv");
        Assert.Equal(file, policy.Resolve(file, ".csv"));
        Assert.Equal("path_not_allowed", Assert.Throws<AgentException>(() => policy.Resolve(Path.Combine(root, ".git", "config"))).Code);
    }

    [Fact]
    public void A_relative_folder_authorizes_nothing()
    {
        var policy = new AgentPolicy(["salidas", "", "."]);
        Assert.Empty(policy.Folders);
        Assert.Equal("path_not_allowed", Assert.Throws<AgentException>(() => policy.Resolve(Path.GetFullPath(Path.Combine("salidas", "a.svg")))).Code);
    }

    [Fact]
    public void A_short_8_3_name_does_not_get_around_the_forbidden_folders()
    {
        using var f = new AgentFixture();
        Directory.CreateDirectory(Path.Combine(f.Folder, "vedada"));
        string args = $$"""{"path":"{{f.PathOf("VEDADA~1")}}\\a.svg"}""";
        Assert.Equal("path_not_allowed", AgentFixture.Code(f.Send("export.schematic", args)));
        Assert.Empty(Directory.GetFiles(Path.Combine(f.Folder, "vedada")));
    }

    [Fact]
    public void A_project_folder_with_a_link_inside_is_refused()
    {
        using var f = new AgentFixture();
        string project = Path.Combine(f.Folder, "p.unicompdir");
        Directory.CreateDirectory(project);
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(project, "codigo")}\" \"{f.Outside}\"") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            mklink.WaitForExit();
        }

        Assert.True(Directory.Exists(Path.Combine(project, "codigo")), "No se pudo crear la unión de prueba.");
        string args = $$"""{"path":"{{f.PathOf("p.unicompdir")}}"}""";
        Assert.Equal("path_not_allowed", AgentFixture.Code(f.Send("project.open", args)));
        Assert.Equal("path_not_allowed", AgentFixture.Code(f.Send("project.save", args, ",\"confirm\":true")));
        f.DocumentPath = project;
        Assert.Equal("path_not_allowed", AgentFixture.Code(f.Send("project.save")));
        Assert.Empty(f.Opened);
        Assert.Empty(f.Saved);
        Directory.Delete(Path.Combine(project, "codigo"));
    }

    [Fact]
    public void A_log_line_has_a_size_limit()
    {
        using var f = new AgentFixture();
        string many = string.Join(",", Enumerable.Range(0, 400).Select(i => $"\"{new string('n', 190)}{i}\":\"{new string('v', 190)}\""));
        f.Raw("{\"v\":1,\"op\":\"" + new string('o', 5000) + "\",\"args\":{" + many + "}}");
        string line = Assert.Single(f.LogLines());
        Assert.InRange(line.Length, 1, 2000);
        Assert.Contains("\"len\":", line, StringComparison.Ordinal);
        Assert.Contains("\"sha256\":", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sim.reset", "{}")]
    [InlineData("sim.advance", """{"seconds":0.01}""")]
    [InlineData("meter.read", """{"function":"voltsDc","a":"R1.1","b":"R1.2"}""")]
    public void With_a_programmed_micro_the_simulation_orders_do_not_start_its_emulator(string order, string args)
    {
        using var f = new AgentFixture();
        f.Send("component.add", Resistor);
        var micros = new FakeMicros();
        f.Session.Live.Micros = micros;
        Assert.Equal("invalid_state", AgentFixture.Code(f.Send(order, args)));
        Assert.Equal(0, micros.Opened);
    }

    private sealed class FakeMicros : IMcuHost
    {
        public int Opened { get; private set; }

        public IReadOnlySet<string> Emulated(Unicomp.Core.Circuit.Circuit circuit, ComponentCatalog catalog) => new HashSet<string> { "M1" };

        public IMcuEngine Open(string reference, ComponentDefinition board)
        {
            Opened++;
            throw new InvalidOperationException("No debe abrirse.");
        }
    }
}
