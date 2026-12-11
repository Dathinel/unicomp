// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Rp2040;
using Unicomp.Core.Stm32;
using Unicomp.Core.Tests.Avr;
using Unicomp.Core.Tests.Rp2040;
using Unicomp.Core.Tests.Stm32;

namespace Unicomp.Core.Tests.Cosim;

public sealed class I2cCrossFamilyTests
{
    private sealed class Host(string master, string slave, string masterImage, string slaveImage) : IMcuHost
    {
        public List<IMcuEngine> Opened { get; } = [];
        public IReadOnlySet<string> Emulated(Circuit.Circuit circuit, ComponentCatalog catalog) => new HashSet<string> { "M1", "S1" };
        public IMcuEngine Open(string reference, ComponentDefinition board)
        {
            string family = reference == "M1" ? master : slave;
            string image = reference == "M1" ? masterImage : slaveImage;
            IMcuEngine engine = family switch
            {
                "avr" => new AvrHost().With(reference, image).Open(reference, board),
                "rp" => new Rp2040Mcu(reference, new Rp2040McuOptions(image)),
                _ => new RenodeMcu(reference, new RenodeMcuOptions(image, McuFamily.Of(board)!)),
            };
            Opened.Add(engine);
            return engine;
        }
    }

    private static string Build(string family, string name, string sketch) => family switch
    {
        "avr" => AvrBench.Hex(name, sketch),
        "rp" => Rp2040Bench.Uf2(name, sketch),
        _ => Stm32Bench.Elf(name, sketch),
    };

    private static (string Board, string Sda, string Scl) Pins(string family) => family switch
    {
        "avr" => ("Placa_Uno_R3", "A4", "A5"),
        "rp" => ("Placa_Pico", "GP4", "GP5"),
        _ => ("Placa_Blue_Pill", "PB7", "PB6"),
    };

    [I2cCrossFamilyTheory]
    [InlineData("avr", "rp", false)] [InlineData("avr", "rp", true)]
    [InlineData("rp", "avr", false)] [InlineData("rp", "avr", true)]
    [InlineData("stm", "avr", false)] [InlineData("stm", "avr", true)]
    [InlineData("stm", "rp", false)] [InlineData("stm", "rp", true)]
    public void Maestro_espera_onRequest_de_otra_familia(string master, string slave, bool reverse)
    {
        string writer = """
            #include <Wire.h>
            void setup() {
              Serial.begin(115200);
            #ifdef ARDUINO_ARCH_STM32
              Wire.setSDA(PB7); Wire.setSCL(PB6);
            #endif
              Wire.begin(); delay(100);
            }
            void loop() {
              Wire.beginTransmission(8); Wire.write(0x42); int e = Wire.endTransmission(false);
              int n = Wire.requestFrom(8, 4); Serial.print("SCL="); Serial.print(e); Serial.print(","); Serial.print(n); Serial.print(":");
              while (Wire.available()) Serial.write(Wire.read()); Serial.println(); delay(50);
            }
            """;
        string reader = """
            #include <Wire.h>
            volatile bool got;
            void rx(int n) { got = Wire.available() && Wire.read() == 0x42; while (Wire.available()) Wire.read(); }
            void req() { delayMicroseconds(200); Wire.write(got ? "hola" : "FAIL"); }
            void setup() { Wire.begin(8); Wire.onReceive(rx); Wire.onRequest(req); }
            void loop() { delay(1); }
            """;
        var host = new Host(master, slave, Build(master, "CruceMaestro", writer), Build(slave, "CruceEsclavo", reader));
        var catalog = Rp2040CosimTests.Catalog.Value with
        {
            Components = [.. Rp2040CosimTests.Catalog.Value.Components.Concat(AvrCosimTests.Catalog.Value.Components)
                .Concat(Stm32Bench.Catalog.Value.Components).DistinctBy(d => d.Id)],
        };
        var mp = Pins(master); var sp = Pins(slave);
        var c = new Circuit.Circuit();
        var boards = new[] { new ComponentInstance("M1", mp.Board), new ComponentInstance("S1", sp.Board) };
        c.Components.AddRange(reverse ? boards.Reverse() : boards);
        void Wire(string a, string b) => c.Connect(GuideStep.ParsePin(a), GuideStep.ParsePin(b));
        Wire("M1.GND", "S1.GND");
        if (master == "avr" || slave == "avr")
        {
            c.Components.Add(new ComponentInstance("L1", "Conversor_Nivel_BSS138_4ch"));
            Wire("L1.GND", "M1.GND");
            Wire("L1.HV", master == "avr" ? "M1.5V" : "S1.5V");
            Wire("L1.LV", master == "avr" ? "S1.3V3" : "M1.3V3");
            string ml = master == "avr" ? "HV" : "LV", sl = slave == "avr" ? "HV" : "LV";
            Wire($"M1.{mp.Sda}", $"L1.{ml}1"); Wire($"S1.{sp.Sda}", $"L1.{sl}1");
            Wire($"M1.{mp.Scl}", $"L1.{ml}2"); Wire($"S1.{sp.Scl}", $"L1.{sl}2");
        }
        else
        {
            Wire($"M1.{mp.Sda}", $"S1.{sp.Sda}"); Wire($"M1.{mp.Scl}", $"S1.{sp.Scl}");
            foreach (var (r, pin) in new[] { ("R1", mp.Sda), ("R2", mp.Scl) })
            {
                c.Components.Add(new ComponentInstance(r, "Resistencia_10k", 4_700));
                Wire($"{r}.1", "M1.3V3"); Wire($"{r}.2", $"M1.{pin}");
            }
        }
        using var live = new LiveSimulation(catalog) { Micros = host, FixedMicroQuantum = new CosimQuantum(1_000_000, false) };
        live.Set(c);
        for (int i = 0; i < 30 && !live.Serial("M1").Contains("SCL=0,4:hola", StringComparison.Ordinal); i++) live.Advance(0.05);
        Assert.All(host.Opened, e => Assert.Null(e.Fault));
        Assert.Contains("SCL=0,4:hola", live.Serial("M1"), StringComparison.Ordinal);
        Assert.DoesNotContain("FAIL", live.Serial("M1"), StringComparison.Ordinal);
    }
}

public sealed class I2cCrossFamilyTheoryAttribute : TheoryAttribute
{
    public I2cCrossFamilyTheoryAttribute()
    {
        if (AvrBench.Cli is null || !Rp2040Bench.ArduinoPico || !Stm32Bench.Core || RenodeLocator.Find() is null)
            Skip = "Requiere arduino-cli con AVR, RP2040 y STM32, y Renode.";
    }
}
