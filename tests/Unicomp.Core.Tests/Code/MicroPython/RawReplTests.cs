// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Code.MicroPython;

namespace Unicomp.Core.Tests.Code.MicroPython;

/// <summary>Un REPL de MicroPython de mentira que habla el protocolo en crudo (Ctrl+A, «raw paste» con su ventana, «OK», salida, error).</summary>
internal sealed class FakeReplDevice(Func<string, (string Out, string Err)> run, bool rawPaste = true, int window = 32, int readLimit = int.MaxValue) : IReplLink
{
    private readonly Queue<byte> _toHost = new();
    private readonly List<byte> _code = [];
    private enum Mode { Normal, Raw, PasteHead, Paste }
    private Mode _mode = Mode.Normal;
    private int _sinceGrant;

    public double Now { get; private set; }

    /// <summary>Los programas completos que recibió, en orden.</summary>
    public List<string> Programs { get; } = [];

    public int Interrupts { get; private set; }

    /// <summary>En el REPL en crudo (o en un «raw paste»), no en el normal.</summary>
    public bool InRaw => _mode != Mode.Normal;

    private void Say(string text)
    {
        foreach (char c in text) _toHost.Enqueue((byte)c);
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) Handle(b);
    }

    private void Handle(byte b)
    {
        switch (_mode)
        {
            case Mode.Normal:
                if (b == 0x01) { _mode = Mode.Raw; Say("raw REPL; CTRL-B to exit\r\n>"); }
                else if (b == 0x03) Interrupts++;
                else if (b == '\r') Say("\r\n>>> ");
                break;
            case Mode.Raw when _code.Count == 0 && b == 0x05:
                _mode = Mode.PasteHead;
                break;
            case Mode.Raw when b == 0x02 && _code.Count == 0:
                _mode = Mode.Normal;
                Say("\r\n>>> ");
                break;
            case Mode.Raw when b == 0x03:
                Interrupts++;
                break;
            case Mode.Raw when b == 0x04:
                Finish();
                break;
            case Mode.Raw:
                _code.Add(b);
                break;
            case Mode.PasteHead:
                // «A» y Ctrl+A: el primero se toma, el segundo decide.
                if (b == (byte)'A') break;
                if (rawPaste)
                {
                    _mode = Mode.Paste;
                    _sinceGrant = 0;
                    Say($"R\u0001{(char)(window & 0xFF)}{(char)(window >> 8)}");
                }
                else
                {
                    _mode = Mode.Raw;
                    Say("raw REPL; CTRL-B to exit\r\n>");
                }

                break;
            case Mode.Paste when b == 0x04:
                Say("\u0004");
                Finish(ok: false);
                break;
            case Mode.Paste:
                _code.Add(b);
                if (++_sinceGrant == window) { _sinceGrant = 0; Say("\u0001"); }
                break;
        }
    }

    private void Finish(bool ok = true)
    {
        string program = Encoding.UTF8.GetString([.. _code]);
        _code.Clear();
        _mode = Mode.Raw;
        Programs.Add(program);
        var (output, error) = run(program);
        Say($"{(ok ? "OK" : "")}{output}\u0004{error}\u0004>");
    }

    public int Read(Span<byte> buffer)
    {
        int n = 0;
        while (n < buffer.Length && n < readLimit && _toHost.TryDequeue(out byte b)) buffer[n++] = b;
        return n;
    }

    public void Idle() => Now += 0.001;
}

public class RawReplTests
{
    private static RawRepl Connect(FakeReplDevice device)
    {
        var repl = new RawRepl(device) { Timeout = 1 };
        repl.Enter();
        return repl;
    }

    [Fact]
    public void Un_programa_devuelve_su_salida_y_un_error_su_texto()
    {
        var device = new FakeReplDevice(code => code.Contains("boom", StringComparison.Ordinal) ? ("", "Traceback (most recent call last):\r\nNameError: name 'boom' isn't defined\r\n") : ("hola\r\n", ""));
        var repl = Connect(device);
        var ok = repl.Execute("print('hola')");
        Assert.True(ok.Ok);
        Assert.Equal("hola\r\n", ok.Output);
        var bad = repl.Execute("boom");
        Assert.False(bad.Ok);
        Assert.Equal("NameError: name 'boom' isn't defined", ReplFiles.Summary(bad.Error));
    }

    [Fact]
    public void El_raw_paste_respeta_la_ventana_y_el_programa_llega_entero()
    {
        string code = string.Concat(Enumerable.Range(0, 600).Select(i => $"x{i} = {i}\n"));
        var device = new FakeReplDevice(_ => ("", ""), rawPaste: true, window: 32);
        var repl = Connect(device);
        repl.Execute(code);
        Assert.True(repl.UsesRawPaste);
        Assert.Equal(code, Assert.Single(device.Programs));
    }

    [Fact]
    public void Sin_raw_paste_el_programa_va_en_trozos_y_llega_entero()
    {
        string code = string.Concat(Enumerable.Range(0, 200).Select(i => $"y{i} = '{i}'\n"));
        var device = new FakeReplDevice(_ => ("fin\r\n", ""), rawPaste: false);
        var repl = Connect(device);
        var result = repl.Execute(code);
        Assert.False(repl.UsesRawPaste);
        Assert.Equal(code, Assert.Single(device.Programs));
        Assert.Equal("fin\r\n", result.Output);
    }

    [Fact]
    public void La_salida_con_tildes_llega_como_UTF8()
    {
        var device = new FakeReplDevice(_ => (string.Concat(Encoding.UTF8.GetBytes("temperatura: 23,5 °C\r\n").Select(b => (char)b)), ""));
        var repl = Connect(device);
        Assert.Equal("temperatura: 23,5 °C\r\n", repl.Execute("x").Output);
    }

    [Fact]
    public void Un_micro_mudo_da_un_error_que_dice_que_esperaba()
    {
        var silent = new SilentLink();
        var repl = new RawRepl(silent) { Timeout = 0.5 };
        var e = Assert.Throws<ReplException>(repl.Enter);
        Assert.Contains("REPL en crudo", e.Message, StringComparison.Ordinal);
        Assert.Contains("raw REPL; CTRL-B to exit", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_interrumpe_lo_que_corriera_con_dos_Ctrl_C()
    {
        var device = new FakeReplDevice(_ => ("", ""));
        Connect(device);
        Assert.Equal(2, device.Interrupts);
    }

    [Fact]
    public void La_salida_que_va_llegando_no_parte_las_tildes_entre_trozos()
    {
        // Un byte por lectura: el «°» (C2 B0) llega en dos trozos y la salida que se va enseñando no puede dar U+FFFD.
        const string text = "23,5 °C ñandú\r\n";
        var device = new FakeReplDevice(_ => (string.Concat(Encoding.UTF8.GetBytes(text).Select(b => (char)b)), ""), readLimit: 1);
        var repl = Connect(device);
        var shown = new StringBuilder();
        Assert.Equal(text, repl.Execute("x", t => shown.Append(t)).Output);
        Assert.Equal(text, shown.ToString());
    }

    [Fact]
    public void Con_el_reloj_del_micro_parado_Cancelar_corta_la_espera()
    {
        // La simulación en pausa: el tiempo simulado no avanza y el plazo del canal no vence nunca.
        using var cancel = new CancellationTokenSource();
        var repl = new RawRepl(new SilentLink(step: 0)) { Timeout = 1, Cancellation = cancel.Token };
        var waiting = Task.Run(repl.Enter);
        cancel.CancelAfter(100);
        Assert.True(((IAsyncResult)waiting).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(10)), "Enter siguió esperando tras Cancelar");
        Assert.True(waiting.IsCanceled || waiting.Exception?.InnerException is OperationCanceledException);
    }

    [Fact]
    public void Con_el_reloj_del_micro_parado_vence_el_plazo_de_pared()
    {
        var repl = new RawRepl(new SilentLink(step: 0)) { Timeout = 1, WallTimeout = TimeSpan.FromMilliseconds(200) };
        var waiting = Task.Run(repl.Enter);
        Assert.True(((IAsyncResult)waiting).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(10)), "Enter siguió esperando con el reloj parado");
        var e = Assert.IsType<ReplException>(waiting.Exception?.InnerException);
        Assert.Contains("de reloj", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Si_el_reloj_del_micro_vuelve_a_cero_la_espera_falla_enseguida()
    {
        // Un rearmado a mitad: el tiempo simulado vuelve a 0 y el plazo no puede ser «lo de antes + Timeout».
        var link = new SilentLink(step: 0.001) { Now = 100 };
        var repl = new RawRepl(link) { Timeout = 1 };
        link.ResetAfter = 500;
        Assert.Throws<ReplException>(repl.Enter);
        Assert.True(link.Idles < 2000, $"esperó {link.Idles} vueltas tras volver el reloj a 0");
    }

    [Fact]
    public void Launch_deja_el_micro_camino_del_REPL_normal_y_Abort_tambien()
    {
        var device = new FakeReplDevice(_ => ("", ""));
        var repl = Connect(device);
        repl.Launch("print(1)");
        Assert.False(device.InRaw);
        repl = Connect(device);
        Assert.True(device.InRaw);
        repl.Abort();
        Assert.False(device.InRaw);
    }

    private sealed class SilentLink(double step = 0.01) : IReplLink
    {
        public double Now { get; set; }

        /// <summary>Tras tantas vueltas, el reloj vuelve a 0 (un rearmado).</summary>
        public int ResetAfter { get; set; } = int.MaxValue;

        public int Idles { get; private set; }

        public void Write(ReadOnlySpan<byte> bytes) { }

        public int Read(Span<byte> buffer) => 0;

        public void Idle()
        {
            if (++Idles == ResetAfter) Now = 0;
            Now += step;
        }
    }
}
