// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.Core.Cad;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Windows.System;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Mechanics;

internal sealed partial class PartView : IDisposable
{
    private int _meshSelection;
    private int _meshElement = 2;
    private bool _meshMirror;
    private CancellationTokenSource? _cyclesStop;

    private void OnMeshExpanding(Expander sender, ExpanderExpandingEventArgs args) => FillMesh();

    private void MeshChange(string label, Func<EditMesh, EditMesh> change)
    {
        if (_services is null || Part.Definition is not { } part) return;
        try
        {
            var old = part.Detail ?? MeshDetail.FromMesh(EditMesh.Cube(2));
            var detail = MeshDetail.FromMesh(change(old.BaseMesh()));
            detail.Modifiers = old.Modifiers.ToList();
            _services.Session.Views.EditCad(label, () => Part.Definition!.Detail = detail);
            PushScene(Part.Definition!); FillMesh();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        { Status.Text = ex.Message; }
    }

    private void FillMesh()
    {
        MeshTools.Children.Clear();
        if (_services is null || Part.Definition is not { } part) return;
        MeshTools.KeyDown -= OnMeshKey;
        MeshTools.KeyDown += OnMeshKey;
        void Text(string text) => MeshTools.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        void Button(string text, Action action)
        {
            var button = new Button { Content = text }; button.Click += (_, _) => action(); MeshTools.Children.Add(button);
        }
        Text("Mecánica › Malla · mm · G/R/S, E, I, Ctrl+B, Ctrl+R. Los cambios se deshacen con el historial del montaje.");
        Button("Nuevo detalle cúbico (2 mm)", () => MeshChange("crear detalle", _ => EditMesh.Cube(2)));
        FillLighting(Text, Button);
        if (part.Detail is not { } detail) return;
        var mesh = detail.BaseMesh();
        var kind = new ComboBox { Header = "Selección", ItemsSource = new[] { "Vértice", "Arista", "Cara" }, SelectedIndex = _meshElement };
        kind.SelectionChanged += (_, _) => { _meshElement = kind.SelectedIndex; _meshSelection = 0; FillMesh(); };
        MeshTools.Children.Add(kind);
        int count = _meshElement switch { 0 => mesh.Vertices.Count, 1 => mesh.Edges.Count, _ => mesh.Faces.Count };
        _meshSelection = Math.Clamp(_meshSelection, 0, Math.Max(0, count - 1));
        var selected = new ComboBox { Header = "Elemento", ItemsSource = Enumerable.Range(0, count).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray(), SelectedIndex = _meshSelection };
        selected.SelectionChanged += (_, _) => { _meshSelection = Math.Max(0, selected.SelectedIndex); _linked = null; }; MeshTools.Children.Add(selected);
        var mirror = new CheckBox { Content = "Simetría de edición en X", IsChecked = _meshMirror };
        mirror.Checked += (_, _) => _meshMirror = true; mirror.Unchecked += (_, _) => _meshMirror = false; MeshTools.Children.Add(mirror);
        var vector = new TextBox { Header = "X, Y, Z (G: mm; R: grados; S: factores)", Text = "0, 0, 1", Tag = "mesh-vector" }; MeshTools.Children.Add(vector);
        var amount = new NumberBox { Header = "Extrusión (mm), inserción/bisel (0–1)", Value = .2, Tag = "mesh-amount" }; MeshTools.Children.Add(amount);
        Button("Mover (G)", () => TransformMesh('G', vector.Text));
        Button("Girar (R)", () => TransformMesh('R', vector.Text));
        Button("Escalar (S)", () => TransformMesh('S', vector.Text));
        Button("Extruir cara (E)", () => MeshChange("extruir malla", m => m.Extrude(_meshSelection, (float)amount.Value)));
        Button("Insertar cara (I)", () => MeshChange("insertar cara", m => m.Inset(_meshSelection, (float)amount.Value)));
        Button("Bisel (Ctrl+B)", () => MeshChange("bisel de malla", m => MeshPipeline.Bevel(m, (float)amount.Value)));
        Button("Cortar en bucle (Ctrl+R)", () => MeshChange("corte en bucle", m => m.LoopCut(_meshElement == 1 ? _meshSelection : 0)));
        Button("Seleccionar por enlace (L)", () => { _linked = mesh.Linked(SelectionVertices(mesh).First()); Status.Text = $"{_linked.Count} vértices enlazados seleccionados."; });
        Button("Separar cara", () => MeshChange("separar cara", m => { var (a, b) = m.Separate([_meshSelection]); return a.Join(b); }));
        Button("Unir vértices coincidentes", () => MeshChange("unir malla", m => { var t = m.Triangulate(); return EditMesh.FromTriangles(t.Positions, t.Indices.Select(i => (uint)i).ToArray()); }));
        Button(mesh.SmoothNormals ? "Normales planas" : "Suavizado", () => MeshChange("suavizado", m => m.Smooth(!m.SmoothNormals)));
        Text("Pila no destructiva (orden de arriba abajo)");
        for (int i = 0; i < detail.Modifiers.Count; i++)
        {
            int index = i; var modifier = detail.Modifiers[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var toggle = new CheckBox { Content = ModifierLabel(modifier.Kind), IsChecked = modifier.Enabled };
            toggle.Click += (_, _) => ChangeModifiers(d => d.Modifiers[index] = modifier with { Enabled = toggle.IsChecked == true }); row.Children.Add(toggle);
            var up = new Button { Content = "↑", IsEnabled = i > 0 }; up.Click += (_, _) => ChangeModifiers(d => (d.Modifiers[index - 1], d.Modifiers[index]) = (d.Modifiers[index], d.Modifiers[index - 1])); row.Children.Add(up);
            var remove = new Button { Content = "Quitar" }; remove.Click += (_, _) => ChangeModifiers(d => d.Modifiers.RemoveAt(index)); row.Children.Add(remove); MeshTools.Children.Add(row);
        }
        var modifiers = new ComboBox { Header = "Añadir modificador", ItemsSource = Enum.GetValues<MeshModifierKind>().Select(ModifierLabel).ToArray(), SelectedIndex = 0 }; MeshTools.Children.Add(modifiers);
        var copies = new NumberBox { Header = "Copias", Value = 2, Minimum = 1, Maximum = 64 }; MeshTools.Children.Add(copies);
        Button("Añadir a la pila", () => ChangeModifiers(d => d.Modifiers.Add(new((MeshModifierKind)modifiers.SelectedIndex, (float)amount.Value, (int)copies.Value)
            { Operand = ((MeshModifierKind)modifiers.SelectedIndex is MeshModifierKind.BooleanUnion or MeshModifierKind.BooleanDifference or MeshModifierKind.BooleanIntersection) ? MeshDetail.FromMesh(EditMesh.Cube(1)) : null })));
        FillSurface(part, Text, Button);
    }

    private IReadOnlySet<int>? _linked;
    private IEnumerable<int> SelectionVertices(EditMesh mesh) => _linked ?? (_meshElement switch
    {
        0 => new HashSet<int> { Math.Min(_meshSelection, mesh.Vertices.Count - 1) },
        1 => new HashSet<int> { mesh.Edges[_meshSelection].Vertex, mesh.Edges[mesh.Edges[_meshSelection].Next].Vertex },
        _ => mesh.Faces[_meshSelection].ToHashSet(),
    });

    private void TransformMesh(char operation, string text)
    {
        string[] parts = text.Split(',');
        float[] v = new float[3];
        if (parts.Length != 3 || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out v[0])
            || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out v[1])
            || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out v[2]))
        { Status.Text = "Introduce tres números con punto decimal, separados por comas."; return; }
        var matrix = operation switch { 'G' => Matrix4x4.CreateTranslation(v[0], v[1], v[2]), 'S' => Matrix4x4.CreateScale(v[0], v[1], v[2]),
            _ => Matrix4x4.CreateRotationX(v[0] * MathF.PI / 180) * Matrix4x4.CreateRotationY(v[1] * MathF.PI / 180) * Matrix4x4.CreateRotationZ(v[2] * MathF.PI / 180) };
        MeshChange("transformar malla", m => m.Transform(SelectionVertices(m), matrix, _meshMirror));
    }

    private void ChangeModifiers(Action<MeshDetail> change)
    {
        if (_services is null || Part.Definition?.Detail is not { } current) return;
        try
        {
            var detail = current.Copy(); change(detail); _ = detail.Evaluate();
            _services.Session.Views.EditCad("modificadores de malla", () => Part.Definition!.Detail = detail);
            PushScene(Part.Definition!); FillMesh();
        }
        catch (Exception ex) when (ex is InvalidDataException or Core.Cad.Kernel.KernelException) { Status.Text = ex.Message; }
    }

    private static string ModifierLabel(MeshModifierKind kind) => kind switch
    {
        MeshModifierKind.Mirror => "Espejo X", MeshModifierKind.LinearArray => "Matriz lineal X", MeshModifierKind.CircularArray => "Matriz circular Z",
        MeshModifierKind.Subdivide => "Catmull–Clark", MeshModifierKind.Solidify => "Solidificar", MeshModifierKind.Bevel => "Bisel", MeshModifierKind.Decimate => "Diezmar",
        MeshModifierKind.BooleanUnion => "Unión (herramienta cúbica)", MeshModifierKind.BooleanDifference => "Diferencia (herramienta cúbica)", _ => "Intersección (herramienta cúbica)",
    };

    private void OnMeshKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or NumberBox) return;
        bool control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        string? action = Logic.PartPanel.MeshShortcut(e.Key, control);
        if (action is null || Part.Definition?.Detail is null) return;
        var vector = MeshTools.Children.OfType<TextBox>().FirstOrDefault(t => t.Tag as string == "mesh-vector");
        var amount = MeshTools.Children.OfType<NumberBox>().FirstOrDefault(t => t.Tag as string == "mesh-amount");
        try
        {
            if (action == "bevel") MeshChange("bisel de malla", m => MeshPipeline.Bevel(m, (float)amount!.Value));
            else if (action == "loop") MeshChange("corte en bucle", m => m.LoopCut(_meshElement == 1 ? _meshSelection : 0));
            else if (action is "move" or "rotate" or "scale") TransformMesh((char)e.Key, vector!.Text);
            else if (action == "extrude") MeshChange("extruir malla", m => m.Extrude(_meshSelection, (float)amount!.Value));
            else MeshChange("insertar cara", m => m.Inset(_meshSelection, (float)amount!.Value));
            e.Handled = true;
        }
        catch (FormatException) { Status.Text = "Introduce valores numéricos con punto decimal."; }
    }

    private void FillSurface(PartDefinition part, Action<string> text, Action<string, Action> button)
    {
        text("Material PBR");
        var surface = part.Surface?.Resolve(Part.Mechanics.Files) ?? PbrSurface.ForMaterial(part.MaterialId);
        var color = new TextBox { Header = "Color base #RRGGBB", Text = FaceColorMap.Hex(((int)(surface.BaseColor[0] * 255) << 16) | ((int)(surface.BaseColor[1] * 255) << 8) | (int)(surface.BaseColor[2] * 255)) }; MeshTools.Children.Add(color);
        var metal = new NumberBox { Header = "Metálico", Minimum = 0, Maximum = 1, Value = surface.Metallic }; MeshTools.Children.Add(metal);
        var rough = new NumberBox { Header = "Rugosidad", Minimum = 0, Maximum = 1, Value = surface.Roughness }; MeshTools.Children.Add(rough);
        var alpha = new NumberBox { Header = "Opacidad", Minimum = 0, Maximum = 1, Value = surface.BaseColor[3] }; MeshTools.Children.Add(alpha);
        var emission = new NumberBox { Header = "Emisión", Minimum = 0, Maximum = 1, Value = surface.Emission[0] }; MeshTools.Children.Add(emission);
        var texture = new TextBox { Header = "Textura PNG de color (ruta opcional)" }; MeshTools.Children.Add(texture);
        var normal = new TextBox { Header = "Textura PNG de normales (ruta opcional)" }; MeshTools.Children.Add(normal);
        button("Aplicar material", () =>
        {
            try
            {
                if (FaceColorMap.ParseHex(color.Text) is not { } rgb) throw new InvalidDataException("Color hexadecimal no válido.");
                var c = Logic.PartPanel.Rgb(rgb);
                var next = surface with { BaseColor = [c.X, c.Y, c.Z, (float)alpha.Value], Metallic = (float)metal.Value, Roughness = (float)rough.Value,
                    Emission = [(float)emission.Value, (float)emission.Value, (float)emission.Value],
                    ColorTexture = texture.Text.Length > 0 ? File.ReadAllBytes(texture.Text) : surface.ColorTexture,
                    NormalTexture = normal.Text.Length > 0 ? File.ReadAllBytes(normal.Text) : surface.NormalTexture };
                next.Validate(); _services!.Session.Views.EditCad("material PBR", () => Part.Definition!.Surface = next.Intern(Part.Mechanics.Files)); PushScene(Part.Definition!);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Status.Text = ex.Message; }
        });
        var blender = new TextBox { Header = "Ruta de Blender (opcional)", Text = BlenderBridge.Find(_services!.Settings.Current.Blender) ?? "" }; MeshTools.Children.Add(blender);
        button("Abrir detalle en Blender", () => Rodaje.App.Services.Crashes.UiTask.Run(EditInBlender(blender.Text)));
        var output = new TextBox { Header = "Render PNG (ruta de salida)", Text = Path.Combine(Shell.EditorServices.LibraryLocations.Own, "portada.png") }; MeshTools.Children.Add(output);
        button("Render de calidad con Cycles", () => Rodaje.App.Services.Crashes.UiTask.Run(RenderCycles(blender.Text, output.Text)));
        button("Cancelar Cycles", () => _cyclesStop?.Cancel());
    }

    private void FillLighting(Action<string> text, Action<string, Action> button)
    {
        var assembly = _services!.Session.Views.Assembly;
        var lighting = assembly.Lighting?.Resolve(assembly.Mechanics.Files) ?? new SceneLighting();
        text("Luces de la escena");
        void Save(SceneLighting next)
        {
            try
            {
                next.Validate();
                _services.Session.Views.EditCad("luces", () => assembly.Lighting = next.Intern(assembly.Mechanics.Files));
                _services.Shell.Refresh();
                FillMesh();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Status.Text = ex.Message; }
        }
        var readers = new List<Func<SceneLight>>();
        for (int i = 0; i < lighting.Lights.Count; i++)
        {
            int index = i;
            var light = lighting.Lights[i];
            text($"Luz {i + 1}");
            var kind = new ComboBox { Header = "Tipo", ItemsSource = new[] { "Puntual", "Foco", "Área", "Sol" }, SelectedIndex = (int)light.Kind };
            MeshTools.Children.Add(kind);
            TextBox Vector(string header, float[] values)
            {
                var box = new TextBox { Header = header, Text = string.Join(", ", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) };
                MeshTools.Children.Add(box); return box;
            }
            var position = Vector("Posición X, Y, Z (m)", light.Position);
            var direction = Vector("Dirección X, Y, Z", light.Direction);
            var color = new TextBox { Header = "Color #RRGGBB", Text = FaceColorMap.Hex(((int)(light.Color[0] * 255) << 16) | ((int)(light.Color[1] * 255) << 8) | (int)(light.Color[2] * 255)) };
            MeshTools.Children.Add(color);
            NumberBox Number(string header, float value)
            {
                var box = new NumberBox { Header = header, Value = value };
                MeshTools.Children.Add(box); return box;
            }
            var energy = Number("Potencia", light.Energy);
            var size = Number("Tamaño (m)", light.Size);
            var cone = Number("Cono (grados)", light.ConeDegrees);
            readers.Add(() =>
            {
                static float[] Parse(string value)
                {
                    var parts = value.Split(',');
                    if (parts.Length != 3 || parts.Any(p => !float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                        throw new InvalidDataException("Introduce tres números con punto decimal, separados por comas.");
                    return parts.Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                }
                if (FaceColorMap.ParseHex(color.Text) is not { } rgb) throw new InvalidDataException("Color hexadecimal no válido.");
                var c = Logic.PartPanel.Rgb(rgb);
                return light with { Kind = (LightKind)kind.SelectedIndex, Position = Parse(position.Text), Direction = Parse(direction.Text),
                    Color = [c.X, c.Y, c.Z], Energy = (float)energy.Value, Size = (float)size.Value, ConeDegrees = (float)cone.Value };
            });
            button("Quitar luz", () => Save(lighting with { Lights = lighting.Lights.Where((_, n) => n != index).ToList() }));
        }
        if (lighting.Lights.Count < 4) button("Añadir luz", () => Save(lighting with { Lights = [.. lighting.Lights, new SceneLight()] }));
        var shadows = new CheckBox { Content = "Sombras", IsChecked = lighting.Shadows }; MeshTools.Children.Add(shadows);
        var ambient = new NumberBox { Header = "Ambiente", Minimum = 0, Maximum = 10, Value = lighting.Ambient }; MeshTools.Children.Add(ambient);
        var hdri = new TextBox { Header = "Ruta HDRI .hdr (opcional; vacía conserva el actual)" }; MeshTools.Children.Add(hdri);
        button("Quitar HDRI", () => Save(lighting with { Hdri = null, HdriFile = null }));
        button("Aplicar luces", () =>
        {
            try
            {
                if (hdri.Text.Length > 0 && !string.Equals(Path.GetExtension(hdri.Text), ".hdr", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("El ambiente requiere un archivo .hdr.");
                Save(lighting with { Lights = readers.Select(read => read()).ToList(), Shadows = shadows.IsChecked == true,
                    Ambient = (float)ambient.Value, Hdri = hdri.Text.Length > 0 ? File.ReadAllBytes(hdri.Text) : lighting.Hdri });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Status.Text = ex.Message; }
        });
    }

    private async Task RenderCycles(string executable, string output)
    {
        if (_cyclesStop is not null || Part.Definition is not { } part) return;
        using var stop = new CancellationTokenSource();
        _cyclesStop = stop;
        var token = stop.Token;
        string? glb = null;
        try
        {
            var result = await Part.RegenerateAsync();
            if (result.Body is null || result.Blocks) throw new InvalidDataException("Corrige el cuerpo CAD antes de renderizar.");
            var mesh = Part.Service.Mesh(part.Id, result.Body); mesh = part.Detail?.Combine(mesh) ?? mesh;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            glb = output + "." + Guid.NewGuid().ToString("N") + ".glb";
            await File.WriteAllBytesAsync(glb, GlbWriter.Write(mesh, part.Surface?.Resolve(Part.Mechanics.Files)), token);
            var render = await BlenderBridge.RenderAsync(BlenderBridge.Find(executable), glb, output, 1920, 1080, new Progress<string>(s => Status.Text = s), token, _services!.Session.Views.Assembly.Lighting?.Resolve(Part.Mechanics.Files));
            Status.Text = render.Message;
        }
        catch (OperationCanceledException) { Status.Text = "Render Cycles cancelado."; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Core.Cad.Kernel.KernelException) { Status.Text = ex.Message; }
        finally { if (glb is not null && File.Exists(glb)) File.Delete(glb); if (ReferenceEquals(_cyclesStop, stop)) _cyclesStop = null; }
    }

    private async Task EditInBlender(string executable)
    {
        if (_blenderStop is not null || Part.Definition?.Detail is not { } detail || _services is null) return;
        string partId = Part.Definition.Id;
        using var stop = BeginBlenderEdit(partId);
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-blender-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            string input = Path.Combine(folder, "detalle.glb");
            await File.WriteAllBytesAsync(input, GlbWriter.Write(detail.Evaluate().Triangulate(), Part.Definition.Surface?.Resolve(Part.Mechanics.Files)), stop.Token);
            byte[]? edited = await BlenderBridge.EditAsync(BlenderBridge.Find(executable) ?? throw new IOException("Blender no está instalado."), input, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (edited is null) return;
            if (Part.Definition?.Id != partId) { Status.Text = "El detalle devuelto por Blender se descartó porque cambió la pieza."; return; }
            var triangles = TriangleMesh.FromGlb(GlbReader.Read(edited));
            float[] positions = triangles.Positions.SelectMany(p => new[] { p.X * 1000, -p.Z * 1000, p.Y * 1000 }).ToArray();
            var next = MeshDetail.FromMesh(EditMesh.FromTriangles(positions, triangles.Indices.ToArray()));
            _services.Session.Views.EditCad("detalle devuelto por Blender", () => { Part.Definition!.Detail = next; Part.Definition.Surface = triangles.Surface?.Intern(Part.Mechanics.Files); });
            PushScene(Part.Definition); FillMesh();
        }
        catch (OperationCanceledException) { Status.Text = "Edición en Blender cancelada al cerrar o cambiar la pieza."; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception) { Status.Text = ex.Message; }
        finally
        {
            _blenderStop = null;
            _blenderPartId = null;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
