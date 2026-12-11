// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;

namespace Unicomp.Core.Debug;

/// <summary>Qué clase de línea de salida de GDB/MI es (manual de GDB, «GDB/MI Output Syntax»).</summary>
public enum MiRecordKind
{
    /// <summary><c>^done</c>, <c>^running</c>, <c>^error</c>…: la respuesta a una orden.</summary>
    Result,
    /// <summary><c>*stopped</c>, <c>*running</c>: cambios de estado del destino.</summary>
    ExecAsync,
    /// <summary><c>+download</c>…: progreso.</summary>
    StatusAsync,
    /// <summary><c>=thread-created</c>, <c>=breakpoint-modified</c>…: avisos.</summary>
    NotifyAsync,
    /// <summary><c>~"texto"</c>: lo que escribe la consola de gdb.</summary>
    Console,
    /// <summary><c>@"texto"</c>: lo que escribe el programa.</summary>
    Target,
    /// <summary><c>&amp;"texto"</c>: el registro interno de gdb.</summary>
    Log,
    /// <summary><c>(gdb)</c>.</summary>
    Prompt,
}

/// <summary>Un valor de GDB/MI: una constante (texto), una tupla <c>{a=…,b=…}</c> o una lista <c>[…]</c> de valores o de resultados.</summary>
public sealed class MiValue
{
    private static readonly IReadOnlyList<(string? Name, MiValue Value)> None = [];

    private MiValue(string? text, IReadOnlyList<(string? Name, MiValue Value)> items, bool isList)
    {
        Text = text;
        Items = items;
        IsList = isList;
    }

    public static MiValue Const(string text) => new(text, None, false);

    public static MiValue Tuple(IReadOnlyList<(string? Name, MiValue Value)> items) => new(null, items, false);

    public static MiValue List(IReadOnlyList<(string? Name, MiValue Value)> items) => new(null, items, true);

    /// <summary>El texto de una constante; null en tuplas y listas.</summary>
    public string? Text { get; }

    /// <summary>Los elementos de una tupla o una lista (en una lista de valores, sin nombre).</summary>
    public IReadOnlyList<(string? Name, MiValue Value)> Items { get; }

    public bool IsList { get; }

    public bool IsConst => Text is not null;

    /// <summary>El primer elemento con ese nombre; null si no hay.</summary>
    public MiValue? this[string name]
    {
        get
        {
            foreach (var (n, v) in Items) if (n == name) return v;
            return null;
        }
    }

    /// <summary>Todos los elementos con ese nombre (<c>[frame={…},frame={…}]</c>) o, sin nombre, todos.</summary>
    public IEnumerable<MiValue> All(string? name = null) => Items.Where(i => name is null || i.Name == name).Select(i => i.Value);

    /// <summary>El texto del campo, o null si no está o no es una constante.</summary>
    public string? Str(string name) => this[name]?.Text;

    public int? Number(string name) => int.TryParse(Str(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    /// <summary>Un campo numérico en decimal o en hexadecimal con <c>0x</c> (las direcciones).</summary>
    public ulong? Address(string name) => ParseAddress(Str(name));

    public static ulong? ParseAddress(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        s = s.Trim();
        int space = s.IndexOf(' ');
        if (space > 0) s = s[..space];
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong h) ? h : null
            : ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong d) ? d : null;
    }

    public override string ToString()
    {
        if (Text is not null) return MiText.Quote(Text);
        var sb = new StringBuilder(IsList ? "[" : "{");
        for (int i = 0; i < Items.Count; i++)
        {
            if (i > 0) sb.Append(',');
            if (Items[i].Name is { } n) sb.Append(n).Append('=');
            sb.Append(Items[i].Value);
        }
        return sb.Append(IsList ? ']' : '}').ToString();
    }
}

/// <summary>Una línea de salida de GDB/MI ya leída: su clase, la ficha (token) si la lleva, la clase de resultado o de aviso y sus campos.</summary>
public sealed record MiRecord(MiRecordKind Kind, long? Token, string Class, MiValue Results)
{
    /// <summary>El texto de un registro de flujo (<c>~</c>, <c>@</c>, <c>&amp;</c>), ya sin escapes.</summary>
    public string? Stream { get; init; }

    public bool IsError => Kind == MiRecordKind.Result && Class == "error";

    /// <summary>El mensaje de un <c>^error</c>.</summary>
    public string? ErrorMessage => IsError ? Results.Str("msg") : null;
}

/// <summary>El texto entre comillas de GDB/MI (cadenas de C): leerlo y escribirlo.</summary>
public static class MiText
{
    /// <summary>Entre comillas y con los escapes de C, para las órdenes (rutas, expresiones, condiciones).</summary>
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length + 2).Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>
    /// Lee una cadena de C desde <paramref name="pos"/> (que apunta a la comilla de apertura) y deja <paramref name="pos"/> tras la de
    /// cierre. Los escapes octales (<c>\303\251</c>) son bytes: se juntan y se leen como UTF-8, que es lo que escribe gdb.
    /// </summary>
    public static string ReadCString(string line, ref int pos)
    {
        if (pos >= line.Length || line[pos] != '"') throw new FormatException($"Se esperaba «\"» en la columna {pos + 1}.");
        pos++;
        var bytes = new List<byte>(line.Length - pos);
        Span<byte> utf8 = stackalloc byte[4];
        while (true)
        {
            if (pos >= line.Length) throw new FormatException("Cadena sin cerrar.");
            char c = line[pos++];
            if (c == '"') break;
            if (c != '\\')
            {
                // Un carácter fuera del BMP son dos char: se codifican juntos (por separado saldrían dos U+FFFD).
                int n = char.IsHighSurrogate(c) && pos < line.Length && char.IsLowSurrogate(line[pos]) ? Encoding.UTF8.GetBytes([c, line[pos++]], utf8) : Encoding.UTF8.GetBytes([c], utf8);
                for (int i = 0; i < n; i++) bytes.Add(utf8[i]);
                continue;
            }
            if (pos >= line.Length) throw new FormatException("Escape al final de la línea.");
            char e = line[pos++];
            switch (e)
            {
                case 'n': bytes.Add((byte)'\n'); break;
                case 't': bytes.Add((byte)'\t'); break;
                case 'r': bytes.Add((byte)'\r'); break;
                case 'a': bytes.Add(7); break;
                case 'b': bytes.Add(8); break;
                case 'f': bytes.Add(12); break;
                case 'v': bytes.Add(11); break;
                case 'e': bytes.Add(27); break;
                case >= '0' and <= '7':
                    int value = e - '0';
                    for (int k = 0; k < 2 && pos < line.Length && line[pos] is >= '0' and <= '7'; k++) value = value * 8 + (line[pos++] - '0');
                    bytes.Add((byte)value);
                    break;
                case 'x':
                    int hex = 0, digits = 0;
                    while (pos < line.Length && digits < 2 && Uri.IsHexDigit(line[pos])) { hex = hex * 16 + Convert.ToInt32(line[pos++].ToString(), 16); digits++; }
                    bytes.Add((byte)hex);
                    break;
                default:
                    int m = Encoding.UTF8.GetBytes([e], utf8);
                    for (int i = 0; i < m; i++) bytes.Add(utf8[i]);
                    break;
            }
        }
        return new UTF8Encoding(false, false).GetString([.. bytes]);
    }
}

/// <summary>Lector de líneas de GDB/MI. Una línea que no sigue la gramática lanza <see cref="FormatException"/>.</summary>
public static class MiParser
{
    public static MiRecord Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        line = line.TrimEnd('\r', '\n');
        if (line.TrimEnd() == "(gdb)") return new MiRecord(MiRecordKind.Prompt, null, "", MiValue.Tuple([]));
        int pos = 0;
        long? token = null;
        while (pos < line.Length && char.IsAsciiDigit(line[pos])) pos++;
        if (pos > 0) token = long.Parse(line.AsSpan(0, pos), NumberStyles.None, CultureInfo.InvariantCulture);
        if (pos >= line.Length) throw new FormatException("Línea de MI vacía.");
        char kind = line[pos++];
        switch (kind)
        {
            case '~' or '@' or '&':
                string text = MiText.ReadCString(line, ref pos);
                var k = kind == '~' ? MiRecordKind.Console : kind == '@' ? MiRecordKind.Target : MiRecordKind.Log;
                return new MiRecord(k, token, "", MiValue.Tuple([])) { Stream = text };
            case '^' or '*' or '+' or '=':
                int start = pos;
                while (pos < line.Length && line[pos] != ',') pos++;
                string cls = line[start..pos];
                if (cls.Length == 0) throw new FormatException("Falta la clase del registro.");
                var results = new List<(string? Name, MiValue Value)>();
                while (pos < line.Length)
                {
                    if (line[pos] != ',') throw new FormatException($"Se esperaba «,» en la columna {pos + 1}.");
                    pos++;
                    // gdb escribe las ubicaciones de un punto con varias después del primero como tuplas sin nombre: bkpt={…},{…},{…}.
                    if (pos < line.Length && line[pos] is '{' or '[') results.Add((null, ReadValue(line, ref pos)));
                    else results.Add(ReadResult(line, ref pos));
                }
                var rk = kind switch { '^' => MiRecordKind.Result, '*' => MiRecordKind.ExecAsync, '+' => MiRecordKind.StatusAsync, _ => MiRecordKind.NotifyAsync };
                return new MiRecord(rk, token, cls, MiValue.Tuple(results));
            default:
                throw new FormatException($"Línea de MI desconocida: «{line}».");
        }
    }

    /// <summary>Lee la línea; null si no es MI (gdb escribe a veces texto suelto, como avisos de la consola de Windows).</summary>
    public static MiRecord? TryParse(string line)
    {
        try
        {
            return Parse(line);
        }
        catch (Exception e) when (e is FormatException or OverflowException)   // Overflow: una ficha de más de 19 cifras
        {
            return null;
        }
    }

    private static (string? Name, MiValue Value) ReadResult(string line, ref int pos)
    {
        int start = pos;
        while (pos < line.Length && line[pos] != '=') pos++;
        if (pos >= line.Length || pos == start) throw new FormatException($"Se esperaba «nombre=» en la columna {start + 1}.");
        string name = line[start..pos];
        pos++;
        return (name, ReadValue(line, ref pos));
    }

    private static MiValue ReadValue(string line, ref int pos)
    {
        if (pos >= line.Length) throw new FormatException("Falta un valor al final de la línea.");
        switch (line[pos])
        {
            case '"':
                return MiValue.Const(MiText.ReadCString(line, ref pos));
            case '{':
            {
                pos++;
                var items = new List<(string? Name, MiValue Value)>();
                if (pos < line.Length && line[pos] == '}') { pos++; return MiValue.Tuple(items); }
                while (true)
                {
                    items.Add(ReadResult(line, ref pos));
                    if (pos >= line.Length) throw new FormatException("Tupla sin cerrar.");
                    if (line[pos] == '}') { pos++; return MiValue.Tuple(items); }
                    if (line[pos] != ',') throw new FormatException($"Se esperaba «,» o «}}» en la columna {pos + 1}.");
                    pos++;
                }
            }
            case '[':
            {
                pos++;
                var items = new List<(string? Name, MiValue Value)>();
                if (pos < line.Length && line[pos] == ']') { pos++; return MiValue.List(items); }
                while (true)
                {
                    // Una lista lleva valores (empiezan por «"», «{» o «[») o resultados (nombre=valor).
                    if (pos >= line.Length) throw new FormatException("Lista sin cerrar.");
                    if (line[pos] is '"' or '{' or '[') items.Add((null, ReadValue(line, ref pos)));
                    else items.Add(ReadResult(line, ref pos));
                    if (pos >= line.Length) throw new FormatException("Lista sin cerrar.");
                    if (line[pos] == ']') { pos++; return MiValue.List(items); }
                    if (line[pos] != ',') throw new FormatException($"Se esperaba «,» o «]» en la columna {pos + 1}.");
                    pos++;
                }
            }
            default:
                throw new FormatException($"Valor inesperado «{line[pos]}» en la columna {pos + 1}.");
        }
    }
}
