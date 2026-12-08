import os
import sys
from pathlib import Path

import bpy

sys.path.extend((os.environ["PEDTOPROP_SOLLUMZ_PARENT"], os.environ["PEDTOPROP_SOLLUMZ_LIB"]))
entry = bpy.context.preferences.addons.new()
entry.module = "sollumz"
import sollumz
sollumz.register()
from sollumz.sollumz_properties import SollumType

directory = Path(sys.argv[sys.argv.index("--") + 1])
name = sys.argv[sys.argv.index("--") + 2]
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)
result = bpy.ops.sollumz.import_assets(
    directory=str(directory),
    files=[{"name": name + ".ydr"}],
    use_custom_settings=True, split_by_group=False, textures_mode="PACK")
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.sollum_type == SollumType.DRAWABLE_MODEL]
images = [i for i in bpy.data.images if i.packed_file and i.name not in {"Render Result", "Viewer Node"}]
missing = []
shaders = set()
for obj in meshes:
    for slot in obj.material_slots:
        material = slot.material
        if material is None or not material.use_nodes:
            missing.append(obj.name + ": material")
            continue
        shaders.add(material.shader_properties.filename)
        diffuse = material.node_tree.nodes.get("DiffuseSampler")
        if diffuse is None or diffuse.image is None or not diffuse.image.packed_file:
            missing.append(obj.name + ": DiffuseSampler")
        for sampler in ("BumpSampler", "SpecSampler"):
            node = material.node_tree.nodes.get(sampler)
            if node is not None and (node.image is None or not node.image.packed_file):
                missing.append(obj.name + ": " + sampler)
print("VERIFY_RESULT", result, "meshes", len(meshes), "images", len(images),
      "vertices", sum(len(o.data.vertices) for o in meshes), "missing", missing)
print("VERIFY_SHADERS", " ".join(sorted(shaders)))
if "FINISHED" not in result or not meshes or not images or not any(o.data.vertices for o in meshes) or missing:
    sys.exit(1)
