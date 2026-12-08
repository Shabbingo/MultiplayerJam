"""Add keyframeable FPS wrist and elbow controls to the wizard armature."""

import math

import bpy
from mathutils import Vector


CONTROL_COLLECTION = "FPS Controls"
MECHANISM_COLLECTION = "FPS IK Mechanism"
MASTER = "FPS_Hands"


def arm_bones(rig, side):
    suffix = side.lower()
    names = [f"{prefix}_{suffix}" for prefix in ("upperarm", "lowerarm", "hand")]
    upper, lower, hand = (rig.data.bones.get(name) for name in names)
    if not all((upper, lower, hand)) or lower.parent != upper or hand.parent != lower:
        raise RuntimeError(f"Expected {names[0]} → {names[1]} → {names[2]}.")
    if any(rig.pose.bones[name].constraints for name in names):
        raise RuntimeError(f"The {side} arm already has pose constraints.")
    return upper, lower, hand


def make_control(rig, name, head, tail, collection, parent=None, roll_axis=None):
    bone = rig.data.edit_bones.new(name)
    bone.head, bone.tail = head, tail
    bone.use_deform = False
    bone.parent = parent
    if roll_axis is not None:
        bone.align_roll(roll_axis)
    collection.assign(bone)
    return bone


def calibrate_pole(rig, constraint, wrist, upper_name, lower_name, base, reach, bend):
    # Test with a small bend even when the imported reference arm is straight.
    wrist_matrix = wrist.matrix.copy()
    bent_matrix = wrist_matrix.copy()
    bent_matrix.translation = base + (wrist_matrix.translation - base) * 0.91
    wrist.matrix = bent_matrix
    bpy.context.view_layer.update()
    shoulder = rig.pose.bones[upper_name]
    elbow = rig.pose.bones[lower_name]

    def score(angle):
        constraint.pole_angle = angle
        bpy.context.view_layer.update()
        vector = elbow.head - shoulder.head
        perpendicular = vector - reach * vector.dot(reach)
        return perpendicular.dot(bend)

    try:
        increment = math.tau / 24
        angle = max((i * increment - math.pi for i in range(24)), key=score)
        for step in (increment / 4, increment / 16, increment / 64):
            choices = (max(-math.pi, min(math.pi, angle + i * step)) for i in range(-4, 5))
            angle = max(choices, key=score)
        constraint.pole_angle = angle
    finally:
        wrist.matrix = wrist_matrix
        bpy.context.view_layer.update()


def add_sleeve_follow(rig, mechanism):
    """Give each robe bone the elbow-to-wrist frame used by the Unity viewmodel."""
    installed = [rig.data.bones.get(f"MCH_FPS_SleeveOffset.{side}") for side in ("L", "R")]
    if all(installed):
        return
    if any(installed):
        raise RuntimeError("Only one sleeve follow is installed. Restore both sides before running again.")

    bpy.ops.object.mode_set(mode="EDIT")
    try:
        for side in ("L", "R"):
            elbow = rig.data.edit_bones[f"lowerarm_{side.lower()}"].head.copy()
            wrist = rig.data.edit_bones[f"hand_{side.lower()}"].head.copy()
            robe = rig.data.edit_bones[f"RobeArmMiddle.{side}"]
            # Connected children cannot take the cuff's position from its constraint.
            robe.use_connect = False
            up = Vector((0, 0, 1))
            size = (wrist - elbow).length
            anchor = make_control(rig, f"MCH_FPS_SleeveAnchor.{side}", elbow,
                                  elbow + up * size, mechanism)
            down = elbow - up * size
            make_control(rig, f"MCH_FPS_SleeveDown.{side}", down,
                         down + up * size * 0.3, mechanism, anchor)
            frame = make_control(rig, f"MCH_FPS_SleeveFrame.{side}", elbow,
                                 wrist, mechanism, anchor, up)
            make_control(rig, f"MCH_FPS_SleeveOffset.{side}", robe.head.copy(),
                         robe.tail.copy(), mechanism, frame,
                         robe.matrix.to_3x3().col[2].copy())
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")

    for side in ("L", "R"):
        anchor = rig.pose.bones[f"MCH_FPS_SleeveAnchor.{side}"]
        locate = anchor.constraints.new("COPY_LOCATION")
        locate.target, locate.subtarget = rig, f"lowerarm_{side.lower()}"
        locate.target_space = locate.owner_space = "POSE"

        frame = rig.pose.bones[f"MCH_FPS_SleeveFrame.{side}"]
        aim = frame.constraints.new("DAMPED_TRACK")
        aim.target, aim.subtarget = rig, f"hand_{side.lower()}"
        aim.track_axis = "TRACK_Y"
        roll = frame.constraints.new("LOCKED_TRACK")
        roll.target, roll.subtarget = rig, f"MCH_FPS_SleeveDown.{side}"
        roll.lock_axis = "LOCK_Y"
        roll.track_axis = "TRACK_NEGATIVE_Z"

        follow = rig.pose.bones[f"RobeArmMiddle.{side}"].constraints.new("COPY_TRANSFORMS")
        follow.name = "FPS sleeve follow"
        follow.target, follow.subtarget = rig, f"MCH_FPS_SleeveOffset.{side}"
        follow.target_space = follow.owner_space = "POSE"


def add_forearm_roll(rig, controls):
    names = [f"FPS_ForearmRoll.{side}" for side in ("L", "R")]
    present = [name in rig.data.bones for name in names]
    if all(present):
        return
    if any(present):
        raise RuntimeError("Only one forearm roll control is installed.")

    for side in ("L", "R"):
        if f"forearm_{side}_001" not in rig.data.bones:
            raise RuntimeError(f"Missing the {side} forearm twist bone.")

    bpy.ops.object.mode_set(mode="EDIT")
    try:
        for side, name in zip(("L", "R"), names):
            helper = rig.data.edit_bones[f"MCH_FPS_Lower.{side}"]
            axis = (helper.tail - helper.head).normalized()
            center = helper.head.lerp(helper.tail, 0.52)
            center += Vector((0, 0, helper.length * 0.28))
            make_control(rig, name, center, center + axis * helper.length * 0.38,
                         controls, helper, helper.matrix.to_3x3().col[2].copy())
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")

    for side, name in zip(("L", "R"), names):
        roll = rig.pose.bones[name]
        roll.rotation_mode = "XYZ"
        roll.lock_location = roll.lock_scale = (True,) * 3
        roll.lock_rotation = (True, False, True)
        roll.color.palette = "THEME04" if side == "L" else "THEME03"
        lower, twist, hand = f"lowerarm_{side.lower()}", f"forearm_{side}_001", f"hand_{side.lower()}"

        # The twist bone inherits the elbow's share. The wrist's absolute IK
        # rotation replaces that inheritance, so it takes the full roll.
        for driven, amount in ((lower, 0.35), (twist, 0.65), (hand, 1.0)):
            rotation = rig.pose.bones[driven].constraints.new("COPY_ROTATION")
            rotation.name = "FPS distributed forearm roll"
            rotation.target, rotation.subtarget = rig, name
            rotation.target_space = "LOCAL"
            rotation.owner_space = "CUSTOM"
            rotation.space_object, rotation.space_subtarget = rig, f"MCH_FPS_Lower.{side}"
            rotation.mix_mode = "BEFORE"
            rotation.use_x = rotation.use_z = False
            rotation.influence = amount

    for mesh in rig.children_recursive:
        if mesh.type != "MESH" or not any(name in mesh.vertex_groups for name in ("hand_l", "hand_r")):
            continue
        for modifier in mesh.modifiers:
            if modifier.type == "ARMATURE" and modifier.object == rig:
                modifier.use_deform_preserve_volume = True


def add_hand_aim(rig, controls, default_influence):
    names = [f"FPS_HandAim.{side}" for side in ("L", "R")]
    present = [name in rig.data.bones for name in names]
    if all(present):
        return
    if any(present):
        raise RuntimeError("Only one hand aim target is installed.")

    bpy.ops.object.mode_set(mode="EDIT")
    try:
        master = rig.data.edit_bones[MASTER]
        for side, name in zip(("L", "R"), names):
            hand = rig.data.edit_bones[f"hand_{side.lower()}"]
            forearm = rig.data.edit_bones[f"MCH_FPS_Lower.{side}"]
            length = forearm.length
            direction = (hand.tail - hand.head).normalized()
            target = hand.head + direction * length * 0.85
            make_control(rig, name, target, target + direction * length * 0.20,
                         controls, master)
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")

    for side, name in zip(("L", "R"), names):
        target = rig.pose.bones[name]
        target.lock_rotation = target.lock_scale = (True,) * 3
        target.color.palette = "THEME04" if side == "L" else "THEME03"
        target["Aim Influence"] = default_influence
        target.id_properties_ui("Aim Influence").update(
            min=0.0, max=1.0, soft_min=0.0, soft_max=1.0,
            description="0 uses manual wrist rotation. 1 points the hand at this target.",
        )
        aim = rig.pose.bones[f"hand_{side.lower()}"].constraints.new("DAMPED_TRACK")
        aim.name = "FPS hand aim"
        aim.target, aim.subtarget = rig, name
        aim.track_axis = "TRACK_Y"
        driver = aim.driver_add("influence").driver
        driver.type = "AVERAGE"
        variable = driver.variables.new()
        variable.type = "SINGLE_PROP"
        variable.targets[0].id = rig
        variable.targets[0].data_path = target.path_from_id() + '["Aim Influence"]'


def main():
    rig = bpy.context.view_layer.objects.active
    if rig is None or rig.type != "ARMATURE" or rig.mode != "OBJECT":
        raise RuntimeError("Select rig_FirstPersonArms in Object Mode and run the script again.")
    if rig.data.users != 1:
        raise RuntimeError("Make this armature data single-user before adding controls.")
    if any(f"RobeArmMiddle.{side}" not in rig.data.bones for side in ("L", "R")):
        raise RuntimeError("This script expects the first-person robe armature with both RobeArmMiddle bones.")
    if MASTER in rig.data.bones:
        mechanism = rig.data.collections.get(MECHANISM_COLLECTION)
        controls = rig.data.collections.get(CONTROL_COLLECTION)
        if mechanism is None or controls is None:
            raise RuntimeError("The installed FPS rig is missing a bone collection.")
        add_sleeve_follow(rig, mechanism)
        add_forearm_roll(rig, controls)
        add_hand_aim(rig, controls, default_influence=0.0)
        mechanism.is_visible = False
        bpy.ops.object.mode_set(mode="POSE")
        print("FPS controls updated. Set Aim Influence on each hand aim target to enable it.")
        return
    if any(name.startswith(("FPS_", "MCH_FPS_")) for name in rig.data.bones.keys()):
        raise RuntimeError("This armature has an incomplete FPS rig.")

    arms = {}
    for side in ("L", "R"):
        upper, lower, hand = arm_bones(rig, side)
        base, elbow, wrist = (bone.head_local.copy() for bone in (upper, lower, hand))
        axis = (wrist - base).normalized()
        bend = elbow - base
        bend -= axis * bend.dot(axis)
        if bend.length < (wrist - base).length * 0.03:
            down = Vector((0, 0, -1))
            bend = down - axis * down.dot(axis)
        arms[side] = (upper.name, lower.name, hand.name, base, elbow, wrist, axis, bend.normalized())

    controls = rig.data.collections.get(CONTROL_COLLECTION) or rig.data.collections.new(CONTROL_COLLECTION)
    mechanism = rig.data.collections.get(MECHANISM_COLLECTION) or rig.data.collections.new(MECHANISM_COLLECTION)
    bpy.ops.object.mode_set(mode="EDIT")
    try:
        left, right = (arms[side][3] for side in ("L", "R"))
        center = (left + right) * 0.5
        span = (left - right).length
        master = make_control(rig, MASTER, center, center + Vector((0, 0, span * 0.5)), controls)
        for side, (upper_name, lower_name, hand_name, base, elbow, wrist, _, bend) in arms.items():
            upper, lower, hand = (rig.data.edit_bones[name] for name in (upper_name, lower_name, hand_name))
            upper_roll, lower_roll, hand_roll = (bone.matrix.to_3x3().col[2].copy() for bone in (upper, lower, hand))
            size = (wrist - base).length
            make_control(rig, f"FPS_Wrist.{side}", wrist,
                         wrist + (hand.tail - hand.head).normalized() * size * 0.24,
                         controls, master, hand_roll)
            pole = elbow + bend * size * 0.85
            make_control(rig, f"FPS_Elbow.{side}", pole, pole + Vector((0, 0, size * 0.16)), controls, master)

            # The wizard's deform bones end halfway along each limb segment.
            # Use joint-to-joint helpers so Blender's IK reaches the actual wrist.
            helper = make_control(rig, f"MCH_FPS_Upper.{side}", base, elbow, mechanism, upper.parent, upper_roll)
            forearm = make_control(rig, f"MCH_FPS_Lower.{side}", elbow, wrist, mechanism, helper, lower_roll)
            forearm.use_connect = True
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")

    for side, (upper_name, lower_name, hand_name, base, _, _, axis, bend) in arms.items():
        wrist_name, pole_name = f"FPS_Wrist.{side}", f"FPS_Elbow.{side}"
        upper_helper, lower_helper = f"MCH_FPS_Upper.{side}", f"MCH_FPS_Lower.{side}"
        wrist = rig.pose.bones[wrist_name]
        wrist.rotation_mode = "XYZ"
        wrist.lock_scale = (True,) * 3
        wrist.color.palette = "THEME04" if side == "L" else "THEME03"
        pole = rig.pose.bones[pole_name]
        pole.lock_rotation = pole.lock_scale = (True,) * 3
        pole.color.palette = wrist.color.palette
        rig.pose.bones[upper_helper].ik_stretch = 0.0
        rig.pose.bones[lower_helper].ik_stretch = 0.0
        ik = rig.pose.bones[lower_helper].constraints.new("IK")
        ik.name = "FPS wrist reach"
        ik.target, ik.subtarget = rig, wrist_name
        ik.pole_target, ik.pole_subtarget = rig, pole_name
        ik.chain_count = 2
        ik.use_stretch = False
        ik.iterations = 64
        for driven, driver in ((upper_name, upper_helper), (lower_name, lower_helper), (hand_name, wrist_name)):
            rotation = rig.pose.bones[driven].constraints.new("COPY_ROTATION")
            rotation.name = "FPS control rotation"
            rotation.target, rotation.subtarget = rig, driver
            rotation.target_space = rotation.owner_space = "POSE"
        calibrate_pole(rig, ik, wrist, upper_helper, lower_helper, base, axis, bend)

    add_sleeve_follow(rig, mechanism)
    add_forearm_roll(rig, controls)
    add_hand_aim(rig, controls, default_influence=1.0)
    mechanism.is_visible = False
    controls.is_visible = True
    rig.pose.bones[MASTER].lock_scale = (True,) * 3
    rig.pose.bones[MASTER].color.palette = "THEME02"
    rig.show_in_front = True
    bpy.ops.object.mode_set(mode="POSE")
    bpy.ops.pose.select_all(action="DESELECT")
    print("FPS controls ready. Move wrists and elbows with G, roll the forearms on local Y, and key with I.")


if __name__ == "__main__":
    main()
