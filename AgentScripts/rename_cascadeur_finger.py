"""Rename a palm bone and/or a finger chain for Cascadeur."""

import bpy

SIDE = "Left"
DIGIT = "Index"
DRY_RUN = True
MIXAMO_EXPORT_NAMES = False


def main():
    if SIDE not in {"Left", "Right"}:
        raise ValueError('SIDE must be "Left" or "Right".')
    if DIGIT not in {"Thumb", "Index", "Middle", "Ring", "Pinky"}:
        raise ValueError("Choose Thumb, Index, Middle, Ring, or Pinky.")

    rig = bpy.context.view_layer.objects.active
    if rig is None or rig.type != "ARMATURE" or rig.mode != "EDIT":
        raise RuntimeError("Select the armature and enter Armature Edit Mode.")

    bones = rig.data.edit_bones
    selected = {bone.name for bone in bones if bone.select}
    if len(selected) not in (1, 3, 4):
        raise RuntimeError("Select one palm bone, three finger bones, or all four in one chain.")

    roots = [bone for bone in bones if bone.name in selected and (
        bone.parent is None or bone.parent.name not in selected
    )]
    if len(roots) != 1:
        raise RuntimeError("The selected bones must share one chain root.")

    chain = roots
    while len(chain) < len(selected):
        children = [bone for bone in chain[-1].children if bone.name in selected]
        if len(children) != 1:
            break
        chain.append(children[0])
    if len(chain) != len(selected):
        raise RuntimeError("The selected bones must form a single parent-child chain.")

    suffix = SIDE[0]
    plan = []
    if len(chain) in (1, 4):
        palm = chain.pop(0)
        plan.append((palm.name, f"palm_{DIGIT.lower()}.{suffix}"))
    for index, bone in enumerate(chain, start=1):
        if MIXAMO_EXPORT_NAMES:
            name = f"mixamorig:{SIDE}Hand{DIGIT}{index}"
        else:
            name = f"{DIGIT.lower()}_{index:02d}.{suffix}"
        plan.append((bone.name, name))
    for old, new in plan:
        if old != new and bones.get(new) is not None:
            raise RuntimeError(f"Target bone already exists: {new}")

    meshes = [
        obj for obj in bpy.data.objects
        if obj.type == "MESH" and any(
            modifier.type == "ARMATURE" and modifier.object == rig
            for modifier in obj.modifiers
        )
    ]
    for obj in meshes:
        for old, new in plan:
            if old != new and obj.vertex_groups.get(old) and obj.vertex_groups.get(new):
                raise RuntimeError(f"{obj.name}: both {old} and {new} weight groups exist.")

    print(f"\n{rig.name} | {SIDE} {DIGIT} | {'preview' if DRY_RUN else 'apply'}")
    for old, new in plan:
        print(f"  {old} -> {new}")
    if DRY_RUN:
        return

    # Commit edits before renaming so Blender updates the armature's bindings.
    bpy.ops.object.mode_set(mode="OBJECT")
    try:
        for old, new in plan:
            if old == new:
                continue
            rig.data.bones[old].name = new
            for obj in meshes:
                group = obj.vertex_groups.get(old)
                if group is not None and obj.vertex_groups.get(new) is None:
                    group.name = new
    finally:
        bpy.ops.object.mode_set(mode="EDIT")


main()
