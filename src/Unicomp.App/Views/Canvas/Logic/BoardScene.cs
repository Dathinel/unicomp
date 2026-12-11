// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>Marcas de la protoboard comunes al lienzo y al render fuera de línea.</summary>
internal static class BoardScene
{
    public static (List<(string, Vec3)> Text, List<(string, Vec3)> Plus, List<(string, Vec3)> Minus) Labels(BoardSet boards)
    {
        List<(string, Vec3)> text = [], plus = [], minus = [];
        foreach (var board in boards.Boards)
        {
            Vec3 World(float x, float z) => board.ToWorld(new Core.Geometry.Vector3(x, 0, z)).ToNumerics();
            Core.Geometry.Vector3 Local(string row, int column) => board.LocalPosition(board.At(row, column));
            float left = Local("a", 1).X - 1.2f * Breadboard.Pitch;
            float right = Local("a", board.Columns).X + 1.2f * Breadboard.Pitch;
            foreach (string row in Breadboard.TerminalRows)
            {
                float z = Local(row, 1).Z;
                text.Add((row, World(left, z)));
                text.Add((row, World(right, z)));
            }

            foreach (float z in new[] { Local("j", 1).Z - 0.8f * Breadboard.Pitch, Local("a", 1).Z + 0.8f * Breadboard.Pitch })
            {
                for (int c = 1; c <= board.Columns; c = c == 1 ? 5 : c + 5)
                {
                    text.Add((c.ToString(CultureInfo.InvariantCulture), World(Local("a", c).X, z)));
                }
            }

            foreach (string row in Breadboard.RailRows)
            {
                var list = row.EndsWith('+') ? plus : minus;
                string sign = row.EndsWith('+') ? "+" : "−";
                float z = Local(row, 1).Z;
                list.Add((sign, World(Local(row, 1).X - 1.6f * Breadboard.Pitch, z)));
                list.Add((sign, World(Local(row, board.RailHoles).X + 1.6f * Breadboard.Pitch, z)));
            }
        }

        return (text, plus, minus);
    }

    /// <summary>Línea roja por fuera de cada riel + y azul por dentro de cada riel −, a lo largo de sus huecos, en cada placa.</summary>
    public static TriangleMesh Rails(BoardSet boards, Vector4 positive, Vector4 negative)
    {
        var quads = new List<(TriangleMesh, Vec3)>();
        foreach (var board in boards.Boards)
        {
            float x0 = board.LocalPosition(board.At("top+", 1)).X - Breadboard.Pitch;
            float x1 = board.LocalPosition(board.At("top+", board.RailHoles)).X + Breadboard.Pitch;
            bool turned = Breadboard.Quarter(board.RotationDegrees) % 2 == 1;
            foreach (string row in Breadboard.RailRows)
            {
                bool plus = row.EndsWith('+');
                float z = board.LocalPosition(board.At(row, 1)).Z;
                float side = (z < 0 ? -1 : 1) * (plus ? 1 : -1);
                var center = board.ToWorld(new Core.Geometry.Vector3((x0 + x1) / 2, 0, z + side * 0.0017f)).ToNumerics() + new Vec3(0, 0.0002f, 0);
                quads.Add((Quad(center, turned ? 0.0004f : x1 - x0, turned ? x1 - x0 : 0.0004f, plus ? positive : negative), Vec3.Zero));
            }
        }

        return TriangleMesh.Combine(quads);
    }

    private static TriangleMesh Quad(Vec3 center, float sizeX, float sizeZ, Vector4 color)
    {
        float hx = sizeX / 2, hz = sizeZ / 2;
        Vec3[] positions = [new(center.X - hx, center.Y, center.Z - hz), new(center.X - hx, center.Y, center.Z + hz), new(center.X + hx, center.Y, center.Z + hz), new(center.X + hx, center.Y, center.Z - hz)];
        return new TriangleMesh(positions, [Vec3.UnitY, Vec3.UnitY, Vec3.UnitY, Vec3.UnitY], [color, color, color, color], [0u, 1u, 2u, 0u, 2u, 3u]);
    }

}
