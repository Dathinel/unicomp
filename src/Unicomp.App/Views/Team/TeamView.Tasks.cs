// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.Core.Collab;
using Unicomp.Core.Warnings;

namespace Unicomp.App.Views.Team;

internal sealed partial class TeamView
{
    private static TextBlock TeamText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBox TeamInput(string label, string text = "") => new() { Header = label, Text = text };

    private void ShowTasks(string folder)
    {
        TeamTasks.Children.Clear();
        TeamTasks.Children.Add(Button("Actualizar equipo", () => Refresh(force: true)));
        var members = ProjectTeam.Members(folder);
        var tasks = ProjectTeam.Tasks(folder);
        TeamTasks.Children.Add(TeamText("Avance por parte y persona"));
        foreach (var progress in tasks.ByPart().Concat(tasks.ByPerson())) TeamTasks.Children.Add(TeamText(progress.ToString()));
        if (tasks.Tasks.Count == 0) TeamTasks.Children.Add(TeamText("Todavía no hay tareas."));
        TeamTasks.Children.Add(TeamText("Miembros y partes (todos pueden editar)"));
        foreach (var member in members.Members)
            TeamTasks.Children.Add(TeamText($"{member.Identity.Initials} · {member.Identity.Alias}: {string.Join(", ", member.Parts)}"));
        var alias = TeamInput("Alias", Me?.Alias ?? "");
        var color = TeamInput("Color (#RRGGBB)", Me?.Color ?? "#2F6FDE");
        var initials = TeamInput("Iniciales", Me?.Initials ?? "");
        var parts = TeamInput("Partes separadas por coma");
        TeamTasks.Children.Add(alias); TeamTasks.Children.Add(color); TeamTasks.Children.Add(initials); TeamTasks.Children.Add(parts);
        TeamTasks.Children.Add(Button("Guardar miembro", () =>
        {
            if (TeamIdentity.From(alias.Text, color.Text, initials.Text) is not { } identity) return;
            string[] declared = parts.Text.Split(',');
            UiTask.Run(TeamChangeAsync(folder, () => ProjectTeam.ChangeMembers(folder, f => f.Set(identity, declared))));
        }));
        var title = TeamInput("Tarea");
        var assignee = TeamInput("Responsable (alias)", Me?.Alias ?? "");
        var part = TeamInput("Parte");
        var due = new CalendarDatePicker { Header = "Fecha (opcional)" };
        var anchors = MoreAnchors?.Invoke().ToList() ?? [];
        var selected = Anchor();
        anchors.Insert(0, selected);
        var anchorBox = new ComboBox { Header = "Anclada a", SelectedIndex = 0 };
        foreach (var (_, label) in anchors) anchorBox.Items.Add(label);
        TeamTasks.Children.Add(title); TeamTasks.Children.Add(assignee); TeamTasks.Children.Add(part); TeamTasks.Children.Add(due); TeamTasks.Children.Add(anchorBox);
        TeamTasks.Children.Add(Button("Añadir tarea", () =>
        {
            string t = title.Text, a = assignee.Text, p = part.Text;
            var anchor = anchors[Math.Max(0, anchorBox.SelectedIndex)].Anchor;
            DateOnly? date = due.Date is { } d ? DateOnly.FromDateTime(d.Date) : null;
            UiTask.Run(TeamChangeAsync(folder, () => ProjectTeam.ChangeTasks(folder, f => f.Add(t, a, p, anchor, date))));
        }));
        foreach (var task in tasks.Tasks)
        {
            TeamTasks.Children.Add(TeamText($"{task.Title} · {task.Assignee} · {task.Part}" + (task.Due is { } d ? $" · {d:yyyy-MM-dd}" : "")));
            var state = new ComboBox { Header = "Estado", SelectedIndex = (int)task.State };
            foreach (string label in new[] { "Por hacer", "En curso", "En revisión", "Hecha" }) state.Items.Add(label);
            state.SelectionChanged += (_, _) =>
            {
                var chosen = (TeamTaskState)state.SelectedIndex;
                UiTask.Run(TeamChangeAsync(folder, () => ProjectTeam.ChangeTasks(folder, f => f.SetState(task.Id, chosen))));
            };
            TeamTasks.Children.Add(state);
            TeamTasks.Children.Add(Button("Ir al ancla", () => GoTo?.Invoke(task.Anchor)));
        }
        TeamTasks.Children.Add(Button("Crear tareas de los avisos rojos", () =>
        {
            var warnings = _services!.Session.Warnings.Where(w => w.Severity == Severity.Error).ToArray();
            var assembly = _services.Session.Views.Assembly;
            UiTask.Run(TeamChangeAsync(folder, () => ProjectTeam.ChangeTasks(folder, f =>
            {
                foreach (var warning in warnings)
                {
                    string name = "Corregir: " + warning.Message;
                    if (f.Tasks.Any(t => t.Title == name && t.State != TeamTaskState.Done)) continue;
                    var (anchor, _) = CommentAnchors.ForSelection(assembly, warning.ComponentId, null);
                    f.Add(name.Length > 200 ? name[..200] : name, "", "Electrónica", anchor);
                }
            })));
        }));
        ShowGit(folder);
    }

    private Task<bool> TeamChangeAsync(string folder, Action change)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        return _queue.Enqueue(async () =>
        {
            if (_closed || !SameDocument(generation, "No se cambió el equipo") || Folder != folder || !Writable()) return false;
            try { await Task.Run(change); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException)
            {
                _services!.Shell.Notify(NotificationSeverity.Warning, "No se cambió el equipo", e.Message);
                return false;
            }
            if (!_closed && SameDocument(generation, "Equipo guardado")) Refresh(force: true);
            return true;
        });
    }
}
