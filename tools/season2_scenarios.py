"""Standalone starts for the five chapters of The Jamestown Expansion."""

from dataclasses import replace
from math import pi, radians
from config import Node
from crew import ALEXEI, Crew, DANIELLE, ED, GORDO, LOK_PILOT, MOLLY, TRACY, WUBBO
from expansion_fleet import commissioned_outpost, power_hall, yard_piece, yard_transporter
import expansion_parts as ex
from parts import HAB_PORT_Y, REVIEW_DOCK_HEIGHT
from scenarios import (EPOCH, KERBIN, SCENARIOS, SHACKLETON_DAYLIGHT, Operation, Orbit, Scenario, Start,
                       Surface, ferry, flight_kit, habitat, scenario_state)
from season2_fleet import annex, fit_rescue_lsam, joint_flight, mount_radar, pathfinder
import season2_hardware as hw
from yard_mission import SHIPMENTS, STEPS
from yard_site import (ANNEX_PAD, FERRY_PAD, HALL_PAD, HABITAT_PAD, HABITAT_HEADING, LATITUDE, LONGITUDE,
                       MUN_ROTATION, MUN_SOLAR_DAY, coordinates, pad_coordinates, polar_node, southbound_lead)

SEA_DRAGON, EXPANSION, PATHFINDER, APOLLO_SOYUZ, BLACKOUT = TITLES = (
    "FAM S2.1 Sea Dragon", "FAM S2.2 Jamestown Expansion", "FAM S2.3 Pathfinder",
    "FAM S2.4 Apollo-Soyuz", "FAM S2.5 Jamestown Blackout",
)
PREVIOUS_TITLES = dict(zip(
    ("FAM S2.5 Jamestown Expansion", "FAM S2.2 Pathfinder", "FAM S2.3 Apollo-Soyuz", "FAM S2.4 Jamestown Blackout"),
    TITLES[1:],
    strict=True,
))
YARD_ASSEMBLY = "Jamestown - Yard Assembly"
BASE_SITE = Surface(LATITUDE,LONGITUDE,HABITAT_PAD.ground_asl,heading=HABITAT_HEADING,ground_grade=HABITAT_PAD.grade)
HABITAT_SITE = replace(BASE_SITE,reference_height=REVIEW_DOCK_HEIGHT-HAB_PORT_Y)
# Loaded LT-05 suspension gives the parked annex a 2.00 m root height normal to the surface.
ANNEX_SITE = Surface(*pad_coordinates(ANNEX_PAD),ANNEX_PAD.ground_asl,heading=(HABITAT_HEADING-90)%360,
                     reference_height=2.00,ground_grade=ANNEX_PAD.grade)
OCEAN = Surface(-.10,-72.0,0,site="Water",reference_height=17.44)
RUNWAY = Surface(-.0486003849,-74.724464977,69.178719,heading=90,site="Runway",reference_height=hw.flight_dimensions()["stackGround"],pitch=6)
# East and north distances in metres from the original habitat.
WORKS_OFFSET = (30, 0)
TRANSPORTER_OFFSET = (48, 16)
HABITAT_WATCH = Crew("Jules Kerman")
CONTROL_WATCH = Crew("Rina Kerman", gender="Female")
ASSEMBLY_PILOT = Crew("Mira Kerman", gender="Female")
ASSEMBLY_ENGINEER = Crew("Tobin Kerman", "Engineer")
# Six local daylight cycles allow time for the advance cargo flights.
YARD_EPOCH = SHACKLETON_DAYLIGHT + 6 * MUN_SOLAR_DAY
BLACKOUT_EPOCH = YARD_EPOCH + 3 * MUN_SOLAR_DAY


def yard_position(offset, heading, height):
    return Surface(*coordinates(*offset), BASE_SITE.altitude, heading=(heading+HABITAT_HEADING-180)%360,
                   reference_height=height)


def hall_approach():
    return polar_approach(YARD_EPOCH, HABITAT_PAD)


def yard_freight_start(configs, shipment):
    from yard_delivery import surface_freight, surface_root_height
    ship=surface_freight(configs,shipment.kind)
    height=surface_root_height(shipment.kind)
    pad=shipment.pad
    location=replace(yard_position((pad.east,pad.north),0,height),altitude=pad.ground_asl,ground_grade=pad.grade)
    crew=(CONTROL_WATCH,) if shipment.role=="junction" else ()
    return Start(ship,location,crew,parking_brake=shipment.role in ("transporter","hoist"))


def outpost_site(configs, *, tripped=False, repaired=False):
    shelter=annex(configs)
    shelter.pieces[0].settings += (Node("MODULE", name="FAMAnnexPower", tripped=str(tripped), repaired=str(repaired)),)
    return Start(habitat(),HABITAT_SITE,(HABITAT_WATCH,)), Start(shelter,ANNEX_SITE)


def load_crew_rotation_fuel(configs, annex_craft, ferry_craft, *, landed):
    # Tonnes of stock LF/Ox. The crew ferry starts with 1.65 t in its tanks.
    # The rotation takes two metered hose transfers and has an ascent and a descent.
    transfer = 1.05 + (0.30 if landed else 0)
    burns = 1.02 + (1.10 if landed else 0)
    for ship in (annex_craft, ferry_craft):
        tanks = []
        capacity = 0.0
        for part in ship.pieces:
            tonnes = .005 * sum(float(r.values("amount")[0]) for r in configs[part.kind].children("RESOURCE")
                                if r.values("name")[0] in ("LiquidFuel", "Oxidizer"))
            if tonnes:
                capacity += tonnes
                tanks.append(part)
        amount = capacity - transfer if ship is annex_craft else 1.65 + transfer - burns
        if not 0 < amount <= capacity:
            raise ValueError(f"{ship.title} cannot store the crew rotation's {amount:g} tonnes of LF/Ox")
        for tank in tanks:
            tank.propellant_fraction = amount / capacity


def expansion_scenario(configs):
    hall=Start(power_hall(configs,"orbit"),hall_approach(),active_engine=hw.UPPER_ENGINE)
    cargo=tuple(yard_freight_start(configs,s) for s in SHIPMENTS)
    base,shelter=outpost_site(configs)
    crew_ferry=crew_rotation_lsam(configs)
    load_crew_rotation_fuel(configs,shelter.craft,crew_ferry.craft,landed=True)
    flights=(hall,*cargo,base,shelter)
    from yard_delivery import CARGO_NAMES, MANIFESTS
    manifest=" ".join(f"{letter} carried {' and '.join(CARGO_NAMES[k].lower() for k in kinds)}."
                      for letter,kinds in MANIFESTS.items())
    briefing=("After Sea Dragon delivered the outpost's power annex, four Sea Dragon Heavy flights "
              "brought construction freight to Shackleton. Eight landers stand in the southwest yard, with every "
              f"load secured. {manifest} Flight E now approaches in a 15 km polar orbit with the heavy power hall. "
              "Jules keeps radio watch in the original habitat. A routine LSAM flight brought Rina and Tobin. "
              "Rina has boarded the landed control room. Mira and Tobin wait aboard the parked crew ferry to staff the new wing. "
              "Land the hall, clear the freight locks and build each connection with the single rover.")
    operation=Operation("jamestown-expansion","Power Hall","",tuple(s.craft.title for s in flights),yard_steps=STEPS)
    return Scenario(EXPANSION,briefing,(*flights,crew_ferry),(operation,),YARD_EPOCH,commnet=True)


def yard_assembly_demo(configs):
    scenario = expansion_scenario(configs)
    hall = power_hall(configs)
    # Match the surveyed eastern pad, ride height and fuel reserve from the flown pickup practice.
    deck = next(part for part in hall.pieces if part.kind == ex.FRAME)
    deck.propellant_fraction = .302
    site = Surface(*pad_coordinates(HALL_PAD), HALL_PAD.ground_asl, reference_height=1.8506,
                   ground_grade=HALL_PAD.grade)
    old_hall, tractor, *rest = scenario.flights
    operation = scenario.operations[0]
    vessels = tuple(hall.title if name == old_hall.craft.title else name for name in operation.vessels)
    start = replace(scenario, filename=YARD_ASSEMBLY,
                    description="The Power Hall is on the eastern pad. Begin at step 2 and use the Mission Checklist to unload the tractor and assemble the wing.",
                    flights=(tractor, Start(hall, site), *rest), operations=(replace(operation, vessels=vessels),))
    game = scenario_state(start, configs)
    game.children("SCENARIO")[0].set("completed", 1)
    return YARD_ASSEMBLY, game


def polar_approach(epoch=SHACKLETON_DAYLIGHT, pad=ANNEX_PAD):
    latitude, longitude = pad_coordinates(pad)
    # Keep the original time to the descending approach when moving the site in latitude.
    anomaly = pi + 1.03 + radians(-77.01-latitude)
    lead = southbound_lead(latitude,215_000,anomaly)
    return Orbit(215_000,90,polar_node(epoch,longitude,lead),anomaly)


def rescue_lsam(configs):
    from build_review import review_craft
    craft = fit_rescue_lsam(review_craft(ferry()), configs)
    tank = next(i for i,p in enumerate(craft.pieces) if p.kind == "famRescueTank")
    mount_radar(craft, configs, tank, .966, 0)
    return craft


def sea_dragon_17(configs):
    """The reviewed Sea Dragon stack after booster separation, carrying a sealed resupply annex."""
    ship = annex(configs, True)
    removed = {hw.RING, hw.BOOST, hw.BALLAST, hw.BOOST_ENGINE}
    indices = {i: j for j, i in enumerate(i for i, item in enumerate(ship.pieces) if item.kind not in removed)}
    ship.pieces = [replace(ship.pieces[i], parent=indices.get(ship.pieces[i].parent),
                           connections={face: indices[k] for face, k in ship.pieces[i].connections.items() if k in indices})
                   for i in indices]
    ship.title = "Sea Dragon 17"
    ship.description = "Uncrewed Sea Dragon resupply flight to Jamestown with its sealed freight, hydrolox transfer stage and formation guidance."
    ship.kind = "Ship"
    ship.sizing = ship.pieces
    return ship


def freight_parking(epoch):
    # KSC's rotation changes the inertial launch meridian. This places a prompt eastbound launch
    # a few degrees behind the resupply flight near insertion and permits ordinary parking-orbit phasing.
    return Orbit(700000, anomaly=(5.88 + 2*pi*epoch/21549.425) % (2*pi), body=KERBIN)


def orbital_demo(configs, payload):
    ship=pathfinder(configs,cargo=payload)
    for piece in ship.pieces:
        for m in piece.settings:
            if m.values("name")==["ModuleWheelDeployment"]:
                m.set("stateString","Retracted");m.set("position",0)
            if m.values("name")==["MultiModeEngine"]:
                m.set("runningPrimary","False")
    return Start(ship,Orbit(700000,0,0,1.36,body=KERBIN),(ED,MOLLY))


def sandbox_state(demo, configs):
    game = scenario_state(demo, configs)
    game.set("Mode", "SANDBOX")
    game.entries = [e for e in game.entries if not (isinstance(e, Node) and e.kind == "SCENARIO"
                    and e.values("name") == ["FAMScenarioObjectives"])]
    return game


def rover_demo(configs):
    from expansion_parts import JUNCTION
    habitat_start,annex_start=outpost_site(configs)
    annex_start=replace(annex_start,crew=(ASSEMBLY_PILOT,))
    rover_pad=SHIPMENTS[0].pad
    truck=Start(yard_transporter(configs),replace(yard_position((rover_pad.east,rover_pad.north),90,.63),
                altitude=rover_pad.ground_asl,ground_grade=rover_pad.grade))
    control=SHIPMENTS[3]
    control_site=replace(yard_position((control.pad.east,control.pad.north),0,1.85),
                         altitude=control.pad.ground_asl,ground_grade=control.pad.grade)
    station=Start(yard_piece(configs,JUNCTION),control_site,(CONTROL_WATCH,))
    name = "Jamestown - Rover Driving"
    demo = Scenario(name, "The transporter starts with its brakes released and three stock solar panels. "
                    "Drive with W/S and steer with A/D. Park broadside to the Sun and check Energy Flow on a panel. "
                    "The staffed Jamestown stations provide local radio control.",
                    (truck, habitat_start, station, annex_start), (),YARD_EPOCH, commnet=True)
    game = sandbox_state(demo, configs)
    chassis = game.children("FLIGHTSTATE")[0].children("VESSEL")[0].children("PART")[0]
    next(r for r in chassis.children("RESOURCE") if r.values("name")==["ElectricCharge"]).set("amount",315)
    return name, game


def payload_demos(configs):
    for payload,label in ((hw.RELAY,"Flight Relay"),(hw.DEPOT,"Fuel Depot"),(hw.STATION,"Station Junction")):
        name="Pathfinder - "+label
        demo=Scenario(name,"Orbiting Pathfinder with a crew and an optional "+label.lower()+
                      ". Open the bay with action group 1 to service or release the payload.",
                      (orbital_demo(configs,payload),),(),EPOCH)
        yield name, sandbox_state(demo, configs)


def parked_rescue(configs):
    ferry = rescue_lsam(configs)
    for piece in ferry.pieces:
        if piece.kind in ("famRescueTank", "famLSAMDriveTank"):
            piece.propellant_fraction = .7
        for module in piece.settings:
            if module.values("name") == ["ModuleWheelDeployment"]:
                module.set("stateString", "Deployed")
                module.set("position", 1)
    lat,lon=pad_coordinates(FERRY_PAD)
    ferry_site = replace(ANNEX_SITE, latitude=lat,longitude=lon,
                         altitude=FERRY_PAD.ground_asl,reference_height=3.02,ground_grade=FERRY_PAD.grade)
    return Start(ferry,ferry_site)


def crew_rotation_lsam(configs):
    start=parked_rescue(configs)
    start.craft.title="FAM S2 - Jamestown Crew Rotation LSAM"
    return replace(start,crew=(ASSEMBLY_PILOT,ASSEMBLY_ENGINEER))


def blackout_scenario(configs):
    base,shelter=outpost_site(configs,tripped=True)
    original=flight_kit(base).craft
    ship,berths=commissioned_outpost(configs,original)
    staff={ex.JUNCTION:CONTROL_WATCH,ex.LAB:ASSEMBLY_ENGINEER,ex.HALL:ASSEMBLY_PILOT}
    room_crew=tuple((i,(staff[p.kind],)) for i,p in enumerate(ship.pieces) if p.kind in staff)
    outpost=replace(base,craft=ship,pressure_berths=berths,room_crew=room_crew)
    departed_ferry=crew_rotation_lsam(configs)
    load_crew_rotation_fuel(configs,shelter.craft,departed_ferry.craft,landed=True)
    bus=rescue_lsam(configs)
    return Scenario(BLACKOUT,
                    "Jamestown's new wing is staffed, but the original power annex has lost power. "
                    "Bring Gordo and Tracie down from low Mun orbit, reset the annex breaker on EVA "
                    "and shelter both crew inside. Keep the landing lane clear of the assembled outpost.",
                    (Start(bus,polar_approach(BLACKOUT_EPOCH),(GORDO,TRACY),"famLSAMDriveMotor"),
                     shelter,outpost),
                    (Operation("jamestown-rescue","LSAM","",(bus.title,shelter.craft.title,outpost.craft.title)),),
                    BLACKOUT_EPOCH)


def surface_refueling_demo(configs):
    _,annex_start=outpost_site(configs,repaired=True)
    rescue=parked_rescue(configs)
    name = "Jamestown - Surface Refueling"
    demo = Scenario(name, "A crewed LSAM has parked 14 m from the repaired power annex at Shackleton. "
                    "Take the receiving hose on EVA, connect it to the annex and replenish the ferry.",
                    (replace(rescue,crew=(GORDO,TRACY)),replace(annex_start,crew=())), (), SHACKLETON_DAYLIGHT)
    return name, sandbox_state(demo, configs)


def scenarios(configs):
    sea, plane, freighter = annex(configs,True), pathfinder(configs,True), sea_dragon_17(configs)
    apollo, soyuz = joint_flight(configs,False), joint_flight(configs,True)
    outpost = habitat()
    operations = (
        Scenario(SEA_DRAGON,"Season 2 begins at the base you established in Season 1. Launch Sea Dragon from "
                 "the ocean, transfer its cargo to the Mun and park the powered annex within 200 m of Jamestown.",
                 (Start(sea,OCEAN),Start(outpost,HABITAT_SITE)),(Operation("sea-dragon","Sea Dragon","",
                 (sea.title,outpost.title)),),EPOCH),
        expansion_scenario(configs),
        Scenario(PATHFINDER,"Take off from KSC on the carrier. Above 4 km, level the wings, cut carrier throttle and wait for the jets to spool down. Release the cradle, light Pathfinder’s shoulder jets "
                 "once clear, then switch to the centerline NERVA. Rendezvous with Sea Dragon 17 in Kerbin orbit, escort "
                 "its Jamestown resupply flight into Mun orbit and return the same crew to KSC.",
                 (Start(plane,RUNWAY,(ED,MOLLY)),Start(freighter,freight_parking(EPOCH),active_engine=hw.UPPER_ENGINE)),
                 (Operation("pathfinder","Pathfinder","",(plane.title,freighter.title)),),EPOCH),
        Scenario(APOLLO_SOYUZ,"Apollo and Soyuz begin 240 m apart in a 100 km Kerbin orbit. Dock through the transfer "
                 "adapter, exchange a visitor, then bring both crews home in their own descent capsules.",
                 (Start(apollo,Orbit(700000,0,0,1.55,body=KERBIN),(DANIELLE,WUBBO),"famApolloSMMotor"),
                  Start(soyuz,Orbit(700000,0,0,1.55+240/700000,body=KERBIN),(ALEXEI,LOK_PILOT),"famSoyuzService")),
                 (Operation("apollo-soyuz","Apollo and Soyuz","",(apollo.title,soyuz.title)),),EPOCH),
        blackout_scenario(configs),
    )
    return operations


def write_scenarios(configs):
    from yard_delivery import ocean_freight_demo
    for operation in scenarios(configs):
        scenario_state(operation,configs).write(SCENARIOS/(operation.filename+".sfs"))
    directory=hw.ROOT/"demos/season-2"
    directory.mkdir(parents=True,exist_ok=True)
    for name,game in (*payload_demos(configs), surface_refueling_demo(configs), rover_demo(configs),
                      ocean_freight_demo(configs), yard_assembly_demo(configs)):
        game.write(directory/(name+".sfs"))
