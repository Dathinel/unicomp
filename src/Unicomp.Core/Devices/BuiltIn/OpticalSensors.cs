// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Horquilla óptica H206 (LM393 con un optoacoplador de ranura): D0 alto con el haz cortado y bajo cuando pasa por una ranura
/// (verificar con la hoja). Con física, la cara física es el disco de encoder de su eje (<c>Physics.EncoderDisk</c>): cada cambio de
/// ranura llega a D0 en su instante exacto, interpolado en el paso, aunque el MNA vaya a 100 µs. Sin física, el haz pasa.
/// </summary>
public sealed class H206 : IDeviceModel
{
    private IDeviceHost? _host;

    public DeviceInfo Info { get; } = new("h206", "H206", 1, DeviceLevel.CSharp,
        [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("D0", DevicePinRole.Output)])
    {
        Supply = new DeviceSupply(3.3, 5),
        Source = "Módulo H206 (FC-03): optoacoplador de ranura con LM393; salida alta con la ranura tapada (verificar con la hoja)",
    };

    public int Edges { get; private set; }

    public void Attach(IDeviceHost host)
    {
        _host = host;
        host.SetPin("D0", false);
    }

    public void Physics(IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        foreach (var (time, lit) in ctx.Edges("slot")) _host!.Schedule(time, lit ? 0 : 1);
    }

    public void OnTimer(int tag, double time)
    {
        Edges++;
        _host!.SetPin("D0", tag == 1);
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["flancos"] = Edges });
}

/// <summary>
/// Lo común de los sensores de infrarrojo por reflexión (FC-51, TCRT5000): la distancia (cm) y la reflectancia de lo que tienen delante
/// son magnitudes de la pieza que se mueven en la pestaña o que pone la física (rayo de <c>Physics.RangeSensor</c>), y la salida se
/// recalcula con cada paso de física o, sin ella, cada 10 ms.
/// </summary>
public abstract class ReflectiveSensor : IDeviceModel
{
    private const double Poll = 10e-3;
    private bool _physical;

    protected IDeviceHost Host { get; private set; } = null!;

    public abstract DeviceInfo Info { get; }

    public virtual Element? Electrical(ElementContext ctx) => null;

    public virtual DeviceVisual Visual => DeviceVisual.None;

    public void Attach(IDeviceHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Host = host;
        host.Quantities.TryAdd("distancia", 100);
        host.Quantities.TryAdd("reflectancia", 0.5);
        host.Schedule(host.Time, 0);
    }

    public void Physics(IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _physical = true;
        // Sin nada en el alcance del rayo, lo de delante está «lejos»: el máximo del deslizador.
        bool seen = ctx.TryRead("distance", out double m);
        Host.Quantities["distancia"] = seen ? m * 100 : Info.Quantities[0].Max;
        if (seen && ctx.TryRead("reflectance", out double r)) Host.Quantities["reflectancia"] = r;
        Update(Host.Quantities["distancia"], Host.Quantities["reflectancia"]);
    }

    /// <summary>Sin física vuelve a sondear la distancia y la reflectancia de la pieza (el sondeo se había parado).</summary>
    public void PhysicsDetached()
    {
        if (!_physical) return;
        _physical = false;
        Host.Schedule(Host.Time, 0);
    }

    public void OnTimer(int tag, double time)
    {
        if (_physical) return;
        Update(Host.Quantities["distancia"], Host.Quantities["reflectancia"]);
        Host.Schedule(time + Poll, 0);
    }

    protected abstract void Update(double cm, double reflectance);
}

/// <summary>
/// FC-51 (emisor y receptor de IR con LM393): OUT bajo con un obstáculo dentro del alcance que fija su potenciómetro (2–30 cm,
/// parámetro <c>alcance</c>, 10 cm por omisión); una superficie negra (reflectancia por debajo de 0,1) absorbe el IR y no se ve.
/// </summary>
public sealed class Fc51 : ReflectiveSensor
{
    public override DeviceInfo Info { get; } = new("fc-51", "FC-51", 1, DeviceLevel.CSharp,
        [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("OUT", DevicePinRole.Output)])
    {
        Supply = new DeviceSupply(3.3, 5),
        Source = "Módulo FC-51: LM393, salida baja con obstáculo, alcance de 2 a 30 cm con el potenciómetro (verificar con la hoja)",
        Quantities = [new("distancia", "Distancia", "cm", 0, 100, 100) { Physics = "distance" }, new("reflectancia", "Reflectancia IR", "", 0, 1, 0.5) { Physics = "reflectance" }],
    };

    public bool Obstacle { get; private set; }

    protected override void Update(double cm, double reflectance)
    {
        Obstacle = cm <= Host.Param("alcance", 10) && reflectance >= 0.1;
        Host.SetPin("OUT", !Obstacle);
    }

    public override DeviceVisual Visual => new(new Dictionary<string, double> { ["on"] = Obstacle ? 1 : 0 });
}

/// <summary>
/// Módulo TCRT5000 (sensor de reflexión con LM393): la corriente del fototransistor sigue a la reflectancia y cae con la distancia
/// fuera del máximo de 2,5 mm (hoja de Vishay, fig. 7: de 0,2 a 15 mm); AO baja con más luz (pull-up de 10 kΩ) y DO baja cuando AO pasa
/// del umbral del potenciómetro (parámetro <c>umbral</c>, fracción de VCC, 0,5).
/// </summary>
public sealed class Tcrt5000 : ReflectiveSensor
{
    private DevicePinDriver? _ao;

    public override DeviceInfo Info { get; } = new("tcrt5000", "TCRT5000", 1, DeviceLevel.CSharp,
        [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("DO", DevicePinRole.Output)])
    {
        Supply = new DeviceSupply(3.3, 5),
        Source = "Vishay TCRT5000 (rev. 1.7): fig. 7, corriente relativa con la distancia, máximo en 2,5 mm; módulo con LM393, DO bajo con reflexión",
        Quantities = [new("distancia", "Distancia", "cm", 0, 3, 3) { Physics = "distance" }, new("reflectancia", "Reflectancia IR", "", 0, 1, 0.5) { Physics = "reflectance" }],
    };

    /// <summary>Lo que llega al fototransistor, de 0 (nada) a 1 (blanco a 2,5 mm).</summary>
    public double Signal { get; private set; }

    public override Element? Electrical(ElementContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        // AO es analógica: un divisor entre VCC y GND (como el ciclo útil del PWM de DevicePinDriver) con la impedancia del pull-up.
        return _ao = new DevicePinDriver(ctx.Node("GND"), ctx.Node("VCC"), [ctx.Node("AO")], ohms: 10e3) { Name = $"{Host.Component}:AO" };
    }

    protected override void Update(double cm, double reflectance)
    {
        double mm = cm * 10;
        double falloff = mm <= 0 ? 0 : mm < 2.5 ? mm / 2.5 : Math.Pow(2.5 / mm, 2);
        Signal = Math.Clamp(reflectance * falloff, 0, 1);
        _ao?.SetDuty(0, 1 - Signal, Host.Time);
        Host.SetPin("DO", 1 - Signal > Host.Param("umbral", 0.5));
    }

    public override DeviceVisual Visual => new(new Dictionary<string, double> { ["on"] = Signal > 1 - Host.Param("umbral", 0.5) ? 1 : 0 });
}
