// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.App.Views.Catalog.Logic;

/// <summary>Una sección del catálogo: clave estable (ajustes) y título visible.</summary>
public sealed record CatalogSection(string Key, string Title);

/// <summary>
/// Las secciones de diseno.md §3.1 en orden fijo: Favoritos, Recientes y las categorías de <c>catalogo.json</c>, con
/// «basicos» partida por prefijo de referencia en Pasivos, Semiconductores, Entrada y Protoboard y cables.
/// </summary>
public static class CatalogSections
{
    public const string Favorites = "favoritos";
    public const string Recent = "recientes";
    /// <summary>Las piezas de componentes/mecanica/&lt;grupo&gt; (carro, estructura…) van juntas (D-015).</summary>
    public const string Mechanics = "mecanica";

    public static IReadOnlyList<CatalogSection> All { get; } =
    [
        new(Favorites, "Favoritos"),
        new(Recent, "Recientes"),
        new("propios", "Mis piezas"),
        new("pasivos", "Pasivos"),
        new("semiconductores", "Semiconductores"),
        new("entrada", "Entrada"),
        new("protoboard", "Protoboard y cables"),
        new("sensores", "Sensores"),
        new("alimentacion", "Alimentación"),
        new("actuadores", "Actuadores"),
        new("drivers", "Drivers"),
        new("modulos", "Módulos"),
        new("micros", "Microcontroladores"),
        // «Piezas mecánicas» y no «Mecánica», que es la pestaña del CAD; la clave sigue igual para no perder el plegado guardado.
        new(Mechanics, "Piezas mecánicas"),
    ];

    /// <summary>Clave de la sección de un componente por su categoría y, en «basicos», por su prefijo.</summary>
    public static string KeyOf(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Category.StartsWith(Mechanics, StringComparison.Ordinal)) return Mechanics;
        if (definition.Category != "basicos") return definition.Category;
        return definition.ReferencePrefix switch
        {
            "R" or "C" or "L" => "pasivos",
            "S" or "RV" => "entrada",
            "BB" or "J" or "W" => "protoboard",
            // shortcut: U (integrados, disipadores) y BZ (zumbador) caen en Semiconductores; si Daniel quiere una quinta sección, se añade aquí.
            _ => "semiconductores",
        };
    }

    /// <summary>Clave en <c>AppSettings.Sections</c> del plegado de una sección del catálogo.</summary>
    public static string SettingKey(string sectionKey) => "catalogo." + sectionKey;

    /// <summary>Iniciales para el rectángulo que sustituye a la miniatura mientras no existe («LED 5mm Rojo» → «L5»).</summary>
    public static string Initials(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var parts = definition.Name.Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0][0]}{parts[1][0]}".ToUpperInvariant() : definition.Name[..Math.Min(2, definition.Name.Length)].ToUpperInvariant();
    }
}
