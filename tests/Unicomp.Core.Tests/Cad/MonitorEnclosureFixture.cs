// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Disposición propuesta, no levantamiento físico. Fuentes y supuestos: docs/guia/caja-montaje.md.</summary>
internal static class MonitorEnclosureFixture
{
    public static ComponentCatalog Catalog() => CatalogJson.ReadFile(Path.Combine(StudentTestSupport.Root, "dist", "biblioteca", "catalogo.json"));

    public static Assembly Build()
    {
        var a = new Assembly();
        a.Layout3D.Boards.Clear();
        void Put(string reference, string id, float x, float y, float z)
        {
            a.Circuit.Components.Add(new(reference, id));
            a.Layout3D.Place(new(reference, new(x, y, z)));
        }
        // El manual sitúa U1 en f29 y U2 en f49; aquí sus orígenes conservan 20 pasos de 2,54 mm.
        Put("U1", "CI_DIP14", -.08f, .012f, 0);
        Put("U2", "CI_DIP8", -.0292f, .012f, 0);
        Put("U3", "MCP6002", .015f, .012f, -.035f);
        Put("ESP", "ESP32_DevKit_30P", .067f, .012f, 0);
        Put("B1", "Bateria_9V_clip", -.06f, .012f, .05f);
        Put("B2", "Bateria_9V_clip", -.005f, .012f, .05f);
        Put("TEMP", "DS18B20", .15f, .012f, -.02f);
        Put("RA", "Resistencia_1M", -.15f, .012f, -.02f);
        Put("LA", "Resistencia_1M", -.15f, .012f, .02f);
        Put("GSR1", "Resistencia_1k", -.15f, .012f, -.055f);
        Put("GSR2", "Resistencia_1k", -.15f, .012f, -.07f);
        void Wire(string id, string ar, string ap, string br, string bp) => a.Layout3D.Wires.Add(new(id,
            Terminal.Of(new PinRef(ar, ap)), Terminal.Of(new PinRef(br, bp)), Shape: Core.Layout3D.WireShape.Straight));
        Wire("ecg-adc", "U2", "7", "ESP", "G34");
        Wire("gsr-adc", "U3", "1", "ESP", "G35");
        Wire("temperatura", "TEMP", "DQ", "ESP", "G4");
        Wire("temp-vcc", "TEMP", "VDD", "ESP", "3V3");
        Wire("temp-gnd", "TEMP", "GND", "ESP", "GND");
        Wire("ra", "U1", "3", "RA", "1");
        Wire("la", "U1", "10", "LA", "1");
        Wire("gsr1", "U3", "2", "GSR1", "1");
        Wire("gsr2", "ESP", "GND", "GSR2", "1");
        return a;
    }

    public static EnclosureSpec Spec() => new(new Aabb(new(-.11f, 0, -.08f), new(.1f, .055f, .085f)),
        ["U1", "U2", "U3", "ESP", "B1", "B2"]) { Ip = true };

    public static Simulator Loads()
    {
        // Equivalentes térmicos declarados: no simulan el ECG ni firmware, solo sus consumos.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(18)) { Name = "alimentacion-ECG" });
        sim.Add(new VoltageSource(2, 0, new Dc(3.3)) { Name = "alimentacion-logica" });
        sim.Add(new Resistor(1, 0, 3000) { Name = "U1" });
        sim.Add(new Resistor(1, 0, 6000) { Name = "U2" });
        sim.Add(new Resistor(2, 0, 33000) { Name = "U3" });
        sim.Add(new Resistor(2, 0, 11) { Name = "ESP" });
        sim.Add(new Resistor(2, 0, 2200) { Name = "TEMP" });
        sim.Step(.001);
        return sim;
    }
}
