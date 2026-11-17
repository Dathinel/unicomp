using System.Text.RegularExpressions;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Physics;

/// <summary>
/// Acopla una escena con el circuito (§5.3): cada pieza mecánica con <see cref="MechPart.Device"/> se vuelve el actuador o sensor de su
/// pieza del circuito según el modelo de esta (servo, pulsador o final de carrera, motor DC, sensor Hall), y cada motor de un estudio
/// de movimiento conducido por un sensor (el viento del KY-024) hace girar su eje a esa velocidad. Convenciones de la pieza mecánica:
/// la caja del servo con el eje en su origen y a lo largo de su +Y; el pulsador con la cara del émbolo en su origen y el émbolo hacia +Y;
/// el 49E en su origen, sensible a lo largo de su +Y; el motor, la caja de la bisagra de su eje.
/// </summary>
public static partial class PhysicsCoupling
{
    [GeneratedRegex(@"1[-:](\d+)")]
    private static partial Regex Ratio();

    /// <summary>Los dispositivos que salen del montaje, ya añadidos a la escena (en el orden de las piezas, luego los estudios).</summary>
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
        var up = new Point3d(0, 1, 0);
        foreach (var part in model.Parts)
        {
            if (part.Device is not { } reference) continue;
            if (circuit.Components.FirstOrDefault(c => c.Reference == reference) is not { } c || catalog.Find(c.DefinitionId) is not { } def)
            {
                scene.AddNotice("FISICA_SIN_PIEZA", $"«{part.Name}» es por fuera {reference}, que no está en el circuito: la física no la acopla.");
                continue;
            }
            var e = def.Electrical;
            IPhysicsDevice? device = (def.Id, e.Model, e.Behavior) switch
            {
                ("Servo_SG90", _, _) when def.Pins.Count > 0 => new ServoDrive(part.Id, ServoSpec.Sg90, reference) { Signal = new PinRef(reference, def.Pins[0].Name) },
                ("Servo_MG996R", _, _) when def.Pins.Count > 0 => new ServoDrive(part.Id, ServoSpec.Mg996r, reference) { Signal = new PinRef(reference, def.Pins[0].Name) },
                (_, ElectricalModel.Switch, _) => new ContactSwitch(part.Id, default, up,
                    def.Id.Contains("carrera", StringComparison.OrdinalIgnoreCase) ? SwitchSpec.Microswitch : SwitchSpec.Tact6x6, reference),
                (_, ElectricalModel.Motor, _) => new DcMotorDrive(part.Id, reference,
                    Ratio().Match(def.Id) is { Success: true } m && int.TryParse(m.Groups[1].Value, PhysicsDevice.Es, out int ratio) && ratio > 0 ? ratio : e.Param("gear", 1), e.Param("efficiency", 1)),
                // El 49E en su pieza: el punto y el eje siguen a la pieza en la escena (no la Pose guardada, que el resolvedor puede mover).
                (_, _, "hall-module" or "hall-switch-module") when magnets.Count > 0 => scene.FrameOf(part.Id) is not null
                    ? new MagneticProbe(magnets, default, up, reference, part.Id)
                    : new MagneticProbe(magnets, Rigid.FromPose(part.Pose).T, Rigid.FromPose(part.Pose).Rotate(up), reference),
                _ => null,
            };
            if (device is null)
            {
                scene.AddNotice("FISICA_SIN_MODELO", $"«{part.Name}» es por fuera {reference} ({def.Id}), que todavía no tiene cara física" + (e.Behavior is "hall-module" or "hall-switch-module" ? " (no hay imanes del catálogo en el montaje)." : "."));
                continue;
            }
            scene.Add(device);
            devices.Add(device);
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
