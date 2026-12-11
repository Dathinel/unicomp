// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Guides;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Devices;

/// <summary>
/// Los dispositivos propios de F4 (segunda mitad), cada uno solo con un anfitrión de mentira y con las cifras de su hoja de
/// datos; al final, los que pasan por el MNA (el PCA9685 moviendo un servo, el disparo corto del HC-SR04).
/// </summary>
public class BuiltInDeviceTests
{
    private static (T Model, TestDeviceHost Host) Make<T>(T model) where T : IDeviceModel
    {
        var host = new TestDeviceHost();
        model.Attach(host);
        return (model, host);
    }

    private static void I2cWrite(IDeviceModel model, TestDeviceHost host, params byte[] bytes)
    {
        Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, host.Time)).Ack);
        foreach (byte b in bytes) Assert.True(model.OnI2c(new I2cTransaction(I2cEventKind.Write, false, b, host.Time)).Ack);
        model.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, host.Time));
    }

    private static byte[] I2cRead(IDeviceModel model, TestDeviceHost host, byte register, int count)
    {
        model.OnI2c(new I2cTransaction(I2cEventKind.Start, false, 0, host.Time));
        model.OnI2c(new I2cTransaction(I2cEventKind.Write, false, register, host.Time));
        model.OnI2c(new I2cTransaction(I2cEventKind.Start, true, 0, host.Time));
        var data = new byte[count];
        for (int i = 0; i < count; i++) data[i] = model.OnI2c(new I2cTransaction(I2cEventKind.Read, true, 0, host.Time)).Data;
        model.OnI2c(new I2cTransaction(I2cEventKind.Stop, false, 0, host.Time));
        return data;
    }

    private static PwmDescriptor Pwm(double periodUs, double highUs) => new(18, 0, true, (ulong)(periodUs * 1e6), (ulong)(highUs * 1e6), 0, 14, 1);

    [Fact]
    public void El_SG90_va_al_angulo_del_pulso_a_su_velocidad_de_hoja()
    {
        var (servo, host) = Make(new Servo(Servo.Sg90, F4Catalog.Catalog.Get("Servo_SG90")));
        Assert.Equal("S", servo.Info.Pin(DevicePinRole.Input)!.PartPin);
        // 1450 µs → (1450 − 500)/1900·180 = 90°: ya está ahí.
        servo.OnPwm("SIG", Pwm(20_000, 1450));
        Assert.Equal(90, servo.Angle, 9);
        // 2400 µs → 180°; a 0,1 s/60° tarda 0,15 s: a los 0,1 s va por 150°.
        servo.OnPwm("SIG", Pwm(20_000, 2400));
        host.RunTimers(servo, 0.1001);
        Assert.Equal(150, servo.Angle, 4);
        host.RunTimers(servo, 0.3);
        Assert.Equal(180, servo.Angle, 9);
        Assert.Empty(host.Scheduled);
        // Dentro de la banda muerta de 10 µs no se mueve.
        servo.OnPwm("SIG", Pwm(20_000, 2395));
        Assert.Equal(2400, servo.PulseMicros, 6);
        // Por flancos sueltos (la biblioteca Servo de AVR): 1 ms → 47,37°.
        host.Time = 1;
        servo.OnPin(new PinEvent("SIG", true, 1));
        servo.OnPin(new PinEvent("SIG", false, 1.001));
        host.RunTimers(servo, 2);
        Assert.Equal(500.0 / 1900 * 180, servo.Angle, 6);
        // Un pulso fuera de 300–3000 µs no lo entiende.
        servo.OnPwm("SIG", Pwm(20_000, 5000));
        Assert.Equal(1000, servo.PulseMicros, 6);
    }

    [Fact]
    public void El_MG996R_es_mas_lento_y_tiene_otro_recorrido()
    {
        var (servo, host) = Make(new Servo(Servo.Mg996r, F4Catalog.Catalog.Get("Servo_MG996R")));
        servo.OnPwm("SIG", Pwm(20_000, 500));
        // De 90° a 0° a 0,17 s/60°: 0,255 s.
        host.RunTimers(servo, 0.1701);
        Assert.Equal(30, servo.Angle, 4);
        host.RunTimers(servo, 0.26);
        Assert.Equal(0, servo.Angle, 9);
    }

    /// <summary>Lo que hace Adafruit_PWMServoDriver 3.0: begin() con reset() y setPWMFreq(), y setPWM(n, on, off).</summary>
    private static void AdafruitBegin(Pca9685 pca, TestDeviceHost host, float freq)
    {
        I2cWrite(pca, host, 0x00, 0x80);
        float prescaleval = 25_000_000f / (freq * 4096f) + 0.5f - 1;
        byte prescale = (byte)prescaleval;
        byte oldmode = I2cRead(pca, host, 0x00, 1)[0];
        byte newmode = (byte)(oldmode & ~0x80 | 0x10);
        I2cWrite(pca, host, 0x00, newmode);
        I2cWrite(pca, host, 0xFE, prescale);
        I2cWrite(pca, host, 0x00, oldmode);
        I2cWrite(pca, host, 0x00, (byte)(oldmode | 0x80 | 0x20));
    }

    private static void SetPwm(Pca9685 pca, TestDeviceHost host, int n, int on, int off) =>
        I2cWrite(pca, host, (byte)(0x06 + 4 * n), (byte)on, (byte)(on >> 8), (byte)off, (byte)(off >> 8));

    [Fact]
    public void El_PCA9685_saca_el_PWM_que_pide_Adafruit_PWMServoDriver()
    {
        var (pca, host) = Make(new Pca9685());
        // Recién encendido duerme (MODE1 = 0x11) y todos los canales están apagados del todo.
        Assert.Equal([0x11], I2cRead(pca, host, 0x00, 1));
        Assert.Equal([0x04], I2cRead(pca, host, 0x01, 1));
        AdafruitBegin(pca, host, 50);
        Assert.Equal([0x20], I2cRead(pca, host, 0x00, 1));
        Assert.Equal([121], I2cRead(pca, host, 0xFE, 1));
        SetPwm(pca, host, 0, 0, 307);
        // Periodo 4096·122/25 MHz = 19,988 ms; alto 307/4096 de eso = 1,4981 ms.
        var out0 = pca.Output(0)!.Value;
        Assert.Equal(4096.0 * 122 / 25e6, out0.PeriodPs * 1e-12, 9);
        Assert.Equal(307 / 4096.0 * 4096 * 122 / 25e6, out0.HighPs * 1e-12, 8);
        Assert.Equal(("PWM0", (PwmDescriptor?)out0), host.Pwms[^1]);
        // Despierto, PRE_SCALE no se escribe (§7.3.5).
        I2cWrite(pca, host, 0xFE, 3);
        Assert.Equal([121], I2cRead(pca, host, 0xFE, 1));
        // Con fase: ON = 1000, OFF = 200 da la vuelta: alto (200 − 1000) mód 4096 = 3296 cuentas.
        SetPwm(pca, host, 5, 1000, 200);
        Assert.Equal(3296UL * pca.Output(5)!.Value.PeriodPs / 4096, pca.Output(5)!.Value.HighPs);
        // Bit de todo encendido; OFF_FULL gana.
        SetPwm(pca, host, 1, 0x1000, 0);
        Assert.Equal(1.0, pca.Output(1)!.Value.Duty);
        SetPwm(pca, host, 1, 0x1000, 0x1000);
        Assert.Equal(0.0, pca.Output(1)!.Value.Duty);
        // ALL_LED escribe los 16 canales.
        I2cWrite(pca, host, 0xFA, 0, 0, 0x00, 0x08);
        Assert.All(Enumerable.Range(0, 16), i => Assert.Equal(0.5, pca.Output(i)!.Value.Duty, 9));
        // OE alto apaga las salidas; el registro lo enseña la pestaña con la última escritura marcada.
        pca.OnPin(new PinEvent("OE", true, 0.1));
        Assert.Equal(0.0, pca.Output(3)!.Value.Duty);
        Assert.Contains(pca.Registers, r => r.Name == "LED0" && r.LastWritten);
        Assert.Contains(pca.Registers, r => r.Name == "MODE1" && !r.LastWritten);
        // Con INVRT también: OUTNE = 00 deja la salida baja, sin invertir (§7.4).
        I2cWrite(pca, host, 0x01, 0x14);
        Assert.Equal(0.0, pca.Output(3)!.Value.Duty);
    }

    [Fact]
    public void El_A4988_da_micropasos_segun_MS_y_obedece_a_RESET_y_EN()
    {
        var (driver, host) = Make(new StepDriver(StepDriver.A4988, F4Catalog.Catalog.Get("A4988")));
        void Step(int n)
        {
            for (int i = 0; i < n; i++)
            {
                driver.OnPin(new PinEvent("STEP", true, host.Time));
                driver.OnPin(new PinEvent("STEP", false, host.Time));
            }
        }
        // RESET al aire (bajo): no da pasos.
        Step(10);
        Assert.Equal(0, driver.Angle);
        driver.OnPin(new PinEvent("RST", true, 0));
        driver.OnPin(new PinEvent("DIR", true, 0));
        Step(200);
        Assert.Equal(360, driver.Angle, 9);
        // MS1 = MS2 = MS3 = 1: 1/16 de paso (tabla 1).
        foreach (string p in new[] { "MS1", "MS2", "MS3" }) driver.OnPin(new PinEvent(p, true, 0));
        driver.OnPin(new PinEvent("DIR", false, 0));
        Step(1600);
        Assert.Equal(180, driver.Angle, 9);
        driver.OnPin(new PinEvent("EN", true, 0));
        Step(50);
        Assert.Equal(180, driver.Angle, 9);
        Assert.Equal(180, driver.Visual.Values["angle@A4988_1A"], 9);
    }

    [Fact]
    public void El_TMC2208_sin_cablear_MS_da_8_micropasos()
    {
        var (driver, host) = Make(new StepDriver(StepDriver.Tmc2208, F4Catalog.Catalog.Get("TMC2208")));
        for (int i = 0; i < 1600; i++) driver.OnPin(new PinEvent("STEP", i % 2 == 0, host.Time));
        Assert.Equal(-360.0 * 800 / 1600, driver.Angle, 9);
    }

    [Fact]
    public void El_28BYJ_48_gira_por_medios_pasos_y_pierde_los_demasiado_rapidos()
    {
        var (motor, host) = Make(new Uln2003Stepper());
        int[] half = [0b0001, 0b0011, 0b0010, 0b0110, 0b0100, 0b1100, 0b1000, 0b1001];
        double t = 0;
        void Coils(int bits, double at)
        {
            for (int k = 0; k < 4; k++) motor.OnPin(new PinEvent($"IN{k + 1}", (bits >> k & 1) != 0, at));
        }
        // 4096 medios pasos a 2 ms: una vuelta del rotor por 64 → 4096/(64·63,68395) de vuelta del eje.
        for (int i = 0; i <= 4096; i++) Coils(half[i % 8], t += 0.002);
        Assert.Equal(4096, motor.HalfSteps);
        Assert.Equal(4096 * 360.0 / (64 * 63.68395), motor.Angle, 6);
        // Hacia atrás con pasos enteros (dos medios pasos por cambio).
        // Desde 0001: 1001 es medio paso atrás y cada cambio siguiente, dos.
        foreach (int bits in new[] { 0b1001, 0b1100, 0b0110, 0b0011 }) Coils(bits, t += 0.004);
        Assert.Equal(4096 - 7, motor.HalfSteps);
        // A 0,2 ms por medio paso (5000/s) se pierden.
        long before = motor.HalfSteps;
        for (int i = 0; i < 16; i++) Coils(half[i % 8], t += 0.0002);
        Assert.True(motor.LostSteps > 10);
        Assert.True(Math.Abs(motor.HalfSteps - before) < 4);
    }

    /// <summary>LiquidCrystal_I2C 1.1.2: cada nibble va con E alto y luego bajo, la luz en P3, RS en P0.</summary>
    private static void LcdSend(Lcd1602I2c lcd, TestDeviceHost host, byte value, byte mode)
    {
        foreach (byte nibble in new[] { (byte)(value & 0xF0), (byte)(value << 4 & 0xF0) }) LcdWrite4(lcd, host, (byte)(nibble | mode));
    }

    private static void LcdWrite4(Lcd1602I2c lcd, TestDeviceHost host, byte bits)
    {
        I2cWrite(lcd, host, (byte)(bits | 0x08));
        I2cWrite(lcd, host, (byte)(bits | 0x08 | 0x04));
        I2cWrite(lcd, host, (byte)(bits | 0x08));
        host.Time += 50e-6;
    }

    [Fact]
    public void El_LCD_I2C_escribe_Hola_con_la_secuencia_de_LiquidCrystal_I2C()
    {
        var (lcd, host) = Make(new Lcd1602I2c(F4Catalog.Catalog.Get("LCD_1602_I2C")));
        Assert.Equal(0x27, lcd.CurrentAddress);
        I2cWrite(lcd, host, 0x08);
        foreach (byte b in new byte[] { 0x30, 0x30, 0x30, 0x20 }) LcdWrite4(lcd, host, b);
        Assert.False(lcd.Controller.EightBit);
        foreach (byte c in new byte[] { 0x28, 0x0C, 0x01, 0x06, 0x02 }) LcdSend(lcd, host, c, 0);
        Assert.True(lcd.Controller.TwoLines);
        foreach (char c in "Hola") LcdSend(lcd, host, (byte)c, 1);
        LcdSend(lcd, host, 0x80 | 0x40, 0);
        foreach (char c in "F4 25.0") LcdSend(lcd, host, (byte)c, 1);
        Assert.Equal("Hola\nF4 25.0", lcd.Controller.Text);
        Assert.Equal("Hola\nF4 25.0", lcd.Visual.Text);
        Assert.True(lcd.Backlight);
        var fb = lcd.Visual.Framebuffer!;
        Assert.Equal(fb.Width * fb.Height * 4, fb.Rgba.Length);
        // La H de la primera celda tiene encendido el punto (0, 0): arriba a la izquierda, tras el margen.
        int i = (2 * 3 * fb.Width + 2 * 3) * 4;
        Assert.Equal((235, 240, 255), (fb.Rgba[i], fb.Rgba[i + 1], fb.Rgba[i + 2]));
        // noBacklight() apaga la luz; clear() borra.
        I2cWrite(lcd, host, 0x00);
        Assert.False(lcd.Backlight);
        LcdSend(lcd, host, 0x01, 0);
        Assert.Equal("", lcd.Controller.Text.Trim());
    }

    [Fact]
    public void El_LCD_en_paralelo_de_8_bits_lee_el_bus_en_la_bajada_de_E()
    {
        var (lcd, host) = Make(new Lcd1602Parallel(F4Catalog.Catalog.Get("LCD_1602_Azul")));
        double t = 0;
        void Write(bool rs, byte value)
        {
            lcd.OnPin(new PinEvent("RS", rs, t));
            for (int i = 0; i < 8; i++) lcd.OnPin(new PinEvent($"D{i}", (value >> i & 1) != 0, t));
            lcd.OnPin(new PinEvent("E", true, t += 1e-6));
            lcd.OnPin(new PinEvent("E", false, t += 1e-6));
            t += 100e-6;
        }
        foreach (byte c in new byte[] { 0x38, 0x0E, 0x01, 0x06 }) Write(false, c);
        foreach (char c in "Hola") Write(true, (byte)c);
        Assert.Equal("Hola", lcd.Controller.Text.Split('\n')[0]);
        // Desplazar la pantalla a la izquierda una vez: la primera columna enseña la «o».
        Write(false, 0x18);
        Assert.Equal('o', (char)lcd.Controller.Cell(0, 0));
    }

    [Fact]
    public void El_SSD1306_pinta_lo_que_manda_la_secuencia_de_U8g2()
    {
        var (oled, host) = Make(new Ssd1306());
        // Inicio de u8x8_d_ssd1306_128x64_noname (comandos con Co = 0 en una sola transacción).
        I2cWrite(oled, host, 0x00, 0xAE, 0xD5, 0x80, 0xA8, 0x3F, 0xD3, 0x00, 0x40, 0x8D, 0x14, 0x20, 0x00, 0xA1, 0xC8, 0xDA, 0x12, 0x81, 0xCF, 0xD9, 0xF1, 0xDB, 0x40, 0x2E, 0xA4, 0xA6);
        Assert.False(oled.DisplayOn);
        I2cWrite(oled, host, 0x00, 0xAF);
        Assert.True(oled.DisplayOn);
        // Ventana en la columna 10, página 2, y un byte 0b0000_0101: puntos en las filas 16 y 18.
        I2cWrite(oled, host, 0x00, 0x21, 10, 127, 0x22, 2, 7);
        I2cWrite(oled, host, 0x40, 0x05, 0xFF);
        Assert.True(oled.Pixel(10, 16));
        Assert.False(oled.Pixel(10, 17));
        Assert.True(oled.Pixel(10, 18));
        Assert.True(oled.Pixel(11, 23));
        // Con A1 (remapeo) y C8 (COM al revés), la columna 10 sale en x = 117 y la fila 16 en y = 47.
        Assert.True(oled.Lit(117, 47));
        Assert.False(oled.Lit(10, 16));
        // Co = 1: un solo byte y otro de control; 0xA7 invierte.
        I2cWrite(oled, host, 0x80, 0xA7);
        Assert.False(oled.Lit(117, 47));
        var fb = oled.Visual.Framebuffer!;
        Assert.Equal((128, 64), (fb.Width, fb.Height));
        Assert.True(fb.Rgba[(0 * 128 + 0) * 4] > 200);
        // Por páginas, tras la columna 127 vuelve a la 0 de la misma página.
        I2cWrite(oled, host, 0x00, 0x20, 0x02, 0xB0, 0x0F, 0x17);
        I2cWrite(oled, host, 0x40, 0x01, 0x01);
        Assert.True(oled.Pixel(127, 0));
        Assert.True(oled.Pixel(0, 0));
        // El nibble alto de columna solo tiene 3 bits (0x10–0x17): 0x18 es la columna 0, no la 128 fuera de la GDDRAM.
        I2cWrite(oled, host, 0x00, 0xB7, 0x00, 0x18);
        I2cWrite(oled, host, 0x40, 0x80);
        Assert.True(oled.Pixel(0, 63));
    }

    [Fact]
    public void El_CRC_de_Maxim_da_los_ejemplos_de_su_nota()
    {
        // Nota de aplicación 27 de Maxim, ejemplo de ROM: 02 1C B8 01 00 00 00 → A2.
        Assert.Equal(0xA2, Ds18b20.Crc8([0x02, 0x1C, 0xB8, 0x01, 0x00, 0x00, 0x00]));
        // El bloc del DS18B20 al encender (85 °C): 50 05 4B 46 7F FF 0C 10 y su CRC 1C.
        Assert.Equal(0x1C, Ds18b20.Crc8([0x50, 0x05, 0x4B, 0x46, 0x7F, 0xFF, 0x0C, 0x10]));
    }

    /// <summary>Un maestro 1-Wire de mentira con las franjas de la biblioteca OneWire; ve lo que el DS18B20 pone en DQ_OUT.</summary>
    private sealed class OneWireMaster(Ds18b20 device, TestDeviceHost host)
    {
        private bool LineLow => host.Pins.Count > 0 && host.Pins[^1].Level == false;

        private void Run(double until) => host.RunTimers(device, until);

        public bool Reset()
        {
            double t = host.Time;
            device.OnPin(new PinEvent("DQ", false, t));
            Run(t + 480e-6);
            device.OnPin(new PinEvent("DQ", true, t + 480e-6));
            Run(t + 550e-6);
            bool presence = LineLow;
            Run(t + 960e-6);
            return presence;
        }

        public void WriteBit(bool bit)
        {
            double t = host.Time;
            device.OnPin(new PinEvent("DQ", false, t));
            double low = bit ? 10e-6 : 65e-6;
            Run(t + low);
            device.OnPin(new PinEvent("DQ", true, t + low));
            Run(t + 70e-6);
        }

        public bool ReadBit()
        {
            double t = host.Time;
            device.OnPin(new PinEvent("DQ", false, t));
            Run(t + 13e-6);
            bool bit = !LineLow;
            if (bit) device.OnPin(new PinEvent("DQ", true, t + 13e-6));
            Run(t + 70e-6);
            return bit;
        }

        public void Write(byte b)
        {
            for (int i = 0; i < 8; i++) WriteBit((b >> i & 1) != 0);
        }

        public byte Read()
        {
            int b = 0;
            for (int i = 0; i < 8; i++) b |= (ReadBit() ? 1 : 0) << i;
            return (byte)b;
        }
    }

    [Fact]
    public void El_DS18B20_contesta_presencia_ROM_conversion_y_bloc_como_en_la_hoja()
    {
        var (ds, host) = Make(new Ds18b20());
        var master = new OneWireMaster(ds, host);
        Assert.True(master.Reset());
        master.Write(0x33);
        var rom = Enumerable.Range(0, 8).Select(_ => master.Read()).ToArray();
        Assert.Equal(0x28, rom[0]);
        Assert.Equal(Ds18b20.Crc8(rom.AsSpan(0, 7)), rom[7]);
        Assert.Equal(ds.Rom.ToArray(), rom);

        // Al encender, 85 °C en el bloc.
        Assert.True(master.Reset());
        master.Write(0xCC);
        master.Write(0xBE);
        var pad = Enumerable.Range(0, 9).Select(_ => master.Read()).ToArray();
        Assert.Equal([0x50, 0x05, 0x4B, 0x46, 0x7F, 0xFF, 0x0C, 0x10, 0x1C], pad);

        // Conversión a 12 bits: 750 ms leyendo 0 y después 1; −10,125 °C → 0xFF5E (tabla 1 de la hoja).
        host.Quantities["T"] = -10.125;
        Assert.True(master.Reset());
        master.Write(0xCC);
        master.Write(0x44);
        double start = host.Time;
        Assert.False(master.ReadBit());
        host.RunTimers(ds, start + 0.7);
        Assert.False(master.ReadBit());
        host.RunTimers(ds, start + 0.76);
        Assert.True(master.ReadBit());
        Assert.True(master.Reset());
        master.Write(0xCC);
        master.Write(0xBE);
        pad = [.. Enumerable.Range(0, 9).Select(_ => master.Read())];
        Assert.Equal((0x5E, 0xFF), (pad[0], pad[1]));
        Assert.Equal(Ds18b20.Crc8(pad.AsSpan(0, 8)), pad[8]);

        // A 9 bits (configuración 0x1F) la conversión dura 93,75 ms y la medida va a medio grado: 25,3 °C → 25,0.
        Assert.True(master.Reset());
        master.Write(0xCC);
        master.Write(0x4E);
        foreach (byte b in new byte[] { 0x4B, 0x46, 0x1F }) master.Write(b);
        host.Quantities["T"] = 25.3;
        Assert.True(master.Reset());
        master.Write(0xCC);
        master.Write(0x44);
        host.RunTimers(ds, host.Time + 0.1);
        Assert.True(master.ReadBit());
        Assert.Equal(25.0, ds.Temperature);
    }

    [Fact]
    public void La_busqueda_de_ROM_encuentra_el_DS18B20_como_OneWire_search()
    {
        var (ds, host) = Make(new Ds18b20());
        var master = new OneWireMaster(ds, host);
        Assert.True(master.Reset());
        master.Write(0xF0);
        var found = new byte[8];
        for (int i = 0; i < 64; i++)
        {
            bool bit = master.ReadBit(), complement = master.ReadBit();
            Assert.NotEqual(bit, complement);
            if (bit) found[i / 8] |= (byte)(1 << (i % 8));
            master.WriteBit(bit);
        }
        Assert.Equal(ds.Rom.ToArray(), found);
        // MATCH ROM con otra ROM: deja de contestar.
        Assert.True(master.Reset());
        master.Write(0x55);
        foreach (byte b in found.Select(b => (byte)~b)) master.Write(b);
        master.Write(0xBE);
        Assert.Equal(0xFF, master.Read());
    }

    [Fact]
    public void El_HC_SR04_da_un_eco_de_2d_entre_c_y_38_ms_sin_obstaculo()
    {
        var (sensor, host) = Make(new HcSr04());
        host.Quantities["distancia"] = 100;
        sensor.OnPin(new PinEvent("TRIG", true, 0));
        sensor.OnPin(new PinEvent("TRIG", false, 10e-6));
        host.RunTimers(sensor, 1e-3);
        Assert.Equal(("ECHO", (bool?)true), host.Pins[^1]);
        host.RunTimers(sensor, 0.1);
        Assert.Equal(("ECHO", (bool?)false), host.Pins[^1]);
        // c = 331,3 + 0,606·20 = 343,42 m/s; 2·1 m / c = 5,8237 ms.
        Assert.Equal(2 / 343.42, sensor.LastEcho, 9);
        // Un disparo de 5 µs no vale; a 5 m no hay eco.
        host.Quantities["distancia"] = 500;
        sensor.OnPin(new PinEvent("TRIG", true, 0.2));
        sensor.OnPin(new PinEvent("TRIG", false, 0.200005));
        Assert.Equal(1, sensor.Measurements);
        sensor.OnPin(new PinEvent("TRIG", true, 0.3));
        sensor.OnPin(new PinEvent("TRIG", false, 0.30002));
        Assert.Equal(0.038, sensor.LastEcho);
    }

    [Fact]
    public void El_zumbador_pasivo_suena_a_la_frecuencia_del_PWM()
    {
        var (buzzer, host) = Make(new Buzzer(false));
        buzzer.OnPwm("+", Pwm(1e6 / 440, 1e6 / 880));
        Assert.Equal(440, buzzer.Frequency, 6);
        Assert.Equal(1, buzzer.Visual.Values["on"]);
        Assert.Equal(("tono", "440 Hz"), host.Logged[^1]);
        var (active, _) = Make(new Buzzer(true));
        active.OnPin(new PinEvent("+", true, 0));
        Assert.Equal(2300, active.Frequency);
    }

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>La cara física mínima: solo da la corriente que pide el eje (lo que lee el servo de <c>Physics.ServoDrive</c>).</summary>
    private sealed class ShaftCurrent(double amps) : IPhysicsContext
    {
        public double Time => 0;
        public bool TryRead(string quantity, out double value)
        {
            value = amps;
            return quantity == "current";
        }
        public void Apply(string output, double value) { }
    }

    /// <summary>
    /// El servo con sus tres hilos (S, + y −) consume del + al −: en reposo los 10 mA de la hoja y, con física, la corriente que da el par
    /// del eje. Con 100 Ω en el + se ve la caída (antes el cable era un solo pin y el servo no consumía nada en el MNA).
    /// </summary>
    [Fact]
    public void El_servo_consume_de_su_mas_lo_que_pide_su_eje()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip", 5));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_100"));
        c.Components.Add(new ComponentInstance("M1", "Servo_SG90"));
        c.Connect(Pin("V1.VCC"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("M1.+"));
        c.Connect(Pin("V1.GND"), Pin("M1.-"));
        var sim = CircuitAnalysis.Simulation(c, F4Catalog.Catalog);
        Assert.Empty(sim.Devices.Failures);
        var servo = (Servo)Assert.Single(sim.Devices.For("M1")).Model;
        double Plus()
        {
            for (int i = 0; i < 20; i++) { sim.Simulator.Step(1e-4); sim.Devices.Advance(sim.Simulator.Time); }
            return sim.Simulator.Voltage(sim.Nodes.Node(Pin("M1.+"))) - sim.Simulator.Voltage(sim.Nodes.Node(Pin("M1.-")));
        }
        Assert.Equal(5 - Servo.Sg90.IdleAmps * 100, Plus(), 0.01);
        // Bloqueado contra un tope, el eje pide 30 mA: la caída en la resistencia sube a 3 V.
        servo.Physics(new ShaftCurrent(0.03), 1e-3);
        Assert.Equal(0.03, servo.Amps);
        Assert.Equal(5 - 0.03 * 100, Plus(), 0.01);
    }

    /// <summary>El SS49E suelto (comportamiento hall-linear): VCC/2 sin imanes; con imanes que pasan, la salida baja con cada uno.</summary>
    [Fact]
    public void El_49E_suelto_da_la_mitad_de_VCC_y_baja_con_cada_iman()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip", 5));
        c.Components.Add(new ComponentInstance("H1", "SS49E", Stimulus: 0));
        c.Connect(Pin("V1.VCC"), Pin("H1.VCC"));
        c.Connect(Pin("V1.GND"), Pin("H1.GND"));
        var sim = CircuitAnalysis.Simulation(c, F4Catalog.Catalog);
        var hall = Assert.IsType<Unicomp.Core.Simulation.HallSensor>(sim.Elements["H1"]);
        int @out = sim.Nodes.Node(Pin("H1.OUT"));
        for (int i = 0; i < 20; i++) sim.Simulator.Step(1e-4);
        Assert.Equal(2.5, sim.Simulator.Voltage(@out), 0.01);
        hall.Stimulus = 100;
        double low = double.MaxValue;
        for (int i = 0; i < 300; i++) { sim.Simulator.Step(1e-4); low = Math.Min(low, sim.Simulator.Voltage(@out)); }
        Assert.InRange(low, 5 * 0.21 - 0.01, 2.5 - 0.3);
    }

    /// <summary>La sonda sumergible del DS18B20 lleva el mismo modelo que el de TO-92.</summary>
    [Fact]
    public void La_sonda_DS18B20_lleva_el_modelo_del_DS18B20()
    {
        Assert.Equal("ds18b20", Assert.Single(DeviceRegistry.For("DS18B20")).Id);
        Assert.Equal("ds18b20", Assert.Single(DeviceRegistry.For("DS18B20_sonda")).Id);
        Assert.Equal(["DQ", "GND", "VDD"], F4Catalog.Catalog.Get("DS18B20_sonda").Pins.Select(p => p.Name));
    }

    [Fact]
    public void El_PCA9685_mueve_el_servo_conectado_por_el_MNA()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip"));
        c.Components.Add(new ComponentInstance("U1", "PCA9685"));
        c.Components.Add(new ComponentInstance("M1", "Servo_SG90"));
        c.Connect(Pin("V1.VCC"), Pin("U1.IN.VCC"));
        c.Connect(Pin("V1.GND"), Pin("U1.IN.GND"));
        c.Connect(Pin("U1.PWM0"), Pin("M1.S"));
        var sim = CircuitAnalysis.Simulation(c, F4Catalog.Catalog);
        Assert.Empty(sim.Devices.Failures);
        var pcaEntry = Assert.Single(sim.Devices.For("U1"));
        var servo = (Servo)Assert.Single(sim.Devices.For("M1")).Model;
        void Bus(params byte[] bytes)
        {
            DeviceBank.I2c(pcaEntry, new I2cTransaction(I2cEventKind.Start, false, 0, sim.Simulator.Time));
            foreach (byte b in bytes) DeviceBank.I2c(pcaEntry, new I2cTransaction(I2cEventKind.Write, false, b, sim.Simulator.Time));
            DeviceBank.I2c(pcaEntry, new I2cTransaction(I2cEventKind.Stop, false, 0, sim.Simulator.Time));
        }
        Bus(0x00, 0x10);
        Bus(0xFE, 121);
        Bus(0x00, 0x20);
        // 2,4 ms de 19,988: (2,4/19,988)·4096 = 492 cuentas → 180°.
        Bus(0x06, 0, 0, 236, 1);
        for (int i = 0; i < 3000; i++) { sim.Simulator.Step(1e-4); sim.Devices.Advance(sim.Simulator.Time); }
        Assert.Equal(180, servo.Angle, 1);
        // En el MNA, PWM0 lleva su valor medio: 9 V · 492/4096.
        Assert.Equal(9 * 492 / 4096.0, sim.Simulator.Voltage(sim.Nodes.Node(Pin("U1.PWM0"))), 1);
    }

    [Fact]
    public void Un_disparo_de_10_us_del_micro_llega_al_HC_SR04_aunque_el_paso_sea_de_100_us()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip"));
        c.Components.Add(new ComponentInstance("U1", "HC-SR04"));
        c.Connect(Pin("V1.VCC"), Pin("U1.VCC"));
        c.Connect(Pin("V1.GND"), Pin("U1.GND"));
        var sim = CircuitAnalysis.Simulation(c, F4Catalog.Catalog);
        var entry = Assert.Single(sim.Devices.For("U1"));
        var sensor = (HcSr04)entry.Model;
        int trig = sim.Nodes.Node(Pin("U1.TRIG")), echo = sim.Nodes.Node(Pin("U1.ECHO"));
        Assert.True(trig > 0, $"TRIG en el nodo {trig}");
        Assert.Null(entry.Fault);
        sim.Simulator.Step(1e-4);
        sim.Devices.Advance(sim.Simulator.Time);
        Assert.True(sim.Simulator.Voltage(trig) < 1, $"TRIG a {sim.Simulator.Voltage(trig)} V");
        // Lo que hace CircuitMcuPort con una salida del micro: el flanco con su instante, aunque la tensión no llegue a verse.
        sim.Devices.DeliverDrive(trig, 1.02e-4, true);
        sim.Devices.DeliverDrive(trig, 1.13e-4, false);
        Assert.Equal(1, sensor.Measurements);
        bool sawHigh = false;
        for (int i = 0; i < 100; i++)
        {
            sim.Simulator.Step(1e-4);
            sim.Devices.Advance(sim.Simulator.Time);
            sawHigh |= sim.Simulator.Voltage(echo) > 8;
        }
        Assert.True(sawHigh);
        Assert.True(sim.Simulator.Voltage(echo) < 0.5);
    }
}
