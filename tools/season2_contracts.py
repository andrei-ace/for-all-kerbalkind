"""Mission Control flights for the second Jamestown expedition."""

from build_review import review_craft
from config import Node
from contracts import AGENCY, parameter, requirement
from expansion_fleet import expansion_starters
from scenarios import KERBIN, Orbit, habitat
from season2_fleet import fleet
from season2_scenarios import (BLACKOUT_EPOCH, OCEAN, YARD_EPOCH, crew_rotation_lsam, freight_parking,
                              hall_approach, polar_approach, rescue_lsam, sea_dragon_17, yard_freight_start,
                              yard_position)
from yard_mission import SHIPMENTS, STEPS
from yard_delivery import advance_launchers
from yard_site import ANNEX_PAD, FERRY_PAD, HABITAT_PAD, pad_coordinates
import season2_hardware as hw

GROUP = "FAMSeasonTwo"
PREDECESSOR = "FAMS1JamestownCampaign"
NAMES = ("FAMS2SeaDragon", "FAMS2JamestownExpansion", "FAMS2Pathfinder", "FAMS2ApolloSoyuz", "FAMS2JamestownRescue")
FOLDER = hw.SEASON / "Contracts"


def fixture(name, file, body, orbit=None, crew=0, armed_engine=None, surface_epoch=None, site_offset=None, heading=0,
            yard_shipment=None, site_height=None):
    kind = "Lander" if yard_shipment else {"RescueLSAM": "Lander", "CrewRotationLSAM": "Lander", "PowerHallDelivery": "Lander",
            "JamestownWorks": "Base", "LiftTransporter": "Rover"}.get(file,"Ship")
    vessel = Node("VESSEL", name=name, craftURL=f"FAMSeasons/Season2/Contracts/Assets/{file}.craft",
                  vesselType=kind, targetBody=body, owned="true")
    if site_offset is not None:
        place = yard_position(site_offset,heading,0)
        vessel.add("lat",place.latitude).add("lon",place.longitude).add("heading",heading)
    elif orbit is None:
        # Offshore from KSC. The altitude of the root places the flotation collar in the water.
        vessel.add("lat", OCEAN.latitude).add("lon", OCEAN.longitude).add("alt", OCEAN.reference_height)
    else:
        vessel.child(orbit.node(0))
    for index in range(crew):
        vessel.child(Node("CREW", count=1, gender=("Female", "Male")[index % 2], addToRoster="true"))
    behaviour = Node("BEHAVIOUR", name="Supply" + file, type="FAMFlightFixture").child(vessel)
    if site_offset is not None:
        behaviour.add("siteEast",site_offset[0]).add("siteNorth",site_offset[1])
        if site_height is not None:
            behaviour.add("siteHeight",site_height)
    if yard_shipment is not None:
        behaviour.add("yardRole",yard_shipment.role).add("siteGroundASL",yard_shipment.pad.ground_asl)
        east, north = yard_shipment.pad.grade
        behaviour.add("siteGradeEast",east).add("siteGradeNorth",north)
    if armed_engine:
        behaviour.add("armedEngine", armed_engine)
    if surface_epoch is not None:
        behaviour.add("surfaceEpoch", surface_epoch)
        latitude, longitude = pad_coordinates(HABITAT_PAD if file=="PowerHallDelivery" else ANNEX_PAD)
        behaviour.add("orbitSiteLatitude",latitude).add("orbitSiteLongitude",longitude)
    return behaviour


def objective(name, title, notes, sequential=True):
    return parameter("FAMFlightCheck", name, title, phase=name, notes=notes,
                     completeInSequence=str(sequential).lower(), disableOnStateChange="true")


def mission(configs, index, title, body, description, synopsis, completed, tech, hardware, facilities,
            advance, reward, science, fixtures, objectives, reputation=8):
    key = NAMES[index]
    contract = Node("CONTRACT_TYPE", name=key, group=GROUP, title=f"S2.{index + 1}  {title}", agent=AGENCY,
                    targetBody=body, description=description, synopsis=synopsis, completedMessage=completed,
                    maxCompletions=1, maxSimultaneous=1, minExpiry=0, maxExpiry=0, deadline=0,
                    advanceFunds=advance, rewardFunds=reward, rewardScience=science, rewardReputation=reputation)
    contract.child(requirement("CompleteContract", "PreviousFlight", contractType=NAMES[index-1] if index else PREDECESSOR,
                               checkOnActiveContract="false"))
    parts = sorted({piece.kind for assembly in hardware for piece in assembly.pieces})
    technologies = sorted({tech} | {configs[p].values("TechRequired")[0] for p in parts})
    research = requirement("TechResearched", "FlightResearch", checkOnActiveContract="false")
    manifest = requirement("PartUnlocked", "FlightHardware", checkOnActiveContract="false")
    for node in technologies:
        research.add("tech", node)
    for part in parts:
        manifest.add("part", part)
    contract.child(research).child(manifest)
    for facility in facilities:
        contract.child(requirement("Facility", facility, facility=facility, minLevel=2, checkOnActiveContract="false"))
    for start in fixtures:
        contract.child(start)
    contract.child(Node("BEHAVIOUR", name="FlightRecord", type="FAMFlightLog"))
    for task in objectives:
        contract.child(objective(*task))
    contract.write(FOLDER / f"{index + 1:02d}-{key}.cfg")


def write_contracts(configs):
    ships = {s.title.removeprefix("FAM S2 - "): s for s in fleet(configs)}
    sea, annex, carrier = (ships[name] for name in ("Sea Dragon Delivery", "Jamestown Annex", "Pathfinder Air Launch"))
    apollo, soyuz = ships["Apollo"], ships["Soyuz"]
    for piece in soyuz.pieces:
        if piece.kind=="solarPanels1":
            piece.settings+=(Node("MODULE",name="ModuleDeployableSolarPanel",isEnabled="True",deployState="EXTENDED"),)
    lsam, base = rescue_lsam(configs), review_craft(habitat())
    freight = sea_dragon_17(configs)
    for name, ship in (("SeaDragon", sea), ("SeaDragon17", freight), ("Apollo", apollo), ("Soyuz", soyuz), ("RescueLSAM", lsam)):
        ship.render(configs).write(FOLDER / "Assets" / (name + ".craft"))

    Node("CONTRACT_GROUP", name=GROUP, displayName="For All Mankind - Season 2", minVersion="2.14.0",
         agent=AGENCY, maxSimultaneous=1).write(FOLDER / "Group.cfg")

    mission(configs, 0, "Sea Dragon", "Mun",
            "Jamestown needs a two-berth shelter with its own power supply. The uncrewed Sea Dragon is afloat east of KSC. "
            "Send its annex to the Season 1 outpost. If Jamestown was lost, first land a replacement Season 1 habitat and frame at Shackleton.",
            "Launch from the ocean, release the annex in Mun orbit and land it within 200 m of Jamestown.",
            "The annex is on station and its power system is steady. It can supply the construction and crew flights.",
            hw.CARGO, (sea, base), ("TrackingStation", "MissionControl"), 95000, 105000, 140,
            [fixture("Sea Dragon", "SeaDragon", "Kerbin")], [
                ("OceanStart", "Take control of Sea Dragon offshore", "Switch to Sea Dragon from the Tracking Station. Confirm that both stages and the uncrewed annex are aboard before liftoff."),
                ("CargoOrbit", "Carry the annex into Kerbin orbit", "Stage away the spent ocean booster and circularize above 70 km with the annex still attached to the transfer stage."),
                ("MunRelease", "Release the annex in a stable Mun orbit", "Capture into a low polar orbit. Open the cargo fairing and stage the annex clear of the transfer stage."),
                ("AnnexDelivery", "Hold the powered annex upright beside Jamestown for 30 seconds", "Land the annex on its deck within 200 m of the Jamestown habitat. Cut throttle and keep the annex empty and upright, with its breaker closed and at least 1 ElectricCharge, until the hold checks off."),
            ])
    write_expansion_contract(configs)
    mission(configs, 2, "Pathfinder", "Kerbin",
            "The uncrewed Sea Dragon 17 is waiting in a 100 km equatorial orbit with supplies for Jamestown. Launch the complete Pathfinder Air Launch craft from the SPH with one to three Kerbals aboard the orbiter.",
            "Rendezvous in Kerbin orbit, escort the resupply stage into Mun orbit and land the original crew on the KSC runway.",
            "Sea Dragon 17 is in orbit above Jamestown. Pathfinder and its escort crew are home.",
            hw.FLIGHT, (carrier,freight), ("SpaceplaneHangar", "Runway", "TrackingStation"), 95000, 125000, 140,
            [fixture("Sea Dragon 17","SeaDragon17","Kerbin",freight_parking(0),armed_engine=hw.UPPER_ENGINE)], [
                ("RunwayStart", "Take the complete carrier stack to the runway", "Launch FAM S2 - Pathfinder Air Launch from the SPH after accepting the contract. Seat one to three Kerbals in Pathfinder and leave the carrier uncrewed."),
                ("CarrierClimb", "Climb past 1,500 m with the pylon attached", "Keep the crew aboard Pathfinder and climb on the carrier jets. Continue past 4 km with the orbiter engines off."),
                ("AirRelease", "Above 4 km, idle the carrier before releasing Pathfinder", "Level the wings above 4 km. Cut carrier throttle (default X) and let the turbofans spool down. Stage once (default Space) to release the cradle. Wait for the gap to widen and the carrier tail to clear."),
                ("PathfinderOrbit", "Raise periapsis above Kerbin’s atmosphere", "Once clear of the carrier, stage again for the shoulder jets and throttle up. Use action group 2 for the orbital NERVA and establish a periapsis above 70 km with the original crew."),
                ("KerbinEscort", "Rendezvous with Sea Dragon 17", "Target the independent uncrewed cargo stage in its 100 km orbit. Match its velocity within 2 km and at 10 m/s relative speed or less."),
                ("MunEscort", "Escort Sea Dragon 17 into Mun orbit", "Fly Pathfinder’s transfer and capture. The resupply stage follows on its own engine. Both orbits need periapsis of at least 12 km and apoapsis no higher than 250 km. Close within 5 km and 25 m/s."),
                ("RunwayReturn", "Bring Pathfinder and the escort crew to a stop on the KSC runway", "Leave the freighter in Mun orbit. Return to Kerbin and enter from west of KSC. Select the shoulder jets in the lower atmosphere. Action group 2 changes modes. Extend gear and brake to a stop on the runway."),
            ])
    mission(configs, 3, "Apollo–Soyuz", "Kerbin",
            "Two crews are waiting 240 m apart in a 100 km Kerbin orbit. Soyuz has a free seat in its orbital compartment for a visiting Apollo crewmember. Return each crew to its own capsule before undocking.",
            "Dock the two forward ports, exchange a visitor and recover both crews on Kerbin in either order.",
            "Both flight crews are back on Kerbin after a visit through the joint docking tunnel.",
            hw.JOINT, (apollo, soyuz), ("TrackingStation", "MissionControl", "AstronautComplex"), 49000, 75000, 65,
            [fixture("Joint Apollo", "Apollo", "Kerbin", Orbit(700000, anomaly=1.55, body=KERBIN), 2, "famApolloSMMotor"),
             fixture("Joint Soyuz", "Soyuz", "Kerbin", Orbit(700000, anomaly=1.55 + 240 / 700000, body=KERBIN), 2, hw.SERVICE)], [
                ("JointDock", "Dock the Apollo adapter to the Soyuz orbital compartment", "Switch to either ship at the Tracking Station. Choose Control From Here on your port and Set as Target on the other port. Close below 0.5 m/s and wait for Docked."),
                ("VisitSoyuz", "Transfer an Apollo visitor into the Soyuz orbital compartment", "While docked, transfer the Apollo crewmember named in this checklist through the tunnel into the single-seat Soyuz orbital compartment."),
                ("CrewsHome", "Reseat both complete crews in their original return capsules", "Move the visitor back to the Apollo command module. Leave both Soyuz crewmembers in their descent capsule."),
                ("JointUndock", "Undock the two spacecraft in Kerbin orbit", "Use Undock on the mated docking port after both crews have returned."),
                ("RecoverApollo", "Recover the Apollo crew in its command module", "Deorbit and separate both the docking adapter and the service module. Land or splash down under the final parachute stage. Choose Recover Vessel on the separate command capsule. Either crew can come home first.", False),
                ("RecoverSoyuz", "Recover the Soyuz crew in its descent module", "Fold both solar arrays and deorbit. Separate the orbital compartment and service section, then land or splash down under the final parachute stage. Choose Recover Vessel with both cosmonauts aboard. Either crew can come home first.", False),
            ])
    write_rescue_contract(configs, lsam, annex)


def write_rescue_contract(configs, lsam, annex):
    mission(configs, 4, "Jamestown Blackout", "Mun",
            "Jamestown's new wing is operational. A breaker has tripped at the original annex Sea Dragon delivered. "
            "A two-person rescue LSAM is in low polar Mun orbit. Land the crew, reset the exterior breaker and take shelter.",
            "Land beside the original annex, reset its breaker on EVA and shelter both LSAM crewmembers inside.",
            "Power has returned to the annex. Both rescue crewmembers are inside at Jamestown.",
            hw.JOINT, (lsam, annex), ("TrackingStation", "AstronautComplex"), 42000, 90000, 85,
            [fixture("Jamestown Rescue LSAM", "RescueLSAM", "Mun", polar_approach(BLACKOUT_EPOCH), 2,
                     "famLSAMDriveMotor", BLACKOUT_EPOCH)], [
                ("RescueOrbit", "Take control of the two-person LSAM in polar Mun orbit", "Switch to Jamestown Rescue LSAM at the Tracking Station and target the annex delivered during Sea Dragon."),
                ("RescueLanding", "Land both rescuers within 200 m of the original annex", "Keep both assigned rescuers aboard the supplied ferry until it is safely down."),
                ("ResetPower", "Reset the exterior breaker on EVA", "Choose Extend Ladder on the LSAM cabin and send one Kerbal on EVA. Walk to the yellow panel beside the annex hatch, right-click the annex and choose Reset annex breaker."),
                ("ShelterCrew", "Board both rescuers into the powered annex", "Extend the annex ladder. Approach between the legs beneath the hatch and board both original LSAM crewmembers. Check that the annex has ElectricCharge."),
            ])


def write_expansion_contract(configs):
    base=review_craft(habitat())
    arrival,works,transporter=expansion_starters(configs)
    crew_lsam=crew_rotation_lsam(configs)
    freight_starts=[(shipment,yard_freight_start(configs,shipment)) for shipment in SHIPMENTS]
    # The old craft URLs remain available to already accepted preassembled contracts.
    for name,ship in (("PowerHallDelivery",arrival),("JamestownWorks",works),("LiftTransporter",transporter),
                      ("CrewRotationLSAM",crew_lsam.craft),
                      *((s.file,f.craft) for s,f in freight_starts)):
        ship.render(configs).write(FOLDER/"Assets"/(name+".craft"))
    yard_fixtures=[fixture(s.name,s.file,"Mun",crew=len(f.crew),yard_shipment=s,
                           site_offset=(s.pad.east,s.pad.north),site_height=f.location.reference_height)
                  for s,f in freight_starts]
    mission(configs, 1, "Jamestown Expansion", "Mun",
            "After the original annex was delivered, separate Sea Dragon Heavy flights landed eight cargo units near the original habitat. "
            "The cargo is still locked to its individual landers. A routine LSAM flight brought the construction crew. "
            "The duty pilot has boarded the landed control junction and two crew wait aboard the parked LSAM. "
            "The power hall now approaches in a 15 km polar orbit. If the Season 1 hull and frame were lost, rebuild them at Shackleton before accepting.",
            "Fly the power hall down, rig the single rover, unload and berth each section. Staff the control room, laboratory and hall.",
            "Seven field connections link the original habitat, control room, pressure corridors, solar crown, research lab and power hall. The yard rover is available for the next delivery.",
            hw.CARGO, (arrival,base,crew_lsam.craft,*(f.craft for _,f in freight_starts),*advance_launchers(configs)),
            ("TrackingStation", "MissionControl", "AstronautComplex"),
            180000, 475000, 220,
            [fixture("Jamestown Power Hall","PowerHallDelivery","Mun",hall_approach(),armed_engine=hw.UPPER_ENGINE,
                     surface_epoch=YARD_EPOCH), *yard_fixtures,
             fixture("Jamestown Crew Rotation LSAM","CrewRotationLSAM","Mun",crew=2,
                     site_offset=(FERRY_PAD.east,FERRY_PAD.north),heading=90,site_height=crew_lsam.location.reference_height)],
            [(phase,title,hint) for phase,_,title,hint in STEPS], reputation=18)
