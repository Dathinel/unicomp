// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Circuit;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Simulation;

/// <summary>
/// MNA disperso (diseno-micros-fisica.md §8.2): la LU dispersa con orden de mínimo grado da lo mismo que la densa (la
/// estación, al microvoltio) y una escena sintética de 200 nodos mide la ganancia.
/// </summary>
public class SparseMnaTests(ITestOutputHelper output)
{
    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>La estación con los dos sensores, el comparador y el ESP32 sin emular, en un solver u otro.</summary>
    private static CircuitSimulation Estacion(MnaSolver solver)
    {
        var c = EstacionMeteoTests.Estacion();
        c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
        c.Connect(Pin("U3.3V3"), Pin("U4.VDD"));
        c.Connect(Pin("U3.GND"), Pin("U4.GND"));
        c.Connect(Pin("U3.G21"), Pin("U4.SDA"));
        c.Connect(Pin("U3.G22"), Pin("U4.SCL"));
        var sim = CircuitAnalysis.Simulation(c, EstacionMeteoTests.Catalog);
        sim.Simulator.Solver = solver;
        return sim;
    }

    [Fact]
    public void La_estacion_da_los_mismos_milivoltios_con_el_MNA_disperso()
    {
        var dense = Estacion(MnaSolver.Dense);
        var sparse = Estacion(MnaSolver.Sparse);
        Assert.True(dense.Simulator.OperatingPoint());
        Assert.True(sparse.Simulator.OperatingPoint());
        Assert.False(dense.Simulator.IsSparse);
        Assert.True(sparse.Simulator.IsSparse);
        int nodes = dense.Nodes.Count;
        double worst = 0;
        void Compare()
        {
            for (int n = 0; n < nodes; n++)
                worst = Math.Max(worst, Math.Abs(dense.Simulator.Voltage(n) - sparse.Simulator.Voltage(n)));
        }
        Compare();
        for (int i = 0; i < 2000; i++)
        {
            dense.Simulator.Step(1e-5);
            sparse.Simulator.Step(1e-5);
            Assert.Equal(dense.Simulator.Converged, sparse.Simulator.Converged);
            if (i % 50 == 0) Compare();
        }
        Compare();
        var (a, l, u) = sparse.Simulator.SparseNonzeros!.Value;
        output.WriteLine($"Estación: {sparse.Simulator.Unknowns} incógnitas, {nodes} nodos; A {a}, L {l}, U {u} no nulos; diferencia máxima {worst * 1e6:0.000} µV");
        // «Los mismos milivoltios»: ni un microvoltio de diferencia en ningún nodo en 20 ms de transitorio.
        Assert.True(worst < 1e-6, $"diferencia de {worst} V");
    }

    /// <summary>Redes aleatorias de resistencias con fuentes de tensión ideales (filas de rama con la diagonal a cero).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Redes_aleatorias_con_fuentes_coinciden_con_la_densa(int seed)
    {
        double[] Solve(MnaSolver solver)
        {
            var random = new Random(seed);
            int n = 30 + seed * 7;
            var sim = new Simulator(n) { Solver = solver };
            for (int i = 1; i < n; i++) sim.Add(new Resistor(i, random.Next(0, i), 100 + random.NextDouble() * 10_000));
            for (int k = 0; k < n; k++) sim.Add(new Resistor(random.Next(0, n), random.Next(0, n), 10 + random.NextDouble() * 1000));
            for (int k = 0; k < 4; k++) sim.Add(new VoltageSource(1 + random.Next(n - 1), 0, new Dc(random.NextDouble() * 12)));
            sim.Add(new CurrentSource(0, n - 1, new Dc(1e-3)));
            sim.Step(1e-6);
            return [.. Enumerable.Range(0, n).Select(i => sim.Voltage(i))];
        }
        var dense = Solve(MnaSolver.Dense);
        var sparse = Solve(MnaSolver.Sparse);
        for (int i = 0; i < dense.Length; i++) Assert.Equal(dense[i], sparse[i], 9);
    }

    /// <summary>
    /// Determinismo (§2.4.2): medir con el óhmetro entre pasos (el bus I²C lo hace en cada inicio, la App al tramo) no cambia
    /// ni un bit la marcha. La refactorización reutiliza los pivotes de la vez anterior; si el óhmetro los cambiaba, la traza
    /// del micro dependía de los tramos (EstacionFirmwareTests.Diez_corridas…).
    /// </summary>
    [Fact]
    public void Medir_resistencias_entre_pasos_no_cambia_ni_un_bit_la_marcha()
    {
        var quiet = Scene(6, 10, MnaSolver.Sparse);
        var measured = Scene(6, 10, MnaSolver.Sparse);
        for (int i = 0; i < 200; i++)
        {
            quiet.Step(1e-6);
            if (i % 7 == 0) Assert.True(double.IsFinite(measured.MeasureResistance(1 + i % 60, 0)));
            measured.Step(1e-6);
        }
        for (int n = 0; n < 61; n++) Assert.Equal(BitConverter.DoubleToInt64Bits(quiet.Voltage(n)), BitConverter.DoubleToInt64Bits(measured.Voltage(n)));
    }

    [Fact]
    public void Dos_fuentes_enfrentadas_son_singulares_tambien_en_dispersa()
    {
        var sim = new Simulator(2) { Solver = MnaSolver.Sparse };
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new VoltageSource(1, 0, new Dc(3)));
        sim.Step(1e-3);
        Assert.False(sim.Converged);
        Assert.Equal(0, sim.Voltage(1));
    }

    [Fact]
    public void El_patron_que_crece_rehace_el_orden()
    {
        var sim = new Simulator(4) { Solver = MnaSolver.Sparse };
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(2, 0, 1000));
        var sw = sim.Add(new Unicomp.Core.Simulation.Switch(2, 3, false));
        sim.Add(new Resistor(3, 0, 1000));
        sim.Step(1e-3);
        Assert.Equal(5, sim.Voltage(2), 4);
        sw.Closed = true;
        sim.Step(1e-3);
        Assert.Equal(10.0 * 500 / 1500, sim.Voltage(2), 3);
    }

    /// <summary>
    /// Escena sintética de 200 nodos (§8.2): una rejilla de 10×20 con resistencias y condensadores a tierra, 20 diodos (Newton
    /// refactoriza en cada vuelta) y 4 fuentes. Mide µs por paso con la LU densa y con la dispersa.
    /// </summary>
    internal static Simulator Scene(int rows, int cols, MnaSolver solver)
    {
        int Node(int r, int c) => 1 + r * cols + c;
        var sim = new Simulator(1 + rows * cols) { Solver = solver };
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                if (c + 1 < cols) sim.Add(new Resistor(Node(r, c), Node(r, c + 1), 1000 + 10 * ((r * 7 + c) % 13)));
                if (r + 1 < rows) sim.Add(new Resistor(Node(r, c), Node(r + 1, c), 2200 + 10 * ((r + c * 3) % 11)));
                sim.Add(new Capacitor(Node(r, c), 0, 1e-9 * (1 + (r + c) % 5)));
            }
        for (int c = 0; c < cols; c++) sim.Add(new Diode(Node(rows - 1, c), 0));
        for (int k = 0; k < 4; k++) sim.Add(new VoltageSource(Node(0, k * cols / 4), 0, new Dc(3.3 + k)));
        return sim;
    }

    [Fact]
    public void Una_escena_de_200_nodos_va_mas_rapida_en_dispersa()
    {
        const int steps = 200;
        (double Micros, double[] V, Simulator Sim) Run(MnaSolver solver)
        {
            var sim = Scene(10, 20, solver);
            sim.Step(1e-6); // calienta: rearma, orden y JIT
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < steps; i++) sim.Step(1e-6);
            clock.Stop();
            return (clock.Elapsed.TotalMicroseconds / steps, [.. Enumerable.Range(0, 201).Select(i => sim.Voltage(i))], sim);
        }
        var dense = Run(MnaSolver.Dense);
        var sparse = Run(MnaSolver.Sparse);
        var (a, l, u) = sparse.Sim.SparseNonzeros!.Value;
        output.WriteLine($"200 nodos ({sparse.Sim.Unknowns} incógnitas, {sparse.Sim.LastIterations} vueltas de Newton en el último paso): densa {dense.Micros:0} µs/paso, dispersa {sparse.Micros:0} µs/paso ({dense.Micros / sparse.Micros:0.0}×); A {a}, L {l}, U {u}");
        for (int i = 0; i < 201; i++) Assert.Equal(dense.V[i], sparse.V[i], 9);
        // Margen holgado: el equipo corre otras rondas a la vez; la ganancia medida está en experimentos.md.
        Assert.True(sparse.Micros < dense.Micros, $"dispersa {sparse.Micros:0} µs, densa {dense.Micros:0} µs");
    }
}
