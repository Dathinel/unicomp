using Unicomp.Core.Geometry;

namespace Unicomp.Core.Catalog;

/// <summary>Posición en metros, y arriba; medidas de la abertura y de la clavija en mm.</summary>
public sealed record ComponentPort(string Name, string Kind, string Shape, double W, double H, double R,
    Vector3 Position, Vector3 Direction, IReadOnlyList<double>? PlugClearance = null, bool Inferred = false);

public sealed record MountingHole(string Name, double D, Vector3 Position, Vector3 Direction, double PadD, bool Inferred = false);

public sealed record ComponentKeepout(string Name, string Kind, Aabb Box, string? Note = null, bool Inferred = false);
