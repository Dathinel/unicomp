// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Tests.Cosim;

namespace Unicomp.Core.Tests.Devices;

/// <summary>
/// El catálogo de las pruebas más las piezas de los dispositivos de F4 (extracto de la biblioteca en <c>Datos\catalogo-f4.json</c>,
/// con el DS18B20 en TO-92 y en sonda de la biblioteca 3D).
/// </summary>
internal static class F4Catalog
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return EstacionMeteoTests.Catalog with { Components = [.. EstacionMeteoTests.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    public static ComponentCatalog Catalog => s_catalog.Value;
}
