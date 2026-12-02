"""Sea Dragon's Jamestown manifests and open-bottom lunar freight landers.

One set of craft definitions covers the ocean launch and the already-flown advanced
landings during Jamestown Expansion. All lengths in the hardware below are Blender metres above the
lander feet; the craft and stock ConfigNodes use KSP +Y up.
"""

from copy import deepcopy
from dataclasses import replace
from itertools import product
from math import cos, exp, pi, radians, sin, tan, tau

from attachments import add, minus, world_point
from config import Node
import expansion_fleet as fleet
import expansion_parts as ex
from hardware import module, resource
from models import Surface, box_collider, finish_model, node
from parts import ROOT
from season2_fleet import rotation
import season2_hardware as hw

FREIGHT_LANDER = "famYardFreightLander"
ADAPTER = "famYardLaunchAdapter"
RING = "famYardFreightRing"
RESERVE_TANK = "famYardTransferTrimTank"
CARGO_NAMES = {
    ex.MOVER: "Tractor",
    ex.HOIST: "Lifting Jib",
    ex.PASSAGE: "Straight Passage",
    ex.JUNCTION: "Control Room",
    ex.COLLAR: "Short Collar",
    ex.ELBOW: "Passage Elbow",
    ex.LAB: "Laboratory",
    ex.CROWN: "Solar Crown",
}
MANIFESTS = {
    "A": (ex.HOIST, ex.MOVER),
    "B": (ex.PASSAGE, ex.JUNCTION),
    "C": (ex.ELBOW, ex.LAB),
    "D": (ex.COLLAR, ex.CROWN),
}
# The ground and the four stacking shoes are load-bearing planes. Each freight ring
# and the launch adapter have sockets directly beneath all four yoke uprights.
FOOT_X, FOOT_Y = 3.04, 1.64
ENGINE_X, ENGINE_Y = 3.54, 0.88
ORIGINAL_ENGINE_X, ORIGINAL_ENGINE_Y = 3.16, 1.14
CORNERS = tuple(product((-1, 1), repeat=2))
LANDER_ORIGIN = 3.05
CARGO_PINS = 5.84
CEILING = 6.15
RING_HEIGHT = 0.27
ADAPTER_DECK = 0.54
TANK_TONNES = 3.0
DESCENT_BUDGET = 900.0  # 15 km polar orbit to the designated cargo touchdown site
FLYAWAY_BUDGET = 300.0  # an empty yoke from rest to rest
CANT = radians(23)
VAC_EXHAUST = 320 * 9.80665 * cos(CANT)
JUNIOR = "dockingPort3"
FLIP = rotation((1, 0, 0), pi)
# Place the asymmetric freight within the shroud. The lifting hook of the stowed
# jib projects forward of its axles. Nothing has to fold through the pressure hull.
LANDER_CENTER = {ex.HOIST: (0, -1.10), ex.ELBOW: (-0.5, 1.54)}
# The stock M1 suspension has 0.20 m of stroke (0.25 m at the part's 1.25 model scale).
# Let the lander take the touchdown on its own shoes before the wheeled cargo settles.
WHEEL_SHIPPING_GAP = {ex.MOVER: 0.30, ex.HOIST: 0.30}


def surface_root_height(kind):
    return ex.ORIGIN_Z[kind] - ex.PIECE_FLOOR.get(kind, 0) + WHEEL_SHIPPING_GAP.get(kind, 0)


def bridle(kind, legacy=False):
    # The collar and straight tube have exactly the same handling fitting and bridle.
    name = "famYardSling" + CARGO_NAMES[ex.PASSAGE if kind == ex.COLLAR else kind].replace(" ", "")
    return name + ("Raised" if kind in WHEEL_SHIPPING_GAP and not legacy else "")


def attachment(kind, legacy=False):
    """Bottom of the upside-down, carrier-side stock port, relative to the yoke feet."""
    cx, cy = LANDER_CENTER.get(kind, (0, 0))
    gap = 0 if legacy else WHEEL_SHIPPING_GAP.get(kind, 0)
    if kind == ex.MOVER:
        return -cx, -cy, ex.LIFT + ex.DOCK_DEPTH + gap
    x, y, z = ex.HANDLING_SEATS[kind]
    return x - cx, y - cy, z - ex.PIECE_FLOOR[kind] + 2 * ex.JR_DEPTH + gap


def point(p):
    x, y, z = p
    return x, z - LANDER_ORIGIN, y


def grounded(p):
    x, y, z = p
    return x, y, z - LANDER_ORIGIN


def stack(cfg, name, p, sign, size):
    cfg.add("node_stack_" + name, ", ".join(f"{v:.8g}" for v in (*p, 0, sign, 0, size)))


def definition(kind, name, category, mass, cost, description):
    cfg = Node(
        "PART",
        name=kind,
        module="Part",
        author="For All Kerbalkind",
        rescaleFactor=1,
        TechRequired=ex.TECH,
        entryCost=2 * cost,
        cost=cost,
        category=category,
        subcategory=0,
        title=name,
        manufacturer="Jamestown Flight Works",
        description=description,
        attachRules="1,0,1,1,0",
        mass=f"{mass:g}",
        dragModelType="default",
        maximum_drag=0.2,
        minimum_drag=0.2,
        angularDrag=2,
        crashTolerance=16,
        breakingForce=480,
        breakingTorque=480,
        maxTemp=1700,
        bulkheadProfiles="size1, size3",
        tags="jamestown freight mun cargo sea dragon",
    )
    return cfg.child(Node("MODEL", model="FAMSeasons/Season2/Parts/" + kind))


def flight_parts():
    p = definition(
        FREIGHT_LANDER,
        "Jamestown straddle cargo lander",
        "FuelTank",
        1.46,
        6050,
        "Independent four-engine lander for a single surface load. Touch down on the outer shoes. "
        "Release the stock cargo port at idle, lift off and park empty beyond the unloading area.",
    )
    # KSP assigns the separated vessel its highest part vesselType during
    # Vessel.Initialize(), before reading the saved tracking name.
    p.add("vesselType", "Lander")
    stack(p, "cargo", point((0, 0, CARGO_PINS)), -1, 1)
    stack(p, "upper", point((0, 0, CEILING)), 1, 3)
    stack(p, "lower", point((0, 0, 0)), -1, 3)
    for i, (sx, sy) in enumerate(CORNERS):
        # Existing saves keep their original four mounts. The same thrust shelf
        # also carries each new outrigger at its actual outboard mating face.
        for label, x, y, angle in (("spark", ORIGINAL_ENGINE_X, ORIGINAL_ENGINE_Y, radians(18)),
                                   ("outboard", ENGINE_X, ENGINE_Y, CANT)):
            mount = point((sx*x, sy*y, 1.04))
            p.add("node_stack_"+label+str(i),
                  ", ".join(f"{v:.8g}" for v in (*mount,sx*sin(angle),-cos(angle),0,0)))
    ex.command(p, 860, 8.0)
    p.child(
        module(
            "ModuleDataTransmitter",
            antennaType="DIRECT",
            antennaPower=5000000,
            packetInterval=0.6,
            packetSize=2,
            packetResourceCost=8,
            requiredResource="ElectricCharge",
        )
    )
    p.child(resource("LiquidFuel", 270)).child(resource("Oxidizer", 330))
    yield p
    for kind, legacy in bridle_variants():
        ident = bridle(kind, legacy)
        cfg = definition(
            ident,
            f"Freight bridle • {CARGO_NAMES[kind]}" + (" (long)" if legacy else ""),
            "Structural",
            0.085,
            180,
            "A four-point flight restraint between this load’s stock pickup and a straddle cargo lander.",
        )
        cfg.add("fuelCrossFeed", "False")
        stack(cfg, "cargo", point(attachment(kind, legacy)), -1, 1 if kind == ex.MOVER else 0)
        stack(cfg, "frame", point((0, 0, CARGO_PINS)), 1, 1)
        yield cfg
    p = definition(
        RING,
        "Sea Dragon four-shoe shipping ring",
        "Coupling",
        0.19,
        465,
        "Release the upper landing unit in polar orbit and coast clear before ignition. The four seats carry ascent loads.",
    )
    p.add("fuelCrossFeed", "False")
    stack(p, "top", (0, RING_HEIGHT / 2, 0), 1, 3)
    stack(p, "bottom", (0, -RING_HEIGHT / 2, 0), -1, 3)
    # A stock-style separator releases both ends. Neither landing unit takes a
    # shipping ring down to the surface or carries it through its flyaway.
    p.child(
        module(
            "ModuleDecouple",
            isOmniDecoupler=True,
            ejectionForce=2,
            stagingEnabled=False,
            menuName="Release shipping ring",
            stagingToggleEnabledEditor=True,
        )
    )
    yield p
    p = definition(
        ADAPTER,
        "Sea Dragon yard freight adapter",
        "Payload",
        0.79,
        2050,
        "Four freight bearings and a wide clamshell. Open the shell in vacuum and retain the transfer "
        "stage through polar capture. Release its last landing unit at the upper deck.",
    )
    p.add("vesselType", "Ship")
    p.add("fuelCrossFeed", "False")
    stack(p, "top", (0, ADAPTER_DECK, 0), 1, 3)
    stack(p, "bottom", (0, -0.49, 0), -1, 3)
    ex.command(p, 420, 2.0)
    p.child(
        module(
            "ModuleDataTransmitter",
            antennaType="DIRECT",
            antennaPower=5000000,
            packetInterval=0.6,
            packetSize=2,
            packetResourceCost=8,
            requiredResource="ElectricCharge",
        )
    )
    yield p
    # One fifth of a 25 t Sea Dragon upper tank, at the same working bore and
    # length per tonne. This preserves transfer margin with the tractor's Z-4K.
    h = hw.CATALOG[hw.UPPER].height / 10
    p = definition(
        RESERVE_TANK,
        "Sea Dragon extended transfer tank",
        "FuelTank",
        0.53,
        1420,
        "A full-diameter, five-ton transfer tank section for the heaviest shipment.",
    )
    stack(p, "top", (0, h, 0), 1, 3)
    stack(p, "bottom", (0, -h, 0), -1, 3)
    p.child(resource("LiquidFuel", 450)).child(resource("Oxidizer", 550))
    yield p


def lander_mesh():
    skin, root = Surface(), node(FREIGHT_LANDER)

    def box(name, p, size, colour, *, collision=True):
        skin.box(grounded(p), size, colour)
        if collision:
            box_collider(root, name, grounded(p), size)

    def beam(a, b, diameter, colour):
        skin.beam(grounded(a), grounded(b), diameter, colour, 10)

    # Four corner towers instead of a low deck. The cargo and its own supports
    # reach undisturbed ground; the entire fixture can withdraw straight upward.
    for sx, sy in CORNERS:
        x, y = sx * FOOT_X, sy * FOOT_Y
        skin.lathe(
            [
                (-LANDER_ORIGIN, 0.32),
                (0.055 - LANDER_ORIGIN, 0.34),
                (0.115 - LANDER_ORIGIN, 0.22),
                (0.16 - LANDER_ORIGIN, 0.093),
            ],
            "alloy",
            24,
            orient=lambda dx, dy, z: (x + 0.62 * dx, y + dy, z),
        )
        box_collider(root, "Landing shoe", grounded((x, y, 0.046)), (0.34, 0.53, 0.092))
        box("Pylon", (x, y, 3.04), (0.15, 0.15, 5.84), "white")
        for h in (0.28, 1.20, 3.55, 5.76):
            box("Truss joint", (x, y, h), (0.235, 0.235, 0.12), "gold", collision=False)
        box("Upper bearing", (x, y, CEILING - 0.075), (0.49, 0.45, 0.15), "alloy")
        # The shoe's knee brace folds towards the open end. Both struts stay
        # inside the lateral plane of the post, entirely away from the nozzle.
        for dx in (-0.065, 0.065):
            elbow = (x + dx, y + sy * 0.205, 0.81)
            beam((x + dx, y, 0.20), elbow, 0.036, "steel")
            beam(elbow, (x + dx, y, 1.55), 0.036, "steel")
        tx, ty = sx * ENGINE_X, sy * ENGINE_Y
        # Insulated cylindrical tanks and bare stock Sparks occupy four outboard
        # corners. The pressure hull is completely outside the vertical exhausts.
        # A sloping engine flange connects the actual Spark's top plane to the
        # horizontal tank. Both left and right exhausts point away from the load.
        n = 32
        bottom, top = [], []
        for i in range(n):
            x0, y0 = 0.245 * cos(tau * i / n), 0.245 * sin(tau * i / n)
            bottom.append(grounded((tx + cos(CANT) * x0, ty + y0, 1.04 + sx * sin(CANT) * x0)))
            top.append(grounded((tx + 0.19 * cos(tau * i / n), ty + 0.19 * sin(tau * i / n), 1.25)))
        for i in range(n):
            j = (i + 1) % n
            skin.face((bottom[i], bottom[j], top[j], top[i]), "steel" if i % 4 else "alloy")
        # The inboard end of the dogleg thrust shelf preserves the contact face
        # for Sparks already mounted to these nodes in existing vessels.
        ox, oy = sx*ORIGINAL_ENGINE_X, sy*ORIGINAL_ENGINE_Y
        tilt = radians(18)
        old_plate = [(ox + .21*cos(tilt)*cos(tau*i/n), oy + .21*sin(tau*i/n),
                      1.04 + sx*.21*sin(tilt)*cos(tau*i/n)) for i in range(n)]
        for i in range(n):
            j = (i+1)%n
            skin.face((grounded(old_plate[j]),grounded(old_plate[i]),top[i],top[j]),"alloy")
            skin.face((grounded((ox,oy,1.04)),grounded(old_plate[j]),grounded(old_plate[i])),"steel")
        prof = [
            (1.25, 0.19),
            (1.30, 0.33),
            (1.43, 0.41),
            (2.71, 0.41),
            (2.91, 0.37),
            (3.10, 0.21),
            (3.17, 0.07),
        ]
        skin.lathe(
            [(h - LANDER_ORIGIN, r) for h, r in prof],
            "ivory",
            32,
            (tx, ty),
            stripe=lambda band, sector: "gold" if band in (1, 4) else "steel" if band == 0 else "ivory",
        )
        box_collider(root, "Tank shell", grounded((tx, ty, 2.13)), (0.65, 0.65, 1.67))
        # Two triangulated shelves support the complete fuel pod and the stock
        # engine above the flange. The lower deck is clear all the way to soil.
        for height in (1.47, 2.66):
            beam((x,y,height), (tx,ty,height), .091, "alloy")
            beam((x,y,height+.39), (tx-sx*.14,ty+sy*.14,height), .060, "steel")
        beam((x,y,1.52),(tx-sx*.15,ty+sy*.15,2.50),.057,"alloy")
        beam((tx, ty, 3.10), (x, y, 3.54), 0.038, "copper")
        # Vertical braces stay entirely in the side towers. Both ends are open.
        beam((x, y, 0.22), (x, -y, 2.85), 0.045, "alloy")
        beam((x, y, 2.85), (x, -y, 5.80), 0.045, "alloy")
        # A pair of open overhead space frames keeps a clear line for the detachable sling.
        for h in (5.88, 6.06):
            beam((x, y, h), (-x, y, h), 0.062, "alloy")
            beam((x, y, h), (x, -y, h), 0.062, "alloy")
        beam((x, y, 6.04), (sx * 0.64, sy * 0.46, CARGO_PINS), 0.085, "white")
        beam((sx * 0.64, sy * 0.46, CARGO_PINS), (-sx * 0.64, sy * 0.46, CARGO_PINS), 0.073, "alloy")
        beam((sx * 0.64, sy * 0.46, CARGO_PINS), (sx * 0.64, -sy * 0.46, CARGO_PINS), 0.073, "alloy")
        box("Cargo bearing", (sx * 0.64, sy * 0.46, CARGO_PINS + 0.026), (0.22, 0.19, 0.082), "gold")
    for sx in (-1, 1):
        box("Avionics and solar seat", (sx * FOOT_X, 0, 4.52), (0.40, 1.00, 0.71), "ivory")
        box("Telemetry bezel", (sx * FOOT_X, 0.505, 4.52), (0.24, 0.018, 0.24), "ink", collision=False)
        beam((sx * FOOT_X, 0, 3.72), (sx * FOOT_X, 0, 4.23), 0.04, "copper")
    return finish_model(root, skin)


def bridle_variants():
    for kind in CARGO_NAMES:
        if kind != ex.COLLAR:
            yield kind, False
        if kind in WHEEL_SHIPPING_GAP:
            yield kind, True


def bridle_mesh(kind, legacy=False):
    skin, root = Surface(), node(bridle(kind, legacy))
    x, y, z = attachment(kind, legacy)
    radius = 0.43 if kind == ex.MOVER else 0.26
    skin.lathe(
        [
            (z - LANDER_ORIGIN, radius),
            (z + 0.055 - LANDER_ORIGIN, radius),
            (z + 0.12 - LANDER_ORIGIN, radius * 0.73),
        ],
        "gold",
        24,
        (x, y),
    )
    box_collider(root, "Cargo head", grounded((x, y, z + 0.05)), (radius * 1.35, radius * 1.35, 0.10))
    for sx, sy in CORNERS:
        foot = (x + sx * radius * 0.58, y + sy * radius * 0.58, z + 0.10)
        top = (sx * 0.64, sy * 0.46, CARGO_PINS)
        skin.beam(grounded(foot), grounded(top), 0.036, "steel", 10)
        mid = tuple(a * 0.80 + b * 0.20 for a, b in zip(foot, top))
        sleeve = tuple(a * 0.71 + b * 0.29 for a, b in zip(foot, top))
        skin.beam(grounded(mid), grounded(sleeve), 0.059, "gold", 12)
        skin.box(grounded((top[0], top[1], top[2] - 0.032)), (0.21, 0.17, 0.064), "steel")
    return finish_model(root, skin)


def shipping_mesh(kind):
    skin, root = Surface(), node(kind)
    if kind == RESERVE_TANK:
        h = hw.CATALOG[hw.UPPER].height / 10
        skin.lathe(
            [
                (-h, 2.46),
                (-h + 0.05, 2.50),
                (-h + 0.12, 2.49),
                (-h + 0.15, 2.46),
                (h - 0.18, 2.46),
                (h - 0.15, 2.49),
                (h - 0.06, 2.50),
                (h, 2.46),
            ],
            "ivory",
            64,
            stripe=lambda band, sector: "steel"
            if band in (0, 2, 4, 6)
            else ("ink" if band == 3 and sector % 16 in (0, 1, 2) else "ivory"),
        )
        from models import hull_collider

        hull_collider(root, [(-h, 2.46), (h, 2.46)], 32)
        return finish_model(root, skin)
    z = ADAPTER_DECK if kind == ADAPTER else RING_HEIGHT / 2
    for sx, sy in CORNERS:
        x, y = sx * FOOT_X, sy * FOOT_Y
        for h in (z - 0.20, z - 0.07):
            skin.beam((x, y, h), (-x, y, h), 0.06, "alloy")
            skin.beam((x, y, h), (x, -y, h), 0.06, "alloy")
        skin.box((x, y, z - 0.048), (0.51, 0.48, 0.096), "gold")
        skin.box((x, y, z - 0.203), (0.48, 0.45, 0.12), "steel")
        box_collider(root, "Loading shoe", (x, y, z - 0.135), (0.50, 0.45, 0.27))
        if kind == ADAPTER:
            skin.beam((sx * 2.03, sy * 1.10, -0.27), (x, y, z - 0.1), 0.115, "alloy")
            skin.beam((sx * 1.45, sy * 1.41, -0.27), (x, y, z - 0.1), 0.071, "gold")
    if kind == ADAPTER:
        skin.lathe(
            [
                (-0.49, 2.48),
                (-0.42, 2.50),
                (-0.33, 2.50),
                (-0.10, 3.18),
                (0.05, 3.49),
                (0.10, 3.53),
                (0.10, 3.46),
                (-0.08, 3.13),
                (-0.29, 2.45),
                (-0.49, 2.45),
            ],
            "ivory",
            64,
            caps=False,
            stripe=lambda band, sector: "ink" if band in (0, 4, 5) else "ivory",
        )
        box_collider(root, "Launch plate", (0, 0, -0.335), (3.52, 3.52, 0.31))
        skin.box((0, 0, -0.17), (0.84, 0.72, 0.26), "ivory")
        for sx, sy in CORNERS:
            skin.beam((sx * 0.32, sy * 0.25, -0.17), (sx * 1.89, sy * 1.69, -0.27), 0.065, "alloy")
        box_collider(root, "Avionics tray", (0, 0, -0.17), (0.84, 0.72, 0.26))
    return finish_model(root, skin)


def write_delivery_parts(root=ROOT):
    folder = root / "GameData/FAMSeasons/Season2/Parts"
    folder.mkdir(parents=True, exist_ok=True)
    original = ex.read_node(folder / (ex.CRADLE + ".cfg")).children("PART")[0]
    for cfg in flight_parts():
        ident = cfg.values("name")[0]
        if ident == ADAPTER:
            for source in original.children("MODULE"):
                state = deepcopy(source)
                if state.values("name") == ["ModuleProceduralFairing"]:
                    state.set("baseRadius", 3.53)
                    state.set("maxRadius", 4.60)
                elif state.values("name") == ["ModuleDecouple"]:
                    state = module(
                        "ModuleDecouple",
                        explosiveNodeID="top",
                        ejectionForce=2,
                        stagingEnabled=False,
                        menuName="Release last lander",
                        stagingToggleEnabledEditor=True,
                    )
                cfg.child(state)
        cfg.write(folder / (ident + ".cfg"))
    models = {
        FREIGHT_LANDER: lander_mesh(),
        **{ident: shipping_mesh(ident) for ident in (ADAPTER, RING, RESERVE_TANK)},
    }
    for kind, legacy in bridle_variants():
        models[bridle(kind, legacy)] = bridle_mesh(kind, legacy)
    for ident, model in models.items():
        model.write(folder / (ident + ".mu"))


def manifest_id(kind):
    return next(ident for ident, loads in MANIFESTS.items() if kind in loads)


class FreightCraft(fleet.ExpansionCraft):
    def fairing(self):
        return None, self.shell

    def editor_bounds(self, sizing):
        yokes = [p for p in sizing if p.kind == FREIGHT_LANDER]
        if not yokes:
            return super().editor_bounds(sizing)
        floor = min(p.position[1] - LANDER_ORIGIN for p in yokes)
        high = max(p.position[1] + CEILING - LANDER_ORIGIN for p in yokes)
        radius = max(3.60, getattr(self, "width", 3.60))
        for p in sizing:
            if p.kind in (hw.BOOST_ENGINE, hw.UPPER_ENGINE):
                floor = min(floor, p.position[1] - hw.CATALOG[p.kind].height / 2)
            if p.kind == ADAPTER:
                high = max(high, p.position[1] + self.shell[-1][0])
        # A surface save overrides reference height with the exact native root-to-soil datum.
        return floor, (2 * radius, high - floor, 2 * radius)


def empty_mass(piece, configs):
    return float(configs[piece.kind].values("mass")[0])


def center(piece, cfg):
    raw = cfg.values("CoMOffset") or ["0,0,0"]
    return world_point(piece.position, piece.rotation, tuple(float(v) for v in raw[0].split(",")))


def yoke_fuel(ship, index):
    dry = sum(empty_mass(p, ship.configs) for p in ship.pieces)
    empty = sum(empty_mass(p, ship.configs) for p in ship.pieces[index - 2 :])
    # The upper capture port and restraint stay with the lander after its stock release.
    park = empty * (exp(FLYAWAY_BUDGET / VAC_EXHAUST) - 1)
    ascent = (dry + park) * exp(DESCENT_BUDGET / VAC_EXHAUST) - dry
    if ascent > TANK_TONNES:
        raise ValueError(f"{ship.title} needs {ascent:.3f} t, tank holds {TANK_TONNES:.3f} t")
    return ascent, park


def cargo_lander(configs, kind, landed):
    if kind == ex.MOVER:
        payload = fleet.yard_transporter(configs)
    elif kind == ex.HOIST:
        payload = fleet.yard_hoist(configs)
    else:
        payload = fleet.yard_piece(configs, kind)
    release = "At zero throttle after touchdown, open the upper transport port and select Undock or Decouple Node."
    clear_frame = ("Switch to the empty frame, enable SAS and choose Activate Engine on its four Sparks. "
                   "Lift straight up until clear of the cargo. Fly the frame clear of the crane approach, land and cut throttle.")
    after_release = "The uncovered lower port belongs to the cargo."
    if kind in WHEEL_SHIPPING_GAP:
        # A stock servo lock secures the pickup table or the jib's traveling head in transit.
        # The stock action is named ServoDisgageLockAction in KSP 1.12.5.
        piston = next(s for s in payload.pieces[0].settings if s.values("name") == ["ModuleRoboticServoPiston"])
        piston.set("servoIsLocked", "True")
        piston.child(Node("ACTIONS").child(Node("ServoDisgageLockAction", actionGroup="Custom08")))
        if kind == ex.MOVER:
            release = ("Keep the brakes on and throttle at zero. Choose Unlock shipping lock on the tractor. "
                       "Extend the table until all tractor wheels touch down. "
                       "Open the upper transport port and select Undock or Decouple Node.")
            after_release = "Retract the tractor table before driving under the jib."
        else:
            release += " Wait for the jib to settle on all four wheels."
            after_release = "Park the empty descent frame clear of the loading lane. The hook's shipping lock releases when the tractor docks."
    description = " ".join((release, clear_frame, after_release))
    ship = FreightCraft(
        f"Freight {manifest_id(kind)} - {CARGO_NAMES[kind]}", description, kind, configs, kind="Lander"
    )
    ship.pieces = payload.pieces
    ship.sizing = ship.pieces
    ship.width = 4.5 if kind == ex.HOIST else 3.60
    if kind == ex.MOVER:
        roof = ship.pieces[0].connections["top"]
        port_kind = fleet.PORT
    else:
        roof = ship.pieces[0].connections["handling"]
        port_kind = JUNIOR
    ship.pieces[roof].settings += (
        Node("MODULE", name="ModuleDockingNode", isEnabled=True, state="PreAttached", dockUId=0),
    )
    carrier_port = ship.join(roof, "top", port_kind, "top", rot=FLIP)
    ship.pieces[carrier_port].settings = (
        Node("MODULE", name="ModuleDockingNode", isEnabled=True, state="PreAttached", dockUId=0).child(
            Node("ACTIONS")
            .child(Node("UndockAction", actionGroup="Custom09"))
            .child(Node("DecoupleAction", actionGroup="Custom09"))
        ),
    )
    link = ship.join(carrier_port, "bottom", bridle(kind), "cargo")
    yoke = ship.join(link, "frame", FREIGHT_LANDER, "cargo")
    ship.pieces[yoke].settings += (
        Node("VESSELNAMING", name=CARGO_NAMES[kind] + " descent frame", type="Lander", priority=1),
    )
    for i, (sx, sy) in enumerate(CORNERS):
        spark = ship.join(yoke, "outboard" + str(i), fleet.STOCK_ENGINE, "top", rot=rotation((0, 0, 1), sx * CANT))
        engine, jettison, variant = fleet.bare_spark()
        engine.set("stagingEnabled", "False")
        engine.child(Node("ACTIONS").child(Node("ActivateAction", actionGroup="Custom01")))
        ship.pieces[spark].settings = (engine, jettison, variant)
    for sx in (-1, 1):
        # The stock OX-STAT face is +Z. Orient the two active receivers toward opposite horizons.
        origin = point((sx * (FOOT_X + 0.202), 0, 4.52))
        fleet.surface_at(ship, yoke, fleet.SOLAR, origin, rotation((0, 1, 0), sx * pi / 2))
    fuel, reserve = yoke_fuel(ship, yoke)
    ship.pieces[yoke].propellant_fraction = (reserve if landed else fuel) / TANK_TONNES
    if not landed:
        # Stock throttle limiters counter the off-axis shape of the elbow and jib. Trim at
        # half the planned descent consumption; the reaction wheel covers the small change
        # in balance as propellant burns. Empty parked landers are in symmetric trim.
        masses = [
            empty_mass(p, configs) + ((fuel + reserve) / 2 if i == yoke else 0)
            for i, p in enumerate(ship.pieces)
        ]
        load_center = [
            sum(
                m * (center(p, configs[p.kind])[j] - ship.pieces[yoke].position[j])
                for p, m in zip(ship.pieces, masses)
            )
            / sum(masses)
            for j in range(3)
        ]
        roll_lever = ENGINE_X + (1.04 - LANDER_ORIGIN - load_center[1]) * tan(CANT)
        factors = [
            (1 + sx * load_center[0] / roll_lever) * (1 + sy * load_center[2] / ENGINE_Y) for sx, sy in CORNERS
        ]
        if min(factors) <= 0:
            raise ValueError(f"Thrust does not span {ship.title} loaded mass centre: {load_center}")
        for item, factor in zip(ship.pieces[yoke + 1 : yoke + 5], factors):
            item.settings[0].set("thrustPercentage", f"{100 * factor / max(factors):.3f}")
    return ship


def surface_freight(configs, kind):
    """Settled at the yard, still locked to its individual lander; the manifest's true payload is root."""
    return cargo_lander(configs, kind, landed=True)


def attach_load(ship, parent, face, payload, kind, mating):
    """Re-root a complete payload at its space-frame (all the cargo's original part poses survive)."""
    start = next(i for i, p in enumerate(payload.pieces) if p.kind == kind)
    old = payload.pieces
    children = [[] for _ in old]
    for i, p in enumerate(old):
        if p.parent is not None:
            children[p.parent].append(i)
            children[i].append(p.parent)
    queue = [(start, None)]
    order = []
    while queue:
        i, previous = queue.pop(0)
        order.append((i, previous))
        queue.extend((child, i) for child in children[i] if child != previous)
    old_to_new = {i: len(ship.pieces) + j for j, (i, _) in enumerate(order)}
    match = ship.join(parent, face, kind, mating)
    shift = minus(ship.pieces[match].position, old[start].position)
    ship.pieces.pop()
    for i, previous in order:
        original = old[i]
        connections = {k: old_to_new[j] for k, j in original.connections.items()}
        if previous is None:
            connections[mating] = parent
        # The only reversed edges are the centre-line stack joints, never the wheel/solar mounts.
        ship.pieces.append(
            replace(
                original,
                parent=parent if previous is None else old_to_new[previous],
                position=add(original.position, shift),
                connections=connections,
            )
        )
    return match


def advance_launcher(configs, ident):
    # Four compression paths carry the second spacecraft; no habitat or transfer tube acts as a launch interstage.
    a, b = MANIFESTS[ident]
    ship = FreightCraft(
        "Sea Dragon Yard " + ident,
        f"Follow-on Jamestown freight: {CARGO_NAMES[a]} and {CARGO_NAMES[b]}. After the booster, open the "
        "fairing above 60 km. Retain the vacuum stage for Mun transfer and polar capture. At 15 km release "
        "one lander from its launch supports. Coast clear on a separate orbit before starting its four Sparks with 1.",
        ADAPTER,
        configs,
    )
    first = attach_load(ship, 0, "top", cargo_lander(configs, a, False), FREIGHT_LANDER, "lower")
    ring = ship.join(first, "upper", RING, "bottom")
    port_menu = Node("MODULE", name="ModuleDecouple", isEnabled=True, stagingEnabled=False)
    ship.pieces[0].settings = (port_menu, Node("VESSELNAMING", name=ship.title, type="Ship", priority=2))
    ship.pieces[ring].settings = (deepcopy(port_menu),)
    attach_load(ship, ring, "top", cargo_lander(configs, b, False), FREIGHT_LANDER, "lower")
    fleet.surface_at(ship, 0, fleet.SOLAR, (0, -0.038, 0), rotation((1, 0, 0), -pi / 2))
    pedestal = ship.join(0, "bottom", RESERVE_TANK, "top") if ex.HOIST in (a, b) else 0
    tank = ship.join(pedestal, "bottom", hw.UPPER, "top")
    motor = ship.join(tank, "bottom", hw.UPPER_ENGINE, "top", 1)
    separator = ship.join(motor, "bottom", hw.RING, "top", 1)
    booster = ship.join(separator, "bottom", hw.BOOST, "top")
    collar = ship.join(booster, "bottom", hw.BALLAST, "top")
    ship.join(collar, "bottom", hw.BOOST_ENGINE, "top", 2)
    # Fairing radius accounts for the shipping geometry of each manifest. Only the hoist has a long jib.
    ship.width = 4.46 if ex.HOIST in (a, b) else 4.20
    high = ADAPTER_DECK + 2 * CEILING + RING_HEIGHT
    ship.shell = (
        (0, 3.53),
        (0.48, 3.85),
        (1.54, ship.width),
        (high + 0.20, ship.width),
        (high + 1.06, ship.width * 0.89),
        (high + 2.55, ship.width * 0.45),
        (high + 3.46, 0.15),
    )
    ship.pieces[0].stage = 0
    return ship


def advance_launchers(configs):
    return tuple(advance_launcher(configs, ident) for ident in MANIFESTS)


def ocean_freight_demo(configs):
    """Optional Sandbox departure for the Jamestown construction freight."""
    from crew import ELLEN
    from scenarios import Scenario, Start, flight_kit, orbiter
    from season2_fleet import annex
    from season2_scenarios import (
        ASSEMBLY_ENGINEER,
        ASSEMBLY_PILOT,
        CONTROL_WATCH,
        MUN_SOLAR_DAY,
        OCEAN,
        load_crew_rotation_fuel,
        polar_approach,
        outpost_site,
        rescue_lsam,
        sandbox_state,
        YARD_EPOCH,
    )

    # Keep the existing Sea Dragon flotation collar at its reviewed offshore draft;
    # the power-hall and yard craft have different roots and transfer-stack heights.
    legacy_ballast = next(p for p in annex(configs, True).pieces if p.kind == hw.BALLAST)
    collar_asl = OCEAN.reference_height + legacy_ballast.position[1]
    starts = []
    hall = fleet.power_hall(configs, "ocean")
    hall.title = "FAM S2 - Sea Dragon Yard E - Power Hall"
    for i, ship in enumerate((*advance_launchers(configs), hall)):
        ballast = next(p for p in ship.pieces if p.kind == hw.BALLAST)
        location = replace(
            OCEAN, longitude=OCEAN.longitude + 0.32 * i, reference_height=collar_asl - ballast.position[1]
        )
        starts.append(Start(ship, location))
    epoch = YARD_EPOCH - 5 * MUN_SOLAR_DAY
    hab, shelter = outpost_site(configs)
    bus = rescue_lsam(configs)
    load_crew_rotation_fuel(configs, shelter.craft, bus, landed=False)
    orbit = polar_approach(epoch)
    # Mira brings the three-seat ferry up empty of passengers. Jules keeps the local radio.
    # The arriving Apollo keeps its own return pilot when both relief crew transfer to the LSAM.
    rotation_flight = Start(bus, orbit, (ASSEMBLY_PILOT,), "famLSAMDriveMotor")
    crew_ship = orbiter("Jamestown Crew Rotation CSM", "famApolloCM", "famRing250", "famApolloSM")
    crew_orbit = replace(orbit, anomaly=orbit.anomaly + 240 / orbit.semimajor_axis)
    rotation_csm = flight_kit(Start(crew_ship, crew_orbit, (ELLEN, CONTROL_WATCH, ASSEMBLY_ENGINEER), "famApolloSM"))
    starts.extend((hab,shelter,rotation_flight,rotation_csm))
    name = "Jamestown - Sea Dragon Freight"
    description = (
        "Choose a Sea Dragon from the Tracking Station. Each is uncrewed and ballasted offshore, "
        "3.35 km from its neighbour. A through D take paired freight landers. E carries the wider power hall. "
        "Make a parking orbit, open the fairing, transfer and capture over the Mun poles. Release one stand at "
        "a time in polar orbit, coast clear, then use 1 to activate its four Sparks. Keep the cargo port locked "
        "until touchdown. Mira has flown the crew rotation LSAM to meet the relief Apollo 240 m away. "
        "Dock their nose ports, move Rina and Tobin to the LSAM and leave Ellyn aboard Apollo for the return "
        "to Kerbin. Land the three-seat ferry near the annex and refuel it from the annex with 0.30 t."
    )
    demo = Scenario(name, description, tuple(starts), (), epoch, commnet=True)
    return name, sandbox_state(demo, configs)
