// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// El controlador HD44780U (Hitachi ADE-207-272, tabla 6 de instrucciones) de un LCD de 16×2: DDRAM de 80 bytes (línea 1 en
/// 0x00–0x27, línea 2 en 0x40–0x67), CGRAM de 8 caracteres propios, modo de entrada, desplazamiento del cursor y de la
/// pantalla, encendido, cursor y parpadeo, interfaz de 8 y de 4 bits (la secuencia de arranque por software de la fig. 24
/// incluida) y ocupado durante el tiempo de cada instrucción (37 µs; 1,52 ms borrar y volver al inicio). Lo usan el LCD en
/// paralelo y la mochila I²C con el PCF8574.
/// </summary>
public sealed class Hd44780
{
    public const int Columns = 16, Rows = 2;
    private readonly byte[] _ddram = new byte[0x80];
    private readonly byte[] _cgram = new byte[64];
    private bool _cgMode, _increment = true, _shiftDisplay, _displayOn, _cursorOn, _blinkOn, _eightBit = true, _twoLines, _highNibblePending;
    private int _address, _shift;
    private byte _nibble;

    public Hd44780() => Array.Fill(_ddram, (byte)0x20);

    /// <summary>Hasta cuándo (s) está ocupado con la última instrucción.</summary>
    public double BusyUntil { get; private set; }

    public bool EightBit => _eightBit;

    public bool DisplayOn => _displayOn;

    public bool TwoLines => _twoLines;

    public int Address => _address;

    public int Instructions { get; private set; }

    /// <summary>Un ciclo de escritura (bajada de E): con 4 bits, solo cuentan D7–D4 y hacen falta dos.</summary>
    public void Strobe(bool rs, byte bus, double time)
    {
        if (_eightBit)
        {
            Execute(rs, bus, time);
            return;
        }
        if (!_highNibblePending)
        {
            _nibble = (byte)(bus & 0xF0);
            _highNibblePending = true;
            return;
        }
        _highNibblePending = false;
        Execute(rs, (byte)(_nibble | bus >> 4), time);
    }

    /// <summary>Lectura (RW alto): con RS bajo, ocupado y dirección; con RS alto, el dato de la DDRAM o CGRAM.</summary>
    public byte Read(bool rs, double time)
    {
        if (!rs) return (byte)((time < BusyUntil ? 0x80 : 0) | _address & 0x7F);
        byte v = _cgMode ? _cgram[_address & 0x3F] : _ddram[_address & 0x7F];
        Move();
        return v;
    }

    private void Execute(bool rs, byte value, double time)
    {
        Instructions++;
        BusyUntil = time + 37e-6;
        if (rs)
        {
            if (_cgMode) _cgram[_address & 0x3F] = value;
            else _ddram[_address & 0x7F] = value;
            Move();
            if (!_cgMode && _shiftDisplay) _shift += _increment ? 1 : -1;
            return;
        }
        if ((value & 0x80) != 0) { _cgMode = false; _address = value & 0x7F; return; }
        if ((value & 0x40) != 0) { _cgMode = true; _address = value & 0x3F; return; }
        if ((value & 0x20) != 0)
        {
            // Function set: DL decide la interfaz; con 4 bits, el primer 0x2_ de la fig. 24 llega como un solo ciclo de 8.
            bool eight = (value & 0x10) != 0;
            if (_eightBit && !eight) _highNibblePending = false;
            _eightBit = eight;
            _twoLines = (value & 0x08) != 0;
            return;
        }
        if ((value & 0x10) != 0)
        {
            bool display = (value & 0x08) != 0, right = (value & 0x04) != 0;
            if (display) _shift += right ? -1 : 1;
            else _address = (_address + (right ? 1 : -1)) & 0x7F;
            return;
        }
        if ((value & 0x08) != 0) { (_displayOn, _cursorOn, _blinkOn) = ((value & 4) != 0, (value & 2) != 0, (value & 1) != 0); return; }
        if ((value & 0x04) != 0) { (_increment, _shiftDisplay) = ((value & 2) != 0, (value & 1) != 0); return; }
        if ((value & 0x02) != 0) { _cgMode = false; _address = 0; _shift = 0; BusyUntil = time + 1.52e-3; return; }
        if ((value & 0x01) != 0)
        {
            Array.Fill(_ddram, (byte)0x20);
            (_cgMode, _address, _shift, _increment) = (false, 0, 0, true);
            BusyUntil = time + 1.52e-3;
        }
    }

    private void Move()
    {
        if (_cgMode) { _address = (_address + (_increment ? 1 : -1)) & 0x3F; return; }
        // En dos líneas la DDRAM salta de 0x27 a 0x40 y de 0x67 a 0x00 (§ «Display Data RAM»).
        int a = _address + (_increment ? 1 : -1);
        if (_twoLines)
            a = a switch { 0x28 => 0x40, 0x3F => 0x27, 0x68 => 0x00, -1 => 0x67, _ => a };
        _address = a & 0x7F;
    }

    /// <summary>El código de carácter de la celda visible (fila, columna) con el desplazamiento de pantalla aplicado.</summary>
    public byte Cell(int row, int column) => _ddram[CellAddress(row, column)];

    /// <summary>La dirección de la DDRAM que enseña la celda (fila, columna); en una línea, la fila 1 no existe y da la de la 0.</summary>
    private int CellAddress(int row, int column)
    {
        int length = _twoLines ? 40 : 80;
        int offset = ((column + _shift) % length + length) % length;
        return (row == 0 || !_twoLines ? 0 : 0x40) + offset;
    }

    /// <summary>Lo que se lee en la pantalla (dos líneas sin espacios al final); vacío si está apagada.</summary>
    public string Text
    {
        get
        {
            if (!_displayOn) return "";
            var lines = new string[_twoLines ? 2 : 1];
            for (int r = 0; r < lines.Length; r++)
            {
                var chars = new char[Columns];
                for (int c = 0; c < Columns; c++) chars[c] = Printable(Cell(r, c));
                lines[r] = new string(chars).TrimEnd();
            }
            return string.Join('\n', lines);
        }
    }

    private static char Printable(byte code) => code switch
    {
        < 0x10 => '▯',
        >= 0x20 and <= 0x7D and not 0x5C => (char)code,
        0x5C => '¥',
        0x7E => '→',
        0x7F => '←',
        0xDF => '°',
        0xFF => '█',
        _ => '·',
    };

    /// <summary>La matriz de puntos: 5×8 por carácter con un punto de separación, en RGBA, con los colores de la pieza.</summary>
    public DeviceFramebuffer Render(LcdColors colors, bool backlight, bool blinkPhase)
    {
        ArgumentNullException.ThrowIfNull(colors);
        const int Dot = 3, Pitch = 6, Line = 9, Margin = 2;
        int width = (Columns * Pitch + 2 * Margin) * Dot, height = (Rows * Line + 2 * Margin) * Dot;
        var rgba = new byte[width * height * 4];
        var back = backlight ? colors.Back : colors.BackOff;
        var dim = Blend(back, colors.Ink, 0.08);
        for (int i = 0; i < rgba.Length; i += 4) Put(rgba, i, back);
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Columns; c++)
            {
                bool lit = _displayOn && (r == 0 || _twoLines);
                byte code = lit ? Cell(r, c) : (byte)0x20;
                ReadOnlySpan<byte> glyph = code < 0x10 ? _cgram.AsSpan((code & 7) * 8, 8) : Hd44780Rom.Glyph(code);
                // El cursor va con la celda que enseña su dirección, con el desplazamiento de pantalla aplicado.
                bool cursorHere = lit && !_cgMode && _address == CellAddress(r, c);
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 5; x++)
                    {
                        bool on = lit && ((glyph[y] >> (4 - x) & 1) != 0
                            || cursorHere && (_cursorOn && y == 7 || _blinkOn && blinkPhase));
                        var color = on ? colors.Ink : dim;
                        int px = (Margin + c * Pitch + x) * Dot, py = (Margin + r * Line + y) * Dot;
                        for (int dy = 0; dy < Dot - 1; dy++)
                            for (int dx = 0; dx < Dot - 1; dx++) Put(rgba, ((py + dy) * width + px + dx) * 4, color);
                    }
            }
        return new DeviceFramebuffer(width, height, rgba);
    }

    private static (byte R, byte G, byte B) Blend((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t) =>
        ((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static void Put(byte[] rgba, int i, (byte R, byte G, byte B) c) => (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (c.R, c.G, c.B, 255);

    public byte[] Memory => [.. _ddram, .. _cgram];

    public void Load(byte[] memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        memory.AsSpan(0, 0x80).CopyTo(_ddram);
        memory.AsSpan(0x80, 64).CopyTo(_cgram);
    }

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(0, "Dirección (AC)", 1, "rw", (ulong)_address, []),
        new(1, "Modo", 1, "w", (ulong)((_increment ? 2 : 0) | (_shiftDisplay ? 1 : 0)), [new("I/D", 1, 1), new("S", 0, 0)]),
        new(2, "Pantalla", 1, "w", (ulong)((_displayOn ? 4 : 0) | (_cursorOn ? 2 : 0) | (_blinkOn ? 1 : 0)), [new("D", 2, 2), new("C", 1, 1), new("B", 0, 0)]),
        new(3, "Función", 1, "w", (ulong)((_eightBit ? 0x10 : 0) | (_twoLines ? 8 : 0)), [new("DL", 4, 4), new("N", 3, 3)]),
        new(4, "Desplazamiento", 1, "r", (ulong)(_shift & 0xFF), []),
    ];
}

/// <summary>Colores de un LCD: fondo con la luz encendida, fondo apagada y tinta.</summary>
public sealed record LcdColors((byte R, byte G, byte B) Back, (byte R, byte G, byte B) BackOff, (byte R, byte G, byte B) Ink)
{
    public static readonly LcdColors Blue = new((40, 90, 230), (14, 22, 52), (235, 240, 255));
    public static readonly LcdColors Green = new((150, 200, 40), (60, 72, 30), (22, 36, 12));

    public static LcdColors For(ComponentDefinition definition) =>
        definition?.Id.Contains("Verde", StringComparison.Ordinal) == true ? Green : Blue;
}

/// <summary>
/// LCD 1602 en paralelo (LiquidCrystal): RS, RW, E y D0–D7 como entradas; cada bajada de E con RW bajo escribe lo que hay en el
/// bus (con 4 bits, D4–D7). La luz de fondo es la del ánodo A (se da por encendida: shortcut, sin corriente del LED en el MNA).
/// shortcut: con RW alto el LCD no saca el bus hacia el micro (leer el ocupado en paralelo no funciona); LiquidCrystal no lee.
/// </summary>
public sealed class Lcd1602Parallel : IDeviceModel
{
    private readonly Hd44780 _lcd = new();
    private readonly LcdColors _colors;
    private readonly bool[] _d = new bool[8];
    private bool _rs, _rw, _e;
    private IDeviceHost? _host;

    public Lcd1602Parallel(ComponentDefinition definition)
    {
        _colors = LcdColors.For(definition);
        Info = new DeviceInfo("lcd1602", "LCD 1602 (HD44780)", 1, DeviceLevel.CSharp,
            [new("VDD", DevicePinRole.Power), new("VSS", DevicePinRole.Ground), new("RS", DevicePinRole.Input), new("RW", DevicePinRole.Input), new("E", DevicePinRole.Input),
             .. Enumerable.Range(0, 8).Select(i => new DevicePin($"D{i}", DevicePinRole.Input))])
        {
            Supply = new DeviceSupply(4.5, 5.5),
            Source = "Hitachi HD44780U (ADE-207-272): tabla 6 de instrucciones, fig. 24 de arranque con 4 bits, tabla 4 de la ROM A00",
        };
    }

    public DeviceInfo Info { get; }

    public Hd44780 Controller => _lcd;

    public void Attach(IDeviceHost host) => _host = host;

    public void OnPin(PinEvent e)
    {
        switch (e.Pin)
        {
            case "RS": _rs = e.Level; break;
            case "RW": _rw = e.Level; break;
            case "E":
                bool fall = _e && !e.Level;
                _e = e.Level;
                if (fall && !_rw)
                {
                    byte bus = 0;
                    for (int i = 0; i < 8; i++) bus |= (byte)((_d[i] ? 1 : 0) << i);
                    _lcd.Strobe(_rs, bus, e.Time);
                    _host?.Log("lcd", $"{(_rs ? "dato" : "orden")} {(_lcd.EightBit ? bus : bus >> 4):X2}");
                }
                break;
            default:
                if (e.Pin is ['D', var n] && n is >= '0' and <= '7') _d[n - '0'] = e.Level;
                break;
        }
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["backlight"] = 1 }, _lcd.Text, _lcd.Render(_colors, true, (_host?.Time ?? 0) % 1.0 < 0.5));

    public IReadOnlyList<RegisterView> Registers => _lcd.Registers;

    public DeviceState Snapshot() => new(new Dictionary<string, double>(), _lcd.Memory);

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Memory is { } m) _lcd.Load(m);
    }
}

/// <summary>
/// LCD 1602 con la mochila I²C (PCF8574T, NXP rev. 6): el puerto P0–P7 se escribe por I²C y va al LCD como RS = P0, RW = P1,
/// E = P2, luz de fondo = P3 (por el transistor de la placa) y D4–D7 = P4–P7, que es lo que supone LiquidCrystal_I2C. Una
/// lectura devuelve el puerto (cuasi bidireccional: un 1 escrito lee lo que pone el LCD; con RW alto, el ocupado y la
/// dirección). Dirección 0x27 con A0–A2 al aire (parámetro <c>direccion</c>; 0x3F en el PCF8574AT).
/// </summary>
public sealed class Lcd1602I2c : IDeviceModel
{
    private readonly Hd44780 _lcd = new();
    private readonly LcdColors _colors;
    private IDeviceHost? _host;
    private byte _port = 0xFF;
    private bool _readHigh = true;

    public Lcd1602I2c(ComponentDefinition definition)
    {
        _colors = LcdColors.For(definition);
        Info = new DeviceInfo("lcd1602-i2c", "LCD 1602 con PCF8574", 1, DeviceLevel.CSharp,
            [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("SDA", DevicePinRole.I2cSda), new("SCL", DevicePinRole.I2cScl)])
        {
            I2cAddress = 0x27,
            Supply = new DeviceSupply(4.5, 5.5),
            Source = "NXP PCF8574 rev. 6 (§8 puerto cuasi bidireccional) y Hitachi HD44780U (tabla 6, fig. 24); conexión de la mochila de LiquidCrystal_I2C",
        };
    }

    public DeviceInfo Info { get; }

    public int? CurrentAddress { get; private set; } = 0x27;

    public Hd44780 Controller => _lcd;

    public bool Backlight => (_port & 0x08) != 0;

    public void Attach(IDeviceHost host)
    {
        _host = host;
        CurrentAddress = (int)host.Param("direccion", 0x27);
    }

    public I2cResponse OnI2c(I2cTransaction t)
    {
        switch (t.Kind)
        {
            case I2cEventKind.Write:
                byte old = _port;
                _port = t.Data;
                // E (P2) de 1 a 0 con RW (P1) bajo: el LCD toma D4–D7 y RS.
                if ((old & 0x04) != 0 && (_port & 0x04) == 0 && (_port & 0x02) == 0) _lcd.Strobe((_port & 0x01) != 0, (byte)(_port & 0xF0), t.Time);
                return I2cResponse.Acked;
            case I2cEventKind.Read:
                byte value = _port;
                if ((_port & 0x02) != 0 && (_port & 0x04) != 0)
                {
                    // RW y E altos: el LCD saca su nibble (el alto en el primer ciclo, el bajo en el segundo).
                    byte data = _lcd.Read((_port & 0x01) != 0, t.Time);
                    value = (byte)(_port & 0x0F | (_readHigh ? data & 0xF0 : data << 4 & 0xF0));
                    _readHigh = !_readHigh;
                }
                return new I2cResponse(true, value);
            default:
                return I2cResponse.Acked;
        }
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["backlight"] = Backlight ? 1 : 0 }, _lcd.Text, _lcd.Render(_colors, Backlight, (_host?.Time ?? 0) % 1.0 < 0.5));

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(0x100, "Puerto PCF8574", 1, "rw", _port, [new("D7–D4", 7, 4), new("LUZ", 3, 3), new("E", 2, 2), new("RW", 1, 1), new("RS", 0, 0)]),
        .. _lcd.Registers,
    ];

    public DeviceState Snapshot() => new(new Dictionary<string, double> { ["port"] = _port }, _lcd.Memory);

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Memory is { } m) _lcd.Load(m);
        _port = (byte)s.Values.GetValueOrDefault("port", 0xFF);
    }
}
