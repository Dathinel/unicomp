// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// El puente de Unicomp dentro de Renode (ronda F11, diseno-micros-fisica.md §2.1 y «Resultado de F11»). Renode lo compila al
// cargarlo («include @unicomp_puente.cs»). Lleva el micro en paso cerrado con el mundo por un socket TCP a 127.0.0.1: Unicomp manda
// las entradas con su sello y el instante hasta el que corre; aquí se corre con RunFor y se devuelven las fotos de los puertos y de
// los temporizadores, la UART y las llamadas síncronas (I²C, SPI, 1-Wire y ADC), que Unicomp atiende en el acto. Lo eléctrico (qué modo
// tiene cada pin, qué PWM sale) lo decodifica Unicomp; aquí solo se leen registros. También van aquí los modelos que Renode no trae
// para estas placas: el RCC del F1, el ADC (F1 y F4), el I²C v1 y el SPI v1 por llamadas.
// Licencia: GPLv3 como el resto de Unicomp; corre dentro de Renode (MIT) como un script del usuario.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Antmicro.Renode.Core;
using Antmicro.Renode.Peripherals.Bus;
using Antmicro.Renode.Peripherals.CPU;
using Antmicro.Renode.Peripherals.GPIOPort;
using Antmicro.Renode.Peripherals.UART;
using Antmicro.Renode.Time;

namespace Antmicro.Renode.Peripherals.Unicomp
{
    /// <summary>El puente: un receptor de los pines de los puertos (número = puerto·16 + pin) y el socket con Unicomp.</summary>
    public sealed class Puente : IDoubleWordPeripheral, IKnownSize, IGPIOReceiver
    {
        public const int Version = 3;
        public static Puente Instancia;
        public event Action ReintentarBuses;

        // Mensajes (u8 tipo, u32 largo, carga). Hacia Unicomp: H hola, G foto de un puerto, T foto de un temporizador, U byte de UART,
        // C llamada, D corrida hecha, B parado por el depurador, K sigue, N aviso. Desde Unicomp: P pin, S UART, E reinicio, W máscara 1-Wire, R correr, A respuesta, Q salir.
        private readonly IMachine _machine;
        private readonly object _escritura = new object();
        private TcpClient _cliente;
        private NetworkStream _red;
        private ICPU _cpu;
        private int _serie;
        private ulong[] _puertos = new ulong[0];
        private ulong[] _temporizadores = new ulong[0];
        private uint[][] _fotosPuerto, _fotosTemporizador;
        private readonly List<IUART> _uarts = new List<IUART>();
        private readonly List<ulong> _rxLibre = new List<ulong>();
        private readonly List<IGPIOReceiver> _entradas = new List<IGPIOReceiver>();
        private bool _parado, _enReinicio;
        private Thread _vigia;
        private volatile bool _corriendo, _fin;

        public Puente(IMachine machine)
        {
            _machine = machine;
            Instancia = this;
        }

        public long Size => 4;
        public uint ReadDoubleWord(long offset) => Version;
        public void WriteDoubleWord(long offset, uint value) { }
        public void Reset()
        {
            _oneWireLow = 0;
            Array.Clear(_oneWireSince, 0, _oneWireSince.Length);
            Array.Clear(_oneWireStart, 0, _oneWireStart.Length);
            Array.Clear(_oneWireEnd, 0, _oneWireEnd.Length);
        }

        private ulong Ahora => _machine.ElapsedVirtualTime.TimeElapsed.TotalNanoseconds;

        /// <summary>Llamado desde el script: serie 1 (F1) o 4 (F4), las UART en el orden del monitor y el puerto de Unicomp.</summary>
        public void Conectar(int puerto, int serie, string uarts)
        {
            string secreto = Environment.GetEnvironmentVariable("UNICOMP_SESSION") ?? "";
            Environment.SetEnvironmentVariable("UNICOMP_SESSION", null);
            _serie = serie;
            _puertos = serie == 1
                ? new ulong[] { 0x40010800, 0x40010C00, 0x40011000, 0x40011400 }
                : new ulong[] { 0x40020000, 0x40020400, 0x40020800, 0x40020C00 };
            _temporizadores = serie == 1
                ? new ulong[] { 0x40012C00, 0x40000000, 0x40000400, 0x40000800 }
                : new ulong[] { 0x40010000, 0x40000000, 0x40000400, 0x40000800, 0x40000C00, 0x40014000, 0x40014400, 0x40014800 };
            _fotosPuerto = new uint[_puertos.Length][];
            _fotosTemporizador = new uint[_temporizadores.Length][];
            string[] nombres = { "gpioPortA", "gpioPortB", "gpioPortC", "gpioPortD" };
            foreach (var n in nombres)
            {
                IGPIOReceiver p;
                _entradas.Add(_machine.TryGetByName("sysbus." + n, out p) ? p : null);
            }
            foreach (var n in uarts.Split(','))
            {
                IUART u;
                if (!_machine.TryGetByName("sysbus." + n.Trim(), out u)) throw new ArgumentException("no hay " + n);
                int indice = _uarts.Count;
                u.CharReceived += b => UartTx(indice, b);
                _uarts.Add(u);
                _rxLibre.Add(0);
            }
            _cpu = _machine.SystemBus.GetCPUs().First();
            ReinicioDePuertos();
            InstalarOneWire();
            _cliente = new TcpClient();
            _cliente.NoDelay = true;
            _cliente.Connect("127.0.0.1", puerto);
            _red = _cliente.GetStream();
            var hola = new MemoryStream();
            var w = new BinaryWriter(hola);
            w.Write(Version);
            w.Write(serie);
            if (secreto.Length != 64) throw new ArgumentException("secreto de sesión inválido");
            for (int i = 0; i < 64; i += 2) w.Write(Convert.ToByte(secreto.Substring(i, 2), 16));
            Enviar((byte)'H', hola.ToArray());
            new Thread(Control) { IsBackground = true, Name = "Unicomp" }.Start();
            _vigia = new Thread(Vigia) { IsBackground = true, Name = "Unicomp vigía" };
            _vigia.Start();
        }

        // ---------------------------------------------------------------- envío y llamadas

        private void Enviar(byte tipo, byte[] carga)
        {
            lock (_escritura)
            {
                var cabecera = new byte[5];
                cabecera[0] = tipo;
                BitConverter.GetBytes(carga.Length).CopyTo(cabecera, 1);
                _red.Write(cabecera, 0, 5);
                _red.Write(carga, 0, carga.Length);
                _red.Flush();
            }
        }

        private static void Leer(Stream s, byte[] b, int n)
        {
            int leidos = 0;
            while (leidos < n)
            {
                int k = s.Read(b, leidos, n - leidos);
                if (k <= 0) throw new EndOfStreamException();
                leidos += k;
            }
        }

        private byte[] Recibir(out byte tipo)
        {
            var cabecera = new byte[5];
            Leer(_red, cabecera, 5);
            tipo = cabecera[0];
            var carga = new byte[BitConverter.ToInt32(cabecera, 1)];
            Leer(_red, carga, carga.Length);
            return carga;
        }

        /// <summary>Una llamada síncrona (desde el hilo de la CPU): Unicomp contesta en el acto con un u32.</summary>
        public uint Llamar(uint tipo, uint a, uint b)
        {
            if (_red == null) return tipo == 1 ? 1u : 0xFFu;
            if (tipo == 1 || tipo == 2)
                for (int i = 0; i < _puertos.Length; i++) FotoPuerto(i, true);
            var carga = new byte[20];
            BitConverter.GetBytes(Ahora).CopyTo(carga, 0);
            BitConverter.GetBytes(tipo).CopyTo(carga, 8);
            BitConverter.GetBytes(a).CopyTo(carga, 12);
            BitConverter.GetBytes(b).CopyTo(carga, 16);
            lock (_escritura)
            {
                Enviar((byte)'C', carga);
                byte t;
                var r = Recibir(out t);
                if (t != (byte)'A') throw new InvalidDataException("se esperaba la respuesta de la llamada");
                return BitConverter.ToUInt32(r, 0);
            }
        }

        public void Aviso(string texto)
        {
            var b = Encoding.UTF8.GetBytes(texto);
            var carga = new byte[8 + b.Length];
            BitConverter.GetBytes(Ahora).CopyTo(carga, 0);
            b.CopyTo(carga, 8);
            Enviar((byte)'N', carga);
        }

        private void UartTx(int uart, byte b)
        {
            var carga = new byte[14];
            BitConverter.GetBytes(Ahora).CopyTo(carga, 0);
            carga[8] = (byte)uart;
            BitConverter.GetBytes(_uarts[uart].BaudRate).CopyTo(carga, 9);
            carga[13] = b;
            Enviar((byte)'U', carga);
        }

        // ---------------------------------------------------------------- fotos

        public void OnGPIO(int number, bool value)
        {
            Flanco(number, value);
            int puerto = number / 16;
            if (puerto < _puertos.Length) FotoPuerto(puerto, false);
        }

        private uint[] LeerPuerto(int i)
        {
            ulong b = _puertos[i];
            var s = _machine.SystemBus;
            return _serie == 1
                // El quinto es el MAPR del AFIO (los remapeos del I2C1, la USART1 y el SPI1).
                ? new[] { s.ReadDoubleWord(b), s.ReadDoubleWord(b + 4), s.ReadDoubleWord(b + 8), s.ReadDoubleWord(b + 12), s.ReadDoubleWord(0x40010004) }
                : new[] { s.ReadDoubleWord(b), s.ReadDoubleWord(b + 4), s.ReadDoubleWord(b + 0x0C), s.ReadDoubleWord(b + 0x10), s.ReadDoubleWord(b + 0x14),
                    s.ReadDoubleWord(b + 0x20), s.ReadDoubleWord(b + 0x24) };
        }

        private void FotoPuerto(int i, bool siCambio)
        {
            var regs = LeerPuerto(i);
            if (siCambio && _fotosPuerto[i] != null && _fotosPuerto[i].SequenceEqual(regs)) return;
            _fotosPuerto[i] = regs;
            Foto((byte)'G', i, regs);
        }

        private static readonly int[] RegistrosTemporizador = { 0x00, 0x18, 0x1C, 0x20, 0x28, 0x2C, 0x34, 0x38, 0x3C, 0x40, 0x44 };

        private void FotoTemporizadores()
        {
            var s = _machine.SystemBus;
            for (int i = 0; i < _temporizadores.Length; i++)
            {
                var regs = RegistrosTemporizador.Select(o => s.ReadDoubleWord(_temporizadores[i] + (ulong)o)).ToArray();
                if (_fotosTemporizador[i] != null && _fotosTemporizador[i].SequenceEqual(regs)) continue;
                _fotosTemporizador[i] = regs;
                Foto((byte)'T', i, regs);
            }
        }

        private void Foto(byte tipo, int indice, uint[] regs)
        {
            var carga = new byte[9 + 4 * regs.Length];
            BitConverter.GetBytes(Ahora).CopyTo(carga, 0);
            carga[8] = (byte)indice;
            for (int k = 0; k < regs.Length; k++) BitConverter.GetBytes(regs[k]).CopyTo(carga, 9 + 4 * k);
            Enviar(tipo, carga);
        }

        // ---------------------------------------------------------------- 1-Wire por software

        private ulong _oneWireMask, _oneWireLow;
        private readonly ulong[] _oneWireSince = new ulong[64];
        private readonly ulong[] _oneWireStart = new ulong[64];
        private readonly ulong[] _oneWireEnd = new ulong[64];

        private void InstalarOneWire()
        {
            for (int i = 0; i < _entradas.Count; i++)
            {
                var peripheral = _entradas[i] as IBusPeripheral;
                if (peripheral == null) continue;
                int port = i;
                _machine.SystemBus.SetHookBeforePeripheralWrite<uint>(peripheral,
                    (value, offset) => EscribirOneWire(port, value, offset), null);
                _machine.SystemBus.SetHookAfterPeripheralRead<uint>(peripheral,
                    (value, offset) => LeerOneWire(port, value, offset), null);
            }
        }

        private void MascaraOneWire(ulong mask)
        {
            ulong changed = _oneWireMask ^ mask;
            _oneWireMask = mask;
            _oneWireLow &= ~changed;
            for (int g = 0; g < 64; g++)
                if ((changed & (1UL << g)) != 0)
                    _oneWireSince[g] = _oneWireStart[g] = _oneWireEnd[g] = 0;
        }

        private uint EscribirOneWire(int port, uint value, long offset)
        {
            uint mask = (uint)(_oneWireMask >> (16 * port)) & 0xFFFF;
            if (mask == 0) return value;
            // El hook es anterior a la escritura: aplicar a la foto únicamente el registro que está por cambiar.
            // No se inyecta la respuesta con OnGPIO: el F1 copiaría esa entrada al latch ODR del maestro.
            bool config = _serie == 1 ? offset == 0 || offset == 4 : offset == 0;
            long odrOffset = _serie == 1 ? 0x0C : 0x14;
            long bsrrOffset = _serie == 1 ? 0x10 : 0x18;
            bool brr = _serie == 1 && offset == 0x14;
            if (!config && offset != odrOffset && offset != bsrrOffset && !brr) return value;
            var regs = LeerPuerto(port);
            int odrIndex = _serie == 1 ? 3 : 4;
            if (config) regs[offset == 0 ? 0 : 1] = value;
            else if (offset == odrOffset) regs[odrIndex] = value;
            else if (brr) regs[odrIndex] &= ~value;
            else regs[odrIndex] = (regs[odrIndex] & ~(value >> 16)) | (value & 0xFFFF);

            ulong now = Ahora;
            for (int pin = 0; pin < 16; pin++)
            {
                if ((mask & (1u << pin)) == 0) continue;
                int g = port * 16 + pin;
                uint mode = _serie == 1 ? (regs[pin / 8] >> (4 * (pin % 8))) & 15 : (regs[0] >> (2 * pin)) & 3;
                bool output = _serie == 1 ? (mode & 3) != 0 && (mode & 8) == 0 : mode == 1;
                bool low = output && (regs[odrIndex] & (1u << pin)) == 0;
                ulong bit = 1UL << g;
                if (low == ((_oneWireLow & bit) != 0)) continue;
                _oneWireLow ^= bit;
                uint response;
                if (low)
                {
                    _oneWireSince[g] = now;
                    response = Llamar(3, (uint)g, 0);
                }
                else response = Llamar(3, (uint)g | 1u << 8, (uint)Math.Min(now - _oneWireSince[g], uint.MaxValue));
                if ((response & 1) == 0) continue;
                _oneWireStart[g] = now + ((response >> 8) & 0xFFF) * 1000UL;
                _oneWireEnd[g] = _oneWireStart[g] + ((response >> 20) & 0xFFF) * 1000UL;
            }
            return value;
        }

        private uint LeerOneWire(int port, uint value, long offset)
        {
            if (offset != (_serie == 1 ? 8 : 0x10)) return value;
            uint mask = (uint)(_oneWireMask >> (16 * port)) & 0xFFFF;
            if (mask == 0) return value;
            ulong now = Ahora;
            for (int pin = 0; pin < 16; pin++)
            {
                uint bit = 1u << pin;
                if ((mask & bit) == 0) continue;
                int g = port * 16 + pin;
                bool low = (_oneWireLow & (1UL << g)) != 0 || (now >= _oneWireStart[g] && now < _oneWireEnd[g]);
                value = low ? value & ~bit : value | bit;
            }
            return value;
        }

        // ---------------------------------------------------------------- corridas

        private ulong _niveles, _paradaBaja, _paradaSube;

        /// <summary>Para la CPU como lo hace gdb (gdb recibe la parada y Unicomp congela el mundo).</summary>
        private void Parar()
        {
            var cpu = _cpu as TranslationCPU;
            if (cpu == null) return;
            // EnterSingleStepModeSafely solo vale en el hilo de la CPU (una salida que cambia); desde el de control (Pausar, el flanco de
            // una entrada) se pasa a paso a paso como hace el monitor, y la CPU para en su siguiente instrucción.
            ICPU actual;
            if (_machine.SystemBus.TryGetCurrentCPU(out actual) && actual == _cpu) cpu.EnterSingleStepModeSafely(new HaltArguments(HaltReason.Pause, cpu));
            else cpu.ExecutionMode = ExecutionMode.SingleStep;
        }

        private readonly List<Tuple<ulong, Action>> _pendientes = new List<Tuple<ulong, Action>>();

        private void Control()
        {
            try
            {
                var emulacion = EmulationManager.Instance.CurrentEmulation;
                // El arranque: lo que el programa dejó en los puertos antes de la primera corrida.
                for (int i = 0; i < _puertos.Length; i++) FotoPuerto(i, false);
                while (!_fin)
                {
                    byte tipo;
                    var m = Recibir(out tipo);
                    switch ((char)tipo)
                    {
                        case 'W':
                        {
                            ulong t = BitConverter.ToUInt64(m, 0), mask = BitConverter.ToUInt64(m, 8);
                            _pendientes.Add(Tuple.Create(t, (Action)(() => MascaraOneWire(mask))));
                            break;
                        }
                        case 'P':
                        {
                            ulong t = BitConverter.ToUInt64(m, 0);
                            int pin = m[8], nivel = m[9];
                            _pendientes.Add(Tuple.Create(t, (Action)(() => Entrada(pin, nivel != 0))));
                            break;
                        }
                        case 'S':
                        {
                            ulong t = BitConverter.ToUInt64(m, 0);
                            int uart = m[8];
                            if (uart >= _uarts.Count || m.Length == 9) break;
                            t = Math.Max(t, _rxLibre[uart]);
                            uint baud = _uarts[uart].BaudRate;
                            ulong frame = baud == 0 ? 0 : (10_000_000_000UL + baud - 1) / baud;
                            for (int i = 9; i < m.Length; i++)
                            {
                                byte value = m[i];
                                _pendientes.Add(Tuple.Create(t + (ulong)(i - 9) * frame, (Action)(() => _uarts[uart].WriteChar(value))));
                            }
                            _rxLibre[uart] = t + (ulong)(m.Length - 9) * frame;
                            break;
                        }
                        case 'E':
                        {
                            ulong t = BitConverter.ToUInt64(m, 0);
                            bool nivel = m[8] != 0;
                            _pendientes.Add(Tuple.Create(t, (Action)(() => Reinicio(nivel))));
                            break;
                        }
                        case 'R':
                        {
                            ulong objetivo = BitConverter.ToUInt64(m, 0);
                            _corriendo = true;
                            ReintentarBuses?.Invoke();
                            foreach (var p in _pendientes.Where(x => x.Item1 <= objetivo).OrderBy(x => x.Item1).ToList())
                            {
                                if (p.Item1 > Ahora && p.Item1 <= objetivo) emulacion.RunFor(TimeInterval.FromNanoseconds(p.Item1 - Ahora));
                                p.Item2();
                                _pendientes.Remove(p);
                            }
                            if (objetivo > Ahora) emulacion.RunFor(TimeInterval.FromNanoseconds(objetivo - Ahora));
                            _corriendo = false;
                            for (int i = 0; i < _puertos.Length; i++) FotoPuerto(i, true);
                            FotoTemporizadores();
                            var fin = new byte[16];
                            BitConverter.GetBytes(Ahora).CopyTo(fin, 0);
                            BitConverter.GetBytes(_cpu.ExecutedInstructions).CopyTo(fin, 8);
                            Enviar((byte)'D', fin);
                            break;
                        }
                        case 'X':
                        {
                            ulong t = BitConverter.ToUInt64(m, 0);
                            ulong baja = BitConverter.ToUInt64(m, 8), sube = BitConverter.ToUInt64(m, 16);
                            _pendientes.Add(Tuple.Create(t, (Action)(() => { _paradaBaja = baja; _paradaSube = sube; })));
                            break;
                        }
                        case 'Y':
                        {
                            ulong t = BitConverter.ToUInt64(m, 0);
                            _pendientes.Add(Tuple.Create(t, (Action)Parar));
                            break;
                        }
                        case 'Q':
                            _fin = true;
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is EndOfStreamException || e is ObjectDisposedException || e is SocketException)
            {
            }
            catch (Exception e)
            {
                // Un fallo de Renode o del puente: a la salida de errores, que Unicomp enseña como detalle del fallo.
                Console.Error.WriteLine("unicomp: " + e);
                Environment.Exit(3);
            }
            _fin = true;
            // Sin Unicomp no hay mundo: Renode se cierra.
            Environment.Exit(0);
        }

        /// <summary>Puntos de parada por pin: el flanco del nivel del pin (de salida o de entrada) para la CPU como uno de gdb.</summary>
        private void Flanco(int numero, bool nivel)
        {
            if (numero >= 64) return;
            bool antes = ((_niveles >> numero) & 1) != 0;
            if (nivel == antes) return;
            _niveles ^= 1UL << numero;
            if ((((nivel ? _paradaSube : _paradaBaja) >> numero) & 1) != 0) Parar();
        }

        private void Entrada(int numero, bool nivel)
        {
            // El puerto de Renode no avisa a sus conexiones de lo que entra: el flanco de una entrada se mira aquí.
            Flanco(numero, nivel);
            int puerto = numero / 16;
            if (puerto < _entradas.Count && _entradas[puerto] != null) _entradas[puerto].OnGPIO(numero % 16, nivel);
        }

        /// <summary>El F1 de Renode deja CRL y CRH a 0 (analógicas) al reiniciar; el chip los deja en 0x44444444 (entradas flotantes, RM0008 §9.2.1).</summary>
        private void ReinicioDePuertos()
        {
            if (_serie != 1) return;
            foreach (var b in _puertos)
            {
                _machine.SystemBus.WriteDoubleWord(b, 0x44444444);
                _machine.SystemBus.WriteDoubleWord(b + 4, 0x44444444);
            }
        }

        /// <summary>El pin de reinicio: bajo deja la CPU parada; al subir, el chip arranca de nuevo desde su tabla de vectores.</summary>
        private void Reinicio(bool nivel)
        {
            if (!nivel && !_enReinicio)
            {
                _enReinicio = true;
                _cpu.IsHalted = true;
            }
            else if (nivel && _enReinicio)
            {
                _enReinicio = false;
                // El reinicio se hace en el siguiente punto sincronizado: los puertos del F1 se arreglan después.
                _machine.RequestResetInSafeState(ReinicioDePuertos, null);
                _cpu.IsHalted = false;
            }
        }

        /// <summary>Mira si gdb paró o soltó la CPU durante una corrida y se lo dice a Unicomp (el mundo se congela con el micro).</summary>
        private void Vigia()
        {
            while (!_fin)
            {
                Thread.Sleep(5);
                if (!_corriendo || _enReinicio) continue;
                // gdb para la CPU dejándola en paso a paso (al conectarse, en un punto de parada o con Ctrl+C).
                bool parado = ((TranslationCPU)_cpu).ExecutionMode == ExecutionMode.SingleStep;
                if (parado == _parado) continue;
                _parado = parado;
                var carga = new byte[8];
                BitConverter.GetBytes(Ahora).CopyTo(carga, 0);
                try
                {
                    Enviar(parado ? (byte)'B' : (byte)'K', carga);
                }
                catch (IOException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>El RCC del STM32F1 (RM0008 §7.3) lo justo para que el HAL arranque: cada ON tiene su RDY y SWS sigue a SW.</summary>
    public sealed class Stm32F1Rcc : IDoubleWordPeripheral, IKnownSize
    {
        private readonly uint[] _r = new uint[16];
        private readonly IMachine _machine;

        public Stm32F1Rcc(IMachine machine) { _machine = machine; Reset(); }

        public long Size => 0x400;

        public void Reset()
        {
            Array.Clear(_r, 0, _r.Length);
            _r[0] = 0x0000_0083;
            _r[9] = 0x0C00_0000;
        }

        public uint ReadDoubleWord(long offset)
        {
            int i = (int)(offset / 4);
            return i < _r.Length ? _r[i] : 0;
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            int i = (int)(offset / 4);
            if (i >= _r.Length) return;
            switch (i)
            {
                case 0:
                    // HSION→HSIRDY, HSEON→HSERDY, PLLON→PLLRDY.
                    value &= ~((1u << 1) | (1u << 17) | (1u << 25));
                    if ((value & 1) != 0) value |= 1u << 1;
                    if ((value & (1u << 16)) != 0) value |= 1u << 17;
                    if ((value & (1u << 24)) != 0) value |= 1u << 25;
                    break;
                case 1:
                    value = (value & ~0xCu) | ((value & 3) << 2);
                    break;
                case 3:
                case 4:
                    ResetPeripherals(i == 3, value & ~_r[i]);
                    break;
                case 8:
                    value = (value & ~2u) | ((value & 1) << 1);
                    break;
                case 9:
                    value = (value & ~2u) | ((value & 1) << 1);
                    break;
            }
            _r[i] = value;
        }

        // RM0008 §7.3.5/6: RCC_APB2RSTR y RCC_APB1RSTR, para los periféricos presentes en la plataforma.
        private void ResetPeripherals(bool apb2, uint bits)
        {
            var names = apb2
                ? new Dictionary<int, string> { {0, "afio"}, {2, "gpioPortA"}, {3, "gpioPortB"}, {4, "gpioPortC"}, {5, "gpioPortD"},
                    {6, "gpioPortE"}, {7, "gpioPortF"}, {8, "gpioPortG"}, {9, "adc1"}, {10, "adc2"}, {11, "timer1"}, {12, "spi1"}, {14, "usart1"} }
                : new Dictionary<int, string> { {0, "timer2"}, {1, "timer3"}, {2, "timer4"}, {14, "spi2"}, {17, "usart2"}, {18, "usart3"},
                    {21, "i2c1"}, {22, "i2c2"} };
            foreach (var pair in names)
            {
                if ((bits & (1u << pair.Key)) == 0) continue;
                IPeripheral peripheral;
                if (!_machine.TryGetByName("sysbus." + pair.Value, out peripheral)) continue;
                peripheral.Reset();
                // El modelo GPIO del F1 necesita restaurar también CRL/CRH (RM0008 §9.2.1).
                if (apb2 && pair.Key >= 2 && pair.Key <= 8)
                {
                    // Pasar por los hooks GPIO comunica también la liberación del maestro 1-Wire.
                    ulong address = 0x40010800UL + (uint)(pair.Key - 2) * 0x400;
                    _machine.SystemBus.WriteDoubleWord(address, 0x44444444);
                    _machine.SystemBus.WriteDoubleWord(address + 4, 0x44444444);
                }
            }
        }
    }

    /// <summary>
    /// El ADC de los STM32 F1 (RM0008 §11) y F4 (RM0368 §11), conversiones regulares por software: el valor lo da Unicomp con la pista
    /// analógica del instante (llamada 0x100, canal en a; devuelve la cuenta de 12 bits). La conversión acaba en el acto.
    /// shortcut: sin el tiempo de muestreo ni la secuencia de varios canales, el DMA ni los inyectados; si un programa los usa, ampliarlo.
    /// </summary>
    // El código del núcleo lee y escribe algunos registros de 8 y 16 bits (los DR del SPI con LL_SPI_TransmitData8): Renode los traduce.
    [AllowedTranslations(AllowedTranslation.ByteToDoubleWord | AllowedTranslation.WordToDoubleWord)]
    public sealed class Stm32Adc : IDoubleWordPeripheral, IKnownSize
    {
        private readonly int _serie;
        private readonly uint[] _r = new uint[0x100];
        private bool _avisado;

        public Stm32Adc(int serie)
        {
            _serie = serie;
            IRQ = new GPIO();
        }

        public GPIO IRQ { get; private set; }

        public long Size => 0x400;

        public void Reset()
        {
            Array.Clear(_r, 0, _r.Length);
            IRQ.Unset();
        }

        public uint ReadDoubleWord(long offset)
        {
            int i = (int)(offset / 4);
            if (i >= _r.Length) return 0;
            if (i == 0x13)
            {
                // Leer DR borra EOC.
                _r[0] &= ~2u;
                Irq();
            }
            return _r[i];
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            int i = (int)(offset / 4);
            if (i >= _r.Length) return;
            if (i == 0)
            {
                // SR: los bits se borran escribiendo 0.
                _r[0] &= value;
                Irq();
                return;
            }
            uint previous = _r[i];
            _r[i] = value;
            if (i != 2) return;
            bool adon = (value & 1) != 0;
            if (_serie == 1)
            {
                // CAL y RSTCAL acaban en el acto.
                _r[2] &= ~(0xCu);
                bool sw = (value & (1u << 22)) != 0 && (value & (1u << 20)) != 0 && ((value >> 17) & 7) == 7;
                _r[2] &= ~(1u << 22);
                // RM0008 §11.12.3: escribir ADON otra vez inicia si no cambia ningún otro bit de CR2.
                bool secondAdon = (previous & 1) != 0 && previous == value;
                if (adon && (sw || secondAdon)) Convertir();
            }
            else
            {
                bool sw = (value & (1u << 30)) != 0;
                _r[2] &= ~(1u << 30);
                if (adon && sw) Convertir();
            }
            if ((value & (1u << 8)) != 0 && !_avisado)
            {
                _avisado = true;
                Puente.Instancia?.Aviso("El ADC con DMA no se emula: la conversión queda en ADC_DR");
            }
        }

        private void Convertir()
        {
            int canal = (int)(_r[0x0D] & 0x1F);
            // Compatibilidad explícita: el HAL de ST para STM32F401xE usa TEMPSENSOR=16,
            // mientras RM0368 §11.9 figura 38 señala IN18. Mantener IN18 y aceptar el alias
            // que usa analogRead(ATEMP), solo con TSVREFE habilitado en ADC_CCR.
            if (_serie == 4 && canal == 16 && (_r[0xC1] & (1u << 23)) != 0) canal = 18;
            uint cuenta = Puente.Instancia?.Llamar(0x100, (uint)canal, 0) ?? 0;
            if (_serie == 4)
            {
                int bits = 12 - 2 * (int)((_r[1] >> 24) & 3);
                cuenta >>= 12 - bits;
            }
            bool izquierda = (_r[2] & (1u << 11)) != 0;
            // A la izquierda (RM0368 §11.9): 12, 10 y 8 bits hasta el bit 15; los de 6, hasta el 7 del byte bajo.
            int ancho = _serie == 4 ? 12 - 2 * (int)((_r[1] >> 24) & 3) : 12;
            _r[0x13] = izquierda ? cuenta << (ancho == 6 ? 2 : 16 - ancho) : cuenta;
            _r[0] |= 2 | (1u << 4);
            Irq();
        }

        private void Irq() => IRQ.Set((_r[0] & 2) != 0 && (_r[1] & (1u << 5)) != 0);
    }

    /// <summary>
    /// El I²C v1 de los STM32 F1 y F4 (RM0008 §26, RM0368 §18) en maestro, lo que piden el HAL y Wire (por sondeo y por interrupciones):
    /// START/SB, la dirección con ADDR (se borra leyendo SR1 y luego SR2), TXE/RXNE/BTF, ACK y POS, STOP y AF con su interrupción de
    /// error. Cada evento del bus es la llamada de I²C de Unicomp (1: bus | dirección·256 | evento·65536, con el byte en b), igual que el
    /// I²C de la frontera: 0 inicio de lectura, 1 de escritura, 5 byte escrito, 6 byte leído, 3 parada. La transacción dura 0 ns.
    /// </summary>
    [AllowedTranslations(AllowedTranslation.ByteToDoubleWord | AllowedTranslation.WordToDoubleWord)]
    public sealed class Stm32I2c : IDoubleWordPeripheral, IKnownSize
    {
        private readonly int _bus;
        private uint _cr1, _cr2, _oar1, _oar2, _ccr, _trise = 2, _sr1, _sr2, _dr;
        private bool _direccion, _lectura, _sr1Leido, _desplazamiento, _sigueAck, _primero;
        private byte _siguiente;
        private int _espera = -1;
        private uint _datoPendiente;
        private bool _suscrito;

        public Stm32I2c(int bus)
        {
            _bus = bus;
            EventInterrupt = new GPIO();
            ErrorInterrupt = new GPIO();
        }

        public GPIO EventInterrupt { get; private set; }
        public GPIO ErrorInterrupt { get; private set; }

        public long Size => 0x400;

        public void Reset()
        {
            if ((_sr2 & 2) != 0) Llamar(3);
            _cr1 = _cr2 = _oar1 = _oar2 = _ccr = _sr1 = _sr2 = _dr = 0;
            _trise = 2;
            _direccion = _lectura = _sr1Leido = _desplazamiento = false;
            _espera = -1;
            Irq();
        }

        private uint Llamar(int evento, uint dato = 0)
        {
            if (!_suscrito && Puente.Instancia != null)
            {
                Puente.Instancia.ReintentarBuses += Reintentar;
                _suscrito = true;
            }
            return Puente.Instancia?.Llamar(1, (uint)_bus | ((uint)_direccionBus << 8) | ((uint)evento << 16), dato) ?? (evento == 6 ? 0xFFu : 1u);
        }

        private void Reintentar()
        {
            if (_espera < 0) return;
            if (_espera == 6) Recibir();
            else Enviar(_espera, _datoPendiente);
            Irq();
        }

        private void Enviar(int evento, uint dato = 0)
        {
            uint result = Llamar(evento, dato);
            if (result == 2) { _espera = evento; _datoPendiente = dato; return; }
            _espera = -1;
            if (result != 0) _sr1 |= 1u << 10;
            else if (evento == 5) _sr1 |= (1u << 7) | (1u << 2);
            else
            {
                _sr1 |= 2;
                _sr2 = (_sr2 & ~4u) | (_lectura ? 0 : 4u);
            }
        }

        private int _direccionBus;

        public uint ReadDoubleWord(long offset)
        {
            switch (offset)
            {
                case 0x00: return _cr1;
                case 0x04: return _cr2;
                case 0x08: return _oar1;
                case 0x0C: return _oar2;
                case 0x10:
                {
                    uint v = _dr;
                    if (_lectura && (_sr1 & (1u << 6)) != 0)
                    {
                        _sr1 &= ~(1u << 6);
                        if (_desplazamiento)
                        {
                            // El byte que esperaba pasa a DR; si se le dio ACK, el esclavo manda el siguiente.
                            _dr = _siguiente;
                            _desplazamiento = false;
                            _sr1 = (_sr1 & ~(1u << 2)) | (1u << 6);
                            if (_sigueAck) Recibir();
                        }
                    }
                    Irq();
                    return v;
                }
                case 0x14:
                    _sr1Leido = true;
                    return _sr1;
                case 0x18:
                {
                    uint v = _sr2;
                    if (_sr1Leido && (_sr1 & 2) != 0)
                    {
                        _sr1 &= ~2u;
                        if (_lectura)
                        {
                            _primero = true;
                            Recibir();
                        }
                        else _sr1 |= 1u << 7;
                        Irq();
                    }
                    _sr1Leido = false;
                    return v;
                }
                case 0x1C: return _ccr;
                case 0x20: return _trise;
            }
            return 0;
        }

        /// <summary>El esclavo manda un byte: a DR si está libre, al registro de desplazamiento (BTF) si no.</summary>
        private void Recibir()
        {
            // El ACK de este byte: el bit ACK de ahora (con POS, el primero de dos lleva ACK).
            bool pos = (_cr1 & (1u << 11)) != 0;
            bool ack = ((_cr1 & (1u << 10)) != 0 || (pos && _primero)) && (_cr1 & (1u << 9)) == 0;
            uint dato = _espera == 6 ? _datoPendiente : ack ? 0u : 1u;
            uint result = Llamar(6, dato);
            if (result == 0x100) { _espera = 6; _datoPendiente = dato; return; }
            _espera = -1;
            ack = dato == 0;
            byte b = (byte)result;
            _primero = false;
            if ((_sr1 & (1u << 6)) == 0)
            {
                _dr = b;
                _sr1 |= 1u << 6;
                _sigueAck = ack;
                if (ack) Recibir();
                return;
            }
            _siguiente = b;
            _desplazamiento = true;
            _sigueAck = ack;
            _sr1 |= 1u << 2;
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            switch (offset)
            {
                case 0x00:
                {
                    if ((value & (1u << 15)) != 0) { Reset(); _cr1 = value; return; }
                    _cr1 = value;
                    if ((value & 1) == 0) { Parar(); _sr1 = 0; _sr2 = 0; _lectura = _desplazamiento = false; Irq(); return; }
                    if ((value & (1u << 8)) != 0)
                    {
                        _cr1 &= ~(1u << 8);
                        _sr1 = 1;
                        _sr2 |= 3;
                        _direccion = true;
                        _desplazamiento = false;
                    }
                    if ((value & (1u << 9)) != 0) Parar();
                    Irq();
                    return;
                }
                case 0x04: _cr2 = value; Irq(); return;
                case 0x08: _oar1 = value; return;
                case 0x0C: _oar2 = value; return;
                case 0x10:
                    _dr = value & 0xFF;
                    if (_direccion && (_sr1 & 1) != 0)
                    {
                        _direccion = false;
                        _sr1 &= ~1u;
                        _direccionBus = (int)(_dr >> 1);
                        _lectura = (_dr & 1) != 0;
                        Enviar(_lectura ? 0 : 1);
                    }
                    else if ((_sr2 & 4) != 0)
                    {
                        // Con NACK ni TxE ni BTF se ponen (RM0008 §26.6.6).
                        _sr1 &= ~((1u << 7) | (1u << 2));
                        Enviar(5, _dr);
                    }
                    Irq();
                    return;
                case 0x14:
                    // Los de error se borran escribiendo 0.
                    _sr1 &= value | 0x00FF;
                    Irq();
                    return;
                case 0x1C: _ccr = value; return;
                case 0x20: _trise = value; return;
            }
        }

        /// <summary>STOP: el bus se suelta tras lo ya recibido (lo que queda en DR y en el desplazamiento se sigue pudiendo leer).</summary>
        private void Parar()
        {
            _espera = -1;
            _cr1 &= ~(1u << 9);
            if ((_sr2 & 2) != 0) Llamar(3);
            _sr2 &= ~7u;
            // BTF se borra con la parada al transmitir; al recibir, lo que queda por leer sigue (RxNE y BTF).
            _sr1 &= _lectura ? (1u << 6) | (1u << 2) : 0;
            _sigueAck = false;
            _lectura = _lectura && (_sr1 & (1u << 6)) != 0;
        }

        private void Irq()
        {
            bool ev = (_cr2 & (1u << 9)) != 0 && ((_sr1 & 0x1F) != 0 || ((_cr2 & (1u << 10)) != 0 && (_sr1 & 0xC0) != 0));
            bool er = (_cr2 & (1u << 8)) != 0 && (_sr1 & 0xDF00) != 0;
            EventInterrupt.Set(ev);
            ErrorInterrupt.Set(er);
        }
    }

    /// <summary>
    /// El SPI v1 de los STM32 F1 y F4 en maestro: cada byte escrito en DR es la llamada de SPI de Unicomp (2: a = bus, b = el byte) y la
    /// respuesta del dispositivo con el CS bajo entra en DR con RXNE. Las de 16 bits van en dos llamadas (el byte alto primero).
    /// </summary>
    [AllowedTranslations(AllowedTranslation.ByteToDoubleWord | AllowedTranslation.WordToDoubleWord)]
    public sealed class Stm32Spi : IDoubleWordPeripheral, IKnownSize
    {
        private readonly int _bus;
        private uint _cr1, _cr2, _sr = 2, _dr;
        private bool _drLeido;

        public Stm32Spi(int bus)
        {
            _bus = bus;
            IRQ = new GPIO();
        }

        public GPIO IRQ { get; private set; }

        public long Size => 0x400;

        public void Reset()
        {
            _cr1 = _cr2 = _dr = 0;
            _sr = 2;
            IRQ.Unset();
        }

        public uint ReadDoubleWord(long offset)
        {
            switch (offset)
            {
                case 0x00: return _cr1;
                case 0x04: return _cr2;
                case 0x08:
                {
                    // OVR se borra leyendo DR y luego SR.
                    uint v = _sr;
                    if (_drLeido) _sr &= ~(1u << 6);
                    _drLeido = false;
                    return v;
                }
                case 0x0C:
                    _drLeido = true;
                    _sr &= ~1u;
                    Irq();
                    return _dr;
            }
            return 0;
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            switch (offset)
            {
                case 0x00: _cr1 = value; return;
                case 0x04: _cr2 = value; Irq(); return;
                case 0x08: _sr &= value | ~0x10u; return;
                case 0x0C:
                    if ((_cr1 & 0x44) != 0x44) return;
                    uint Byte(uint b) => (Puente.Instancia?.Llamar(2, (uint)_bus, b & 0xFF) ?? 0xFF) & 0xFF;
                    bool dieciseis = (_cr1 & (1u << 11)) != 0;
                    // RM0008 §25.5.1, SPI_CR1.LSBFIRST: el primer byte ocupa los bits bajos en una trama LSB de 16 bits.
                    bool lsb = (_cr1 & (1u << 7)) != 0;
                    _dr = !dieciseis ? Byte(value) : lsb ? Byte(value) | (Byte(value >> 8) << 8) : (Byte(value >> 8) << 8) | Byte(value);
                    if ((_sr & 1) != 0) _sr |= 1u << 6;
                    _sr |= 3;
                    Irq();
                    return;
            }
        }

        private void Irq() => IRQ.Set(((_cr2 & (1u << 6)) != 0 && (_sr & 1) != 0) || ((_cr2 & (1u << 7)) != 0 && (_sr & 2) != 0));
    }
}
