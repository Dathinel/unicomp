// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Cosim;

/// <summary>Por qué un micro dejó de correr: el montaje lo enseña en rojo (§2.4.6, «Vigilancia»).</summary>
public enum McuFaultKind
{
    /// <summary>El proceso del micro terminó solo o lo mataron.</summary>
    Closed,
    /// <summary>Mandó datos que no cumplen el protocolo.</summary>
    InvalidData,
    /// <summary>Sin latido en el plazo con la corrida suelta.</summary>
    Hung,
    /// <summary>El propio micro dijo <c>state</c> = 5.</summary>
    Error,
    /// <summary>No se pudo abrir (falta el módulo, la imagen no vale, QEMU no arrancó).</summary>
    StartFailed,
}

/// <summary>El fallo con el texto que lee el alumno («El micro U1 se cerró (código 3)») y, si la hay, la cola de su salida de errores.</summary>
public sealed record McuFault(McuFaultKind Kind, string Message, string? Detail = null)
{
    /// <summary>El micro del montaje (U1); lo pone el coordinador.</summary>
    public string? Reference { get; init; }
}

/// <summary>
/// Quien abre los micros de un montaje (la App, con el módulo de cada familia): dice cuáles se emulan y abre cada uno ya en la
/// barrera 0. Un micro que no se pudo abrir vuelve igual, con <see cref="IMcuEngine.Fault"/> puesto (<see cref="McuFaultKind.StartFailed"/>).
/// </summary>
public interface IMcuHost
{
    /// <summary>Los micros del montaje que se emulan (los que tienen firmware); los demás siguen inertes.</summary>
    IReadOnlySet<string> Emulated(Circuit.Circuit circuit, Catalog.ComponentCatalog catalog);

    IMcuEngine Open(string reference, Catalog.ComponentDefinition board);
}

/// <summary>Cómo terminó una corrida: instante alcanzado (ns del micro) y si fue por M2W lleno (corte anticipado).</summary>
public readonly record struct McuRunEnd(ulong ReachedNs, bool CutEarly);

/// <summary>Un micro parado por el depurador: su instante (ns del micro) y el mismo en ns del mundo.</summary>
public readonly record struct McuHalt(string Reference, ulong MicroNs, ulong WorldNs);

/// <summary>Contadores del micro tras la última corrida (de <c>STATS</c>).</summary>
public readonly record struct McuCounters(ulong Instructions, ulong Runs, ulong Calls, ulong AdcConversions, ulong IdleVirtualNs, ulong WaitWallNs);

/// <summary>Una llamada síncrona del micro (I²C), en ns del micro: el mundo la atiende en el acto y devuelve <c>value</c>.</summary>
public interface IMcuCallHandler
{
    /// <returns>(status, value): status 0 atendida, 1 tipo desconocido.</returns>
    (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b);
}

/// <summary>Las salidas de una corrida, en ns del micro y en el orden del anillo.</summary>
public interface IMcuOutputSink
{
    void OnPinState(ulong t, PinState state);

    void OnPwm(ulong t, in PwmDescriptor pwm);

    void OnUartTx(ulong t, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes);

    void OnAdcConversion(ulong t, int row, int atten, int count, int microvolts);

    void OnReset(ulong t, int reason);

    void OnNotice(ulong t, int code, string text);

    /// <summary>Un tipo de registro que este lado no conoce (con tamaño válido): se salta y se avisa una vez.</summary>
    void OnUnknown(ulong t, ushort kind);

    /// <summary>Una trama de radio (ESP-NOW o su ACK, Ethernet con la cabecera de <c>esp32_wifi</c>) que el micro manda al aire (layout 1.3).</summary>
    void OnNetTx(ulong t, ReadOnlySpan<byte> frame) { }
}

/// <summary>
/// Un micro que corre por corridas contra el mundo (§2.4.2). Lo implementa <see cref="SharedMemoryMcu"/> (un proceso con la
/// región compartida: el ESP32 por QEMU, y el micro falso de las pruebas) y, desde F9, los núcleos propios en proceso. Fase W: el
/// mundo deja las entradas con sello en [<see cref="ReachedNs"/>, objetivo) y la pista analógica, y suelta la corrida con
/// <see cref="Release"/>. Fase M: <see cref="Await"/> atiende las llamadas hasta que el micro llega; después <see cref="ReadOutputs"/>.
/// Ningún método lanza por un fallo del micro: queda en <see cref="Fault"/> y el micro no vuelve a correr.
/// </summary>
public interface IMcuEngine : IDisposable
{
    /// <summary>Referencia del micro en el montaje (U1).</summary>
    string Reference { get; }

    /// <summary>Resolución de la parada en ns (2^shift): objetivos y sellos van alineados a ella.</summary>
    uint GranularityNs { get; }

    /// <summary>Donde quedó el micro (<c>T_m0</c> de la próxima corrida).</summary>
    ulong ReachedNs { get; }

    /// <summary>Corridas terminadas (k).</summary>
    ulong DoneRuns { get; }

    McuFault? Fault { get; }

    McuCounters Counters { get; }

    /// <summary>ns virtuales con las CPU dormidas hasta la última corrida (de <c>STATS.idleVirtualNs</c>).</summary>
    ulong IdleVirtualNs { get; }

    /// <summary>Caben más entradas: hay sitio en W2M para <paramref name="records"/> registros cortos más un registro máximo.</summary>
    bool HasRoom(int records);

    bool PostPinLevel(ulong t, int gpio, bool level);

    bool PostEnLevel(ulong t, bool level);

    /// <summary>RESET/EN con su causa eléctrica; los motores sin registro de causas usan solo el nivel.</summary>
    bool PostResetLevel(ulong t, bool level, bool brownout) => PostEnLevel(t, level);

    bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes);

    /// <summary>La pista analógica: <paramref name="count"/> muestras por fila desde <paramref name="t0Ns"/> cada <paramref name="dtNs"/>,
    /// en µV y por filas (<c>[18][count]</c>, <see cref="int.MinValue"/> = al aire).</summary>
    void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts);

    void Release(ulong targetNs, CosimLayout.WorldBits flags);

    /// <summary>Espera la corrida soltada atendiendo las llamadas; null si el micro falló (ver <see cref="Fault"/>).</summary>
    McuRunEnd? Await(IMcuCallHandler calls);

    /// <summary>Consume las salidas publicadas; false si traían datos inválidos (el micro queda en <see cref="Fault"/>).</summary>
    bool ReadOutputs(IMcuOutputSink sink);

    /// <summary>Tiempo de pared de la última fase M sin las llamadas (para «quién limita», §2.4.5).</summary>
    TimeSpan LastRunWall { get; }

    /// <summary>
    /// Espera a que el micro esté en la barrera 0 (o a que falle al abrirse); true si arrancó. La simulación la llama sin su candado
    /// antes de usarlo, así que abrir un proceso no congela la interfaz. Un micro en proceso ya está listo.
    /// </summary>
    bool WaitReady() => Fault is null;

    /// <summary>Habla el registro <c>DEBUG</c> y dice cuándo lo para el depurador (layout 1.1, F3).</summary>
    bool SupportsDebug => false;

    /// <summary>
    /// Parado por el depurador (<c>state</c> = 3): <see cref="Await"/> devuelve null sin <see cref="Fault"/> y el mundo espera
    /// congelado hasta que siga (§2.4.6, «Pausa» y «Depurador»).
    /// </summary>
    bool Halted => false;

    /// <summary>El instante (ns del micro) en que paró el depurador; vale con <see cref="Halted"/>.</summary>
    ulong HaltedNs => 0;

    /// <summary>Parar el micro en <paramref name="t"/> (un punto de parada por pin de entrada, en el instante del flanco).</summary>
    bool PostDebugBreak(ulong t) => false;

    /// <summary>Los puntos de parada por pin desde <paramref name="t"/>: un bit por GPIO para la bajada y otro para la subida.</summary>
    bool PostPinBreaks(ulong t, ulong fall, ulong rise) => false;

    /// <summary>Lo mismo con 128 bits por flanco (la placa Mega llega al número 69); el ESP32 se queda con los 64 de abajo.</summary>
    bool PostPinBreaksWide(ulong t, UInt128 fall, UInt128 rise) => PostPinBreaks(t, (ulong)fall, (ulong)rise);

    /// <summary>Habla <c>BUS_PINS</c> y atiende el 1-Wire y el SPI por llamadas (layout 1.2).</summary>
    bool SupportsBusCalls => false;

    /// <summary>Los pines de bus desde <paramref name="t"/>: <paramref name="kind"/> es <see cref="CosimRecords.BusOneWire"/> o <see cref="CosimRecords.BusSpiCs"/>.</summary>
    bool PostBusPins(ulong t, uint kind, ulong mask) => false;

    /// <summary>Lo mismo con 128 bits (los pines de la Mega por encima de 63); el ESP32 se queda con los 64 de abajo.</summary>
    bool PostBusPinsWide(ulong t, uint kind, UInt128 mask) => PostBusPins(t, kind, (ulong)mask);

    /// <summary>El micro como esclavo I²C de otro micro del montaje (la TWI del AVR); null si no lo hace.</summary>
    II2cTarget? I2cTarget => null;

    /// <summary>El maestro puede suspender una llamada I²C mientras el esclavo mantiene SCL bajo.</summary>
    bool SupportsI2cStretch => false;

    /// <summary>El micro como esclavo SPI de otro micro del montaje (o de otro SPI suyo); null si no lo hace.</summary>
    ISpiTarget? SpiTarget => null;

    /// <summary>Sus esclavos I²C, uno por controlador (el RP2040 tiene dos, cada uno en sus pines).</summary>
    IReadOnlyList<II2cTarget> I2cTargets => I2cTarget is { } t ? [t] : [];

    /// <summary>Sus esclavos SPI, uno por controlador.</summary>
    IReadOnlyList<ISpiTarget> SpiTargets => SpiTarget is { } t ? [t] : [];

    /// <summary>Habla <c>NET_RX</c> y <c>NET_TX</c> (layout 1.3): el Wi-Fi del micro oye y habla por el concentrador de radio del montaje.</summary>
    bool SupportsNet => false;

    /// <summary>La MAC del Wi-Fi del micro (la de su eFuse), con la que el concentrador reparte las tramas; null si no la dice.</summary>
    string? Mac => null;

    /// <summary>Una trama de radio que le llega al micro en <paramref name="t"/>, con su RSSI en dBm.</summary>
    bool PostNetRx(ulong t, int rssiDbm, ReadOnlySpan<byte> frame) => false;

    /// <summary>Cabe en W2M una trama de radio de <paramref name="frameBytes"/> bytes (puede ocupar hasta ~1,5 KB, más que lo que reserva <see cref="HasRoom"/> para los pines): si no, espera al paso siguiente.</summary>
    bool HasNetRoom(int frameBytes) => true;
}

/// <summary>
/// El proceso que hay detrás de una región: su salida se ve en <see cref="Exited"/> (que la barrera espera junto al evento del
/// mundo) y se mata con <see cref="Kill"/>. En la App es el <c>ModuleProcess</c> del módulo; en las pruebas, el hilo del micro falso.
/// </summary>
public interface IMcuProcess
{
    WaitHandle Exited { get; }

    /// <summary>El código de salida, una vez terminado.</summary>
    int? ExitCode { get; }

    /// <summary>La cola de su salida de errores (para el detalle del fallo).</summary>
    string ErrorTail { get; }

    void Kill();
}
