// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Radio;

/// <summary>Una trama de ESP-NOW (Ethernet con la cabecera de <c>esp32_wifi</c>) que le toca al micro, con su instante de llegada (ns del mundo) y su RSSI.</summary>
public readonly record struct McuNetFrame(ulong WorldNs, int RssiDbm, byte[] Frame);

/// <summary>
/// El Wi-Fi de un ESP32 emulado como nodo del concentrador: lo que el módulo manda por su radio (ESP-NOW y su ACK, tramas Ethernet con el
/// canal en el byte 12) entra por <see cref="Transmit"/> y lo que llega para su MAC (o en difusión) espera aquí a que la frontera lo
/// pase al micro. No mira el canal: lo descarta el propio <c>esp32_wifi</c> del módulo, que sabe en cuál está el programa.
/// </summary>
public sealed class McuRadioNode : IRadioNode
{
    /// <summary>ESP32 a 1 Mbps (802.11b): −98 dBm (hoja de datos del ESP32, tabla de RF).</summary>
    public const double Sensitivity = -98;

    /// <summary>Potencia de salida en 802.11b: unos 19,5 dBm (el máximo del ESP32 con la antena de la placa).</summary>
    public const double TxPower = 19.5;

    private readonly RadioHub _hub;
    private readonly byte[] _mac;
    private readonly List<McuNetFrame> _inbox = [];

    public McuRadioNode(RadioHub hub, string reference, string mac)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentException.ThrowIfNullOrEmpty(reference);
        _hub = hub;
        Id = reference;
        _mac = ParseMac(mac);
        hub.Register(this);
    }

    public string Id { get; }

    public RadioTech Tech => RadioTech.EspNow;

    public double SensitivityDbm => Sensitivity;

    public static byte[] ParseMac(string mac)
    {
        var parts = mac.Split(':');
        if (parts.Length != 6) throw new ArgumentException($"MAC inválida «{mac}».", nameof(mac));
        return [.. parts.Select(p => byte.Parse(p, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];
    }

    public bool Wants(RadioPacket packet)
    {
        var d = packet.Data;
        return d.Length >= 14 && (d.AsSpan(0, 6).SequenceEqual(_mac) || d.AsSpan(0, 6).IndexOfAnyExcept((byte)0xFF) < 0);
    }

    public void Receive(in RadioDelivery delivery)
    {
        lock (_inbox) _inbox.Add(new McuNetFrame((ulong)Math.Max(0, Math.Round(delivery.Time * 1e9)), (int)Math.Round(delivery.RssiDbm), delivery.Packet.Data));
    }

    /// <summary>Pasa al concentrador lo que el micro mandó por la radio (<paramref name="startNs"/> es cuando el controlador la entregó a la antena).</summary>
    public void Transmit(ulong startNs, ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 14) return;
        // 802.11b a 1 Mbps: preámbulo largo de 192 µs y la MPDU (cabecera de 24 B, el cuerpo y la FCS); el ACK mide 14 B.
        int mpdu = frame.Length == 14 ? 14 : 28 + frame.Length - 14;
        double airtime = 192e-6 + mpdu * 8e-6;
        _hub.Transmit(Id, RadioTech.EspNow, frame[12] & 0x0F, frame.ToArray(), startNs * 1e-9, airtime, TxPower);
    }

    /// <summary>Las tramas que ya llegaron, en orden de entrega; las quita.</summary>
    public void Take(List<McuNetFrame> into)
    {
        lock (_inbox)
        {
            into.AddRange(_inbox);
            _inbox.Clear();
        }
    }
}
