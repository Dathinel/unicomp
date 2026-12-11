// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.BuiltIn;

namespace Unicomp.Core.Tests.Devices;

/// <summary>La cara física (§4.2) de los modelos de F4: lo que piden al eje y lo que leen de la física, sin Jolt.</summary>
public sealed class PhysicsFaceTests
{
    /// <summary>Lo que la escena le pasa a un modelo: lecturas con nombre, lo pedido y los flancos del paso.</summary>
    private sealed class World(double time = 0) : IPhysicsContext
    {
        public Dictionary<string, double> Readings { get; } = [];
        public Dictionary<string, double> Applied { get; } = [];
        public List<(double Time, bool Level)> Slot { get; } = [];
        public double Time => time;
        public bool TryRead(string quantity, out double value) => Readings.TryGetValue(quantity, out value);
        public void Apply(string output, double value) => Applied[output] = value;
        public IReadOnlyList<(double Time, bool Level)> Edges(string signal) => signal == "slot" ? Slot : [];
    }

    private static PwmDescriptor Pulse(double us) => new(0, 0, true, 20_000_000_000, (ulong)(us * 1e6), 0, 16, 1);

    [Fact]
    public void El_servo_pide_al_eje_el_angulo_del_pulso_y_su_brazo_es_el_de_la_fisica()
    {
        var servo = new Servo(Servo.Sg90, F4Catalog.Catalog.Get("Servo_SG90"));
        var host = new TestDeviceHost();
        servo.Attach(host);
        var world = new World();
        // Sin pulso todavía: suelto.
        servo.Physics(world, 1e-3);
        Assert.True(double.IsNaN(world.Applied["target"]));
        servo.OnPwm("SIG", Pulse(1450));
        servo.Physics(world, 1e-3);
        Assert.Equal(Math.PI / 2, world.Applied["target"], 1e-9);
        // El brazo está donde lo deja la física (bloqueado a 30°), no donde lo llevaría la velocidad de la hoja.
        world.Readings["angle"] = Math.PI / 6;
        servo.Physics(world, 1e-3);
        host.RunTimers(servo, 1);
        Assert.Equal(30, servo.Angle, 9);
        Assert.Equal(30, servo.Visual.Values["angle"], 9);
    }

    [Fact]
    public void El_driver_de_paso_a_paso_pide_el_angulo_de_sus_pasos_y_ensena_el_del_eje()
    {
        var driver = new StepDriver(StepDriver.Tmc2208, F4Catalog.Catalog.Get("TMC2208"));
        driver.Attach(new TestDeviceHost());
        // TMC2208 con MS1 = MS2 = 0: 8 micropasos; 16 flancos de subida son 2 pasos de 1,8°.
        for (int i = 0; i < 16; i++)
        {
            driver.OnPin(new PinEvent("STEP", true, i * 1e-3));
            driver.OnPin(new PinEvent("STEP", false, i * 1e-3 + 5e-4));
        }
        var world = new World();
        world.Readings["angle"] = 3 * Math.PI / 180;
        driver.Physics(world, 1e-3);
        Assert.Equal(-3.6 * Math.PI / 180, world.Applied["target"], 1e-12);
        Assert.Equal(3, driver.Visual.Values[$"angle@{driver.Motor}"], 9);
    }

    [Fact]
    public void El_MPU6050_del_descriptor_lee_la_aceleracion_y_el_giro_de_su_pieza()
    {
        var factory = DeviceRegistry.For("GY-521_MPU6050").Single();
        var host = new TestDeviceHost();
        var mpu = factory.Create(new DeviceCreate("U5", F4Catalog.Catalog.Get("GY-521_MPU6050"), new Circuit.ComponentInstance("U5", "GY-521_MPU6050")));
        mpu.Attach(host);
        var world = new World();
        world.Readings["acceleration.z"] = 9.80665;
        world.Readings["acceleration.x"] = -4.903325;
        world.Readings["angularVelocity.y"] = Math.PI;
        mpu.Physics(world, 1e-3);
        Assert.Equal(1, host.Quantities["az"], 12);
        Assert.Equal(-0.5, host.Quantities["ax"], 12);
        Assert.Equal(180, host.Quantities["gy"], 9);
        // La temperatura no viene de la física: sigue la de fábrica.
        Assert.Equal(25, host.Quantities["T"]);
    }

    [Fact]
    public void El_H206_saca_cada_cambio_de_ranura_en_su_instante()
    {
        var h206 = new H206();
        var host = new TestDeviceHost();
        h206.Attach(host);
        var world = new World(0.010);
        world.Slot.AddRange([(0.0102, false), (0.0107, true)]);
        h206.Physics(world, 1e-3);
        Assert.Equal([(0.0102, 1), (0.0107, 0)], host.Scheduled);
        host.RunTimers(h206, 0.011);
        // Haz cortado: alto; por la ranura: bajo.
        Assert.Equal([("D0", false), ("D0", true), ("D0", false)], host.Pins);
    }

    [Fact]
    public void El_FC51_ve_un_obstaculo_dentro_de_su_alcance_y_no_una_superficie_negra()
    {
        var fc51 = new Fc51();
        var host = new TestDeviceHost();
        fc51.Attach(host);
        var world = new World();
        world.Readings["distance"] = 0.05;
        world.Readings["reflectance"] = 0.6;
        fc51.Physics(world, 1e-3);
        Assert.Equal(("OUT", (bool?)false), host.Pins[^1]);
        world.Readings["reflectance"] = 0.05;
        fc51.Physics(world, 1e-3);
        Assert.Equal(("OUT", (bool?)true), host.Pins[^1]);
        // Nada en el alcance del rayo: lejos.
        world.Readings.Clear();
        fc51.Physics(world, 1e-3);
        Assert.Equal(100, host.Quantities["distancia"]);
        Assert.False(fc51.Obstacle);
    }

    [Fact]
    public void El_TCRT5000_baja_DO_con_una_superficie_blanca_cerca_y_no_lejos()
    {
        var tcrt = new Tcrt5000();
        var host = new TestDeviceHost();
        tcrt.Attach(host);
        var world = new World();
        world.Readings["reflectance"] = 0.9;
        world.Readings["distance"] = 0.0025;
        tcrt.Physics(world, 1e-3);
        Assert.Equal(0.9, tcrt.Signal, 9);
        Assert.Equal(("DO", (bool?)false), host.Pins[^1]);
        world.Readings["distance"] = 0.010;
        tcrt.Physics(world, 1e-3);
        Assert.Equal(0.9 / 16, tcrt.Signal, 9);
        Assert.Equal(("DO", (bool?)true), host.Pins[^1]);
    }

    /// <summary>Lo que hace readRangeSingleMillimeters() de la biblioteca VL53L0X de Pololu, con la distancia de la física.</summary>
    [Fact]
    public void El_VL53L0X_mide_la_distancia_de_la_fisica_como_la_lee_la_biblioteca_de_Pololu()
    {
        var tof = new Vl53l0x();
        var host = new TestDeviceHost();
        tof.Attach(host);
        void Write(params byte[] bytes)
        {
            tof.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, host.Time));
            foreach (byte b in bytes) tof.OnI2c(new I2cTransaction(I2cEventKind.Write, false, b, host.Time));
            tof.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, host.Time));
        }
        byte[] Read(byte register, int count)
        {
            Write(register);
            tof.OnI2c(new I2cTransaction(I2cEventKind.Start, true, 0, host.Time));
            return [.. Enumerable.Range(0, count).Select(_ => tof.OnI2c(new I2cTransaction(I2cEventKind.Read, true, 0, host.Time)).Data)];
        }
        Assert.Equal(0xEE, Read(0xC0, 1)[0]);
        var world = new World();
        world.Readings["distance"] = 0.1234;
        tof.Physics(world, 1e-3);
        // En la página 1, 0x00 no es SYSRANGE_START: no mide.
        Write(0xFF, 0x01);
        Write(0x00, 0x01);
        Write(0xFF, 0x00);
        Assert.Empty(host.Scheduled);
        Write(0x00, 0x01);
        Assert.Equal(0, Read(0x00, 1)[0] & 0x01);
        Assert.Equal(0, Read(0x13, 1)[0] & 0x07);
        host.RunTimers(tof, 0.034);
        Assert.NotEqual(0, Read(0x13, 1)[0] & 0x07);
        var range = Read(0x1E, 2);
        Assert.Equal(123, range[0] << 8 | range[1]);
        Write(0x0B, 0x01);
        Assert.Equal(0, Read(0x13, 1)[0] & 0x07);
        // Sin blanco en el alcance: 8190.
        world.Readings.Clear();
        tof.Physics(world, 1e-3);
        Write(0x00, 0x01);
        host.RunTimers(tof, 0.07);
        range = Read(0x1E, 2);
        Assert.Equal(8190, range[0] << 8 | range[1]);
    }

    /// <summary>Hallazgo 4 de la revisión ucrev1: al descolgar la física, lo que el modelo tomó de ella (el eco, el eje) vuelve a lo suyo.</summary>
    [Fact]
    public void Sin_fisica_el_HC_SR04_y_los_drivers_de_paso_vuelven_a_su_distancia_y_a_su_angulo()
    {
        var us = new HcSr04();
        var host = new TestDeviceHost();
        us.Attach(host);
        double speed = 331.3 + 0.606 * 20;
        void Trigger(double t)
        {
            us.OnPin(new PinEvent("TRIG", true, t));
            us.OnPin(new PinEvent("TRIG", false, t + 20e-6));
        }
        var world = new World();
        world.Readings["distance"] = 1.0;
        us.Physics(world, 1e-3);
        Trigger(0);
        Assert.Equal(2 * 1.0 / speed, us.LastEcho, 9);
        host.RunTimers(us, 0.1);
        host.Quantities["distancia"] = 50;
        us.PhysicsDetached();
        Trigger(0.2);
        Assert.Equal(2 * 0.5 / speed, us.LastEcho, 9);

        var driver = new StepDriver(StepDriver.Tmc2208, F4Catalog.Catalog.Get("TMC2208"));
        driver.Attach(new TestDeviceHost());
        world = new World();
        world.Readings["angle"] = 3 * Math.PI / 180;
        driver.Physics(world, 1e-3);
        Assert.Equal(3, driver.Visual.Values[$"angle@{driver.Motor}"], 9);
        driver.PhysicsDetached();
        Assert.Equal(driver.Angle, driver.Visual.Values[$"angle@{driver.Motor}"]);
        Assert.Null(driver.Shaft);

        var uln = new Uln2003Stepper();
        uln.Attach(new TestDeviceHost());
        uln.Physics(world, 1e-3);
        Assert.NotNull(uln.Shaft);
        uln.PhysicsDetached();
        Assert.Null(uln.Shaft);
    }
}
