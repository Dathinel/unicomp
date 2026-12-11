// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests;

/// <summary>El portapapeles del esquema: piezas con referencias nuevas, cables entre ellas, desplazamiento y datos raros.</summary>
public class SchematicClipboardTests
{
    private static (EditorSession Editor, string R, string Led) TwoWithWire()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10), value: 4700);
        var led = editor.Views.AddComponent("led_5mm_rojo", new Point2(20, 20));
        editor.Views.Connect(new PinRef(r, "2"), new PinRef(led, "A"));
        return (editor, r, led);
    }

    [Fact]
    public void Copiar_lleva_las_piezas_con_su_simbolo_y_solo_los_cables_internos()
    {
        var (editor, r, led) = TwoWithWire();
        var other = editor.Views.AddComponent("resistencia_330", new Point2(30, 10));
        editor.Views.Connect(new PinRef(other, "1"), new PinRef(r, "1"));

        var clip = SchematicClipboard.From(editor.Views, [r, led]);

        // Dos piezas y un solo cable: el que va a R3 queda fuera por no estar copiada.
        Assert.Equal(2, clip.Items.Count);
        Assert.Single(clip.Wires);
        Assert.Equal((0, "2", 1, "A"), (clip.Wires[0].A, clip.Wires[0].PinA, clip.Wires[0].B, clip.Wires[0].PinB));
        Assert.Equal(4700, clip.Items[0].Value);
        Assert.Equal("led_5mm_rojo", clip.Items[1].DefinitionId);
    }

    [Fact]
    public void Copiar_y_pegar_una_fuente_con_senal_conserva_la_senal()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var v = editor.Views.AddComponent("fuente_dc", new Point2(10, 10));
        editor.Views.SetSignal(v, new SignalSpec(SignalShape.File, Delay: 0.05, Table: "0 1\n1e-3 2\n"));

        var pasted = editor.Views.Paste(SchematicClipboard.From(editor.Views, [v]), new Point2(6, 4));

        // La copia es la misma pieza salvo la referencia: sin la señal sería una continua que la original no era.
        var copy = editor.Views.Circuit.Component(pasted[0]);
        Assert.Equal(editor.Views.Circuit.Component(v) with { Reference = pasted[0], Uid = copy.Uid }, copy);
        // Y otra identidad (E0): pegar crea una pieza nueva.
        Assert.NotEqual(editor.Views.Circuit.Component(v).Uid, copy.Uid);
    }

    [Fact]
    public void Pegar_da_referencias_nuevas_y_desplaza_el_desplazamiento()
    {
        var (editor, r, led) = TwoWithWire();
        var clip = SchematicClipboard.From(editor.Views, [r, led]);
        var offset = new Point2(6, 4);

        var pasted = editor.Views.Paste(clip, offset);

        // R1 → R2 y LED1 → LED2: referencias nuevas, no duplicadas.
        Assert.Equal(2, pasted.Count);
        Assert.DoesNotContain(pasted[0], editor.Views.Circuit.Components.SkipLast(2).Select(c => c.Reference));
        Assert.Equal(new Point2(10 + 6, 10 + 4), editor.Views.Schematic.SymbolOf(pasted[0])!.Position);
        Assert.Equal(new Point2(20 + 6, 20 + 4), editor.Views.Schematic.SymbolOf(pasted[1])!.Position);
        Assert.Equal(4700, editor.Views.Circuit.Component(pasted[0]).Value);
        Assert.True(editor.Views.Circuit.Connected(new PinRef(pasted[0], "2"), new PinRef(pasted[1], "A")));

        // Pegar otra vez crea otras referencias, sin pisar las anteriores.
        var second = editor.Views.Paste(clip, offset);
        Assert.NotEqual(pasted[0], second[0]);
        Assert.NotEqual(pasted[1], second[1]);
        Assert.Equal(6, editor.Views.Circuit.Components.Count);
    }

    [Fact]
    public void Pegar_un_portapapeles_vacio_no_anhade_nada()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var pasted = editor.Views.Paste(new SchematicClipboard([], []), new Point2(2, 2));

        Assert.Empty(pasted);
        Assert.Empty(editor.Views.Circuit.Components);
    }

    [Fact]
    public void Un_portapapeles_corrupto_se_rechaza_sin_dejar_el_circuito_a_medias()
    {
        var (editor, r, led) = TwoWithWire();
        var clip = SchematicClipboard.From(editor.Views, [r, led]);
        // Un cable que apunta a la pieza 5, que no existe en el portapapeles.
        var corrupt = clip with { Wires = [new ClipboardWire(0, "2", 5, "A", null)] };
        int before = editor.Views.Circuit.Components.Count;

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.Views.Paste(corrupt, new Point2(2, 2)));
        Assert.Equal(before, editor.Views.Circuit.Components.Count);
        Assert.Empty(editor.Views.Schematic.Symbols.Skip(2));
    }
}
