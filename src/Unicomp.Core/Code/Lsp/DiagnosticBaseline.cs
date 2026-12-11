// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code.Lsp;

/// <summary>
/// Los errores falsos de clangd (ronda F2.3): con el núcleo ESP32 3.x, el clangd 14 del Arduino IDE no entiende del todo las
/// cabeceras de Xtensa y marca como error código que GCC compila (<c>isnan</c> sin declarar, <c>HardwareSerial</c> que no es
/// <c>Print</c>; medido con la estación el 16-nov). Cuando se sabe que el sketch compila (compiló con arduino-cli o su imagen
/// está en la caché), lo que clangd diga de él es la base: se guarda por mensaje y texto de la línea y no se enseña. Lo nuevo que
/// escriba el alumno sí sale, aunque la línea se mueva.
/// </summary>
public sealed class DiagnosticBaseline
{
    private readonly Dictionary<string, HashSet<string>> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Si ya hay base para ese archivo.</summary>
    public bool Has(string file) => _known.ContainsKey(Path.GetFullPath(file));

    /// <summary>Toma como base lo que clangd dice ahora de ese archivo (que compila con GCC).</summary>
    public void Accept(string file, IReadOnlyList<CodeDiagnostic> diagnostics, CodeDocument document)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(document);
        _known[Path.GetFullPath(file)] = [.. diagnostics.Select(d => Key(d, document))];
    }

    public void Forget(string file) => _known.Remove(Path.GetFullPath(file));

    public void Clear() => _known.Clear();

    /// <summary>Lo que no estaba en la base (todo, si ese archivo aún no la tiene).</summary>
    public IReadOnlyList<CodeDiagnostic> Filter(string file, IReadOnlyList<CodeDiagnostic> diagnostics, CodeDocument document)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(document);
        if (!_known.TryGetValue(Path.GetFullPath(file), out var known)) return diagnostics;
        return [.. diagnostics.Where(d => !known.Contains(Key(d, document)))];
    }

    private static string Key(CodeDiagnostic d, CodeDocument document)
    {
        string line = d.Start.Line >= 0 && d.Start.Line < document.LineCount ? document.GetLine(d.Start.Line).Trim() : "";
        return d.Severity + "\u0001" + d.Message + "\u0001" + line;
    }
}
