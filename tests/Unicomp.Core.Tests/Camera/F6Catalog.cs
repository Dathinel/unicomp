// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Tests.Devices;

namespace Unicomp.Core.Tests.Camera;

/// <summary>
/// El catálogo de F4 más las piezas de F6 (extracto de la biblioteca en <c>Datos\catalogo-f6.json</c>): las dos webcams con su bloque
/// <c>camera</c>, el micrófono MAX4466 y el marcador ArUco.
/// </summary>
internal static class F6Catalog
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f6.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return F4Catalog.Catalog with { Components = [.. F4Catalog.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    public static ComponentCatalog Catalog => s_catalog.Value;
}
