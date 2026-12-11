// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Radio;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Devices;

/// <summary>Cómo está escrito un modelo (diseno-micros-fisica.md §4.3): propio en C#, descriptor JSON o WebAssembly aislado.</summary>
public enum DeviceLevel { CSharp = 1, Descriptor = 2, Wasm = 3 }

/// <summary>Papel de un pin del dispositivo: dice qué cara lo atiende.</summary>
public enum DevicePinRole { Power, Ground, Input, Output, I2cSda, I2cScl, SpiMosi, SpiMiso, SpiSck, SpiCs, UartRx, UartTx, OneWire, Pwm }

/// <summary>Un pin del modelo y el pin de la pieza del catálogo donde cae (<paramref name="Part"/>; si es null, el mismo nombre).</summary>
public sealed record DevicePin(string Name, DevicePinRole Role, string? Part = null)
{
    public string PartPin => Part ?? Name;
}

/// <summary>Lo que el modelo dice de sí: id, versión, nivel, pines, alimentación, dirección I²C y holgura de lazo rápido (§2.4.4).</summary>
public sealed record DeviceInfo(string Id, string Name, int Version, DeviceLevel Level, IReadOnlyList<DevicePin> Pins)
{
    public DeviceSupply? Supply { get; init; }

    /// <summary>Dirección de 7 bits en el bus I²C; null si no cuelga de uno.</summary>
    public int? I2cAddress { get; init; }

    /// <summary>Retraso extra que tolera la biblioteca real entre la salida del micro y la respuesta (µs); null sin lazo rápido.</summary>
    public double? SlackMicros { get; init; }

    /// <summary>De dónde salen los registros y las leyes (hoja de datos y apartado).</summary>
    public string? Source { get; init; }

    /// <summary>Las magnitudes físicas que mide, con su rango (la pestaña pone un deslizador por cada una).</summary>
    public IReadOnlyList<DeviceQuantity> Quantities { get; init; } = [];

    public DevicePin? Pin(DevicePinRole role) => Pins.FirstOrDefault(p => p.Role == role);
}

/// <summary>Un flanco que el dispositivo ve en una de sus entradas, con el instante del mundo (s).</summary>
public readonly record struct PinEvent(string Pin, bool Level, double Time);

/// <summary>Qué pasa en el bus I²C: inicio (o inicio repetido) hacia el dispositivo, byte escrito, byte pedido o fin.</summary>
public enum I2cEventKind { Start, Write, Read, Stop }

/// <summary>Un evento de una transacción I²C (§2.4.6, llamadas síncronas): llega byte a byte, como lo entrega lcgamboa.</summary>
public readonly record struct I2cTransaction(I2cEventKind Kind, bool ReadMode, byte Data, double Time);

/// <summary>Respuesta a un evento I²C: ACK o NACK y el byte leído (en <see cref="I2cEventKind.Read"/>).</summary>
public readonly record struct I2cResponse(bool Ack, byte Data = 0xFF)
{
    public static I2cResponse Acked => new(true);
    public static I2cResponse Nack => new(false);
}

/// <summary>
/// Una franja de 1-Wire: reinicio, escritura de un bit o lectura de un bit. Con el micro emulado (layout 1.2) llegan por llamadas
/// en el instante exacto: <see cref="OneWireSlotKind.Read"/> cuando el maestro baja la línea (cualquier franja; si el dispositivo
/// tiene un bit que mandar, contesta bajándola), y al soltarla <see cref="OneWireSlotKind.Reset"/> (bajo ≥ 300 µs; contesta con la
/// presencia) o <see cref="OneWireSlotKind.Write"/> con el bit (bajo menos de 30 µs es un 1; si contestó la franja como lectura, la ignora).
/// </summary>
public enum OneWireSlotKind { Reset, Write, Read }

public readonly record struct OneWireSlot(OneWireSlotKind Kind, bool Bit, double Time);

/// <summary>Presencia tras el reinicio o bit leído; <paramref name="Pull"/> baja la línea.</summary>
public readonly record struct OneWireResponse(bool Pull);

/// <summary>Contexto de la cara eléctrica: el nodo del MNA de cada pin de la pieza, la pieza y su instancia.</summary>
public sealed record ElementContext(Func<string, int> Node, ComponentDefinition Definition, ComponentInstance Instance);

/// <summary>
/// Lo que un actuador o sensor ve del mundo físico (§5). La física la pone F5; aquí solo el contrato: magnitudes con nombre
/// del cuerpo al que va pegado (<c>distance</c>, <c>angle</c>, <c>acceleration.x</c>) y salidas con nombre hacia él (<c>torque</c>).
/// </summary>
public interface IPhysicsContext
{
    /// <summary>Instante del mundo (s, el reloj del MNA) en que empieza el paso de física que acaba de darse.</summary>
    double Time { get; }

    bool TryRead(string quantity, out double value);

    void Apply(string output, double value);

    /// <summary>Los cambios de una señal dentro del paso (<c>slot</c> del disco de encoder), con su instante en el reloj de <see cref="Time"/>.</summary>
    IReadOnlyList<(double Time, bool Level)> Edges(string signal) => [];
}

/// <summary>Las magnitudes de la física van en el SI; un dispositivo las quiere en la unidad de su magnitud (g, °/s, cm).</summary>
public static class PhysicsUnits
{
    public static double To(string unit, double si) => unit switch
    {
        "g" => si / 9.80665,
        "°/s" or "°" => si * 180 / Math.PI,
        "cm" => si * 100,
        "mm" => si * 1000,
        _ => si,
    };
}

/// <summary>Imagen de un framebuffer (SSD1306, LCD) en RGBA de 8 bits por canal.</summary>
public sealed record DeviceFramebuffer(int Width, int Height, byte[] Rgba);

/// <summary>
/// Lo que el 3D pinta del dispositivo: valores con nombre, texto de pantalla y píxeles. <c>angle</c> (grados) gira la parte móvil de
/// su pieza (el cuerno del servo, el eje del motor); <c>angle@PIN</c>, la de la pieza conectada a ese pin (el driver mueve el
/// motor que cuelga de su salida); <c>on</c> (0..1), el brillo de su indicador (el zumbador).
/// </summary>
public sealed record DeviceVisual(IReadOnlyDictionary<string, double> Values, string? Text = null, DeviceFramebuffer? Framebuffer = null)
{
    public static readonly DeviceVisual None = new(new Dictionary<string, double>());
}

/// <summary>Estado guardable del modelo (pestaña, deshacer): valores con nombre y memoria cruda.</summary>
public sealed record DeviceState(IReadOnlyDictionary<string, double> Values, byte[]? Memory = null);

/// <summary>Un campo de bits de un registro (<c>7:4</c>), para la tabla de la pestaña Comportamiento.</summary>
public sealed record RegisterField(string Name, int High, int Low);

/// <summary>Una fila del mapa de registros tal como está ahora: dirección, nombre, ancho, acceso, valor y campos.</summary>
public sealed record RegisterView(int Address, string Name, int Bytes, string Access, ulong Value, IReadOnlyList<RegisterField> Fields)
{
    /// <summary>El firmware escribió aquí en su última escritura.</summary>
    public bool LastWritten { get; init; }
}

/// <summary>
/// Modelo de dispositivo v1 (diseno-micros-fisica.md §4.2): cuatro caras, todas opcionales salvo la identidad. Lo llama el
/// banco de dispositivos de la simulación (<see cref="DeviceBank"/>) siempre en el mismo orden, desde un solo hilo.
/// </summary>
public interface IDeviceModel
{
    /// <summary>Versión de esta interfaz; un modelo de otra versión no se carga.</summary>
    public const int InterfaceVersion = 1;

    DeviceInfo Info { get; }

    /// <summary>Tiempo, agenda, parámetros, semilla, magnitudes, pines de salida y registro.</summary>
    void Attach(IDeviceHost host);

    /// <summary>Cara eléctrica: lo que estampa en el MNA (consumo, salidas); null si no tiene.</summary>
    Element? Electrical(ElementContext ctx) => null;

    void OnPin(PinEvent e) { }

    void OnPwm(string pin, PwmDescriptor d) { }

    I2cResponse OnI2c(I2cTransaction t) => I2cResponse.Nack;

    /// <summary>La dirección I²C de ahora (un pin de dirección la cambia); por omisión, la de <see cref="DeviceInfo.I2cAddress"/>.</summary>
    int? CurrentAddress => Info.I2cAddress;

    byte OnSpi(byte mosi, double time) => 0xFF;

    void OnUart(ReadOnlySpan<byte> bytes, double time) { }

    OneWireResponse OnOneWire(OneWireSlot s) => default;

    /// <summary>Un aviso agendado con <see cref="IDeviceHost.Schedule"/> que llegó a su hora.</summary>
    void OnTimer(int tag, double time) { }

    void Physics(IPhysicsContext ctx, double dt) { }

    /// <summary>La física se descolgó (se quitó su reloj o la escena): el modelo deja lo que tomó de ella y vuelve a su modo autónomo.</summary>
    void PhysicsDetached() { }

    DeviceVisual Visual => DeviceVisual.None;

    /// <summary>El mapa de registros vivo para la pestaña Comportamiento (vacío si no tiene).</summary>
    IReadOnlyList<RegisterView> Registers => [];

    DeviceState Snapshot() => new(new Dictionary<string, double>());

    void Restore(DeviceState s) { }

    /// <summary>Por qué el modelo dejó de funcionar (sin combustible, trampa del Wasm); null si va bien.</summary>
    string? Fault => null;
}

/// <summary>Un modelo que habla por el concentrador de radio (el nRF24): el banco lo registra con la referencia de su pieza.</summary>
public interface IRadioDevice
{
    RadioTech Tech { get; }

    /// <summary>Potencia mínima que oye (dBm).</summary>
    double SensitivityDbm { get; }

    /// <summary>¿Le interesa esta trama? (canal, dirección, si está escuchando).</summary>
    bool Wants(RadioPacket packet);

    /// <summary>Llega una trama (fin de la trama + latencia, en s del mundo).</summary>
    void OnRadio(in RadioDelivery delivery);
}

/// <summary>Lo que el banco le da a cada modelo.</summary>
public interface IDeviceHost
{
    /// <summary>El concentrador de radio del montaje; null en un anfitrión que no lo tiene.</summary>
    RadioHub? Radio => null;

    /// <summary>La pieza del montaje (U3).</summary>
    string Component { get; }

    /// <summary>Instante del mundo (s) de la llamada en curso.</summary>
    double Time { get; }

    /// <summary>Semilla determinista del dispositivo (la misma en cada corrida del mismo montaje).</summary>
    ulong Seed { get; }

    /// <summary>Parámetro de la pieza (<c>electrico.json</c>) o el valor por omisión.</summary>
    double Param(string name, double fallback);

    /// <summary>Magnitudes físicas de la pieza, compartidas por sus chips (la temperatura del módulo la ven el AHT20 y el BMP280).</summary>
    IDictionary<string, double> Quantities { get; }

    /// <summary>Pide <see cref="IDeviceModel.OnTimer"/> en el instante <paramref name="time"/> (s).</summary>
    void Schedule(double time, int tag);

    /// <summary>Pone una salida del dispositivo (pin de papel <see cref="DevicePinRole.Output"/>) a nivel alto, bajo o alta impedancia.</summary>
    void SetPin(string pin, bool? level);

    /// <summary>
    /// Saca un PWM por una salida (el PCA9685 hacia un servo): en el MNA, su valor medio; a los modelos del mismo nodo les llega
    /// por <see cref="IDeviceModel.OnPwm"/> con el periodo y el ancho exactos. Null lo para (salida baja).
    /// </summary>
    void SetPwm(string pin, PwmDescriptor? pwm) => throw new NotSupportedException("Este anfitrión no saca PWM.");

    /// <summary>Apunta una línea en el registro de transacciones del dispositivo.</summary>
    void Log(string bus, string text);

    /// <summary>Manda bytes por el TX de una UART del dispositivo (pin de papel <see cref="DevicePinRole.UartTx"/>): los recibe el micro cuya RX lee esa red.</summary>
    void SendUart(string pin, ReadOnlySpan<byte> bytes) => throw new NotSupportedException("Este anfitrión no manda por UART.");
}
