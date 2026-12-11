// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;

namespace Unicomp.Core.Code.MicroPython;

/// <summary>
/// El canal de bytes hacia el REPL de un micro: la UART del micro emulado o el puerto serie de una placa real
/// (diseno-micros-fisica.md §3.4, ronda F7). El cliente del REPL en crudo no sabe cuál es: pregunta la hora del canal, escribe, lee lo
/// que haya y, si no hay nada, deja pasar un poco de tiempo (en el emulado, avanzar la simulación; en el real, dormir).
/// </summary>
public interface IReplLink
{
    /// <summary>Segundos en el reloj del canal (el tiempo simulado, o el de pared en una placa real); los plazos se miden con él.</summary>
    double Now { get; }

    void Write(ReadOnlySpan<byte> bytes);

    /// <summary>Lo que haya llegado, sin esperar; 0 si nada.</summary>
    int Read(Span<byte> buffer);

    /// <summary>Deja pasar un poco de tiempo para que el micro conteste.</summary>
    void Idle();
}

/// <summary>Lo que dejó un programa mandado por el REPL en crudo: su salida y su error (el texto de la excepción, vacío si fue bien).</summary>
public sealed record ReplResult(string Output, string Error)
{
    public bool Ok => Error.Length == 0;
}

public sealed class ReplException(string message) : Exception(message);

/// <summary>
/// Cliente del <b>REPL en crudo</b> de MicroPython (el protocolo de <c>pyboard.py</c>, <c>mpremote</c> y Thonny): Ctrl+A entra, el
/// programa se manda con Ctrl+D al final (con el «raw paste» y su control de flujo si el firmware lo trae, en trozos si no) y contesta
/// «OK», la salida, Ctrl+D, el error, Ctrl+D y el indicador «&gt;». Propio, sin <c>mpremote</c> ni Python.
/// </summary>
public sealed class RawRepl(IReplLink link)
{
    public const byte CtrlA = 0x01, CtrlB = 0x02, CtrlC = 0x03, CtrlD = 0x04, CtrlE = 0x05;
    private const string RawBanner = "raw REPL; CTRL-B to exit\r\n";
    private const string Stalled = "el reloj del micro no avanza (¿la simulación está en pausa?)";
    private readonly Queue<byte> _pending = new();

    // Se está mandando un «raw paste»: si se corta, el micro sigue esperando datos hasta un Ctrl+D.
    private bool _pasting;

    /// <summary>Plazo por omisión de cada espera, en segundos del canal.</summary>
    public double Timeout { get; set; } = 20;

    /// <summary>Plazo de cada espera en reloj de pared: el tiempo simulado puede pararse (simulación en pausa) y entonces el del canal no vence nunca.</summary>
    public TimeSpan WallTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>Cancelar desde fuera (el botón Cancelar de la barra): cada espera lo mira.</summary>
    public CancellationToken Cancellation { get; set; }

    /// <summary>Si el firmware habló de «raw paste» (la última vez que se probó).</summary>
    public bool UsesRawPaste { get; private set; }

    /// <summary>Tamaño de los trozos si no hay «raw paste» (el búfer de entrada del REPL del ESP32 es de 256 bytes).</summary>
    public int ChunkSize { get; set; } = 128;

    /// <summary>Quita del canal lo que hubiera pendiente (el arranque del micro, el eco de antes).</summary>
    public void Drain(double quiet = 0.3)
    {
        _pending.Clear();
        var buffer = new byte[256];
        double last = link.Now;
        long wall = Stopwatch.GetTimestamp();
        while (link.Now - last < quiet)
        {
            if (link.Read(buffer) > 0 || link.Now < last) last = link.Now;
            else Wait(wall, Stalled);
        }
    }

    /// <summary>Interrumpe lo que corra, entra en el REPL en crudo (su indicador «>» lo consume el primer programa, como en <c>pyboard.py</c>).</summary>
    public void Enter()
    {
        // Un Ctrl+C que llega mientras el micro arranca (tras un reinicio en blando, que en el ESP32 reinicia el chip) se pierde y
        // main.py se queda en su bucle: se repite cada 2 s del canal hasta el plazo.
        const double retry = 2;
        double start = link.Now;
        long wall = Stopwatch.GetTimestamp();
        while (true)
        {
            link.Write([(byte)'\r', CtrlC, CtrlC]);
            Drain(0.3);
            link.Write([(byte)'\r', CtrlA]);
            double left = Timeout - (link.Now - start);
            try
            {
                ReadUntil(RawBanner, Math.Min(left, retry), "el micro no entró en el REPL en crudo (¿tiene MicroPython y no está ocupado?)");
                return;
            }
            catch (ReplException) when (left > retry && link.Now >= start && Stopwatch.GetElapsedTime(wall) < WallTimeout)
            {
            }
        }
    }

    /// <summary>Sale del REPL en crudo al normal (Ctrl+B).</summary>
    public void Leave()
    {
        link.Write([CtrlB]);
        Drain(0.2);
    }

    /// <summary>
    /// Tras un fallo o al cancelar, sin esperar a nada: cierra un «raw paste» a medias (el trozo cortado no compila), interrumpe lo que
    /// corra (Ctrl+C) y vuelve al REPL normal (Ctrl+B, que el micro lee en cuanto acaba lo que estuviera haciendo).
    /// </summary>
    public void Abort()
    {
        try
        {
            if (_pasting) link.Write([CtrlD]);
            _pasting = false;
            link.Write([CtrlC, CtrlC, CtrlB]);
        }
        catch (ReplException)
        {
            // El micro ya no se emula: no queda REPL que dejar bien.
        }
    }

    /// <summary>
    /// Lanza un programa que puede no acabar (F5) y deja el micro camino del REPL normal: el Ctrl+B espera en su entrada hasta que el
    /// programa acaba (o Ctrl+C lo interrumpe) y entonces el REPL del monitor vuelve a contestar con eco.
    /// </summary>
    public void Launch(string code)
    {
        StartRun(code);
        link.Write([CtrlB]);
    }

    /// <summary>Reinicio en blando desde el REPL normal (Ctrl+D): vuelve a correr <c>boot.py</c> y <c>main.py</c>.</summary>
    public void SoftReset()
    {
        link.Write([CtrlC, CtrlC]);
        Drain(0.2);
        link.Write([CtrlD]);
    }

    /// <summary>Manda un programa y espera a que acabe; devuelve lo que imprimió y su error.</summary>
    public ReplResult Execute(string code) => Execute(code, null);

    public ReplResult Execute(string code, Action<string>? output)
    {
        StartRun(code);
        return Follow(output);
    }

    /// <summary>Manda el programa y vuelve en cuanto el micro dice «OK», sin esperar su final (el programa puede no acabar nunca).</summary>
    public void StartRun(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        byte[] bytes = Encoding.UTF8.GetBytes(code);
        ReadUntil(">", Timeout, "el REPL en crudo no está listo");
        // Con «raw paste» el micro no dice «OK»: contesta con Ctrl+D al final de los datos (pyboard.py hace igual).
        if (TryRawPaste(bytes)) return;
        SendChunked(bytes);
        ReadUntil("OK", Timeout, "el micro no aceptó el programa");
    }

    /// <summary>Espera el final de lo que se lanzó con <see cref="StartRun"/> y lee su salida y su error.</summary>
    public ReplResult Follow(Action<string>? output = null, double? timeout = null)
    {
        double limit = timeout ?? Timeout;
        string text = ReadUntil("\u0004", limit, "el programa no acabó a tiempo", output);
        string error = ReadUntil("\u0004", limit, "no llegó el error del programa");
        return new ReplResult(text[..^1], error[..^1]);
    }

    /// <summary>
    /// «Raw paste» (Ctrl+E, «A», Ctrl+A): el micro dice cuántos bytes caben y avisa con 0x01 cada vez que hace sitio. true si lo
    /// trae el firmware; false si no (versiones viejas o un REPL que no lo conoce), y entonces el programa va en trozos.
    /// </summary>
    private bool TryRawPaste(byte[] code)
    {
        link.Write([CtrlE, (byte)'A', CtrlA]);
        _pasting = true;
        string head = ReadExactly(2, Timeout);
        if (head != "R\u0001")
        {
            UsesRawPaste = false;
            _pasting = false;
            // «R\0»: lo conoce pero está apagado; «ra»: el REPL en crudo normal contesta «raw REPL…»; en los dos hay que seguir con trozos.
            if (head == "ra") ReadUntil("w REPL; CTRL-B to exit\r\n>", Timeout, "respuesta rara del REPL en crudo");
            return false;
        }

        UsesRawPaste = true;
        string size = ReadExactly(2, Timeout);
        int window = size[0] | size[1] << 8;
        if (window <= 0) throw new ReplException("El micro dio una ventana de «raw paste» de 0 bytes.");
        int remain = window, sent = 0;
        while (sent < code.Length)
        {
            while (remain == 0 || HasPending())
            {
                byte b = NextByte(Timeout);
                if (b == CtrlA) remain += window;
                else if (b == CtrlD)
                {
                    // El micro cortó la entrada (sin memoria, o un programa demasiado largo).
                    link.Write([CtrlD]);
                    _pasting = false;
                    return true;
                }
                else throw new ReplException($"Respuesta inesperada en el «raw paste»: 0x{b:X2}.");
            }

            int take = Math.Min(remain, code.Length - sent);
            link.Write(code.AsSpan(sent, take));
            sent += take;
            remain -= take;
        }

        link.Write([CtrlD]);
        _pasting = false;
        ReadUntil("\u0004", Timeout, "el «raw paste» no cerró con Ctrl+D");
        return true;
    }

    // Lo que llegó y aún no se consumió, sin esperar: el micro avisa con 0x01 mientras se le manda.
    private bool HasPending()
    {
        Fill(new byte[64]);
        return _pending.Count > 0;
    }

    private void SendChunked(byte[] code)
    {
        for (int i = 0; i < code.Length; i += ChunkSize)
        {
            link.Write(code.AsSpan(i, Math.Min(ChunkSize, code.Length - i)));
            double start = link.Now;
            long wall = Stopwatch.GetTimestamp();
            while (link.Now < start + 0.01 && link.Now >= start) Wait(wall, Stalled);
        }

        link.Write([CtrlD]);
    }

    private void Fill(byte[] buffer)
    {
        int n = link.Read(buffer);
        for (int i = 0; i < n; i++) _pending.Enqueue(buffer[i]);
    }

    private byte NextByte(double timeout)
    {
        var buffer = new byte[256];
        double start = link.Now, limit = start + timeout;
        long wall = Stopwatch.GetTimestamp();
        while (_pending.Count == 0)
        {
            Fill(buffer);
            if (_pending.Count > 0) break;
            if (Expired(start, limit)) throw new ReplException("El micro no contestó a tiempo.");
            Wait(wall, "el micro no contestó a tiempo");
        }

        return _pending.Dequeue();
    }

    private string ReadExactly(int count, double timeout)
    {
        var chars = new char[count];
        for (int i = 0; i < count; i++) chars[i] = (char)NextByte(timeout);
        return new string(chars);
    }

    /// <summary>Lee hasta que lo leído acabe en <paramref name="end"/> (que va incluido); los bytes son Latin-1 (cada uno, un carácter).</summary>
    private string ReadUntil(string end, double timeout, string failure, Action<string>? output = null)
    {
        var text = new StringBuilder();
        int shown = 0;
        var buffer = new byte[256];
        // La salida sale por trozos: un carácter de varios bytes partido entre dos se junta aquí en vez de salir como U+FFFD.
        var decoder = Encoding.UTF8.GetDecoder();
        void Show(int length)
        {
            var bytes = new byte[length];
            for (int i = 0; i < length; i++) bytes[i] = (byte)text[shown + i];
            var chars = new char[decoder.GetCharCount(bytes, flush: false)];
            decoder.GetChars(bytes, chars, flush: false);
            shown += length;
            if (chars.Length > 0) output!(new string(chars));
        }

        double start = link.Now, limit = start + timeout;
        long wall = Stopwatch.GetTimestamp();
        while (true)
        {
            while (_pending.Count > 0)
            {
                text.Append((char)_pending.Dequeue());
                if (text.Length >= end.Length && text.ToString(text.Length - end.Length, end.Length) == end)
                {
                    if (output is not null && text.Length - end.Length > shown) Show(text.Length - end.Length - shown);
                    return Decode(text, 0, text.Length);
                }
            }

            if (output is not null && text.Length > shown) Show(text.Length - shown);
            Fill(buffer);
            if (_pending.Count > 0) continue;
            if (Expired(start, limit)) throw new ReplException($"{failure}. Se esperaba {Describe(end)}; llegó «{Printable(text.ToString())}».");
            Wait(wall, failure);
        }
    }

    // El plazo del canal venció, o su reloj volvió atrás (el micro se rearmó y el tiempo simulado empezó de 0).
    private bool Expired(double start, double limit) => link.Now > limit || link.Now < start;

    /// <summary>Una vuelta de espera: mira Cancelar y el plazo de pared, y deja pasar un poco de tiempo del canal.</summary>
    private void Wait(long wallStart, string failure)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (Stopwatch.GetElapsedTime(wallStart) > WallTimeout)
            throw new ReplException($"{char.ToUpperInvariant(failure[0])}{failure[1..]}: pasaron {WallTimeout.TotalSeconds:0.#} s de reloj sin respuesta.");
        link.Idle();
    }

    /// <summary>Los bytes (Latin-1) como UTF-8: lo que imprime MicroPython.</summary>
    private static string Decode(StringBuilder text, int start, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++) bytes[i] = (byte)text[start + i];
        return Encoding.UTF8.GetString(bytes);
    }

    private static string Describe(string end) => end switch { "\u0004" => "Ctrl+D", _ => $"«{Printable(end)}»" };

    private static string Printable(string text) => text.Length > 120 ? "…" + Printable(text[^120..]) : text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
