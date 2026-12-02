"""Export the approved Jamestown expansion's evaluated Blender meshes to custom-only KSP Mu.

blender -b 'Jamestown expansion.blend' --python tools/blender_expansion_parts.py -- --from-scene
blender -b --python tools/blender_expansion_parts.py -- --ksp-root /path/to/KSP
"""

from pathlib import Path
import argparse
from collections import defaultdict
from math import cos, sin, pi
import re
import struct
import sys
import zlib

import bpy
from mathutils import Matrix, Vector, Quaternion

sys.path.insert(0, str(Path(__file__).resolve().parent))
import expansion_parts as flight
from models import Surface, node, box_collider, hull_collider, animate_transform
from vendor import mu

KEYS = {
    "hall": "Power hall • Sea Dragon",
    "deck": "Power hall • four-engine",
    "hub": "Junction •",
    "tower": "Utility tower •",
    "passage": "Transfer passage •",
    "bridge": "Transfer collar •",
    "elbow": "Rear passage •",
    "lab": "Laboratory •",
    "mover": "Surface transporter •",
    "hoist": "Mobile lifting jib •",
    "rack": "Expedition battery rack •",
    "traction": "Enclosed traction pack •",
    "shroud": "Sea Dragon • proposed cutaway",
}
NATIVE = ("Clamp-O-Tron /", "Clamp-O-Tron Jr. /", "Spark /", "OX-STAT /", "RoveMax M1","Z-4K /","Rockomax adapter /")


def ancestor(obj, text):
    while obj:
        if obj.name.startswith(text):
            return obj
        obj = obj.parent
    return None


def texture(folder, name, mat):
    size = 128

    def srgb(x):
        return round(
            255 * (12.92 * x if x <= 0.0031308 else 1.055 * x ** (1 / 2.4) - 0.055)
        )

    rgb = [srgb(c) for c in mat.diffuse_color[:3]]
    data = bytearray()
    for y in range(size):
        data.append(0)
        for x in range(size):
            f = 1
            if name in ("Blanket", "Quilt", "Ceramic", "Pewter", "Graphite", "Ochre"):
                f = 1 + (((x * 13 ^ y * 31) % 17) / 16 - 0.5) * 0.045
            if name in ("Blanket", "Quilt"):
                seam = min(abs(sin((x + y) * pi / 32)), abs(sin((x - y) * pi / 32)))
                f *= 0.83 + 0.19 * seam
            data.extend(min(255, max(0, round(c * f))) for c in rgb)

    def chunk(t, x):
        return (
            struct.pack(">I", len(x))
            + t
            + x
            + struct.pack(">I", zlib.crc32(t + x) & 0xFFFFFFFF)
        )

    (folder / ("JT" + name + ".png")).write_bytes(
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", struct.pack(">2I5B", size, size, 8, 2, 0, 0, 0))
        + chunk(b"IDAT", zlib.compress(data, 9))
        + chunk(b"IEND", b"")
    )


def material(model, name):
    tex = mu.MuTexture()
    tex.name, tex.type = "JT" + name, 0
    ref = mu.MuMatTex()
    ref.index = len(model.textures)
    ref.scale, ref.offset = (1, 1), (0, 0)
    m = mu.MuMaterial()
    m.name = "Jamestown " + name
    m.shaderName = "KSP/Specular"
    m.textureProperties["_MainTex"] = ref
    m.colorProperties["_SpecColor"] = (0.2, 0.2, 0.2, 1)
    m.floatProperties2["_Shininess"] = 0.2
    if name == "Lamp":
        m.shaderName = "KSP/Emissive/Diffuse"
        m.textureProperties["_Emissive"] = ref
        m.colorProperties["_EmissiveColor"] = (0.9, 0.74, 0.50, 1)
    model.textures.append(tex)
    model.materials.append(m)
    return len(model.materials) - 1


class Geometry:
    def __init__(self, parent, model):
        self.parent, self.model = parent, model
        self.groups = {}

    def append(self, mname, positions, normals):
        if mname not in self.groups or len(self.groups[mname][0].verts) > 58000:
            mindex = next(
                (
                    i
                    for i, m in enumerate(self.model.materials)
                    if m.name == "Jamestown " + mname
                ),
                None,
            )
            if mindex is None:
                mindex = material(self.model, mname)
            piece = node(
                "WorkLightLenses"
                if mname == "Lamp"
                else mname + " surface " + str(len(self.parent.children))
            )
            piece.shared_mesh = mu.MuMesh()
            piece.shared_mesh.submeshes = [[]]
            piece.renderer = mu.MuRenderer()
            piece.renderer.materials = [mindex]
            self.parent.children.append(piece)
            self.groups[mname] = (piece.shared_mesh, {})
        mesh, indices = self.groups[mname]
        face = []
        major = max(range(3), key=lambda i: abs(sum(n[i] for n in normals)))
        axes = ((1, 2), (0, 2), (0, 1))[major]
        for p, n in zip(positions, normals):
            uv = (p[axes[0]] * 1.35, p[axes[1]] * 1.35)
            key = tuple(round(float(v), 6) for v in (*p, *n, *uv))
            if key not in indices:
                indices[key] = len(mesh.verts)
                mesh.verts.append(tuple(p))
                mesh.normals.append(tuple(n))
                mesh.uvs.append(uv)
            face.append(indices[key])
        if len(set(face)) == 3:
            mesh.submeshes[0].append(tuple(face))


def approved(name):
    for ob in bpy.data.objects:
        if not ob.parent and ob.name.startswith(KEYS[name]):
            return ob
    raise ValueError("Missing approved " + name + " assembly")


def convex(parent, name, verts, triangles):
    collider = node(name + " solid")
    collider.collider = mu.MuColliderMesh(True)
    collider.collider.isTrigger = 0
    collider.collider.convex = 1
    geom = mu.MuMesh()
    geom.verts = [tuple(v) for v in verts]
    geom.submeshes = [triangles]
    collider.collider.mesh = geom
    parent.children.append(collider)


def lower_support(parent, z, r, h, n=24):
    hull_collider(parent, [(z, r), (z + h, r)], n)


def spotlight(parent, position, aim, reach, spread):
    rotation = Vector((0, 1, 0)).rotation_difference(Vector(aim).normalized())
    light = node("workLamp", position, tuple(rotation))
    light.light = mu.MuLight()
    light.light.type = 0
    light.light.color = (1, 0.90, 0.76, 1)
    light.light.intensity = 1.35
    light.light.range = reach
    light.light.spotAngle = spread
    light.light.cullingMask = 0x828001
    parent.children.append(light)


def write(kind, ref, folder):
    if kind in (flight.FRAME, flight.MOVER):
        from blender_jamestown_expansion import fit_saved_lift_bearings, fit_saved_foot_spread, fit_saved_mover_seats

        fit_saved_lift_bearings(ref)
        if kind == flight.FRAME:
            fit_saved_foot_spread(ref)
        else:
            fit_saved_mover_seats(ref)
        bpy.context.view_layer.update()
    ground = flight.ORIGIN_Z[kind]
    model = mu.Mu(kind)
    model.obj = root = node(kind)
    model.textures = []
    model.materials = []
    base = root
    origin = Matrix.Translation((0, 0, ground))
    groups = {}
    hinge = None
    moving = None
    ballast = None
    if kind == flight.HALL:
        hinge_ob = next(c for c in ref.children if c.name.startswith("Boarding stair"))
        pivot = hinge_ob.location.copy()
        q = Quaternion((1, 0, 0), -125 * pi / 180)
        hinge = node("BoardingStair", tuple(pivot - Vector((0, 0, ground))), tuple(q))
        root.children.append(hinge)
        clip = mu.MuClip()
        clip.name = "FAMExpansionStairs"
        clip.lbCenter = (0, 0, 0)
        clip.lbSize = (7, 7, 5)
        clip.wrapMode = 0
        # The released position is the exact approved seven-tread geometry. Zero is stowed for transport.
        angles = [-125 * pi / 180 * (1 - i / 12) / 2 for i in range(13)]
        animate_transform(
            clip,
            "BoardingStair",
            "Rotation",
            "xyzw",
            [(-sin(a), 0, 0, cos(a)) for a in angles],
            2.8,
        )
        root.animation = mu.MuAnimation()
        root.animation.clips, root.animation.clip, root.animation.autoPlay = (
            [clip],
            "",
            0,
        )
    if kind in (flight.MOVER, flight.HOIST):
        joints = node("JointParent")
        root.children.append(joints)
        q = Quaternion((1, 0, 0), -pi / 2)
        b = node("BottomJoint", rotation=tuple(q))
        m = node("TopJoint", rotation=tuple(q))
        joints.children.extend((b, m))
        base = node("Chassis", rotation=tuple(q.inverted()))
        moving = node("LiftPlate" if kind == flight.MOVER else "HookCarriage", rotation=tuple(q.inverted()))
        b.children.append(base)
        m.children.append(moving)
    if kind == flight.HOIST:
        ballast = node("SlidingCounterweight")
        root.children.append(ballast)
        clip = mu.MuClip()
        clip.name = "FAMYardCounterweight"
        clip.lbCenter = (0, 0, 0)
        clip.lbSize = (6, 8, 6)
        clip.wrapMode = 0
        # Unity local Z points aft along the ballast rails.
        animate_transform(clip, "SlidingCounterweight", "Position", "z",
                          [(0,), (flight.HOIST_COUNTERWEIGHT_TRAVEL,)], 4.5)
        root.animation = mu.MuAnimation()
        root.animation.clips, root.animation.clip, root.animation.autoPlay = [clip], "", 0
    deps = bpy.context.evaluated_depsgraph_get()
    source_inv = ref.matrix_world.inverted()
    counts = defaultdict(int)
    blockers = (
        "Pressure bulkhead /",
        "Underfloor equipment rack",
        "Leveling shoe",
        "Sliding piston",
        "Jack cylinder",
        "Spark mounting flange",
        "Exterior hatch",
        "Hatch platform",
        "Perforated tread",
        "Sill",
        "Stair stringer",
        "Lift bearing",
        "Raised load pad",
        "Bogie girder",
        "Lifting table",
        "Crossmember",
        "Traction power enclosure",
        "RoveMax suspension seat",
        "Passage foot",
        "Passage support",
        "Passage leveling leg",
        "End bulkhead",
        "Service keel",
        "Tubular load path",
        "Outrigger",
        "Descent propellant tank",
        "Load-pad clevis",
        "Handling hardpoint", "Crown landing shoe", "Boarding ledge",
        "Hoist sill", "Hoist axle seat", "Hoist axle riser", "Hoist hitch backing", "Ballast cassette", "Counterweight block",
        "Hoist rail", "Mast backstay", "Mast foot brace", "Tractor load stay", "Mast crosshead",
        "Freight pad brace", "Hook travelling crosshead", "Travelling jib spine", "Boom heel gusset",
        "Jib lower spar", "Jib upper spar", "Hook end plate",
        "Rack coupling beam","Rack drawbar","Rack cross brace","Rack flange","Rack battery seat",
        "Traction flange", "Traction case", "Traction bumper", "Traction solar tray",
    )
    for obj in sorted(ref.children_recursive, key=lambda x: x.name):
        if ancestor(obj, NATIVE) or obj.type not in ("MESH", "CURVE", "FONT"):
            continue
        if kind == flight.CRADLE and not obj.name.startswith("Adapter ring"):
            continue
        if kind == flight.CRADLE and obj.name.startswith("Adapter ring"):
            # The outer 3.85 m ring belongs to the jettisoned stock shell.
            zs = [(source_inv @ obj.matrix_world @ v.co).z for v in obj.data.vertices]
            if min(zs) > 0.1:
                continue
        target = base
        matrix = origin.inverted() @ source_inv @ obj.matrix_world
        if hinge and ancestor(obj, ("Boarding stair",)):
            target = hinge
            matrix = hinge_ob.matrix_world.inverted() @ obj.matrix_world
        if moving and ancestor(obj, ("Lift table •", "Hook carriage •")):
            target = moving
        if ballast and ancestor(obj, "Sliding counterweight •"):
            target = ballast
        geo = groups.setdefault(id(target), Geometry(target, model))
        evaluated = obj.evaluated_get(deps)
        mesh = evaluated.to_mesh()
        if not mesh:
            continue
        try:
            mesh.calc_loop_triangles()
            mesh.calc_normals_split()
            normal_matrix = matrix.to_3x3().inverted_safe().transposed()
            pos = [matrix @ v.co for v in mesh.vertices]
            normals = [
                (normal_matrix @ loop.normal).normalized() for loop in mesh.loops
            ]
            for t in mesh.loop_triangles:
                material_slot = (
                    obj.material_slots[
                        min(t.material_index, len(obj.material_slots) - 1)
                    ]
                    if obj.material_slots
                    else None
                )
                mname = (
                    re.sub(r"\.\d+$", "", material_slot.material.name)
                    if material_slot and material_slot.material
                    else "Steel"
                )
                geo.append(
                    mname, [pos[i] for i in t.vertices], [normals[i] for i in t.loops]
                )
                counts["triangles"] += 1
            if obj.name.startswith(blockers):
                if obj.name.startswith(
                    (
                        "Sill",
                        "Perforated tread",
                        "Hatch platform",
                        "Raised load pad",
                        "Lift bearing",
                        "Lifting table",
                        "Crossmember",
                        "Bogie",
                        "Traction",
                        "RoveMax suspension seat",
                    )
                ):
                    low = [min(v[i] for v in pos) for i in range(3)]
                    high = [max(v[i] for v in pos) for i in range(3)]
                    box_collider(
                        target,
                        obj.name + " solid",
                        tuple((a + b) / 2 for a, b in zip(low, high)),
                        tuple(max(0.012, b - a) for a, b in zip(low, high)),
                    )
                else:
                    # Blender's hull uses the approved evaluated fitting without exceeding PhysX's convex face limit.
                    import bmesh

                    bm = bmesh.new()
                    for v in pos:
                        bm.verts.new(v)
                    bmesh.ops.remove_doubles(bm, verts=bm.verts[:], dist=0.0002)
                    bmesh.ops.convex_hull(
                        bm, input=bm.verts[:], use_existing_faces=False
                    )
                    bmesh.ops.dissolve_limit(
                        bm, angle_limit=0.075, verts=bm.verts[:], edges=bm.edges[:]
                    )
                    bmesh.ops.triangulate(bm, faces=bm.faces[:])
                    bm.verts.index_update()
                    bm.faces.index_update()
                    if len(bm.faces) > 0:
                        convex(
                            target,
                            obj.name,
                            [v.co.copy() for v in bm.verts],
                            [tuple(v.index for v in f.verts) for f in bm.faces],
                        )
                    bm.free()
                counts["fittings"] += 1
            counts["objects"] += 1
        finally:
            evaluated.to_mesh_clear()
    if kind in (flight.FRAME, flight.HOIST):
        # KSP's suspension ray can see an overhead truss as a road and lift the
        # truck into the hall. Squad's WheelCollidersIgnore layer keeps these
        # solids out of tyre ground queries. The four feet and jacks stay solid.
        overhead = (
            "Tubular load path",
            "Load-pad clevis",
            "Outrigger",
            "Lift bearing",
            "Spark mounting flange",
            "Descent propellant tank",
            "Hoist hitch backing", "Tractor load stay", "Mast backstay", "Mast foot brace",
        )
        for piece in base.children:
            if hasattr(piece, "collider") and piece.transform.name.startswith(overhead):
                piece.tag_and_layer.layer = 26

    # Broad pressure shells use continuous convex solids. Passage ends, stock ports,
    # physical stair treads, load-bearing shoes and individual supports have independent surfaces.
    outlines = {
        flight.HALL: (
            (1.23, 2.77),
            (1.32, 2.82),
            (3.25, 2.82),
            (3.42, 2.28),
            (3.70, 0.69),
        ),
        flight.JUNCTION: (
            (0.57, 0.69),
            (0.9, 1.58),
            (2.71, 1.63),
            (2.96, 1.41),
            (3.02, 1.01),
        ),
        flight.LAB: (
            (0.59, 0.66),
            (0.92, 1.84),
            (2.96, 1.83),
            (3.24, 1.36),
            (3.42, 0.65),
        ),
        flight.CROWN: (
            (3.41, 0.7),
            (3.60, 1.1),
            (5.27, 1.07),
            (5.41, 1.22),
            (5.84, 0.20),
        ),
    }
    if kind in outlines:
        hull_collider(root, [(z - ground, r) for z, r in outlines[kind]], 20)
    if kind in (flight.PASSAGE, flight.COLLAR):
        span = (2.30 if kind == flight.PASSAGE else 0.94) - 0.43
        tube = node(
            "Pressure barrel solid", rotation=tuple(Quaternion((0, 1, 0), pi / 2))
        )
        root.children.append(tube)
        hull_collider(tube, [(-span, 0.829), (span, 0.829)], 16)
    if kind == flight.ELBOW:
        points = [
            (0, 0.27),
            (0, 1.68),
            (-0.10, 2.12),
            (-0.37, 2.49),
            (-0.75, 2.73),
            (-1.12, 2.80),
            (-1.91, 2.80),
        ]
        for a, b in zip(points, points[1:]):
            av, bv = Vector((*a, 0)), Vector((*b, 0))
            delta = bv - av
            joint = node(
                "Bend segment " + str(a),
                tuple((av + bv) / 2),
                tuple(Vector((0, 0, 1)).rotation_difference(delta.normalized())),
            )
            root.children.append(joint)
            hull_collider(
                joint, [(-delta.length / 2, 0.648), (delta.length / 2, 0.648)], 16
            )
    if kind == flight.HALL:
        # Use the actual seventh tread as the ground-end reference for EVA traversal checks.
        hinge.children.append(node("Ground shoe", (0, -0.15 - 7 * 0.165, -7 * 0.160)))
        spotlight(root, (0, -3.124, 2.936 - ground), (0, -0.55, -1), 8, 78)
        # The exterior service-panel face at +60 degrees doubles as the ground fill station.
        root.children.append(
            node(
                "fuelCoupling", (2.95 * cos(pi / 3), 2.95 * sin(pi / 3), 1.82 - ground)
            )
        )
        # A stock suited Kerbal needs half a metre from the solid exterior door on exit.
        box_collider(
            root, "Airlock", (0, -3.66, 2.02 - ground), (0.67, 0.46, 0.73), True
        )
        box_collider(
            root, "Ladder", (0, -3.66, 1.86 - ground), (0.51, 0.44, 0.99), True
        )
        # Stock EVA stands a suit radius above each tread. The sloped grab runs from ground to sill.
        angle = -46 * pi / 180
        box_collider(
            hinge,
            "Ladder",
            (0, -1.10, -0.09),
            (0.48, 0.40, 1.98),
            True,
            tuple(Quaternion((1, 0, 0), angle)),
        )
    if kind == flight.MOVER:
        for side in (-1, 1):
            spotlight(
                root,
                (side * 0.58, -1.583, 0.63 - ground),
                (side * 0.10, -1, -0.15),
                15,
                68,
            )
    if kind == flight.LAB:
        # The western pressure-lock face is the emergency EVA exit when that berth is free.
        rot = tuple(Quaternion((0, 0, 1), -pi / 2))
        box_collider(root, "Airlock", (-2.88, 0, 0.05), (0.61, 0.46, 0.74), True, rot)
        box_collider(root, "Ladder", (-2.86, 0, -0.28), (0.51, 0.41, 1.30), True, rot)
    if kind == flight.JUNCTION:
        # Negative local Y of the trigger is the outward face in the existing hall hatch.
        rot = tuple(Quaternion((0,0,1),-pi/4))
        s = 2**-.5
        box_collider(root, "Airlock", (-2.24*s,-2.24*s,1.96-ground),(.62,.42,.80),True,rot)
        box_collider(root, "Ladder", (-2.06*s,-2.06*s,1.15-ground),(.52,.38,1.98),True,rot)
    if kind == flight.CRADLE:
        # Fixed 5 m launcher adapter, four isolators under the hall shoes, and an independent
        # central mast mating the real pickup ring. Stock panels generate and separate above z=0.
        manual = Surface()
        manual.lathe(
            [(-0.45, 2.47), (-0.38, 2.51), (-0.09, 3.06), (0, 3.10)], "steel", 48
        )
        manual.lathe(
            [(0.00, 0.46), (0.17, 0.48), (1.76, 0.39), (1.89, 0.51), (1.96, 0.51)],
            "alloy",
            32,
        )
        hull_collider(root, [(-0.45, 2.47), (0, 3.10)], 24)
        hull_collider(root, [(0, 0.46), (1.96, 0.49)], 16)
        for a in flight.OUTRIGGERS:
            x, y = 2.76 * cos(a), 2.76 * sin(a)
            manual.beam((x * 0.55, y * 0.55, 0.01), (x, y, 0.85), 0.102, "alloy")
            manual.beam((x, y, 0.03), (x, y, 0.94), 0.128, "steel")
            stub = node("Launch shoe", (x, y, 0))
            root.children.append(stub)
            lower_support(stub, 0.02, 0.15, 0.98)
            manual.lathe(
                [(0.91, 0.18), (0.97, 0.23), (1, 0.23)], "alloy", 24, xy=(x, y)
            )
        g = groups.setdefault(id(root), Geometry(root, model))
        for tri in manual.mesh.submeshes[0]:
            g.append(
                "Pewter",
                [Vector(manual.mesh.verts[i]) for i in tri],
                [Vector(manual.mesh.normals[i]) for i in tri],
            )
    model.write(folder / (kind + ".mu"))
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path)
    parser.add_argument("--from-scene", action="store_true")
    parser.add_argument("--output", type=Path, default=flight.MODELS)
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :])
    if not args.from_scene:
        if not args.ksp_root:
            parser.error(
                "Pass --ksp-root or load the approved .blend and pass --from-scene"
            )
        bpy.ops.wm.read_factory_settings(use_empty=True)
        import blender_jamestown_expansion as design

        design.GAME = args.ksp_root.resolve()
        design.finishes()
        design.map_modules()
        design.proposed_shroud()
    # The reviewed scene opens with the transporter hidden to show the assembled base.
    # Its bevels and weighted normals need an active collection in the evaluated graph.
    for key in flight.GROUPS.values():
        for collection in approved(key).users_collection:
            collection.hide_viewport = False
    bpy.context.view_layer.update()
    args.output.mkdir(parents=True, exist_ok=True)
    stats = {}
    for kind, key in flight.GROUPS.items():
        stats[kind] = write(kind, approved(key), args.output)
        print("EXPORTED", kind, dict(stats[kind]), flush=True)
    for name in (
        "Ceramic",
        "Chalk",
        "Blanket",
        "Quilt",
        "Pewter",
        "Aluminium",
        "Steel",
        "Graphite",
        "Seal",
        "Bronze",
        "Ochre",
        "Ivory",
        "Glass",
        "Stencils",
        "Lamp",
    ):
        texture(args.output, name, bpy.data.materials[name])
    flight.write_configs()


if __name__ == "__main__":
    main()
