"""Make a seamless looping copy of the selected armature's active Action (Blender 5)."""

import math

import bpy
from bpy_extras import anim_utils
from mathutils import Quaternion


# Leave both as None to use the keyed range of the active Action slot.
START_FRAME = None
END_FRAME = None
BLEND_FRACTION = 0.22
SET_PLAYBACK_RANGE = True


def quaternion_samples(curves, samples, after_blend=False):
    groups = {}
    for curve, values in zip(curves, samples):
        if curve.data_path.endswith("rotation_quaternion"):
            groups.setdefault(curve.data_path, {})[curve.array_index] = values
    for group in groups.values():
        if set(group) != {0, 1, 2, 3}:
            continue
        channels = [group[index] for index in range(4)]
        previous = None
        for frame in range(len(channels[0])):
            q = Quaternion([channel[frame] for channel in channels])
            if after_blend:
                q.normalize()
            if previous is not None and q.dot(previous) < 0:
                q.negate()
            for channel, component in zip(channels, q):
                channel[frame] = component
            previous = q
        if after_blend:
            for channel in channels:
                channel[-1] = channel[0]


def blend_tail(values, blend_frames):
    """Match the opening value and velocity with a smooth correction at the tail."""
    opening_speed = values[1] - values[0]
    closing_speed = values[-1] - values[-2]
    shift = values[0] - values[-1]
    speed_shift = opening_speed - closing_speed
    start = len(values) - 1 - blend_frames
    for frame in range(start, len(values)):
        t = (frame - start) / blend_frames
        values[frame] += shift * (3 * t**2 - 2 * t**3)
        values[frame] += blend_frames * speed_shift * (t**3 - t**2)
    values[-1] = values[0]


def write_curve(curve, first, values, discrete, seam_speed):
    for modifier in list(curve.modifiers):
        curve.modifiers.remove(modifier)
    points = curve.keyframe_points
    points.clear()
    points.add(len(values))
    last = len(values) - 1
    for i, (key, value) in enumerate(zip(points, values)):
        frame = first + i
        key.co = (frame, value)
        if discrete:
            key.interpolation = "CONSTANT"
            continue
        slope = seam_speed if i in (0, last) else (values[i + 1] - values[i - 1]) / 2
        key.interpolation = "BEZIER"
        key.handle_left_type = key.handle_right_type = "FREE"
        key.handle_left = (frame - 1 / 3, value - slope / 3)
        key.handle_right = (frame + 1 / 3, value + slope / 3)
    curve.update()
    curve.modifiers.new("CYCLES")


def main():
    rig = bpy.context.view_layer.objects.active
    if rig is None or rig.type != "ARMATURE":
        raise RuntimeError("Select the FPS armature first.")
    data = rig.animation_data
    if not data or not data.action or not data.action_slot or data.use_tweak_mode:
        raise RuntimeError("Assign the Action in the Action Editor and exit NLA Tweak Mode.")
    if not 0 < BLEND_FRACTION <= 0.5:
        raise RuntimeError("BLEND_FRACTION must be greater than zero and at most 0.5.")

    source = data.action
    source_slot = data.action_slot
    bag = anim_utils.action_get_channelbag_for_slot(source, source_slot)
    curves = list(bag.fcurves) if bag else []
    curves = [curve for curve in curves if curve.keyframe_points or curve.sampled_points]
    if not curves:
        raise RuntimeError("The active Action slot has no animation curves to loop.")
    if any(curve.sampled_points for curve in curves):
        raise RuntimeError("Convert sampled curves to keyframes before running this script.")
    first = START_FRAME if START_FRAME is not None else math.floor(min(c.range()[0] for c in curves))
    last = END_FRAME if END_FRAME is not None else math.ceil(max(c.range()[1] for c in curves))
    if not isinstance(first, int) or not isinstance(last, int) or last - first < 4:
        raise RuntimeError("Use integer start and end frames at least four frames apart.")
    blend_frames = min(last - first - 1, max(3, round((last - first) * BLEND_FRACTION)))
    samples = [[curve.evaluate(frame) for frame in range(first, last + 1)] for curve in curves]
    quaternion_samples(curves, samples)
    seam_speeds = [values[1] - values[0] for values in samples]
    discrete_channels = []
    for curve, values in zip(curves, samples):
        try:
            discrete = isinstance(rig.path_resolve(curve.data_path), (bool, int))
        except ValueError:
            discrete = False
        discrete_channels.append(discrete)
        if discrete:
            values[-1] = values[0]
        else:
            blend_tail(values, blend_frames)
    quaternion_samples(curves, samples, after_blend=True)

    loop = source.copy()
    loop.name = f"{source.name} - Loop"
    loop.use_fake_user = True
    try:
        slot = next(slot for slot in loop.slots if slot.identifier == source_slot.identifier)
        loop_bag = anim_utils.action_get_channelbag_for_slot(loop, slot)
        for curve, values, discrete, seam_speed in zip(curves, samples, discrete_channels, seam_speeds):
            destination = loop_bag.fcurves.find(curve.data_path, index=curve.array_index)
            write_curve(destination, first, values, discrete, seam_speed)
        loop.use_frame_range = True
        loop.frame_start, loop.frame_end = first, last
        loop.use_cyclic = True
    except Exception:
        bpy.data.actions.remove(loop)
        raise

    source.use_fake_user = True
    data.action = loop
    data.action_slot = slot
    scene = bpy.context.scene
    if SET_PLAYBACK_RANGE:
        # The closing frame duplicates the first pose. Play it only once at the seam.
        scene.frame_start, scene.frame_end = first, last - 1
    scene.frame_set(first)
    print(f'Created "{loop.name}" ({first}–{last}), with a {blend_frames}-frame closing blend.')


if __name__ == "__main__":
    main()
