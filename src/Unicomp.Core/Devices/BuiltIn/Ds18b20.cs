// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Termómetro DS18B20 (Maxim, 19-7487 rev. 6) en 1-Wire «modo fino» (§2.4.4): el modelo ve los flancos de DQ con su instante
/// y responde como el chip. Reinicio (bajo ≥ 480 µs; se acepta desde 300 µs) con pulso de presencia; franjas de escritura (bajo
/// menos de 35 µs es un 1, con el retraso del cuanto incluido) y de lectura (si toca mandar un 0, baja DQ desde el flanco del
/// maestro durante 30 µs). ROM de 64 bits con familia 0x28, número de serie de la semilla y CRC8 de Maxim; órdenes de ROM
/// (READ 0x33, MATCH 0x55, SKIP 0xCC, SEARCH 0xF0 y ALARM SEARCH 0xEC) y de función (CONVERT T 0x44 con su tiempo por
/// resolución, READ/WRITE SCRATCHPAD 0xBE/0x4E, COPY 0x48, RECALL 0xB8 y READ POWER SUPPLY 0xB4); 85 °C al encender. La
/// temperatura sale de la magnitud <c>T</c>, redondeada a la resolución de la configuración.
/// Holgura de 8 µs: la biblioteca OneWire muestrea unos 13 µs después de bajar la línea. Con el ESP32 emulado (layout 1.2) las
/// franjas llegan por <see cref="OnOneWire"/> en el instante exacto y el módulo pone la respuesta en la línea: no hace falta modo fino.
/// </summary>
public sealed class Ds18b20 : IDeviceModel
{
    private enum Phase { Idle, Rom, RomMatch, Search, Function, WriteScratchpad, Done }

    private const int Release = 1, PresenceOn = 2, PresenceOff = 3, Converted = 4;
    private readonly byte[] _rom = new byte[8];
    private readonly byte[] _scratch = [0x50, 0x05, 0x4B, 0x46, 0x7F, 0xFF, 0x0C, 0x10, 0];
    private readonly byte[] _eeprom = [0x4B, 0x46, 0x7F];
    private readonly Queue<bool> _send = new();
    private IDeviceHost? _host;
    private Phase _phase;
    private double _fall = double.NaN, _convertUntil = double.NegativeInfinity;
    private bool _pulling, _readSlot, _alarmOnly, _pollConversion;
    private int _bits, _bitCount, _searchIndex, _searchStep;
    private byte _byte;

    public Ds18b20() => Info = new DeviceInfo("ds18b20", "DS18B20", 1, DeviceLevel.CSharp,
        [new("VDD", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("DQ", DevicePinRole.OneWire), new("DQ_OUT", DevicePinRole.Output, "DQ")])
    {
        SlackMicros = 8,
        Supply = new DeviceSupply(3.0, 5.5),
        Source = "Maxim DS18B20 19-7487 rev. 6: fig. 13 y 14 de franjas, tabla 2 de tiempos de conversión, fig. 9 de la memoria, CRC de la fig. 11",
        Quantities = [new("T", "Temperatura", "°C", -55, 125, 25)],
    };

    public DeviceInfo Info { get; }

    /// <summary>La ROM tal como la lee READ ROM (familia primero, CRC al final).</summary>
    public ReadOnlySpan<byte> Rom => _rom;

    public int Resets { get; private set; }

    public void Attach(IDeviceHost host)
    {
        _host = host;
        ulong serial = host.Seed;
        _rom[0] = 0x28;
        for (int i = 1; i < 7; i++) _rom[i] = (byte)(serial >> (8 * (i - 1)));
        _rom[7] = Crc8(_rom.AsSpan(0, 7));
        _scratch[8] = Crc8(_scratch.AsSpan(0, 8));
        host.Quantities.TryAdd("T", 25);
    }

    /// <summary>CRC de 8 bits de Maxim (x⁸ + x⁵ + x⁴ + 1, por la derecha), el de la ROM y del bloc.</summary>
    public static byte Crc8(ReadOnlySpan<byte> data)
    {
        byte crc = 0;
        foreach (byte b in data)
        {
            byte v = b;
            for (int i = 0; i < 8; i++)
            {
                bool mix = ((crc ^ v) & 1) != 0;
                crc >>= 1;
                if (mix) crc ^= 0x8C;
                v >>= 1;
            }
        }
        return crc;
    }

    public void OnPin(PinEvent e)
    {
        if (e.Pin != "DQ" || _pulling) return;
        if (!e.Level)
        {
            _fall = e.Time;
            _readSlot = Transmitting;
            if (!_readSlot) return;
            bool bit = NextBit();
            if (!bit) Pull(e.Time + 30e-6);
            return;
        }
        if (double.IsNaN(_fall)) return;
        double low = e.Time - _fall;
        _fall = double.NaN;
        if (low >= 300e-6)
        {
            Reset(e.Time);
            return;
        }
        if (!_readSlot) Receive(low < 35e-6);
    }

    public OneWireResponse OnOneWire(OneWireSlot s)
    {
        switch (s.Kind)
        {
            case OneWireSlotKind.Reset:
                Reset(s.Time, presence: false);
                return new(true);
            case OneWireSlotKind.Read:
                _readSlot = Transmitting;
                return new(_readSlot && !NextBit());
            default:
                if (_readSlot) _readSlot = false;
                else Receive(s.Bit);
                return default;
        }
    }

    private bool Transmitting => _send.Count > 0 || _phase == Phase.Search && _searchStep < 2 || _pollConversion;

    private bool NextBit()
    {
        if (_phase == Phase.Search)
        {
            bool own = (_rom[_searchIndex / 8] >> (_searchIndex % 8) & 1) != 0;
            bool bit = _searchStep == 0 ? own : !own;
            _searchStep++;
            return bit;
        }
        if (_send.Count > 0) return _send.Dequeue();
        // Durante la conversión (o la copia a la EEPROM) las franjas de lectura dan 0; al acabar, 1.
        return _host!.Time >= _convertUntil;
    }

    private void Pull(double until)
    {
        _pulling = true;
        _host!.SetPin("DQ_OUT", false);
        _host.Schedule(until, Release);
    }

    private void Reset(double time, bool presence = true)
    {
        Resets++;
        (_phase, _bits, _bitCount, _pollConversion, _alarmOnly, _readSlot) = (Phase.Rom, 0, 0, false, false, false);
        _send.Clear();
        _host!.Log("1-Wire", "reinicio");
        if (!presence) return;
        // Presencia: espera 15–60 µs y baja la línea 60–240 µs (fig. 13).
        _host.Schedule(time + 30e-6, PresenceOn);
    }

    public void OnTimer(int tag, double time)
    {
        switch (tag)
        {
            case Release:
                _pulling = false;
                _host!.SetPin("DQ_OUT", null);
                break;
            case PresenceOn:
                _pulling = true;
                _host!.SetPin("DQ_OUT", false);
                _host.Schedule(time + 120e-6, PresenceOff);
                break;
            case PresenceOff:
                _pulling = false;
                _fall = double.NaN;
                _host!.SetPin("DQ_OUT", null);
                break;
        }
    }

    private void Receive(bool bit)
    {
        if (_phase == Phase.Search)
        {
            bool own = (_rom[_searchIndex / 8] >> (_searchIndex % 8) & 1) != 0;
            _searchStep = 0;
            if (bit != own) { _phase = Phase.Idle; return; }
            if (++_searchIndex == 64) _phase = Phase.Function;
            return;
        }
        if (_phase is Phase.Idle or Phase.Done) return;
        _byte = (byte)(_byte >> 1 | (bit ? 0x80 : 0));
        if (++_bitCount < 8) return;
        _bitCount = 0;
        Byte(_byte);
    }

    private void Byte(byte b)
    {
        switch (_phase)
        {
            case Phase.Rom:
                _host!.Log("1-Wire", $"ROM {b:X2}");
                switch (b)
                {
                    case 0x33: Send(_rom); _phase = Phase.Function; break;
                    case 0x55: (_phase, _bits) = (Phase.RomMatch, 0); break;
                    case 0xCC: _phase = Phase.Function; break;
                    case 0xF0 or 0xEC:
                        _alarmOnly = b == 0xEC;
                        (_phase, _searchIndex, _searchStep) = !_alarmOnly || Alarm ? (Phase.Search, 0, 0) : (Phase.Idle, 0, 0);
                        break;
                    default: _phase = Phase.Idle; break;
                }
                break;
            case Phase.RomMatch:
                _phase = b == _rom[_bits] ? (++_bits == 8 ? Phase.Function : Phase.RomMatch) : Phase.Idle;
                break;
            case Phase.Function:
                _host!.Log("1-Wire", $"función {b:X2}");
                Function(b);
                break;
            case Phase.WriteScratchpad:
                _scratch[2 + _bits] = _bits == 2 ? (byte)(b & 0x60 | 0x1F) : b;
                if (++_bits == 3)
                {
                    _scratch[8] = Crc8(_scratch.AsSpan(0, 8));
                    _phase = Phase.Done;
                }
                break;
        }
    }

    private void Function(byte b)
    {
        double now = _host!.Time;
        switch (b)
        {
            case 0x44:
                int resolution = 9 + (_scratch[4] >> 5 & 3);
                // Tabla 2: 93,75 ms a 9 bits y el doble por bit, hasta 750 ms a 12.
                _convertUntil = now + 0.09375 * (1 << (resolution - 9));
                int raw = (int)Math.Round(Math.Clamp(_host.Quantities.TryGetValue("T", out double t) ? t : 25, -55, 125) * 16);
                raw &= ~((1 << (12 - resolution)) - 1);
                (_scratch[0], _scratch[1]) = ((byte)raw, (byte)(raw >> 8));
                _scratch[8] = Crc8(_scratch.AsSpan(0, 8));
                (_phase, _pollConversion) = (Phase.Done, true);
                break;
            case 0xBE: Send(_scratch); _phase = Phase.Done; break;
            case 0x4E: (_phase, _bits) = (Phase.WriteScratchpad, 0); break;
            case 0x48:
                _scratch.AsSpan(2, 3).CopyTo(_eeprom);
                (_convertUntil, _phase, _pollConversion) = (now + 0.010, Phase.Done, true);
                break;
            case 0xB8:
                _eeprom.CopyTo(_scratch.AsSpan(2, 3));
                _scratch[8] = Crc8(_scratch.AsSpan(0, 8));
                (_phase, _pollConversion) = (Phase.Done, true);
                break;
            case 0xB4:
                // Alimentado por VDD contesta 1 (franja de lectura sin bajar); parásito, 0. shortcut: siempre alimentado por VDD.
                _send.Enqueue(true);
                _phase = Phase.Done;
                break;
            default: _phase = Phase.Idle; break;
        }
    }

    private bool Alarm
    {
        get
        {
            int t = (short)(_scratch[0] | _scratch[1] << 8) >> 4;
            return t >= (sbyte)_scratch[2] || t <= (sbyte)_scratch[3];
        }
    }

    private void Send(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
            for (int i = 0; i < 8; i++) _send.Enqueue((b >> i & 1) != 0);
    }

    public double Temperature => (short)(_scratch[0] | _scratch[1] << 8) / 16.0;

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["T"] = Temperature });

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(0, "Temperatura", 2, "r", (ulong)(_scratch[0] | _scratch[1] << 8), [new("SIGNO", 15, 11), new("ENTERO", 10, 4), new("FRACCIÓN", 3, 0)]),
        new(2, "TH", 1, "rw", _scratch[2], []),
        new(3, "TL", 1, "rw", _scratch[3], []),
        new(4, "Configuración", 1, "rw", _scratch[4], [new("R", 6, 5)]),
        new(8, "CRC", 1, "r", _scratch[8], []),
        new(0x10, "ROM", 8, "r", BitConverter.ToUInt64(_rom), [new("CRC", 63, 56), new("SERIE", 55, 8), new("FAMILIA", 7, 0)]),
    ];

    public DeviceState Snapshot() => new(new Dictionary<string, double>(), [.. _scratch, .. _eeprom]);

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Memory is not { Length: 12 } m) return;
        m.AsSpan(0, 9).CopyTo(_scratch);
        m.AsSpan(9, 3).CopyTo(_eeprom);
    }
}
