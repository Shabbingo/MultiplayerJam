"""Let a weighted sleeve follow forearm bend independently of the wrist."""

import bpy

DRY_RUN = True
FOREARM_DRIVER = ""                     # Forearm bone that bends at the elbow
SLEEVE_BONES = ("",)                    # Sleeve root first, then its sleeve bones
SLEEVE_MESH = ""                        # Name of the mesh that contains the sleeve
REMOVE_FROM_SLEEVE = ()                 # Exact hand and twist bone names, if weighted


def main():
    rig = bpy.context.view_layer.objects.active
    if rig is None or rig.type != "ARMATURE" or rig.mode != "OBJECT":
        raise RuntimeError("Select the armature and switch to Object Mode.")
    if not FOREARM_DRIVER or not SLEEVE_MESH or not SLEEVE_BONES or not all(SLEEVE_BONES):
        raise RuntimeError("Fill in FOREARM_DRIVER, SLEEVE_BONES, and SLEEVE_MESH.")

    sleeve_names = set(SLEEVE_BONES)
    remove_names = set(REMOVE_FROM_SLEEVE)
    if len(sleeve_names) != len(SLEEVE_BONES) or sleeve_names & remove_names:
        raise RuntimeError("Use unique sleeve names and keep them out of REMOVE_FROM_SLEEVE.")
    if FOREARM_DRIVER in sleeve_names or FOREARM_DRIVER in remove_names:
        raise RuntimeError("The forearm driver must be separate from the sleeve and twist bones.")

    bones = rig.data.bones
    for name in sleeve_names | remove_names | {FOREARM_DRIVER}:
        if bones.get(name) is None:
            raise RuntimeError(f"Bone not found on {rig.name}: {name}")

    root = bones[SLEEVE_BONES[0]]
    driver = bones[FOREARM_DRIVER]
    if root in driver.parent_recursive:
        raise RuntimeError("The forearm driver cannot be below the sleeve root.")
    if any(bones[name] not in root.children_recursive for name in SLEEVE_BONES[1:]):
        raise RuntimeError("Put the sleeve root first, then list only bones below it.")
    if any(bone.name in remove_names for bone in driver.parent_recursive):
        raise RuntimeError("Pick a driver outside the hand/twist bone hierarchy.")

    mesh = bpy.context.scene.objects.get(SLEEVE_MESH)
    if mesh is None or mesh.type != "MESH" or not any(
        mod.type == "ARMATURE" and mod.object == rig for mod in mesh.modifiers
    ):
        raise RuntimeError("SLEEVE_MESH must be a mesh bound to the selected armature.")

    groups = {group.index: group for group in mesh.vertex_groups}
    plan = []
    sleeve_count = 0
    for vertex in mesh.data.vertices:
        weights = {
            item.group: item.weight for item in vertex.groups
            if item.weight > 0.0 and item.group in groups
        }
        sleeve = {i: w for i, w in weights.items() if groups[i].name in sleeve_names}
        if not sleeve:
            continue
        sleeve_count += 1
        removed = [i for i in weights if groups[i].name in remove_names]
        if not removed:
            continue
        total = sum(sleeve.values())
        extra = sum(weights[i] for i in removed)
        plan.append((vertex.index, removed, {
            i: min(1.0, w + extra * w / total) for i, w in sleeve.items()
        }))

    old_parent = root.parent.name if root.parent else "(none)"
    print(f"\n{'Preview' if DRY_RUN else 'Apply'} | {root.name}: {old_parent} -> {driver.name}")
    print(f"{mesh.name}: {sleeve_count} vertices already weighted to the sleeve.")
    print(f"{len(plan)} of them have hand/twist weights to redistribute.")
    if sleeve_count == 0:
        print("Assign sleeve weights first if you want the mesh to follow these bones.")
    if DRY_RUN:
        return

    if root.parent != driver:
        bpy.ops.object.mode_set(mode="EDIT")
        try:
            edit_root = rig.data.edit_bones[SLEEVE_BONES[0]]
            # A disconnected parent keeps the sleeve's existing rest position.
            edit_root.use_connect = False
            edit_root.parent = rig.data.edit_bones[FOREARM_DRIVER]
        finally:
            bpy.ops.object.mode_set(mode="OBJECT")

    for vertex, removed, replacement in plan:
        for index in removed:
            groups[index].remove([vertex])
        for index, weight in replacement.items():
            groups[index].add([vertex], weight, "REPLACE")


main()
