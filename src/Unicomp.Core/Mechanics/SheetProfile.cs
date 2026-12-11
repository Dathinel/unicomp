// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Mechanics;

/// <summary>Vértice de un perfil: coordenadas en mm como expresiones (en T y Kerf) y el abultamiento del tramo que sale de él. En el JSON, [x, y] o [x, y, b].</summary>
[JsonConverter(typeof(ProfileVertexJsonConverter))]
public readonly record struct ProfileVertex(Expr X, Expr Y, double Bulge = 0);

public sealed record ProfilePath(Layer Layer, bool Closed, IReadOnlyList<ProfileVertex> Points);

public sealed record ProfileCircle(Layer Layer, Expr X, Expr Y, Expr R);

public sealed record ProfileText(Layer Layer, Expr X, Expr Y, double Height, string Value, double Angle = 0);

/// <summary>
/// Perfil de una lámina (diseno-mecanica.md §2.2): contornos cerrados (el exterior y sus agujeros) y trazos abiertos, cada uno con su
/// capa, más círculos y textos. Las medidas pueden depender del espesor nominal T y del Kerf, así que una ranura «T» sigue al material.
/// </summary>
public sealed record SheetProfile
{
    public IReadOnlyList<ProfilePath> Paths { get; init; } = [];
    public IReadOnlyList<ProfileCircle> Circles { get; init; } = [];
    public IReadOnlyList<ProfileText> Texts { get; init; } = [];

    /// <summary>El dibujo con las variables dadas (T, Kerf y las del modelo).</summary>
    public Drawing2D Evaluate(IReadOnlyDictionary<string, double> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var d = new Drawing2D();
        foreach (var p in Paths)
            d.Polylines.Add(new Polyline(p.Layer, [.. p.Points.Select(v => new Vertex(v.X.Eval(variables), v.Y.Eval(variables), v.Bulge))], p.Closed));
        foreach (var c in Circles) d.Circles.Add(new Circle(c.Layer, c.X.Eval(variables), c.Y.Eval(variables), c.R.Eval(variables)));
        foreach (var t in Texts) d.Texts.Add(new TextItem(t.Layer, t.X.Eval(variables), t.Y.Eval(variables), t.Height, t.Value, t.Angle));
        return d;
    }

    /// <summary>¿Alguna medida depende de esta variable?</summary>
    public bool Uses(string variable) =>
        Paths.SelectMany(p => p.Points).Any(v => Mentions(v.X, variable) || Mentions(v.Y, variable))
        || Circles.Any(c => Mentions(c.X, variable) || Mentions(c.Y, variable) || Mentions(c.R, variable))
        || Texts.Any(t => Mentions(t.X, variable) || Mentions(t.Y, variable));

    /// <summary>La variable como identificador entero: «L» no está en «Largo / 2».</summary>
    private static bool Mentions(Expr e, string variable)
    {
        if (e.IsConstant || variable.Length == 0) return false;
        static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
        string text = e.Text;
        for (int i = text.IndexOf(variable, StringComparison.Ordinal); i >= 0; i = text.IndexOf(variable, i + 1, StringComparison.Ordinal))
            if ((i == 0 || !Word(text[i - 1])) && (i + variable.Length == text.Length || !Word(text[i + variable.Length]))) return true;
        return false;
    }
}

public sealed class ProfileVertexJsonConverter : JsonConverter<ProfileVertex>
{
    private static readonly ExprJsonConverter Exprs = new();

    public override ProfileVertex Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Un vértice es [x, y] o [x, y, abultamiento].");
        reader.Read();
        var x = Exprs.Read(ref reader, typeof(Expr), options);
        reader.Read();
        var y = Exprs.Read(ref reader, typeof(Expr), options);
        reader.Read();
        double bulge = 0;
        if (reader.TokenType == JsonTokenType.Number)
        {
            bulge = reader.GetDouble();
            reader.Read();
        }

        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("Un vértice es [x, y] o [x, y, abultamiento].");
        return new ProfileVertex(x, y, bulge);
    }

    public override void Write(Utf8JsonWriter writer, ProfileVertex value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartArray();
        Exprs.Write(writer, value.X, options);
        Exprs.Write(writer, value.Y, options);
        if (value.Bulge != 0) writer.WriteNumberValue(Math.Round(value.Bulge, 9));
        writer.WriteEndArray();
    }
}
