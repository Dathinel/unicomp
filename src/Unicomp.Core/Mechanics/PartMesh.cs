// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Malla de una pieza importada (diseno-mecanica.md §2.2, MeshFile), en mm y con vértices compartidos: 3 floats por vértice y 3 índices
/// por triángulo. Se crea desde triángulos sueltos (STL, 3MF) fundiendo los vértices que coinciden a 1e-4 mm. Es inmutable.
/// </summary>
public sealed class PartMesh
{
    private const double Weld = 1e-4;
    private readonly Lazy<(double Volume, double Area, Vector3 Min, Vector3 Max, int OpenEdges, Vector3 Centroid)> _props;

    public PartMesh(float[] positions, uint[] triangles)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(triangles);
        if (positions.Length % 3 != 0 || triangles.Length % 3 != 0) throw new ArgumentException("Las posiciones y los triángulos van de 3 en 3.");
        foreach (uint i in triangles)
            if (i >= positions.Length / 3) throw new ArgumentException($"Índice {i} fuera de los {positions.Length / 3} vértices.");
        foreach (float f in positions)
            if (!float.IsFinite(f)) throw new ArgumentException("La malla tiene un vértice no finito.");
        Positions = positions;
        Triangles = triangles;
        _props = new(Compute);
        _stl = new(() => ToStlBody());
    }

    // Lo derivado se guarda aquí (la malla es inmutable): la malla en la cama por dirección de construcción y el STL. Sin esto, cada
    // comprobación, tanda, lista o autoguardado volvía a girar y a convertir las 234 mallas de las monedas.
    private readonly ConcurrentDictionary<Vector3, PartMesh> _onBed = new();
    private readonly Lazy<byte[]> _stl;

    /// <summary>La malla en la cama para esa dirección de construcción (la calcula <paramref name="make"/> la primera vez).</summary>
    internal PartMesh OnBed(Vector3 direction, Func<PartMesh, Vector3, PartMesh> make) => _onBed.GetOrAdd(direction, d => make(this, d));

    public float[] Positions { get; }
    public uint[] Triangles { get; }
    public int TriangleCount => Triangles.Length / 3;
    public int VertexCount => Positions.Length / 3;

    /// <summary>Volumen con signo (mm³): positivo si las normales miran afuera.</summary>
    public double Volume => _props.Value.Volume;
    public double Area => _props.Value.Area;
    public Vector3 Min => _props.Value.Min;
    public Vector3 Max => _props.Value.Max;
    public Vector3 Size => Max - Min;
    /// <summary>Centro de masa del sólido (mm).</summary>
    public Vector3 Centroid => _props.Value.Centroid;

    /// <summary>Aristas que no comparten exactamente dos triángulos, uno en cada sentido: 0 es una malla estanca y bien orientada.</summary>
    public int OpenEdges => _props.Value.OpenEdges;

    /// <summary>Estanca (§8: una malla abierta no sale a fabricación) y con volumen positivo.</summary>
    public bool IsClosed => OpenEdges == 0 && TriangleCount >= 4 && Volume > 0;

    public Vector3 Vertex(int i) => new(Positions[3 * i], Positions[3 * i + 1], Positions[3 * i + 2]);

    /// <summary>Desde triángulos sueltos (9 floats cada uno, como sale de un STL): funde los vértices que coinciden y quita los triángulos degenerados.</summary>
    public static PartMesh FromSoup(ReadOnlySpan<float> soup)
    {
        if (soup.Length % 9 != 0) throw new ArgumentException("Los triángulos sueltos van de 9 en 9 floats.");
        var map = new Dictionary<(long, long, long), uint>();
        var positions = new List<float>(soup.Length / 3);
        var triangles = new List<uint>(soup.Length / 3);
        Span<uint> tri = stackalloc uint[3];
        for (int t = 0; t < soup.Length; t += 9)
        {
            for (int k = 0; k < 3; k++)
            {
                float x = soup[t + 3 * k], y = soup[t + 3 * k + 1], z = soup[t + 3 * k + 2];
                var key = ((long)Math.Round(x / Weld), (long)Math.Round(y / Weld), (long)Math.Round(z / Weld));
                if (!map.TryGetValue(key, out uint index))
                {
                    index = (uint)(positions.Count / 3);
                    map[key] = index;
                    positions.Add(x);
                    positions.Add(y);
                    positions.Add(z);
                }

                tri[k] = index;
            }

            if (tri[0] == tri[1] || tri[1] == tri[2] || tri[0] == tri[2]) continue;
            triangles.Add(tri[0]);
            triangles.Add(tri[1]);
            triangles.Add(tri[2]);
        }

        return new PartMesh([.. positions], [.. triangles]);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SolidMesh, PartMesh> FromKernel = new();

    /// <summary>La teselación del kernel (vértices por cara) como malla soldada; la misma teselación da la misma instancia.</summary>
    public static PartMesh FromSolidMesh(SolidMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return FromKernel.GetValue(mesh, m =>
        {
            var soup = new float[m.Indices.Length * 3];
            for (int i = 0; i < m.Indices.Length; i++)
            {
                int v = m.Indices[i];
                soup[3 * i] = m.Positions[3 * v];
                soup[3 * i + 1] = m.Positions[3 * v + 1];
                soup[3 * i + 2] = m.Positions[3 * v + 2];
            }
            return FromSoup(soup);
        });
    }

    /// <summary>Lee un STL binario o ASCII.</summary>
    public static PartMesh FromStl(ReadOnlySpan<byte> data) => FromSoup(StlReader.Parse(data).Positions);

    /// <summary>
    /// La repara con Manifold (diseno-mecanica.md §10: M2.1 importa por Manifold) si manifoldc.dll está: funde y orienta, y devuelve la malla
    /// estanca. Si no está o la malla no es un sólido, la deja como está (<see cref="IsClosed"/> dirá si sale a fabricación).
    /// </summary>
    public PartMesh RepairedByManifold(out string? why)
    {
        why = MeshSolid.Availability();
        if (why is not null) return this;
        using var solid = MeshSolid.FromTriangles(Positions, Triangles);
        if (solid.Status != MeshStatus.Ok || solid.IsEmpty)
        {
            why = $"Manifold no la acepta como sólido ({solid.Status})";
            return this;
        }

        var (p, t) = solid.ToTriangles();
        return new PartMesh(p, t);
    }

    /// <summary>STL binario (cabecera de 80 bytes, número de triángulos y 50 bytes por triángulo con su normal).</summary>
    public byte[] ToStl(string header = "Unicomp")
    {
        ArgumentNullException.ThrowIfNull(header);
        var bytes = (byte[])_stl.Value.Clone();
        var h = System.Text.Encoding.ASCII.GetBytes(header.Length > 80 ? header[..80] : header);
        h.CopyTo(bytes, 0);
        return bytes;
    }

    private byte[] ToStlBody()
    {
        var bytes = new byte[84 + 50 * TriangleCount];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), (uint)TriangleCount);
        for (int t = 0; t < TriangleCount; t++)
        {
            var a = Vertex((int)Triangles[3 * t]);
            var b = Vertex((int)Triangles[3 * t + 1]);
            var c = Vertex((int)Triangles[3 * t + 2]);
            var n = Vector3.Cross(b - a, c - a);
            n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.Zero;
            var span = bytes.AsSpan(84 + 50 * t);
            int o = 0;
            foreach (var v in (ReadOnlySpan<Vector3>)[n, a, b, c])
            {
                BinaryPrimitives.WriteSingleLittleEndian(span[o..], v.X);
                BinaryPrimitives.WriteSingleLittleEndian(span[(o + 4)..], v.Y);
                BinaryPrimitives.WriteSingleLittleEndian(span[(o + 8)..], v.Z);
                o += 12;
            }
        }

        return bytes;
    }

    /// <summary>La misma malla con cada vértice pasado por <paramref name="m"/> (si invierte la orientación, también los triángulos).</summary>
    public PartMesh Transformed(Matrix4x4 m)
    {
        var p = new float[Positions.Length];
        for (int i = 0; i < VertexCount; i++)
        {
            var v = Vector3.Transform(Vertex(i), m);
            p[3 * i] = v.X;
            p[3 * i + 1] = v.Y;
            p[3 * i + 2] = v.Z;
        }

        if (m.GetDeterminant() >= 0) return new PartMesh(p, Triangles);
        var t = (uint[])Triangles.Clone();
        for (int i = 0; i < t.Length; i += 3) (t[i + 1], t[i + 2]) = (t[i + 2], t[i + 1]);
        return new PartMesh(p, t);
    }

    private (double, double, Vector3, Vector3, int, Vector3) Compute()
    {
        double volume = 0, area = 0, cx = 0, cy = 0, cz = 0;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int i = 0; i < VertexCount; i++)
        {
            min = Vector3.Min(min, Vertex(i));
            max = Vector3.Max(max, Vertex(i));
        }

        var directed = new Dictionary<(uint, uint), int>(Triangles.Length);
        for (int t = 0; t < Triangles.Length; t += 3)
        {
            // Respecto a un punto de la caja: el volumen con signo no cambia y se pierde menos precisión lejos del origen.
            Vector3 a = Vertex((int)Triangles[t]) - min, b = Vertex((int)Triangles[t + 1]) - min, c = Vertex((int)Triangles[t + 2]) - min;
            double v = Vector3.Dot(a, Vector3.Cross(b, c)) / 6.0;
            volume += v;
            cx += v * (a.X + b.X + c.X) / 4;
            cy += v * (a.Y + b.Y + c.Y) / 4;
            cz += v * (a.Z + b.Z + c.Z) / 4;
            area += Vector3.Cross(b - a, c - a).Length() / 2;
            for (int k = 0; k < 3; k++)
            {
                var e = (Triangles[t + k], Triangles[t + (k + 1) % 3]);
                directed[e] = directed.GetValueOrDefault(e) + 1;
            }
        }

        int open = 0;
        foreach (var ((a, b), n) in directed)
            if (n != 1 || directed.GetValueOrDefault((b, a)) != 1) open++;
        var centroid = volume != 0 ? min + new Vector3((float)(cx / volume), (float)(cy / volume), (float)(cz / volume)) : (min + max) / 2;
        return (volume, area, min, max, open, centroid);
    }
}
