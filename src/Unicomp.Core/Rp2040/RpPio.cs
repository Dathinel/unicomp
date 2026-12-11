// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Un bloque PIO (capítulo 3 de la hoja): 32 instrucciones compartidas, cuatro máquinas de estado con su divisor de reloj (16.8),
/// X, Y, ISR y OSR con sus contadores, FIFO de 4 (u 8 unidas), autopush y autopull con umbral, side-set (opcional y a PINDIRS), retardo,
/// la vuelta de WRAP_TOP a WRAP_BOTTOM, JMP_PIN, STATUS, las nueve instrucciones (JMP, WAIT, IN, OUT, PUSH, PULL, MOV, IRQ, SET), la
/// ejecución forzada por INSTR, OUT EXEC y MOV EXEC, las 8 banderas de IRQ con IRQ0/IRQ1 y sus salidas a los pines (último que
/// escribe). Cada máquina va por eventos a su reloj; parada en una espera duerme hasta lo que la despierte, y un JMP X-- o Y-- a sí
/// mismo se salta de una vez (el valor intermedio de X se calcula si alguien lo mira).
/// </summary>
public sealed class RpPio : RpPeripheral
{
    private readonly int _index;
    private readonly ushort[] _mem = new ushort[32];
    private readonly Machine[] _sm = new Machine[4];
    private uint _ctrl, _fdebug, _irq, _inputSyncBypass, _padOut, _padOe;
    private readonly uint[] _inte = new uint[2], _intf = new uint[2];

    public RpPio(Rp2040Chip chip, int index) : base(chip)
    {
        _index = index;
        for (int i = 0; i < 4; i++) _sm[i] = new Machine(this, i);
    }

    /// <summary>Instrucciones ejecutadas por las máquinas (para medir).</summary>
    public ulong Steps { get; private set; }

    public override void Reset()
    {
        Array.Clear(_mem);
        (_ctrl, _fdebug, _irq, _inputSyncBypass, _padOut, _padOe) = (0, 0, 0, 0, 0, 0);
        Array.Fill(_outAt, ulong.MaxValue);
        Array.Fill(_oeAt, ulong.MaxValue);
        Array.Clear(_inte);
        Array.Clear(_intf);
        foreach (var m in _sm) m.Reset();
        Irqs();
        Chip.Gpio.Refresh();
    }

    private int Func => _index == 0 ? RpGpio.FuncPio0 : RpGpio.FuncPio1;

    /// <summary>DREQ de envío: la FIFO TX de la máquina tiene sitio.</summary>
    public bool TxReady(int sm) => _sm[sm].TxCount < _sm[sm].TxDepth;

    /// <summary>DREQ de recepción: la FIFO RX de la máquina tiene datos.</summary>
    public bool RxReady(int sm) => _sm[sm].RxCount > 0;

    public RpPinDrive PinDrive(int pin) => new((_padOut >> pin & 1) != 0, (_padOe >> pin & 1) != 0);

    private uint Pins => Chip.Gpio.InputLevels;

    /// <summary>Cambió lo que saca el bloque en <paramref name="changed"/>: se recalculan solo esos pines, si son suyos.</summary>
    private void PadsChanged(uint changed)
    {
        uint mine = 0;
        for (uint m = changed & ((1u << RpGpio.Pins) - 1); m != 0; m &= m - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(m);
            if (Chip.Gpio.Function(pin) == Func) mine |= 1u << pin;
        }
        if (mine != 0) Chip.Gpio.Refresh(mine);
    }

    /// <summary>DORMANT: las máquinas se paran con clk_sys y siguen al despertar.</summary>
    internal void Freeze(bool on)
    {
        foreach (var m in _sm) m.Freeze(on);
    }

    /// <summary>Cambiaron los niveles de los GPIO: las máquinas que esperan un pin miran otra vez.</summary>
    public void InputsChanged()
    {
        foreach (var m in _sm) m.Poke(Machine.WakePins);
    }

    private void Wake(int reason)
    {
        foreach (var m in _sm) m.Poke(reason);
    }

    // ── Registros ───────────────────────────────────────────────────────────────────────────────────────────────────────

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x000: return _ctrl & 0xF;
            case 0x004:
            {
                uint v = 0;
                for (int i = 0; i < 4; i++)
                {
                    var m = _sm[i];
                    if (m.RxCount >= m.RxDepth) v |= 1u << i;
                    if (m.RxCount == 0) v |= 1u << (8 + i);
                    if (m.TxCount >= m.TxDepth) v |= 1u << (16 + i);
                    if (m.TxCount == 0) v |= 1u << (24 + i);
                }
                return v;
            }
            case 0x008: return _fdebug;
            case 0x00C:
            {
                uint v = 0;
                for (int i = 0; i < 4; i++) v |= (uint)(_sm[i].TxCount | _sm[i].RxCount << 4) << (8 * i);
                return v;
            }
            case >= 0x020 and <= 0x02C:
            {
                var m = _sm[(offset - 0x20) / 4];
                if (m.RxCount == 0)
                {
                    _fdebug |= 1u << (8 + m.Number);
                    return 0;
                }
                uint v = m.PopRx();
                Irqs();
                m.Poke(Machine.WakeRx);
                return v;
            }
            case 0x030: return _irq;
            case 0x038: return _inputSyncBypass;
            case 0x03C: return _padOut;
            case 0x040: return _padOe;
            case 0x044: return 0x00200404;
            case >= 0x0C8 and < 0x128:
            {
                var m = _sm[(offset - 0xC8) / 0x18];
                m.Materialize();
                return ((offset - 0xC8) % 0x18) switch
                {
                    0x00 => m.ClkDiv,
                    0x04 => m.ExecCtrl | (m.Stalled ? 1u << 31 : 0),
                    0x08 => m.ShiftCtrl,
                    0x0C => (uint)m.Pc,
                    0x10 => _mem[m.Pc],
                    _ => m.PinCtrl,
                };
            }
            case 0x128: return Intr();
            case 0x12C: return _inte[0];
            case 0x130: return _intf[0];
            case 0x134: return (Intr() & _inte[0]) | _intf[0];
            case 0x138: return _inte[1];
            case 0x13C: return _intf[1];
            case 0x140: return (Intr() & _inte[1]) | _intf[1];
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset is >= 0x020 and <= 0x02C ? (_sm[(offset - 0x20) / 4].PeekRx()) : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x000:
            {
                uint v = Merge(_ctrl, value, mask);
                for (int i = 0; i < 4; i++)
                {
                    if ((v >> (4 + i) & 1) != 0) _sm[i].Restart();
                    if ((v >> (8 + i) & 1) != 0) _sm[i].RestartDivider();
                }
                uint was = _ctrl;
                _ctrl = v & 0xF;
                for (int i = 0; i < 4; i++)
                    if (((was ^ _ctrl) >> i & 1) != 0) _sm[i].SetEnabled((_ctrl >> i & 1) != 0);
                break;
            }
            case 0x008:
                _fdebug = ClearOnOne(_fdebug, value, mask);
                // La máquina que sigue parada vuelve a marcar su TXSTALL o RXSTALL al ciclo siguiente (el cyw43-driver borra y espera).
                foreach (var m in _sm) _fdebug |= m.StallBits;
                break;
            case >= 0x010 and <= 0x01C:
            {
                var m = _sm[(offset - 0x10) / 4];
                if (m.TxCount >= m.TxDepth) _fdebug |= 1u << (16 + m.Number);
                else m.PushTx(Merge(0, value, mask));
                Irqs();
                m.Poke(Machine.WakeTx);
                break;
            }
            case 0x030:
                _irq = ClearOnOne(_irq, value, mask) & 0xFF;
                Irqs();
                Wake(Machine.WakeIrq);
                break;
            case 0x034:
                _irq |= Merge(0, value, mask) & 0xFF;
                Irqs();
                Wake(Machine.WakeIrq);
                break;
            case 0x038: _inputSyncBypass = Merge(_inputSyncBypass, value, mask); break;
            case >= 0x048 and <= 0x0C4: _mem[(offset - 0x48) / 4] = (ushort)Merge(_mem[(offset - 0x48) / 4], value, mask); break;
            case >= 0x0C8 and < 0x128:
            {
                var m = _sm[(offset - 0xC8) / 0x18];
                m.Materialize();
                switch ((offset - 0xC8) % 0x18)
                {
                    case 0x00: m.ClkDiv = Merge(m.ClkDiv, value, mask) & 0xFFFFFF00; m.Rebase(); break;
                    case 0x04: m.ExecCtrl = Merge(m.ExecCtrl, value, mask) & 0x7FFFFFFF; break;
                    case 0x08: m.SetShiftCtrl(Merge(m.ShiftCtrl, value, mask) & 0xFFFF0000); break;
                    case 0x10: m.Exec((ushort)Merge(0, value, mask)); break;
                    case 0x14: m.PinCtrl = Merge(m.PinCtrl, value, mask); break;
                }
                break;
            }
            case 0x12C: _inte[0] = Merge(_inte[0], value, mask) & 0xFFF; Irqs(); break;
            case 0x130: _intf[0] = Merge(_intf[0], value, mask) & 0xFFF; Irqs(); break;
            case 0x138: _inte[1] = Merge(_inte[1], value, mask) & 0xFFF; Irqs(); break;
            case 0x13C: _intf[1] = Merge(_intf[1], value, mask) & 0xFFF; Irqs(); break;
        }
    }

    private uint Intr()
    {
        uint v = (_irq & 0xF) << 8;
        for (int i = 0; i < 4; i++)
        {
            if (_sm[i].RxCount > 0) v |= 1u << i;
            if (_sm[i].TxCount < _sm[i].TxDepth) v |= 1u << (4 + i);
        }
        return v;
    }

    private void Irqs()
    {
        uint intr = Intr();
        Chip.SetIrq(Rp2040Chip.IrqPio0 + 2 * _index, ((intr & _inte[0]) | _intf[0]) != 0);
        Chip.SetIrq(Rp2040Chip.IrqPio0 + 2 * _index + 1, ((intr & _inte[1]) | _intf[1]) != 0);
    }

    // ── Una máquina de estado ───────────────────────────────────────────────────────────────────────────────────────────

    private sealed class Machine
    {
        public const int WakeTx = 1, WakeRx = 2, WakePins = 4, WakeIrq = 8;

        private readonly RpPio _pio;
        private readonly RpEvent _tick;
        private readonly Queue<uint> _tx = new(), _rx = new();
        private uint _x, _y, _isr, _osr;
        private int _isrCount, _osrCount = 32, _delay;
        private ushort? _exec;
        private bool _enabled;
        private int _waitingFor;
        private ulong _basePs, _tickIndex;
        // El salto JMP X--/Y-- a sí mismo que se está saltando: desde qué tic, con qué valor y cuántos tics por vuelta.
        private (ulong FromTick, uint Start, bool UsesX, ulong PerLoop)? _skip;

        public Machine(RpPio pio, int number)
        {
            _pio = pio;
            Number = number;
            _tick = new RpEvent(pio.Chip, _ => Tick());
        }

        public int Number { get; }

        public uint ClkDiv = 0x10000, ExecCtrl = 0x1F000, ShiftCtrl = 0xC0000, PinCtrl = 0x14000000;

        public int Pc;

        public bool Stalled => _waitingFor != 0;

        /// <summary>Los bits de FDEBUG de la parada de ahora: TXSTALL esperando la FIFO TX, RXSTALL esperando sitio en la RX.</summary>
        public uint StallBits => !_enabled ? 0 : _waitingFor == WakeTx ? 1u << (24 + Number) : _waitingFor == WakeRx ? 1u << Number : 0;

        public int TxDepth => (ShiftCtrl & 1u << 30) != 0 ? 8 : (ShiftCtrl & 1u << 31) != 0 ? 0 : 4;

        public int RxDepth => (ShiftCtrl & 1u << 31) != 0 ? 8 : (ShiftCtrl & 1u << 30) != 0 ? 0 : 4;

        public int TxCount => _tx.Count;

        public int RxCount => _rx.Count;

        public void Reset()
        {
            _tick.Cancel();
            _batch = null;
            _tx.Clear();
            _rx.Clear();
            (_x, _y, _isr, _osr, _isrCount, _osrCount, _delay, _exec, _enabled, _waitingFor, _skip) = (0, 0, 0, 0, 0, 32, 0, null, false, 0, null);
            _pushPending = false;
            _frozen = false;
            (ClkDiv, ExecCtrl, ShiftCtrl, PinCtrl, Pc) = (0x10000, 0x1F000, 0xC0000, 0x14000000, 0);
        }

        public void SetShiftCtrl(uint v)
        {
            bool joinChanged = ((v ^ ShiftCtrl) & 0xC0000000) != 0;
            ShiftCtrl = v;
            if (joinChanged)
            {
                _tx.Clear();
                _rx.Clear();
            }
        }

        public void PushTx(uint v) => _tx.Enqueue(v);

        public uint PopRx() => _rx.Dequeue();

        public uint PeekRx() => _rx.Count > 0 ? _rx.Peek() : 0;

        // ── Reloj ──

        private ulong Div256
        {
            get
            {
                ulong integer = ClkDiv >> 16;
                return (integer == 0 ? 65536ul : integer) * 256 + (ClkDiv >> 8 & 0xFF);
            }
        }

        private ulong PsOfTick(ulong k) => _basePs + (ulong)((UInt128)k * Div256 * 1_000_000_000_000 / ((UInt128)_pio.Chip.Clocks.SysHz * 256));

        private ulong TickAt(ulong ps)
        {
            if (ps <= _basePs) return 0;
            UInt128 num = (UInt128)(ps - _basePs) * _pio.Chip.Clocks.SysHz * 256, den = (UInt128)Div256 * 1_000_000_000_000;
            return (ulong)((num + den - 1) / den);
        }

        public void Rebase()
        {
            ulong now = _pio.Chip.NowPs;
            _basePs = now;
            _tickIndex = 0;
            if (_tick.Armed) Schedule(0);
        }

        public void RestartDivider() => Rebase();

        private bool _frozen;

        /// <summary>DORMANT para clk_sys: la máquina queda en su tic y sigue al despertar.</summary>
        public void Freeze(bool on)
        {
            if (on && !_frozen)
            {
                Materialize();
                _tick.Cancel();
                _frozen = true;
            }
            else if (!on && _frozen)
            {
                _frozen = false;
                Rebase();
                if (_enabled || _exec is not null) Schedule(0);
            }
        }

        private void Schedule(ulong ticks)
        {
            if (_frozen || (!_enabled && _exec is null)) return;
            ulong now = _pio.Chip.NowPs;
            ulong k = Math.Max(_tickIndex + ticks, TickAt(now));
            _tickIndex = k;
            _tick.Arm(Math.Max(PsOfTick(k), now));
        }

        public void SetEnabled(bool on)
        {
            Materialize();
            _enabled = on;
            if (on)
            {
                Rebase();
                Schedule(0);
            }
            else if (_exec is null) _tick.Cancel();
        }

        public void Restart()
        {
            Materialize();
            _batch = null;
            (_isr, _isrCount, _osrCount, _delay, _waitingFor, _exec, _pushPending) = (0, 0, 32, 0, 0, null, false);
            if (_enabled) Schedule(0);
        }

        public void Exec(ushort instruction)
        {
            Materialize();
            _exec = instruction;
            _waitingFor = 0;
            Schedule(_enabled ? 0ul : 1ul);
        }

        /// <summary>Algo que esperaba la máquina parada pudo cambiar: mira en su próximo tic.</summary>
        public void Poke(int reason)
        {
            if ((_waitingFor & reason) == 0 || (!_enabled && _exec is null) || _tick.Armed) return;
            Schedule(0);
        }

        /// <summary>Si se estaba saltando un bucle, X o Y quedan con el valor de este instante.</summary>
        public void Materialize()
        {
            if (_batch is { } b)
            {
                // Las instrucciones puras que ya tocaban hasta ahora, otra vez desde la foto (son deterministas).
                _batch = null;
                ulong nowTick = TickAt(_pio.Chip.NowPs);
                (_x, _y, _isr, _osr, _isrCount, _osrCount, Pc) = b.State;
                _tickIndex = b.FromTick + (nowTick >= b.FromTick ? RunPure(nowTick - b.FromTick) : 0);
                if (_enabled) Schedule(0);
                return;
            }
            if (_skip is not { } s) return;
            ulong now = TickAt(_pio.Chip.NowPs);
            ulong done = Math.Min(s.Start, (now - Math.Min(now, s.FromTick)) / s.PerLoop + 1);
            uint value = s.Start - (uint)done;
            if (s.UsesX) _x = value;
            else _y = value;
            _skip = null;
            _tickIndex = s.FromTick + done * s.PerLoop;
            if (_enabled) Schedule(0);
        }

        private void Tick()
        {
            _batch = null;
            if (_skip is { } s)
            {
                if (s.UsesX) _x = 0;
                else _y = 0;
                _skip = null;
            }
            if (!_enabled && _exec is null) return;
            if (_delay > 0)
            {
                int d = _delay;
                _delay = 0;
                Schedule((ulong)d);
                return;
            }
            ushort op;
            bool forced = _exec is not null;
            if (forced)
            {
                op = _exec!.Value;
                _exec = null;
            }
            else op = _pio._mem[Pc];
            _pio.Steps++;
            long ticks = Execute(op, forced);
            if (ticks < 0)
            {
                if (forced) _exec = op;
                return;
            }
            // Lo que sigue sin tocar nada de fuera (saltos, MOV y SET entre registros, side-set que no cambia el pin) va de una vez:
            // un bucle de cuenta como el del Servo de Arduino-Pico no es un evento por ciclo. Si alguien mira antes, se repite.
            ulong total = (ulong)ticks;
            if (_skip is null && _exec is null && _enabled && IsPure(_pio._mem[Pc]) && !SelfLoop(_pio._mem[Pc]))
            {
                _batch = (_tickIndex + total, (_x, _y, _isr, _osr, _isrCount, _osrCount, Pc));
                total += RunPure(ulong.MaxValue);
            }
            Schedule(total);
        }

        private (ulong FromTick, (uint, uint, uint, uint, int, int, int) State)? _batch;

        /// <summary>
        /// Ejecuta instrucciones puras mientras quepan en <paramref name="limit"/> tics y devuelve los tics que gastaron. Un bucle de cuenta
        /// (JMP X-- o Y-- hacia atrás) que vuelve igual salvo el contador baja de una vez hasta poco antes del valor en que cambiaría
        /// alguna condición (0, o el otro registro para X!=Y).
        /// </summary>
        private ulong RunPure(ulong limit)
        {
            ulong total = 0;
            (int Pc, uint X, uint Y, uint Isr, uint Osr, ulong Total)? mark = null;
            for (int n = 0; n < 1_000_000 && IsPure(_pio._mem[Pc]) && !SelfLoop(_pio._mem[Pc]); n++)
            {
                ushort next = _pio._mem[Pc];
                if (next >> 13 == 0 && (next >> 5 & 7) is 2 or 4 && (next & 0x1F) < Pc)
                {
                    bool usesY = (next >> 5 & 7) == 4;
                    if (mark is { } m && m.Pc == Pc && m.Isr == _isr && m.Osr == _osr
                        && (usesY ? m.X == _x && m.Y - _y == 1 : m.Y == _y && m.X - _x == 1))
                    {
                        uint counter = usesY ? _y : _x, other = usesY ? _x : _y;
                        uint floor = other < counter ? other : 0;
                        ulong per = total - m.Total, k = counter > floor + 2 ? counter - floor - 2 : 0;
                        if (limit != ulong.MaxValue && per > 0) k = Math.Min(k, (limit - Math.Min(limit, total)) / per);
                        if (k > 0)
                        {
                            if (usesY) _y -= (uint)k; else _x -= (uint)k;
                            total += k * per;
                        }
                        mark = null;
                    }
                    else mark = (Pc, _x, _y, _isr, _osr, total);
                }
                if (total > limit) break;
                total += (ulong)Execute(next, false);
                _pio.Steps++;
            }
            return total;
        }

        /// <summary>JMP X-- o Y-- a sí mismo: lo salta <see cref="Execute"/> de una vez.</summary>
        private bool SelfLoop(ushort op) => op >> 13 == 0 && (op >> 5 & 7) is 2 or 4 && (op & 0x1F) == Pc;

        /// <summary>La instrucción no lee ni cambia nada de fuera de la máquina (pines, FIFO, IRQ, EXEC).</summary>
        private bool IsPure(ushort op)
        {
            int count = SideCount;
            if (count > 0)
            {
                int value = (op >> 8 & 0x1F) >> (5 - count);
                bool applies = !SideOptional || (value >> (count - 1) & 1) != 0;
                if (applies)
                {
                    int bits = SideOptional ? count - 1 : count;
                    int baseline = (int)(PinCtrl >> 10 & 0x1F);
                    uint current = (ExecCtrl & 1u << 29) != 0 ? _pio._padOe : _pio._padOut;
                    for (int i = 0; i < bits; i++)
                        if (((value >> i & 1) != 0) != ((current >> ((baseline + i) & 31) & 1) != 0)) return false;
                }
            }
            switch (op >> 13)
            {
                case 0: return (op >> 5 & 7) != 6;
                case 5: return (op >> 5 & 7) is 1 or 2 or 5 or 6 or 7 && (op & 7) is 1 or 2 or 3 or 6 or 7;
                case 7: return (op >> 5 & 7) is 1 or 2;
                default: return false;
            }
        }

        // ── Instrucciones ──

        private int SideCount => (int)(PinCtrl >> 29);

        private bool SideOptional => (ExecCtrl & 1u << 30) != 0;

        private int DelayBits => 5 - SideCount;

        private void SideSet(ushort op)
        {
            int count = SideCount;
            if (count == 0) return;
            int field = op >> 8 & 0x1F;
            int value = field >> (5 - count);
            if (SideOptional)
            {
                if ((value >> (count - 1) & 1) == 0) return;
                count--;
                value &= (1 << count) - 1;
            }
            if (count == 0) return;
            int baseline = (int)(PinCtrl >> 10 & 0x1F);
            if ((ExecCtrl & 1u << 29) != 0) _pio.WriteOe(Number, baseline, count, (uint)value);
            else _pio.WriteOut(Number, baseline, count, (uint)value);
        }

        private int Delay(ushort op) => (op >> 8 & 0x1F) & ((1 << DelayBits) - 1);

        private uint Status()
        {
            int n = (int)(ExecCtrl & 0xF);
            int level = (ExecCtrl & 0x10) == 0 ? _tx.Count : _rx.Count;
            return level < n ? 0xFFFFFFFF : 0;
        }

        private void Advance()
        {
            if (Pc == (ExecCtrl >> 12 & 0x1F)) Pc = (int)(ExecCtrl >> 7 & 0x1F);
            else Pc = (Pc + 1) & 31;
        }

        private int PullThreshold => (int)(ShiftCtrl >> 25 & 0x1F) is var t && t == 0 ? 32 : (int)(ShiftCtrl >> 25 & 0x1F);

        private int PushThreshold => (int)(ShiftCtrl >> 20 & 0x1F) is var t && t == 0 ? 32 : (int)(ShiftCtrl >> 20 & 0x1F);

        /// <summary>Stall: la instrucción se repite en el próximo despertar (side-set ya aplicado; el retardo no corre).</summary>
        private int Stall(int reason)
        {
            // FDEBUG (§3.7): TXSTALL al pararse por la FIFO TX vacía, RXSTALL por la RX llena.
            // El side-set sale al pararse, una vez (al repetir ya está puesto).
            if (!_retrying) SideSet(_currentOp);
            if (reason == WakeTx) _pio._fdebug |= 1u << (24 + Number);
            else if (reason == WakeRx) _pio._fdebug |= 1u << Number;
            _waitingFor = reason;
            _stalledOp = _currentOp;
            return -1;
        }

        private ushort _currentOp;
        private ushort? _stalledOp;

        private long Execute(ushort op, bool forced)
        {
            _currentOp = op;
            bool retry = _stalledOp == op && _waitingFor != 0;
            _retrying = retry;
            _waitingFor = 0;
            _stalledOp = null;
            int delay = Delay(op);
            int pcBefore = Pc;
            bool jumped = false, execNext = false;
            switch (op >> 13)
            {
                case 0: // JMP
                {
                    int target = op & 0x1F;
                    bool take = (op >> 5 & 7) switch
                    {
                        0 => true,
                        1 => _x == 0,
                        2 => _x-- != 0,
                        3 => _y == 0,
                        4 => _y-- != 0,
                        5 => _x != _y,
                        6 => (_pio.Pins >> (int)(ExecCtrl >> 24 & 0x1F) & 1) != 0,
                        _ => _osrCount < PullThreshold,
                    };
                    if (take)
                    {
                        // JMP X--/Y-- a sí mismo: las L vueltas que quedan van de una vez (X ya bajó una; L = su valor de antes).
                        int cond = op >> 5 & 7;
                        uint after = cond == 2 ? _x : _y;
                        if (!forced && target == pcBefore && cond is 2 or 4 && after != 0)
                        {
                            ulong perLoop = 1 + (ulong)delay, loops = (ulong)after + 1;
                            if (!retry) SideSet(op);
                            _skip = (_tickIndex, (uint)loops, cond == 2, perLoop);
                            if (cond == 2) _x = 0; else _y = 0;
                            Pc = target;
                            return (long)(perLoop * loops);
                        }
                        Pc = target;
                        jumped = true;
                    }
                    break;
                }
                case 1: // WAIT
                {
                    bool polarity = (op & 0x80) != 0;
                    int index = op & 0x1F;
                    switch (op >> 5 & 3)
                    {
                        case 0:
                            if (((_pio.Pins >> index & 1) != 0) != polarity) return Stall(WakePins);
                            break;
                        case 1:
                        {
                            int pin = ((int)(PinCtrl >> 15 & 0x1F) + index) & 31;
                            if (((_pio.Pins >> pin & 1) != 0) != polarity) return Stall(WakePins);
                            break;
                        }
                        case 2:
                        {
                            int flag = IrqIndex(index);
                            bool set = (_pio._irq >> flag & 1) != 0;
                            if (set != polarity) return Stall(WakeIrq);
                            if (polarity)
                            {
                                _pio._irq &= ~(1u << flag);
                                _pio.Irqs();
                                _pio.Wake(WakeIrq);
                            }
                            break;
                        }
                        default:
                            _pio.Chip.Notice("Una máquina PIO usa WAIT con la fuente reservada (3)");
                            break;
                    }
                    break;
                }
                case 2: // IN
                {
                    int n = op & 0x1F;
                    if (n == 0) n = 32;
                    bool autopush = (ShiftCtrl & 1u << 16) != 0;
                    if (retry && _pushPending)
                    {
                        if (_rx.Count >= RxDepth) return Stall(WakeRx);
                        _pushPending = false;
                        Push();
                        break;
                    }
                    if (autopush && _isrCount >= PushThreshold)
                    {
                        if (_rx.Count >= RxDepth) return Stall(WakeRx);
                        Push();
                    }
                    uint data = (op >> 5 & 7) switch
                    {
                        0 => BitOps.RotateRight(_pio.Pins, (int)(PinCtrl >> 15 & 0x1F)),
                        1 => _x,
                        2 => _y,
                        6 => _isr,
                        7 => _osr,
                        _ => 0,
                    };
                    uint mask = n == 32 ? 0xFFFFFFFF : (1u << n) - 1;
                    data &= mask;
                    if ((ShiftCtrl & 1u << 18) != 0) _isr = n == 32 ? data : (_isr >> n) | (data << (32 - n));
                    else _isr = n == 32 ? data : (_isr << n) | data;
                    _isrCount = Math.Min(32, _isrCount + n);
                    // Autopush con la RX llena: la instrucción espera sitio (§3.5.4.1), con el ISR ya desplazado.
                    if (autopush && _isrCount >= PushThreshold)
                    {
                        if (_rx.Count >= RxDepth)
                        {
                            _pushPending = true;
                            return Stall(WakeRx);
                        }
                        Push();
                    }
                    break;
                }
                case 3: // OUT
                {
                    int n = op & 0x1F;
                    if (n == 0) n = 32;
                    bool autopull = (ShiftCtrl & 1u << 17) != 0;
                    if (autopull && _osrCount >= PullThreshold)
                    {
                        if (_tx.Count == 0) return Stall(WakeTx);
                        Pull();
                    }
                    uint data;
                    if ((ShiftCtrl & 1u << 19) != 0)
                    {
                        data = n == 32 ? _osr : _osr & ((1u << n) - 1);
                        _osr = n == 32 ? 0 : _osr >> n;
                    }
                    else
                    {
                        data = n == 32 ? _osr : _osr >> (32 - n);
                        _osr = n == 32 ? 0 : _osr << n;
                    }
                    _osrCount = Math.Min(32, _osrCount + n);
                    switch (op >> 5 & 7)
                    {
                        case 0: _pio.WriteOut(Number, (int)(PinCtrl & 0x1F), (int)(PinCtrl >> 20 & 0x3F), data); break;
                        case 1: _x = data; break;
                        case 2: _y = data; break;
                        case 4: _pio.WriteOe(Number, (int)(PinCtrl & 0x1F), (int)(PinCtrl >> 20 & 0x3F), data); break;
                        case 5: Pc = (int)(data & 31); jumped = true; break;
                        case 6: _isr = data; _isrCount = n; break;
                        case 7: _exec = (ushort)data; execNext = true; break;
                    }
                    if (autopull && _osrCount >= PullThreshold && _tx.Count > 0) Pull();
                    break;
                }
                case 4: // PUSH / PULL
                {
                    bool ifFlag = (op & 0x40) != 0, block = (op & 0x20) != 0;
                    if ((op & 0x80) == 0)
                    {
                        if (ifFlag && _isrCount < PushThreshold) break;
                        if (_rx.Count >= RxDepth)
                        {
                            if (block) return Stall(WakeRx);
                            _pio._fdebug |= 1u << Number;
                            (_isr, _isrCount) = (0, 0);
                            break;
                        }
                        Push();
                    }
                    else
                    {
                        bool autopull = (ShiftCtrl & 1u << 17) != 0;
                        if ((ifFlag || autopull) && _osrCount < PullThreshold) break;
                        if (_tx.Count == 0)
                        {
                            if (block) return Stall(WakeTx);
                            (_osr, _osrCount) = (_x, 0);
                            break;
                        }
                        Pull();
                    }
                    break;
                }
                case 5: // MOV
                {
                    uint src = (op & 7) switch
                    {
                        0 => BitOps.RotateRight(_pio.Pins, (int)(PinCtrl >> 15 & 0x1F)),
                        1 => _x,
                        2 => _y,
                        5 => Status(),
                        6 => _isr,
                        7 => _osr,
                        _ => 0,
                    };
                    src = (op >> 3 & 3) switch
                    {
                        1 => ~src,
                        2 => BitOps.Reverse(src),
                        _ => src,
                    };
                    switch (op >> 5 & 7)
                    {
                        case 0: _pio.WriteOut(Number, (int)(PinCtrl & 0x1F), (int)(PinCtrl >> 20 & 0x3F), src); break;
                        case 1: _x = src; break;
                        case 2: _y = src; break;
                        case 4: _exec = (ushort)src; execNext = true; break;
                        case 5: Pc = (int)(src & 31); jumped = true; break;
                        case 6: (_isr, _isrCount) = (src, 0); break;
                        case 7: (_osr, _osrCount) = (src, 0); break;
                    }
                    break;
                }
                case 6: // IRQ
                {
                    int flag = IrqIndex(op & 0x1F);
                    if ((op & 0x40) != 0)
                    {
                        _pio._irq &= ~(1u << flag);
                        _pio.Irqs();
                        _pio.Wake(WakeIrq);
                    }
                    else
                    {
                        if (!retry)
                        {
                            _pio._irq |= 1u << flag;
                            _pio.Irqs();
                            _pio.Wake(WakeIrq);
                        }
                        if ((op & 0x20) != 0 && (_pio._irq >> flag & 1) != 0) return Stall(WakeIrq);
                    }
                    break;
                }
                default: // SET
                {
                    uint data = (uint)(op & 0x1F);
                    int setBase = (int)(PinCtrl >> 5 & 0x1F), setCount = (int)(PinCtrl >> 26 & 7);
                    switch (op >> 5 & 7)
                    {
                        case 0: _pio.WriteOut(Number, setBase, setCount, data); break;
                        case 1: _x = data; break;
                        case 2: _y = data; break;
                        case 4: _pio.WriteOe(Number, setBase, setCount, data); break;
                    }
                    break;
                }
            }
            // El side-set, después: en el mismo pin gana a lo que escribió la instrucción (§3.5.6).
            if (!retry) SideSet(op);
            // Una instrucción forzada no avanza el PC (salvo que salte).
            if (!jumped && !forced) Advance();
            _delay = 0;
            // MOV EXEC y OUT EXEC no esperan su retardo: la instrucción inyectada va en el ciclo siguiente (§3.4.5.2).
            return 1 + (execNext ? 0 : delay);
        }

        private bool _retrying, _pushPending;

        private int IrqIndex(int index) => (index & 0x10) != 0 ? (index & 4) | ((index + Number) & 3) : index & 7;

        private void Push()
        {
            _rx.Enqueue(_isr);
            (_isr, _isrCount) = (0, 0);
            _pio.Irqs();
            _pio.Chip.Dma.Poll();
        }

        private void Pull()
        {
            _osr = _tx.Dequeue();
            _osrCount = 0;
            _pio.Irqs();
            _pio.Chip.Dma.Poll();
            // Hay sitio en la FIFO: un DMA o el núcleo que espera escribir lo ve.
        }
    }

    // ── Pines ──

    // El instante y la máquina de la última escritura de cada pin (salida y dirección), para la prioridad del mismo ciclo.
    private readonly ulong[] _outAt = new ulong[32], _oeAt = new ulong[32];
    private readonly int[] _outSm = new int[32], _oeSm = new int[32];

    /// <summary>
    /// Escribe los pines de una máquina. Si otra de número más alto ya escribió el mismo pin en este mismo instante (el mismo ciclo del
    /// PIO), gana la suya (§3.5.6): el orden en que el emulador las corre no cuenta.
    /// </summary>
    private void WritePins(ref uint pads, ulong[] at, int[] who, int sm, int start, int count, uint value)
    {
        uint before = pads;
        ulong now = Chip.NowPs;
        for (int i = 0; i < count; i++)
        {
            int pin = (start + i) & 31;
            if (at[pin] == now && who[pin] > sm) continue;
            (at[pin], who[pin]) = (now, sm);
            if ((value >> i & 1) != 0) pads |= 1u << pin;
            else pads &= ~(1u << pin);
        }
        if (before != pads) PadsChanged(before ^ pads);
    }

    private void WriteOut(int sm, int start, int count, uint value) => WritePins(ref _padOut, _outAt, _outSm, sm, start, count, value);

    private void WriteOe(int sm, int start, int count, uint value) => WritePins(ref _padOe, _oeAt, _oeSm, sm, start, count, value);
}

internal static class BitOps
{
    public static uint RotateRight(uint v, int n) => System.Numerics.BitOperations.RotateRight(v, n);

    public static uint Reverse(uint v)
    {
        v = (v >> 1 & 0x55555555) | (v & 0x55555555) << 1;
        v = (v >> 2 & 0x33333333) | (v & 0x33333333) << 2;
        v = (v >> 4 & 0x0F0F0F0F) | (v & 0x0F0F0F0F) << 4;
        v = (v >> 8 & 0x00FF00FF) | (v & 0x00FF00FF) << 8;
        return v >> 16 | v << 16;
    }
}
