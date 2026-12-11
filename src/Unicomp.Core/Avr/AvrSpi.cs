// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>
/// El SPI en modo maestro (SPCR, SPSR, SPDR): escribir SPDR manda el byte en 8 periodos de SCK (F_CPU / 4, 16, 64 o 128, a la mitad
/// con SPI2X); el dispositivo con el CS bajo contesta por la llamada de SPI del mundo al empezar (<see cref="CosimRecords.CallSpi"/>,
/// con los pines SCK, MOSI y MISO para que el mundo compruebe el cableado), y al acabar SPDR trae la respuesta y SPIF sube. Los CS
/// de los dispositivos SPI del montaje (<see cref="CsMask"/>) avisan al mundo en el acto al cambiar de nivel. DORD (primero el bit
/// bajo) invierte el byte en el cable. Simplificaciones declaradas: sin modo esclavo y sin el SS como entrada que tira al maestro.
/// </summary>
public sealed class AvrSpi : AvrPeripheral
{
    public const int Spcr = 0x4C, Spsr = 0x4D, Spdr = 0x4E;

    private readonly int _vector, _sck, _mosi, _miso;
    private readonly AvrPorts _pins;
    private readonly Func<uint, uint, uint, uint> _call;
    private byte _spcr, _spsr, _spdr, _reply;
    private byte _flagsSeen;

    public AvrSpi(AvrCore core, int vector, AvrPorts pins, int sck, int mosi, int miso, Func<uint, uint, uint, uint> call) : base(core)
    {
        (_vector, _pins, _sck, _mosi, _miso, _call) = (vector, pins, sck, mosi, miso, call);
        core.MapIo(Spcr, _ => _spcr, (_, v) => { _spcr = v; Pins(); Irq(); });
        core.MapIo(Spsr, _ => { _flagsSeen = (byte)(_spsr & 0xC0); return _spsr; }, (_, v) => _spsr = (byte)((_spsr & 0xC0) | (v & 1)));
        core.MapIo(Spdr, _ => { Touch(); return _spdr; }, (_, v) => Transfer(v));
        core.MapPeek(Spsr, () => _spsr);
        core.MapPeek(Spdr, () => _spdr);
        core.OnAcknowledge(vector, _ => { _spsr &= 0x7F; Irq(); });
        pins.OutputChanged += (cycle, gpio, level) =>
        {
            if (gpio < 128 && ((CsMask >> gpio) & UInt128.One) != 0) _call(CosimRecords.CallSpi, 1u << 8 | (uint)gpio << 16 | (level ? 0 : 1u << 24), 0);
        };
    }

    /// <summary>Los pines que son CS de un dispositivo SPI del montaje (un bit por número de la frontera).</summary>
    public UInt128 CsMask { get; set; }

    public int Transfers { get; private set; }

    public void Reset()
    {
        (_spcr, _spsr, _spdr, _pendingTx) = (0, 0, 0, -1);
        _flagsSeen = 0;
        Pins();
        Irq();
        Reschedule(ulong.MaxValue);
    }

    // SPIF se borra leyendo SPSR con SPIF a 1 y después accediendo a SPDR.
    private void Touch()
    {
        _spsr &= (byte)~_flagsSeen;
        _flagsSeen = 0;
        Irq();
    }

    private int Divider => ((_spcr & 3) switch { 0 => 4, 1 => 16, 2 => 64, _ => 128 }) / ((_spsr & 1) != 0 ? 2 : 1);

    private int _pendingTx = -1;

    // Parado, la transferencia espera al reloj (con WCOL si ya había una); al volver sale al bus con la hora de verdad.
    protected override void Resumed()
    {
        if (_pendingTx < 0) return;
        byte v = (byte)_pendingTx;
        _pendingTx = -1;
        Transfer(v);
    }

    private void Transfer(byte v)
    {
        if (Frozen && (_spcr & 0x50) == 0x50)
        {
            if (_pendingTx >= 0 || Next != ulong.MaxValue) _spsr |= 0x40;
            else _pendingTx = v;
            return;
        }
        Touch();
        if ((_spcr & 0x40) == 0) return;
        if (Next != ulong.MaxValue)
        {
            _spsr |= 0x40;
            return;
        }
        if ((_spcr & 0x10) == 0) return;
        bool lsb = (_spcr & 0x20) != 0;
        byte wire = lsb ? Reverse(v) : v;
        uint b = wire | (uint)(_sck + 1) << 8 | (uint)(_mosi + 1) << 16 | (uint)(_miso + 1) << 24;
        byte reply = (byte)_call(CosimRecords.CallSpi, 0, b);
        _reply = lsb ? Reverse(reply) : reply;
        Transfers++;
        Reschedule(Now + 8ul * (ulong)Divider);
    }

    private static byte Reverse(byte b)
    {
        int r = 0;
        for (int i = 0; i < 8; i++) r |= ((b >> i) & 1) << (7 - i);
        return (byte)r;
    }

    public override void OnEvent(ulong cycle)
    {
        Next = ulong.MaxValue;
        _spdr = _reply;
        _spsr |= 0x80;
        Irq();
    }

    private void Pins() => _pins.SetOverride(_miso, (_spcr & 0x50) == 0x50 ? new PinOverride(false, null, Peripheral: false) : null);

    private void Irq() => Core.SetIrq(_vector, (_spcr & 0x80) != 0 && (_spsr & 0x80) != 0);
}
