// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;

namespace Unicomp.App.Shell;

/// <summary>
/// Lo que sale de la app hacia el resto del equipo: el portapapeles y abrir otros programas (navegador, explorador, el visor de un
/// archivo). En el modo caos (<see cref="Sandbox"/>) nada sale: el portapapeles es uno propio y lo que se abriría solo se anota.
/// </summary>
internal static class SystemAccess
{
    private static DataPackage? s_clipboard;

    /// <summary>Con valor, el modo caos: recibe lo que se habría abierto o copiado (para su registro) y no se toca el equipo.</summary>
    public static Action<string>? Sandbox { get; set; }

    public static void SetClipboard(DataPackage package)
    {
        if (Sandbox is { } note)
        {
            s_clipboard = package;
            note("portapapeles simulado");
            return;
        }

        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    public static DataPackageView ClipboardContent() => Sandbox is not null ? (s_clipboard ?? new DataPackage()).GetView() : Clipboard.GetContent();

    /// <summary>Abre el archivo o la dirección con el programa que Windows tenga para ello.</summary>
    public static void Open(string target)
    {
        if (Sandbox is { } note)
        {
            note($"abriría «{target}»");
            return;
        }

        using Process? _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>Abre la carpeta en el Explorador.</summary>
    public static void OpenFolder(string folder)
    {
        if (Sandbox is { } note)
        {
            note($"abriría el Explorador en «{folder}»");
            return;
        }

        using Process? _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = false });
    }
}
