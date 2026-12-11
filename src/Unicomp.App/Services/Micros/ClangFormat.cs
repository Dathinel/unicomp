// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Formatear con el <c>clang-format</c> que trae el Arduino IDE junto a <c>arduino-cli</c> (diseno-micros-fisica.md §3.2): por la
/// entrada estándar, con el <c>.clang-format</c> del sketch si lo hay y, si no, un estilo parecido al de serie del Arduino IDE 2
/// (dos espacios, llaves en la misma línea, sin cortar líneas largas ni reordenar los <c>#include</c>).
/// </summary>
public static class ClangFormat
{
    public const string ArduinoStyle =
        "{BasedOnStyle: LLVM, IndentWidth: 2, TabWidth: 2, UseTab: Never, ColumnLimit: 0, BreakBeforeBraces: Attach, " +
        "AllowShortFunctionsOnASingleLine: Empty, AllowShortBlocksOnASingleLine: Always, AllowShortIfStatementsOnASingleLine: AllIfsAndElse, " +
        "AllowShortLoopsOnASingleLine: true, IndentCaseLabels: true, SortIncludes: Never, AlignTrailingComments: true, " +
        "AlignConsecutiveMacros: Consecutive, SpaceBeforeParens: ControlStatements, MaxEmptyLinesToKeep: 2, KeepEmptyLinesAtTheStartOfBlocks: true}";

    /// <summary><c>clang-format.exe</c> junto a <c>arduino-cli.exe</c>, o null.</summary>
    public static string? Find(string? arduinoCli)
    {
        if (string.IsNullOrEmpty(arduinoCli) || Path.GetDirectoryName(arduinoCli) is not { } dir) return null;
        string exe = Path.Combine(dir, "clang-format.exe");
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>El texto formateado, o null si clang-format falla o tarda más de 10 s.</summary>
    public static async Task<string?> FormatAsync(string executable, string text, string fileName, string? sketchFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        // Un .ino es C++ para clang-format; el nombre dentro de la carpeta hace que encuentre su .clang-format.
        string name = Path.GetExtension(fileName).Equals(".ino", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(fileName, ".cpp") : fileName;
        bool own = sketchFolder is not null && File.Exists(Path.Combine(sketchFolder, ".clang-format"));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("--assume-filename=" + (sketchFolder is null ? name : Path.Combine(sketchFolder, name)));
        start.ArgumentList.Add("--style=" + (own ? "file" : ArduinoStyle));
        using var process = Process.Start(start);
        if (process is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(text.AsMemory(), timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            string result = await output.ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return process.ExitCode == 0 ? result : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return null;
        }
    }
}
