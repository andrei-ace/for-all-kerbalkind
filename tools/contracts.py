"""Season 1 Mission Control contracts; vessel keys are stable across names and saves."""

from config import Node
from parts import APOLLO, L3, LOGISTICS, SEASON, SHIPS
from config import read_node
from yard_site import MARKER_LATITUDE as SITE_LAT, MARKER_LONGITUDE as SITE_LON, campaign_node, survey_config

GROUP = "FAMSeasonOne"
SOVIET = GROUP + "Soviet"
AMERICAN = GROUP + "American"
AGENCY = "Kerbin World-Firsts Record-Keeping Society"
BASE = "FAMS1Jamestown"
FERRY = "FAMS1RescueFerry"
OSPREY = "Apollo 24 Osprey"


def parameter(kind, name, title=None, **fields):
    node = Node("PARAMETER", name=name, type=kind, **fields)
    if title:
        node.add("title", title)
    return node


def group(name, title, *conditions, define=None, vessel=None, after=True, duration=None, notes=None):
    step = parameter(
        "VesselParameterGroup",
        name,
        title,
        completeInSequence=str(after).lower(),
        disableOnStateChange="true",
    )
    if define:
        step.add("define", define)
    if vessel:
        step.add("vessel", vessel)
    if duration:
        step.add("duration", duration)
    if notes:
        step.add("notes", notes)
    for condition in conditions:
        step.child(condition)
    return step


def hardware(part, absent=False, title=None):
    node = parameter(
        "PartValidation", part + ("Absent" if absent else "Aboard"), title, part=part, minCount=int(not absent)
    )
    if absent:
        node.add("maxCount", 0)
    if title:
        node.add("hideChildren", "true")
    return node


def crew(minimum, maximum=None, title=None):
    node = parameter("HasCrew", "Crew", title, minCrew=minimum)
    if maximum is not None:
        node.add("maxCrew", maximum)
    return node


def state(situation, body="Mun", title=None):
    return parameter("ReachState", situation.title(), title, targetBody=body, situation=situation)


def stock(name, quantity):
    return parameter("HasResource", name, resource=name, minQuantity=quantity)


def at_site():
    return parameter(
        "VisitWaypoint",
        "AtShackleton",
        "Within 1.2 km of the Shackleton survey marker",
        index=0,
        horizontalDistance=1200,
        hideOnCompletion="false",
    )


def site_marker():
    waypoint = Node(
        "WAYPOINT",
        name="Shackleton survey site",
        targetBody="Mun",
        icon="sample",
        latitude=SITE_LAT,
        longitude=SITE_LON,
        altitude=0,
    )
    return Node("BEHAVIOUR", name="Shackleton", type="WaypointGenerator").child(waypoint)


def docking(name, first, second, title, notes):
    return (
        parameter("Docking", name, title, completeInSequence="true")
        .add("vessel", first)
        .add("vessel", second)
        .add("notes", notes)
    )


def requirement(kind, name, **values):
    return Node("REQUIREMENT", name=name, type=kind, **values)


def mission(key, title, tech, previous, description, synopsis, completed, advance, reward, science):
    c = Node(
        "CONTRACT_TYPE",
        name=key,
        group=SOVIET if key == "FAMS1RedMun" else AMERICAN,
        title=title,
        agent=AGENCY,
        targetBody="Mun",
        description=description,
        synopsis=synopsis,
        completedMessage=completed,
        maxCompletions=1,
        maxSimultaneous=1,
        minExpiry=0,
        maxExpiry=0,
        deadline=0,
        advanceFunds=advance,
        rewardFunds=reward,
        rewardScience=science,
        rewardReputation=8,
    )
    c.child(requirement("TechResearched", "SeasonResearch", tech=tech))
    if previous:
        c.child(requirement("CompleteContract", "PreviousFlight", contractType=previous))
    craft_names = {
        "FAMS1RedMun": ("N1-L3",),
        "FAMS1Apollo11": ("Saturn V Apollo",),
        "FAMS1JamestownCampaign": ("Apollo 15 Survey", "Jamestown Delivery", "LSAM Delivery"),
    }[key]
    manifest = set()
    for name in craft_names:
        craft = read_node(SHIPS / ("FAM S1 - " + name + ".craft"))
        manifest.update(piece.values("part")[0].rsplit("_", 1)[0] for piece in craft.children("PART"))
    gate = requirement("PartUnlocked", "FlightHardware", checkOnActiveContract="false")
    for part in sorted(manifest):
        gate.add("part", part)
    c.child(gate)
    return c


def moon_landing(soviet):
    if soviet:
        c = mission(
            "FAMS1RedMun",
            "S1.1  Red Mun",
            L3,
            None,
            "The first pilot to step onto the Mun will fly alone for the last few kilometres. Send two in the LOK, then move one into the LK.",
            "Land an LK pilot, reunite by docking or EVA in Mun orbit and recover both crew on Kerbin.",
            "The LK crew is home after the Soviet landing.",
            40000,
            45000,
            50,
        )
        orbiter, lander, key, landed = "famLOK", "famLK", "FAMS1LOK", 1
        launch_craft, command, landing_craft, transfer = "N1-L3", "LOK", "LK", "Block G"
        landing_crew, full_crew = "one Kerbal", "both Kerbals"
    else:
        c = mission(
            "FAMS1Apollo11",
            "S1.2  Apollo 11",
            APOLLO,
            "FAMS1RedMun",
            "Apollo will leave a pilot in the command module while two crewmates take the lunar module to the surface.",
            "Leave one Kerbal in Columbia, land two in Eagle, reunite by docking or EVA and recover all three on Kerbin.",
            "Apollo is home. The program can now research the survey and habitat hardware.",
            42000,
            48000,
            240,
        )
        orbiter, lander, key, landed = "famApolloCM", "famLMAscent", "FAMS1Columbia", 2
        launch_craft, command, landing_craft, transfer = "Saturn V Apollo", "Columbia", "Eagle", "the S-IVB"
        landing_crew, full_crew = "two Kerbals", "all three Kerbals"
    c.child(requirement("TechResearched", "RecoverySystems", tech="survivability"))
    c.child(requirement("Facility", "LaunchPad", facility="LaunchPad", minLevel=2))
    c.child(requirement("Facility", "EVATraining", facility="AstronautComplex", minLevel=2))
    lander_key = key + "Lander"
    c.child(
        group(
            "Launch",
            f"Launch {launch_craft} into Kerbin orbit",
            parameter("NewVessel", "NewLaunch", "Launch after accepting the contract"),
            hardware(orbiter, title=f"Carry {command}"),
            hardware(lander, title=f"Carry {landing_craft}"),
            state("ORBITING", "Kerbin", "Reach a closed orbit around Kerbin"),
            crew(landed + 1, landed + 1, f"Launch with {full_crew}"),
            after=False,
            notes=f"Load FAM S1 - {launch_craft} in the VAB. Put {full_crew} in {command} and keep "
                  f"{landing_craft} attached through Kerbin orbit.",
        )
    )
    c.child(
        group(
            "ParkOrbiter",
            f"Park {command} in Mun orbit with one Kerbal aboard",
            hardware(orbiter, title=f"Control {command}"),
            hardware(lander, absent=True, title=f"Separate {landing_craft} from {command}"),
            state("ORBITING", title=f"Keep {command} in Mun orbit"),
            crew(1, 1, f"Leave exactly one Kerbal aboard {command}"),
            define=key,
            notes=f"Use {transfer} for the Mun transfer and capture. Cut throttle and stage to release the spacecraft. "
                  f"Move {landing_crew} into {landing_craft} by docking or EVA. Leave the spacecraft separate "
                  f"and switch to {command} to confirm its orbit.",
        )
    )
    c.child(
        group(
            "LandCrew",
            f"Land {landing_craft} with {landing_crew}",
            hardware(lander, title=f"Control {landing_craft}"),
            state("LANDED", title="Touch down on the Mun"),
            crew(landed, landed, f"Keep {landing_crew} aboard {landing_craft}"),
            define=lander_key,
            notes=f"Switch to {landing_craft} for descent. Keep the landing platform attached until this "
                  f"objective checks off. Leave the other Kerbal aboard {command} in orbit.",
        )
    )
    c.child(group("Ascend", f"Fly {landing_craft}'s ascent cabin to Mun orbit",
                  state("ORBITING", title="Establish Mun orbit in the ascent cabin"), vessel=lander_key,
                  notes="Cut throttle and stage away the landing platform. Throttle up once clear and "
                        "circularize in the ascent cabin."))
    c.child(docking("Reunite", key, lander_key, f"Reunite with {command} by docking or EVA",
                    f"Match {command}'s orbit and slow down relative to it. Dock the nose ports and use Transfer Crew, "
                    f"or fly the landing crew across on EVA and board {command}."))
    c.child(
        group(
            "BringThemHome",
            f"Recover {command} with {full_crew} on Kerbin",
            hardware(orbiter, title=f"Return in {command}"),
            crew(landed + 1, landed + 1, f"Seat {full_crew} in {command}"),
            parameter("ReturnHome", "KerbinSurface", "Land or splash down on Kerbin"),
            parameter("RecoverVessel", "RecoverCabin", "Choose Recover Vessel after touchdown"),
            vessel=key,
            notes=f"Leave {landing_craft} in Mun orbit and use {command}'s service engine for the return. "
                  "Separate the service section above the atmosphere. Hold the heat shield forward, stage both "
                  "chutes when safe, then choose Recover Vessel.",
        )
    )
    return c


def core_experiment(recovery):
    recover = recovery == "Recover"
    return parameter(
        "CollectScience",
        "Core" + recovery,
        "Recover the Shackleton core on Kerbin" if recover else "Keep the Shackleton core experiment",
        targetBody="Mun",
        biome="Polar Crater",
        situation="SrfLanded",
        experiment="famPolarCore",
        recoveryMethod=recovery,
        notes="Take the core on EVA before leaving the sampler. After rendezvous, use Store samples on the "
              "return capsule. Confirm the core under Review samples, then recover that capsule on Kerbin."
              if recover else "Open the sampler menu. Choose Drill a regolith core and then Keep Experiment.",
    )


def jamestown_campaign():
    c = mission(
        "FAMS1JamestownCampaign",
        "S1.3  Jamestown Campaign",
        LOGISTICS,
        "FAMS1Apollo11",
        "Return a Shackleton core in the Apollo return capsule. Land and crew Jamestown, then use the same LSAM "
        "for the Apollo 24 rescue. Osprey waits in polar Mun orbit while you establish the base.",
        "Survey, establish and crew Jamestown, then rescue Apollo 24 using the same LSAM.",
        "The crew is safe at Jamestown and Osprey has propellant again.",
        135000,
        180000,
        165,
    )
    c.child(requirement("Facility", "AssemblyBuilding", facility="VehicleAssemblyBuilding", minLevel=2))
    c.child(requirement("Facility", "FuelTransfer", facility="ResearchAndDevelopment", minLevel=2))
    c.child(requirement("Facility", "LaunchPad", facility="LaunchPad", minLevel=2))
    c.child(requirement("Facility", "EVATraining", facility="AstronautComplex", minLevel=2))
    c.child(requirement("TechResearched", "RecoverySystems", tech="survivability"))
    c.child(Node("DATA", type="Kerbal", survivor="NewKerbal(Female)", hidden="true"))
    c.child(site_marker())
    target = Node(
        "VESSEL",
        name=OSPREY,
        craftURL="FAMSeasons/Season1/Contracts/Assets/Osprey.craft",
        vesselType="Ship",
        targetBody="Mun",
        owned="true",
    )
    target.child(Node("ORBIT", SMA=295000, ECC=0.16, INC=90, LPE=30, LAN=campaign_node(0), MNA=1.25, EPH=0, REF=2))
    target.child(Node("CREW", name="@/survivor", gender="Female", count=1, addToRoster="true"))
    c.child(Node("BEHAVIOUR", name="SpawnOsprey", type="SpawnVessel").child(target))
    tasks = (
        group(
            "Drill",
            "Land the Apollo survey crew and drill at Shackleton",
            hardware("famIceCorer", title="Use the lander with the Shackleton core sampler"),
            state("LANDED", title="Land the survey craft on the Mun"),
            at_site(),
            crew(1, title="Keep a Kerbal aboard the survey lander"),
            core_experiment("None"),
            notes="Fly FAM S1 - Apollo 15 Survey. Land in the Polar Crater near the Shackleton marker and run the sampler "
                  "from the lander's part menu.",
        ),
        core_experiment("Recover"),
        group(
            "LandBase",
            "Land and stabilize the uncrewed Jamestown habitat",
            hardware("famJamestown", title="Control the Jamestown habitat"),
            crew(0, 0, "Keep the habitat uncrewed until the landing checks off"),
            state("LANDED").add("maxSpeed", 0.5).add("speedMode", "Surface"),
            at_site(),
            parameter("FAMHabitat", "StandUpright", "Habitat axis within 15 degrees of vertical"),
            stock("ElectricCharge", 100),
            define=BASE,
            duration="30s",
            notes="Fly FAM S1 - Jamestown Delivery. In Mun orbit, release the roof airlock and use its RCS to "
                  "dock it at a side port. Keep the stairs stowed for descent. Touch down near the marker and "
                  "hold the empty habitat upright and powered for 30 seconds.",
        ),
        group(
            "ParkFerry",
            "Park the two-crew LSAM beside Jamestown",
            hardware("famLSAMCab"),
            hardware("famLSAMDriveTank"),
            hardware("famJamestown", absent=True, title="Keep the LSAM separate from the habitat"),
            state("LANDED"),
            crew(2),
            stock("LiquidFuel", 180),
            stock("Oxidizer", 220),
            parameter("Rendezvous", "NearHabitat", "Park within 200 m of Jamestown", vessel=BASE, distance=200),
            define=FERRY,
            notes="Fly FAM S1 - LSAM Delivery with two Kerbals. Target the parked habitat and touch down within "
                  "200 m with at least 180 LiquidFuel and 220 Oxidizer for the rescue.",
        ),
        group(
            "StaffBase",
            "Staff the main Jamestown habitat",
            hardware("famJamestown"),
            state("LANDED"),
            at_site(),
            parameter("FAMHabitat", "Resident", "A Kerbal inside the habitat", minimumOccupants=1),
            vessel=BASE,
            notes="Lower the frame to boarding height, lock the cylinders and deploy the airlock stairs. Leave "
                  "a pilot in the LSAM and send the other Kerbal on EVA to board the airlock. Use Transfer Crew "
                  "to move them into the main habitat, then control Jamestown to confirm the resident.",
        ),
        group(
            "Intercept",
            "Rendezvous with Apollo 24 Osprey in the LSAM",
            state("ORBITING"),
            parameter("Rendezvous", "NearOsprey", "Approach within 150 m of Osprey", vessel=OSPREY, distance=150),
            vessel=FERRY,
            notes="Use the same LSAM that brought the crew. Target Osprey in map view, launch as its orbital "
                  "plane crosses the base, then match orbits and slow down at the rendezvous.",
        ),
        docking("DockOsprey", FERRY, OSPREY, "Dock the LSAM to Osprey's nose port",
                "Choose Control From Here on the LSAM nose port and Set as Target on Osprey's port. "
                "Hold attitude with SAS and translate slowly with RCS until the ports capture."),
        group(
            "VerifyTransfer",
            "Refuel Osprey's service module and verify it after undocking",
            hardware("famApolloSMBus"),
            hardware("famLSAMCab", absent=True, title="Undock the LSAM from Osprey"),
            stock("LiquidFuel", 18),
            stock("Oxidizer", 22),
            state("ORBITING"),
            vessel=OSPREY,
            notes="Move the survivor into the empty LSAM seat while docked. Open the two tank menus and choose In "
                  "on Osprey's service tank. Give it at least 18 LiquidFuel and 22 Oxidizer. Undock, switch to Osprey "
                  "and wait for its fuel check.",
        ),
        group(
            "LandSurvivor",
            "Land the LSAM beside Jamestown with the survivor aboard",
            hardware("famLSAMCab"),
            state("LANDED"),
            at_site(),
            parameter("Rendezvous", "NearBase", "Park within 200 m of Jamestown", vessel=BASE, distance=200),
            parameter("HasCrew", "Survivor", "Carry the named Apollo 24 survivor", kerbal="@/survivor"),
            vessel=FERRY,
            notes="Switch back to the LSAM after the Osprey fuel check. Fly it down and park near the habitat "
                  "with the survivor still in the LSAM.",
        ),
        group(
            "SafeInside",
            "Bring the rescued Kerbal into the main habitat",
            hardware("famJamestown"),
            state("LANDED"),
            at_site(),
            parameter(
                "FAMHabitat",
                "SurvivorInside",
                "The survivor inside the upright habitat",
                minimumOccupants=1,
                occupant="@/survivor",
            ),
            vessel=BASE,
            notes="Send the survivor on EVA from the landed LSAM. Board Jamestown and transfer them from the "
                  "airlock into the main habitat. Switch to Jamestown to finish the contract.",
        ),
    )
    sequence = parameter("Sequence", "JamestownOperations", "Survey, establish and rescue")
    for i, task in enumerate(tasks):
        if i:
            sequence.add("hiddenParameter", task.values("name")[0])
        sequence.child(task)
    return c.child(sequence)


def write_contracts():
    survey_config().write(SEASON / "JamestownSite.cfg")
    folder = SEASON / "Contracts"
    group_config = Node(
        "CONTRACT_GROUP",
        name=GROUP,
        displayName="For All Mankind - Season 1",
        minVersion="2.11.0",
        agent=AGENCY,
        maxSimultaneous=1,
    )
    group_config.child(Node("CONTRACT_GROUP", name=SOVIET, displayName="Soviet Program"))
    group_config.child(Node("CONTRACT_GROUP", name=AMERICAN, displayName="American Program"))
    group_config.write(folder / "Group.cfg")
    contracts = [moon_landing(True), moon_landing(False), jamestown_campaign()]
    for i, c in enumerate(contracts, 1):
        c.write(folder / f"{i:02d}-{c.values('name')[0]}.cfg")
