"""Measure the stock 48-7S Spark emitter and a widening exhaust corridor against the flown geometry."""

from math import ceil, radians, tan

from mathutils import Vector
from mathutils.bvhtree import BVHTree


# KSP 1.12.5 resources.assets, fx_exhaustFlame_yellow_tiny_Z. The effect spawns
# .20 m down the thrust transform, in an axially scaled sphere centered another
# .35 m downstream with .50 m axial half-length. The longest-lived (.25 s)
# particle travels up to 12.5 m at 50 m/s before stock velocity damping. A
# 2.0 m starting sprite is scaled by at most .19249. Its billboard corner is
# at most .273 m from its centre, including the emitter's transverse radius.
SPARK_RADIUS = .275
SPARK_START = .05
SPARK_LENGTH = 13.55
GIMBAL = 3.0
GIMBAL_RADIUS = .021  # less than .4 m from the stock gimbal pivot to the bell exit
# An additional reserved volume around the nozzle allows jet expansion, attitude
# error and clearance to both the steelwork and the cargo on a sloping approach.
EXHAUST_HALF_ANGLE = 20.
GUARD_RADIUS = .25
GUARD_SLOPE = tan(radians(EXHAUST_HALF_ANGLE + GIMBAL))


def tree_for(geometry, pieces, start_plane=None):
    vertices, triangles = geometry.mesh(pieces, colliders=True)
    if start_plane:
        tip, axis, low = start_plane
        axial = [(p - tip).dot(axis) for p in vertices]
        triangles = [f for f in triangles if max(axial[i] for i in f) >= low]
        if not triangles:
            return None
    return BVHTree.FromPolygons(vertices, triangles, all_triangles=True)


def line_margin(tree, tip, axis, first, last, radius, slope, step):
    # Distance to a triangle mesh varies by at most the distance travelled.
    # Subtract that bound plus the change in cone radius between neighbouring
    # sample centres. This covers the complete interval, including triangle faces.
    if tree is None:
        return float("inf")
    count = ceil((last - first) / step)
    spacing = (last - first) / count
    smallest = float("inf")
    for n in range(count + 1):
        s = first + spacing * n
        distance = tree.find_nearest(tip + axis * s)[3]
        smallest = min(smallest, distance - (radius + slope * max(0, s)))
    return smallest - spacing * .5 * (1 + slope)


def clearances(geometry, engines, structure, cargo, release_height, grades, pose, ground):
    moving_payload = tree_for(geometry, cargo) if release_height else None
    fixed = [float("inf"), float("inf")]
    carried = [float("inf"), float("inf")]
    for engine in engines:
        # A nozzle may only occupy its own exhaust entry plane. Include the other
        # three complete stock engines, every brace, stock port and solar panel.
        neighbours = [*structure, *(e for e in engines if e is not engine)]
        [(tip, axis)] = geometry.local(engine.kind)[2]
        mat = pose(engine)
        tip = mat @ tip
        axis = (mat.to_3x3() @ axis).normalized()
        # Check actual particle bounds, also upstream of the nominal emitter.
        # The nozzle is unconditionally a keep-out zone for foreign hardware.
        for j, (first, last, radius, slope) in enumerate((
            (SPARK_START, SPARK_LENGTH, SPARK_RADIUS+GIMBAL_RADIUS, tan(radians(GIMBAL))),
            (0, SPARK_LENGTH, GUARD_RADIUS+GIMBAL_RADIUS, GUARD_SLOPE)
        )):
            # Hardware wholly behind the nozzle is outside the actual firing
            # volume. A billboard can protrude its full radius upstream. The
            # conical guard is a disk swept downstream, with .04 m allowance
            # for gimbal displacement and tilt of its starting plane.
            plane = tip, axis, first - (radius if j == 0 else .04)
            cage = tree_for(geometry, neighbours, plane)
            payload = moving_payload if release_height else tree_for(geometry, cargo, plane)
            fixed[j] = min(fixed[j], line_margin(cage, tip, axis, first, last, radius, slope, .034))
            for east, north in grades:
                path = Vector((east, north, 1))
                nsteps = max(1, ceil(release_height / .075))
                gap = release_height / nsteps
                for n in range(nsteps + 1):
                    p = tip + path * (gap*n)
                    # Check all the way beyond the floor, including the broadest
                    # possible conical section which can still touch a vertex above grade.
                    end = min(last, (p.z - ground + radius) / (-axis.z - slope))
                    if end <= first:
                        continue
                    step = .04 if release_height else .025
                    d = line_margin(payload, p, axis, first, end, radius, slope, step)
                    carried[j] = min(carried[j], d - gap*.5*path.length)
    return (*fixed, *carried)
