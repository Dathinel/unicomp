// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Physics;

/// <summary>
/// Acopla una escena con el circuito (§5.3): cada pieza mecánica con <see cref="MechPart.Device"/> se vuelve el actuador o sensor de su
/// pieza del circuito según el modelo de esta (servo, paso a paso, pulsador o final de carrera, motor DC, sensor Hall, encoder H206,
/// sensores de distancia, MPU6050), y cada motor de un estudio de movimiento conducido por un sensor (el viento del KY-024) hace girar
/// su eje a esa velocidad. Los que tienen modelo de dispositivo (F4) son su cara física (<see cref="IPhysicsDevice.Component"/>).
/// Convenciones de la pieza mecánica: la caja del servo con el eje en su origen y a lo largo de su +Y; el pulsador con la cara del émbolo
/// en su origen y el émbolo hacia +Y; el 49E en su origen, sensible a lo largo de su +Y; el motor DC y el paso a paso, la caja de la
/// bisagra de su eje (el paso a paso puede ser el motor o su driver); el H206, el disco que gira en su bisagra; los sensores de distancia
/// miran por su +Y desde su origen; el MPU6050 mide en los ejes de su pieza. El servo con su + y su − cableados toma la tensión real de
/// ellos (par, velocidad y reinicio); si no, la nominal. Una pieza con <see cref="MechPart.Belt"/> es una banda transportadora.
/// </summary>
public static partial class PhysicsCoupling
{
    [GeneratedRegex(@"1[-:](\d+)")]
    private static partial Regex Ratio();

    private static double Deg(double d) => d * Math.PI / 180;

    // El paso a paso: el driver de F4 cuenta los pasos y el motor pone par, pasos por vuelta e inercia (en el eje de salida).
    // NEMA 17 17HS4401: 0,4 N·m de retención, 200 pasos, 54 g·cm². 28BYJ-48 tras su reductora de 63,68:1: 34,3 mN·m (Kiatronics),
    // 2038 pasos enteros por vuelta, ≈ 1,5 rad/s a 1000 medios pasos por segundo; la inercia del rotor reflejada es estimada.
    private static StepperDrive Nema17(string part, string driver) => new(part, 0.4, 200, 60, 54e-7, driver) { Component = driver };

    private static StepperDrive Byj48(string part, string driver) => new(part, 0.0343, 2038, 1.5, 4.4e-5, driver) { Component = driver };

    private static readonly string[] StepDrivers = ["A4988", "TMC2208", "ULN2003"], CoilEnds = ["_1A", "_1B", "_2A", "_2B"], UlnOutputs = ["A", "B", "C", "D"];

    /// <summary>Los dispositivos que salen del montaje, ya añadidos a la escena (en el orden de las piezas, las bandas y luego los estudios).</summary>
    public static List<IPhysicsDevice> Attach(PhysicsScene scene, MechanicsModel model, Circuit.Circuit circuit, ComponentCatalog catalog, CommercialLibrary? commercials)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        var devices = new List<IPhysicsDevice>();
        var magnets = commercials is null ? [] : model.Parts
            .Select(p => MagnetOnPart.FromCommercial(p, commercials, p.Notes.Contains("norte hacia abajo", StringComparison.OrdinalIgnoreCase)))
            .OfType<MagnetOnPart>().ToList();
        CircuitNodes? nodes = null;
        // El driver de paso a paso conectado a un hilo del motor (sus bobinas 1A…2B o las salidas A…D del zócalo del ULN2003).
        string? DriverOf(string motor, ComponentDefinition def)
        {
            nodes ??= CircuitAnalysis.Nodes(circuit, catalog);
            var mine = def.Pins.Select(p => nodes.TryNode(new PinRef(motor, p.Name), out int n) ? n : -1).Where(n => n > 0).ToHashSet();
            return circuit.Components.FirstOrDefault(c => StepDrivers.Contains(c.DefinitionId) && catalog.Find(c.DefinitionId) is { } d
                && d.Pins.Any(p => (UlnOutputs.Contains(p.Name) || CoilEnds.Any(p.Name.EndsWith)) && nodes.TryNode(new PinRef(c.Reference, p.Name), out int n) && mine.Contains(n)))?.Reference;
        }
        // Un pin con algo más en su nodo (el + del servo cableado a una fuente); null si está al aire.
        PinRef? Wired(string reference, string pin)
        {
            nodes ??= CircuitAnalysis.Nodes(circuit, catalog);
            var me = new PinRef(reference, pin);
            if (!nodes.TryNode(me, out int n)) return null;
            return circuit.Components.Any(c => catalog.Find(c.DefinitionId) is { } d && d.Pins.Any(p => new PinRef(c.Reference, p.Name) != me
                && nodes.TryNode(new PinRef(c.Reference, p.Name), out int m) && m == n)) ? me : null;
        }
        foreach (var part in model.Parts)
        {
            if (part.Device is not { } reference) continue;
            if (circuit.Components.FirstOrDefault(c => c.Reference == reference) is not { } c || catalog.Find(c.DefinitionId) is not { } def)
            {
                scene.AddNotice("FISICA_SIN_PIEZA", $"«{part.Name}» es por fuera {reference}, que no está en el circuito: la física no la acopla.");
                continue;
            }
            var e = def.Electrical;
            var up = new Point3d(0, 1, 0);
            // Un sensor en una pieza que no es un cuerpo de la escena (sin malla) mira desde donde la deja su Pose.
            var (on, origin, look) = scene.FrameOf(part.Id) is not null ? (part.Id, default(Point3d), up) : ((string?)null, Rigid.FromPose(part.Pose).T, Rigid.FromPose(part.Pose).Rotate(up));
            IPhysicsDevice? device = (def.Id, e.Model, e.Behavior) switch
            {
                ("Servo_SG90", _, _) => new ServoDrive(part.Id, Devices.BuiltIn.Servo.Sg90, reference) { Component = reference, Supply = Wired(reference, "+"), Ground = Wired(reference, "-") },
                ("Servo_MG996R", _, _) => new ServoDrive(part.Id, Devices.BuiltIn.Servo.Mg996r, reference) { Component = reference, Supply = Wired(reference, "+"), Ground = Wired(reference, "-") },
                ("A4988" or "TMC2208", _, _) => Nema17(part.Id, reference),
                ("ULN2003", _, _) => Byj48(part.Id, reference),
                ("NEMA17_17HS4401", _, _) => DriverOf(reference, def) is { } d ? Nema17(part.Id, d) : null,
                ("28BYJ-48", _, _) => DriverOf(reference, def) is { } d ? Byj48(part.Id, d) : null,
                ("H206_encoder", _, _) => new EncoderDisk(part.Id, 20, reference) { Component = reference },
                // Cono y alcance de la hoja de cada uno: HC-SR04 15° y 4 m; VL53L0X 25° y 2 m; FC-51 y TCRT5000, su haz de IR (verificar).
                ("HC-SR04", _, _) => new RangeSensor(on, origin, look, Deg(15), 4, reference) { Component = reference },
                ("VL53L0X_GY-VL53L0XV2", _, _) => new RangeSensor(on, origin, look, Deg(12.5), 2, reference) { Component = reference },
                ("FC-51", _, _) => new RangeSensor(on, origin, look, Deg(17.5), 0.3, reference) { Component = reference },
                ("TCRT5000_modulo", _, _) => new RangeSensor(on, origin, look, Deg(5), 0.03, reference) { Component = reference },
                ("GY-521_MPU6050", _, _) => new InertialProbe(part.Id, default, reference) { Component = reference },
                (_, ElectricalModel.Switch, _) => new ContactSwitch(part.Id, default, up,
                    def.Id.Contains("carrera", StringComparison.OrdinalIgnoreCase) ? SwitchSpec.Microswitch : SwitchSpec.Tact6x6, reference),
                (_, ElectricalModel.Motor, _) => new DcMotorDrive(part.Id, reference,
                    Ratio().Match(def.Id) is { Success: true } m && int.TryParse(m.Groups[1].Value, PhysicsDevice.Es, out int ratio) && ratio > 0 ? ratio : e.Param("gear", 1), e.Param("efficiency", 1)),
                // El 49E en su pieza: el punto y el eje siguen a la pieza en la escena (no la Pose guardada, que el resolvedor puede mover).
                (_, _, "hall-module" or "hall-switch-module" or "hall-linear") when magnets.Count > 0 => scene.FrameOf(part.Id) is not null
                    ? new MagneticProbe(magnets, default, up, reference, part.Id)
                    : new MagneticProbe(magnets, Rigid.FromPose(part.Pose).T, Rigid.FromPose(part.Pose).Rotate(up), reference),
                _ => null,
            };
            if (device is null)
            {
                scene.AddNotice("FISICA_SIN_MODELO", $"«{part.Name}» es por fuera {reference} ({def.Id}), que todavía no tiene cara física" + (e.Behavior is "hall-module" or "hall-switch-module" or "hall-linear" ? " (no hay imanes del catálogo en el montaje)."
                    : def.Id is "NEMA17_17HS4401" or "28BYJ-48" ? " (no hay un A4988, TMC2208 o ULN2003 conectado a sus bobinas)." : "."));
                continue;
            }
            scene.Add(device);
            devices.Add(device);
        }
        foreach (var part in model.Parts)
        {
            if (part.Belt is not { } belt) continue;
            var conveyor = new ConveyorBelt(part.Id, new Point3d(belt.Direction.X, belt.Direction.Y, belt.Direction.Z), $"banda {part.Name}")
            {
                Speed = belt.Speed / 1000,
                Roller = belt.Roller is { } roller ? (roller, belt.RollerRadius / 1000) : null,
            };
            scene.Add(conveyor);
            devices.Add(conveyor);
        }
        foreach (var motor in model.MotionStudies.SelectMany(s => s.Motors).Where(m => m.Kind == MotorKind.Rotary && m.Sensor is not null))
        {
            if (circuit.Components.FirstOrDefault(c => c.Reference == motor.Sensor) is not { } c || catalog.Find(c.DefinitionId) is not { } def) continue;
            double hzPerUnit = def.Electrical.Param("hzPerUnit", 1), perTurn = Math.Max(motor.PulsesPerTurn, 1e-9);
            string sensor = motor.Sensor!;
            var drive = new RotorDrive(motor.Axis.PartId, sim => (sim?.Elements.GetValueOrDefault(sensor) is IStimulated s ? s.Stimulus : 0) * hzPerUnit * 2 * Math.PI / perTurn, name: motor.Id);
            scene.Add(drive);
            devices.Add(drive);
        }
        return devices;
    }
}
