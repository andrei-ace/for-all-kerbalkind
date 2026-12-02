"""Audit the exact Season 2 payload, including editor/flight poses and on-disk mission identity."""
from collections import Counter
from math import cos, dist, hypot, pi, radians, sin
from pathlib import Path
from config import read_node
from attachments import local_direction, mesh_triangles, minus, surface_offset, world_direction, world_point
from season2_fleet import editor_fleet
from expansion_fleet import expansion_configs, expansion_editor_fleet, expansion_starters, COUPLER, STOCK_ENGINE, PORT, WHEEL, SOLAR
import expansion_parts as ex
from season2_hardware import CATALOG, TECH
import season2_hardware as hw
from season2_scenarios import (ASSEMBLY_ENGINEER, ASSEMBLY_PILOT, BLACKOUT, CONTROL_WATCH, EXPANSION, PATHFINDER,
                               SEA_DRAGON, TITLES, expansion_scenario, outpost_site, payload_demos, rover_demo,
                               scenarios, surface_refueling_demo, yard_assembly_demo)
from scenarios import scenario_state, vessel_state
from vendor.mu import Mu


def check_stack(cfg, host, child, index):
    from verify import verify_stack_join
    face = next(k for k, v in host.connections.items() if v == index)
    mate = next(k for k, v in child.connections.items() if v == child.parent)
    verify_stack_join(cfg, host.kind, face, (host.position, host.rotation),
                      child.kind, mate, (child.position, child.rotation))


def verify_rover_panel(root, game, cfg):
    from expansion_fleet import yard_transporter
    from verify import need, objects, one

    chassis = cfg[ex.MOVER]
    need(all(m.values("model") != [ex.MOVER_SOLAR_MODEL] for m in chassis.children("MODEL")) and
         all(m.values("name") != ["ModuleDeployableSolarPanel"] for m in chassis.children("MODULE")),
         "Only the removable OX-STAT may contain the collector model and its stock solar module")
    tractor = yard_transporter(cfg)
    motors = [m for p in tractor.pieces if p.kind == WHEEL for m in p.settings
              if m.values("name") == ["ModuleWheelMotor"]]
    need(len(motors) == 6 and all(m.values("autoTorque") == ["False"] and m.values("driveLimiter") == [55] for m in motors),
         "All six tractor motors must hold the 55 percent setting")
    cells = [(i, p) for i, p in enumerate(tractor.pieces) if p.parent == 0 and p.kind == SOLAR]
    need(len(cells) == 1, "The tractor must carry one stock OX-STAT on its own battery enclosure")
    i, cell = cells[0]
    need(cell.surface and all(p.parent != i for p in tractor.pieces),
         "The stock fixed panel must be surface attached and carry no animated descendants")
    center, attitude = cell.position, cell.rotation
    normal = world_direction(attitude,(0,0,1))
    stock = game/"GameData"/(ex.MOVER_SOLAR_MODEL+".mu")
    vertices = {v for tri in mesh_triangles(stock,("panel",),True) for v in tri}
    shell_path = root/"GameData"/(one(chassis.children("MODEL")[0],"model")+".mu")
    shell_names = tuple(o.transform.name for o in objects(Mu().read(shell_path).obj)
                        if getattr(o,"renderer",None) and getattr(o,"shared_mesh",None))
    shell = mesh_triangles(shell_path,shell_names,True)
    bottom = min(v[2] for v in vertices)
    need(normal[1]>.9999 and all(abs(surface_offset(shell,world_point(center,attitude,v),normal))<.003
         for v in vertices if v[2]<bottom+.0001), "OX-STAT backing must meet the fixed battery cover")
    pack_index, pack = next((i, p) for i, p in enumerate(tractor.pieces) if p.kind == ex.TRACTION)
    check_stack(cfg, tractor.pieces[0], pack, pack_index)
    need(all(p.kind not in (ex.RACK, "batteryBankLarge") for p in tractor.pieces), "The supplied tractor still has an exposed battery")
    need(sum(float(one(r, "amount")) for p in tractor.pieces for r in cfg[p.kind].children("RESOURCE")
             if r.values("name") == ["ElectricCharge"]) == 4420, "The enclosed traction supply must retain 4,420 EC total")
    rear = [p for p in tractor.pieces if p.kind == SOLAR and p.parent == pack_index]
    need(len(rear) == 2 and all(p.surface for p in rear), "Fit two stock cells to the rear traction pack")
    pack_path = root / "GameData" / (one(cfg[ex.TRACTION].children("MODEL")[0], "model") + ".mu")
    pack_names = tuple(o.transform.name for o in objects(Mu().read(pack_path).obj)
                       if getattr(o,"renderer",None) and getattr(o,"shared_mesh",None))
    shell = mesh_triangles(pack_path, pack_names, True)
    for cell in rear:
        normal = local_direction(pack.rotation, world_direction(cell.rotation, (0,0,1)))
        need(abs(normal[0]) > .9999 and cell.position[0] * normal[0] > 0,
             "Each rear OX-STAT must face outward for polar sun and stay below the lift envelope")
        need(all(abs(surface_offset(shell, local_direction(pack.rotation,
                 minus(world_point(cell.position, cell.rotation, v), pack.position)), normal)) < .003
                 for v in vertices if v[2] < bottom+.0001), "Rear OX-STAT backing must sit on its angled tray")
    panel = next(m for m in cfg[SOLAR].children("MODULE") if m.values("name")==["ModuleDeployableSolarPanel"])
    need(float(one(panel,"chargeRate")) == .35 and
         one(panel,"secondaryTransformName") in {o.transform.name for o in objects(Mu().read(stock).obj)},
         "The rover must use the stock cell rating and an actual sunlight transform")


def verify_season_history(root, parts):
    """A standalone chapter resumes the previous sortie's physical outcome at the same outpost."""
    from season2_contracts import NAMES, PREDECESSOR
    from verify import need, one
    from yard_site import ANNEX_PAD, HABITAT_PAD, LATITUDE, LONGITUDE, pad_coordinates, survey_config

    chart = root / "GameData/FAMSeasons/Season1/JamestownSite.cfg"
    need(chart.read_text() == survey_config().render()+"\n", "Pack the measured chart used by both seasons and the legacy site")

    contracts = root / "GameData/FAMSeasons/Season2/Contracts"
    definitions = Counter(one(node, "name") for path in contracts.glob("*.cfg")
                          for node in read_node(path).children("CONTRACT_TYPE"))
    need(definitions == Counter(NAMES), "Each Season 2 Career contract must appear exactly once")
    previous = PREDECESSOR
    for i, name in enumerate(NAMES, 1):
        cfg = read_node(contracts / f"{i:02d}-{name}.cfg").children("CONTRACT_TYPE")[0]
        gate = next(r for r in cfg.children("REQUIREMENT") if r.values("name") == ["PreviousFlight"])
        need(gate.values("type") == ["CompleteContract"] and gate.values("contractType") == [previous] and
             gate.values("checkOnActiveContract") == ["false"],
             f"S2.{i} must follow the successfully completed {previous}")
        if name in ("FAMS2JamestownExpansion", "FAMS2JamestownRescue"):
            arrival = next(b for b in cfg.children("BEHAVIOUR") if b.values("surfaceEpoch"))
            destination = tuple(float(one(arrival, k)) for k in ("orbitSiteLatitude","orbitSiteLongitude"))
            pad = HABITAT_PAD if name == "FAMS2JamestownExpansion" else ANNEX_PAD
            need(dist(destination, pad_coordinates(pad)) < 1e-8,
                 "The Career polar pass must follow its surveyed annex or habitat")
        if name == "FAMS2Pathfinder":
            craft = (root / "Ships/SPH/FAM S2 - Pathfinder Air Launch.craft", contracts / "Assets/SeaDragon17.craft")
            required = {one(part, "part").rsplit("_", 1)[0].replace(".", "_") for path in craft
                        for part in read_node(path).children("PART")}
            hardware = next(r for r in cfg.children("REQUIREMENT") if r.values("type") == ["PartUnlocked"])
            research = next(r for r in cfg.children("REQUIREMENT") if r.values("type") == ["TechResearched"])
            need(set(hardware.values("part")) == required,
                 "Pathfinder Career prerequisites must match the supplied carrier, orbiter and escort freighter")
            need(set(research.values("tech")) == {hw.FLIGHT, *(one(parts[k], "TechRequired") for k in required)},
                 "Pathfinder Career research must unlock the flight hardware on those craft")
        previous = name

    def flight(title):
        return read_node(root / "saves/scenarios" / (title + ".sfs")).children("GAME")[0].children("FLIGHTSTATE")[0]

    def ship_with(f, kind):
        matches = [v for v in f.children("VESSEL") if any(p.values("name") == [kind] for p in v.children("PART"))]
        need(len(matches) == 1, f"Expected exactly one {kind} in this start")
        return matches[0]

    def position(v):
        return one(v, "lat"), one(v, "lon")

    first, yard, rescue = (flight(title) for title in (SEA_DRAGON, EXPANSION, BLACKOUT))
    need(dist(tuple(map(float, position(ship_with(first,"famJamestown")))), (LATITUDE,LONGITUDE)) < 1e-7,
         "Fresh Season 2 must start on the Season 1 campaign's surveyed habitat site")
    for state in (rescue, yard):
        need(position(ship_with(state, "famJamestown")) == position(ship_with(first, "famJamestown")),
             "The historical habitat moved between chapters")
    working, failed = ship_with(yard, hw.HAB), ship_with(rescue, hw.HAB)
    need(position(working) == position(failed), "The original annex moved between chapters")
    for vessel, tripped in ((working, False), (failed, True)):
        bus = next(m for p in vessel.children("PART") for m in p.children("MODULE") if m.values("name") == ["FAMAnnexPower"])
        need(one(bus, "tripped").lower() == str(tripped).lower() and
             one(bus, "repaired").lower() == "false", "The breaker must first fail during Blackout")
    ferry, parked = ship_with(rescue, hw.RESCUE_CAB), ship_with(yard, hw.RESCUE_CAB)
    def crew(vessel):
        return {name for p in vessel.children("PART") for name in p.values("crew")}
    need(ferry.values("sit") == ["ORBITING"] and parked.values("sit") == ["LANDED"] and
         crew(parked) == {ASSEMBLY_PILOT.name, ASSEMBLY_ENGINEER.name} and len(crew(ferry)) == 2 and
         crew(ferry).isdisjoint(crew(parked)) and not crew(failed),
         "The construction crew and later rescue crew need separate starts")
    completed = ship_with(rescue, "famJamestown")
    parts = completed.children("PART")
    for kind, member in ((ex.HALL, ASSEMBLY_PILOT), (ex.LAB, ASSEMBLY_ENGINEER), (ex.JUNCTION, CONTROL_WATCH)):
        need(next(p for p in parts if p.values("name") == [kind]).values("crew") == [member.name],
             f"The completed wing must carry the construction crew at {kind}")
    mated = {one(p, "uid"): one(m, "dockUId") for p in parts for m in p.children("MODULE")
             if m.values("name")==["ModuleDockingNode"] and m.values("state")[0].startswith("Docked (")}
    need(len(mated) == 14 and all(mated.get(other) == port for port, other in mated.items()) and
         all("top, -1" in p.values("attN") for p in parts if one(p, "uid") in mated),
         "Blackout must open with all seven pairs of stock ports docked")
    need(float(one(rescue, "UT")) > float(one(yard, "UT")) + 21600,
         "The rescue must take place after the expansion has been commissioned")


def verify_yard_manifest(root, cfg, game, contract):
    from verify import need, one
    from parts import HAB_PORT_Y, REVIEW_DOCK_HEIGHT
    from scenarios import Surface
    from yard_delivery import FREIGHT_LANDER, MANIFESTS, ocean_freight_demo, surface_root_height
    from yard_mission import SHIPMENTS, STEPS
    from yard_site import ANNEX_PAD, FERRY_PAD, HABITAT_PAD

    def fitted(ship, pad, root_height):
        scale = hypot(1, *pad.grade)
        height = float(one(ship, "hgt"))
        pose = tuple(float(n) for n in one(ship, "rot").split(","))
        level = Surface(float(one(ship, "lat")), float(one(ship, "lon")))
        geo = tuple(float(n) for n in level.rotation().split(","))
        up = local_direction(geo, world_direction(pose, (0, 1, 0)))
        normal = (-pad.grade[0] / scale, 1 / scale, -pad.grade[1] / scale)
        return (dist(up, normal) < .0005 and abs(height - root_height * scale) < .002 and
                abs(float(one(ship, "alt")) - height - pad.ground_asl) < .005)

    def flight_parts(ship):
        return Counter(one(p, "name").replace(".", "_") for p in ship.children("PART"))

    def editor_parts(ship):
        # A KSP craft identifier ends in its flight ID; stock names may contain underscores.
        return Counter(one(p, "part").rsplit("_", 1)[0].replace(".", "_") for p in ship.children("PART"))

    state = game.children("FLIGHTSTATE")[0]
    flights = state.children("VESSEL")
    operations = game.children("SCENARIO")[0]
    roles = {one(a, "role"): one(a, "partId") for a in operations.children("ASSET")}
    active = flights[int(one(state, "activeVessel"))]
    need(active.values("sit") == ["ORBITING"] and flight_parts(active)[ex.HALL] == 1 and
         flight_parts(active)[hw.UPPER] == 1, "The heavy hall must arrive intact on the polar transfer stage")
    base = next(v for v in flights if flight_parts(v)["famJamestown"])
    need(fitted(base,HABITAT_PAD,REVIEW_DOCK_HEIGHT-HAB_PORT_Y),"The historic habitat shoes must start on the shelf at boarding height")
    ground_kinds = {s.kind for s in SHIPMENTS}
    need(Counter(k for manifest in MANIFESTS.values() for k in manifest) == Counter(ground_kinds),
         "Every surface shipment must have exactly one place aboard a launch manifest")
    delivered = {s.kind: s for s in SHIPMENTS}
    packed_launches = Counter()
    required = set()
    for path in (root / "Ships/VAB").glob("*.craft"):
        craft = editor_parts(read_node(path))
        if not (craft[FREIGHT_LANDER] and craft[hw.BOOST] and craft[hw.UPPER]):
            continue
        load = tuple(sorted(k for k in craft.elements() if k in ground_kinds))
        need(len(load) == craft[FREIGHT_LANDER], f"Cargo without an independent landing frame in {path.name}")
        packed_launches[load] += 1
        required.update(craft)
    need(packed_launches == Counter(tuple(sorted(m)) for m in MANIFESTS.values()),
         "The packaged Kerbin launchers must carry the complete advance flight manifests")
    assets = root / "GameData/FAMSeasons/Season2/Contracts/Assets"
    fixtures = {Path(one(b.children("VESSEL")[0], "craftURL")).name: b for b in contract.children("BEHAVIOUR")
                if b.values("type") == ["FAMFlightFixture"]}
    unlocked = next(r for r in contract.children("REQUIREMENT") if r.values("type") == ["PartUnlocked"])
    need(all(k in cfg for k in required) and required <= set(unlocked.values("part")),
         "Career must unlock the hardware used to fly the advance cargo from Kerbin")
    counts = Counter()
    used = []
    for ship in flights:
        manifest = flight_parts(ship)
        if not manifest[FREIGHT_LANDER]:
            continue
        load = [kind for kind in manifest.elements() if kind in ground_kinds]
        need(len(load) == manifest[FREIGHT_LANDER] == 1 and ship.values("sit") == ["LANDED"],
             "Each landed freight unit must arrive on its own lander, locked to exactly one load")
        kind = load[0]
        shipment = delivered[kind]
        loadpart = next(p for p in ship.children("PART") if p.values("name") == [kind])
        lander = next(p for p in ship.children("PART") if p.values("name") == [FREIGHT_LANDER])
        need(roles.get(shipment.role) == one(loadpart, "persistentId") and
             roles.get(shipment.role + "Lander") == one(lander, "persistentId"),
             f"The mission is tracking the wrong delivered parts for {shipment.name}")
        entry = shipment.file + ".craft"
        fixture = fixtures[entry]
        need(editor_parts(read_node(assets / entry)) == manifest,
             f"Career and Scenarios disagree about the hardware on {entry}")
        need(manifest[STOCK_ENGINE] == 4 and manifest["dockingPort3" if kind != ex.MOVER else PORT] >= 2,
             f"{shipment.name} needs four descent engines and both halves of a releasable stock freight lock")
        locks = [m for p in ship.children("PART") for m in p.children("MODULE")
                 if m.values("name") == ["ModuleDockingNode"] and m.values("state") == ["PreAttached"]]
        releases = [m for m in locks if any(a.values("actionGroup") == ["Custom09"]
                    for actions in m.children("ACTIONS") for a in actions.children("DecoupleAction"))]
        need(len(locks) == 2 and len(releases) == 1, f"{shipment.name} needs one working flight release on group 9")
        motors = [m for p in ship.children("PART") if p.values("name") == [STOCK_ENGINE.replace("_", ".")]
                  for m in p.children("MODULE") if m.values("name") == ["ModuleEnginesFX"]]
        fuels = {one(r, "name"): float(one(r, "amount")) for r in lander.children("RESOURCE")}
        need(len(motors) == 4 and all(m.values("EngineIgnited") == ["False"] for m in motors) and
             all(any(a.values("actionGroup") == ["Custom01"] for acts in m.children("ACTIONS")
                     for a in acts.children("ActivateAction")) for m in motors) and
             all(fuels.get(name, 0) > 0 for name in ("LiquidFuel", "Oxidizer", "ElectricCharge")),
             f"{shipment.name} needs parked, armable engines, a charged controller and fly-away reserve")
        if kind in (ex.MOVER, ex.HOIST):
            servo = next(m for m in loadpart.children("MODULE") if m.values("name") == ["ModuleRoboticServoPiston"])
            need(servo.values("servoIsLocked") == ["True"] and
                 any(a.values("actionGroup") == ["Custom08"] for acts in servo.children("ACTIONS")
                     for a in acts.children("ServoDisgageLockAction")), f"{shipment.name} must retain its stock shipping lock action")
        pad = shipment.pad
        need(fitted(ship,pad,surface_root_height(kind)) and
             dist(tuple(float(one(fixture,k)) for k in ("siteGradeEast","siteGradeNorth")),pad.grade)<.00001,
             f"{shipment.name} must start with all shoes on the surveyed ground in Career and Scenarios")
        north = radians(float(one(ship, "lat")) - float(one(base, "lat"))) * 200000
        east = radians(float(one(ship, "lon")) - float(one(base, "lon"))) * 200000 * cos(radians(float(one(base, "lat"))))
        need(dist((east, north), (pad.east, pad.north)) < .1 and
             abs(float(one(ship, "alt")) - float(one(ship, "hgt")) - pad.ground_asl) < .02 and
             (float(one(fixture, "siteEast")), float(one(fixture, "siteNorth"))) == (pad.east, pad.north),
             f"{shipment.name} misses its surveyed ground plane or Career pad")
        need(all(dist((east, north), other) > 22 for other in used), "Yard landers overlap their unloading approaches")
        used.append((east, north))
        counts[kind] += 1
    need(counts == Counter(ground_kinds), "The fresh yard must supply one of every distinct piece, rover and jib")
    steps = contract.children("PARAMETER")
    need([one(s, "name") for s in steps] == [s[0] for s in STEPS] and
         all(s.values("completeInSequence") == ["true"] for s in steps),
         "Career and standalone construction need the complete ordered handling checklist")
    title, origin = ocean_freight_demo(cfg)
    practice = root / "demos/season-2" / (title + ".sfs")
    need(practice.read_text() == origin.render() + "\n" and origin.values("Mode") == ["SANDBOX"],
         "The offshore practice must match the complete flight hardware")
    start = origin.children("FLIGHTSTATE")[0]
    ocean = [v for v in start.children("VESSEL") if v.values("sit") == ["SPLASHED"]]
    afloat = Counter()
    longitudes = []
    for ship in ocean:
        cargo = flight_parts(ship)
        need(all(cargo[k] == 1 for k in (hw.BALLAST, hw.BOOST, hw.BOOST_ENGINE, hw.UPPER, hw.UPPER_ENGINE))
             and not any(p.values("crew") for p in ship.children("PART")), "Full uncrewed offshore flight expected")
        afloat[tuple(sorted(k for k in cargo.elements() if k in ground_kinds or k == ex.HALL))] += 1
        longitudes.append(float(one(ship, "lon")))
    need(afloat == packed_launches + Counter({(ex.HALL,): 1}) and
         all(radians(b-a)*600000 > 3000 for a,b in zip(sorted(longitudes), sorted(longitudes)[1:])),
         "Offshore practice must have four loaded advance rockets and a separate power hall launcher")
    ferry = next(v for v in start.children("VESSEL") if flight_parts(v)[hw.RESCUE_CAB])
    from crew import ELLEN
    rotation = next(v for v in start.children("VESSEL") if flight_parts(v)["famApolloCM"])
    def crew(vessel):
        return {name for p in vessel.children("PART") for name in p.values("crew")}
    need(ferry.values("sit") == rotation.values("sit") == ["ORBITING"] and crew(ferry) == {ASSEMBLY_PILOT.name} and
         crew(rotation) == {CONTROL_WATCH.name, ASSEMBLY_ENGINEER.name, ELLEN.name},
         "The LSAM needs its pilot, both relief crew need transport and their Apollo needs a return pilot")
    for ship, cabin in ((ferry, hw.RESCUE_CAB), (rotation, "famApolloCM")):
        nose = next(p for p in ship.children("PART") if one(p, "name") == cabin)
        need(one(cfg[cabin], "CrewCapacity") == "3" and any(m.values("name") == ["ModuleDockingNode"] and
             m.values("nodeType") == ["size1"] for m in cfg[cabin].children("MODULE")) and
             any(m.values("name") == ["ModuleDockingNode"] and m.values("state") == ["Ready"]
                 for m in nose.children("MODULE")), "The crew rotation needs two available standard ports and seats")
    ls_orbit, cm_orbit = (v.children("ORBIT")[0] for v in (ferry, rotation))
    need(all(ls_orbit.values(k) == cm_orbit.values(k) for k in ("REF", "SMA", "INC", "LAN", "ECC", "LPE", "EPH")) and
         235 < (float(one(cm_orbit, "MNA")) - float(one(ls_orbit, "MNA"))) * float(one(ls_orbit, "SMA")) < 245,
         "The relief ship and LSAM must meet in the same polar orbit with safe clearance")
    need(float(one(start, "UT")) < float(one(state, "UT")), "The offshore freight must leave before the yard handoff")

    def fuel(vessel, resource):
        return .005 * sum(float(one(r, "amount")) for p in vessel.children("PART") for r in p.children("RESOURCE")
                          if one(r, "name") == resource)

    _, supplied_annex = outpost_site(cfg)
    original_annex = vessel_state(supplied_annex, 1, "Annex propellant at delivery", 0, cfg)
    orbit_annex, yard_annex = (next(v for v in state_.children("VESSEL") if flight_parts(v)[hw.HAB])
                              for state_ in (start, state))
    parked_ferry = next(v for v in flights if flight_parts(v)[hw.RESCUE_CAB])
    need(fitted(parked_ferry,FERRY_PAD,3.02) and fitted(yard_annex,ANNEX_PAD,2.00),
         "The parked crew ferry and working annex must rest on their surveyed landing sites")
    need(not crew(orbit_annex) and not crew(yard_annex) and
         crew(parked_ferry) == {ASSEMBLY_PILOT.name, ASSEMBLY_ENGINEER.name},
         "Construction staff must arrive aboard their own ferry before the rescue")
    for resource, share in (("LiquidFuel", .45), ("Oxidizer", .55)):
        first_transfer = fuel(original_annex, resource) - fuel(orbit_annex, resource)
        second_transfer = fuel(orbit_annex, resource) - fuel(yard_annex, resource)
        need(abs(first_transfer - 1.05 * share) < .001 and abs(second_transfer - .30 * share) < .001,
             f"The crew rotation must debit both hose transfers from the annex's {resource}")
        need(abs(fuel(ferry, resource) - (1.65 - 1.02) * share - first_transfer) < .001 and
             abs(fuel(parked_ferry, resource) - fuel(ferry, resource) + 1.10 * share - second_transfer) < .001,
             f"The reused LSAM must account for ascent, descent and each hose transfer of {resource}")


def verify_expansion(root, cfg):
    from verify import need, objects, one
    from yard_delivery import advance_launchers
    expansion = [*expansion_editor_fleet(cfg), *advance_launchers(cfg)]
    for kind, expected in ex.configs().items():
        part = cfg[kind]
        need(expected.render()==part.render(), "Expansion part definition differs for "+kind)
        path = root/"GameData"/(one(part.children("MODEL")[0],"model")+".mu")
        model = Mu().read(str(path))
        need(model.obj and any(getattr(obj,"shared_mesh",None) for obj in objects(model.obj)), "Missing expansion geometry on "+kind)
        for texture in model.textures:
            need((path.parent/(texture.name+".png")).is_file(), "Missing expansion finish "+texture.name)
    for ship in expansion:
        path = root/"Ships"/ship.editor/(ship.title+".craft")
        need(path.read_text()==ship.render().render()+"\n","Expansion editor assembly differs for "+ship.title)
        for i,piece in enumerate(ship.pieces[1:],1):
            if not piece.surface:
                check_stack(cfg,ship.pieces[piece.parent],piece,i)
        parts = [piece.kind for piece in ship.pieces]
        if ex.FRAME in parts:
            bells = [piece for piece in ship.pieces if piece.kind==STOCK_ENGINE]
            need(len(bells)==4 and all(ship.pieces[p.parent].kind==ex.FRAME and
                 any(m.values("selectedVariant")==["Bare"] for m in p.settings) for p in bells),
                 "The descent frame needs four independent Bare Sparks")
        if ex.MOVER in parts:
            mover = ship.pieces[parts.index(ex.MOVER)]
            wheels = [p for p in ship.pieces if p.kind==WHEEL and ship.pieces[p.parent] is mover]
            need(len(wheels)==6 and ship.pieces[mover.connections["top"]].kind==PORT,
                 "The lift truck needs its six powered wheels and its stock pickup port")
        if ex.CROWN in parts:
            need(sum(p.kind==SOLAR and ship.pieces[p.parent].kind==ex.CROWN for p in ship.pieces)==36,
                 "The solar crown needs three rings of twelve stock OX-STATs")
        if ship.title == "FAM S2 - Jamestown Utility Works":
            releases = [p for p in ship.pieces if p.kind==COUPLER]
            need(len(releases)==6 and all(any(
                setting.values("stagingEnabled")==["False"] and
                any(action.values("actionGroup")==["Custom08"] for actions in setting.children("ACTIONS")
                    for action in actions.children("DecoupleAction"))
                for setting in part.settings) for part in releases),
                "The six temporary wheel assemblies must release on action group 8 after docking")
    contracts = root / "GameData/FAMSeasons/Season2/Contracts"
    assets = contracts / "Assets"
    for file, ship in zip(("PowerHallDelivery", "JamestownWorks", "LiftTransporter"), expansion_starters(cfg), strict=True):
        need((assets / (file+".craft")).read_text() == ship.render(cfg).render()+"\n",
             "Career construction assembly differs for " + ship.title)
    mission = expansion_scenario(cfg)
    template = root / "saves/scenarios" / (mission.filename + ".sfs")
    game = read_node(template).children("GAME")[0]
    need(game.render() == scenario_state(mission,cfg).render(),
         "The supplied Jamestown expansion start differs from the checked fleet")
    need(one(game.children("PARAMETERS")[0].children("DIFFICULTY")[0],"EnableCommNet")=="True",
         "Jamestown construction needs the stock radio network")
    roster = {one(k,"name"): k for k in game.children("ROSTER")[0].children("KERBAL")}
    staffed=("famJamestown", hw.RESCUE_CAB, ex.JUNCTION)
    flight_parts = {one(part,"name"): part for vessel in game.children("FLIGHTSTATE")[0].children("VESSEL")
                    for part in vessel.children("PART") if part.values("name")[0] in staffed}
    for kind in staffed:
        crew = flight_parts[kind].values("crew")
        need(len(crew)<=int(one(cfg[kind],"CrewCapacity")) and any(
             roster[name].values("trait")==["Pilot"] and roster[name].values("state")==["Assigned"] for name in crew),
             "Missing seated duty pilot in "+kind)
    remaining = {kind: int(one(cfg[kind], "CrewCapacity")) - len(part.values("crew"))
                 for kind, part in flight_parts.items()}
    need(remaining["famJamestown"] >= len(flight_parts[ex.JUNCTION].values("crew")) and
         len(flight_parts[hw.RESCUE_CAB].values("crew")) == 2 and
         min(int(one(cfg[kind], "CrewCapacity")) for kind in (ex.LAB, ex.HALL)) >= 1,
         "The junction pilot needs a seat in historic Jamestown and the two rotation crew need seats in the lab and hall")
    need(len({name for part in flight_parts.values() for name in part.values("crew")})==
         sum(len(part.values("crew")) for part in flight_parts.values()), "Duplicated Jamestown duty crew")
    need({one(m,"name") for m in cfg[ex.JUNCTION].children("MODULE")} >= {"ModuleProbeControlPoint","ModuleDataTransmitter"},
         "The central control room needs a local command station")
    radio_patch = read_node(root/"GameData/FAMSeasons/Season2/Patches/YardControl.cfg")
    need(any("famJamestown|famAnnex" in p.kind and any(m.values("minimumCrew")==["1"] and
             m.values("name")==["ModuleProbeControlPoint"] for m in p.children("MODULE")) for p in radio_patch.entries),
         "The historic habitat and annex need piloted local control points")
    contract = read_node(contracts/"02-FAMS2JamestownExpansion.cfg").children("CONTRACT_TYPE")[0]
    from yard_mission import SHIPMENTS
    delivery = next(s for s in SHIPMENTS if s.kind == ex.JUNCTION)
    control = next(b for b in contract.children("BEHAVIOUR") if b.values("name")==["Supply"+delivery.file])
    need(control.children("VESSEL")[0].children("CREW")[0].values("count")==["1"], "Missing Career control-room operator")
    rotation = next(b for b in contract.children("BEHAVIOUR") if b.values("name")==["SupplyCrewRotationLSAM"])
    need(sum(int(one(c, "count")) for c in rotation.children("VESSEL")[0].children("CREW")) == 2,
         "Career Expansion must supply both construction crewmembers before Blackout")
    verify_yard_manifest(root,cfg,game,contract)
    verify_season_history(root,cfg)
    name, state = yard_assembly_demo(cfg)
    need((root/"demos/season-2"/(name+".sfs")).read_text() == state.render()+"\n",
         "The surface assembly checkpoint differs from the checked freight yard")
    name, state = surface_refueling_demo(cfg)
    need((root/"demos/season-2"/(name+".sfs")).read_text() == state.render()+"\n",
         "The surface refueling practice differs from the checked ferry and annex")
    name, state = rover_demo(cfg)
    need((root/"demos/season-2"/(name+".sfs")).read_text()==state.render()+"\n","Rover driving demo differs from the supplied hardware")
    truck = state.children("FLIGHTSTATE")[0].children("VESSEL")[0]
    need(not truck.children("ACTIONGROUPS")[0].values("Brakes") and truck.children("PART")[0].values("name")==[ex.MOVER],
         "Rover practice must start on the unbraked lift truck")
    return len(expansion)


def verify(root,game):
    from verify import floats, need, objects, one, verify_surface_mount
    from lander_access import BOARDING
    cfg=expansion_configs(game,root)
    for kind in BOARDING:
        part = cfg[kind]
        models = [m for m in part.children("MODEL") if "/ladderTelescopic" in one(m,"model")]
        modules = [m for m in part.children("MODULE") if m.values("name")==["RetractableLadder"]]
        need(len(models)==len(modules)==1, kind+" needs one working stock boarding ladder")
        stock = Mu().read(game/"GameData"/(one(models[0],"model")+".mu"))
        transforms = {n.transform.name:n for n in objects(stock.obj)}
        controller = transforms[one(modules[0],"ladderAnimationRootName")]
        grip = transforms[one(modules[0],"ladderColliderName")]
        need(one(modules[0],"ladderRetractAnimationName") in [c.name for c in controller.animation.clips]
             and grip.tag_and_layer.tag=="Ladder" and grip.collider.isTrigger,kind+" lost its animated stock EVA grip")
        cab=Mu().read(root/"GameData"/(one(part.children("MODEL")[0],"model")+".mu"))
        hatch=next(o for o in objects(cab.obj) if o.transform.name=="Airlock")
        x,y,_=hatch.transform.localPosition
        if kind in (hw.RESCUE_CAB,hw.HAB):
            need(x<-.82 and y<-.82,kind+" hatch must open between the aft LT-05 struts")
        if kind=="famLSAMCab":
            angle=float(floats(one(models[0],"rotation"))[1])
            need(54<abs(angle)<78, "The original ferry's ladder must clear both fixed and stock rescue legs")
        if kind=="famJamestown":
            from modular_models import hab_stock_fittings
            maintenance=next(p for p in hab_stock_fittings() if p.name=="ladder1")
            cassette_x=floats(one(models[0],"position"))[0]
            need(abs(x-cassette_x)<.015 and abs(x-maintenance.position[0])>1.3,
                 "Jamestown's service hatch and Kelus must share a lane clear of the separate stock maintenance grips")
    probe=next(m for m in cfg[hw.RELAY].children("MODULE") if m.values("name")==["ModuleCommand"])
    need(probe.values("hasHibernation")==["True"] and float(one(probe,"hibernationMultiplier"))==.004,
         "The stowed flight relay needs stock warp hibernation for the closed-bay lunar escort")
    for kind,p in CATALOG.items():
        path=Path(one(cfg[kind].children("MODEL")[0],"model")+".mu")
        model=root/"GameData"/path
        need(model.stat().st_size>100 and model.read_bytes()==(root/"art/season-2/modular/parts"/path.name).read_bytes(),
             "Editable and flight models differ for "+kind)
        need(one(cfg[kind],"TechRequired")==p.tech, "Wrong research unlock for "+kind)
        if kind in (hw.WING, hw.RIGHT_WING, hw.BIGWING, hw.RIGHT_MAINPLANE):
            surfaces = [m for m in cfg[kind].children("MODULE") if m.values("name")==["ModuleControlSurface"]]
            need([one(s,"transformName") for s in surfaces] == ["aileron","elevon"],
                 "Each wing needs independent stock outboard and inboard controls in saved module order")
            outer,inner=surfaces
            need(outer.values("ignorePitch")==["True"] and outer.values("ignoreYaw")==["True"] and
                 inner.values("ignoreRoll")==["True"] and inner.values("ignoreYaw")==["True"],
                 "Pitch, roll and rudder commands overlap on "+kind)
            hinges = {obj.transform.name for obj in Mu().read(str(model)).obj.children if obj.children}
            need({"aileron","elevon"}<=hinges, "Missing movable wing panel on "+kind)
        if kind == hw.CARRIER:
            modules=cfg[kind].children("MODULE")
            rudder=next(m for m in modules if m.values("transformName")==["carrierRudder"])
            reference=next(m for m in modules if m.values("name")==["FAMCarrierReference"])
            need(modules.index(reference)<modules.index(rudder),"Set the fixed fin frame before the stock carrier rudder starts")
            plane=Mu().read(str(model)).obj
            fin=next(c for c in plane.children if c.transform.name=="carrierFinFrame")
            hinge=next(c for c in plane.children if c.transform.name=="carrierRudderFrame")
            blade=next(c for c in hinge.children if c.transform.name=="carrierRudder")
            w,x,y,z=fin.transform.localRotation
            # Its local X hinge must run vertically in the artwork's Y-up cross-section.
            need(abs(2*(x*y+w*z))>.999 and abs(blade.transform.localRotation[0])>.999,
                 "The carrier rudder must rotate about a stationary vertical hinge")
        if kind == hw.RESCUE_FRAME:
            frame = Mu().read(str(model)).obj
            # In local Blender space the bare fuel mount ends at +0.48 m.
            # Legacy rigid feet, beams and ground colliders reach down to -0.76 m.
            skin = next(obj.shared_mesh for obj in frame.children if obj.transform.name == "Exterior")
            need(min(v[2] for v in skin.verts) >= .479 and not any(obj.transform.name.startswith("Foot") for obj in frame.children),
                 "The rescue frame contains fixed landing hardware alongside the stock LT-05s")
        if kind in hw.ENGINE_VISUALS:
            for spec,ref in zip(hw.ENGINE_VISUALS[kind],cfg[kind].children("MODEL")[1:],strict=True):
                url="Squad/Parts/Engine/"+spec[0]
                need(one(ref,"model")==url and (game/"GameData"/(url+".mu")).is_file(),"Missing stock engine geometry "+url)
            engine=next(m for m in cfg[kind].children("MODULE") if m.values("name")==["ModulePartVariants"])
            visibility=engine.children("VARIANT")[0].children("GAMEOBJECTS")[0]
            need(all(visibility.values(name)==["false"] for name in hw.HIDDEN_ENGINE_MESHES[kind]),"An engine has its transport shroud fitted")
            if kind == hw.UPPER_ENGINE:
                gimbals = {one(m,"gimbalTransformName"): float(one(m,"gimbalRange")) for m in cfg[kind].children("MODULE") if m.values("name")==["ModuleGimbal"]}
                need(gimbals.get("Nozzle") == gimbals.get("famGimbal") == 4, "Rhino nozzle and thrust axis must share their stock 4-degree travel")
    need((root/"GameData/FAMSeasons/Season2/Patches/CarrierTurbofan.cfg").read_text()==hw.carrier_turbofan().render()+"\n",
         "Carrier engine variant differs from the actual stock Goliath patch")
    fitted_gear = hw.stock_configs(game)[hw.ORBITER_GEAR]
    need(cfg[hw.ORBITER_GEAR].render() == fitted_gear.render(),
         "Pathfinder gear must use the generated contact radius and stock suspension dimensions")
    modes={one(m,"engineID"):m for m in cfg[hw.DRIVE].children("MODULE") if m.values("name")==["ModuleEnginesFX"]}
    need(one(cfg[hw.RAIL],"fuelCrossFeed")=="False" and one(cfg[hw.DEPOT],"fuelCrossFeed")=="True",
         "The launch rail must isolate the depot while its docking ports can transfer propellant")
    for mode,propellants,axis in (("AirBreathing",{"LiquidFuel","IntakeAir"},"jetThrust"),
                                  ("Orbital",{"LiquidFuel"},"orbitalThrust")):
        motor=modes[mode]
        need({one(f,"name") for f in motor.children("PROPELLANT")}==propellants and
             one(motor,"thrustVectorTransformName")==axis,"Wrong propellants or nozzle for "+mode)
    tree=read_node(root/"GameData/FAMSeasons/Season2/Research/TechTree.cfg").entries[0]
    for n,(id,_,cost,parent,_) in zip(tree.children("RDNode"),TECH,strict=True):
        need(one(n,"id")==id and int(one(n,"cost"))==cost and one(n.children("Parent")[0],"parentID")==parent,id)
    ships=editor_fleet(cfg)
    for ship in ships:
        path=root/"Ships"/ship.editor/(ship.title+".craft")
        need(path.read_text()==ship.render(cfg).render()+"\n","Editor assembly out of date: "+path.name)
        for i,piece in enumerate(ship.pieces[1:],1):
            host=ship.pieces[piece.parent]
            if piece.surface:
                verify_surface_mount(cfg,root/"GameData",game,host.kind,(host.position,host.rotation),
                                     piece.kind,(piece.position,piece.rotation))
                if piece.kind in ("solarPanels5","solarPanels1"):
                    fixed = piece.kind == "solarPanels5"
                    model = "radialFlatSolarPanel" if fixed else "3x2ShroudSolarPanels"
                    stock = game/"GameData/Squad/Parts/Electrical"/model/"model.mu"
                    vertices = {v for tri in mesh_triangles(stock,("panel" if fixed else "base",)) for v in tri}
                    axis = 2 if fixed else 0
                    back = (min if fixed else max)(v[axis] for v in vertices)
                    pad = [v for v in vertices if abs(v[axis]-back)<.002]
                    need(len(pad)>=4,"Missing stock array backing plate on "+host.kind)
                    normal = local_direction(host.rotation,world_direction(piece.rotation,(0,0,1) if fixed else (-1,0,0)))
                    shell = mesh_triangles(root/"GameData"/(one(cfg[host.kind].children("MODEL")[0],"model")+".mu"),("Exterior",))
                    for vertex in pad:
                        local = local_direction(host.rotation,minus(world_point(piece.position,piece.rotation,vertex),host.position))
                        gap = surface_offset(shell,local,normal)
                        need(abs(gap)<.008,f"{piece.kind} backing plate misses {host.kind} by {gap:.3f} m")
                if piece.kind==hw.RADAR:
                    mesh=root/"GameData"/(one(cfg[host.kind].children("MODEL")[0],"model")+".mu")
                    skin=mesh_triangles(mesh,("Exterior",))
                    for a in range(8):
                        sample=world_point(piece.position,piece.rotation,(.078*cos(a*pi/4),-.0475,.078*sin(a*pi/4)))
                        sample=tuple(v-w for v,w in zip(sample,host.position))
                        need(abs(surface_offset(skin,sample,(0,0,1)))<.017,"LR-2 backing plate misses "+host.kind)
                continue
            check_stack(cfg,host,piece,i)
        kinds=[p.kind for p in ship.pieces]
        for gear,number in (((hw.NOSE_GEAR,hw.MAIN_GEAR),5),((hw.ORBITER_GEAR,),3)):
            gear_parts=[p for p in ship.pieces if p.kind in gear]
            if not gear_parts: continue
            steering=[next(m for m in p.settings if m.values("name")==["ModuleWheelSteering"]) for p in gear_parts]
            need(len(steering)==number and sum(s.values("steeringEnabled")==["True"] for s in steering)==1,
                 "Only the nose wheel should steer on "+ship.title)
        if hw.PLANE in kinds:
            need(kinds.count(hw.FIN)==kinds.count(hw.RIGHT_FIN)==1 and kinds.count(hw.ORBITER_GEAR)==3 and kinds.count("smallClaw")==1,
                 "Pathfinder lacks its two wingtip rudders, three wheels or grapple")
        for host,kind,count in ((hw.RELAY,"solarPanels5",2),(hw.STATION,"solarPanels5",2),(hw.DEPOT,"solarPanels5",2),
                                (hw.HAB,"solarPanels5",4),(hw.RESCUE_CAB,"solarPanels5",2),(hw.SERVICE,"solarPanels1",2)):
            if host in kinds:
                need(sum(p.kind==kind and ship.pieces[p.parent].kind==host for p in ship.pieces)==count and
                     not any(m.values("name")==["ModuleDeployableSolarPanel"] for m in cfg[host].children("MODULE")),
                     "Incorrect stock array installation on "+host)
        if hw.HAB in kinds or "famLSAMRescueFrame" in kinds:
            need(kinds.count("miniLandingLeg")==4 and kinds.count(hw.RADAR)==1,"Lunar craft lacks its LR-2 or LT-05 legs")
            need("famLSAMDriveFrame" not in kinds,"Rescue LSAM still has its original fixed feet")
    expansion_count = verify_expansion(root, cfg)
    verify_rover_panel(root,game,cfg)
    folder=root/"saves/scenarios"
    for title,op in zip(TITLES,scenarios(cfg),strict=True):
        path=folder/(title+".sfs")
        actual=read_node(path).children("GAME")[0]
        need(actual.render()==scenario_state(op,cfg).render(),title+" differs from the reviewed template")
        roles=actual.children("SCENARIO")[0].children("ASSET")
        need(len({one(a,"role") for a in roles})==len(roles),"Duplicate tracked role in "+title)
        if title==PATHFINDER:
            state=actual.children("FLIGHTSTATE")[0]
            plane,freight=state.children("VESSEL")
            need(one(state,"activeVessel")=="0" and one(plane,"landedAt")=="Runway" and
                 one(freight,"name")=="Sea Dragon 17" and one(freight,"sit")=="ORBITING",
                 "Pathfinder must start on the carrier with a separate orbital resupply flight")
            relay=next(p for p in plane.children("PART") if p.values("name")==[hw.RELAY])
            need(any(m.values("name")==["ModuleCommand"] and m.values("hibernateOnWarp")==["True"]
                     for m in relay.children("MODULE")),"The lunar escort starts with the relay awake during long coasts")
            parts={one(p,"name"):p for p in freight.children("PART")}
            orbit=freight.children("ORBIT")[0]
            need(one(orbit,"REF")=="1" and float(one(orbit,"SMA"))==700000 and float(one(orbit,"ECC"))==0 and
                 not any(p.values("crew") for p in parts.values()) and hw.BOOST not in parts and
                 {hw.HAB,hw.FAIRING,hw.UPPER,hw.UPPER_ENGINE}<=parts.keys(),
                 "Sea Dragon 17 needs its sealed freight and vacuum stage in a 100 km Kerbin orbit")
            tracked={one(a,"role"):one(a,"partId") for a in roles}
            need(tracked.get("upper")==one(parts[hw.UPPER],"persistentId") and
                 tracked.get("annex")==one(parts[hw.HAB],"persistentId"),
                 "The escort must track the freight and upper stage on Sea Dragon 17")
        if title==BLACKOUT:
            crewed=[a for a in roles if one(a,"role")=="ferry"]
            need(len(crewed)==1 and len(crewed[0].values("crew"))==2,"Blackout must track both crew aboard the rescue flight deck")
        need((folder/"banners"/(title+".png")).stat().st_size>300,"Missing scenario banner")
    contracts=sorted((root/"GameData/FAMSeasons/Season2/Contracts").glob("[0-9]*.cfg"))
    need(len(contracts)==len(TITLES)==5,"Missing Season 2 Career chapter")
    visitor=read_node(contracts[0].parent/"Assets/Soyuz.craft")
    arrays=[p for p in visitor.children("PART") if one(p,"part").startswith("solarPanels1_")]
    need(len(arrays)==2 and all(any(m.values("deployState")==["EXTENDED"] for m in p.children("MODULE")) for p in arrays),
         "The Career Soyuz must arrive with both stock wings deployed")
    for name,state in payload_demos(cfg):
        path=root/"demos/season-2"/(name+".sfs")
        need(path.read_text()==state.render()+"\n" and one(state,"Mode")=="SANDBOX",name+" Sandbox demo differs")
    print(f"Season 2 checked {len(CATALOG)+len(ex.SPECS)} original parts, the stock carrier jet variant, {len(ships)+expansion_count} editor craft, "
          f"{len(TECH)} research nodes, {len(contracts)} Career/scenario chapters, three orbital demos, three surface demos and the offshore freight departure.")
