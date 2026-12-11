// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Serialization;

/// <summary>Versión de montaje.json (catalogo.json lleva la suya). JSON solo con generador de fuente. v2: alumno, asignatura, notas, medidas, guía y rieles partidos; todo opcional, así que un v1 carga con los valores por defecto. v3 (todo opcional: un v1 o v2 carga igual): varias protoboards (layout3D.boards con posición y giro, y «board» en los huecos que no son de la primera) y piezas sueltas en la mesa con cualquier giro, y un v1 o v2 carga con su única placa («board» y «splitRails») en el centro; en el esquema un símbolo por canal (unit), cajas compactas (compact), cables partidos en etiquetas de red (gap) y si el alumno lo colocó a mano (manual; un v2 se abre como manual); en las piezas la señal de una fuente (signal) y el estímulo de un sensor (stimulus). v4 (D-013): la sección mecánica (mechanics); un v3 carga con ella vacía. v5 (rondas E0 y A0): «uid» inmutable en cada componente (un v4 recibe Uid deterministas de su referencia al abrir) y la sección «animation» (opcional).</summary>
public static class FormatVersion
{
    public const int Current = 6;
}
