// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Unicomp.App.Services.Notifications;

/// <summary>
/// La causa de un error dicha en español para un aviso. Los mensajes de .NET y de Windows llegan en inglés (la app corre con
/// globalización invariante): se cuentan por su tipo; los que ya escribe Unicomp en español se quedan como están. Lo que no se
/// sabe contar va citado tras «detalle técnico».
/// </summary>
public static partial class ErrorText
{
    /// <summary>Lo que precede a un mensaje que no se supo contar en español (el modo caos lo cuenta como aviso en inglés).</summary>
    public const string Untranslated = "detalle técnico";

    public static string Of(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string message = exception.Message;
        if (!LooksEnglish(message)) return message;
        return exception switch
        {
            JsonException { LineNumber: { } line } json => $"el JSON está mal formado o cortado (línea {line + 1}, posición {(json.BytePositionInLine ?? 0) + 1}{(string.IsNullOrEmpty(json.Path) || json.Path == "$" ? "" : $", en {json.Path}")})",
            JsonException => "el JSON está mal formado o cortado",
            FileNotFoundException { FileName: { } file } => $"no se encuentra «{file}»",
            FileNotFoundException => "no se encuentra el archivo",
            DirectoryNotFoundException => "no existe la carpeta (o parte de la ruta)",
            PathTooLongException => "la ruta es demasiado larga para Windows",
            UnauthorizedAccessException => "Windows no da permiso para leer o escribir ahí",
            InvalidDataException => "el archivo está dañado o cortado (no es un zip válido)",
            EndOfStreamException => "el archivo se acaba antes de tiempo (está cortado)",
            IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => "otro programa tiene abierto el archivo",
            IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } => "no queda espacio en el disco",
            IOException => $"no se pudo leer o escribir en el disco ({Untranslated}: «{message}»)",
            FormatException => "un número o un dato no tiene el formato esperado",
            OperationCanceledException => "se canceló",
            TimeoutException => "tardó demasiado y se dejó",
            Win32Exception w => $"Windows no pudo hacerlo (código {w.NativeErrorCode})",
            _ => $"{Untranslated}: «{message}»",
        };
    }

    // Frases que solo salen de un mensaje en inglés (las de .NET y Windows que llegan con ex.Message).
    [GeneratedRegex(@"could not|cannot |can't |is denied|does not exist|not found|object reference|not set to an instance|value cannot be null|input string|was not in a correct format|unexpected end|is an invalid|end of central directory|the process cannot|being used by another|access to the path|the system cannot|an error occurred|is not supported|failed to|unable to|index was outside|specified argument|path is too long|there is not enough|operation was canceled|timed out|the given key|sequence contains|expected depth|json payload|json tokens|central directory|reached end of data", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishPhrase();

    // Palabras inglesas corrientes que no son españolas; con dos distintas, el texto está en inglés.
    [GeneratedRegex(@"\b(the|is|was|of|and|to|with|from|this|that|file|path|directory|invalid|error|failed|exception|denied|missing|expected|unexpected|value|null|because|while|already|must|should|cannot|found|empty|read|write)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishWord();

    // Lo citado y las rutas o nombres de archivo no cuentan: «C:\the file.unicomp» no es un aviso en inglés.
    [GeneratedRegex(@"«[^»]*»|""[^""]*""|'[^']*'|\S*[\\/]\S*|\S+\.\w{1,9}\b")]
    private static partial Regex Quoted();

    /// <summary>
    /// El texto parece en inglés (un <c>ex.Message</c> de .NET o de Windows que llegó tal cual): una frase típica, o dos palabras
    /// inglesas distintas fuera de lo citado y de las rutas. «Error», «null» o «file» solos no bastan.
    /// </summary>
    public static bool LooksEnglish(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string bare = Quoted().Replace(text, " ");
        if (EnglishPhrase().IsMatch(bare)) return true;
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in EnglishWord().Matches(bare))
        {
            // «error» y «null» también se escriben en español.
            if (m.Value.Equals("error", StringComparison.OrdinalIgnoreCase) || m.Value.Equals("null", StringComparison.OrdinalIgnoreCase)) continue;
            words.Add(m.Value);
        }

        return words.Count >= 2;
    }
}
