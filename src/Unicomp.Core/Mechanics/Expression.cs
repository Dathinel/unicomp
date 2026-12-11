// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Medida de una lámina: un número o una expresión en <c>T</c> (espesor nominal), <c>Kerf</c> y las variables del modelo
/// (diseno-mecanica.md §2.2): «T», «186-T», «T+0.1», «(W-2*T)/2». En el JSON va como número si es constante y como texto si no.
/// Operadores + − * / y paréntesis; sin funciones (no hacen falta para ranuras, pestañas y largos).
/// </summary>
[JsonConverter(typeof(ExprJsonConverter))]
public readonly record struct Expr
{
    private readonly string? _text;

    private Expr(double value, string? text)
    {
        Constant = value;
        _text = text;
    }

    /// <summary>El valor si no depende de nada (o 0 con un texto).</summary>
    public double Constant { get; }

    public bool IsConstant => _text is null;

    public string Text => _text ?? Constant.ToString("R", CultureInfo.InvariantCulture);

    public static Expr Of(double value) =>
        double.IsFinite(value) ? new(value, null) : throw new ArgumentOutOfRangeException(nameof(value), value, "Una medida tiene que ser un número finito.");

    /// <summary>Lee la expresión; si es un número, queda constante. Lanza <see cref="FormatException"/> con el motivo.</summary>
    public static Expr Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            return double.IsFinite(v) ? Of(v) : throw new FormatException($"«{text.Trim()}» no es un número finito.");
        _ = new Parser(text, null).Run();
        return new Expr(0, text.Trim());
    }

    public static implicit operator Expr(double value) => Of(value);

    public static Expr FromDouble(double value) => Of(value);

    /// <summary>Evalúa con las variables (T, Kerf…); una variable que falte lanza <see cref="KeyNotFoundException"/>.</summary>
    public double Eval(IReadOnlyDictionary<string, double> variables) => _text is null ? Constant : new Parser(_text, variables).Run();

    public override string ToString() => Text;

    /// <summary>Descenso recursivo: suma → producto → unario → átomo.</summary>
    private ref struct Parser(string text, IReadOnlyDictionary<string, double>? variables)
    {
        private readonly ReadOnlySpan<char> _s = text;
        private int _i;

        public double Run()
        {
            double v = Sum();
            Skip();
            if (_i < _s.Length) throw new FormatException($"«{text}»: sobra «{_s[_i..].ToString()}».");
            return v;
        }

        private double Sum()
        {
            double v = Product();
            while (true)
            {
                Skip();
                if (Eat('+')) v += Product();
                else if (Eat('-')) v -= Product();
                else return v;
            }
        }

        private double Product()
        {
            double v = Unary();
            while (true)
            {
                Skip();
                if (Eat('*')) v *= Unary();
                else if (Eat('/')) v /= Unary();
                else return v;
            }
        }

        private double Unary()
        {
            Skip();
            if (Eat('-')) return -Unary();
            if (Eat('+')) return Unary();
            return Atom();
        }

        private double Atom()
        {
            Skip();
            if (Eat('('))
            {
                double v = Sum();
                Skip();
                if (!Eat(')')) throw new FormatException($"«{text}»: falta un «)».");
                return v;
            }

            int start = _i;
            if (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.'))
            {
                while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.' || _s[_i] is 'e' or 'E' || (_s[_i] is '+' or '-' && _s[_i - 1] is 'e' or 'E'))) _i++;
                return double.Parse(_s[start.._i], NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
            if (_i == start) throw new FormatException($"«{text}»: se esperaba un número o una variable en la posición {start + 1}.");
            string name = _s[start.._i].ToString();
            if (variables is null) return 0;
            return variables.TryGetValue(name, out double value) ? value : throw new KeyNotFoundException($"«{text}»: no hay variable «{name}».");
        }

        private void Skip()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        private bool Eat(char c)
        {
            if (_i < _s.Length && _s[_i] == c)
            {
                _i++;
                return true;
            }

            return false;
        }
    }
}

/// <summary>Número si es constante; texto si es una expresión.</summary>
public sealed class ExprJsonConverter : JsonConverter<Expr>
{
    public override Expr Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Number => Expr.Of(reader.GetDouble()),
        JsonTokenType.String => ParseOrThrow(reader.GetString()!),
        _ => throw new JsonException("Una medida es un número o una expresión entre comillas."),
    };

    public override void Write(Utf8JsonWriter writer, Expr value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value.IsConstant) writer.WriteNumberValue(Math.Round(value.Constant, 6));
        else writer.WriteStringValue(value.Text);
    }

    private static Expr ParseOrThrow(string text)
    {
        try
        {
            return Expr.Parse(text);
        }
        catch (FormatException ex)
        {
            throw new JsonException(ex.Message, ex);
        }
    }
}
