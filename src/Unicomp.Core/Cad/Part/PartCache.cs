// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// Caché de formas por huella (diseno-cad.md §4.7 y §8.4): en memoria, un LRU de resultados de operación; en el .unicomp,
/// <c>cad/cache/&lt;huella&gt;.brep</c>, <c>.mesh</c>, <c>.names</c> y <c>.notes</c> de la última operación de cada pieza. Deshacer no recalcula
/// porque la huella vuelve a estar aquí. Se puede usar desde varios hilos.
/// </summary>
public sealed class PartCache
{
    public const string Folder = "cad/cache/";
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, FeatureResult Value)>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, FeatureResult Value)> _order = new();
    private readonly Dictionary<string, byte[]> _disk = new(StringComparer.Ordinal);

    public PartCache(int capacity = 4096) => Capacity = capacity;

    /// <summary>Cuántos resultados de operación caben en memoria.</summary>
    public int Capacity { get; }

    public int Count
    {
        get { lock (_gate) return _map.Count; }
    }

    public bool TryGet(string key, out FeatureResult result)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                result = node.Value.Value;
                return true;
            }
        }
        result = null!;
        return false;
    }

    public void Put(string key, FeatureResult result)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var old)) _order.Remove(old);
            _map[key] = _order.AddFirst((key, result));
            while (_map.Count > Capacity && _order.Last is { } last)
            {
                _map.Remove(last.Value.Key);
                _order.RemoveLast();
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _order.Clear();
            _disk.Clear();
        }
    }

    // --- La caché del .unicomp ---

    /// <summary>Las entradas de caché leídas del archivo (por nombre dentro del zip).</summary>
    public void Import(IReadOnlyDictionary<string, byte[]> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_gate)
            foreach (var (name, data) in entries)
                if (name.StartsWith(Folder, StringComparison.Ordinal)) _disk[name] = data;
    }

    /// <summary>La malla guardada para esa huella (para dibujar al abrir sin regenerar), o null.</summary>
    public SolidMesh? StoredMesh(string hash)
    {
        byte[]? data;
        lock (_gate) _disk.TryGetValue(Folder + hash + ".mesh", out data);
        return data is null ? null : ReadMesh(data);
    }

    /// <summary>
    /// Si el archivo trae la forma de esa huella, la carga como resultado de la operación (con sus nombres) y la deja en memoria:
    /// así la pieza no se regenera al abrir. Devuelve false si no está o no se pudo leer (la caché es descartable).
    /// </summary>
    public bool Restore(ISolidKernel kernel, string featureId, string hash)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        byte[]? brep, names, notes;
        lock (_gate)
        {
            if (_map.ContainsKey(hash)) return true;
            _disk.TryGetValue(Folder + hash + ".brep", out brep);
            _disk.TryGetValue(Folder + hash + ".names", out names);
            _disk.TryGetValue(Folder + hash + ".notes", out notes);
        }
        if (brep is null || names is null) return false;
        try
        {
            var shape = kernel.LoadBrep(brep);
            var faceNames = ReadNames(names);
            if (faceNames.Length != kernel.Count(shape, SubshapeKind.Face))
            {
                shape.Dispose();
                return false;
            }
            string[] noteLines = notes is { Length: > 0 } ? Encoding.UTF8.GetString(notes).Split('\n') : [];
            Put(hash, new FeatureResult { FeatureId = featureId, Hash = hash, Status = FeatureStatus.Ok, Body = new NamedShape(shape, faceNames), Notes = noteLines, FromFile = true });
            return true;
        }
        catch (Exception e) when (e is KernelException or FormatException or IndexOutOfRangeException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Las entradas para el zip de la forma final de una pieza: brep, malla, nombres y las notas de su última operación.</summary>
    public static Dictionary<string, byte[]> Export(ISolidKernel kernel, string hash, NamedShape body, SolidMesh mesh, IReadOnlyList<string>? notes = null)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(mesh);
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [Folder + hash + ".brep"] = kernel.SaveBrep(body.Shape),
            [Folder + hash + ".mesh"] = WriteMesh(mesh),
            [Folder + hash + ".names"] = Encoding.UTF8.GetBytes(string.Join('\n', body.Names.Select(WriteName))),
        };
        if (notes is { Count: > 0 }) entries[Folder + hash + ".notes"] = Encoding.UTF8.GetBytes(string.Join('\n', notes.Select(n => n.Replace('\n', ' '))));
        return entries;
    }

    internal static byte[] WriteMesh(SolidMesh mesh)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(mesh.VertexCount);
            w.Write(mesh.TriangleCount);
            foreach (float f in mesh.Positions) w.Write(f);
            foreach (float f in mesh.Normals) w.Write(f);
            foreach (int i in mesh.Indices) w.Write(i);
            foreach (int i in mesh.TriangleFaces) w.Write(i);
        }
        return stream.ToArray();
    }

    internal static SolidMesh? ReadMesh(byte[] data)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(data));
            int v = r.ReadInt32(), t = r.ReadInt32();
            if (v < 0 || t < 0 || (long)v * 24 + (long)t * 16 + 8 != data.Length) return null;
            float[] Floats(int n) { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = r.ReadSingle(); return a; }
            int[] Ints(int n) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = r.ReadInt32(); return a; }
            return new SolidMesh(Floats(v * 3), Floats(v * 3), Ints(t * 3), Ints(t));
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private static string WriteName(TopoName n) => string.Join('\t', n.Feature, n.Role, n.Entity ?? "", n.Instance.ToString(CultureInfo.InvariantCulture));

    private static TopoName[] ReadNames(byte[] data)
    {
        string text = Encoding.UTF8.GetString(data);
        if (text.Length == 0) return [];
        return [.. text.Split('\n').Select(line =>
        {
            var p = line.Split('\t');
            if (p.Length != 4 || !int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int instance)) throw new FormatException("Nombre de cara dañado en la caché.");
            return new TopoName(p[0], p[1], p[2].Length == 0 ? null : p[2], instance);
        })];
    }
}
