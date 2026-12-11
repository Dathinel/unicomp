// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>
/// Modo caos, semilla 102: arrastrar un rectángulo en el esquema de un montaje de 1500 piezas dejaba la interfaz más de 10 s. Para
/// la caja de cada símbolo se rehacían las redes del esquema enteras: cuadrático. Se hacen una vez por selección.
/// </summary>
public sealed class SchematicSelectRectangleTests
{
    [Fact]
    public void Seleccionar_con_un_rectangulo_entre_cientos_de_simbolos_es_lineal()
    {
        var catalog = TestCatalog.Create();
        string id = catalog.Components[0].Id;
        var assembly = new Assembly();
        for (int i = 0; i < 800; i++)
        {
            string reference = "X" + i;
            assembly.Circuit.Components.Add(new ComponentInstance(reference, id));
            assembly.Schematic.Symbols.Add(new SymbolPlacement(reference, new Point2(i % 40 * 20, i / 40 * 20)));
        }

        var session = new EditorSession(catalog, assembly);
        var clock = Stopwatch.StartNew();
        session.Schematic.SelectRectangle(new Point2(-100, -100), new Point2(100_000, 100_000));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"seleccionar 800 símbolos tardó {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(800, session.Schematic.Selection.Count);
    }
}
