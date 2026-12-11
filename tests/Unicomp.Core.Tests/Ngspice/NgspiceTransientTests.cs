// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>
/// Los 4 circuitos de transitorio de docs/validacion-ngspice.md: mismo paso fijo en los dos motores, trapezoidal en
/// ambos, y ≤ 1 % en cada instante comparado. Si ngspice converge y Unicomp no, cuenta como fallo.
/// </summary>
public class NgspiceTransientTests
{
    /// <summary>Criterio del documento: relativa 1 %, con suelo absoluto del 1 % de la escala de la señal (en un paso por cero una relativa pura no significa nada).</summary>
    private static void Close(double expected, double actual, double fullScale, string name) =>
        Assert.True(Math.Abs(expected - actual) <= Math.Max(0.01 * Math.Abs(expected), 0.01 * fullScale),
            $"{name}: ngspice={expected:0.#########} Unicomp={actual:0.#########} (Δ {Math.Abs(expected - actual):0.#########})");

    [NgspiceFact]
    public void RC_escalon_de_5_V()
    {
        // τ = RC = 0,1 s: comparo la carga del condensador y la corriente de la fuente en 0,1 / 0,5 / 1 / 3 / 5 τ.
        const double dt = 1e-3;
        var c = new NgspiceBench.Circuit(3);
        var v = c.AddDc(1, 0, 5);
        c.AddResistor(1, 2, 1000);
        c.AddCapacitor(2, 0, 100e-6);
        RunBoth(c, dt, 0.5, ["v(2)", "i(v1)"],
            [() => c.Sim.Voltage(2), () => v.Current],
            [5, 5e-3], [0.01, 0.05, 0.1, 0.3, 0.5]);
    }

    [NgspiceFact]
    public void RL_escalon_de_5_V()
    {
        // τ = L/R = 1 ms: comparo la tensión del inductor (cae exponencial) y la corriente de la fuente (sube).
        const double dt = 1e-5;
        var c = new NgspiceBench.Circuit(3);
        var v = c.AddDc(1, 0, 5);
        c.AddResistor(1, 2, 1000);
        c.AddInductor(2, 0, 1);
        RunBoth(c, dt, 5e-3, ["v(2)", "i(v1)"],
            [() => c.Sim.Voltage(2), () => v.Current],
            [5, 5e-3], [0.1e-3, 0.5e-3, 1e-3, 3e-3, 5e-3]);
    }

    [NgspiceFact]
    public void Rectificador_de_media_onda()
    {
        // Senoidal 10 V/50 Hz, diodo y carga 1 kΩ con 100 µF: el rizado es donde se nota un integrador mal hecho.
        const double dt = 5e-5;
        var c = new NgspiceBench.Circuit(3);
        c.AddSine(1, 0, 10, 50);
        var d = c.AddDiode(1, 2);
        c.AddResistor(2, 0, 1000);
        c.AddCapacitor(2, 0, 100e-6);
        // La corriente del diodo es un pulso de ~medio milisegundo: ngspice adapta el paso y la fila más cercana
        // puede caer justo fuera del pulso, así que se compara el rizado — lo que pide el documento — en v(2).
        RunBoth(c, dt, 80e-3, ["v(2)", "v(1)"],
            [() => c.Sim.Voltage(2), () => c.Sim.Voltage(1)],
            [10, 10], [0.04, 0.045, 0.05, 0.055, 0.06, 0.07, 0.08]);
        Assert.True(d.Current > -1 && d.Current < 1);
    }

    [NgspiceFact]
    public void Astable_con_dos_BJT()
    {
        // Rb2 un 10 % más alta para que el arranque no dependa del ruido; interesa sobre todo si converge.
        const double dt = 2e-5;
        var c = new NgspiceBench.Circuit(6);
        c.AddDc(1, 0, 9);
        c.AddResistor(1, 2, 1000);
        c.AddResistor(1, 3, 1000);
        c.AddResistor(1, 4, 100e3);
        c.AddResistor(1, 5, 110e3);
        c.AddCapacitor(2, 5, 1e-6);
        c.AddCapacitor(3, 4, 1e-6);
        c.AddBjt(2, 4, 0, pnp: false);
        c.AddBjt(3, 5, 0, pnp: false);
        RunBoth(c, dt, 50e-3, ["v(2)", "v(3)"],
            [() => c.Sim.Voltage(2), () => c.Sim.Voltage(3)],
            [9, 9], [0.02, 0.03, 0.04, 0.05]);
    }

    [Fact]
    public void Wrdata_command_names_only_the_file_so_a_folder_with_spaces_cannot_split_it()
    {
        string dir = @"C:\Users\Daniel Pérez\tmp";
        string data = Path.Combine(dir, "tran-123.dat");
        string cmd = NgspiceBench.WrdataCommand(data, "v(1)", "v(2)");
        Assert.Equal("wrdata tran-123.dat v(1) v(2)", cmd);
    }

    /// <summary>
    /// Corre el transitorio en Unicomp paso a paso (falla si no converge donde ngspice sí) guardando los valores en
    /// los instantes comparados, pide a ngspice la misma corrida con el mismo paso y cierra con el criterio.
    /// </summary>
    private static void RunBoth(NgspiceBench.Circuit c, double dt, double stop, string[] vectors,
        Func<double>[] probes, double[] scales, double[] instants)
    {
        var ours = new Dictionary<double, double[]>();
        foreach (double t in instants)
        {
            while (c.Sim.Time < t - dt / 2)
            {
                c.Sim.Step(dt);
                Assert.True(c.Sim.Converged, $"Unicomp no converge en t={c.Sim.Time:0.######} s donde ngspice sí (it={c.Sim.LastIterations})");
            }

            ours[t] = probes.Select(p => p()).ToArray();
        }

        var ng = NgspiceBench.Transient(c, dt, stop, vectors);
        foreach (double t in instants)
        {
            for (int k = 0; k < vectors.Length; k++)
            {
                Close(NgspiceBench.At(ng[vectors[k]], t), ours[t][k], scales[k], $"{vectors[k]} en t={t}");
            }
        }
    }
}
