// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El I²C por software sobre los pines de un I²C del chip: MicroPython hace así las escrituras de longitud 0 (el escaneo de
/// <c>I2C.scan()</c>), con SDA y SCL en drenador abierto por el SIO. Este decodificador ve los flancos de las dos líneas (inicio y
/// parada con SCL alto, cada bit en la subida de SCL), los convierte en las mismas llamadas de I²C que el periférico (inicio con la
/// dirección, byte escrito, byte pedido, parada) y contesta como el dispositivo: el ACK y los bits leídos bajan SDA en su ventana.
/// Las líneas sueltas leen 1 (el bus lleva sus pull-ups; si faltan, el mundo lo avisa al empezar la transacción).
/// </summary>
internal sealed class RpSoftI2c
{
    private enum Phase { Idle, Address, Write, Read, Wait }

    private sealed class Bus
    {
        public int Sda = -1, Scl = -1;
        public bool LastSda = true, LastScl = true, DeviceLow, Active, Reading, MasterAck;
        public Phase Phase;
        public int Bits;
        public byte Shift;
    }

    private readonly Rp2040Chip _chip;
    private readonly Bus[] _buses = [new(), new()];

    public RpSoftI2c(Rp2040Chip chip)
    {
        _chip = chip;
        chip.Gpio.PadChanged += (pin, _, _) => Changed(pin);
    }

    private bool MasterLow(int pin) => (_chip.Gpio.PadOe >> pin & 1) != 0 && (_chip.Gpio.PadOut >> pin & 1) == 0;

    private void Changed(int pin)
    {
        uint soft = _chip.Gpio.SoftI2cPins;
        if ((soft >> pin & 1) == 0) return;
        int index = pin >> 1 & 1;
        var b = _buses[index];
        // SDA es el par y SCL el impar de los pines de ese I²C que el programa lleva por software.
        if ((pin & 1) == 0) b.Sda = pin; else b.Scl = pin;
        if (b.Sda < 0 || b.Scl < 0 || (soft >> b.Sda & 1) == 0 || (soft >> b.Scl & 1) == 0) return;
        bool scl = !MasterLow(b.Scl), sda = !MasterLow(b.Sda) && !b.DeviceLow;
        if (scl && b.LastScl && sda != b.LastSda)
        {
            if (!sda)
            {
                // Inicio (o reinicio).
                (b.Phase, b.Bits, b.Shift) = (Phase.Address, 0, 0);
            }
            else
            {
                if (b.Active) Call(index, 3);
                (b.Active, b.Phase) = (false, Phase.Idle);
            }
        }
        else if (scl && !b.LastScl) Rise(b, sda);
        else if (!scl && b.LastScl) Fall(index, b);
        b.LastScl = scl;
        b.LastSda = !MasterLow(b.Sda) && !b.DeviceLow;
        Lines(b);
    }

    private static void Rise(Bus b, bool sda)
    {
        switch (b.Phase)
        {
            case Phase.Address or Phase.Write when b.Bits < 8:
                b.Shift = (byte)(b.Shift << 1 | (sda ? 1 : 0));
                b.Bits++;
                break;
            case Phase.Read:
                b.Bits++;
                if (b.Bits == 9) b.MasterAck = !sda;
                break;
        }
    }

    private void Fall(int index, Bus b)
    {
        switch (b.Phase)
        {
            case Phase.Address or Phase.Write when b.Bits == 8:
            {
                // Tras el octavo bit, el dispositivo contesta ACK bajando SDA durante el noveno.
                bool ack;
                if (b.Phase == Phase.Address)
                {
                    b.Reading = (b.Shift & 1) != 0;
                    _address[index] = b.Shift >> 1;
                    ack = Call(index, b.Reading ? 0 : 1, (uint)(b.Sda + 1) | (uint)(b.Scl + 1) << 8) == 0;
                    b.Active = true;
                }
                else ack = Call(index, 5, b.Shift) == 0;
                b.DeviceLow = ack;
                b.Bits = ack ? 9 : 10;
                break;
            }
            case Phase.Address or Phase.Write when b.Bits == 9:
                b.DeviceLow = false;
                if (b.Phase == Phase.Address && b.Reading) StartRead(index, b);
                else (b.Phase, b.Bits, b.Shift) = (Phase.Write, 0, 0);
                break;
            case Phase.Address or Phase.Write when b.Bits == 10:
                // NACK: el maestro manda la parada.
                b.DeviceLow = false;
                b.Phase = Phase.Wait;
                break;
            case Phase.Read when b.Bits < 8:
                b.DeviceLow = (b.Shift >> (7 - b.Bits) & 1) == 0;
                break;
            case Phase.Read when b.Bits == 8:
                b.DeviceLow = false;
                break;
            case Phase.Read when b.Bits == 9:
                if (b.MasterAck) StartRead(index, b);
                else b.Phase = Phase.Wait;
                break;
        }
    }

    private void StartRead(int index, Bus b)
    {
        b.Shift = (byte)Call(index, 6);
        (b.Phase, b.Bits) = (Phase.Read, 0);
        b.DeviceLow = (b.Shift & 0x80) == 0;
    }

    private readonly int[] _address = new int[2];

    private uint Call(int index, int ev, uint data = 0) =>
        _chip.Host.BusCall(_chip.NowNs, CosimRecords.CallI2c, (uint)index | (uint)_address[index] << 8 | (uint)ev << 16, data);

    /// <summary>Lo que lee el chip en cada línea suelta: 1 por el pull-up, 0 si el dispositivo la baja.</summary>
    private void Lines(Bus b)
    {
        _chip.Gpio.Input(b.Scl, true);
        _chip.Gpio.Input(b.Sda, !b.DeviceLow);
    }
}
