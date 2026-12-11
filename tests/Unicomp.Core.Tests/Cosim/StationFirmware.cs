// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>Abre micros falsos en lugar del módulo: cada referencia con su firmware.</summary>
internal sealed class FakeHost : IMcuHost
{
    private readonly Dictionary<string, Func<FakeFirmware>> _firmware = new(StringComparer.Ordinal);

    public List<FakeMicroEngine> Opened { get; } = [];

    public TimeSpan? Hung { get; set; }

    public FakeHost With(string reference, Func<FakeFirmware> firmware)
    {
        _firmware[reference] = firmware;
        return this;
    }

    public IReadOnlySet<string> Emulated(Circuit.Circuit circuit, ComponentCatalog catalog) =>
        circuit.Components.Where(c => _firmware.ContainsKey(c.Reference)).Select(c => c.Reference).ToHashSet();

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var engine = new FakeMicroEngine(reference, _firmware[reference](), Hung);
        Opened.Add(engine);
        return engine;
    }
}

/// <summary>
/// Lo que hace con sus pines y buses el firmware de la estación (estacion_meteo.ino), portado a un micro falso: las funciones
/// marcadas «PORTADA» línea a línea (rNtcDe, tempDeR, la ISR del viento con dt_previo/3, frecuenciaPulsos, la compensación entera
/// del BMP280 y la conversión del AHT20), Wire con inicio repetido, el escaneo I²C y una trama por segundo con su formato.
/// </summary>
internal sealed class StationFirmware(bool internalPullups = true) : FakeFirmware
{
    private const int PinT = 32, PinL = 33, PinAo = 34, PinV33 = 35, PinDo = 27, PinSda = 21, PinScl = 22;
    private const float RT1 = 5600, RT2 = 30000, RT3 = 20000, RT4 = 8200, KDiv = 2.0f / 3.0f, KMon = 0.5f, T0K = 273.15f, VgMinMv = 150;
    private const int NImanes = 3, NMarcas = 130;
    private const uint BloqueoUs = 2000, TimeoutUs = 3_000_000, VentanaUs = 1_000_000;
    public const float VA = 1.4514158f;
    private readonly uint[] _marcas = new uint[NMarcas];
    private ushort _idxNuevo, _nMarcas;
    private uint _dtPrevio;
    private ushort _digT1, _digP1;
    private short _digT2, _digT3, _digP2, _digP3, _digP4, _digP5, _digP6, _digP7, _digP8, _digP9;
    private int _tFine;
    private int _bmpDir;
    private int _ahtState; // 0 ausente, 1 libre, 2 midiendo
    private uint _ahtT0, _ahtValid;

    public List<int> Found { get; } = [];
    public float T { get; private set; } = float.NaN;
    public float P { get; private set; } = float.NaN;
    public float Tref { get; private set; } = float.NaN;
    public float HR { get; private set; } = float.NaN;
    public float V { get; private set; }
    public float F { get; private set; }
    public float VT { get; private set; }
    public float V33 { get; private set; }
    public int Frames { get; private set; }

    private static uint Millis(FakeMicro m) => (uint)(m.Now / 1_000_000);

    private static uint Micros(FakeMicro m) => (uint)(m.Now / 1000);

    public override void Start(FakeMicro mcu)
    {
        mcu.SetPin(PinState.Create(PinDo, PinMode.Input, inputEnabled: true));
        foreach (int g in new[] { PinT, PinL, PinAo, PinV33 }) mcu.SetPin(PinState.Create(g, PinMode.Analog));
        // Wire.begin(21, 22, 100000): drenador abierto en reposo, con las señales de I2CEXT0 y los pull-ups internos del driver.
        mcu.SetPin(PinState.Create(PinSda, PinMode.PeripheralOutput, true, pullUp: internalPullups, inputEnabled: true, openDrain: true, signal: I2cBus.Signals[0].Sda));
        mcu.SetPin(PinState.Create(PinScl, PinMode.PeripheralOutput, true, pullUp: internalPullups, inputEnabled: true, openDrain: true, signal: I2cBus.Signals[0].Scl));
        // El escaneo y la búsqueda de los sensores tras un milisegundo: los PIN_STATE de arriba ya están en el mundo.
        mcu.After(1_100_000, m =>
        {
            for (int d = 1; d < 127; d++)
                if (Probe(m, d)) Found.Add(d);
            BmpIniciar(m);
            AhtIniciar(m);
            m.Print($"# I2C: {string.Join(" ", Found.Select(d => $"0x{d:X2}"))}\n");
            m.After(10_000_000, Loop);
            m.At(1_000_000_000, Trama);
        });
    }

    // ---------------------------------------------------------------- Wire
    private static bool Probe(FakeMicro m, int address)
    {
        bool ack = m.I2c(0, address, 1) == 0;
        m.I2c(0, address, 3);
        return ack;
    }

    private static bool Escribir(FakeMicro m, int address, params byte[] data)
    {
        if (m.I2c(0, address, 1) != 0) { m.I2c(0, address, 3); return false; }
        foreach (byte b in data)
            if (m.I2c(0, address, 5, b) != 0) { m.I2c(0, address, 3); return false; }
        m.I2c(0, address, 3);
        return true;
    }

    private static bool Pedir(FakeMicro m, int address, byte[] into)
    {
        if (m.I2c(0, address, 0) != 0) { m.I2c(0, address, 3); return false; }
        for (int i = 0; i < into.Length; i++) into[i] = (byte)m.I2c(0, address, 6);
        m.I2c(0, address, 4);
        m.I2c(0, address, 3);
        return true;
    }

    private static bool Leer(FakeMicro m, int address, byte reg, byte[] into)
    {
        // beginTransmission + write(reg) + endTransmission(false): inicio repetido sin FINISH.
        if (m.I2c(0, address, 1) != 0 || m.I2c(0, address, 5, reg) != 0) { m.I2c(0, address, 3); return false; }
        return Pedir(m, address, into);
    }

    // ---------------------------------------------------------------- BMP280 (PORTADA)
    private int BmpCompensarT(int adcT)
    {
        int var1 = (((adcT >> 3) - (_digT1 << 1)) * _digT2) >> 11;
        int var2 = (((((adcT >> 4) - _digT1) * ((adcT >> 4) - _digT1)) >> 12) * _digT3) >> 14;
        _tFine = var1 + var2;
        return (_tFine * 5 + 128) >> 8;
    }

    private uint BmpCompensarP(int adcP)
    {
        long var1 = (long)_tFine - 128000;
        long var2 = var1 * var1 * _digP6;
        var2 += (var1 * _digP5) << 17;
        var2 += (long)_digP4 << 35;
        var1 = ((var1 * var1 * _digP3) >> 8) + ((var1 * _digP2) << 12);
        var1 = (((1L << 47) + var1) * _digP1) >> 33;
        if (var1 == 0) return 0;
        long p = 1048576 - adcP;
        p = ((p << 31) - var2) * 3125 / var1;
        var1 = (_digP9 * (p >> 13) * (p >> 13)) >> 25;
        var2 = (_digP8 * p) >> 19;
        p = ((p + var1 + var2) >> 8) + ((long)_digP7 << 4);
        return (uint)p;
    }

    private void BmpIniciar(FakeMicro m)
    {
        _bmpDir = 0;
        foreach (int dir in new[] { 0x77, 0x76 })
        {
            var id = new byte[1];
            if (!Leer(m, dir, 0xD0, id) || id[0] is not (0x58 or 0x60)) continue;
            var c = new byte[24];
            if (!Leer(m, dir, 0x88, c)) continue;
            ushort U(int i) => (ushort)(c[i] | c[i + 1] << 8);
            (_digT1, _digT2, _digT3) = (U(0), (short)U(2), (short)U(4));
            (_digP1, _digP2, _digP3, _digP4, _digP5) = (U(6), (short)U(8), (short)U(10), (short)U(12), (short)U(14));
            (_digP6, _digP7, _digP8, _digP9) = ((short)U(16), (short)U(18), (short)U(20), (short)U(22));
            if (!Escribir(m, dir, 0xF4, 0x00) || !Escribir(m, dir, 0xF5, 0x10) || !Escribir(m, dir, 0xF4, 0x57)) continue;
            _bmpDir = dir;
            return;
        }
    }

    private bool BmpLeer(FakeMicro m, out float t, out float pHpa)
    {
        (t, pHpa) = (float.NaN, float.NaN);
        var b = new byte[6];
        if (_bmpDir == 0 || !Leer(m, _bmpDir, 0xF7, b)) return false;
        int adcP = b[0] << 12 | b[1] << 4 | b[2] >> 4, adcT = b[3] << 12 | b[4] << 4 | b[5] >> 4;
        if (adcP == 0x80000 || adcT == 0x80000) return false;
        t = BmpCompensarT(adcT) / 100.0f;
        pHpa = BmpCompensarP(adcP) / 25600.0f;
        return true;
    }

    // ---------------------------------------------------------------- AHT20 (PORTADA)
    private void AhtIniciar(FakeMicro m)
    {
        _ahtState = 0;
        var st = new byte[1];
        if (!Escribir(m, 0x38, 0x71) || !Pedir(m, 0x38, st)) return;
        if ((st[0] & 0x08) == 0 && !Escribir(m, 0x38, 0xBE, 0x08, 0x00)) return;
        _ahtState = 1;
        _ahtT0 = Millis(m) - 2000;
    }

    private void AhtServicio(FakeMicro m, uint ahora)
    {
        if (_ahtState == 1 && ahora - _ahtT0 >= 2000)
        {
            if (Escribir(m, 0x38, 0xAC, 0x33, 0x00)) { _ahtState = 2; _ahtT0 = ahora; }
            else _ahtState = 0;
        }
        else if (_ahtState == 2 && ahora - _ahtT0 >= 80)
        {
            var b = new byte[6];
            if (!Pedir(m, 0x38, b)) { _ahtState = 0; return; }
            if ((b[0] & 0x80) != 0)
            {
                if (ahora - _ahtT0 > 500) _ahtState = 1;
                return;
            }
            uint sRh = (uint)b[1] << 12 | (uint)b[2] << 4 | (uint)b[3] >> 4;
            uint sT = ((uint)b[3] & 0x0F) << 16 | (uint)b[4] << 8 | b[5];
            HR = sRh * 100.0f / 1048576.0f;
            Tref = sT * 200.0f / 1048576.0f - 50.0f;
            _ahtValid = ahora;
            _ahtState = 1;
        }
        if (ahora - _ahtValid > 5000) (Tref, HR) = (float.NaN, float.NaN);
    }

    private void Loop(FakeMicro m)
    {
        AhtServicio(m, Millis(m));
        m.After(10_000_000, Loop);
    }

    // ---------------------------------------------------------------- viento (PORTADA)
    public override void OnPinLevel(FakeMicro mcu, int gpio, bool level)
    {
        if (gpio != PinDo || level) return;
        uint t = Micros(mcu);
        if (_nMarcas > 0)
        {
            uint dt = t - _marcas[_idxNuevo];
            if (dt < BloqueoUs) return;
            if (dt > TimeoutUs) { _nMarcas = 0; _dtPrevio = 0; }
            else
            {
                if (dt < _dtPrevio / 3) return;
                _dtPrevio = dt;
            }
        }
        _idxNuevo = _nMarcas == 0 ? (ushort)0 : (ushort)((_idxNuevo + 1) % NMarcas);
        _marcas[_idxNuevo] = t;
        if (_nMarcas < NMarcas) _nMarcas++;
    }

    private static float FrecuenciaPulsos(uint[] m, ushort n, ushort idx, uint ahora)
    {
        if (n < NImanes + 1) return 0;
        uint tNuevo = m[idx];
        if (ahora - tNuevo > TimeoutUs) return 0;
        ushort k = NImanes;
        uint dt = tNuevo - m[(idx + NMarcas - k) % NMarcas];
        for (int kk = 2 * NImanes; kk <= n - 1; kk += NImanes)
        {
            uint d = tNuevo - m[(idx + NMarcas - kk) % NMarcas];
            if (d > VentanaUs) break;
            k = (ushort)kk;
            dt = d;
        }
        return 1.0e6f * k / dt;
    }

    // ---------------------------------------------------------------- NTC (PORTADA)
    private static float RNtcDe(float ratio)
    {
        const float G = 1.0f + RT4 * (RT2 + RT3) / (RT2 * RT3);
        float vinR = (ratio / KDiv + RT4 / RT2) / G;
        if (!(vinR > 0.0f && vinR < 1.0f)) return float.NaN;
        return RT1 * (1.0f / vinR - 1.0f);
    }

    private static float TempDeR(float r) => 1.0f / (1.0f / (25.0f + T0K) + MathF.Log(r / 10000.0f) / 3950.0f) - T0K;

    /// <summary>La misma cuenta del firmware sobre una tensión dada (para comparar con la del MNA).</summary>
    public static float Temperature(double vTmv, double v33mv)
    {
        float r = (float)vTmv < VgMinMv ? float.NaN : RNtcDe((float)vTmv / (float)v33mv);
        return float.IsNaN(r) ? float.NaN : TempDeR(r);
    }

    private static float MvPromedio(FakeMicro m, int pin)
    {
        double s = 0;
        for (int i = 0; i < 64; i++) s += Math.Round(m.ReadMillivolts(pin));
        return (float)(s / 64);
    }

    private void Trama(FakeMicro m)
    {
        VT = MvPromedio(m, PinT);
        V33 = MvPromedio(m, PinV33) / KMon;
        T = Temperature(VT, V33);
        P = BmpLeer(m, out _, out float p) ? p : float.NaN;
        F = FrecuenciaPulsos(_marcas, _nMarcas, _idxNuevo, Micros(m));
        V = F > 0 ? VA * F : 0;
        Frames++;
        static string N(float x, string format) => float.IsNaN(x) ? "nan" : x.ToString(format, CultureInfo.InvariantCulture);
        m.Print($"{Millis(m)},{N(T, "0.00")},{N(P, "0.00")},{N(V, "0.0")},{N(Tref, "0.00")},{N(HR, "0.00")},{N(VT, "0")},{N(V33, "0")},{N(F, "0.00")}\n");
        m.After(1_000_000_000, Trama);
    }
}
