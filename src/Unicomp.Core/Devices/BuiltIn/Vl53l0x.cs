// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Sensor de tiempo de vuelo VL53L0X (GY-VL53L0XV2) en 0x29. ST no publica el mapa de registros: este modelo atiende lo que usa la
/// biblioteca VL53L0X de Pololu (que lo sacó de la API de ST): registros de 8 y 16 bits con autoincremento, la página de 0xFF, la
/// identidad (0xC0 = 0xEE), los periodos VCSEL de fábrica (0x50 = 6 → 14 PCLK, 0x70 = 4 → 10 PCLK), la espera de SPAD en 0x83 y la
/// medida: escribir SYSRANGE_START (0x00) con el bit 0 (una) o el 1 (seguidas) pone a los 33 ms (el presupuesto de fábrica)
/// RESULT_INTERRUPT_STATUS (0x13) a 0x07 y la distancia en mm en 0x1E–0x1F (8190 sin blanco); SYSTEM_INTERRUPT_CLEAR (0x0B) la
/// limpia. La distancia es la magnitud <c>distancia</c> (mm) o, con física, la del rayo (<c>Physics.RangeSensor</c>, hasta 2 m).
/// shortcut: sin las calibraciones ni el estado de la medida (0x14 siempre «válida»); con la biblioteca de Adafruit (la API de ST
/// entera) sin probar.
/// </summary>
public sealed class Vl53l0x : IDeviceModel
{
    private const byte SysRangeStart = 0x00, InterruptClear = 0x0B, InterruptStatus = 0x13, RangeStatus = 0x14, ModelId = 0xC0, Page = 0xFF;
    private const double Budget = 33e-3;
    private const double NoTarget = 8190;
    private readonly byte[][] _pages = [new byte[256], new byte[256]];
    private IDeviceHost? _host;
    private int _pointer, _writeIndex;
    private bool _continuous, _measuring;

    public Vl53l0x()
    {
        var reg = _pages[0];
        reg[ModelId] = 0xEE;
        reg[0xC1] = 0xAA;
        reg[0xC2] = 0x10;
        reg[0x01] = 0xFF;
        reg[0x50] = 0x06;
        reg[0x70] = 0x04;
    }

    public DeviceInfo Info { get; } = new("vl53l0x", "VL53L0X", 1, DeviceLevel.CSharp,
        [new("VIN", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("SDA", DevicePinRole.I2cSda), new("SCL", DevicePinRole.I2cScl)])
    {
        I2cAddress = 0x29,
        Supply = new DeviceSupply(2.6, 5.5),
        Source = "ST VL53L0X (DS11555 rev. 2): 0x29, 2 m, 33 ms por medida; registros de la biblioteca VL53L0X de Pololu 1.3",
        Quantities = [new("distancia", "Distancia", "mm", 0, 2000, 500) { Physics = "distance" }],
    };

    public int Measurements { get; private set; }

    public void Attach(IDeviceHost host)
    {
        _host = host;
        host.Quantities.TryAdd("distancia", 500);
    }

    public void Physics(IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _host!.Quantities["distancia"] = ctx.TryRead("distance", out double m) ? m * 1000 : NoTarget;
    }

    private byte[] Bank => _pages[_pages[0][Page] == 0 ? 0 : 1];

    public I2cResponse OnI2c(I2cTransaction t)
    {
        switch (t.Kind)
        {
            case I2cEventKind.Start:
                _writeIndex = 0;
                return I2cResponse.Acked;
            case I2cEventKind.Write:
                if (_writeIndex++ == 0) _pointer = t.Data;
                else Write((byte)_pointer++, t.Data);
                return I2cResponse.Acked;
            case I2cEventKind.Read:
                return new I2cResponse(true, Read((byte)_pointer++));
            default:
                return I2cResponse.Acked;
        }
    }

    private byte Read(byte r)
    {
        // La espera de la información de los SPAD (getSpadInfo): 0x83 deja de leer 0 en cuanto se pide.
        if (r == 0x83 && Bank[r] == 0) return 0x10;
        return Bank[r];
    }

    private void Write(byte r, byte value)
    {
        // 0xFF elige la página y vive en todas; lo de la medida está en la página 0.
        if (r == Page) { _pages[0][Page] = _pages[1][Page] = value; return; }
        var reg = Bank;
        bool page0 = ReferenceEquals(reg, _pages[0]);
        if (page0 && r == SysRangeStart)
        {
            // El bit de arranque se borra solo en cuanto empieza la medida.
            _continuous = (value & 0x02) != 0;
            if ((value & 0x03) != 0) Start();
            return;
        }
        if (page0 && r == InterruptClear && (value & 0x01) != 0) { reg[InterruptStatus] = 0; return; }
        reg[r] = value;
    }

    private void Start()
    {
        if (_measuring) return;
        _measuring = true;
        _host!.Schedule(_host.Time + Budget, 0);
    }

    public void OnTimer(int tag, double time)
    {
        _measuring = false;
        double mm = _host!.Quantities["distancia"];
        int range = mm is < 0 or > 2000 ? (int)NoTarget : (int)Math.Round(mm);
        var reg = _pages[0];
        reg[RangeStatus] = 0x5E;
        reg[RangeStatus + 10] = (byte)(range >> 8);
        reg[RangeStatus + 11] = (byte)range;
        reg[InterruptStatus] = 0x07;
        Measurements++;
        _host.Log("medida", $"{range} mm");
        if (_continuous) Start();
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["distancia"] = _host?.Quantities["distancia"] ?? 0 });

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(ModelId, "IDENTIFICATION_MODEL_ID", 1, "r", _pages[0][ModelId], []),
        new(InterruptStatus, "RESULT_INTERRUPT_STATUS", 1, "r", _pages[0][InterruptStatus], []),
        new(RangeStatus + 10, "RESULT_RANGE (mm)", 2, "r", (ulong)(_pages[0][RangeStatus + 10] << 8 | _pages[0][RangeStatus + 11]), []),
    ];
}
