// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests;

/// <summary>Unión-búsqueda: partición de los elementos en conjuntos disjuntos, con compresión de caminos.</summary>
public class UnionFindTests
{
    [Fact]
    public void Unir_y_encontrar_conjunta_los_elementos()
    {
        var uf = new UnionFind<string>();
        uf.Union("a", "b");
        uf.Union("b", "c");

        Assert.True(uf.Same("a", "c"));
        Assert.True(uf.Same("b", "a"));
        Assert.Equal(uf.Find("a"), uf.Find("c"));
    }

    [Fact]
    public void Conjuntos_distintos_no_se_mezclan()
    {
        var uf = new UnionFind<int>();
        uf.Union(1, 2);
        uf.Union(3, 4);

        Assert.False(uf.Same(1, 3));
        Assert.False(uf.Same(2, 4));
        Assert.Equal(2, uf.Groups().Count);
    }

    [Fact]
    public void El_recuento_de_grupos_baja_al_unir_y_unir_lo_ya_unido_no_cambia_nada()
    {
        var uf = new UnionFind<int>();
        uf.Union(1, 2);
        uf.Union(3, 4);
        Assert.Equal(2, uf.Groups().Count);

        uf.Union(2, 3);
        Assert.Single(uf.Groups());

        // Unir dos que ya estaban juntos no parte ni duplica el conjunto.
        uf.Union(1, 4);
        uf.Union(4, 4);
        Assert.Single(uf.Groups());
        Assert.Equal(4, uf.Groups()[0].Count);
    }

    [Fact]
    public void Encontrar_un_elemento_nuevo_lo_crea_solo()
    {
        var uf = new UnionFind<int>();
        Assert.Equal(7, uf.Find(7));
        Assert.False(uf.Same(7, 8));
        Assert.Equal(2, uf.Groups().Count);
    }

    [Fact]
    public void Una_cadena_larga_mantiene_un_solo_conjunto()
    {
        // 500 elementos encadenados: la compresión de caminos no rompe Find ni Groups.
        var uf = new UnionFind<int>();
        for (int i = 0; i < 499; i++) uf.Union(i, i + 1);

        var groups = uf.Groups();
        Assert.Single(groups);
        Assert.Equal(500, groups[0].Count);
        Assert.True(uf.Same(0, 499));
        Assert.Equal(uf.Find(0), uf.Find(499));
    }

    [Fact]
    public void Los_grupos_salen_en_orden_de_primera_aparicion()
    {
        var uf = new UnionFind<string>();
        uf.Union("b", "c");
        uf.Find("a");
        var groups = uf.Groups();

        Assert.Equal(2, groups.Count);
        Assert.Equal("b", groups[0][0]);
        Assert.Equal("a", groups[1][0]);
    }
}
