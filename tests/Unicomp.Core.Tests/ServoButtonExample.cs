// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Guides;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>
/// El ejemplo de Daniel (diseno-micros-fisica.md §5.4): «un servo mueve una madera que pulsa un botón que activa el micro». El ESP32 con
/// el SG90 en G13, el pulsador 6×6 de G27 a masa (INPUT_PULLUP) y un LED en G2; en Mecánica, la base de MDF, el servo atornillado a ella,
/// la paleta de madera de 60 × 10 × 3 mm en su eje (concéntrica y asentada: un grado, el giro del servo) y el pulsador a 40 mm del eje, a 60°, sobre un
/// soporte pegado a la base. Se guarda en guias\servo-boton.unicomp con su programa (<c>ServoButtonTests</c>); solo se rehace con UNICOMP_REGENERAR=1.
/// </summary>
internal static class ServoButtonExample
{
    public const string File = "servo-boton.unicomp";
    public const string Sketch = "codigo/U1/servo_boton/servo_boton.ino";

    /// <summary>Radio (mm) y ángulo (°) del émbolo; altura de la mitad de la paleta.</summary>
    public const double Radius = 40, Angle = 60, PaddleMid = 31.7;

    /// <summary>Una caja de [x0, x1] × [y0, y1] × [z0, z1] mm como malla cerrada (lo que daría su STL).</summary>
    public static PartMesh Box(double x0, double x1, double y0, double y1, double z0, double z1)
    {
        float[] v = [.. new[] { (x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0), (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1) }
            .SelectMany(p => new[] { (float)p.Item1, (float)p.Item2, (float)p.Item3 })];
        uint[] faces = [0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 0, 4, 7, 0, 7, 3];
        return new PartMesh(v, faces);
    }

    public static (Assembly Assembly, Dictionary<string, byte[]> Files) Build()
    {
        var a = new Assembly();
        a.Circuit.Name = "Servo, paleta y botón (ejemplo de §5.4)";
        var c = a.Circuit;
        // La NodeMCU-32S del curso: compila en DIO y arranca en QEMU (la DevKit de 38 pines compila en QIO y QEMU no la arranca).
        // Firmware apunta al sketch de dentro del archivo: sin él la pestaña Código dice «U1 todavía no tiene programa».
        c.Components.Add(new ComponentInstance("U1", "NodeMCU_32S", Firmware: Unicomp.Core.Code.CodeWorkspace.EmbeddedPath("U1", "servo_boton")));
        c.Components.Add(new ComponentInstance("M1", "Servo_SG90"));
        c.Components.Add(new ComponentInstance("SW1", "Pulsador_6x6"));
        // El servo no cuelga del 5V de la NodeMCU (va por USB y no da los 650 mA del SG90 atascado): fuente de 12 V → buck a 5 V → servo, con la masa común.
        c.Components.Add(new ComponentInstance("V1", "Fuente_12V_5A"));
        c.Components.Add(new ComponentInstance("PS1", "Buck_LM2596", 5));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        void Wire(string x, string y) => c.Connect(GuideStep.ParsePin(x), GuideStep.ParsePin(y));
        Wire("V1.+V1", "PS1.IN+");
        Wire("V1.-V1", "PS1.IN-");
        Wire("PS1.OUT+", "M1.+");
        Wire("PS1.OUT-", "M1.-");
        Wire("M1.-", "V1.-V1");
        Wire("M1.-", "U1.GND");
        Wire("U1.G13", "M1.S");
        Wire("U1.G27", "SW1.1");
        Wire("SW1.2", "U1.GND");
        Wire("U1.G2", "R1.1");
        Wire("R1.2", "D1.A");
        Wire("D1.K", "U1.GND");

        var m = a.Mechanics;
        void Add(string id, string name, PartMesh mesh, Pose pose, string material, string? device = null, string notes = "")
        {
            string file = $"mecanica/{id}.stl";
            m.Meshes[file] = mesh;
            m.Parts.Add(new MechPart(id, name, PartKind.Imported, pose) { MeshFile = file, MaterialId = material, Device = device, Process = Process.Bought, Notes = notes });
        }
        Add("P1", "Base de MDF", Box(-60, 60, -6, 0, -50, 50), default, "mdf", notes: "120 × 100 × 6 mm");
        // SG90: 22,5 × 12,2 × 22,7 mm con el eje a 5,9 mm de un extremo; el origen es el eje en la cara de arriba.
        Add("P2", "Caja del SG90", Box(-5.9, 16.6, -22.7, 0, -6.1, 6.1), MechanicsMesh.PoseOf(0, 22.7, 0), "abs-fdm", "M1", "atornillada a la base");
        // La paleta va sobre el brazo (4 mm), de largo en +x desde el eje.
        Add("P3", "Paleta de madera 60 × 10 × 3", Box(-5, 55, 0, 10, -1.5, 1.5), MechanicsMesh.PoseOf(0, 26.7, 0), "triplex", notes: "atornillada al brazo del servo");
        // El pulsador, con la cara del émbolo en el origen y el émbolo hacia +y: a 60° la cara de la paleta lo toca a 40 mm del eje.
        double t = Angle * Math.PI / 180;
        var u = new Vec3((float)Math.Cos(t), 0, (float)-Math.Sin(t));
        var lead = new Vec3((float)-Math.Sin(t), 0, (float)-Math.Cos(t));
        var tip = u * (float)Radius + lead * 1.5f + new Vec3(0, (float)PaddleMid, 0);
        var outward = -lead;
        Add("P4", "Pulsador 6×6", Box(-3, 3, -5, -1.5, -3, 3), MechanicsMesh.PoseOf(tip.X, tip.Y, tip.Z, (Vec3.UnitZ, -90), (Vec3.UnitY, Angle - 90)), "abs-fdm", "SW1",
            "6 × 6 × 3,5 mm con el émbolo de 1,5 mm");
        var back = tip - outward * 8;
        Add("P5", "Soporte del pulsador", Box(-3, 3, 0, PaddleMid + 3, -5, 5), MechanicsMesh.PoseOf(back.X, 0, back.Z, (Vec3.UnitY, Angle - 90)), "mdf", notes: "taco de MDF pegado a la base");
        m.Joints.Add(new MechJoint("J1", JointKind.Bolted, ["P1", "P2"]) { Name = "Servo atornillado a la base" });
        m.Joints.Add(new MechJoint("J3", JointKind.Glued, ["P1", "P5"]) { Name = "Soporte pegado a la base" });
        m.Joints.Add(new MechJoint("J4", JointKind.Glued, ["P5", "P4"]) { Name = "Pulsador pegado al soporte" });
        m.Mates.Add(new Mate("R1", MateKind.Fixed, MateRef.AxisY("P1")) { Name = "Base en la mesa" });
        // La paleta gira en el eje del servo: concéntrica y asentada a 4 mm. Va como relaciones, no como unión de rodamiento (que es de un rodamiento comercial).
        m.Mates.Add(new Mate("R2", MateKind.Concentric, MateRef.AxisY("P2") with { Origin = new Core.Cad.Kernel.Point3d(0, 4, 0) }, MateRef.AxisY("P3")) { Name = "Paleta en el eje del servo: eje" });
        m.Mates.Add(new Mate("R3", MateKind.Coincident, MateRef.PlaneY("P2", 4), MateRef.PlaneY("P3", 0, down: true)) { Name = "Paleta en el eje del servo: asiento" });
        m.Mates.AddRange(MateProposals.FromJoints(m));
        m.Physics = true;

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [Sketch] = Encoding.UTF8.GetBytes(SketchText.ReplaceLineEndings("\n")) };
        return (a, files);
    }

    /// <summary>El programa del ejemplo, con la biblioteca ESP32Servo (§5.4) y el recorrido del SG90.</summary>
    public const string SketchText = """
        // Servo, paleta y botón (diseno-micros-fisica.md §5.4): el servo va de 0° a 90° y vuelve cada 2 s, un grado cada 5 ms;
        // la paleta pulsa el botón de G27 y el LED de G2 se enciende mientras esté pulsado (por interrupción).
        #include <ESP32Servo.h>

        const int PIN_SERVO = 13, PIN_BOTON = 27, PIN_LED = 2;
        Servo servo;

        void IRAM_ATTR boton() {
          digitalWrite(PIN_LED, !digitalRead(PIN_BOTON));
        }

        void setup() {
          pinMode(PIN_LED, OUTPUT);
          pinMode(PIN_BOTON, INPUT_PULLUP);
          attachInterrupt(digitalPinToInterrupt(PIN_BOTON), boton, CHANGE);
          servo.setPeriodHertz(50);
          servo.attach(PIN_SERVO, 500, 2400);              // el recorrido del SG90: 0° = 0,5 ms, 180° = 2,4 ms
          servo.write(0);
          delay(500);
        }

        void loop() {
          for (int g = 0; g <= 90; g++) { servo.write(g); delay(5); }
          delay(2000 - 91 * 5);
          for (int g = 90; g >= 0; g--) { servo.write(g); delay(5); }
          delay(2000 - 91 * 5);
        }
        """;
}

/// <summary>El programa del ejemplo portado a un micro falso, línea a línea (sus tiempos son los del sketch).</summary>
internal sealed class ServoButtonFirmware : FakeFirmware
{
    private const int Servo = 13, Boton = 27, Led = 2;
    private const ulong PeriodUs = 20000, Ms = 1_000_000;

    /// <summary>Cuándo empezó la primera subida a 90° (ns del micro).</summary>
    public ulong? CommandNs { get; private set; }

    /// <summary>Cada cambio del LED (ns del micro, encendido).</summary>
    public List<(ulong T, bool On)> LedChanges { get; } = [];

    // ESP32Servo 3.2: write(grados) → map(grados, 0, 180, 500, 2400) µs → cuentas de 10 bits a 50 Hz (usToTicks trunca) → ledcWrite.
    private static void Write(FakeMicro m, int degrees)
    {
        ulong us = (ulong)degrees * (2400 - 500) / 180 + 500;
        ulong ticks = us * 1024 / PeriodUs;
        m.Pwm(new PwmDescriptor(Servo, 0, true, PeriodUs * 1_000_000, ticks * PeriodUs * 1_000_000 / 1024, 0, 10, 1));
    }

    public override void Start(FakeMicro mcu)
    {
        mcu.SetPin(PinState.Create(Led, PinMode.GpioOutput, false));
        mcu.SetPin(PinState.Create(Boton, PinMode.Input, pullUp: true, inputEnabled: true));
        mcu.SetPin(PinState.Create(Servo, PinMode.PeripheralOutput));
        Write(mcu, 0);
        mcu.After(500 * Ms, m => Sweep(m, 0, +1));
    }

    private void Sweep(FakeMicro m, int degrees, int step)
    {
        if (step > 0 && degrees == 0) CommandNs ??= m.Now;
        Write(m, degrees);
        int next = degrees + step;
        if (next is >= 0 and <= 90) m.After(5 * Ms, x => Sweep(x, next, step));
        else m.After((2000 - 90 * 5) * Ms, x => Sweep(x, degrees, -step));
    }

    public override void OnPinLevel(FakeMicro mcu, int gpio, bool level)
    {
        if (gpio != Boton) return;
        mcu.SetPin(PinState.Create(Led, PinMode.GpioOutput, !level));
        LedChanges.Add((mcu.Now, !level));
    }
}
