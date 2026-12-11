// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Progress;

namespace Unicomp.App.Shell;

/// <summary>
/// Las fases de las operaciones largas de Mecánica, exportar e importar y el informe (diseno-progreso.md). Los segundos son los de la
/// primera vez; desde la segunda mandan los medidos. Lo que no sabe decir cuánto lleva (escribir un archivo, comprobar choques) cuenta
/// por su tiempo esperado y, pasados 8 s sin avance, dice «Sigue trabajando»: no tiene Cancelar si el trabajo no se puede parar a medias.
/// </summary>
public static class MechanicsPlans
{
    /// <summary>Esfuerzos (elementos finitos): la malla, los vóxeles, el ensamblado y el gradiente conjugado, que da su propio avance.</summary>
    public static readonly IReadOnlyList<ProgressPhase> Fem =
    [
        new("fem.preparar", "preparando la malla", 1),
        new("fem.voxelizar", "voxelizando la pieza", 3),
        new("fem.ensamblar", "ensamblando la rigidez", 2),
        new("fem.resolver", "resolviendo el sistema", 5),
    ];

    /// <summary>Estudio de movimiento: paso a paso (cada paso da su avance).</summary>
    public static readonly IReadOnlyList<ProgressPhase> Study = [new("estudio.pasos", "calculando los pasos del movimiento", 10)];

    public static readonly IReadOnlyList<ProgressPhase> Interference = [new("choques.comprobar", "comprobando choques entre piezas", 8)];

    public static readonly IReadOnlyList<ProgressPhase> Fabricate =
    [
        new("fab.interferencias", "comprobando choques antes de exportar", 8),
        new("fab.teselar", "teselando las piezas modeladas", 3),
        new("fab.escribir", "escribiendo las plantillas, los planos y las mallas", 6),
    ];

    public static readonly IReadOnlyList<ProgressPhase> ExportStep =
    [
        new("step.regenerar", "regenerando las piezas", 3),
        new("step.copiar", "copiando las formas exactas", 1),
        new("step.escribir", "escribiendo el STEP", 4),
    ];

    public static readonly IReadOnlyList<ProgressPhase> ExportObj = [new("obj.preparar", "reuniendo las mallas", 1), new("obj.escribir", "escribiendo el OBJ", 2)];

    /// <summary>Exportar un plano (PDF y DXF): recomponerlo con el montaje de ahora, el PDF y el DXF (en otro hilo, para que la barra se repinte).</summary>
    public static readonly IReadOnlyList<ProgressPhase> Drawing =
    [
        new("plano.componer", "recomponiendo el plano con el montaje", 3),
        new("plano.pdf", "escribiendo el PDF", 3),
        new("plano.dxf", "escribiendo el DXF", 1),
    ];

    public static readonly IReadOnlyList<ProgressPhase> Import = [new("importar.leer", "leyendo y convirtiendo el archivo", 6)];

    /// <summary>El informe: las vistas 3D, el esquema, las tablas y el osciloscopio, y abrir la página.</summary>
    public static readonly IReadOnlyList<ProgressPhase> Report =
    [
        new("informe.vistas", "capturando las vistas 3D", 2),
        new("informe.esquema", "dibujando el esquema", 2),
        new("informe.tablas", "armando las tablas", 1),
        new("informe.osciloscopio", "capturando el osciloscopio", 1),
        new("informe.abrir", "abriendo el informe", 1),
    ];
}
