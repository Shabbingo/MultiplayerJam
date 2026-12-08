"""Assign weights to one selected digit on an already-bound Blender mesh."""

import bmesh
import bpy

SIDE = "Left"
DIGIT = "Index"
MIXAMO_EXPORT_NAMES = False
DRY_RUN = True


def weights_at(distance, centers, names):
    if distance <= centers[0]:
        return [(names[0], 1.0)]
    for i in range(1, len(centers)):
        if distance <= centers[i]:
            blend = (distance - centers[i - 1]) / (centers[i] - centers[i - 1])
            blend = blend * blend * (3.0 - 2.0 * blend)
            return [(names[i - 1], 1.0 - blend), (names[i], blend)]
    return [(names[-1], 1.0)]


def main():
    if SIDE not in {"Left", "Right"} or DIGIT not in {
        "Thumb", "Index", "Middle", "Ring", "Pinky"
    }:
        raise RuntimeError("Set SIDE and DIGIT to one of the supported names.")

    mesh = bpy.context.view_layer.objects.active
    if mesh is None or mesh.type != "MESH" or mesh.mode != "EDIT":
        raise RuntimeError("In Mesh Edit Mode, select vertices on one digit.")
    if len(bpy.context.objects_in_mode) != 1:
        raise RuntimeError("Edit only one mesh at a time.")
    if not bpy.context.tool_settings.mesh_select_mode[0]:
        raise RuntimeError("Switch to vertex selection mode before running.")

    rigs = {
        mod.object for mod in mesh.modifiers
        if mod.type == "ARMATURE" and mod.object and mod.object.type == "ARMATURE"
    }
    if len(rigs) != 1:
        raise RuntimeError("The mesh must have exactly one Armature target.")
    rig = next(iter(rigs))
    suffix = SIDE[0]
    digit = DIGIT.lower()
    names = [f"palm_{digit}.{suffix}"]
    for index in range(1, 4):
        names.append(f"mixamorig:{SIDE}Hand{DIGIT}{index}" if MIXAMO_EXPORT_NAMES
                     else f"{digit}_{index:02d}.{suffix}")
    bones = [rig.data.bones.get(name) for name in names]
    missing = [name for name, bone in zip(names, bones) if bone is None or not bone.use_deform]
    if missing:
        raise RuntimeError("Missing bones or Deform is off: " + ", ".join(missing))
    for parent, child in zip(bones, bones[1:]):
        if child.parent != parent:
            raise RuntimeError(f"{child.name} must be a child of {parent.name}.")

    edit_mesh = bmesh.from_edit_mesh(mesh.data)
    edit_mesh.verts.index_update()
    selected = [(v.index, v.co.copy()) for v in edit_mesh.verts if v.select and not v.hide]
    if not selected or len(selected) == len(edit_mesh.verts):
        raise RuntimeError("Select only vertices for the chosen digit and knuckle.")

    mesh_to_rig = rig.matrix_world.inverted() @ mesh.matrix_world
    segments = []
    centers = []
    distance = 0.0
    for bone in bones:
        start = bone.head_local.copy()
        direction = bone.tail_local - start
        length = direction.length
        if length < 0.00001:
            raise RuntimeError(f"Bone is too short: {bone.name}")
        segments.append((start, direction / length, length, distance))
        centers.append(distance + length * 0.5)
        distance += length

    # Keep the palm-to-finger blend close to the knuckle.
    knuckle = segments[1][3]
    centers[0] = knuckle - min(segments[0][2], segments[1][2]) * 0.5
    plan = []
    for index, coordinate in selected:
        point = mesh_to_rig @ coordinate
        best_error = float("inf")
        along_chain = 0.0
        for start, axis, length, base in segments:
            along = max(0.0, min(length, (point - start).dot(axis)))
            error = (point - (start + axis * along)).length_squared
            if error < best_error:
                best_error = error
                along_chain = base + along
        plan.append((index, weights_at(along_chain, centers, names)))

    print(f"\n{mesh.name} | {SIDE} {DIGIT} | {len(plan)} selected vertices")
    print("  " + ", ".join(names))
    print("  Existing bone-deform weights will be replaced on this selection only.")
    if DRY_RUN:
        print("  Preview only. Set DRY_RUN = False to apply.")
        return

    bpy.ops.object.mode_set(mode="OBJECT")
    try:
        deform_names = {bone.name for bone in rig.data.bones if bone.use_deform}
        deform_groups = {
            group.index: group for group in mesh.vertex_groups if group.name in deform_names
        }
        groups = {}
        for name in names:
            group = mesh.vertex_groups.get(name)
            groups[name] = group if group is not None else mesh.vertex_groups.new(name=name)
        removals = {}
        for index, _ in plan:
            for assignment in mesh.data.vertices[index].groups:
                if assignment.group in deform_groups:
                    removals.setdefault(assignment.group, []).append(index)
        for group_index, indices in removals.items():
            deform_groups[group_index].remove(indices)
        for index, weights in plan:
            for name, weight in weights:
                if weight > 0.0:
                    groups[name].add([index], weight, "REPLACE")
    finally:
        bpy.ops.object.mode_set(mode="EDIT")


main()
