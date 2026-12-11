// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Serialization;

/// <summary>
/// Al abrir un proyecto en carpeta, algunos archivos no cuadran con las huellas de unicomp.json y no cambian al volver a leer: o un
/// guardado de otro equipo llegó a medias (OneDrive) o se unieron ramas de Git o se tocó a mano. La App pregunta: esperar y
/// reintentar, o abrir lo que hay en disco (<see cref="UnicompFolder.Read(string, bool)"/> con <c>acceptDisk</c>).
/// </summary>
public sealed class ProjectMismatchException : IOException
{
    public ProjectMismatchException()
        : this([])
    {
    }

    public ProjectMismatchException(string message)
        : base(message)
    {
        Files = [];
    }

    public ProjectMismatchException(string message, Exception inner)
        : base(message, inner)
    {
        Files = [];
    }

    public ProjectMismatchException(IReadOnlyList<string> files)
        : base($"Los archivos del proyecto no cuadran con su índice ({string.Join(", ", files)}): o se está guardando desde otro sitio, o se unieron ramas de Git o se tocó a mano.")
    {
        Files = files;
    }

    /// <summary>Los archivos que no cuadran o faltan.</summary>
    public IReadOnlyList<string> Files { get; }
}
