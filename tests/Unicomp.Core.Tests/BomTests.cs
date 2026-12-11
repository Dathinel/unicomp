// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Bom;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class BomTests
{
    [Fact]
    public void Groups_components_by_name_and_value_and_wires_by_color_with_length()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r1 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var r2 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20), value: 1000);
        var r3 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 30));
        var v = views.AddComponent("fuente_dc");
        views.Connect3D(Terminal.Of(new PinRef(v, "+")), Terminal.Of(new Hole("a", 10)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("a", 14)), Terminal.Of(new Hole("a", 20)), "amarillo");
        views.Connect3D(Terminal.Of(new Hole("a", 24)), Terminal.Of(new Hole("a", 30)), "amarillo");

        var bom = BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);
        Assert.Equal(3, bom.Components.Count);
        var r330 = bom.Components.Single(l => l.Name == "Resistencia 330 Ω" && l.Value == "330 Ω");
        Assert.Equal(2, r330.Quantity);
        Assert.Equal([r1, r3], r330.References);
        Assert.Equal([r2], bom.Components.Single(l => l.Value == "1 kΩ").References);
        Assert.Equal(2, bom.Wires.Count);
        var yellow = bom.Wires.Single(w => w.Color == "amarillo");
        Assert.Equal(2, yellow.Count);
        Assert.InRange(yellow.LengthMeters, 0.03f, 0.2f);

        var csv = BillOfMaterials.Csv(bom);
        Assert.StartsWith("Componente;Cantidad;Valor;Referencias\r\n", csv.ReplaceLineEndings("\r\n"), StringComparison.Ordinal);
        Assert.Contains($"Resistencia 330 Ω;2;330 Ω;{r1} {r3}", csv, StringComparison.Ordinal);
        Assert.Contains("Cable;Cantidad;Largo total (cm)", csv, StringComparison.Ordinal);
        Assert.Matches(@"amarillo;2;\d+\.\d", csv);

        // «Copiar como tabla» (C4): tres columnas en todas las filas, cables con su largo en cm y coma decimal.
        var tsv = BillOfMaterials.Tsv(bom);
        var rows = tsv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Componente\tCantidad\tValor", rows[0].TrimEnd('\r'));
        Assert.Equal(7, rows.Length);
        Assert.Contains("Protoboard 830\t1\t", tsv, StringComparison.Ordinal);
        Assert.All(rows, row => Assert.Equal(3, row.Split('\t').Length));
        Assert.Contains("Resistencia 330 Ω\t2\t330 Ω", tsv, StringComparison.Ordinal);
        Assert.Matches(@"Cable amarillo\t2\t\d+,\d cm", tsv);
    }

    [Fact]
    public void Csv_quotes_cells_with_separators()
    {
        var csv = BillOfMaterials.Csv(new BomList([new BomLine("Raro; con \"comillas\"", 1, "", ["X1"])], []));
        Assert.Contains("\"Raro; con \"\"comillas\"\"\";1;;X1", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void Potenciometro_lleva_su_valor_y_dos_resistencias_distintas_no_se_agrupan()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var pot = views.AddComponent("potenciometro_10k");
        var r330 = views.AddComponent("resistencia_330");
        var r1k = views.AddComponent("resistencia_330", value: 1000);

        var bom = BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);
        Assert.Equal(3, bom.Components.Count);
        Assert.Equal([pot], bom.Components.Single(l => l.Value == "10 kΩ").References);
        Assert.Equal([r330], bom.Components.Single(l => l.Value == "330 Ω").References);
        Assert.Equal([r1k], bom.Components.Single(l => l.Value == "1 kΩ").References);
    }

    [Fact]
    public void The_protoboards_are_in_the_list_by_kind()
    {
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        views.AddBoard(BreadboardKind.Points400);
        views.AddBoard(BreadboardKind.Points830);

        var bom = BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);

        Assert.Empty(bom.Components);
        Assert.Equal([("Protoboard 830", 2), ("Protoboard 400", 1)], bom.Boards.Select(l => (l.Name, l.Quantity)));
        Assert.Contains("Protoboard 830;2;;", BillOfMaterials.Csv(bom), StringComparison.Ordinal);
        Assert.Contains("Protoboard 400;1;;", BillOfMaterials.Csv(bom), StringComparison.Ordinal);
    }
}
