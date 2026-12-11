// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;

namespace Unicomp.Core.Cad;

/// <summary>Una magnitud con su dimensión: potencia de longitud (mm) y de ángulo (grados). (0, 0) es un número puro.</summary>
public readonly record struct Quantity(double Value, int Length = 0, int Angle = 0)
{
    public bool IsPure => Length == 0 && Angle == 0;

    public string Unit => (Length, Angle) switch
    {
        (0, 0) => "",
        (1, 0) => "mm",
        (2, 0) => "mm²",
        (3, 0) => "mm³",
        (0, 1) => "°",
        _ => $"mm^{Length}·°^{Angle}",
    };
}

/// <summary>Error de una expresión o de la tabla de variables, con el texto en español para el alumno.</summary>
public sealed class ExpressionException(string message) : Exception(message);

/// <summary>
/// Expresiones de cotas y variables (diseno-cad.md §4.4): <c>+ − * / ^</c>, paréntesis, comparaciones, <c>min max abs sqrt
/// sin cos tan round ceil floor if</c>, la constante <c>pi</c> y unidades tras los números (<c>mm cm m in deg rad °</c>). Se
/// comprueba la dimensión: sumar un ángulo con una longitud es un error; un número sin unidad toma la del otro operando.
/// </summary>
public sealed class Expression
{
    private readonly Node _root;

    private Expression(string text, Node root) => (Text, _root) = (text, root);

    public string Text { get; }

    /// <summary>Los nombres de variable que usa, en orden de aparición y sin repetir.</summary>
    public IReadOnlyList<string> Names { get; private init; } = [];

    public static Expression Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string source = DecimalComma(text.Trim());
        if (source.Length == 0) throw new ExpressionException("La expresión está vacía.");
        var parser = new Parser(source);
        var root = parser.ParseAll();
        return new Expression(text, root) { Names = parser.Names };
    }

    /// <summary>Evalúa con <paramref name="lookup"/> para las variables; una desconocida es un error con su nombre.</summary>
    public Quantity Evaluate(Func<string, Quantity?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        var q = _root.Eval(lookup);
        if (double.IsNaN(q.Value) || double.IsInfinity(q.Value)) throw new ExpressionException($"«{Text}» no da un número (división por cero o raíz de un negativo).");
        return q;
    }

    // «2,5» o «2,5 mm» solos son un decimal con coma; dentro de min(2,5) la coma separa argumentos.
    private static string DecimalComma(string s)
    {
        int i = 0;
        if (i < s.Length && s[i] == '-') i++;
        int digits = i;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        if (i == digits || i >= s.Length || s[i] != ',') return s;
        int comma = i++;
        int after = i;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        if (i == after) return s;
        string rest = s[i..].Trim();
        return rest.Length == 0 || rest.All(c => char.IsLetter(c) || c == '°') ? string.Concat(s.AsSpan(0, comma), ".", s.AsSpan(comma + 1)) : s;
    }

    private abstract class Node
    {
        public abstract Quantity Eval(Func<string, Quantity?> lookup);
    }

    private sealed class Number(Quantity value) : Node
    {
        public override Quantity Eval(Func<string, Quantity?> lookup) => value;
    }

    private sealed class Variable(string name) : Node
    {
        public override Quantity Eval(Func<string, Quantity?> lookup) =>
            lookup(name) ?? throw new ExpressionException($"No existe la variable «{name}».");
    }

    private sealed class Unary(char op, Node operand) : Node
    {
        public override Quantity Eval(Func<string, Quantity?> lookup)
        {
            var q = operand.Eval(lookup);
            return op == '-' ? q with { Value = -q.Value } : q;
        }
    }

    private sealed class Binary(string op, Node left, Node right) : Node
    {
        public override Quantity Eval(Func<string, Quantity?> lookup)
        {
            var (a, b) = (left.Eval(lookup), right.Eval(lookup));
            switch (op)
            {
                case "+": { var (x, y) = Same(a, b, "+"); return x with { Value = x.Value + y.Value }; }
                case "-": { var (x, y) = Same(a, b, "-"); return x with { Value = x.Value - y.Value }; }
                case "*": return new Quantity(a.Value * b.Value, a.Length + b.Length, a.Angle + b.Angle);
                case "/": return new Quantity(a.Value / b.Value, a.Length - b.Length, a.Angle - b.Angle);
                case "^":
                    if (!b.IsPure) throw new ExpressionException("El exponente no puede llevar unidades.");
                    if (!a.IsPure && b.Value != Math.Round(b.Value)) throw new ExpressionException("Una magnitud con unidades solo se eleva a un entero.");
                    return new Quantity(Math.Pow(a.Value, b.Value), a.Length * (int)b.Value, a.Angle * (int)b.Value);
                default:
                    {
                        var (x, y) = Same(a, b, op);
                        bool r = op switch
                        {
                            "<" => x.Value < y.Value,
                            ">" => x.Value > y.Value,
                            "<=" => x.Value <= y.Value,
                            ">=" => x.Value >= y.Value,
                            "==" => Math.Abs(x.Value - y.Value) < 1e-9,
                            _ => Math.Abs(x.Value - y.Value) >= 1e-9,
                        };
                        return new Quantity(r ? 1 : 0);
                    }
            }
        }
    }

    private sealed class Call(string name, List<Node> args) : Node
    {
        public override Quantity Eval(Func<string, Quantity?> lookup)
        {
            Quantity Arg(int i) => args[i].Eval(lookup);
            void Count(int n)
            {
                if (args.Count != n) throw new ExpressionException($"«{name}» lleva {n} argumento{(n == 1 ? "" : "s")}.");
            }

            switch (name)
            {
                case "min" or "max":
                    {
                        if (args.Count < 1) throw new ExpressionException($"«{name}» lleva al menos un argumento.");
                        var best = Arg(0);
                        for (int i = 1; i < args.Count; i++)
                        {
                            var (x, y) = Same(best, Arg(i), name);
                            best = name == "min" ? (y.Value < x.Value ? y : x) : (y.Value > x.Value ? y : x);
                        }
                        return best;
                    }
                case "abs": Count(1); { var q = Arg(0); return q with { Value = Math.Abs(q.Value) }; }
                case "round": Count(1); { var q = Arg(0); return q with { Value = Math.Round(q.Value, MidpointRounding.AwayFromZero) }; }
                case "ceil": Count(1); { var q = Arg(0); return q with { Value = Math.Ceiling(q.Value) }; }
                case "floor": Count(1); { var q = Arg(0); return q with { Value = Math.Floor(q.Value) }; }
                case "sqrt":
                    {
                        Count(1);
                        var q = Arg(0);
                        if (q.Length % 2 != 0 || q.Angle % 2 != 0) throw new ExpressionException($"La raíz de una magnitud en {q.Unit} no tiene unidad.");
                        return new Quantity(Math.Sqrt(q.Value), q.Length / 2, q.Angle / 2);
                    }
                case "sin" or "cos" or "tan":
                    {
                        Count(1);
                        var q = Arg(0);
                        if (q.Length != 0 || q.Angle is not (0 or 1)) throw new ExpressionException($"«{name}» espera un ángulo, no una magnitud en {q.Unit}.");
                        double rad = q.Value * Math.PI / 180;
                        return new Quantity(name == "sin" ? Math.Sin(rad) : name == "cos" ? Math.Cos(rad) : Math.Tan(rad));
                    }
                case "if":
                    {
                        Count(3);
                        var c = Arg(0);
                        var (a, b) = Same(Arg(1), Arg(2), "if");
                        return c.Value != 0 ? a : b;
                    }
                default: throw new ExpressionException($"No conozco la función «{name}».");
            }
        }
    }

    /// <summary>Los dos operandos con la misma dimensión: un número puro toma la del otro.</summary>
    private static (Quantity, Quantity) Same(Quantity a, Quantity b, string op)
    {
        if (a.IsPure && !b.IsPure) a = a with { Length = b.Length, Angle = b.Angle };
        else if (b.IsPure && !a.IsPure) b = b with { Length = a.Length, Angle = a.Angle };
        if (a.Length != b.Length || a.Angle != b.Angle)
            throw new ExpressionException($"No se puede operar «{op}» entre {Describe(a)} y {Describe(b)}.");
        return (a, b);
    }

    private static string Describe(Quantity q) => (q.Length, q.Angle) switch
    {
        (1, 0) => "una longitud",
        (0, 1) => "un ángulo",
        (2, 0) => "un área",
        _ => $"una magnitud en {q.Unit}",
    };

    private sealed class Parser(string s)
    {
        private int _i;
        private readonly List<string> _names = [];

        public List<string> Names => _names;

        public Node ParseAll()
        {
            var n = Comparison();
            Skip();
            if (_i < s.Length) throw Error($"sobra «{s[_i..]}»");
            return n;
        }

        private ExpressionException Error(string what) => new($"Expresión «{s}»: {what}.");

        private void Skip()
        {
            while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++;
        }

        private bool Eat(string token)
        {
            Skip();
            if (string.CompareOrdinal(s, _i, token, 0, token.Length) != 0) return false;
            _i += token.Length;
            return true;
        }

        private Node Comparison()
        {
            var left = Additive();
            foreach (var op in (string[])["<=", ">=", "==", "!=", "<", ">"])
                if (Eat(op)) return new Binary(op, left, Additive());
            return left;
        }

        private Node Additive()
        {
            var n = Term();
            while (true)
            {
                if (Eat("+")) n = new Binary("+", n, Term());
                else if (Eat("-") || Eat("−")) n = new Binary("-", n, Term());
                else return n;
            }
        }

        private Node Term()
        {
            var n = UnaryOp();
            while (true)
            {
                if (Eat("*") || Eat("×") || Eat("·")) n = new Binary("*", n, UnaryOp());
                else if (Eat("/") || Eat("÷")) n = new Binary("/", n, UnaryOp());
                else return n;
            }
        }

        private Node UnaryOp()
        {
            if (Eat("-") || Eat("−")) return new Unary('-', UnaryOp());
            if (Eat("+")) return UnaryOp();
            return Power();
        }

        private Node Power()
        {
            var b = Primary();
            return Eat("^") ? new Binary("^", b, UnaryOp()) : b;
        }

        private Node Primary()
        {
            Skip();
            if (_i >= s.Length) throw Error("falta un valor al final");
            char c = s[_i];
            if (c == '(')
            {
                _i++;
                var n = Comparison();
                if (!Eat(")")) throw Error("falta cerrar un paréntesis");
                return n;
            }
            if (char.IsAsciiDigit(c) || c == '.') return NumberWithUnit();
            if (char.IsLetter(c) || c == '_')
            {
                int start = _i;
                while (_i < s.Length && (char.IsLetterOrDigit(s[_i]) || s[_i] is '_' or '@')) _i++;
                string name = s[start.._i];
                if (Eat("("))
                {
                    var args = new List<Node>();
                    if (!Eat(")"))
                    {
                        do args.Add(Comparison());
                        while (Eat(","));
                        if (!Eat(")")) throw Error($"falta cerrar «{name}(»");
                    }
                    return new Call(name.ToLowerInvariant(), args);
                }
                if (name == "pi") return new Number(new Quantity(Math.PI));
                if (!_names.Contains(name)) _names.Add(name);
                return new Variable(name);
            }
            throw Error($"no entiendo «{c}»");
        }

        private Number NumberWithUnit()
        {
            int start = _i;
            while (_i < s.Length && (char.IsAsciiDigit(s[_i]) || s[_i] == '.')) _i++;
            if (_i < s.Length && s[_i] is 'e' or 'E' && _i + 1 < s.Length && (char.IsAsciiDigit(s[_i + 1]) || s[_i + 1] is '-' or '+'))
            {
                _i += 2;
                while (_i < s.Length && char.IsAsciiDigit(s[_i])) _i++;
            }
            if (!double.TryParse(s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw Error($"«{s[start.._i]}» no es un número");
            int save = _i;
            Skip();
            int unitStart = _i;
            while (_i < s.Length && (char.IsLetter(s[_i]) || s[_i] == '°')) _i++;
            string unit = s[unitStart.._i];
            Quantity? q = unit switch
            {
                "mm" => new Quantity(v, 1),
                "cm" => new Quantity(v * 10, 1),
                "m" => new Quantity(v * 1000, 1),
                "in" => new Quantity(v * 25.4, 1),
                "deg" or "°" => new Quantity(v, 0, 1),
                "rad" => new Quantity(v * 180 / Math.PI, 0, 1),
                _ => null,
            };
            if (q is { } known) return new Number(known);
            // Tras un número solo puede ir una unidad: no hay multiplicación implícita («2 ancho» es un error).
            if (unit.Length > 0) throw Error($"«{unit}» no es una unidad (mm, cm, m, in, deg, rad)");
            _i = save;
            return new Number(new Quantity(v));
        }
    }
}

/// <summary>Variable del montaje o de la pieza (diseno-cad.md §4.4): nombre, expresión, unidad para los números puros y comentario.</summary>
public sealed record CadVariable(string Name, string Expr, string Unit = "mm", string Comment = "");

/// <summary>Resultado de evaluar la tabla de variables: valores y errores por nombre.</summary>
public sealed class VariableValues
{
    public Dictionary<string, Quantity> Values { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Errors { get; } = new(StringComparer.Ordinal);

    public Quantity? Lookup(string name) => Values.TryGetValue(name, out var q) ? q : null;
}

/// <summary>Evalúa una tabla de nombre → expresión en orden topológico; un ciclo se dice con nombres.</summary>
public static class VariableTable
{
    public static bool IsValidName(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '@') && name != "pi";

    /// <summary>Aplica la unidad de la variable a un resultado sin dimensión («3» con mm son 3 mm).</summary>
    public static Quantity WithUnit(Quantity q, string? unit) => !q.IsPure ? q : unit switch
    {
        "mm" => q with { Length = 1 },
        "cm" => new Quantity(q.Value * 10, 1),
        "m" => new Quantity(q.Value * 1000, 1),
        "in" => new Quantity(q.Value * 25.4, 1),
        "deg" or "°" => q with { Angle = 1 },
        "rad" => new Quantity(q.Value * 180 / Math.PI, 0, 1),
        _ => q,
    };

    /// <summary>Evalúa <paramref name="entries"/> (nombre, expresión, unidad) mirando primero las suyas y luego <paramref name="outer"/>.</summary>
    public static VariableValues Evaluate(IEnumerable<(string Name, string Expr, string? Unit)> entries, Func<string, Quantity?>? outer = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var result = new VariableValues();
        var table = new Dictionary<string, (string Expr, string? Unit)>(StringComparer.Ordinal);
        foreach (var (name, expr, unit) in entries)
        {
            if (!IsValidName(name)) result.Errors[name] = $"«{name}» no vale como nombre: letras, cifras y _, empezando por letra.";
            else if (!table.TryAdd(name, (expr, unit))) result.Errors[name] = $"«{name}» está repetida.";
        }
        var parsed = new Dictionary<string, Expression>(StringComparer.Ordinal);
        foreach (var (name, (expr, _)) in table)
        {
            try { parsed[name] = Expression.Parse(expr); }
            catch (ExpressionException e) { result.Errors[name] = e.Message; }
        }
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();

        Quantity? Resolve(string name)
        {
            if (result.Values.TryGetValue(name, out var done)) return done;
            if (!table.TryGetValue(name, out var entry)) return outer?.Invoke(name);
            if (result.Errors.TryGetValue(name, out var err)) throw new ExpressionException(err);
            if (state.GetValueOrDefault(name) == 1)
            {
                int at = path.IndexOf(name);
                var cycle = path.Skip(at).Append(name).ToList();
                var text = new StringBuilder($"«{cycle[0]}» depende de «{cycle[1]}»");
                for (int k = 2; k < cycle.Count; k++) text.Append(CultureInfo.InvariantCulture, $", que depende de «{cycle[k]}»");
                throw new ExpressionException(text.Append('.').ToString());
            }
            state[name] = 1;
            path.Add(name);
            try
            {
                var q = WithUnit(parsed[name].Evaluate(Resolve), entry.Unit);
                result.Values[name] = q;
                return q;
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
                state[name] = 2;
            }
        }

        foreach (var name in table.Keys)
        {
            if (result.Errors.ContainsKey(name) || result.Values.ContainsKey(name)) continue;
            try { Resolve(name); }
            catch (ExpressionException e) { result.Errors[name] = e.Message; }
        }
        return result;
    }
}
