// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// PCA9685 (NXP, hoja rev. 4, 2015): 16 salidas PWM de 12 bits por IÂ²C. Registros del Â§7.3 con auto-incremento (MODE1.AI), el
/// preescalador que solo se escribe dormido (Â§7.3.5), las fases ON/OFF de cada canal con sus bits de todo encendido y todo
/// apagado (Â§7.3.3, OFF gana), ALL_LED, la inversiÃ³n y el modo de salida de MODE2, el reinicio por RESTART y el pin OE (activo
/// bajo). Cada canal sale como un PWM exacto (periodo = 4096Â·(PRE_SCALE+1)/25 MHz) hacia el servo o el LED que cuelgue de Ã©l.
/// La direcciÃ³n sale del parÃ¡metro <c>direccion</c> (los puentes A0â€“A5; 0x40 de fÃ¡brica).
/// </summary>
public sealed class Pca9685 : IDeviceModel
{
    private const int Mode1 = 0x00, Mode2 = 0x01, Led0 = 0x06, AllLed = 0xFA, PreScale = 0xFE;
    private const byte Restart = 0x80, Ai = 0x20, Sleep = 0x10;
    private readonly byte[] _reg = new byte[256];
    private readonly PwmDescriptor?[] _out = new PwmDescriptor?[16];
    private IDeviceHost? _host;
    private readonly HashSet<int> _written = [];
    private int _pointer, _writeIndex;
    private bool _oeHigh;

    public Pca9685()
    {
        List<DevicePin> pins =
        [
            new("VCC", DevicePinRole.Power, "IN.VCC"), new("GND", DevicePinRole.Ground, "IN.GND"),
            new("SDA", DevicePinRole.I2cSda, "IN.SDA"), new("SCL", DevicePinRole.I2cScl, "IN.SCL"), new("OE", DevicePinRole.Input, "IN.OE"),
        ];
        for (int i = 0; i < 16; i++) pins.Add(new($"PWM{i}", DevicePinRole.Output));
        Info = new DeviceInfo("pca9685", "PCA9685", 1, DeviceLevel.CSharp, pins)
        {
            I2cAddress = 0x40,
            Supply = new DeviceSupply(2.3, 5.5),
            Source = "NXP PCA9685 rev. 4: Â§7.3 registros, Â§7.3.3 fases LEDn_ON/OFF, Â§7.3.5 PRE_SCALE, Â§7.6 reinicio",
        };
        PowerOn();
    }

    public DeviceInfo Info { get; }

    public int? CurrentAddress { get; private set; } = 0x40;

    /// <summary>El PWM de cada canal tal como sale ahora (null: bajo o apagado).</summary>
    public PwmDescriptor? Output(int channel) => _out[channel];

    public double OscillatorHz { get; private set; } = 25e6;

    public void Attach(IDeviceHost host)
    {
        _host = host;
        CurrentAddress = (int)host.Param("direccion", 0x40);
        OscillatorHz = host.Param("oscilador", 25e6);
        Update();
    }

    private void PowerOn()
    {
        Array.Clear(_reg);
        _reg[Mode1] = 0x11;
        _reg[Mode2] = 0x04;
        (_reg[0x02], _reg[0x03], _reg[0x04], _reg[0x05]) = (0xE2, 0xE4, 0xE8, 0xE0);
        // Todos los canales arrancan con LEDn_OFF_H.4 = 1 (apagados del todo, Â§7.3.3).
        for (int i = 0; i < 16; i++) _reg[Led0 + 4 * i + 3] = 0x10;
        _reg[AllLed + 3] = 0x10;
        _reg[PreScale] = 0x1E;
    }

    public I2cResponse OnI2c(I2cTransaction t)
    {
        switch (t.Kind)
        {
            case I2cEventKind.Start:
                _writeIndex = 0;
                if (!t.ReadMode) _written.Clear();
                return I2cResponse.Acked;
            case I2cEventKind.Write:
                if (_writeIndex++ == 0) _pointer = t.Data;
                else Write(t.Data);
                return I2cResponse.Acked;
            case I2cEventKind.Read:
                byte value = _reg[_pointer];
                Advance();
                return new I2cResponse(true, value);
            default:
                Update();
                return I2cResponse.Acked;
        }
    }

    private void Write(byte value)
    {
        int r = _pointer;
        if (r == PreScale)
        {
            // Solo con el oscilador dormido (Â§7.3.5); despierto, la escritura no hace nada.
            if ((_reg[Mode1] & Sleep) != 0) _reg[r] = Math.Max(value, (byte)3);
        }
        else if (r == Mode1)
        {
            byte old = _reg[Mode1];
            // RESTART se borra escribiendo 1 (Â§7.3.1.1): reanuda los canales con sus valores tras dormir.
            bool restart = (value & Restart) != 0 && (old & Restart) != 0;
            _reg[Mode1] = (byte)(value & ~Restart | (old & Restart));
            if (restart) _reg[Mode1] &= unchecked((byte)~Restart);
            if ((old & Sleep) == 0 && (value & Sleep) != 0) _reg[Mode1] |= Restart;
        }
        else if (r is >= AllLed and < AllLed + 4)
        {
            _reg[r] = value;
            for (int i = 0; i < 16; i++)
            {
                _reg[Led0 + 4 * i + (r - AllLed)] = value;
                _written.Add(Led0 + 4 * i + (r - AllLed));
            }
        }
        else if (r is not (> 0x45 and < AllLed) && r != 0xFF) _reg[r] = value;
        _written.Add(r);
        Advance();
    }

    private void Advance()
    {
        if ((_reg[Mode1] & Ai) == 0) return;
        // Con AI el puntero recorre 0x00â€“0x45 y vuelve a 0; ALL_LED y PRE_SCALE suben hasta 0xFF y vuelven a 0 (Â§7.3, tabla 4).
        _pointer = _pointer == 0x45 ? 0 : (_pointer + 1) & 0xFF;
    }

    public void OnPin(PinEvent e)
    {
        if (e.Pin != "OE") return;
        _oeHigh = e.Level;
        Update();
    }

    /// <summary>Saca a cada canal su PWM segÃºn los registros (tras cada transacciÃ³n, como el chip al acabar el STOP).</summary>
    private void Update()
    {
        if (_host is null) return;
        bool asleep = (_reg[Mode1] & Sleep) != 0;
        bool invert = (_reg[Mode2] & 0x10) != 0;
        ulong period = (ulong)Math.Round(4096.0 * (_reg[PreScale] + 1) / OscillatorHz * 1e12);
        for (int i = 0; i < 16; i++)
        {
            int baseReg = Led0 + 4 * i;
            int on = _reg[baseReg] | (_reg[baseReg + 1] & 0x0F) << 8, off = _reg[baseReg + 2] | (_reg[baseReg + 3] & 0x0F) << 8;
            bool fullOn = (_reg[baseReg + 1] & 0x10) != 0, fullOff = (_reg[baseReg + 3] & 0x10) != 0;
            PwmDescriptor? pwm;
            // OE alto con OUTNE = 00 (§7.4): la salida queda baja, sin la inversión de INVRT.
            if (_oeHigh) pwm = Constant(i, false, false);
            else if (asleep || fullOff) pwm = Constant(i, invert, false);
            else if (fullOn) pwm = Constant(i, invert, true);
            else
            {
                int high = ((off - on) % 4096 + 4096) % 4096;
                pwm = high == 0 ? Constant(i, invert, false)
                    : new PwmDescriptor(-1, i, false, period, (ulong)high * period / 4096, (ulong)on * period / 4096, 12, invert ? 5u : 1u);
            }
            if (_out[i] == pwm) continue;
            _out[i] = pwm;
            _host.SetPwm($"PWM{i}", pwm);
        }
    }

    private static PwmDescriptor Constant(int channel, bool invert, bool high) =>
        new(-1, channel, false, 0, 0, 0, 12, high ^ invert ? 2u : 0u);

    public IReadOnlyList<RegisterView> Registers
    {
        get
        {
            var list = new List<RegisterView>
            {
                new(Mode1, "MODE1", 1, "rw", _reg[Mode1], [new("RESTART", 7, 7), new("EXTCLK", 6, 6), new("AI", 5, 5), new("SLEEP", 4, 4), new("SUB1", 3, 3), new("SUB2", 2, 2), new("SUB3", 1, 1), new("ALLCALL", 0, 0)]) { LastWritten = _written.Contains(Mode1) },
                new(Mode2, "MODE2", 1, "rw", _reg[Mode2], [new("INVRT", 4, 4), new("OCH", 3, 3), new("OUTDRV", 2, 2), new("OUTNE", 1, 0)]) { LastWritten = _written.Contains(Mode2) },
            };
            for (int i = 0; i < 16; i++)
            {
                int r = Led0 + 4 * i;
                ulong v = (ulong)_reg[r] | (ulong)_reg[r + 1] << 8 | (ulong)_reg[r + 2] << 16 | (ulong)_reg[r + 3] << 24;
                list.Add(new RegisterView(r, $"LED{i}", 4, "rw", v, [new("OFF_FULL", 28, 28), new("OFF", 27, 16), new("ON_FULL", 12, 12), new("ON", 11, 0)])
                { LastWritten = _written.Contains(r) || _written.Contains(r + 1) || _written.Contains(r + 2) || _written.Contains(r + 3) });
            }
            list.Add(new RegisterView(PreScale, "PRE_SCALE", 1, "rw", _reg[PreScale], []) { LastWritten = _written.Contains(PreScale) });
            return list;
        }
    }

    public DeviceVisual Visual
    {
        get
        {
            var values = new Dictionary<string, double>();
            for (int i = 0; i < 16; i++) values[$"duty{i}"] = _out[i]?.Duty ?? 0;
            return new DeviceVisual(values);
        }
    }

    public DeviceState Snapshot() => new(new Dictionary<string, double> { ["pointer"] = _pointer }, (byte[])_reg.Clone());

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Memory is { Length: 256 } m) m.CopyTo(_reg, 0);
        _pointer = (int)s.Values.GetValueOrDefault("pointer");
        Array.Clear(_out);
        Update();
    }
}
