// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;

namespace Unicomp.Core.Radio;

/// <summary>Las tecnologías que comparten el concentrador: no se oyen entre sí (una trama de ESP-NOW no entra en un nRF24).</summary>
public enum RadioTech { EspNow = 1, Nrf24 = 2 }

/// <summary>
/// Cómo se comporta el aire del montaje (diseno-micros-fisica.md §2.5): pérdida por distancia con el modelo log-distancia, retraso
/// añadido a cada entrega y, para medir, una pérdida fija. <see cref="Seed"/> hace que dos corridas con lo mismo pierdan las mismas
/// tramas.
/// </summary>
public sealed record RadioConfig
{
    /// <summary>Semilla de las pérdidas: cada decisión sale de (semilla, número de transmisión, número de receptor), no del orden de las llamadas.</summary>
    public ulong Seed { get; init; } = 0x5EED_F8;

    /// <summary>Probabilidad de que un receptor pierda una trama (0 a 1) sin mirar la distancia; null, la decide el modelo de canal.</summary>
    public double? FixedLoss { get; init; }

    /// <summary>Segundos que se suman a la llegada de cada trama (propagación, colas y cuanto de la cosimulación no cuentan: es lo configurado).</summary>
    public double LatencySeconds { get; init; }

    /// <summary>Exponente de pérdida del modelo log-distancia: 2 en espacio libre, 3 en interior con obstáculos (el de fábrica).</summary>
    public double PathLossExponent { get; init; } = 3.0;

    /// <summary>Pérdida a 1 m en dB: 20·log10(4π/λ) a 2,44 GHz (espacio libre).</summary>
    public double ReferenceLossDb { get; init; } = 40.2;

    /// <summary>Anchura de la transición de la curva de pérdida en dB: con el margen igual a cero se pierde la mitad.</summary>
    public double TransitionDb { get; init; } = 1.5;

    /// <summary>Distancia mínima en m (dos módulos pegados no tienen pérdida infinita).</summary>
    public double MinDistance { get; init; } = 0.1;
}

/// <summary>Una trama en el aire: quién, con qué tecnología y canal, los bytes (opacos para el concentrador) y cuándo empezó y cuánto dura.</summary>
public sealed record RadioPacket(long Id, string Sender, RadioTech Tech, int Channel, byte[] Data, double Start, double Airtime, double TxPowerDbm)
{
    /// <summary>Instante en que acaba de emitirse (s).</summary>
    public double End => Start + Airtime;
}

/// <summary>Lo que recibe un nodo: la trama, el instante de llegada (s, el configurado: fin de la trama + latencia) y el RSSI.</summary>
public readonly record struct RadioDelivery(RadioPacket Packet, double Time, double RssiDbm);

/// <summary>Quien oye la radio: un ESP32 emulado (por la frontera) o un módulo nRF24.</summary>
public interface IRadioNode
{
    /// <summary>Identificador único en el concentrador (la referencia de la pieza: M1, E2).</summary>
    string Id { get; }

    RadioTech Tech { get; }

    /// <summary>Potencia mínima que oye (dBm): con menos, la trama se pierde.</summary>
    double SensitivityDbm { get; }

    /// <summary>Lo primero que se mira: ¿le interesa esta trama? (dirección, canal). Las que no, no gastan una decisión de pérdida.</summary>
    bool Wants(RadioPacket packet);

    void Receive(in RadioDelivery delivery);
}

/// <summary>Contadores del aire, por tecnología.</summary>
public sealed record RadioStats(long Transmissions, long Offered, long Lost, long Delivered, double LagSum, double LagMin, double LagMax)
{
    public static readonly RadioStats Empty = new(0, 0, 0, 0, 0, double.PositiveInfinity, double.NegativeInfinity);

    /// <summary>Fracción de tramas ofrecidas que se perdieron.</summary>
    public double LossRate => Offered == 0 ? 0 : (double)Lost / Offered;

    /// <summary>
    /// Retraso medio (s) con que el concentrador entregó cada trama respecto a su hora nominal (fin de la trama más la latencia configurada): lo que
    /// tardó el mundo en llegar a ella. No es la latencia configurada (esa es la hora nominal misma); es lo que se mide al entregar.
    /// </summary>
    public double MeanLag => Delivered == 0 ? 0 : LagSum / Delivered;
}

/// <summary>
/// El concentrador de radio de un montaje (§2.5): todos los nodos oyen a todos con el modelo de canal y en tiempo virtual. Una trama
/// con <see cref="RadioPacket.Start"/> s y duración <see cref="RadioPacket.Airtime"/> llega a cada receptor que la quiere en
/// <c>fin + latencia</c>, salvo que la pierda: la pérdida sale de la distancia entre las piezas (RSSI contra su sensibilidad) o de
/// <see cref="RadioConfig.FixedLoss"/>. Lo entrega <see cref="Advance"/>, que llama la simulación tras cada paso del MNA.
/// El orden es determinista: entregas por (instante, número de transmisión) y decisiones de pérdida por hash de la semilla.
/// </summary>
public sealed class RadioHub
{
    private readonly Lock _gate = new();
    private readonly List<IRadioNode> _nodes = [];
    private readonly Dictionary<string, Vector3> _positions = new(StringComparer.Ordinal);
    private readonly PriorityQueue<(IRadioNode Node, RadioDelivery Delivery), (double Time, long Seq)> _pending = new();
    private readonly Dictionary<RadioTech, RadioStats> _stats = [];
    private readonly List<RadioEvent> _events = [];
    private long _packets, _seq;

    /// <summary>Cuántos eventos guarda <see cref="Events"/> (los últimos).</summary>
    public const int MaxEvents = 16384;

    public RadioConfig Config { get; set; } = new();

    /// <summary>Pérdida extra en dB entre dos piezas (paredes: fija por material, <em>simplificación declarada</em>); null, ninguna.</summary>
    public Func<string, string, double>? ExtraLossDb { get; set; }

    /// <summary>Con true, <see cref="Events"/> apunta cada decisión (para medir y para el inspector).</summary>
    public bool Record { get; set; }

    public void Register(IRadioNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        lock (_gate)
        {
            if (_nodes.Any(n => n.Id == node.Id)) throw new InvalidOperationException($"Ya hay un nodo de radio «{node.Id}».");
            _nodes.Add(node);
        }
    }

    public void SetPosition(string id, Vector3 meters)
    {
        lock (_gate) _positions[id] = meters;
    }

    public Vector3 Position(string id)
    {
        lock (_gate) return _positions.GetValueOrDefault(id);
    }

    public RadioStats Stats(RadioTech tech)
    {
        lock (_gate) return _stats.GetValueOrDefault(tech, RadioStats.Empty);
    }

    /// <summary>Lo apuntado con <see cref="Record"/>, en orden.</summary>
    public IReadOnlyList<RadioEvent> Events
    {
        get
        {
            lock (_gate) return [.. _events];
        }
    }

    /// <summary>RSSI (dBm) que oye <paramref name="to"/> de <paramref name="from"/> con una potencia de salida de <paramref name="txDbm"/>.</summary>
    public double Rssi(string from, string to, double txDbm)
    {
        lock (_gate) return RssiLocked(from, to, txDbm);
    }

    private double RssiLocked(string from, string to, double txDbm)
    {
        double d = Math.Max(Config.MinDistance, Vector3.Distance(_positions.GetValueOrDefault(from), _positions.GetValueOrDefault(to)));
        double loss = Config.ReferenceLossDb + 10 * Config.PathLossExponent * Math.Log10(d) + (ExtraLossDb?.Invoke(from, to) ?? 0);
        return txDbm - loss;
    }

    /// <summary>Probabilidad de perder una trama que llega con <paramref name="rssiDbm"/> a un receptor de sensibilidad <paramref name="sensitivityDbm"/>.</summary>
    public double LossProbability(double rssiDbm, double sensitivityDbm) =>
        Config.FixedLoss is double fixedLoss ? Math.Clamp(fixedLoss, 0, 1) : 1 / (1 + Math.Exp((rssiDbm - sensitivityDbm) / Config.TransitionDb));

    /// <summary>
    /// Pone una trama en el aire. Cada receptor que la quiere decide si la pierde y, si no, la recibe en <c>fin + latencia</c> (nunca
    /// antes de <see cref="Advance"/>: si ya pasó, en la próxima llamada). Devuelve el número de transmisión.
    /// </summary>
    public long Transmit(string sender, RadioTech tech, int channel, byte[] data, double start, double airtime, double txPowerDbm)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            var packet = new RadioPacket(++_packets, sender, tech, channel, data, start, airtime, txPowerDbm);
            var s = _stats.GetValueOrDefault(tech, RadioStats.Empty);
            _stats[tech] = s with { Transmissions = s.Transmissions + 1 };
            for (int i = 0; i < _nodes.Count; i++)
            {
                var node = _nodes[i];
                if (node.Tech != tech || node.Id == sender || !node.Wants(packet)) continue;
                double rssi = RssiLocked(sender, node.Id, txPowerDbm);
                bool lost = Uniform(packet.Id, node.Id) < LossProbability(rssi, node.SensitivityDbm);
                s = _stats[tech];
                if (lost)
                {
                    _stats[tech] = s with { Offered = s.Offered + 1, Lost = s.Lost + 1 };
                    Note(new RadioEvent(packet.Id, sender, node.Id, tech, packet.Start, double.NaN, rssi, true, data.Length));
                    continue;
                }
                double at = packet.End + Config.LatencySeconds;
                _pending.Enqueue((node, new RadioDelivery(packet, at, rssi)), (at, _seq++));
                _stats[tech] = s with { Offered = s.Offered + 1 };
            }
            return packet.Id;
        }
    }

    /// <summary>Entrega a sus nodos lo que llega hasta <paramref name="now"/> (s).</summary>
    public void Advance(double now)
    {
        while (DeliverNext(now)) { }
    }

    /// <summary>Instante de la próxima entrega; null si no hay ninguna pendiente.</summary>
    public double? NextDelivery
    {
        get
        {
            lock (_gate) return _pending.TryPeek(out _, out var at) ? at.Time : null;
        }
    }

    /// <summary>Entrega la próxima trama si llega hasta <paramref name="now"/> (s); false si no queda ninguna. El banco de dispositivos la mezcla con sus avisos en orden de tiempo.</summary>
    public bool DeliverNext(double now)
    {
        {
            (IRadioNode Node, RadioDelivery Delivery) item;
            lock (_gate)
            {
                if (!_pending.TryPeek(out item, out var at) || at.Time > now) return false;
                _pending.Dequeue();
                var s = _stats[item.Node.Tech];
                double lag = Math.Max(0, now - item.Delivery.Time);
                _stats[item.Node.Tech] = s with
                {
                    Delivered = s.Delivered + 1, LagSum = s.LagSum + lag,
                    LagMin = Math.Min(s.LagMin, lag), LagMax = Math.Max(s.LagMax, lag),
                };
                Note(new RadioEvent(item.Delivery.Packet.Id, item.Delivery.Packet.Sender, item.Node.Id, item.Node.Tech, item.Delivery.Packet.Start, item.Delivery.Time, item.Delivery.RssiDbm, false, item.Delivery.Packet.Data.Length));
            }
            // Sin el candado: el nodo puede contestar con otra trama (el ACK).
            item.Node.Receive(item.Delivery);
            return true;
        }
    }

    private void Note(RadioEvent e)
    {
        if (!Record) return;
        if (_events.Count == MaxEvents) _events.RemoveAt(0);
        _events.Add(e);
    }

    /// <summary>Un número en [0, 1) que solo depende de la semilla, la transmisión y el id del receptor.</summary>
    private double Uniform(long packet, string receiver)
    {
        ulong id = 14695981039346656037UL;   // FNV-1a del id del nodo: no cambia si se añaden o reordenan otros nodos
        foreach (char c in receiver) id = (id ^ c) * 1099511628211UL;
        ulong z = Config.Seed + (ulong)packet * 0x9E3779B97F4A7C15UL + id * 0xD1B54A32D192ED03UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }
}

/// <summary>Una decisión del concentrador: la trama <paramref name="Packet"/> de <paramref name="From"/> a <paramref name="To"/>, perdida o llegada en <paramref name="Arrival"/> (s).</summary>
public readonly record struct RadioEvent(long Packet, string From, string To, RadioTech Tech, double Start, double Arrival, double RssiDbm, bool Lost, int Bytes);
