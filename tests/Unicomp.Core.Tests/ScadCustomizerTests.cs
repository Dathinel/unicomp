// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

public class ScadCustomizerTests
{
    [Theory]
    [InlineData("42", ScadValueKind.Number)]
    [InlineData("12.5", ScadValueKind.Number)]
    [InlineData("-2.5", ScadValueKind.Number)]
    [InlineData("1e3", ScadValueKind.Number)]
    [InlineData(".5", ScadValueKind.Number)]
    [InlineData("\"texto\"", ScadValueKind.Text)]
    [InlineData("\"dice \\\"hola\\\"\"", ScadValueKind.Text)]
    [InlineData("true", ScadValueKind.Bool)]
    [InlineData("false", ScadValueKind.Bool)]
    [InlineData("[260, -2.5, 1e3]", ScadValueKind.Vector)]
    public void Literal_ReconoceTipoYSeIncluye(string literal, ScadValueKind kind)
    {
        Assert.Equal(kind, ScadCustomizer.Kind(literal));
        var p = Assert.Single(ScadCustomizer.Parse($"dato = {literal};"));
        Assert.Equal("dato", p.Name);
        Assert.Equal(literal, p.Value);
        Assert.Equal(kind, p.Kind);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[ ]")]
    [InlineData("b + 2")]
    [InlineData("[1, b]")]
    [InlineData("sin(30)")]
    [InlineData("\"a\" + \"b\"")]
    [InlineData("true ? 1 : 0")]
    public void Expresion_NoTieneTipoNiParametro(string value)
    {
        Assert.Null(ScadCustomizer.Kind(value));
        Assert.Empty(ScadCustomizer.Parse($"dato = {value};"));
    }

    [Theory]
    [InlineData("[10:100]", 10, null, 100)]
    [InlineData("[0:5:100]", 0, 5.0, 100)]
    [InlineData("[100]", 0, null, 100)]
    public void Rango_DaMinPasoYMax(string comment, double min, double? step, double max)
    {
        var p = Assert.Single(ScadCustomizer.Parse($"ancho = 20; // {comment}"));
        Assert.Equal(min, p.Min);
        Assert.Equal(step, p.Step);
        Assert.Equal(max, p.Max);
        Assert.Empty(p.Options);
    }

    [Theory]
    [InlineData("\"a\"", "[a, b, c]", "a,b,c")]
    [InlineData("10", "[10:Pequeño, 20:Grande]", "10,20")]
    public void Opciones_ConservaValoresSinEtiquetas(string value, string comment, string expected)
    {
        var p = Assert.Single(ScadCustomizer.Parse($"dato = {value}; // {comment}"));
        Assert.Equal(expected.Split(','), p.Options);
        Assert.Null(p.Min);
        Assert.Null(p.Max);
    }

    [Theory]
    [InlineData("/* [Seleccion] */\na = 1;\n/* [Hidden] */\nb = 2;", "Seleccion")]
    [InlineData("/* [Hidden] */\nb = 2;\n/* [Visible] */\na = 1;", "Visible")]
    [InlineData("/* comentario\nb = 2;\nvarias lineas */\na = 1;", "")]
    [InlineData("if (true) {\nb = 2;\n}\na = 1;", "")]
    [InlineData("a = 1;\nmodule pieza() {\nb = 2;\n}\nc = 3;", "")]
    [InlineData("a = 1;\nfunction doble(x) = 2*x;\nb = 2;", "")]
    [InlineData("$fn = 40;\na = 1;", "")]
    public void Parse_RespetaVisibilidadYNivelSuperior(string source, string group)
    {
        var p = Assert.Single(ScadCustomizer.Parse(source));
        Assert.Equal("a", p.Name);
        Assert.Equal("1", p.Value);
        Assert.Equal(group, p.Group);
    }

    [Fact]
    public void Repetida_ConservaUltimoValorYDescripcion()
    {
        var p = Assert.Single(ScadCustomizer.Parse("a = 1;\n// ultima\na = 2; // misma linea"));
        Assert.Equal("2", p.Value);
        Assert.Equal("ultima", p.Description);
    }

    [Theory]
    [InlineData("12,5", "12.5")]
    [InlineData("1e3", "1000")]
    [InlineData(".5", "0.5")]
    [InlineData("-2", "-2")]
    public void Numero_NormalizaLiteral(string input, string expected)
    {
        var result = ScadCustomizer.Literal(new("dato", "0", ScadValueKind.Number), input);
        Assert.Equal(expected, result.Literal);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("9")]
    [InlineData("101")]
    public void FueraDeRango_ExplicaLimites(string input)
    {
        var p = new ScadParameter("ancho", "20", ScadValueKind.Number) { Min = 10, Max = 100 };
        var result = ScadCustomizer.Literal(p, input);
        Assert.Null(result.Literal);
        Assert.Contains("entre", result.Error);
    }

    [Theory]
    [InlineData("sí", "true")]
    [InlineData("no", "false")]
    public void Booleano_AceptaTextoEnEspanol(string input, string expected)
    {
        var result = ScadCustomizer.Literal(new("activo", "true", ScadValueKind.Bool), input);
        Assert.Equal(expected, result.Literal);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("dice \"hola\"", "\"dice \\\"hola\\\"\"")]
    [InlineData("carpeta\\pieza", "\"carpeta\\\\pieza\"")]
    public void Texto_EscapaComillasYBarras(string input, string expected)
    {
        var result = ScadCustomizer.Literal(new("texto", "\"\"", ScadValueKind.Text), input);
        Assert.Equal(expected, result.Literal);
        Assert.Null(result.Error);
    }

    [Fact]
    public void OpcionAjena_RechazaTexto()
    {
        var p = Assert.Single(ScadCustomizer.Parse("pieza = \"a\"; // [a, b, c]"));
        var result = ScadCustomizer.Literal(p, "d");
        Assert.Null(result.Literal);
        Assert.Contains("una de", result.Error);
    }

    [Fact]
    public void OpcionAjena_RechazaNumero()
    {
        var p = Assert.Single(ScadCustomizer.Parse("tamano = 10; // [10:Pequeño, 20:Grande]"));
        var result = ScadCustomizer.Literal(p, "15");
        Assert.Null(result.Literal);
        Assert.Contains("una de", result.Error);
    }

    [Theory]
    [InlineData("[260, 260]", true)]
    [InlineData("[]", false)]
    [InlineData("[260, ancho]", false)]
    public void Vector_ValidaEntrada(string input, bool valid)
    {
        var result = ScadCustomizer.Literal(new("cama", "[260, 260]", ScadValueKind.Vector), input);
        if (valid)
        {
            Assert.Equal(input, result.Literal);
            Assert.Null(result.Error);
        }
        else
        {
            Assert.Null(result.Literal);
            Assert.NotEmpty(result.Error!);
        }
    }

    [Theory]
    [InlineData("\"ensamble\"", "ensamble")]
    [InlineData("\"dice \\\"hola\\\"\"", "dice \"hola\"")]
    [InlineData("12.5", "12.5")]
    [InlineData("true", "true")]
    [InlineData("[260, 260]", "[260, 260]")]
    public void Display_MuestraValorSinComillas(string literal, string expected) =>
        Assert.Equal(expected, ScadCustomizer.Display(literal));

    [Fact]
    public void Chasis_ExtraeParametrosReales()
    {
        const string source = """
            /* [Seleccion] */
            pieza = "ensamble";
            cual = "chasis";            // con pieza = "ensamble_pieza": cual de las piezas
            $fn = 40;

            // ----------------------------------------------------------------- impresora y encajes
            cama = [260, 260];          // Creality Hi: volumen util 260 x 260 x 300
            margen_cama = 10;           // borde libre en la cama (falda / purga)
            tol = 0.2;                  // holgura de encaje POR LADO (colas de milano, remaches, cajas). Ajustar con la pieza de prueba

            // ----------------------------------------------------------------- uniones a presion
            rem_d = 4;                  // remache impreso: diametro del vastago (se imprime acostado, con caras planas)
            rem_agujero = rem_d + 2*tol;     // agujero pasante del remache (4.4)
            L = 180;                    // largo (config/parametros.yaml: vehiculo.largo_mm)
            W = 120;                    // ancho (vehiculo.ancho_mm)
            """;
        var parameters = ScadCustomizer.Parse(source).ToDictionary(p => p.Name);
        Assert.Equal(8, parameters.Count);
        Assert.All(parameters.Values, p => Assert.Equal("Seleccion", p.Group));
        Assert.Equal("\"ensamble\"", parameters["pieza"].Value);
        Assert.Equal("\"chasis\"", parameters["cual"].Value);
        Assert.Equal("con pieza = \"ensamble_pieza\": cual de las piezas", parameters["cual"].Description);
        Assert.Equal(ScadValueKind.Vector, parameters["cama"].Kind);
        Assert.Equal("[260, 260]", parameters["cama"].Value);
        Assert.Equal("0.2", parameters["tol"].Value);
        Assert.Equal("holgura de encaje POR LADO (colas de milano, remaches, cajas). Ajustar con la pieza de prueba", parameters["tol"].Description);
        Assert.False(parameters.ContainsKey("$fn"));
        Assert.False(parameters.ContainsKey("rem_agujero"));
    }
}
