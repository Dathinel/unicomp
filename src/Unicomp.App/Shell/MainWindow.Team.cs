using Microsoft.UI.Xaml;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Shell;

/// <summary>El panel Equipo (rondas E1 y E2): de dónde saca la carpeta, la vista y la elección, «Ir» y las versiones automáticas.</summary>
internal sealed partial class MainWindow
{
    /// <summary>La carpeta del proyecto abierto si es un <c>.unicompdir</c>; los comentarios y el historial solo viven ahí.</summary>
    private string? TeamFolder => _document?.Path is { } path && UnicompFolder.IsProject(path) ? UnicompFolder.FolderOf(path) : null;

    private void AttachTeam()
    {
        Team.ProjectFolder = () => TeamFolder;
        Team.CurrentView = () => Canvas.View switch
        {
            CanvasView.Mechanics => "mecanica",
            CanvasView.Code => "codigo",
            _ => Canvas.ShowingSchematic ? "esquema" : "montaje",
        };
        Team.SelectedMechPart = () => Canvas.Mechanics.SelectedPart;
        Team.GoTo = GoToAnchor;
        Team.FlushCode = () => Canvas.Code.SaveAll();
        Team.CodeReplaced = Canvas.Code.Reopen;
        var pick = Canvas.Mechanics.PickSave;
        Canvas.Mechanics.PickSave = async name =>
        {
            string? path = pick is null ? null : await pick(name);
            if (path is not null) AutoVersion("Al exportar a fabricación");
            return path;
        };
    }

    private void ShowTeam()
    {
        _settings.Current.RightPanelCollapsed = false;
        FitSidePanels();
        TeamTab.IsChecked = true;
    }

    /// <summary>Versión automática (§8.3: al exportar a fabricación y al entregar el informe); sin carpeta o sin alias no hace nada ni pregunta.</summary>
    private void AutoVersion(string name)
    {
        if (TeamFolder is { } folder && _settings.Current.Team is not null) Team.CreateVersion(folder, name, "", ProjectHistory.Auto);
    }

    private void GoToAnchor(CommentAnchor anchor)
    {
        if (Session is not { } session) return;
        var assembly = session.Views.Assembly;
        void Electrical(string id)
        {
            if (Canvas.View is CanvasView.Mechanics or CanvasView.Code) SetView(CanvasView.Assembly);
            Reveal(id);
        }
        switch (anchor.Kind)
        {
            case AnchorKind.Component or AnchorKind.Pin when CommentAnchors.ReferenceOf(anchor, assembly) is { } reference:
                Electrical(reference);
                break;
            case AnchorKind.Wire when assembly.Layout3D.Wires.Find(w => w.Id == anchor.Target || w.CircuitWireId == anchor.Target) is { } wire:
                Electrical(wire.Id);
                break;
            case AnchorKind.MechPart or AnchorKind.Feature:
                string? part = anchor.Kind == AnchorKind.MechPart ? anchor.Target : assembly.Mechanics.Parts.Find(p => p.DefinitionId == anchor.Target)?.Id;
                SetView(CanvasView.Mechanics);
                if (part is not null) Canvas.Mechanics.Select(part);
                Refresh();
                break;
            case AnchorKind.Code:
                SetView(CanvasView.Code);
                break;
            case AnchorKind.Point when anchor.Point is { } point:
                if (Canvas.View is not CanvasView.Assembly and not CanvasView.Mechanics) SetView(CanvasView.Assembly);
                Canvas.Assembly.Camera.Target = point.ToNumerics();
                Canvas.Assembly.Invalidate();
                break;
            case AnchorKind.AnimationAction:
                if (Canvas.View is not CanvasView.Assembly and not CanvasView.Mechanics) SetView(CanvasView.Assembly);
                break;
        }
    }
}
