// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;

namespace Unicomp.Core.Tests;

/// <summary>diseno-cad.md §4.4 y C1.4: expresiones con unidades, funciones, ciclos y la tabla de variables.</summary>
public sealed class ExpressionTests
{
    private static Quantity Eval(string text, Func<string, Quantity?>? lookup = null) => Expression.Parse(text).Evaluate(lookup ?? (_ => null));

    [Theory]
    [InlineData("2 + 3 * 4", 14)]
    [InlineData("(2 + 3) * 4", 20)]
    [InlineData("2 ^ 3 ^ 2", 512)]
    [InlineData("-2 ^ 2", -4)]
    [InlineData("10 / 4", 2.5)]
    [InlineData("min(3, 1, 2)", 1)]
    [InlineData("max(3, 7)", 7)]
    [InlineData("abs(-4.5)", 4.5)]
    [InlineData("sqrt(16)", 4)]
    [InlineData("round(2.5)", 3)]
    [InlineData("ceil(2.1)", 3)]
    [InlineData("floor(2.9)", 2)]
    [InlineData("sin(30)", 0.5)]
    [InlineData("cos(60 deg)", 0.5)]
    [InlineData("if(3 > 2, 10, 20)", 10)]
    [InlineData("if(3 <= 2, 10, 20)", 20)]
    [InlineData("2 == 2", 1)]
    [InlineData("1e2", 100)]
    [InlineData("2,5", 2.5)]
    [InlineData("pi", Math.PI)]
    public void Arithmetic_and_functions(string text, double expected) => Assert.Equal(expected, Eval(text).Value, 12);

    [Fact]
    public void Units_convert_to_mm_and_degrees()
    {
        Assert.Equal(new Quantity(25.4, 1), Eval("1 in"));
        Assert.Equal(new Quantity(15, 1), Eval("1.5cm"));
        Assert.Equal(new Quantity(1000, 1), Eval("1 m"));
        Assert.Equal(180 / Math.PI, Eval("1 rad").Value, 12);
        Assert.Equal(new Quantity(45, 0, 1), Eval("45°"));
        Assert.Equal(new Quantity(2.5, 1), Eval("2,5 mm"));
        Assert.Equal(new Quantity(50, 2), Eval("5 mm * 10 mm"));
        Assert.Equal(new Quantity(5, 1), Eval("sqrt(25 mm * 1 mm)"));
    }

    [Fact]
    public void A_pure_number_takes_the_unit_of_the_other_operand()
    {
        Assert.Equal(new Quantity(7, 1), Eval("5 mm + 2"));
        Assert.Equal(new Quantity(1, 1), Eval("min(3 mm, 1)"));
    }

    [Theory]
    [InlineData("3 mm + 30 deg", "una longitud")]
    [InlineData("sin(3 mm)", "ángulo")]
    [InlineData("2 ^ (1 mm)", "exponente")]
    [InlineData("sqrt(5 mm)", "raíz")]
    [InlineData("1 / 0", "división")]
    [InlineData("foo(1)", "foo")]
    [InlineData("(1 + 2", "paréntesis")]
    [InlineData("3 kg", "unidad")]
    [InlineData("", "vacía")]
    [InlineData("ancho * 2", "ancho")]
    public void Errors_say_what_is_wrong(string text, string fragment)
    {
        var e = Assert.Throws<ExpressionException>(() => Eval(text));
        Assert.Contains(fragment, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_are_listed_in_order()
    {
        Assert.Equal(["espesor", "kerf", "D1@Boceto2"], Expression.Parse("espesor*2 + kerf - D1@Boceto2 + espesor").Names);
    }

    [Fact]
    public void Variable_table_is_evaluated_in_dependency_order()
    {
        var v = VariableTable.Evaluate([("ancho", "alto * 2", "mm"), ("alto", "T + 10", "mm"), ("T", "3", "mm"), ("giro", "30", "deg")]);
        Assert.Empty(v.Errors);
        Assert.Equal(new Quantity(26, 1), v.Values["ancho"]);
        Assert.Equal(new Quantity(3, 1), v.Values["T"]);
        Assert.Equal(new Quantity(30, 0, 1), v.Values["giro"]);
    }

    [Fact]
    public void Cycles_are_reported_with_names()
    {
        var v = VariableTable.Evaluate([("ancho", "alto + 1", "mm"), ("alto", "ancho * 2", "mm"), ("libre", "4", "mm")]);
        Assert.Equal(new Quantity(4, 1), v.Values["libre"]);
        Assert.Contains("«ancho» depende de «alto», que depende de «ancho»", v.Errors["ancho"], StringComparison.Ordinal);
        Assert.True(v.Errors.ContainsKey("alto"));
    }

    [Fact]
    public void Bad_and_repeated_names_are_errors()
    {
        var v = VariableTable.Evaluate([("2x", "1", "mm"), ("a", "1", "mm"), ("a", "2", "mm"), ("pi", "3", "mm")]);
        Assert.True(v.Errors.ContainsKey("2x"));
        Assert.Contains("repetida", v.Errors["a"], StringComparison.Ordinal);
        Assert.True(v.Errors.ContainsKey("pi"));
    }

    [Fact]
    public void Outer_scope_resolves_unknown_names()
    {
        var globals = VariableTable.Evaluate([("T", "3", "mm")]);
        var local = VariableTable.Evaluate([("ancho", "T * 10", "mm")], globals.Lookup);
        Assert.Equal(new Quantity(30, 1), local.Values["ancho"]);
    }
}
