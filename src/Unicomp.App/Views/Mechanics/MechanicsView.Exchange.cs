// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Theme;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// Importar y exportar (diseno-cad.md §7, ronda C8): STEP con su ensamblaje, nombres y colores; STL, 3MF y OBJ; .scad por OpenSCAD con
/// sus variables en el inspector; y la salida a STEP y a OBJ. Lo pesado va en otro hilo; el montaje se toca en un paso de deshacer.
/// </summary>
internal sealed partial class MechanicsView
{
    /// <summary>La ruta de openscad.exe de Preferencias (la pone la ventana).</summary>
    public Func<string?>? OpenScadPreference { get; set; }

    /// <summary>Importa un archivo por su extensión y devuelve lo que dice la barra de estado.</summary>
    public Task<string> ImportAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".step" or ".stp" => ImportStepAsync(path),
            ".scad" => ImportScadAsync(path),
            _ => ImportMeshAsync(path),
        };
    }

    private async Task<string> ImportMeshAsync(string path)
    {
        try
        {
            // Leer y reparar con Manifold puede tardar segundos: fuera del hilo de la interfaz; el modelo se toca después, en un paso de deshacer.
            var objects = await Task.Run(() => MechanicsImport.Read(path));
            _chainText = "";
            string group = Path.GetFileNameWithoutExtension(path);
            _services!.Session.Views.EditMechanics($"importar {Path.GetFileName(path)}", m =>
            {
                foreach (var o in objects) MechanicsImport.Add(m, o, group);
            });
            Refresh();
            int open = objects.Count(o => !o.Mesh.IsClosed), repaired = objects.Count(o => o.Repaired);
            string units = Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase) ? " El OBJ no dice sus unidades: se leyó en mm." : "";
            return $"{objects.Count} pieza{(objects.Count == 1 ? "" : "s")} importada{(objects.Count == 1 ? "" : "s")} de {Path.GetFileName(path)} en PLA"
                + (repaired > 0 ? $"; {repaired} reparada{(repaired == 1 ? "" : "s")} con Manifold" : "") + (open > 0 ? $"; {open} sin cerrar (no se exportan a fabricación)" : "") + "." + units;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or ArgumentException or UnauthorizedAccessException)
        {
            return $"No se pudo importar {Path.GetFileName(path)}: {Services.Notifications.ErrorText.Of(ex)}";
        }
    }

    /// <summary>C8.1: el STEP entra como subensamblaje de piezas modeladas (cada una con su cuerpo importado como primera operación).</summary>
    private async Task<string> ImportStepAsync(string path)
    {
        var part = _services!.Session.Part;
        if (part.Service.Kernel is not { } kernel) return $"No se pudo importar {Path.GetFileName(path)}: {part.Service.KernelMissing ?? "falta el kernel CAD"}.";
        try
        {
            var plan = await Task.Run(() => StepExchange.Read(kernel, path));
            List<MechPart> added = [];
            _services.Session.Views.EditMechanics($"importar {Path.GetFileName(path)}", m => added = StepExchange.Add(m, plan));
            _chainText = "";
            Select(added.FirstOrDefault()?.Id);
            return StepExchange.Summary(plan, added.FirstOrDefault()?.Group ?? plan.Group);
        }
        catch (Exception ex) when (ex is KernelException or IOException or UnauthorizedAccessException)
        {
            string detail = ex is KernelException { Detail.Length: > 0 } k ? $" ({k.Detail})" : "";
            return $"No se pudo importar {Path.GetFileName(path)}: {Services.Notifications.ErrorText.Of(ex)}{detail}";
        }
    }

    /// <summary>C8.4: el .scad (y lo que incluye) entra con su malla de OpenSCAD; sus variables salen en el inspector.</summary>
    private async Task<string> ImportScadAsync(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var (files, main) = await Task.Run(() => OpenScad.Collect(path));
            if (OpenScad.Find(OpenScadPreference?.Invoke()) is not { } exe) return $"No se pudo importar {Path.GetFileName(path)}: {OpenScad.Missing.Split(" Mientras")[0]}";
            var (mesh, warnings) = await OpenScad.RenderAsync(exe, files, main, new Dictionary<string, string>());
            MechPart? added = null;
            _services!.Session.Views.EditMechanics($"importar {Path.GetFileName(path)}", m => added = OpenScad.Add(m, name, mesh, files, main, new Dictionary<string, string>(), path, name));
            _chainText = "";
            Select(added?.Id);
            int count = ScadCustomizer.Parse(System.Text.Encoding.UTF8.GetString(files[main])).Count;
            return $"{Path.GetFileName(path)} importado con OpenSCAD ({files.Count} archivo{(files.Count == 1 ? "" : "s")}, {mesh.TriangleCount} triángulos): sus {count} variables están en el inspector."
                + (warnings.Count > 0 ? $" OpenSCAD avisó: {warnings[0]}" : "");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return $"No se pudo importar {Path.GetFileName(path)}: {Services.Notifications.ErrorText.Of(ex)}";
        }
    }

    /// <summary>Las piezas que salen: las elegidas si hay, si no todas.</summary>
    private HashSet<string>? Chosen(bool selectionOnly) =>
        selectionOnly && SelectedPart is { } first ? [first, .. SelectedParts] : null;

    /// <summary>
    /// C8.2: el montaje (o lo elegido) a STEP con nombres, colores y materiales. Las modeladas van con su forma exacta: se copia cada
    /// cuerpo con el candado de su pieza (la regeneración no lo toca a la vez) y el archivo se escribe en otro hilo.
    /// </summary>
    public async Task<string> ExportStepAsync(string path, StepSchema schema, bool selectionOnly = false, Unicomp.Core.Progress.IOperationReporter? progress = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        progress ??= Unicomp.Core.Progress.SilentReporter.Instance;
        var session = _services!.Session.Part;
        if (session.Service.Kernel is not { } kernel) return "No se pudo exportar a STEP: " + (session.Service.KernelMissing ?? "falta el kernel CAD") + ".";
        if (_commercials is not { } commercials) return "No se pudo exportar a STEP: la pestaña aún no cargó la biblioteca mecánica.";
        progress.Phase("step.regenerar");
        if (session.Stale().Count > 0) await session.RegenerateStaleAsync();
        progress.Phase("step.copiar");
        var model = MechanicsPanel.Snapshot(_services.Session.Views.Assembly.Mechanics);
        var only = Chosen(selectionOnly);
        var bodies = new Dictionary<string, PartResult>(StringComparer.Ordinal);
        var red = new List<string>();
        try
        {
            foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Modeled && (only is null || only.Contains(p.Id))))
            {
                if (session.ResultOf(p) is not { Body: { } body } result || p.DefinitionId is not { } def) continue;
                if (result.Blocks) red.Add(p.Name);
                var copy = session.Service.Use(def, k => k.Copy(body.Shape));
                bodies[p.Id] = new PartResult { Features = result.Features, Body = body with { Shape = copy } };
            }
            string title = Title;
            var materials = _materials;
            progress.Phase("step.escribir");
            var report = await Task.Run(() => StepExchange.Write(kernel, model, path, schema, title, p => bodies.GetValueOrDefault(p.Id),
                p => MechanicsMesh.Build(p, model, commercials), materials, only));
            string text = $"STEP {(schema == StepSchema.Ap242 ? "AP242" : "AP214")} guardado en {Path.GetFileName(path)}: {report.Instances} pieza{(report.Instances == 1 ? "" : "s")} ({report.Exact} con su forma exacta).";
            if (only is not null) text += " Solo las piezas elegidas (sin elegir nada sale todo).";
            if (red.Count > 0) text += $" Con operaciones en rojo o ámbar (sale su último cuerpo bueno): {string.Join(", ", red)}.";
            return string.Join(" ", report.Notes.Prepend(text));
        }
        catch (Exception ex) when (ex is KernelException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"No se pudo exportar {Path.GetFileName(path)}: {Services.Notifications.ErrorText.Of(ex)}";
        }
        finally
        {
            foreach (var r in bodies.Values) r.Body!.Shape.Dispose();
        }
    }

    /// <summary>C8.4: lo que se ve en Mecánica (o lo elegido) a OBJ en mm con y arriba, una pieza por objeto y su color en el .mtl.</summary>
    public async Task<string> ExportObjAsync(string path, bool selectionOnly = false, Unicomp.Core.Progress.IOperationReporter? progress = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        progress ??= Unicomp.Core.Progress.SilentReporter.Instance;
        progress.Phase("obj.preparar");
        if (_panel is not { } panel) return "No se pudo exportar a OBJ: la pestaña aún no cargó la biblioteca mecánica.";
        var model = panel.Model;
        var only = Chosen(selectionOnly);
        var items = new List<ObjFile.Item>();
        string Name(string id) => model.Parts.FirstOrDefault(p => p.Id == id)?.Name ?? id;
        foreach (var it in panel.Scene().Where(i => only is null || only.Contains(i.PartId))) items.Add(new ObjFile.Item(Name(it.PartId), it.Mesh, it.World));
        int missing = 0;
        foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Modeled && (only is null || only.Contains(p.Id))))
        {
            if (ModeledMesh?.Invoke(p) is not { } mesh) { missing++; continue; }
            foreach (var pose in (p.Copies ?? []).Prepend(p.Pose)) items.Add(new ObjFile.Item(p.Name, mesh, MechanicsMesh.World(pose)));
        }
        if (items.Count == 0) return "No hay piezas con forma que exportar a OBJ.";
        try
        {
            string title = Title;
            progress.Phase("obj.escribir");
            int triangles = await Task.Run(() => ObjFile.Write(path, items, title));
            return string.Create(SpanishNumbers.Culture, $"OBJ guardado en {Path.GetFileName(path)} y {Path.GetFileName(Path.ChangeExtension(path, ".mtl"))}: {items.Count} objetos, {triangles} triángulos, en mm con y arriba.")
                + (missing > 0 ? $" {missing} pieza{(missing == 1 ? "" : "s")} modelada{(missing == 1 ? "" : "s")} aún sin teselar no salieron." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"No se pudo exportar {Path.GetFileName(path)}: {Services.Notifications.ErrorText.Of(ex)}";
        }
    }

    // --- Inspector de una pieza de OpenSCAD (Customizer) ---

    private void FillScadInspector(MechPart part)
    {
        if (part.Scad is not { } scad || _services is null) return;
        var model = _services.Session.Views.Assembly.Mechanics;
        if (!model.Files.TryGetValue(scad.Main, out var source))
        {
            Inspector.Children.Add(Caption($"Faltan las fuentes de OpenSCAD de esta pieza ({scad.Main}): vuelva a importar {Path.GetFileName(scad.Origin)}."));
            return;
        }
        var parameters = ScadCustomizer.Parse(System.Text.Encoding.UTF8.GetString(source));
        Inspector.Children.Add(new TextBlock { Text = $"Variables de {Path.GetFileName(scad.Main)} (OpenSCAD)", Style = ThemeResources.Style("BodyTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        string? exe = OpenScad.Find(OpenScadPreference?.Invoke());
        if (exe is null) Inspector.Children.Add(Caption(OpenScad.Missing));
        if (parameters.Count == 0) Inspector.Children.Add(Caption("El .scad no tiene variables de nivel superior con un valor fijo (como «ancho = 40;»)."));
        var editors = new List<(ScadParameter Parameter, Func<string> Read)>();
        string group = "";
        foreach (var p in parameters)
        {
            if (p.Group != group && p.Group.Length > 0) Inspector.Children.Add(new TextBlock { Text = p.Group, Style = ThemeResources.Style("CaptionTextStyle"), Margin = new Thickness(0, 4, 0, 0) });
            group = p.Group;
            string current = ScadCustomizer.Display(scad.Values.GetValueOrDefault(p.Name) ?? p.Value);
            string header = p.Name + (p.Description.Length > 0 ? " — " + p.Description : "");
            FrameworkElement editor;
            Func<string> read;
            if (p.Kind == ScadValueKind.Bool)
            {
                var box = new CheckBox { Content = header, IsChecked = current == "true" };
                read = () => box.IsChecked == true ? "true" : "false";
                editor = box;
            }
            else if (p.Options.Count > 0)
            {
                var combo = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (string o in p.Options) combo.Items.Add(o.Trim('"'));
                combo.SelectedIndex = Math.Max(0, p.Options.Select(o => o.Trim('"')).ToList().IndexOf(current));
                read = () => combo.SelectedItem as string ?? current;
                editor = combo;
            }
            else
            {
                string range = p.Min is { } min && p.Max is { } max ? string.Create(SpanishNumbers.Culture, $" ({min} a {max})") : "";
                var box = new TextBox { Header = header + range, Text = p.Kind == ScadValueKind.Number ? current.Replace('.', ',') : current };
                read = () => box.Text;
                editor = box;
            }
            AutomationProperties.SetName(editor, $"Variable {p.Name} de OpenSCAD");
            Inspector.Children.Add(editor);
            editors.Add((p, read));
        }
        var status = Caption("");
        var apply = new Button { Content = "Aplicar con OpenSCAD", IsEnabled = exe is not null && parameters.Count > 0, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(apply, "Volver a generar la pieza con OpenSCAD con estas variables");
        ToolTipService.SetToolTip(apply, "Corre OpenSCAD con las variables cambiadas (-D) y cambia la malla (Ctrl+Z lo deshace)");
        apply.Click += async (_, _) =>
        {
            var values = new Dictionary<string, string>(scad.Values, StringComparer.Ordinal);
            foreach (var (p, read) in editors)
            {
                var (literal, error) = ScadCustomizer.Literal(p, read());
                if (error is not null)
                {
                    status.Text = error;
                    return;
                }
                if (literal == p.Value) values.Remove(p.Name);
                else values[p.Name] = literal!;
            }
            apply.IsEnabled = false;
            status.Text = "OpenSCAD está generando la pieza…";
            status.Text = await ApplyScadAsync(part.Id, values);
            apply.IsEnabled = true;
        };
        Inspector.Children.Add(apply);
        Inspector.Children.Add(status);
    }

    /// <summary>Vuelve a generar la pieza de OpenSCAD con esos valores (un paso de deshacer) y dice lo que cambió.</summary>
    public async Task<string> ApplyScadAsync(string partId, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var model = _services!.Session.Views.Assembly.Mechanics;
        if (model.Parts.FirstOrDefault(p => p.Id == partId) is not { Scad: { } scad } part) return "La pieza no sale de un .scad.";
        if (OpenScad.Find(OpenScadPreference?.Invoke()) is not { } exe) return OpenScad.Missing;
        try
        {
            var (files, main) = OpenScad.Sources(model, scad);
            var before = model.MeshOf(part);
            var (mesh, warnings) = await OpenScad.RenderAsync(exe, files, main, values);
            _services.Session.Views.EditMechanics($"OpenSCAD: {part.Name}", m => OpenScad.Replace(m, partId, mesh, values));
            Refresh();
            string size(PartMesh? m) => m is null ? "?" : string.Create(SpanishNumbers.Culture, $"{m.Size.X:0.#} × {m.Size.Y:0.#} × {m.Size.Z:0.#} mm");
            return $"{part.Name}: {size(before)} → {size(mesh)} (Ctrl+Z lo deshace)." + (warnings.Count > 0 ? " OpenSCAD avisó: " + warnings[0] : "");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return ex.Message;
        }
    }

    private static TextBlock Caption(string text) => new() { Text = text, Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap };
}
