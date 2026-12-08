import re
import bpy

DRY_RUN = True

HAND_BONE = re.compile(
    r"(?:palm_(?:thumb|index|middle|ring|pinky)|"
    r"(?:thumb|index|middle|ring|pinky)_0[1-3])\.[LR]"
    r"|mixamorig:(?:Left|Right)Hand(?:Thumb|Index|Middle|Ring|Pinky)[1-3]"
)


def main():
    if bpy.context.mode != "OBJECT":
        raise RuntimeError("Switch to Object Mode first.")

    meshes = [obj for obj in bpy.context.selected_objects if obj.type == "MESH"]
    if not meshes:
        raise RuntimeError("Select the hand mesh or meshes first.")

    for mesh in meshes:
        armatures = {
            mod.object for mod in mesh.modifiers
            if mod.type == "ARMATURE" and mod.object
        }
        if len(armatures) != 1:
            print(f"{mesh.name}: skipped; expected exactly one Armature target.")
            continue

        rig = next(iter(armatures))
        matching = [
            bone for bone in rig.data.bones if HAND_BONE.fullmatch(bone.name)
        ]
        if not matching:
            print(f"{mesh.name}: no matching palm or finger bones on {rig.name}.")
            continue

        print(f"\n{mesh.name} -> {rig.name}")
        for bone in matching:
            if not bone.use_deform:
                print(f"  Skipped {bone.name}: Deform is off.")
            elif mesh.vertex_groups.get(bone.name) is None:
                print(f"  {'Would create' if DRY_RUN else 'Creating'} {bone.name}")
                if not DRY_RUN:
                    mesh.vertex_groups.new(name=bone.name)


main()
