// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Circuit;
using Unicomp.Core.Collab;
using Unicomp.Core.Nets;
using Unicomp.Core.Report;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Shell;

/// <summary>
/// El equipo en la ventana (rondas E1 y E2): de dónde saca el panel la carpeta, la vista y la elección; «Ir»; las versiones
/// automáticas; las chinchetas y los colores de la comparación en el 3D y el esquema; el anexo del informe; y el candado de
/// carpeta compartida (§8.5) con su latido y el modo de solo lectura.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>Esta instancia de Unicomp en el candado (no es la persona: dos ventanas de Ana son dos instancias).</summary>
    private readonly string _instance = Guid.NewGuid().ToString("N");
    private string? _lockedFolder;
    private string? _readOnlyFolder;
    // La carpeta cuyo candado no se pudo escribir: no se reintenta en cada repintado (lo hace el latido, cada 30 s).
    private string? _lockFailed;
    private DispatcherQueueTimer? _lockTimer;
    private (string Folder, DateTime Stamp, long Checked, CommentFile File)? _comments;
    private (string? Path, string? Folder) _teamFolder;

    /// <summary>La carpeta del proyecto abierto si es un <c>.unicompdir</c>; los comentarios y el historial solo viven ahí.</summary>
    private string? TeamFolder
    {
        get
        {
            string? path = _document?.Path;
            // El lienzo la pide en cada cuadro: se mira el disco solo cuando cambia la ruta del documento.
            if (path != _teamFolder.Path) _teamFolder = (path, path is not null && UnicompFolder.IsProject(path) ? UnicompFolder.FolderOf(path) : null);
            return _teamFolder.Folder;
        }
    }

    private void AttachTeam()
    {
        Team.ProjectFolder = () => TeamFolder;
        Team.ReadOnlyHolder = () => _readOnlyFolder is { } folder && folder == TeamFolder ? ProjectLock.Read(folder)?.Alias ?? "Otra persona" : null;
        Team.CurrentView = () => Canvas.View switch
        {
            CanvasView.Mechanics => "mecanica",
            CanvasView.Code => "codigo",
            _ => Canvas.ShowingSchematic ? "esquema" : "montaje",
        };
        Team.SelectedMechPart = () => Canvas.Mechanics.SelectedPart;
        Team.GoTo = GoToAnchor;
        Team.MoreAnchors = MoreAnchors;
        Team.GoToThread = GoToThread;
        Team.CurrentCamera = () => Canvas.View is CanvasView.Assembly or CanvasView.Split or CanvasView.Mechanics && !Canvas.ShowingSchematic
            ? new CommentCamera(new Core.Geometry.Vector3(Canvas.Assembly.Camera.Target.X, Canvas.Assembly.Camera.Target.Y, Canvas.Assembly.Camera.Target.Z),
                Canvas.Assembly.Camera.Yaw, Canvas.Assembly.Camera.Pitch, Canvas.Assembly.Camera.Distance)
            : null;
        Team.FlushCodeAsync = Canvas.Code.SaveAllAsync;
        Team.MergeWriteAsync = (generation, current, write, apply) => _document is { } document
            ? document.MergeWriteAsync(generation, current, write, apply) : Task.FromResult(false);
        Team.MergePrepareAsync = (generation, current, write, apply) => _document is { } document
            ? document.MergePrepareAsync(generation, current, write, apply) : Task.FromResult(false);
        Team.DocumentHasChanges = () => _document?.HasChanges == true;
        Team.DocumentDiskStale = () => _document?.DiskStale == true;
        Team.ReloadDocumentAsync = path => _document?.OpenAsync(path, acceptDisk: true) ?? Task.FromResult(false);
        Team.RestoreBeforeMergeAsync = (before, pick) => _document?.RestoreBeforeMergeAsync(before, pick) ?? Task.FromResult(false);
        Team.MarkDiskStale = () => _document?.MarkDiskStale();
        Team.DocumentGeneration = () => _document?.Generation ?? 0;
        Team.CodeReplaced = Canvas.Code.Reopen;
        Team.DiffShown += overlay =>
        {
            Canvas.Assembly.Diff = overlay;
            Canvas.Schematic.Diff = overlay;
            Canvas.Assembly.Invalidate();
            Canvas.Schematic.Redraw();
        };
        Canvas.Assembly.CommentPins = CanvasPins;
        Canvas.Code.CommentPins = (entry, text) => Comments() is { } file ? CommentAnchors.CodePins(file, entry, text) : [];
        Timeline.CommentPins = () => Comments() is { } file ? CommentAnchors.AnimationPins(file) : new Dictionary<string, int>();
        Canvas.Schematic.CommentPins = CanvasPins;
        Canvas.Schematic.CommentPinClicked += thread =>
        {
            ShowTeam();
            Team.FocusThread(thread);
        };
        var pick = Canvas.Mechanics.PickSave;
        Canvas.Mechanics.PickSave = async name =>
        {
            string? path = pick is null ? null : await pick(name);
            if (path is not null) AutoVersion("Al exportar a fabricación");
            return path;
        };
        _lockTimer = UiTimers.Create(DispatcherQueue);
        _lockTimer.Interval = ProjectLock.Beat;
        _lockTimer.Tick += UiTimers.Guarded(() => BeatLock());
        _lockTimer.Start();
    }

    private void ShowTeam()
    {
        _settings.Current.RightPanelCollapsed = false;
        FitSidePanels();
        TeamTab.IsChecked = true;
    }

    /// <summary>Versión automática (§8.3: al exportar a fabricación, a STEP u OBJ y al entregar el informe); sin carpeta o sin alias no hace nada ni pregunta.</summary>
    private void AutoVersion(string name)
    {
        if (TeamFolder is { } folder && _settings.Current.Team is not null) UiTask.Run(Team.CreateVersionAsync(folder, name, "", ProjectHistory.Auto));
    }

    /// <summary>Los comentarios del proyecto, releídos solo si el archivo cambió (el lienzo los pide en cada cuadro).</summary>
    private CommentFile? Comments()
    {
        if (TeamFolder is not { } folder) return null;
        long now = Environment.TickCount64;
        // Como mucho una mirada al disco por segundo (otra instancia puede escribir en la carpeta compartida).
        if (_comments is { } recent && recent.Folder == folder && now - recent.Checked < 1000) return recent.File;
        string path = Path.Combine(folder, "equipo", "comentarios.json");
        DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        if (_comments is { } cached && cached.Folder == folder && cached.Stamp == stamp)
        {
            _comments = cached with { Checked = now };
            return cached.File;
        }
        try
        {
            _comments = (folder, stamp, now, ProjectComments.Load(folder));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _comments = (folder, stamp, now, new CommentFile());
        }
        return _comments.Value.File;
    }

    private IReadOnlyList<CommentPin> CanvasPins() =>
        Session is { } session && Comments() is { } file ? CommentAnchors.Pins(file, session.Views.Assembly) : [];

    /// <summary>El anexo del informe con los hilos resueltos (solo en un proyecto en carpeta; la casilla sale apagada).</summary>
    private ReportTable? ResolvedComments() => Comments() is { } file ? ProjectComments.ResolvedTable(file) : null;

    // ---- Candado de carpeta compartida (§8.5) ----

    /// <summary>Tras abrir, guardar o cerrar: suelta el candado del proyecto anterior y toma (o mira) el del nuevo.</summary>
    private void SyncLock()
    {
        string? folder = TeamFolder;
        if (folder is not null && (folder == _lockedFolder || folder == _readOnlyFolder || folder == _lockFailed)) return;
        if (folder is null && _lockedFolder is null && _readOnlyFolder is null) return;
        ReleaseLock();
        if (folder is not null) TakeLock(folder, notify: true);
        if (folder is not null) Team.CheckGitConflicts();
    }

    private void TakeLock(string folder, bool notify)
    {
        try
        {
            var holder = ProjectLock.Acquire(folder, _settings.Current.Team, _instance, DateTimeOffset.Now);
            _lockFailed = null;
            if (holder is null)
            {
                bool wasReadOnly = _readOnlyFolder == folder;
                (_lockedFolder, _readOnlyFolder) = (folder, null);
                if (wasReadOnly) Notify(NotificationSeverity.Informational, "Ya puedes guardar", "Quien tenía abierto el proyecto lo cerró: los cambios se guardan otra vez en la carpeta.");
            }
            else
            {
                (_lockedFolder, _readOnlyFolder) = (null, folder);
                if (notify)
                    Notify(NotificationSeverity.Warning, "Abierto en solo lectura",
                        $"{holder.Alias} lo tiene abierto desde las {holder.Since.ToLocalTime():HH:mm}. Puedes mirarlo y comentar; para guardar tus cambios usa Guardar como (otra carpeta).");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Una carpeta que no deja escribir el candado: se avisa una vez y lo reintenta el latido, no cada repintado.
            if (_lockFailed != folder)
                Notify(NotificationSeverity.Warning, "No se pudo marcar el proyecto como abierto", $"Unicomp no puede escribir en {Path.Combine(folder, "equipo")}: los demás no sabrán que lo tienes abierto. {Services.Notifications.ErrorText.Of(e)}");
            _lockFailed = folder;
        }
    }

    /// <summary>Cada 30 s: renueva el candado propio o, en solo lectura, mira si quien lo tenía se fue.</summary>
    private void BeatLock()
    {
        try
        {
            if (_lockFailed is { } failed && failed == TeamFolder) TakeLock(failed, notify: false);
            else if (_lockedFolder is { } gone && ProjectLock.Read(gone) is null)
            {
                // Alguien borró el candado: se vuelve a tomar con el alias (nunca como «Sin alias»).
                _lockedFolder = null;
                TakeLock(gone, notify: false);
            }
            else if (_lockedFolder is { } mine && !ProjectLock.Heartbeat(mine, _instance, DateTimeOffset.Now))
            {
                // Otro lo tomó (este equipo estuvo dormido más de 90 s): a solo lectura.
                (_lockedFolder, _readOnlyFolder) = (null, mine);
                var holder = ProjectLock.Read(mine);
                Notify(NotificationSeverity.Warning, "Abierto en solo lectura", $"{holder?.Alias ?? "Otra persona"} abrió el proyecto mientras este equipo no respondía: para guardar tus cambios usa Guardar como.");
            }
            else if (_readOnlyFolder is { } theirs) TakeLock(theirs, notify: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.WriteError(e.ToString());
        }
    }

    private void ReleaseLock()
    {
        try
        {
            if (_lockedFolder is { } folder) ProjectLock.Release(folder, _instance);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.WriteError(e.ToString());
        }
        (_lockedFolder, _readOnlyFolder, _lockFailed) = (null, null, null);
    }

    /// <summary>La lectura del candado al guardar puede esperar a la red; el aviso vuelve al hilo de la interfaz.</summary>
    private async Task<bool> CanSaveAsync(string path)
    {
        var holder = await Task.Run(() => UnicompFolder.IsFolderPath(path)
            ? ProjectLock.HeldByOther(Path.GetFullPath(path).TrimEnd('\\', '/'), _instance, DateTimeOffset.Now)
            : null);
        if (holder is null) return true;
        Notify(NotificationSeverity.Warning, "No se guardó: el proyecto está abierto en otro equipo",
            $"{holder.Alias} lo tiene abierto. Usa Guardar como para guardar tus cambios en otra carpeta.");
        return false;
    }

    /// <summary>Lo que «Comentar en» ofrece además de lo elegido, según la pestaña (§8.2).</summary>
    private List<(CommentAnchor Anchor, string Label)> MoreAnchors()
    {
        var more = new List<(CommentAnchor Anchor, string Label)>();
        if (Session is not { } session) return more;
        if (Canvas.View == CanvasView.Code && Canvas.Code.CurrentLine() is { } line)
            more.Add((new CommentAnchor(AnchorKind.Code) { Target = line.Entry, Detail = line.Line.ToString(System.Globalization.CultureInfo.InvariantCulture), Context = line.Text.Trim() },
                $"{Path.GetFileName(line.Entry)}, línea {line.Line}"));
        if (session.Guide is not null && session.GuidePath is { } guide)
            more.Add((new CommentAnchor(AnchorKind.GuideStep) { Target = guide, Detail = (session.GuideStep + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) },
                $"paso {session.GuideStep + 1} de la guía"));
        if (Canvas.View is CanvasView.Assembly or CanvasView.Split or CanvasView.Mechanics)
        {
            var target = Canvas.Assembly.Camera.Target;
            var point = new Core.Geometry.Vector3(target.X, target.Y, target.Z);
            more.Add((new CommentAnchor(AnchorKind.Point) { Point = point }, $"el punto que mira la vista ({point.X * 1000:0.#}; {point.Y * 1000:0.#}; {point.Z * 1000:0.#}) mm"));
        }
        if (_timelineOpen && session.Selected is { } selected && session.Views.Circuit.Components.Find(c => c.Reference == selected) is { } piece
            && session.Views.Assembly.Animation?.Actions.Find(a => a.Target == piece.Uid) is { } action)
            more.Add((new CommentAnchor(AnchorKind.AnimationAction) { Target = action.Id }, $"la animación de {selected}"));
        return more;
    }

    // ---- Ir ----

    /// <summary>«Ir» de un hilo: la pestaña donde se escribió y su cámara (comentario con vista), y luego lo anclado.</summary>
    private void GoToThread(CommentThread thread)
    {
        var view = thread.View switch { "esquema" => CanvasView.Schematic, "mecanica" => CanvasView.Mechanics, "codigo" => CanvasView.Code, "montaje" => CanvasView.Assembly, _ => (CanvasView?)null };
        if (view is { } v && Canvas.View != v) SetView(v);
        GoToAnchor(thread.Anchor);
        if (thread.Camera is { } c && Canvas.View is CanvasView.Assembly or CanvasView.Split or CanvasView.Mechanics)
        {
            var camera = Canvas.Assembly.Camera;
            (camera.Target, camera.Yaw, camera.Pitch, camera.Distance) = (c.Target.ToNumerics(), c.Yaw, c.Pitch, c.Distance);
            Canvas.Assembly.Invalidate();
        }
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
            case AnchorKind.Pin when CommentAnchors.ReferenceOf(anchor, assembly) is { } reference && anchor.Detail is { } pin:
                Electrical(reference);
                session.SelectConnection(Terminal.Of(new PinRef(reference, pin)));
                Refresh($"{reference}.{pin}");
                break;
            case AnchorKind.Component when CommentAnchors.ReferenceOf(anchor, assembly) is { } reference:
                Electrical(reference);
                break;
            case AnchorKind.Wire when assembly.Layout3D.Wires.Find(w => w.Id == anchor.Target || w.CircuitWireId == anchor.Target) is { } wire:
                Electrical(wire.Id);
                break;
            case AnchorKind.Wire when anchor.Target is { } logical && assembly.Circuit.Wires.Any(w => w.Id == logical):
                // Un cable lógico sin tendido en el 3D: se elige en el esquema.
                SetView(CanvasView.Schematic);
                session.Schematic.SelectWire(logical);
                Refresh();
                break;
            case AnchorKind.MechPart:
                SetView(CanvasView.Mechanics);
                if (anchor.Target is { } part) Canvas.Mechanics.Select(part);
                Refresh();
                break;
            case AnchorKind.Feature when anchor.Target is { } definition && assembly.Mechanics.FindDefinition(definition) is not null:
                // La operación en su árbol: la pieza abierta en el contexto Pieza y la operación elegida.
                OpenPart(session, definition);
                if (anchor.Detail is { } feature) session.Part.Select(feature);
                Refresh();
                break;
            case AnchorKind.Code when anchor.Target is { } file:
                SetView(CanvasView.Code);
                if (assembly.Circuit.Components.Find(c => c.Firmware is { } fw && file.StartsWith(fw.TrimEnd('/') + "/", StringComparison.Ordinal)) is { } micro)
                {
                    Canvas.Code.Select(micro.Reference);
                    if (session.Code.Entries.TryGetValue(file, out var data) && CommentAnchors.CodeLine(anchor, System.Text.Encoding.UTF8.GetString(data)) is { } line)
                        Canvas.Code.Editor.RevealLine(line);
                }
                Refresh();
                break;
            case AnchorKind.GuideStep:
                ShowGuideTab();
                if (session.Guide is null)
                {
                    Notify(NotificationSeverity.Informational, "La guía no está abierta",
                        $"El comentario es del paso {anchor.Detail} de «{Path.GetFileName(anchor.Target ?? "")}», que no se pudo abrir con el montaje: ábrela con Guía › Abrir guía.");
                    break;
                }
                if (session.GuideProgress is null && session.Warnings.Any(w => w.Code == "AVISOS_FALLO"))
                {
                    Refresh("No se pudo comprobar la guía (mira el aviso de la pestaña Avisos): no se sabe qué pasos están cumplidos.");
                    break;
                }
                if (session.GuideProgress is null)
                {
                    // El progreso de la guía se calcula en segundo plano: sin él no se sabe qué pasos están cumplidos.
                    Refresh("La guía aún se está comprobando: vuelve a pulsar «Ir» en un momento.");
                    break;
                }
                // Al paso comentado: hacia atrás siempre; hacia delante, solo por pasos ya cumplidos (la guía no deja saltar).
                if (int.TryParse(anchor.Detail, out int step))
                {
                    while (session.GuideStep > step - 1 && session.GuidePrevious()) { }
                    while (session.GuideStep < step - 1 && session.GuideNext()) { }
                    Refresh(session.GuideStep == step - 1 ? $"Paso {step} de la guía." : $"El paso {step} aún no está abierto: termina antes el {session.GuideStep + 1}.");
                }
                break;
            case AnchorKind.Point when anchor.Point is { } point:
                if (Canvas.View is not CanvasView.Assembly and not CanvasView.Mechanics) SetView(CanvasView.Assembly);
                Canvas.Assembly.Camera.Target = point.ToNumerics();
                Canvas.Assembly.Invalidate();
                break;
            case AnchorKind.AnimationAction when assembly.Animation?.Actions.Find(a => a.Id == anchor.Target) is { } action:
                if (Canvas.View is not CanvasView.Assembly and not CanvasView.Mechanics) SetView(CanvasView.Assembly);
                if (!_timelineOpen) ToggleTimeline();
                if (assembly.Circuit.ByUid(action.Target) is { } animated) Reveal(animated.Reference);
                break;
        }
    }
}
