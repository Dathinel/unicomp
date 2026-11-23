using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// La caché de XIP y su XIP_CTRL (§2.6.3): 16 KiB en dos vías de líneas de 8 bytes (1024 conjuntos), con el menos usado como víctima.
/// Los alias: 0x10000000 mira y llena, 0x11000000 mira sin llenar, 0x12000000 llena sin mirar y 0x13000000 ni una cosa ni otra. Un
/// fallo cuesta la lectura de la línea por QSPI con el SSI como lo dejó el boot2 (<see cref="RpSsi.XipMissCycles"/>); con la caché apagada
/// (CTRL.EN a 0) todo es fallo. CTR_ACC cuenta los accesos a la flash y CTR_HIT los que sirve la caché (los dos saturan y se borran al
/// escribirlos); FLUSH la vacía. La búsqueda del Cortex-M0+ trae 32 bits: la segunda media palabra de la misma palabra no es otro acceso.
/// El flujo (STREAM_ADDR, STREAM_CTR, STREAM_FIFO) lee palabras de la flash para el DMA (DREQ 37).
/// </summary>
public sealed class RpXip(Rp2040Chip chip)
{
    private readonly uint[] _tag = new uint[2048];
    private readonly bool[] _way1Last = new bool[1024];
    private uint _lastWord = uint.MaxValue, _ctrl = 3, _hit, _acc, _streamAddr, _streamCtr;

    private bool Enabled => (_ctrl & 1) != 0 && (_ctrl & 8) == 0;

    /// <summary>ERR_BADWRITE: escribir en los alias 0x11–0x13 es un fallo de bus.</summary>
    public bool BadWrite(uint a) => a >> 24 is 0x11 or 0x12 or 0x13 && (_ctrl & 2) != 0;

    /// <summary>Lo que cuesta de más una búsqueda de instrucción (0 si la palabra es la de antes o la línea está).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Fetch(uint a) => a >> 2 == _lastWord ? 0 : Access(a);

    /// <summary>Un acceso a la flash por XIP: los ciclos de espera (0 si acierta).</summary>
    public int Access(uint a)
    {
        uint alias = a >> 24 & 3;
        bool lookup = Enabled && alias < 2, allocate = Enabled && (alias & 1) == 0;
        if (_acc != uint.MaxValue) _acc++;
        uint line = (a & 0xFFFFFF) >> 3;
        int set = (int)(line & 1023), i = set * 2;
        if (lookup && (_tag[i] == line + 1 || _tag[i + 1] == line + 1))
        {
            if (_hit != uint.MaxValue) _hit++;
            _way1Last[set] = _tag[i + 1] == line + 1;
            _lastWord = a >> 2;
            return 0;
        }
        if (allocate)
        {
            int victim = _way1Last[set] ? 0 : 1;
            _tag[i + victim] = line + 1;
            _way1Last[set] = victim == 1;
        }
        _lastWord = lookup && allocate ? a >> 2 : uint.MaxValue;
        return chip.Ssi.XipMissCycles;
    }

    /// <summary>Una escritura en el alias 0x10000000 quita la línea si estaba (la flash no se escribe así).</summary>
    public void Written(uint a)
    {
        if (a >> 24 != 0x10) return;
        uint line = (a & 0xFFFFFF) >> 3;
        int i = (int)(line & 1023) * 2;
        if (_tag[i] == line + 1) _tag[i] = 0;
        if (_tag[i + 1] == line + 1) _tag[i + 1] = 0;
        _lastWord = uint.MaxValue;
    }

    public void Reset()
    {
        Flush();
        (_ctrl, _hit, _acc, _streamAddr, _streamCtr) = (3, 0, 0, 0, 0);
    }

    /// <summary>FLUSH (y flash_flush_cache de la ROM).</summary>
    public void Flush()
    {
        Array.Clear(_tag);
        Array.Clear(_way1Last);
        _lastWord = uint.MaxValue;
    }

    /// <summary>DREQ del flujo: quedan palabras por leer.</summary>
    public bool StreamReady => _streamCtr > 0;

    public uint Read(uint offset)
    {
        switch (offset & 0xFF)
        {
            case 0x00: return _ctrl;
            case 0x08: return 1 | (_streamCtr == 0 ? 2u : 0);           // FLUSH_READY; FIFO_EMPTY
            case 0x0C: return _hit;
            case 0x10: return _acc;
            case 0x14: return _streamAddr;
            case 0x18: return _streamCtr;
            case 0x1C:
            {
                if (_streamCtr == 0) return 0;
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(chip.Flash.AsSpan((int)(_streamAddr & 0xFFFFFC) % (chip.Flash.Length - 3)));
                _streamAddr += 4;
                _streamCtr--;
                return v;
            }
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset & 0xFF)
        {
            case 0x00: _ctrl = value & 0xB; break;
            case 0x04: Flush(); break;
            case 0x0C: _hit = 0; break;
            case 0x10: _acc = 0; break;
            case 0x14: _streamAddr = value & ~3u; break;
            case 0x18:
                _streamCtr = value & 0x3FFFFF;
                chip.Dma.Poll();
                break;
        }
    }
}
