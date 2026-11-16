using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Canvas;

/// <summary>
/// La escena de la pestaña Mecánica (diseno-mecanica.md §9): en vez de la protoboard, las piezas de <c>Mechanics</c> con sus mallas
/// (láminas extruidas, perfiles y comerciales), teñidas de rojo las que bloquean y de ámbar las de material aproximado.
/// </summary>
internal sealed partial class Assembly3DView
{
    private static readonly Vector4 FailTint = new(1.6f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 WarnTint = new(1.5f, 1.15f, 0.4f, 1f);
    // Una pieza modelada que se está regenerando: su última forma buena, en gris.
    private static readonly Vector4 StaleTint = new(0.55f, 0.55f, 0.6f, 1f);
    private IReadOnlyList<MechanicsSceneItem>? _mechanics;
    private readonly Dictionary<Core.Geometry.TriangleMesh, GpuMesh> _mechanicsMeshes = new(ReferenceEqualityComparer.Instance);

    /// <summary>Clic izquierdo sin arrastre sobre la escena mecánica, con el rayo del visor (metros, y arriba).</summary>
    public event Action<Core.Geometry.Ray>? MechanicsClicked;

    /// <summary>La pieza elegida en el árbol de la pestaña Mecánica (se pinta resaltada).</summary>
    public string? SelectedMechanicsPart { get; set; }

    /// <summary>Pinta la escena mecánica (o, con null, vuelve a la protoboard). Las mallas viejas se liberan.</summary>
    public void ShowMechanics(IReadOnlyList<MechanicsSceneItem>? items)
    {
        var keep = new HashSet<Core.Geometry.TriangleMesh>(items?.Select(i => i.Mesh) ?? [], ReferenceEqualityComparer.Instance);
        foreach (var stale in _mechanicsMeshes.Keys.Where(m => !keep.Contains(m)).ToList())
        {
            _mechanicsMeshes[stale].Dispose();
            _mechanicsMeshes.Remove(stale);
        }

        _mechanics = items;
        Invalidate();
    }

    /// <summary>¿Se está enseñando la mecánica? Entonces el ratón solo mueve la cámara.</summary>
    public bool ShowingMechanics => _mechanics is not null;

    /// <summary>Pinta la mecánica si está puesta; false si no (se pinta la protoboard).</summary>
    private bool DrawMechanics()
    {
        if (_mechanics is not { } items || _renderer is null) return false;
        if (!_exporting && _services?.Settings.Current.ShowGrid == true)
        {
            _renderer.Draw(_grid ??= _renderer.Upload(GridMesh()), Matrix4x4.Identity, NoTint);
        }

        foreach (var it in items)
        {
            if (!_mechanicsMeshes.TryGetValue(it.Mesh, out var gpu))
            {
                gpu = _renderer.Upload(it.Mesh);
                _mechanicsMeshes[it.Mesh] = gpu;
            }

            var tint = it.Ghost ? GhostTint : it.Stale ? StaleTint : it.PartId == SelectedMechanicsPart ? SelectedTint : it.Status switch { CheckStatus.Fail => FailTint, CheckStatus.Warning => WarnTint, _ => NoTint };
            _renderer.Draw(gpu, it.World, tint);
        }

        return true;
    }

    private void ReleaseMechanicsMeshes()
    {
        foreach (var m in _mechanicsMeshes.Values) m.Dispose();
        _mechanicsMeshes.Clear();
    }
}
