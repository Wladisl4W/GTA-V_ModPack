"""List and preview drawable parts before combining a ped into one prop."""

import os
import sys
import traceback
from pathlib import Path
from xml.etree import ElementTree as ET

import bpy
from mathutils import Vector


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    source = Path(args[0])
    name = args[1]
    output = Path(args[2])
    output.mkdir(parents=True, exist_ok=True)

    sys.path.extend((os.environ["PEDTOPROP_SOLLUMZ_PARENT"], os.environ["PEDTOPROP_SOLLUMZ_LIB"]))
    entry = bpy.context.preferences.addons.new()
    entry.module = "sollumz"
    import sollumz
    sollumz.register()
    from sollumz.sollumz_properties import SollumType

    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    result = bpy.ops.sollumz.import_assets(
        directory=str(source), files=[{"name": name + ".ytd"}, {"name": name + ".ydd"}],
        use_custom_settings=True, dwd_import_external_skeleton="FROM_DIR",
        split_by_group=False, textures_mode="PACK")
    if "FINISHED" not in result:
        raise RuntimeError("Sollumz import failed")
    parts = [obj for obj in bpy.data.objects
             if obj.type == "MESH" and obj.sollum_type == SollumType.DRAWABLE_MODEL]
    if not parts:
        raise RuntimeError("No drawable parts found")

    bounds = [obj.matrix_world @ Vector(corner)
              for obj in parts for corner in obj.bound_box]
    low = Vector((min(v.x for v in bounds), min(v.y for v in bounds), min(v.z for v in bounds)))
    high = Vector((max(v.x for v in bounds), max(v.y for v in bounds), max(v.z for v in bounds)))
    center = (low + high) / 2
    span = max(high.x - low.x, high.y - low.y, high.z - low.z, 1.0)
    bpy.ops.object.camera_add(location=center + Vector((1.5, -2.2, 1.1)) * span)
    camera = bpy.context.object
    camera.rotation_euler = (center - camera.location).to_track_quat("-Z", "Y").to_euler()
    bpy.context.scene.camera = camera
    bpy.ops.object.light_add(type="AREA", location=center + Vector((1.1, -1.5, 2.0)) * span)
    bpy.context.object.data.energy = 1200 * span * span
    bpy.context.object.data.shape = "DISK"
    bpy.context.object.data.size = 2 * span
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 8
    scene.world.use_nodes = True
    scene.world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.55, 0.55, 1.0)
    scene.world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.8
    scene.render.resolution_x = 360
    scene.render.resolution_y = 360
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"

    root = ET.Element("Components")
    for index, obj in enumerate(parts):
        for other in parts:
            other.hide_render = other is not obj
        preview = f"part-{index + 1}.png"
        scene.render.filepath = str(output / preview)
        bpy.ops.render.render(write_still=True)
        materials = ", ".join(sorted({slot.material.name for slot in obj.material_slots
                                       if slot.material is not None}))
        ET.SubElement(root, "Component", {
            "id": obj.name,
            "parent": obj.parent.name if obj.parent else "",
            "materials": materials,
            "vertices": str(len(obj.data.vertices)),
            "preview": preview,
        })
    ET.ElementTree(root).write(output / "components.xml", encoding="utf-8", xml_declaration=True)
    print("PEDTOPROP_COMPONENTS", len(parts), flush=True)


try:
    main()
except Exception:
    traceback.print_exc()
    sys.exit(1)
