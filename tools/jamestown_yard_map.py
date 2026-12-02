"""Draw the construction field from a KSP terrain-collider survey and check rover access."""

import argparse
import csv
import gzip
from heapq import heappop, heappush
from itertools import combinations
from math import atan, atan2, ceil, cos, degrees, dist, floor, hypot, radians, sin
from pathlib import Path

from PIL import Image, ImageDraw

from jamestown_expansion_review import font
from yard_site import (ANNEX_PAD, FALCON_PAD, FERRY_PAD, FRAME_PARKING, HABITAT_HEADING, HABITAT_PAD, HALL_PAD,
                       LATITUDE, LONGITUDE, MUN_RADIUS, PADS, offset_from_home)


YARD = {"R": "rover", "J": "jib", "1": "passage", "2": "junction",
        "3": "crown", "4": "elbow", "5": "lab", "6": "collar"}
HISTORIC = (0, 0)
ANNEX = (ANNEX_PAD.east, ANNEX_PAD.north)
FERRY = (FERRY_PAD.east, FERRY_PAD.north)
APPROACH = (22, -10)


def load_survey(path):
    with (gzip.open(path, "rt") if path.suffix == ".gz" else path.open()) as handle:
        table = csv.DictReader(handle)
        if "mesh" in table.fieldnames:
            return {(int(row["east"]), int(row["north"])): (float(row["mesh"]),float(row["slope"])) for row in table}
        heights={(int(row["east"]),int(row["north"])):float(row["asl"]) for row in table}
    def derivative(x,y,dx,dy):
        minus=(x-dx,y-dy); plus=(x+dx,y+dy)
        if minus not in heights: minus=(x,y)
        if plus not in heights: plus=(x,y)
        return (heights[plus]-heights[minus])/dist(plus,minus)
    return {(x,y):(h,degrees(atan(hypot(derivative(x,y,2,0),derivative(x,y,0,2))/(1+h/MUN_RADIUS))))
            for (x,y),h in heights.items()}


def height_at(survey, east, north):
    x, y = 2 * floor(east / 2), 2 * floor(north / 2)
    u, v = (east - x) / 2, (north - y) / 2
    return sum(survey[x + 2*i, y + 2*j][0] * wx * wy
               for i, wx in enumerate((1-u, u)) for j, wy in enumerate((1-v, v)))


def supporting_grades(shoes):
    """Ground planes touching three distinct rigid shoes and clearing the others."""
    for tripod in combinations(shoes, 3):
        grade = (0, 0)
        for _ in range(12):
            def clearance(point):
                x, y, z = point
                return z - grade[0]*x - grade[1]*y
            a, b, c = (max(foot, key=clearance) for foot in tripod)
            bx, by, bz = (v-u for u, v in zip(a, b))
            cx, cy, cz = (v-u for u, v in zip(a, c))
            det = bx*cy - by*cx
            if abs(det) < .001:
                break
            fitted = ((bz*cy - by*cz)/det, (bx*cz - bz*cx)/det)
            if dist(fitted, grade) < 1e-8:
                if all(clearance(p) <= clearance(a)+1e-6 for shoe in shoes for p in shoe):
                    yield fitted
                break
            grade = fitted


def installed_ground_fit(survey, root):
    """Compare the exported ground contacts at their docked poses on both lateral approaches."""
    import expansion_parts as ex
    from attachments import add, rotate
    from config import read_node
    from parts import HAB_PORT_X
    from vendor.mu import Mu
    from verify import one

    # Locate every room from the two actual stock capture faces at each connection.
    centers = {ex.PASSAGE: (HAB_PORT_X - ex.PORTS[ex.PASSAGE]["west"][0][0], 0)}
    for host, side, child, mate in ((ex.PASSAGE,"east",ex.JUNCTION,"west"), (ex.JUNCTION,"east",ex.COLLAR,"west"),
                                    (ex.COLLAR,"east",ex.HALL,"west"), (ex.JUNCTION,"north",ex.ELBOW,"south"),
                                    (ex.ELBOW,"west",ex.LAB,"east")):
        centers[child] = tuple(centers[host][i]+ex.PORTS[host][side][0][i]-ex.PORTS[child][mate][0][i] for i in (0,1))
    radius = MUN_RADIUS+HABITAT_PAD.ground_asl
    to_grid = MUN_RADIUS/radius
    bearing = radians(HABITAT_HEADING)
    slopes = {}
    departure = shoe_center = max_radius = 0
    for kind, (cx, cy) in centers.items():
        feet_part = ex.FRAME if kind == ex.HALL else kind
        cfg = read_node(root/"GameData/FAMSeasons/Season2/Parts"/(feet_part+".cfg")).children("PART")[0]
        model = Mu().read(str(root/"GameData"/(one(cfg.children("MODEL")[0],"model")+".mu")))
        feet = []
        for obj in model.obj.children:
            if not obj.transform.name.startswith(("Passage foot","Leveling shoe")):
                continue
            t = obj.transform
            rim = [add(t.localPosition,rotate(t.localRotation,tuple(a*b for a,b in zip(p,t.localScale)))) for p in obj.collider.mesh.verts]
            floor_z = min(p[2] for p in rim)
            sole = [(x,y) for x,y,z in rim if z <= floor_z+.0001]
            feet.append(sole)
            if kind==ex.HALL:
                max_radius = max(max_radius, *(hypot(x,y) for x,y in sole))
                center = tuple((min(p[i] for p in sole)+max(p[i] for p in sole))/2 for i in (0,1))
                shoe_center = max(shoe_center,hypot(*center))
        if len(feet) != (6 if kind == ex.ELBOW else 4):
            raise ValueError(f"{kind} has incomplete ground contacts")
        for sign in (-1, 1):
            shoes = []
            for sole in feet:
                projected = []
                for x,y in sole:
                    u,v = sign*(cx+x), sign*(cy+y)
                    east,north = u*cos(bearing)+v*sin(bearing), v*cos(bearing)-u*sin(bearing)
                    # The polar grid uses datum metres; the docked model is measured at the local surface radius.
                    z = height_at(survey,east*to_grid,north*to_grid) - HABITAT_PAD.ground_asl
                    z -= (east*east + north*north)/(2*radius)
                    departure = max(departure,abs(z-HABITAT_PAD.grade[0]*east-HABITAT_PAD.grade[1]*north))
                    projected.append((east,north,z))
                shoes.append(projected)
            grades = list(supporting_grades(shoes))
            if not grades:
                raise ValueError(f"{kind} has no three-shoe support on the measured ground")
            slopes[kind,sign] = grades
    # Compare each mating pair while the sections still rest independently on the terrain.
    # Use the range over every supporting tripod. The crown is fully carried by the junction.
    pairs = ((None, ex.PASSAGE), (ex.PASSAGE,ex.JUNCTION), (ex.JUNCTION,ex.COLLAR),
             (ex.COLLAR,ex.HALL), (ex.JUNCTION,ex.ELBOW), (ex.ELBOW,ex.LAB))
    differences = ((degrees(atan2(hypot(a-c,b-d,a*d-b*c),1+a*c+b*d)),left,right)
                   for sign in (-1,1) for left,right in pairs
                   for a,b in (slopes[left,sign] if left else [HABITAT_PAD.grade]) for c,d in slopes[right,sign])
    relative = max(differences,key=lambda hit: hit[0])
    tilt = max(degrees(atan(hypot(*g))) for values in slopes.values() for g in values)
    if departure > .035:
        raise ValueError(f"An installed sole departs from the habitat ground plane by {departure:.3f} m")
    print(f"Installed hall shoe radius {shoe_center:.3f} m, outer sole {max_radius:.3f} m; all room soles within {departure:.3f} m of "
          f"the habitat plane. Maximum independent three-shoe tilt {tilt:.3f}°, "
          f"adjacent ground-plane difference {relative[0]:.3f}° ({relative[1] or 'habitat'} / {relative[2]}).")


def check_ground_fit(survey, root):
    from attachments import add, local_direction, rotate, world_direction, world_point
    from config import read_node
    from scenarios import MUN_RADIUS, Surface
    from season2_scenarios import EXPANSION
    from vendor.mu import Mu
    from verify import floats, one
    from yard_delivery import FREIGHT_LANDER

    for pad in (*PADS.values(), HALL_PAD, HABITAT_PAD, ANNEX_PAD, FERRY_PAD, FALCON_PAD):
        x, y = pad.east, pad.north
        scale = 1 + pad.ground_asl / MUN_RADIUS
        east = (height_at(survey, x+2, y) - height_at(survey, x-2, y)) / (4*scale)
        north = (height_at(survey, x, y+2) - height_at(survey, x, y-2)) / (4*scale)
        if abs(height_at(survey, x, y) - pad.ground_asl) > .003 or dist(pad.grade, (east, north)) > .0005:
            raise ValueError(f"{pad.name} no longer matches the loaded terrain")

    # Read the load-bearing edges from the released Unity collider, not the visible skin.
    cfg = read_node(root / "GameData/FAMSeasons/Season2/Parts" / (FREIGHT_LANDER + ".cfg")).children("PART")[0]
    mu = Mu().read(str(root / "GameData" / (one(cfg.children("MODEL")[0], "model") + ".mu")))
    feet = []
    for node in mu.obj.children:
        if node.transform.name == "Landing shoe":
            box, t = node.collider, node.transform
            for dx in (-.5, .5):
                for dy in (-.5, .5):
                    corner = add(box.center, (dx * box.size[0], dy * box.size[1], -.5 * box.size[2]))
                    bx, by, bz = add(t.localPosition, rotate(t.localRotation, corner))
                    feet.append((bx, bz, by))
    if len(feet) != 16:
        raise ValueError("The four exported freight shoes must have sixteen lower corners")

    yard = read_node(root / "saves/scenarios" / (EXPANSION + ".sfs")).children("GAME")[0].children("FLIGHTSTATE")[0]
    worst = 0
    frames = 0
    for vessel in yard.children("VESSEL"):
        frame = next((p for p in vessel.children("PART") if p.values("name") == [FREIGHT_LANDER]), None)
        if frame is None:
            continue
        lat, lon, alt = (float(one(vessel, k)) for k in ("lat", "lon", "alt"))
        east, north = offset_from_home(lat, lon)
        level = floats(Surface(lat, lon).rotation())
        position, rotation = (floats(one(frame, k)) for k in ("position", "rotation"))
        for foot in feet:
            local = world_point(position, rotation, foot)
            dx, dz, dy = local_direction(level, world_direction(floats(one(vessel, "rot")), local))
            scale = MUN_RADIUS / (MUN_RADIUS + alt)
            terrain = height_at(survey, east + dx*scale*cos(radians(LATITUDE))/cos(radians(lat)), north + dy*scale)
            clearance = alt + dz - terrain
            if abs(clearance) > .035:
                raise ValueError(f"{one(vessel, 'name')}: landing shoe is {clearance:+.3f} m from the terrain")
            worst = max(worst, abs(clearance))
        frames += 1
    if frames != len(PADS):
        raise ValueError("A freight frame is missing from the ground check")

    # These two rectangles enclose the complete assembled wing, including its rear
    # laboratory and hall feet, when built from either lateral port of the historic hull.
    total = max(abs(survey[x, y][0] - HABITAT_PAD.ground_asl -
                    (HABITAT_PAD.grade[0]*x + HABITAT_PAD.grade[1]*y)*(1+HABITAT_PAD.ground_asl/MUN_RADIUS))
                for sign in (-1, 1) for i in range(-4, 21, 2) for j in range(-6, 9, 2)
                for x, y in [(sign*i, sign*j)])
    if total > .035:
        raise ValueError(f"The assembled docking plane departs from its supporting terrain by {total:.3f} m")
    print(f"{frames} freight frames, {len(feet)*frames} exported shoe corners; maximum terrain error {worst:.3f} m. "
          f"Departure from the historic ground plane under both complete wing layouts: {total:.3f} m.")
    installed_ground_fit(survey, root)


def check_routes(survey):
    """Keep the other freight and the existing crew buildings clear throughout a loaded approach."""
    # The jib's counterweight opens north. Keep the final straight drive and its
    # run-in clear even when all eight empty frames are on their marked stands.
    jib = PADS["jib"]
    for role, (east, north) in FRAME_PARKING.items():
        along = min(max(north, jib.north), jib.north + 34)
        if hypot(east - jib.east, north - along) < 10:
            raise ValueError(f"The {role} parking stand obstructs the tractor's approach beneath the jib")
    for role, stand in FRAME_PARKING.items():
        grade = max(survey[stand[0] + x, stand[1] + y][1] for x in range(-4, 6, 2) for y in range(-4, 6, 2))
        assert grade < 5.5, (role, grade)
        assert all(dist(stand, p) >= 14 for k, p in FRAME_PARKING.items() if k != role), role
        assert all(dist(stand, (p.east, p.north)) >= 12 for p in PADS.values()), role
    for pad in [*PADS.values(), HALL_PAD]:
        origin = (pad.east, pad.north)
        assert abs(survey[origin][0] - pad.ground_asl) < .002, pad.name
        grade = max(survey[pad.east + x, pad.north + y][1]
                    for x in range(-6, 8, 2) for y in range(-6, 8, 2))
        assert grade < 5.5, (pad.name, grade)
        parked = [(p.east, p.north) for p in PADS.values() if p != pad]
        obstacles = [*parked, *FRAME_PARKING.values(), HISTORIC, ANNEX, FERRY]
        todo, cost = [(0, origin)], {origin: 0}
        while todo:
            length, point = heappop(todo)
            if length != cost[point]:
                continue
            if point == APPROACH:
                break
            for dx, dy in ((0, 2), (0, -2), (-2, 0), (2, 0)):
                next_point = point[0] + dx, point[1] + dy
                # The loaded rig's path needs a usable strip either side of its centreline.
                samples = [(next_point[0] + x, next_point[1] + y)
                           for x, y in ((-4, 0), (4, 0), (0, -4), (0, 4), (0, 0))]
                if any(point not in survey or survey[point][1] > 11 for point in samples):
                    continue
                if any(dist(next_point, obstruction) < 10 for obstruction in obstacles):
                    continue
                if length + 2 < cost.get(next_point, float("inf")):
                    cost[next_point] = length + 2
                    heappush(todo, (length + 2, next_point))
        else:
            raise ValueError(f"No surveyed loaded route for {pad.name}")
        print(f"{pad.name}: terrain {pad.ground_asl:.3f} m ASL, max pad grade {grade:.2f}°, "
              f"clear grid route to the assembly approach {length} m")


def terrain(survey):
    # A two-metre sample cell maps to twelve image pixels. Interpolate the
    # contour crossings on its four edges to retain the measured surface shape.
    scale = 6
    def xy(x, y):
        return (x + 84) * scale, (42 - y) * scale

    field = Image.new("RGB", (168 * scale + 1, 126 * scale + 1), "#293a3c")
    draw = ImageDraw.Draw(field)
    heights = [survey[x, y][0] for x in range(-84, 85, 2) for y in range(-84, 43, 2)]
    relief = max(heights) - min(heights)
    contour = next((step for step in (.1, .25, .5, 1, 2, 5, 10) if relief / step <= 12), 20)
    for x in range(-84, 84, 2):
        for y in range(-84, 42, 2):
            corners = [(x, y + 2), (x + 2, y + 2), (x + 2, y), (x, y)]
            heights = [survey[p][0] for p in corners]
            steep = survey[x, y][1] > 20
            color = (62, 55, 48) if steep else (41, 58, 60)
            shade = round((sum(heights) / 4 - HABITAT_PAD.ground_asl) / max(relief, .1) * 25)
            draw.rectangle((xy(x, y + 2), xy(x + 2, y)),
                           fill=tuple(max(0, min(255, v + shade)) for v in color))
            for index in range(ceil(min(heights) / contour), floor(max(heights) / contour) + 1):
                level = index * contour
                crosses = []
                for i, a in enumerate(corners):
                    j = (i + 1) % 4
                    ha, hb = heights[i], heights[j]
                    if min(ha, hb) <= level < max(ha, hb):
                        t = (level - ha) / (hb - ha)
                        b = corners[j]
                        crosses.append(xy(a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1])))
                if len(crosses) == 2:
                    draw.line(crosses, fill="#7c7061" if steep else "#596f70", width=1)
    for value in range(-80, 85, 20):
        draw.line((xy(value, -84), xy(value, 42)), fill="#4a5858")
    for value in range(-80, 42, 20):
        draw.line((xy(-84, value), xy(84, value)), fill="#4a5858")
    return field, xy, contour


def draw_map(survey, output):
    paper, ink, muted, gold, green = "#192226", "#f3eee1", "#afbfbd", "#efbd70", "#a9cac1"
    chart = Image.new("RGB", (1580, 1000), paper)
    d = ImageDraw.Draw(chart)
    d.text((54, 34), "Shackleton freight yard", font=font(54, True), fill=ink)
    d.text((56, 103), f"Jamestown expansion   /   Mun south polar shelf   /   "
                      f"{abs(LATITUDE):.4f}° {'S' if LATITUDE<0 else 'N'}, {abs(LONGITUDE):.4f}° {'W' if LONGITUDE<0 else 'E'}",
           font=font(23), fill=muted)
    field, xy, contour = terrain(survey)
    f = ImageDraw.Draw(field)
    jib = PADS["jib"]
    x, start = xy(jib.east, jib.north + 34)
    _, end = xy(jib.east, jib.north + 6.5)
    for y in range(int(start), int(end) - 7, 13):
        f.line((x, y, x, min(y + 7, end - 7)), fill=green, width=2)
    f.polygon(((x, end), (x - 5, end - 8), (x + 5, end - 8)), fill=green)
    f.text((x + 10, start), "Jib approach", font=font(17), fill=green, stroke_width=2, stroke_fill=paper)
    for code, role in YARD.items():
        p = PADS[role]
        x, y = xy(p.east, p.north)
        f.rectangle((x - 35, y - 35, x + 35, y + 35), outline="#adb3a0", width=1)
        f.ellipse((x - 14, y - 14, x + 14, y + 14), fill=gold)
        f.text((x, y), code, font=font(18, True), fill=paper, anchor="mm", stroke_width=0)
        x, y = xy(*FRAME_PARKING[role])
        f.rectangle((x-11, y-11, x+11, y+11), outline=green, fill="#293a3c", width=2)
        f.text((x, y), code, font=font(14, True), fill=ink, anchor="mm")
    for point, caption, dx, dy in ((HISTORIC, "Jamestown", -8, -38), (ANNEX, "Repaired annex", 13, -22),
                                    (FERRY, "Rescue LSAM", 13, 6)):
        x, y = xy(*point)
        f.rectangle((x - 5, y - 5, x + 5, y + 5), fill=ink)
        f.text((x + dx, y + dy), caption, font=font(18, True), fill=ink, stroke_width=2, stroke_fill="#2d3939")
    px, py = xy(HALL_PAD.east, HALL_PAD.north)
    f.ellipse((px - 22, py - 22, px + 22, py + 22), outline=green, width=2)
    f.line((px - 13, py, px + 13, py), fill=green, width=2)
    f.line((px, py - 13, px, py + 13), fill=green, width=2)
    f.text((px, py + 31), "Hall approach", anchor="mt", fill=ink, font=font(17), stroke_width=2, stroke_fill=paper)
    f.text(xy(75, 35), "N", fill=ink, font=font(18, True), anchor="mm")
    x, y = xy(75, 28)
    f.polygon(((x, y - 13), (x - 6, y + 8), (x, y + 4), (x + 6, y + 8)), fill=ink)
    x, y = xy(47, -72)
    f.line((x, y, x + 120, y), fill=ink, width=3)
    for tx in (x, x + 120):
        f.line((tx, y - 6, tx, y + 6), fill=ink, width=3)
    f.text((x + 60, y + 8), "20 m", anchor="mt", font=font(16), fill=ink)
    chart.paste(field, (54, 174))
    d.rectangle((53, 173, 54 + field.width, 174 + field.height), outline="#718082", width=1)
    left = 1110
    d.text((left, 176), "Advance freight", fill=ink, font=font(30, True))
    for i, (code, role) in enumerate(YARD.items()):
        y = 249 + i * 55
        p = PADS[role]
        d.ellipse((left, y - 13, left + 27, y + 14), fill=gold)
        d.text((left + 14, y), code, font=font(17, True), anchor="mm", fill=paper)
        d.text((left + 43, y), p.name, anchor="lm", fill=ink, font=font(23))
    d.line((left, 697, 1520, 697), fill="#49585a")
    for i, line in enumerate(("Gold circles mark loaded freight.", "Park each empty frame on the",
                              "matching outlined square.", f"Terrain contours are {contour:g} m apart.")):
        d.text((left, 729 + 32 * i), line, fill=muted, font=font(20))
    d.text((55, 954), "Standard scenario site  •  Ground sampled in KSP 1.12.5 at 2 m intervals",
           fill=muted, font=font(19))
    output.parent.mkdir(parents=True, exist_ok=True)
    chart.save(output, quality=94, subsampling=0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("survey", type=Path, help="Loaded 2 m terrain grid with east,north,asl or east,north,mesh,slope")
    parser.add_argument("output", type=Path)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1],
                        help="Extracted release or workspace containing the expansion scene and freight colliders")
    args = parser.parse_args()
    samples = load_survey(args.survey)
    check_ground_fit(samples, args.root)
    check_routes(samples)
    draw_map(samples, args.output)
