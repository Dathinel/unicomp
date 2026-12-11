// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Stm32;

/// <summary>
/// Un STM32 emulado en Renode (F11), en su propio proceso, detrás de <see cref="IMcuEngine"/>. Renode carga el puente de Unicomp
/// (<c>renode\unicomp_puente.cs</c>) y la placa (<c>blue_pill.repl</c>, <c>nucleo_f401re.repl</c>), y se conecta a este lado por TCP. En paso
/// cerrado: el mundo deja las entradas con su sello, <see cref="Await"/> manda «corre hasta T» y atiende lo que llega mientras corre (las
/// fotos de los puertos y los temporizadores, la UART, y las llamadas de I²C, SPI, 1-Wire y ADC, que contesta en el acto). Lo eléctrico de los
/// pines lo decodifica <see cref="Stm32Pins"/>. Con <see cref="RenodeMcuOptions.Debug"/> abre el gdbstub de Renode en <see cref="GdbPort"/>;
/// cuando gdb para la CPU, el puente lo dice y el mundo queda congelado.
/// </summary>
public sealed class RenodeMcu : IMcuEngine
{
    internal const int BridgeVersion = 3;

    private enum OutKind : byte { Pin, Pwm, Uart, Notice }

    private readonly record struct Out(ulong Ns, OutKind Kind, uint Raw, PwmDescriptor Pwm, uint Baud, string? Text);

    private readonly RenodeMcuOptions _options;
    private readonly McuFamily _family;
    private readonly Stm32Pins _pins;
    private readonly List<Out> _outs = [];
    private readonly List<byte[]> _inputs = [];
    private readonly Dictionary<int, PwmDescriptor> _pwm = [];
    private readonly BlockingCollection<(byte Kind, byte[] Body)> _received = [];
    private readonly StringBuilder _errors = new();
    private readonly HashSet<int> _floatingWarned = [];
    private readonly TcpListener _listener;
    private readonly string _work;
    private readonly byte[] _session = RandomNumberGenerator.GetBytes(32);
    private Process? _process;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ulong _targetNs, _reachedNs, _runs, _calls, _adc, _instructions;
    private bool _running, _halted, _ready;
    private UInt128 _spiCs;
    private int[] _track = [];
    private ulong _trackT0;
    private uint _trackDt;
    private int _trackCount;

    public RenodeMcu(string reference, RenodeMcuOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentNullException.ThrowIfNull(options);
        Reference = reference;
        _options = options;
        _family = options.Family;
        _pins = new Stm32Pins(_family);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _work = Path.Combine(options.WorkFolder, $"{Environment.ProcessId}-{reference}-{Guid.NewGuid():N}");
        try
        {
            if (options.Renode is null || !File.Exists(options.Renode)) throw new FileNotFoundException("Falta Renode (renode.exe): ver docs\\guia\\stm32.md.");
            if (!File.Exists(options.Elf)) throw new FileNotFoundException("Falta el ELF del programa (vuelve a compilar).", options.Elf);
            _listener.Start();
            Sweep(options.WorkFolder);
            Directory.CreateDirectory(_work);
            // Renode no admite espacios en las rutas de sus órdenes: todo va a la carpeta de la corrida y se nombra relativo a ella.
            string board = _family == McuFamily.Stm32F1 ? "blue_pill.repl" : "nucleo_f401re.repl";
            foreach (string f in new[] { "unicomp_puente.cs", board }) File.Copy(Path.Combine(options.Files, f), Path.Combine(_work, f), true);
            File.Copy(options.Elf, Path.Combine(_work, "firmware.elf"), true);
            if (options.Debug) GdbPort = FreePort();
            File.WriteAllText(Path.Combine(_work, "arranque.resc"), Script(board, ((IPEndPoint)_listener.LocalEndpoint).Port));
            var psi = new ProcessStartInfo(options.Renode)
            {
                WorkingDirectory = _work,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            // El secreto se hereda por el entorno del hijo, fuera de argumentos y archivos temporales.
            psi.Environment["UNICOMP_SESSION"] = Convert.ToHexString(_session);
            foreach (string a in new[] { "--disable-gui", "--plain", "-P", "-1", "-e", "i @arranque.resc" }) psi.ArgumentList.Add(a);
            psi.Environment["TEMP"] = psi.Environment["TMP"] = _work;
            var clock = Stopwatch.StartNew();
            _process = Process.Start(psi) ?? throw new InvalidOperationException("Renode no arrancó.");
            _process.OutputDataReceived += (_, e) => Keep(e.Data);
            _process.ErrorDataReceived += (_, e) => Keep(e.Data);
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            options.Started?.Invoke(_process);
            StartupClock = clock;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Failed(McuFaultKind.StartFailed, e.Message);
        }
    }

    public string Reference { get; }

    /// <summary>Lo que tardó en arrancar Renode hasta saludar (para «Resultado de F11»: el coste del arranque).</summary>
    public TimeSpan StartupTime { get; private set; }

    private Stopwatch? StartupClock { get; }

    /// <summary>El proceso de Renode (para medir su memoria); null si no arrancó.</summary>
    public Process? Process => _process;

    /// <summary>El puerto del gdbstub de Renode (0 sin depurador).</summary>
    public int GdbPort { get; }

    public uint GranularityNs => 1;

    /// <summary>Renode ya saludó (y su gdbstub, si lo lleva, escucha).</summary>
    public bool Ready => _ready;

    /// <summary>La familia del micro.</summary>
    public McuFamily Family => _family;

    public ulong ReachedNs => _reachedNs;

    public ulong DoneRuns => _runs;

    public McuFault? Fault { get; private set; }

    public McuCounters Counters => new(_instructions, _runs, _calls, _adc, 0, 0);

    public ulong IdleVirtualNs => 0;

    public TimeSpan LastRunWall { get; private set; }

    /// <summary>Los pines tal como los dejó la última foto (para las pruebas y el panel).</summary>
    public Stm32Pins Pins => _pins;

    private string Script(string board, int port)
    {
        var s = new StringBuilder();
        s.AppendLine("include @unicomp_puente.cs");
        s.AppendLine("mach create \"stm32\"");
        s.AppendLine(CultureInfo.InvariantCulture, $"machine LoadPlatformDescription @{board}");
        s.AppendLine("sysbus LoadELF @firmware.elf");
        s.AppendLine("cpu VectorTableOffset 0x08000000");
        s.AppendLine("cpu InitVectorTableOffset 0x08000000");
        s.AppendLine("logLevel 3");
        s.AppendLine(CultureInfo.InvariantCulture, $"emulation SetGlobalQuantum \"{_options.QuantumSeconds.ToString("0.######", CultureInfo.InvariantCulture)}\"");
        s.AppendLine("emulation SetAdvanceImmediately true");
        if (_options.Debug) s.AppendLine(CultureInfo.InvariantCulture, $"machine StartGdbServer {GdbPort} false");
        string uarts = _family == McuFamily.Stm32F1 ? "usart1,usart2,usart3" : "usart2,usart1,usart6";
        s.AppendLine(CultureInfo.InvariantCulture, $"sysbus.unicomp Conectar {port} {(_family == McuFamily.Stm32F1 ? 1 : 4)} \"{uarts}\"");
        return s.ToString();
    }

    /// <summary>Las carpetas de corrida que dejó un Unicomp que ya no corre («pid-…»).</summary>
    private static void Sweep(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories())
        {
            int dash = dir.Name.IndexOf('-', StringComparison.Ordinal);
            if (dash <= 0 || !int.TryParse(dir.Name.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid == Environment.ProcessId) continue;
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                if (!p.HasExited) continue;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
            }
            try { dir.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private void Keep(string? line)
    {
        if (line is null) return;
        lock (_errors)
        {
            _errors.AppendLine(line);
            if (_errors.Length > 8000) _errors.Remove(0, _errors.Length - 6000);
        }
    }

    private string ErrorTail()
    {
        lock (_errors) return _errors.ToString().Trim();
    }

    // ---------------------------------------------------------------- arranque y lectura

    public bool WaitReady()
    {
        if (Fault is not null) return false;
        if (_ready) return true;
        try
        {
            TimeSpan remaining = _options.StartTimeout - (StartupClock?.Elapsed ?? TimeSpan.Zero);
            if (remaining <= TimeSpan.Zero) return Failed(McuFaultKind.StartFailed, "Renode no se conectó a tiempo");
            while (!_listener.Pending())
            {
                if (_process!.HasExited) return Failed(McuFaultKind.StartFailed, $"Renode se cerró al arrancar (código {_process.ExitCode})");
                if (StartupClock!.Elapsed >= _options.StartTimeout) return Failed(McuFaultKind.StartFailed, "Renode no se conectó a tiempo");
                Thread.Sleep(10);
            }
            _client = _listener.AcceptTcpClient();
            _client.NoDelay = true;
            _stream = _client.GetStream();
            var head = new byte[5];
            ReadStartup(head);
            if (head[0] != 'H' || BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(1)) != 40)
                return Failed(McuFaultKind.StartFailed, "El saludo del puente de Renode no es válido");
            var body = new byte[40];
            ReadStartup(body);
            if (BinaryPrimitives.ReadInt32LittleEndian(body) != BridgeVersion
                || BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)) != (_family == McuFamily.Stm32F1 ? 1 : 4)
                || !CryptographicOperations.FixedTimeEquals(body.AsSpan(8), _session))
                return Failed(McuFaultKind.StartFailed, "El puente de Renode no pudo autenticarse");
            _stream.ReadTimeout = Timeout.Infinite;
            StartupTime = StartupClock?.Elapsed ?? TimeSpan.Zero;
            new Thread(Reader) { IsBackground = true, Name = $"Renode {Reference}" }.Start();
            _ready = true;
            return true;
        }
        catch (Exception e) when (e is IOException or SocketException or AggregateException or InvalidOperationException or OperationCanceledException)
        {
            return Failed(McuFaultKind.StartFailed, e.Message);
        }
        finally
        {
            _listener.Stop();
        }
    }

    // Cada lectura usa lo que resta del mismo plazo, también si un cliente gotea el saludo byte a byte.
    // La espera síncrona del socket no depende de que quede libre un hilo del ThreadPool para cancelar.
    private void ReadStartup(Span<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            double ms = (_options.StartTimeout - StartupClock!.Elapsed).TotalMilliseconds;
            if (ms <= 0) throw new IOException("Renode no completó el saludo a tiempo");
            _stream!.ReadTimeout = (int)Math.Clamp(Math.Ceiling(ms), 1, int.MaxValue);
            int n = _stream.Read(buffer);
            if (n == 0) throw new EndOfStreamException();
            buffer = buffer[n..];
        }
    }

    private bool Failed(McuFaultKind kind, string message)
    {
        Fault ??= new McuFault(kind, $"El micro {Reference}: {message}", ErrorTail() is { Length: > 0 } tail ? tail : null);
        _ready = false;
        _client?.Dispose();
        _listener.Stop();
        StopChild();
        return false;
    }

    private void StopChild()
    {
        try
        {
            if (_process is not { HasExited: false } child) return;
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static (byte Kind, byte[] Body) Read(Stream s)
    {
        Span<byte> head = stackalloc byte[5];
        s.ReadExactly(head);
        int n = BinaryPrimitives.ReadInt32LittleEndian(head[1..]);
        if (n is < 0 or > 1 << 20) throw new IOException($"mensaje de {n} bytes");
        var body = new byte[n];
        s.ReadExactly(body);
        return (head[0], body);
    }

    private void Reader()
    {
        try
        {
            while (true) _received.Add(Read(_stream!));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException or InvalidOperationException)
        {
            _received.Add((0, []));
        }
    }

    private void Send(char kind, ReadOnlySpan<byte> body)
    {
        var buffer = new byte[5 + body.Length];
        buffer[0] = (byte)kind;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1), body.Length);
        body.CopyTo(buffer.AsSpan(5));
        _stream!.Write(buffer);
    }

    private static byte[] Message(char kind, ReadOnlySpan<byte> body)
    {
        var buffer = new byte[5 + body.Length];
        buffer[0] = (byte)kind;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1), body.Length);
        body.CopyTo(buffer.AsSpan(5));
        return buffer;
    }

    // ---------------------------------------------------------------- entradas

    public bool HasRoom(int records) => true;

    public bool PostPinLevel(ulong t, int gpio, bool level)
    {
        if (gpio is < 0 or > 63) return true;
        Span<byte> b = stackalloc byte[10];
        BinaryPrimitives.WriteUInt64LittleEndian(b, t);
        (b[8], b[9]) = ((byte)gpio, level ? (byte)1 : (byte)0);
        _inputs.Add(Message('P', b));
        return true;
    }

    public bool PostEnLevel(ulong t, bool level)
    {
        Span<byte> b = stackalloc byte[9];
        BinaryPrimitives.WriteUInt64LittleEndian(b, t);
        b[8] = level ? (byte)1 : (byte)0;
        _inputs.Add(Message('E', b));
        return true;
    }

    public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes)
    {
        if (uart is < 0 or > 2) return true;
        var b = new byte[9 + bytes.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(b, t);
        b[8] = (byte)uart;
        bytes.CopyTo(b.AsSpan(9));
        _inputs.Add(Message('S', b));
        return true;
    }

    public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts)
    {
        if (_track.Length < microvolts.Length) _track = new int[microvolts.Length];
        microvolts.CopyTo(_track);
        (_trackT0, _trackDt, _trackCount) = (t0Ns, dtNs, count);
    }

    public void Release(ulong targetNs, CosimLayout.WorldBits flags) => _targetNs = targetNs;

    public bool SupportsBusCalls => true;

    public bool PostBusPins(ulong t, uint kind, ulong mask) => PostBusPinsWide(t, kind, mask);

    public bool PostBusPinsWide(ulong t, uint kind, UInt128 mask)
    {
        if (kind == CosimRecords.BusSpiCs) _spiCs = mask;
        else if (kind == CosimRecords.BusOneWire)
        {
            Span<byte> b = stackalloc byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(b, t);
            BinaryPrimitives.WriteUInt64LittleEndian(b[8..], (ulong)mask);
            _inputs.Add(Message('W', b));
        }
        return true;
    }

    // ---------------------------------------------------------------- la corrida

    public McuRunEnd? Await(IMcuCallHandler calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (Fault is not null || (!_ready && !WaitReady())) return null;
        var clock = Stopwatch.StartNew();
        try
        {
            if (!_running)
            {
                if (_targetNs <= _reachedNs) return new McuRunEnd(_reachedNs, false);
                foreach (var m in _inputs) _stream!.Write(m);
                _inputs.Clear();
                Span<byte> r = stackalloc byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(r, _targetNs);
                Send('R', r);
                _running = true;
            }
            while (true)
            {
                (byte Kind, byte[] Body) m;
                if (_halted)
                {
                    // Parado por gdb: lo que haya llegado se atiende; si no sigue, el mundo espera congelado.
                    if (!_received.TryTake(out m)) return null;
                }
                else if (!_received.TryTake(out m, 250))
                {
                    if (_process is { HasExited: true }) Failed(McuFaultKind.Closed, $"Renode se cerró (código {_process.ExitCode})");
                    if (Fault is not null) return null;
                    continue;
                }
                if (Handle(m.Kind, m.Body, calls) is { } end) return end;
                if (Fault is not null) return null;
                if (_halted) return null;
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or CosimProtocolException or InvalidOperationException)
        {
            Failed(McuFaultKind.Closed, $"se perdió la conexión con Renode ({e.Message})");
            return null;
        }
        finally
        {
            LastRunWall = clock.Elapsed;
        }
    }

    private McuRunEnd? Handle(byte kind, byte[] m, IMcuCallHandler calls)
    {
        if (kind == 0)
        {
            Failed(McuFaultKind.Closed, _process is { HasExited: true } p ? $"Renode se cerró (código {p.ExitCode})" : "Renode cerró la conexión");
            return null;
        }
        ulong t = m.Length >= 8 ? BinaryPrimitives.ReadUInt64LittleEndian(m) : 0;
        switch ((char)kind)
        {
            case 'G':
            {
                var regs = Words(m.AsSpan(9));
                foreach (int g in _pins.Port(m[8], regs)) PinChanged(t, g, calls);
                UpdatePwm(t);
                break;
            }
            case 'T':
                foreach (int g in _pins.Timer(m[8], Words(m.AsSpan(9)))) PinChanged(t, g, calls);
                UpdatePwm(t);
                break;
            case 'U':
            {
                uint baud = BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(9));
                _outs.Add(new Out(t, OutKind.Uart, (uint)(m[8] << 8 | m[13]), default, baud, null));
                break;
            }
            case 'C':
            {
                uint k = BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(8)), a = BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(12)), b = BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(16));
                uint value = Call(t, k, a, b, calls);
                Span<byte> r = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(r, value);
                Send('A', r);
                break;
            }
            case 'N':
                _outs.Add(new Out(t, OutKind.Notice, 0, default, 0, Encoding.UTF8.GetString(m, 8, m.Length - 8)));
                break;
            case 'B':
                (_halted, HaltedNs) = (true, t);
                break;
            case 'K':
                _halted = false;
                break;
            case 'D':
                _running = false;
                _instructions = BinaryPrimitives.ReadUInt64LittleEndian(m.AsSpan(8));
                _runs++;
                _reachedNs = Math.Max(_reachedNs, _targetNs);
                return new McuRunEnd(_reachedNs, false);
            default:
                throw new CosimProtocolException($"mensaje «{(char)kind}» desconocido del puente de Renode");
        }
        return null;
    }

    private static uint[] Words(ReadOnlySpan<byte> b)
    {
        var w = new uint[b.Length / 4];
        for (int i = 0; i < w.Length; i++) w[i] = BinaryPrimitives.ReadUInt32LittleEndian(b[(4 * i)..]);
        return w;
    }

    private void PinChanged(ulong t, int g, IMcuCallHandler calls)
    {
        var state = _pins.State(g);
        _outs.Add(new Out(t, OutKind.Pin, state.Raw, default, 0, null));
        // El CS de un dispositivo SPI le llega en el acto, antes de los bytes que siguen (como en el RP2040).
        if (((_spiCs >> g) & UInt128.One) != 0 && state.Mode == PinMode.GpioOutput)
        {
            _calls++;
            calls.OnCall(t, CosimRecords.CallSpi, 1u << 8 | (uint)g << 16 | (state.Level ? 0 : 1u << 24), 0);
        }
    }

    private void UpdatePwm(ulong t)
    {
        for (int g = 0; g < 64; g++)
        {
            var pwm = _pins.Pwm(g);
            if (pwm is null)
            {
                // Un pin que deja el temporizador: su PWM se apaga.
                if (_pwm.Remove(g, out var was) && was.Active)
                    _outs.Add(new Out(t, OutKind.Pwm, 0, was with { Flags = _pins.State(g).Level ? 2u : 0u, PeriodPs = 0, HighPs = 0 }, 0, null));
                continue;
            }
            if (_pwm.TryGetValue(g, out var last) && last == pwm.Value) continue;
            _pwm[g] = pwm.Value;
            _outs.Add(new Out(t, OutKind.Pwm, 0, pwm.Value, 0, null));
        }
    }

    private uint Call(ulong t, uint kind, uint a, uint b, IMcuCallHandler calls)
    {
        _calls++;
        switch (kind)
        {
            case CosimRecords.CallOneWire:
                return calls.OnCall(t, kind, a, b).Value;
            case CosimRecords.CallI2c:
            {
                // La llamada lleva su ruta actual: las salidas eléctricas pueden seguir en la cola de la corrida.
                int sda = -1, scl = -1;
                for (int g = 0; g < 64; g++)
                {
                    var f = _pins.FunctionOf(g);
                    if (f.Unit != (int)(a & 255)) continue;
                    if (f.Role == Stm32Pins.Role.I2cSda) sda = g;
                    if (f.Role == Stm32Pins.Role.I2cScl) scl = g;
                }
                uint route = CosimRecords.I2cExplicitPins | (uint)(sda + 1) << 8 | (uint)(scl + 1) << 16;
                return calls.OnCall(t, kind, a, (b & 255) | route).Value;
            }
            case CosimRecords.CallSpi:
            {
                var (sck, mosi, miso) = _pins.SpiPins((int)a);
                return calls.OnCall(t, kind, a, (b & 0xFF) | (uint)(sck + 1) << 8 | (uint)(mosi + 1) << 16 | (uint)(miso + 1) << 24).Value;
            }
            case 0x100:
                _adc++;
                return Adc(t, (int)a);
            default:
                return 0;
        }
    }

    // ---------------------------------------------------------------- ADC

    /// <summary>Los canales del ADC: PA0–PA7 (0–7), PB0 y PB1 (8 y 9) y, en el F401, PC0–PC5 (10–15).</summary>
    public static int ChannelGpio(int channel) => channel switch
    {
        <= 7 => channel,
        8 or 9 => channel + 8,
        <= 15 => 32 + channel - 10,
        _ => -1,
    };

    /// <summary>La cuenta de 12 bits del canal en <paramref name="t"/>: la tensión del pin en la pista sobre VDDA.</summary>
    private uint Adc(ulong t, int channel)
    {
        double vdda = Track(_family.AnalogGpios.Count - 1, t);
        if (double.IsNaN(vdda) || vdda < 1) vdda = 3.3;
        double v = InternalVolts(_family, channel) ?? Track(Row(channel), t);
        if (double.IsNaN(v))
        {
            int g = ChannelGpio(channel);
            if (g >= 0 && _floatingWarned.Add(g)) _outs.Add(new Out(t, OutKind.Notice, 0, default, 0, $"ADC en {McuFamily.Stm32Label(g)} al aire: lee 0"));
            return 0;
        }
        return (uint)Math.Clamp(Math.Round(v / vdda * 4095), 0, 4095);
    }

    /// <summary>
    /// Los canales internos: el sensor de temperatura a 25 °C (V25 de la hoja: 1,43 V en el canal 16 del F103; 0,76 V en el 18 del F401,
    /// RM0368 §11.10, compartido con VBAT) y la referencia interna (canal 17). Null si el canal es de un pin.
    /// </summary>
    public static double? InternalVolts(McuFamily family, int channel) => channel switch
    {
        16 when family == McuFamily.Stm32F1 => 1.43,
        18 when family == McuFamily.Stm32F4 => 0.76,
        17 => family == McuFamily.Stm32F1 ? 1.20 : 1.21,
        _ => null,
    };

    private int Row(int channel)
    {
        int g = ChannelGpio(channel);
        for (int i = 0; i < _family.AnalogGpios.Count; i++) if (_family.AnalogGpios[i] == g) return i;
        return -1;
    }

    private double Track(int row, ulong ns)
    {
        if (row < 0 || _trackCount == 0 || row >= CosimLayout.AnalogPins) return double.NaN;
        double x = _trackDt == 0 ? 0 : ((double)ns - _trackT0) / _trackDt;
        int i = (int)Math.Clamp(Math.Floor(x), 0, _trackCount - 1), j = Math.Min(i + 1, _trackCount - 1);
        int a = _track[row * _trackCount + i], b = _track[row * _trackCount + j];
        if (a == int.MinValue || b == int.MinValue) return double.NaN;
        double f = Math.Clamp(x - i, 0, 1);
        return (a + (b - a) * f) * 1e-6;
    }

    public bool ReadOutputs(IMcuOutputSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Span<byte> one = stackalloc byte[1];
        foreach (var o in _outs)
        {
            switch (o.Kind)
            {
                case OutKind.Pin: sink.OnPinState(o.Ns, new PinState(o.Raw)); break;
                case OutKind.Pwm: sink.OnPwm(o.Ns, o.Pwm); break;
                case OutKind.Uart:
                    one[0] = (byte)o.Raw;
                    sink.OnUartTx(o.Ns, (int)(o.Raw >> 8), o.Baud, CosimRecords.FrameNs(o.Baud), one);
                    break;
                case OutKind.Notice: sink.OnNotice(o.Ns, 0, o.Text!); break;
            }
        }
        _outs.Clear();
        return true;
    }

    // ---------------------------------------------------------------- depurador

    public bool SupportsDebug => _options.Debug;

    public bool Halted => _halted;

    public ulong HaltedNs { get; private set; }

    public bool PostDebugBreak(ulong t)
    {
        if (!_options.Debug) return false;
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, t);
        _inputs.Add(Message('Y', b));
        return true;
    }

    public bool PostPinBreaks(ulong t, ulong fall, ulong rise) => PostPinBreaksWide(t, fall, rise);

    public bool PostPinBreaksWide(ulong t, UInt128 fall, UInt128 rise)
    {
        if (!_options.Debug) return false;
        Span<byte> b = stackalloc byte[24];
        BinaryPrimitives.WriteUInt64LittleEndian(b, t);
        BinaryPrimitives.WriteUInt64LittleEndian(b[8..], (ulong)fall);
        BinaryPrimitives.WriteUInt64LittleEndian(b[16..], (ulong)rise);
        _inputs.Add(Message('X', b));
        return true;
    }

    // ---------------------------------------------------------------- cierre

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_stream is not null && !_running) Send('Q', []);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
        }
        try
        {
            if (_process is { HasExited: false } p && !p.WaitForExit(_running ? 0 : 2000))
            {
                p.Kill(entireProcessTree: true);
                // Sin esperar, Renode aún tiene abierto el puente compilado y la carpeta no se borra.
                p.WaitForExit(5000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        _client?.Dispose();
        _listener.Stop();
        _process?.Dispose();
        try
        {
            if (Directory.Exists(_work)) Directory.Delete(_work, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Con qué se abre un STM32 en Renode.</summary>
public sealed record RenodeMcuOptions(string Elf, McuFamily Family)
{
    /// <summary>El renode.exe (de <see cref="RenodeLocator.Find"/>).</summary>
    public string? Renode { get; init; } = RenodeLocator.Find();

    /// <summary>La carpeta con el puente y las placas (renode\ junto al programa).</summary>
    public string Files { get; init; } = RenodeLocator.Files;

    /// <summary>Donde se crea la carpeta de cada corrida (se borra al cerrar).</summary>
    public string WorkFolder { get; init; } = Path.Combine(Path.GetTempPath(), "unicomp-renode");

    public bool Debug { get; init; }

    /// <summary>El cuanto de Renode (s): cada cuánto se sincronizan sus relojes; los sellos de los pines no dependen de él.</summary>
    public double QuantumSeconds { get; init; } = 0.0001;

    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Para meter el proceso en el Job Object de la App (muere con Unicomp).</summary>
    public Action<Process>? Started { get; init; }
}

/// <summary>
/// Dónde está Renode: <c>UNICOMP_RENODE</c> (el exe), o el <c>renode*\renode.exe</c> de <c>renode\</c> dentro de <c>UNICOMP_ENTORNO</c> o de
/// un <c>.entorno</c> buscado hacia arriba desde el programa.
/// </summary>
public static class RenodeLocator
{
    public static string Files => Path.Combine(AppContext.BaseDirectory, "renode");

    public static string? Find(string? entorno = null, string? start = null)
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_RENODE") is { Length: > 0 } set && File.Exists(set)) return set;
        var roots = new List<string>();
        entorno ??= Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
        if (!string.IsNullOrWhiteSpace(entorno)) roots.Add(Path.Combine(entorno.Trim(), "renode"));
        for (var dir = new DirectoryInfo(start ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent) roots.Add(Path.Combine(dir.FullName, ".entorno", "renode"));
        foreach (string root in roots.Where(Directory.Exists))
        {
            if (File.Exists(Path.Combine(root, "renode.exe"))) return Path.Combine(root, "renode.exe");
            if (Directory.EnumerateDirectories(root, "renode*").Select(d => Path.Combine(d, "renode.exe")).OrderDescending(StringComparer.Ordinal).FirstOrDefault(File.Exists) is { } exe) return exe;
        }
        return null;
    }
}
