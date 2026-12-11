// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;

namespace Unicomp.Core.Cosim;

/// <summary>
/// Mapa de la región compartida con un micro, layout 1.0 (diseno-micros-fisica.md §2.4.6, «Memoria compartida»). Todo
/// little-endian y alineado a su tamaño; tiempos en ns virtuales del micro, tensiones en µV. La región la crea y rellena el
/// mundo; el módulo la valida igual que <see cref="ValidateHeader"/>.
/// </summary>
public static class CosimLayout
{
    public const uint Magic = 0x534D4355;
    public const ushort Major = 1;
    public const ushort Minor = 0;

    /// <summary>El menor que trae el depurador (registro <c>DEBUG</c> y <c>CTRL_M.haltedNs</c>): se usa si el módulo lo dice en <c>open</c>.</summary>
    public const ushort DebugMinor = 1;

    /// <summary>El menor que trae los pines de bus (<c>BUS_PINS</c>) y las llamadas de SPI y de 1-Wire.</summary>
    public const ushort BusMinor = 2;

    /// <summary>El menor que trae la radio (<c>NET_RX</c> y <c>NET_TX</c>): ESP-NOW por el concentrador del montaje.</summary>
    public const ushort NetMinor = 3;
    public const int RegionBytes = 0x54000;

    public const int OffCtrlW = 0x100, OffCtrlM = 0x140, OffCallReq = 0x180, OffCallRsp = 0x1C0;
    public const int OffStats = 0x200, OffPins = 0x300, OffAnalog = 0x1000, AnalogBytes = 0x2000;
    public const int OffW2m = 0x4000, W2mBytes = 0x10000, OffM2w = 0x14000, M2wBytes = 0x40000;
    public const int AnalogMaxSamples = 64;
    public const int AnalogPins = 18;

    /// <summary>GPIO 0–39 del ESP32.</summary>
    public const int Gpios = 40;

    /// <summary>Lo que el productor deja libre antes de un registro: uno de 4096 B más su PAD.</summary>
    public const int RecordReserve = 4096 + 16;

    /// <summary>Campos de <c>CTRL_W</c> (desplazamiento dentro de la región).</summary>
    public static class World
    {
        public const int RunSeq = OffCtrlW + 0x00, TargetNs = OffCtrlW + 0x08, W2mHead = OffCtrlW + 0x10, M2wTail = OffCtrlW + 0x18;
        public const int Flags = OffCtrlW + 0x20, WorldSleeping = OffCtrlW + 0x24;
    }

    /// <summary>Campos de <c>CTRL_M</c>.</summary>
    public static class Micro
    {
        public const int DoneSeq = OffCtrlM + 0x00, ReachedNs = OffCtrlM + 0x08, M2wHead = OffCtrlM + 0x10, W2mTail = OffCtrlM + 0x18;
        public const int EndReason = OffCtrlM + 0x20, MicroSleeping = OffCtrlM + 0x24, State = OffCtrlM + 0x28, ErrorCode = OffCtrlM + 0x2C;
        public const int Heartbeat = OffCtrlM + 0x30;

        /// <summary>Layout 1.1: el instante (ns del micro) en que lo paró el depurador, con <c>state</c> = 3.</summary>
        public const int HaltedNs = OffCtrlM + 0x38;
    }

    /// <summary>Petición síncrona del micro (<c>CALL_REQ</c>) y respuesta del mundo (<c>CALL_RSP</c>).</summary>
    public static class CallBlock
    {
        public const int ReqSeq = OffCallReq + 0x00, ReqT = OffCallReq + 0x08, ReqKind = OffCallReq + 0x10, ReqA = OffCallReq + 0x14, ReqB = OffCallReq + 0x18;
        public const int RspSeq = OffCallRsp + 0x00, RspStatus = OffCallRsp + 0x08, RspValue = OffCallRsp + 0x0C;
    }

    /// <summary>Contadores del módulo (<c>STATS</c>).</summary>
    public static class Stats
    {
        public const int Instructions = OffStats + 0x00, Runs = OffStats + 0x08, InternalStops = OffStats + 0x10, Calls = OffStats + 0x18;
        public const int AdcConversions = OffStats + 0x20, M2wFullEnds = OffStats + 0x28, UnknownRecords = OffStats + 0x30;
        public const int WaitWallNs = OffStats + 0x38, IdleVirtualNs = OffStats + 0x40, UartBaud = OffStats + 0x48, UartRxDropped = OffStats + 0x54;
    }

    /// <summary>Cabecera de la pista analógica (<c>ANALOG</c>); las muestras van desde <see cref="Samples"/>.</summary>
    public static class Analog
    {
        public const int T0Ns = OffAnalog + 0x00, DtNs = OffAnalog + 0x08, Count = OffAnalog + 0x0C, Samples = OffAnalog + 0x40;
    }

    /// <summary>Bits de <c>CTRL_W.flags</c>.</summary>
    [Flags]
    public enum WorldBits : uint
    {
        None = 0,
        /// <summary>Espera activa en los dos lados (modo fino).</summary>
        Spin = 1,
        TraceAdc = 2,
    }

    /// <summary>Lo que escribe el micro en <c>CTRL_M.state</c>.</summary>
    public enum MicroState : uint { Starting = 0, AtBarrier = 1, Running = 2, Debugger = 3, Closing = 4, Error = 5 }

    /// <summary>
    /// Filas de la pista analógica: 0–7 ADC1 canales 0–7 (G36, G37, G38, G39, G32, G33, G34, G35) y 8–17 ADC2 canales 0–9 (G4,
    /// G0, G2, G15, G13, G12, G14, G27, G25, G26).
    /// </summary>
    public static ReadOnlySpan<byte> AnalogGpios => [36, 37, 38, 39, 32, 33, 34, 35, 4, 0, 2, 15, 13, 12, 14, 27, 25, 26];

    /// <summary>La fila de la pista analógica del GPIO, o −1 si no es una entrada del ADC.</summary>
    public static int AnalogRow(int gpio) => AnalogGpios.IndexOf((byte)gpio);

    /// <summary>El GPIO existe en el ESP32 (0–39 salvo 20, 24 y 28–31).</summary>
    public static bool Exists(int gpio) => gpio is >= 0 and < Gpios and not (20 or 24 or (>= 28 and <= 31));

    /// <summary>GPIO de la flash (G6–G11): existen, pero no son del montaje.</summary>
    public static bool IsFlash(int gpio) => gpio is >= 6 and <= 11;

    /// <summary>GPIO que cruza la frontera: existe y no es de la flash.</summary>
    public static bool IsBoundary(int gpio) => Exists(gpio) && !IsFlash(gpio);

    /// <summary>Solo entrada (G34–G39): sin pull-up ni pull-down internos.</summary>
    public static bool IsInputOnly(int gpio) => gpio is >= 34 and <= 39;

    /// <summary>Escribe la cabecera 1.0 (los 72 primeros bytes; el resto de los 256, cero).</summary>
    public static void WriteHeader(Span<byte> region)
    {
        var h = region[..0x100];
        h.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(h, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x04..], Major);
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x06..], Minor);
        ReadOnlySpan<uint> fields =
        [
            RegionBytes, 0, OffCtrlW, OffCtrlM, OffCallReq, OffCallRsp, OffStats, OffPins, OffAnalog, AnalogBytes,
            OffW2m, W2mBytes, OffM2w, M2wBytes, AnalogMaxSamples, AnalogPins,
        ];
        for (int i = 0; i < fields.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(h[(0x08 + 4 * i)..], fields[i]);
    }

    /// <summary>La cabecera leída de una región.</summary>
    public readonly record struct Header(uint Magic, ushort Major, ushort Minor, uint RegionBytes, uint OffCtrlW, uint OffCtrlM, uint OffCallReq,
        uint OffCallRsp, uint OffStats, uint OffPins, uint OffAnalog, uint AnalogBytes, uint OffW2m, uint W2mBytes, uint OffM2w, uint M2wBytes,
        uint AnalogMaxSamples, uint AnalogPins);

    public static Header ReadHeader(ReadOnlySpan<byte> region)
    {
        static uint U(ReadOnlySpan<byte> r, int o) => BinaryPrimitives.ReadUInt32LittleEndian(r[o..]);
        return new(U(region, 0), BinaryPrimitives.ReadUInt16LittleEndian(region[4..]), BinaryPrimitives.ReadUInt16LittleEndian(region[6..]), U(region, 0x08),
            U(region, 0x10), U(region, 0x14), U(region, 0x18), U(region, 0x1C), U(region, 0x20), U(region, 0x24), U(region, 0x28), U(region, 0x2C),
            U(region, 0x30), U(region, 0x34), U(region, 0x38), U(region, 0x3C), U(region, 0x40), U(region, 0x44));
    }

    /// <summary>
    /// Las reglas con que el módulo acepta una cabecera (si no, <c>layout-incompatible</c>): magia, mayor igual, menor no más
    /// alto que <paramref name="supportedMinor"/>, secciones dentro de la región y sin solaparse, bloques de 64 B alineados,
    /// anillos potencia de dos de al menos 16 y 64 KiB, 18 filas analógicas que caben. Devuelve la causa o null si vale.
    /// </summary>
    public static string? ValidateHeader(ReadOnlySpan<byte> region, ushort supportedMinor = Minor)
    {
        if (region.Length < 0x100) return "la región no llega a la cabecera";
        var h = ReadHeader(region);
        if (h.Magic != Magic) return $"magia 0x{h.Magic:X8} en lugar de 0x{Magic:X8}";
        if (h.Major != Major) return $"layout {h.Major}.{h.Minor}, se esperaba {Major}.x";
        if (h.Minor > supportedMinor) return $"layout {h.Major}.{h.Minor} más nuevo que {Major}.{supportedMinor}";
        if (h.RegionBytes != region.Length) return $"la cabecera dice {h.RegionBytes} B y la región mide {region.Length}";
        if (h.AnalogPins != AnalogPins) return $"analogPins = {h.AnalogPins}, se esperaban {AnalogPins}";
        if (h.AnalogMaxSamples < 2) return "analogMaxSamples < 2";
        if (h.AnalogBytes < 0x40 + (ulong)AnalogPins * h.AnalogMaxSamples * 4) return "la pista analógica no cabe en analogBytes";
        if (!PowerOfTwo(h.W2mBytes) || h.W2mBytes < 16 * 1024) return "w2mBytes no es potencia de dos de al menos 16 KiB";
        if (!PowerOfTwo(h.M2wBytes) || h.M2wBytes < 64 * 1024) return "m2wBytes no es potencia de dos de al menos 64 KiB";
        ReadOnlySpan<(uint Off, uint Len)> sections =
        [
            (0, 0x100), (h.OffCtrlW, 0x40), (h.OffCtrlM, 0x40), (h.OffCallReq, 0x40), (h.OffCallRsp, 0x40), (h.OffStats, 0x100), (h.OffPins, 0x100),
            (h.OffAnalog, h.AnalogBytes), (h.OffW2m, h.W2mBytes), (h.OffM2w, h.M2wBytes),
        ];
        for (int i = 0; i < sections.Length; i++)
        {
            var (off, len) = sections[i];
            if ((ulong)off + len > h.RegionBytes) return $"la sección {i} se sale de la región";
            if (off % 64 != 0) return $"la sección {i} no está alineada a 64 B";
            for (int j = 0; j < i; j++)
                if (off < (ulong)sections[j].Off + sections[j].Len && sections[j].Off < (ulong)off + len) return $"las secciones {j} y {i} se solapan";
        }
        return null;
    }

    private static bool PowerOfTwo(uint v) => v != 0 && (v & (v - 1)) == 0;
}

/// <summary>Tipos de registro de los anillos (§2.4.6, «Los anillos»).</summary>
public enum RecordKind : ushort
{
    Pad = 0x0000,
    PinLevel = 0x0101,
    UartRx = 0x0102,
    EnLevel = 0x0103,
    NetRx = 0x0104,
    /// <summary>Layout 1.1 (F3): a = 1 parar en t; a = 2 puntos de parada por pin (u64 bajada, u64 subida).</summary>
    Debug = 0x0105,
    /// <summary>Layout 1.2: a = 1 los GPIO con 1-Wire, a = 2 los CS de dispositivos SPI (u64 de máscara y u64 reservado).</summary>
    BusPins = 0x0106,
    PinState = 0x0201,
    Pwm = 0x0202,
    UartTx = 0x0203,
    AdcConv = 0x0204,
    Reset = 0x0205,
    Notice = 0x0206,
    NetTx = 0x0207,
}

/// <summary>Modo eléctrico de un pin en <c>PIN_STATE</c>.</summary>
public enum PinMode { Input = 0, GpioOutput = 1, PeripheralOutput = 2, Analog = 3 }

/// <summary>
/// Todo el estado eléctrico de un pin en un <c>u32</c> (§2.4.6, <c>PIN_STATE</c>): GPIO (0–7), modo (8–9), drenador abierto (10),
/// nivel (11), pull-up (12), pull-down (13), entrada habilitada (14), intensidad 0–3 (16–17) y señal de salida (18–26, 256 = GPIO simple).
/// </summary>
public readonly record struct PinState(uint Raw)
{
    public const int SimpleGpio = 256;

    public int Gpio => (int)(Raw & 0xFF);
    public PinMode Mode => (PinMode)((Raw >> 8) & 3);
    public bool OpenDrain => (Raw & (1u << 10)) != 0;
    public bool Level => (Raw & (1u << 11)) != 0;
    public bool PullUp => (Raw & (1u << 12)) != 0;
    public bool PullDown => (Raw & (1u << 13)) != 0;
    public bool InputEnabled => (Raw & (1u << 14)) != 0;
    public int Drive => (int)((Raw >> 16) & 3);
    public int Signal => (int)((Raw >> 18) & 0x1FF);

    /// <summary>Los bits que deben valer 0 (15 y 27–31) lo valen y el GPIO es del ESP32.</summary>
    public bool IsValid => (Raw & 0xF800_8000u) == 0 && CosimLayout.Exists(Gpio) && Signal <= SimpleGpio;

    public static PinState Create(int gpio, PinMode mode, bool level = false, bool pullUp = false, bool pullDown = false, bool inputEnabled = false,
        int drive = 2, bool openDrain = false, int signal = SimpleGpio)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(gpio);
        // El número va en 8 bits: el ESP32 llega a 39 y el ATmega2560 (placa Mega) a 69.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(gpio, 255);
        ArgumentOutOfRangeException.ThrowIfNegative(drive);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(drive, 3);
        ArgumentOutOfRangeException.ThrowIfNegative(signal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(signal, SimpleGpio);
        uint raw = (uint)gpio | (uint)mode << 8 | (openDrain ? 1u << 10 : 0) | (level ? 1u << 11 : 0) | (pullUp ? 1u << 12 : 0)
            | (pullDown ? 1u << 13 : 0) | (inputEnabled ? 1u << 14 : 0) | (uint)drive << 16 | (uint)signal << 18;
        return new PinState(raw);
    }

    /// <summary>
    /// El pin al arrancar el chip (lo que el mundo supone hasta el primer PIN_STATE): entrada sin buffer, sin pulls salvo los de
    /// los pines de arranque de la hoja del ESP32 (pull-up en G0, G5 y G15; pull-down en G2, G4 y G12), que fijan el modo de arranque.
    /// </summary>
    public static PinState Reset(int gpio) => Create(gpio, PinMode.Input, pullUp: gpio is 0 or 5 or 15, pullDown: gpio is 2 or 4 or 12, drive: 2);
}

/// <summary>Descriptor de PWM (<c>PWM</c> de M2W): periodo, alto y fase en ps, bits de resolución y banderas.</summary>
public readonly record struct PwmDescriptor(int Gpio, int Channel, bool LowSpeed, ulong PeriodPs, ulong HighPs, ulong PhasePs, uint Bits, uint Flags)
{
    public bool Active => (Flags & 1) != 0;
    public bool IdleLevel => (Flags & 2) != 0;
    public bool Inverted => (Flags & 4) != 0;

    /// <summary>Ciclo de trabajo 0..1 en el pin (con la inversión aplicada); el nivel de reposo si está parado.</summary>
    public double Duty
    {
        get
        {
            if (!Active || PeriodPs == 0) return IdleLevel ? 1 : 0;
            double d = Math.Clamp((double)HighPs / PeriodPs, 0, 1);
            return Inverted ? 1 - d : d;
        }
    }
}
