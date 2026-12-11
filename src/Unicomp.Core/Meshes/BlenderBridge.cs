// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Unicomp.Core.Meshes;

public sealed record CyclesResult(bool Rendered, string Message);

/// <summary>Blender externo y opcional. El proceso se espera y se mata con sus hijos al cancelar.</summary>
public static class BlenderBridge
{
    public static async Task<byte[]?> EditAsync(string executable, string glb, CancellationToken cancellationToken)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("Blender no está instalado.", executable);
        byte[] original = await File.ReadAllBytesAsync(glb, cancellationToken).ConfigureAwait(false);
        string folder = Path.GetDirectoryName(Path.GetFullPath(glb))!;
        string script = Path.Combine(folder, "puente-" + Guid.NewGuid().ToString("N") + ".py"), output = script + ".glb";
        try
        {
            await File.WriteAllTextAsync(script, EditScript, cancellationToken).ConfigureAwait(false);
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = folder };
            foreach (string arg in new[] { "--factory-startup", "--python", script, "--", Path.GetFullPath(glb), output }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("No se pudo abrir Blender.");
            using var registration = cancellationToken.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            });
            try { await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); }
            finally
            {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException("Blender terminó con un error.");
            return File.Exists(output) ? GlbRoundTrip.RestoreExtras(original, await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false)) : null;
        }
        finally { if (File.Exists(script)) File.Delete(script); if (File.Exists(output)) File.Delete(output); }
    }

    public static string? Find(string? preferred = null)
    {
        if (!string.IsNullOrWhiteSpace(preferred)) return File.Exists(preferred) ? Path.GetFullPath(preferred) : null;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        if (Directory.Exists(root))
            foreach (string folder in Directory.GetDirectories(root).OrderDescending(StringComparer.Ordinal))
                if (File.Exists(Path.Combine(folder, "blender.exe"))) return Path.Combine(folder, "blender.exe");
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (File.Exists(Path.Combine(folder, "blender.exe"))) return Path.Combine(folder, "blender.exe");
        return null;
    }

    public static async Task<CyclesResult> RenderAsync(string? executable, string glb, string output, int width, int height,
        IProgress<string>? progress, CancellationToken cancellationToken, SceneLighting? lighting = null)
    {
        if (executable is null || !File.Exists(executable)) return new(false, "Blender no está instalado o su ruta no existe. Se omite el render Cycles.");
        if (!File.Exists(glb)) throw new FileNotFoundException("No existe la escena GLB.", glb);
        if (width < 16 || height < 16 || width > 16384 || height > 16384) throw new ArgumentOutOfRangeException(nameof(width));
        string destination = Path.GetFullPath(output), parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        string work = Path.Combine(parent, ".cycles-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
        string image = Path.Combine(work, "render.png");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = PrepareRender(executable, work, glb, image, width, height, lighting);
            using var process = new Process { StartInfo = start };
            process.Start();
            using var registration = cancellationToken.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
            try
            {
                var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
                while (await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line) progress?.Report(line);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                string error = await errors.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || !File.Exists(image)) return new(false, "Cycles no pudo renderizar: " + error);
            }
            finally
            {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
            }
            File.Move(image, destination, overwrite: true);
            return new(true, "Render Cycles guardado en " + destination);
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    internal static ProcessStartInfo PrepareRender(string executable, string work, string glb, string image, int width, int height, SceneLighting? lighting)
    {
        lighting?.Validate();
        string script = Path.Combine(work, "render.py"), lights = Path.Combine(work, "luces.json");
        if (lighting?.Hdri is { } hdri)
        {
            string path = Path.GetFullPath(Path.Combine(work, "ambiente.hdr"));
            File.WriteAllBytes(path, hdri);
            lighting = lighting with { Hdri = null, HdriFile = path };
        }
        else if (lighting is not null) lighting = lighting with { HdriFile = null };
        File.WriteAllText(script, RenderScript);
        File.WriteAllText(lights, JsonSerializer.Serialize(lighting, SceneLightingJsonContext.Default.SceneLighting));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = work };
        foreach (string argument in new[] { "--background", "--factory-startup", "--threads", "2", "--python-exit-code", "1", "--python", script, "--", Path.GetFullPath(glb), image,
            width.ToString(CultureInfo.InvariantCulture), height.ToString(CultureInfo.InvariantCulture), lights }) start.ArgumentList.Add(argument);
        return start;
    }

    private const string RenderScript = """
        import bpy, sys, math, json
        from mathutils import Vector
        args = sys.argv[sys.argv.index('--') + 1:]
        with open(args[4], encoding='utf-8') as source:
            lighting = json.load(source)
        def vector(values):
            return Vector((values[0], -values[2], values[1]))
        bpy.ops.object.select_all(action='SELECT')
        bpy.ops.object.delete(use_global=False)
        bpy.ops.import_scene.gltf(filepath=args[0])
        scene = bpy.context.scene
        scene.render.engine = 'CYCLES'
        scene.cycles.device = 'CPU'
        scene.cycles.samples = 16
        meshes = [o for o in scene.objects if o.type == 'MESH']
        if not meshes:
            raise RuntimeError('La escena no tiene mallas')
        corners = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
        lo = Vector(tuple(min(p[i] for p in corners) for i in range(3)))
        hi = Vector(tuple(max(p[i] for p in corners) for i in range(3)))
        center = (lo + hi) / 2
        size = max((hi - lo).length, 0.001)
        cameras = [o for o in scene.objects if o.type == 'CAMERA']
        if cameras:
            scene.camera = cameras[0]
        else:
            data = bpy.data.cameras.new('Camara Unicomp')
            camera = bpy.data.objects.new('Camara Unicomp', data)
            scene.collection.objects.link(camera)
            camera.location = center + Vector((1.2, -1.6, 1.1)) * size
            camera.rotation_euler = (center - camera.location).to_track_quat('-Z', 'Y').to_euler()
            data.clip_start = size / 1000
            data.clip_end = size * 100
            scene.camera = camera
        if lighting and lighting.get('camera'):
            values = lighting['camera']
            camera = scene.camera
            camera.location = vector(values[:3])
            camera.rotation_euler = (vector(values[3:6]) - camera.location).to_track_quat('-Z', 'Y').to_euler()
            camera.data.angle = values[6]
        if lighting:
            for obj in list(scene.objects):
                if obj.type == 'LIGHT':
                    bpy.data.objects.remove(obj, do_unlink=True)
            for i, item in enumerate(lighting['lights']):
                data = bpy.data.lights.new('Luz Unicomp ' + str(i + 1), ('POINT', 'SPOT', 'AREA', 'SUN')[item['kind']])
                data.energy = item['energy']
                data.color = item['color']
                data.use_shadow = lighting['shadows']
                if data.type == 'AREA':
                    data.size = item['size']
                elif data.type != 'SUN':
                    data.shadow_soft_size = item['size']
                if data.type == 'SPOT':
                    data.spot_size = math.radians(item['coneDegrees'])
                light = bpy.data.objects.new(data.name, data)
                scene.collection.objects.link(light)
                light.location = vector(item['position'])
                light.rotation_euler = vector(item['direction']).to_track_quat('-Z', 'Y').to_euler()
        if not any(o.type == 'LIGHT' for o in scene.objects):
            data = bpy.data.lights.new('Area Unicomp', 'AREA')
            data.energy = 500 * size * size
            data.shape = 'DISK'
            data.size = size * 2
            light = bpy.data.objects.new('Area Unicomp', data)
            scene.collection.objects.link(light)
            light.location = center + Vector((1, -1, 2)) * size
            light.rotation_euler = (center - light.location).to_track_quat('-Z', 'Y').to_euler()
        if scene.world is None:
            scene.world = bpy.data.worlds.new('Ambiente Unicomp')
        scene.world.use_nodes = True
        nodes = scene.world.node_tree.nodes
        background = nodes.get('Background')
        background.inputs['Color'].default_value = (1, 1, 1, 1)
        background.inputs['Strength'].default_value = lighting['ambient'] if lighting else 0.15
        if lighting and lighting.get('hdriFile'):
            environment = nodes.new('ShaderNodeTexEnvironment')
            environment.image = bpy.data.images.load(lighting['hdriFile'])
            scene.world.node_tree.links.new(environment.outputs['Color'], background.inputs['Color'])
        scene.render.resolution_x = int(args[2])
        scene.render.resolution_y = int(args[3])
        scene.render.resolution_percentage = 100
        scene.render.image_settings.file_format = 'PNG'
        scene.render.filepath = args[1]
        bpy.ops.render.render(write_still=True)
        """;

    private const string EditScript = """
        import bpy, sys
        args = sys.argv[sys.argv.index('--') + 1:]
        bpy.ops.object.select_all(action='SELECT')
        bpy.ops.object.delete(use_global=False)
        bpy.ops.import_scene.gltf(filepath=args[0])
        class UNICOMP_OT_return(bpy.types.Operator):
            bl_idname = 'unicomp.return_mesh'
            bl_label = 'Devolver a Unicomp'
            def execute(self, context):
                bpy.ops.export_scene.gltf(filepath=args[1], export_format='GLB', export_extras=True)
                bpy.ops.wm.quit_blender()
                return {'FINISHED'}
        class UNICOMP_PT_bridge(bpy.types.Panel):
            bl_label = 'Unicomp'
            bl_space_type = 'VIEW_3D'
            bl_region_type = 'UI'
            bl_category = 'Unicomp'
            def draw(self, context):
                self.layout.operator('unicomp.return_mesh')
        bpy.utils.register_class(UNICOMP_OT_return)
        bpy.utils.register_class(UNICOMP_PT_bridge)
        """;
}
