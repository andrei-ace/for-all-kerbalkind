"""Check Jamestown export geometry and stage budgets in background Blender, without starting KSP.

Blender -b --python-exit-code 1 --python tools/check_yard_delivery.py -- --ksp-root /path/to/KSP
"""

import argparse
from functools import lru_cache
from itertools import pairwise, product
from math import cos, hypot, log, pi, radians, sin
from pathlib import Path
import sys

from mathutils import Matrix, Quaternion, Vector
from mathutils.bvhtree import BVHTree

sys.path.insert(0, str(Path(__file__).resolve().parent))
import yard_delivery as y
from attachments import world_point, world_direction
from build_review import STOCK_PARTS
from config import Node, read_node
from freight_plume import clearances
from parts import HAB_FIXTURES
from vendor.mu import Mu


def ksp_config_vec(cfg, name):
    return tuple(map(float, cfg.values("node_stack_" + name)[0].split(",")[:6]))


def stock_joins(craft):
    for i, p in enumerate(craft.pieces):
        for face, j in p.connections.items():
            if j <= i:
                continue
            other = craft.pieces[j]
            opposite = next(n for n, ix in other.connections.items() if ix == i)
            n = ksp_config_vec(craft.configs[p.kind], face)
            m = ksp_config_vec(craft.configs[other.kind], opposite)
            error = Vector(world_point(p.position, p.rotation, n[:3])) - Vector(
                world_point(other.position, other.rotation, m[:3])
            )
            facing = Vector(world_direction(p.rotation, n[3:])).dot(
                Vector(world_direction(other.rotation, m[3:]))
            )
            if error.length > 0.0001 or facing > -0.999:
                raise ValueError(
                    f"{craft.title}: {p.kind}/{face} vs {other.kind}/{opposite}: {error.length:.6f} m, cos={facing}"
                )


def stage_budget(craft):
    squad = {
        p.kind: p
        for p in craft.pieces
        if p.kind
        in (
            y.hw.UPPER,
            y.hw.UPPER_ENGINE,
            y.hw.BOOST,
            y.hw.BOOST_ENGINE,
            y.hw.RING,
            y.hw.BALLAST,
            y.RESERVE_TANK,
        )
    }

    def prop(p):
        return sum(
            float(t.values("amount")[0]) * 0.005 * p.propellant_fraction
            for t in craft.configs[p.kind].children("RESOURCE")
            if t.values("name")[0] in ("LiquidFuel", "Oxidizer")
        )

    def wet(p):
        return y.empty_mass(p, craft.configs) + prop(p)

    shell = craft.fairing_state(list(range(len(craft.pieces))))[1] * 0.01
    pad = sum(wet(p) for p in craft.pieces) + shell
    first_prop = prop(squad[y.hw.BOOST])
    upper_prop = prop(squad[y.hw.UPPER])
    if y.RESERVE_TANK in squad:
        upper_prop += prop(squad[y.RESERVE_TANK])
    transfer = pad - sum(wet(squad[k]) for k in (y.hw.BOOST, y.hw.BOOST_ENGINE, y.hw.BALLAST, y.hw.RING))
    # Conservative ledger. The whole booster uses sea-level Isp, then the upper stage
    # burns six tonnes with the shell still attached before its vacuum fairing release.
    dv1 = 9.80665 * 297 * log(pad / (pad - first_prop))
    dv2 = (
        9.80665
        * 365
        * (log(transfer / (transfer - 6)) + log((transfer - 6 - shell) / (transfer - upper_prop - shell)))
    )
    dv = dv1 + dv2
    sea_thrust = 2000 * 297 / 322
    print(
        f"{craft.title}: {pad:.2f} t offshore; {shell:.2f} t shell; liftoff TWR={sea_thrust / (pad * 9.80665):.2f}; "
        f"{dv1:.0f} + {dv2:.0f} = {dv:.0f} m/s; reserve after 3800+860+310 = {dv - 4970:.0f} m/s"
    )
    if dv < 5370 or sea_thrust / (pad * 9.80665) < 1.17:
        raise ValueError(f"{craft.title}: ascent, transfer, capture and targeting reserve")


def pose(piece):
    x, y, z = piece.position
    xq, yq, zq, w = piece.rotation
    return Matrix.Translation((x, z, y)) @ Quaternion((w, -xq, -zq, -yq)).to_matrix().to_4x4()


class Geometry:
    def __init__(self, game, configs):
        self.game, self.configs = game, configs
        self.stock_tyre = None

    @lru_cache(maxsize=None)
    def local(self, kind, colliders=False):
        cfg = self.configs[kind]
        spec = cfg.children("MODEL")
        if not spec:
            if kind in HAB_FIXTURES:
                mesh = "Squad/Parts/" + HAB_FIXTURES[kind].model.removesuffix(".mu")
            else:
                folder = Path((STOCK_PARTS | y.hw.STOCK | y.fleet.STOCK_PATHS)[kind]).parent
                mesh = "Squad/Parts/" + (folder / cfg.values("mesh")[0]).with_suffix("").as_posix()
            spec = [Node("MODEL", model=mesh)]
        verts, faces, thrust = [], [], []
        ignored = {"wheelDamaged", "BoatTail", "LgMount", "Shroud", "FLAG", "canopy"}
        for model in spec:
            path = model.values("model")[0]
            disk = (
                (self.game if path.startswith(("Squad/", "SquadExpansion/")) else y.ROOT)
                / "GameData"
                / (path + ".mu")
            )
            part = Mu().read(str(disk))

            def visit(obj, matrix):
                t = obj.transform
                if t.name in ignored:
                    return
                # KSP places the imported Part root at its MODEL transform. The stock
                # M1/Spark export roots still contain distant Unity editor positions.
                if obj is not part.obj:
                    matrix = matrix @ Matrix.LocRotScale(
                        Vector(t.localPosition), Quaternion(t.localRotation), Vector(t.localScale)
                    )
                if t.name == "thrustTransform":
                    thrust.append(
                        (matrix @ Vector((0, 0, 0)), (matrix.to_3x3() @ Vector((0, 1, 0))).normalized())
                    )
                if kind == y.fleet.WHEEL and t.name == "WheelCollider":
                    modules = {m.values("name")[0]: m for m in cfg.children("MODULE")}
                    radius = float(modules["ModuleWheelBase"].values("radius")[0])
                    travel = float(modules["ModuleWheelSuspension"].values("suspensionDistance")[0])
                    self.stock_tyre = (matrix @ Vector(obj.collider.center),
                                       (matrix.to_3x3() @ Vector((0, 0, -1))).normalized(),
                                       (radius + travel) * scl)
                mesh = getattr(obj, "shared_mesh", None)
                renderer = getattr(obj, "renderer", None) or getattr(obj, "skinned_mesh_renderer", None)
                if mesh and renderer:
                    start = len(verts)
                    verts.extend(matrix @ Vector(p) for p in mesh.verts)
                    faces.extend(tuple(i + start for i in tri) for sub in mesh.submeshes for tri in sub)
                collider = getattr(obj, "collider", None)
                if colliders and collider and not getattr(collider, "isTrigger", False):
                    start = len(verts)
                    if hasattr(collider, "mesh"):
                        mesh = collider.mesh
                        verts.extend(matrix @ Vector(p) for p in mesh.verts)
                        faces.extend(tuple(start+i for i in f) for sub in mesh.submeshes for f in sub)
                    elif hasattr(collider, "size") or hasattr(collider, "radius") and not hasattr(collider, "suspensionDistance"):
                        # The bounding box encloses any sphere or rounded capsule.
                        # A wheel collider is a suspension ray; the actual loaded tyres
                        # and their native travel are checked independently.
                        if hasattr(collider, "size"):
                            size = collider.size
                        else:
                            size = [2*collider.radius]*3
                            if hasattr(collider, "height"):
                                size[(0, 2, 1)[collider.direction]] = max(collider.height, 2*collider.radius)
                        c = Vector(collider.center)
                        verts.extend(matrix @ (c + Vector(tuple(sign*span/2 for sign,span in zip(signs,size))))
                                     for signs in product((-1,1), repeat=3))
                        sides = ((0,1,3,2),(4,6,7,5),(0,4,5,1),(2,3,7,6),(0,2,6,4),(1,5,7,3))
                        faces.extend((start+a,start+b,start+c) for i,j,k,l in sides for a,b,c in ((i,j,k),(i,k,l)))
                for sub in obj.children:
                    visit(sub, matrix)

            def triple(name, default):
                return tuple(map(float, (model.values(name) or [default])[0].split(",")))

            dx, dy, dz = triple("position", "0,0,0")
            sx, sy, sz = triple("scale", "1,1,1")
            ax, ay, az = triple("rotation", "0,0,0")
            scl = float((cfg.values("rescaleFactor") or [1.25])[0])
            rot = (
                Quaternion((0, 0, 1), -radians(ay))
                @ Quaternion((1, 0, 0), -radians(ax))
                @ Quaternion((0, 1, 0), -radians(az))
            )
            visit(part.obj, Matrix.LocRotScale(Vector((dx, dz, dy)) * scl, rot, Vector((sx, sz, sy)) * scl))
        if not faces:
            raise ValueError(f"No visible flight surface for {kind}")
        return verts, faces, thrust

    def mesh(self, parts, colliders=False):
        verts, faces = [], []
        for p in parts:
            pts, idx, _ = self.local(p.kind, colliders)
            transform = pose(p)
            pos = len(verts)
            verts.extend(transform @ v for v in pts)
            faces.extend(tuple(pos + n for n in f) for f in idx)
        return verts, faces


def stock_mesh_checks(geometry, craft, kind):
    ground = -y.surface_root_height(kind)
    ix = next(i for i, p in enumerate(craft.pieces) if p.kind == y.FREIGHT_LANDER)
    payload = craft.pieces[: ix - 2]
    solid_points, solid_tris = geometry.mesh(payload)
    if kind in y.WHEEL_SHIPPING_GAP:
        wheel_parts = [p for p in payload if p.kind == y.fleet.WHEEL]
        center, direction, full_drop = geometry.stock_tyre
        wheel_gaps = []
        for wheel in wheel_parts:
            transform = pose(wheel)
            down = (transform.to_3x3() @ direction).normalized()
            if down.z > -.9999:
                raise ValueError(f"{kind}: a stock wheel suspension points away from the ground")
            wheel_gaps.append((transform @ center).z - full_drop - ground)
        if len(wheel_gaps) != (6 if kind == y.ex.MOVER else 4) or min(wheel_gaps) < .045:
            raise ValueError(f"{kind}: the lander's shoes must touch before any fully extended tyre: {wheel_gaps}")
        piston = next(s for s in payload[0].settings if s.values("name") == ["ModuleRoboticServoPiston"])
        if piston.values("servoIsLocked") != ["True"] or not any(
            a.values("actionGroup") == ["Custom08"] for actions in piston.children("ACTIONS")
            for a in actions.children("ServoDisgageLockAction")
        ):
            raise ValueError(f"{kind}: the shipping piston needs its native lock and release")
        print(f"{y.CARGO_NAMES[kind]}: {len(wheel_gaps)} stock M1s clear the ground by "
              f"{min(wheel_gaps):.3f} m even at full suspension droop")
    top = max(v.z for v in solid_points)
    fixed = BVHTree.FromPolygons(solid_points, solid_tris, all_triangles=True)
    obstacles = craft.pieces[ix - 2 :]
    from yard_mission import SHIPMENTS
    slope = next(load.pad.grade for load in SHIPMENTS if load.kind == kind)
    paths = ((0, 0), slope, (-slope[0], -slope[1]))
    for p in obstacles:
        verts, faces = geometry.mesh([p])
        top_clear = top - min(v.z for v in verts)
        # Sweep every triangle continuously through the full lift. Both stock rim
        # geometries touch intentionally until the inverted ring clears its mate.
        start = 0.04 if p is craft.pieces[ix - 2] else 0
        if top_clear < start - 0.001:
            continue
        count = len(verts)
        skin = []
        for a, b, c in faces:
            skin.extend(((a, b, c), (a + count, b + count, c + count)))
            for a1, b1 in ((a, b), (b, c), (c, a)):
                skin.extend(((a1, b1, b1 + count), (a1, b1 + count, a1 + count)))
        for east, north in paths:
            # Keep the initial landed attitude. Cover lift along the pad normal, radial
            # vertical and an equal downslope departure error over the full release stroke.
            axis = Vector((east, north, 1))
            swept = [v + axis * start for v in verts] + [v + axis * max(start + .01, top_clear + .1) for v in verts]
            coll = fixed.overlap(BVHTree.FromPolygons(swept, skin, all_triangles=True))
            if coll:
                loc = tuple(solid_points[solid_tris[coll[0][0]][0]])
                raise ValueError(f"{kind}: continuous {p.kind} flyaway at grade {east:.3f}/{north:.3f} hits cargo near {loc}")
    # Check every native throat, including its stock thrust direction and rim clearance.
    min_exit = 10
    for (sx, sy), p in zip(y.CORNERS, craft.pieces[ix + 1 : ix + 5]):
        [(tip, vec)] = geometry.local(p.kind)[2]
        matrix = pose(p)
        tip = matrix @ tip
        exhaust = (matrix.to_3x3() @ vec).normalized()
        if (exhaust - Vector((sx * sin(y.CANT), 0, -cos(y.CANT)))).length > 0.001:
            raise ValueError(f"{kind} Spark exhaust is {tuple(exhaust)}")
        min_exit = min(min_exit, tip.z - ground)
    engines = craft.pieces[ix+1:ix+5]
    structure = [*craft.pieces[ix-2:ix+1], *craft.pieces[ix+5:]]
    checks = clearances(geometry, engines, structure, payload, top-ground+.3, paths, pose, ground)
    if min(checks) < .14:
        raise ValueError(f"{kind}: insufficient cage/cargo full-thrust clearances {checks}")
    print(f"{y.CARGO_NAMES[kind]}: stock particles / expanding exhaust at full gimbal, "
          f"frame {checks[0]:.3f} / {checks[1]:.3f} m; cargo through release {checks[2]:.3f} / {checks[3]:.3f} m")
    fuel, reserve = y.yoke_fuel(craft, ix)
    dry = sum(y.empty_mass(p, craft.configs) for p in craft.pieces)
    thrust = cos(y.CANT) * sum(
        0.2 * float(e.settings[0].values("thrustPercentage")[0]) for e in craft.pieces[ix + 1 : ix + 5]
    )
    empty = sum(y.empty_mass(p, craft.configs) for p in craft.pieces[ix - 2 :]) + reserve
    maxtorque = 0
    # The two lightest thrust settings have sufficient authority with the heavyweight jib.
    # After release the remaining static trim produces a moment. Cover it at a climb acceleration
    # of 0.8 m/s^2 above Mun gravity, where an 8 kNm reaction wheel operates without saturation.
    for coord, dist in ((0, y.ENGINE_X), (1, y.ENGINE_Y)):
        thrusts = [
            0.2 * float(e.settings[0].values("thrustPercentage")[0]) for e in craft.pieces[ix + 1 : ix + 5]
        ]
        off = sum(t * corner[coord] * dist for t, corner in zip(thrusts, y.CORNERS)) / sum(thrusts)
        maxtorque = max(maxtorque, abs(off) * empty * (1.628 + 0.8))
    if maxtorque > 8 or thrust / (1.628 * (fuel + dry)) < 2.2 or min_exit < 0.35:
        raise ValueError(f"{kind}: insufficient flyaway or descent authority")
    print(
        f"{y.CARGO_NAMES[kind]}: ground fit and all three swept release paths clear; four exhausts at {min_exit:.3f} m; "
        f"{fuel:.3f} t landing propellant; {reserve:.3f} t post-touchdown; Mun TWR {thrust / (1.628 * (dry + fuel)):.2f}; "
        f"empty trimmed flyaway moment <= {maxtorque:.2f} kNm"
    )


def shell_clearance(geometry, craft):
    profile = craft.fairing()[1]
    carrier = next(p for p in craft.pieces if p.kind in (y.ADAPTER, y.ex.CRADLE))
    origin = pose(carrier).translation.z
    launcher = {
        y.ADAPTER,
        y.RESERVE_TANK,
        y.ex.CRADLE,
        y.hw.UPPER,
        y.hw.UPPER_ENGINE,
        y.hw.BOOST,
        y.hw.BOOST_ENGINE,
        y.hw.BALLAST,
        y.hw.RING,
    }
    inner = [(h, r * cos(pi / 32) - 0.02) for h, r in profile]
    closest = 999
    cell_clearance = 999
    for piece in craft.pieces:
        if piece.kind in launcher:
            continue
        if piece.kind == y.fleet.SOLAR and piece.parent == 0:
            continue  # The transfer stage's own panel stays on its avionics tray below the shell.
        points, _ = geometry.mesh([piece])
        for p in points:
            height, radial = p.z - origin, hypot(p.x, p.y)
            for (a, r), (b, s) in pairwise(inner):
                if a - 0.001 <= p.z - origin <= b + 0.001:
                    rad = r + (s - r) * (p.z - origin - a) / (b - a)
                    # Thirty-two flat fairing faces, plus 2 cm of shell thickness.
                    if radial >= rad:
                        raise ValueError(
                            f"{craft.title} shroud-to-{piece.kind} penetration {radial - rad:.3f} m at {tuple(p)}"
                        )
                    break
            else:
                raise ValueError(f"{piece.kind} outside fairing vertical envelope")
            # A taper can be closer than the same-height radial gap. Project onto
            # all inner profile segments, including the two immediately above.
            sep = 999
            for (a, r), (b, s) in pairwise(inner):
                dh, dr = b - a, s - r
                t = max(0, min(1, ((height - a) * dh + (radial - r) * dr) / (dh * dh + dr * dr)))
                sep = min(sep, hypot(height - (a + t * dh), radial - (r + t * dr)))
            closest = min(closest, sep)
            if piece.kind == y.fleet.BANK:
                cell_clearance = min(cell_clearance, sep)
            if sep < 0.018:
                raise ValueError(f"{craft.title} shroud-to-{piece.kind} clearance {sep:.3f} m")
    cell = f"; Z-4K clearance {cell_clearance:.3f} m" if cell_clearance < 999 else ""
    print(f"{craft.title}: minimum packed shroud clearance {closest:.3f} m{cell}")


def hall_checks(geometry, configs):
    launch = y.fleet.power_hall(configs, "ocean")
    stock_joins(launch)
    stage_budget(launch)
    shell_clearance(geometry, launch)
    hall = y.fleet.power_hall(configs)
    engines = [p for p in hall.pieces if p.kind == y.fleet.STOCK_ENGINE]
    frame = [p for p in hall.pieces if p.kind == y.ex.FRAME]
    cargo = [p for p in hall.pieces if p not in engines and p not in frame]
    margins = clearances(geometry, engines, frame, cargo, 0, ((0, 0),), pose, -y.ex.ORIGIN_Z[y.ex.HALL])
    if min(margins) < .13:
        raise ValueError(f"Power hall full-thrust exhaust hits the landed frame or fittings: {margins}")
    print(f"Power hall descent deck: {margins[0]:.3f} m to the stock flame envelope; "
          f"{margins[1]:.3f} m to the expanding exhaust guard")
    dry = sum(y.empty_mass(p, configs) for p in hall.pieces)
    prop = sum(
        float(r.values("amount")[0]) * 0.005
        for p in hall.pieces
        for r in configs[p.kind].children("RESOURCE")
        if r.values("name")[0] in ("LiquidFuel", "Oxidizer")
    )
    twr = 80 / ((dry + prop) * 1.628)
    dv = 320 * 9.80665 * log((dry + prop) / dry)
    if dv < 900 or twr < 2.2:
        raise ValueError(f"Power hall has insufficient independent landing fuel or thrust: {dv}, {twr}")
    print(
        f"Power hall: {dry:.3f} t dry + {prop:.3f} t landing fuel; four stock Sparks {dv:.0f} m/s; Mun TWR {twr:.2f}"
    )


def delivered_shapes(craft, indices):
    indices = tuple(indices)
    origin = next(craft.pieces[i].position for i in indices if craft.pieces[i].kind == y.FREIGHT_LANDER)
    result = []
    for i in indices:
        p = craft.pieces[i]
        offset = tuple(round(a - b, 5) for a, b in zip(p.position, origin))
        result.append((p.kind, offset, tuple(round(q, 6) for q in p.rotation)))
    return sorted(result)


def tracking_names(vessel):
    result = []
    for part in vessel.children("PART"):
        kind = (part.values("name") or part.values("part"))[0].rsplit("_", 1)[0]
        for naming in part.children("VESSELNAMING"):
            result.append((kind, naming.values("name")[0], naming.values("type")[0], int(naming.values("priority")[0])))
    return sorted(result)


def frame_tracking(kind):
    return y.FREIGHT_LANDER, y.CARGO_NAMES[kind] + " descent frame", "Lander", 1


def surface_tracking(configs):
    from season2_scenarios import EXPANSION, SCENARIOS
    from season2_contracts import FOLDER
    from yard_mission import SHIPMENTS

    # KSP initializes CommNet from Part.vesselType before reading player-visible names.
    # The historic base must have stock docking priority over the loaded handler.
    for kind, expected in ((y.FREIGHT_LANDER, "Lander"), (y.ADAPTER, "Ship"), (y.ex.MOVER, "Rover"),
                           (y.ex.JUNCTION, "Lander"), ("famJamestown", "Base")):
        if configs[kind].values("vesselType") != [expected]:
            raise ValueError(f"{kind} needs the stock {expected} type for independent control and docking priority")
    game = read_node(SCENARIOS / (EXPANSION + ".sfs")).children("GAME")[0]
    vessels = {v.values("name")[0]: v for v in game.children("FLIGHTSTATE")[0].children("VESSEL")}
    for shipment in SHIPMENTS:
        asset = read_node(FOLDER / "Assets" / (shipment.file + ".craft"))
        expected = [frame_tracking(shipment.kind)]
        if tracking_names(asset) != expected or tracking_names(vessels[asset.values("ship")[0]]) != expected:
            raise ValueError(f"{shipment.file}: missing stock tracking identity for the released freight frame")


def shipment_handoff(ship, manifest):
    source = y.ROOT / "Ships/VAB" / (ship.title + ".craft")
    if source.read_text() != ship.render().render() + "\n":
        raise ValueError(f"{ship.title}: packaged VAB craft differs from flight generator")
    expected_names = [(y.ADAPTER, ship.title, "Ship", 2), *(frame_tracking(kind) for kind in manifest)]
    if tracking_names(read_node(source)) != sorted(expected_names):
        raise ValueError(f"{ship.title}: the launch adapter must outrank the two separately named freight frames")
    first = ship.pieces[0].connections["top"]
    ring = ship.pieces[first].connections["upper"]
    second = ship.pieces[ring].connections["top"]
    if ship.pieces[ring].kind != y.RING or ship.pieces[ring].settings[0].values("stagingEnabled") != [False]:
        raise ValueError(f"{ship.title}: wrong shipping separator")
    graph = [set() for _ in ship.pieces]
    for i, p in enumerate(ship.pieces):
        if p.parent is not None:
            graph[i].add(p.parent)
            graph[p.parent].add(i)
    for start, kind in zip((first, second), manifest):
        # Fire the two-ended stock-style separator and the adapter's top joint.
        # Each component must be identical to its actual secured load on the ground.
        component = {start}
        pending = [start]
        while pending:
            new = graph[pending.pop()] - component - {0, ring}
            component.update(new)
            pending.extend(new)
        landed = y.surface_freight(ship.configs, kind)
        if delivered_shapes(ship, component) != delivered_shapes(landed, range(len(landed.pieces))):
            raise ValueError(f"{ship.title}: {kind} changes pieces/poses between orbit and touchdown")
    print(f"{ship.title}: both orbital release components match the two secured surface loads")


def offshore_demo(configs):
    from crew import ELLEN
    from season2_scenarios import ASSEMBLY_ENGINEER, ASSEMBLY_PILOT, CONTROL_WATCH, HABITAT_WATCH

    title, expected = y.ocean_freight_demo(configs)
    stored = read_node(y.ROOT / "demos/season-2" / (title + ".sfs")).children("GAME")[0]
    if stored.render() != expected.render():
        raise ValueError("Offshore demo must serialize the exact current Sea Dragon and LSAM assemblies")
    vessels = stored.children("FLIGHTSTATE")[0].children("VESSEL")
    ocean = [v for v in vessels if v.values("sit") == ["SPLASHED"]]
    roster = {
        v.values("name")[0]: [name for p in v.children("PART") for name in p.values("crew")] for v in vessels
    }
    if len(ocean) != 5 or any(roster[v.values("name")[0]] for v in ocean):
        raise ValueError("Five uncrewed Sea Dragons must be ballasted offshore")
    expected_crew = {
        "Jamestown": [HABITAT_WATCH.name],
        "LSAM": [ASSEMBLY_PILOT.name],
        "Jamestown Crew Rotation CSM": [ELLEN.name, CONTROL_WATCH.name, ASSEMBLY_ENGINEER.name],
    }
    if any(sorted(roster[ship]) != sorted(crew) for ship, crew in expected_crew.items()):
        raise ValueError("The crew rotation needs a staffed habitat and both crewed orbiters")
    if sorted(n for crew in roster.values() for n in crew) != sorted(n for crew in expected_crew.values() for n in crew):
        raise ValueError("Offshore demo duplicated a crew member")
    print(
        "Offshore Sandbox verified: five loaded rockets, a crewed LSAM and Apollo rotation, five unique Kerbals"
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    opts = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :])
    configs = y.fleet.expansion_configs(opts.ksp_root)
    surface_tracking(configs)
    geometry = Geometry(opts.ksp_root, configs)
    for kind in y.CARGO_NAMES:
        craft = y.cargo_lander(configs, kind, False)
        stock_joins(craft)
        stock_mesh_checks(geometry, craft, kind)
    for ship, manifest in zip(y.advance_launchers(configs), y.MANIFESTS.values()):
        shipment_handoff(ship, manifest)
        stock_joins(ship)
        stage_budget(ship)
        shell_clearance(geometry, ship)
    hall_checks(geometry, configs)
    offshore_demo(configs)


if __name__ == "__main__":
    main()
