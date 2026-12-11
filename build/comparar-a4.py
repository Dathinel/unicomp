# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Comparación A4 con Cycles; ejecutar Blender sin interfaz con la carpeta de evidencias como argumento."""
import json
import math
import sys
import time
from pathlib import Path

import bpy
from mathutils import Vector


folder = Path(sys.argv[sys.argv.index("--") + 1]).resolve()
data = json.loads((folder / "cycles-scene.json").read_text(encoding="utf-8"))
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)


def convert(p):
    return Vector((p[0], -p[2], p[1]))


material = bpy.data.materials.new("Colores A4, rugosidad 0,32")
material.use_nodes = True
nodes = material.node_tree.nodes
bsdf = nodes.get("Principled BSDF")
bsdf.inputs["Roughness"].default_value = 0.32
color = nodes.new("ShaderNodeVertexColor")
color.layer_name = "Color"
material.node_tree.links.new(color.outputs["Color"], bsdf.inputs["Base Color"])

for index, source in enumerate(data["meshes"]):
    mesh = bpy.data.meshes.new(f"Malla {index}")
    indices = source["indices"]
    mesh.from_pydata([convert(p) for p in source["positions"]], [],
                     [indices[i:i+3] for i in range(0, len(indices), 3)])
    mesh.update()
    attribute = mesh.color_attributes.new(name="Color", type="FLOAT_COLOR", domain="POINT")
    for vertex, rgb in zip(attribute.data, source["colors"]):
        vertex.color = tuple(max(0, min(1, c)) ** 2.2 for c in rgb) + (1,)
    obj = bpy.data.objects.new(mesh.name, mesh)
    bpy.context.collection.objects.link(obj)
    obj.data.materials.append(material)

scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.samples = 64
scene.cycles.use_denoising = False
scene.cycles.use_adaptive_sampling = False
preferences = bpy.context.preferences.addons["cycles"].preferences
try:
    preferences.compute_device_type = "OPTIX"
    preferences.get_devices()
    devices = [d for d in preferences.devices if d.type == "OPTIX"]
    for device in preferences.devices:
        device.use = device in devices
    scene.cycles.device = "GPU" if devices else "CPU"
except (TypeError, RuntimeError):
    scene.cycles.device = "CPU"

world = bpy.data.worlds.new("HDRI procedural A4")
world.use_nodes = True
scene.world = world
texture = world.node_tree.nodes.new("ShaderNodeTexEnvironment")
texture.image = bpy.data.images.load(str(folder / "estudio.hdr"))
texture.image.colorspace_settings.name = "Linear Rec.709"
world.node_tree.links.new(texture.outputs["Color"], world.node_tree.nodes["Background"].inputs["Color"])

sun = bpy.data.lights.new("Luz direccional A4", "SUN")
sun.energy = 1.8
sun.angle = 0.09
light = bpy.data.objects.new(sun.name, sun)
bpy.context.collection.objects.link(light)
direction = convert((-.5, -1, -.7)).normalized()
light.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()

bpy.ops.mesh.primitive_plane_add(size=10, location=(0, 0, -.005))
bpy.context.object.is_shadow_catcher = True
bpy.context.object.name = "Plano de sombra A4"

camera_data = bpy.data.cameras.new("Cámara exacta de A4")
camera = bpy.data.objects.new(camera_data.name, camera_data)
bpy.context.collection.objects.link(camera)
camera.location = convert(data["eye"])
forward = convert(data["forward"]).normalized()
up = convert(data["up"]).normalized()
right = forward.cross(up).normalized()
from mathutils import Matrix
camera.rotation_euler = Matrix((right, up, -forward)).transposed().to_euler()
camera_data.sensor_fit = "VERTICAL"
camera_data.sensor_height = 24
camera_data.lens = 12 / math.tan(data["fov"] / 2)
scene.camera = camera
scene.render.resolution_x = 3840
scene.render.resolution_y = 2160
scene.render.resolution_percentage = 100
scene.render.film_transparent = True
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"
scene.display_settings.display_device = "sRGB"
scene.view_settings.exposure = 0
scene.view_settings.gamma = 1
scene.view_settings.view_transform = "AgX"
scene.view_settings.look = "None"
scene.render.filepath = str(folder / "cycles-4k-64.png")
start = time.perf_counter()
bpy.ops.render.render(write_still=True)
(folder / "cycles.txt").write_text(
    f"Blender: {bpy.app.version_string}\nMotor: Cycles\nDispositivo: {scene.cycles.device}\n"
    f"Resolución: 3840 × 2160\nMuestras: 64, sin denoise ni muestreo adaptativo\n"
    f"Render y PNG: {time.perf_counter() - start:.3f} s\n"
    "Mallas, transformaciones y cámara capturadas de la portada A4. Sin rótulos ni pantallas texturizadas.\n"
    "Mismo HDRI procedural y dirección de luz; Cycles usa transporte físico y su AgX oficial.\n",
    encoding="utf-8")
