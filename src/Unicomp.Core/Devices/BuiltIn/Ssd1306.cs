// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Pantalla OLED de 128×64 con el SSD1306 (Solomon Systech, rev. 1.1) por I²C: byte de control (Co, D/C#), las órdenes de la
/// tabla 9 con sus argumentos (direccionamiento horizontal, vertical y por páginas, ventana de columnas y páginas, línea de
/// inicio, contraste, remapeo de segmentos, sentido del barrido de COM, desplazamiento, inversión, todo encendido, bomba de
/// carga y encendido) y la GDDRAM de 8 páginas. Lo que se ve sale en <see cref="Visual"/> como imagen para la textura del 3D.
/// Dirección 0x3C (0x3D con SA0 alto: parámetro <c>direccion</c>). El desplazamiento continuo (0x26/0x27/0x29/0x2A) se acepta
/// y se apunta, pero no anima (shortcut: la imagen queda quieta; se añade si una práctica lo usa).
/// </summary>
public sealed class Ssd1306 : IDeviceModel
{
    public const int Width = 128, Height = 64;
    private readonly byte[] _gddram = new byte[Width * Height / 8];
    private readonly List<byte> _command = [];
    private IDeviceHost? _host;
    private bool _awaitControl = true, _stream, _data;
    private int _mode = 2, _colStart, _colEnd = 127, _pageStart, _pageEnd = 7, _col, _page;
    private int _startLine, _offset, _multiplex = 63, _contrast = 0x7F;
    private bool _on, _remap, _comReverse, _invert, _allOn, _chargePump, _scrolling;

    public Ssd1306() => Info = new DeviceInfo("ssd1306", "SSD1306 128×64", 1, DeviceLevel.CSharp,
        [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("SDA", DevicePinRole.I2cSda), new("SCL", DevicePinRole.I2cScl)])
    {
        I2cAddress = 0x3C,
        Supply = new DeviceSupply(3.0, 5.5),
        Source = "Solomon Systech SSD1306 rev. 1.1: §8.1.5 I²C y byte de control, §10 órdenes (tabla 9), §10.1.3 modos de direccionamiento",
    };

    public DeviceInfo Info { get; }

    public int? CurrentAddress { get; private set; } = 0x3C;

    public bool DisplayOn => _on && _chargePump;

    /// <summary>Un píxel de la GDDRAM tal como lo escribió el firmware (sin remapeo).</summary>
    public bool Pixel(int column, int row) => (_gddram[row / 8 * Width + column] >> (row % 8) & 1) != 0;

    public void Attach(IDeviceHost host)
    {
        _host = host;
        CurrentAddress = (int)host.Param("direccion", 0x3C);
    }

    public I2cResponse OnI2c(I2cTransaction t)
    {
        switch (t.Kind)
        {
            case I2cEventKind.Start:
                (_awaitControl, _stream) = (true, false);
                return I2cResponse.Acked;
            case I2cEventKind.Write:
                Byte(t.Data);
                return I2cResponse.Acked;
            case I2cEventKind.Read:
                // Leer por I²C da el estado (bit 6: pantalla apagada), §8.1.5.2.
                return new I2cResponse(true, (byte)(_on ? 0 : 0x40));
            default:
                if (_command.Count > 0) _host?.Log("orden", $"incompleta: {string.Join(' ', _command.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)))}");
                _command.Clear();
                return I2cResponse.Acked;
        }
    }

    private void Byte(byte b)
    {
        // Byte de control (§8.1.5.2): Co = 0, lo que sigue hasta el STOP son datos (D/C# dice si de pantalla u órdenes);
        // Co = 1, solo el byte siguiente y después otro byte de control.
        if (_awaitControl)
        {
            (_data, _stream, _awaitControl) = ((b & 0x40) != 0, (b & 0x80) == 0, false);
            return;
        }
        if (_data) WriteData(b);
        else Command(b);
        if (!_stream) _awaitControl = true;
    }

    private void WriteData(byte b)
    {
        _gddram[_page * Width + _col] = b;
        switch (_mode)
        {
            case 0:
                if (++_col > _colEnd) { _col = _colStart; if (++_page > _pageEnd) _page = _pageStart; }
                break;
            case 1:
                if (++_page > _pageEnd) { _page = _pageStart; if (++_col > _colEnd) _col = _colStart; }
                break;
            default:
                // Por páginas (§10.1.3): al pasar de la última columna vuelve a la 0 en la misma página.
                _col = (_col + 1) % Width;
                break;
        }
    }

    private static int Arguments(byte first) => first switch
    {
        0x20 or 0x81 or 0x8D or 0xA8 or 0xD3 or 0xD5 or 0xD9 or 0xDA or 0xDB => 1,
        0x21 or 0x22 or 0xA3 => 2,
        0x29 or 0x2A => 5,
        0x26 or 0x27 => 6,
        _ => 0,
    };

    private void Command(byte b)
    {
        _command.Add(b);
        if (_command.Count <= Arguments(_command[0])) return;
        var c = _command.ToArray();
        _command.Clear();
        byte op = c[0];
        switch (op)
        {
            case 0x20: _mode = c[1] & 3; break;
            case 0x21: (_colStart, _colEnd, _col) = (c[1] & 0x7F, c[2] & 0x7F, c[1] & 0x7F); break;
            case 0x22: (_pageStart, _pageEnd, _page) = (c[1] & 7, c[2] & 7, c[1] & 7); break;
            case 0x81: _contrast = c[1]; break;
            case 0x8D: _chargePump = (c[1] & 0x04) != 0; break;
            case 0xA8: _multiplex = c[1] & 0x3F; break;
            case 0xD3: _offset = c[1] & 0x3F; break;
            case 0xA0 or 0xA1: _remap = op == 0xA1; break;
            case 0xA4 or 0xA5: _allOn = op == 0xA5; break;
            case 0xA6 or 0xA7: _invert = op == 0xA7; break;
            case 0xAE or 0xAF: _on = op == 0xAF; break;
            case 0xC0 or 0xC8: _comReverse = op == 0xC8; break;
            case 0x2E: _scrolling = false; break;
            case 0x2F: _scrolling = true; break;
            case >= 0x40 and <= 0x7F: _startLine = op & 0x3F; break;
            case >= 0xB0 and <= 0xB7: _page = op & 7; break;
            case <= 0x0F: _col = _col & 0xF0 | op; break;
            case >= 0x10 and <= 0x1F: _col = (op & 0x07) << 4 | _col & 0x0F; break;
            default: break;
        }
    }

    /// <summary>Lo que se ve: fila r de la pantalla es la COM r, que muestra la línea (r + inicio) con el remapeo y la inversión.</summary>
    public bool Lit(int x, int y)
    {
        if (!DisplayOn) return false;
        if (_allOn) return true;
        int com = _comReverse ? _multiplex - y : y;
        if (y > _multiplex || com < 0) return false;
        int line = (com + _startLine + _offset) % Height;
        int column = _remap ? Width - 1 - x : x;
        return Pixel(column, line) ^ _invert;
    }

    public DeviceVisual Visual
    {
        get
        {
            var rgba = new byte[Width * Height * 4];
            double level = 0.35 + 0.65 * _contrast / 255.0;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    int i = (y * Width + x) * 4;
                    bool lit = Lit(x, y);
                    // El panel común es blanco; el fondo del OLED apagado es negro de verdad.
                    byte v = lit ? (byte)(255 * level) : (byte)8;
                    (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (v, lit ? v : (byte)8, lit ? (byte)Math.Min(255, v + 10) : (byte)10, 255);
                }
            return new DeviceVisual(new Dictionary<string, double> { ["on"] = DisplayOn ? 1 : 0, ["contrast"] = _contrast }, null, new DeviceFramebuffer(Width, Height, rgba));
        }
    }

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(0x20, "Direccionamiento", 1, "w", (ulong)_mode, []),
        new(0x21, "Columnas", 2, "w", (ulong)(_colStart | _colEnd << 8), [new("FIN", 15, 8), new("INICIO", 7, 0)]),
        new(0x22, "Páginas", 2, "w", (ulong)(_pageStart | _pageEnd << 8), [new("FIN", 15, 8), new("INICIO", 7, 0)]),
        new(0x81, "Contraste", 1, "w", (ulong)_contrast, []),
        new(0x8D, "Bomba de carga", 1, "w", _chargePump ? 0x14u : 0x10u, []),
        new(0xAE, "Estado", 1, "w", (ulong)((_on ? 1 : 0) | (_invert ? 2 : 0) | (_remap ? 4 : 0) | (_comReverse ? 8 : 0) | (_scrolling ? 16 : 0)),
            [new("SCROLL", 4, 4), new("COM", 3, 3), new("REMAP", 2, 2), new("INV", 1, 1), new("ON", 0, 0)]),
        new(0x100, "Puntero", 2, "r", (ulong)(_col | _page << 8), [new("PÁGINA", 15, 8), new("COLUMNA", 7, 0)]),
    ];

    public DeviceState Snapshot() => new(new Dictionary<string, double>(), (byte[])_gddram.Clone());

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Memory is { Length: Width * Height / 8 } m) m.CopyTo(_gddram, 0);
    }
}
