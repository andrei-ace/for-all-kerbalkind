"""Flight datums for Jamestown's approved expansion. Layout coordinates are Blender X/Y/Z, Z up.

Stock ports are separate dockingPort2 parts. Every seat below is the port's bottom node,
0.2828832 m behind its capture plane. Positive Blender Y is positive KSP Z.
"""

from math import cos, radians, sin, pi
from config import Node, read_node
from hardware import module, resource
from parts import ROOT, DOCK_DEPTH

HALL = "famExpansionHall"
FRAME = "famExpansionFrame"
JUNCTION = "famExpansionJunction"
CROWN = "famExpansionCrown"
PASSAGE = "famExpansionPassage"
COLLAR = "famExpansionCollar"
ELBOW = "famExpansionElbow"
LAB = "famExpansionLab"
MOVER = "famExpansionTransporter"
HOIST = "famExpansionHoist"
RACK = "famExpansionBatteryRack"
TRACTION = "famExpansionTractionPack"
CRADLE = "famSeaHeavyCradle"
TECH = "famOceanLogistics"
BASE = ROOT / "GameData/FAMSeasons/Season2"
MODELS = BASE / "Expansion"
PARTS = BASE / "Parts"
BERTH = 1.85
PICKUP = 0.96
LIFT = 0.75
TRANSFER_STROKE = PICKUP - LIFT
CARRY_STROKE = TRANSFER_STROKE + 0.16
JR_DEPTH = 0.1474114
# Squad's actual dockingNode sits 7.61 mm behind its building node.
JR_CAPTURE = 0.1398
HOOK = (0, -4.85, 2.46)
HOIST_TRAVEL = 3.92
# Each fixture is the mounting face of a stock Jr., in the same datum as the pressure berths.
HANDLING_SEATS = {
    PASSAGE: (0, 0, 2.77), COLLAR: (0, 0, 2.77), ELBOW: (-.25, 1.90, 2.555),
    JUNCTION: (1.34, 0, 3.125), LAB: (0, 0, 3.49), CROWN: (0, 0, 5.98),
    HOIST: (0, -.96, 5.08),
}
PIECE_FLOOR = {k: 3.048 if k == CROWN else 0 for k in HANDLING_SEATS}
HOIST_AXLES = (-1.88, 1.10)
HOIST_WHEEL_X = 2.24
HOIST_CELLS = tuple((side*1.96,y,1.63) for side in (-1,1) for y in (-.12,.44,1.00))
HOIST_STOWED_COM = (0, .15, .36)
HOIST_COUNTERWEIGHT_MASS = 2.8
HOIST_COUNTERWEIGHT_TRAVEL = 1.05
RACK_PIN = (0,1.65,.50)
TRACTOR_BANK = (0,2.81,.51)
# Match the rear drawbar and stock pack's combined mass and balance.
TRACTION_COM = (0, 2.71016393, .58418033)
ELBOW_FEET= ((-.33,.91),(.33,.91),(-.44,2.03),(.20,2.34),(-1.50,2.46),(-1.50,3.14))
OUTRIGGERS = tuple(radians(a) for a in (34, 146, 214, 326))
ORIGIN_Z = {
    HALL: BERTH,
    FRAME: 1.07,
    JUNCTION: BERTH,
    CROWN: 4.50,
    PASSAGE: BERTH,
    COLLAR: BERTH,
    ELBOW: BERTH,
    LAB: BERTH,
    MOVER: 0.50,
    HOIST: 1.15,
    RACK: .50,
    TRACTION: .50,
    CRADLE: 0,
}
GROUPS = {
    HALL: "hall",
    FRAME: "deck",
    JUNCTION: "hub",
    CROWN: "tower",
    PASSAGE: "passage",
    COLLAR: "bridge",
    ELBOW: "elbow",
    LAB: "lab",
    MOVER: "mover",
    HOIST: "hoist",
    RACK: "rack",
    TRACTION: "traction",
    CRADLE: "shroud",
}
E = (1, 0, 0)
W = (-1, 0, 0)
N = (0, 1, 0)
S = (0, -1, 0)
UP = (0, 0, 1)
DOWN = (0, 0, -1)


def sideways(half):
    return {"west": ((-half, 0, BERTH), W), "east": ((half, 0, BERTH), E)}


PORTS = {
    HALL: sideways(3.25),
    FRAME: {"pickup": ((0, 0, PICKUP), DOWN)},
    JUNCTION: {
        **sideways(2.04),
        "north": ((0, 2.04, BERTH), N),
        "south": ((0, -2.04, BERTH), S),
        "zenith": ((0, 0, 3.22), UP),
    },
    CROWN: {"nadir": ((0, 0, 3.22), DOWN)},
    PASSAGE: sideways(2.30),
    COLLAR: sideways(0.94),
    ELBOW: {"south": ((0, 0, BERTH), S), "west": ((-2.18, 2.80, BERTH), W)},
    LAB: sideways(2.26),
    MOVER: {"top": ((0, 0, LIFT), UP)},
    HOIST: {"tractor": ((0, 0, PICKUP), DOWN)},
    RACK: {},
    TRACTION: {},
    CRADLE: {},
}
# Stock OX-STAT model origins and outward normals, in the approved common ground datum.
SOLAR_FITS = tuple(
    (
        (1.038 * cos(i * pi / 6), 1.038 * sin(i * pi / 6), 3.91 + row * 0.523),
        (cos(i * pi / 6), sin(i * pi / 6), 0),
    )
    for i in range(12)
    for row in range(3)
)
SPARK_FITS = tuple((2.33 * cos(a), 2.33 * sin(a), 0.832) for a in OUTRIGGERS)
# Stock legacy M1 uses its default rescaleFactor of 1.25.
WHEEL_Y = (-1.18, 0, 1.18)
# OX-STAT model origin on the stationary traction battery cover, in the ground datum.
# The stock backing plate sits 2 mm above its model origin.
MOVER_SOLAR = (0, -1.19, 0.708)
MOVER_SOLAR_MODEL = "Squad/Parts/Electrical/radialFlatSolarPanel/model"
TRACTION_SOLAR = ((-.615, 2.45, .55), (.615, 2.45, .55))


def local(kind, v):
    return v[0], v[2] - ORIGIN_Z[kind], v[1]


def direction(v):
    return v[0], v[2], v[1]


def node_values(kind, v, axis, size=1):
    return (*local(kind, v), *direction(axis), size)


NODES = {
    key: {
        name: node_values(key, tuple(p[i] - DOCK_DEPTH * d[i] for i in range(3)), d)
        for name, (p, d) in ports.items()
    }
    for key, ports in PORTS.items()
}
for i, p in enumerate(SPARK_FITS):
    NODES[FRAME]["spark" + str(i)] = node_values(FRAME, p, DOWN, 0)
for k, point in HANDLING_SEATS.items():
    NODES[k]["handling"] = node_values(k, point, UP, 0)
NODES[HOIST]["hook"] = node_values(HOIST, (HOOK[0],HOOK[1],HOOK[2]+JR_CAPTURE), DOWN, 0)
NODES[MOVER]["rack"] = node_values(MOVER,RACK_PIN,N,1)
NODES[RACK]["front"] = node_values(RACK,RACK_PIN,S,1)
NODES[RACK]["battery"] = node_values(RACK,TRACTOR_BANK,UP,2)
NODES[TRACTION]["front"] = node_values(TRACTION,RACK_PIN,S,1)
for k, name, height, axis, size in (
    (HALL, "bottom", 1.228, DOWN, 3),
    (HALL, "top", 3.714, UP, 2),
    (FRAME, "top", 1.228, UP, 3),
    (FRAME, "bottom", 0, DOWN, 3),
    (JUNCTION, "bottom", 0, DOWN, 2),
    (LAB, "bottom", 0, DOWN, 2),
    (PASSAGE, "bottom", 0, DOWN, 1),
    (COLLAR, "bottom", 1, DOWN, 1),
    (ELBOW, "bottom", 0, DOWN, 1),
    (MOVER, "bottom", 0.395, DOWN, 1),
    (HOIST, "bottom", 0.46, DOWN, 1),
    (CRADLE, "bottom", -0.45, DOWN, 3),
    (CRADLE, "top", 1 + PICKUP, UP, 1),
):
    NODES[k][name] = node_values(k, (0, 0, height), axis, size)
# Ground-height stock lateral berths on the transporter are ordinary wheel attachment
# plates. Set from the actual legacy stock mesh/attach-node projection at export.
WHEEL_ORIGIN_Z = 0.36106979847


def wheel_seats(origin_z):
    for side in (-1, 1):
        for i, y in enumerate(WHEEL_Y):
            name = ("left" if side < 0 else "right") + str(i)
            x = side * (1.015 - 0.3093255 * 1.25)
            NODES[MOVER][name] = node_values(
                MOVER, (x, y, origin_z + 0.322 * 1.25), (side, 0, 0), 1
            )


wheel_seats(WHEEL_ORIGIN_Z)
SPECS = {
    HALL: (
        "Jamestown power hall",
        "Utility",
        4.30,
        9800,
        "Four crew berths, exterior breaker and a folding seven-step boarding stair. Fit separate Clamp-O-Trons at the two side pressure locks.",
    ),
    FRAME: (
        "Jamestown four-engine landing frame",
        "FuelTank",
        1.22,
        3900,
        "Four outboard Spark flanges, independent propellant, attitude control and a downward transporter pickup seat.",
    ),
    JUNCTION: (
        "Jamestown utility junction",
        "Coupling",
        1.88,
        3800,
        "Two-seat surface control room beneath the solar crown. A pilot here can drive the yard vehicles by local radio. Four lateral passage berths meet the original 1.85 m sill.",
    ),
    CROWN: (
        "Jamestown photovoltaic crown",
        "Electrical",
        0.51,
        2100,
        "Twelve-sided distribution mast with three OX-STAT seats on each face. A stock port at its foot releases the whole array.",
    ),
    PASSAGE: (
        "Jamestown long transfer passage",
        "Structural",
        0.74,
        1450,
        "Windowed 4.60 m pressure passage on four leveling feet. Fit a standard stock port to each end.",
    ),
    COLLAR: (
        "Jamestown short transfer collar",
        "Structural",
        0.31,
        640,
        "A short pressure connection between adjacent modules with two 1.25 m stock port seats.",
    ),
    ELBOW: (
        "Jamestown rear transfer elbow",
        "Structural",
        0.71,
        1390,
        "Quarter-turn crew passage from the north junction berth to the rear laboratory.",
    ),
    LAB: (
        "Jamestown surface laboratory",
        "Science",
        2.24,
        6200,
        "Two-seat research pressure drum, sample storage and two independent lateral stock docking berths.",
    ),
    MOVER: (
        "Jamestown surface transporter",
        "Ground",
        0.685,
        3275,
        "Six M1 suspension stations and a hydraulic pickup table. The front cover accepts a stock OX-STAT. The rear crossmember takes the enclosed traction pack. The built-in radio receives commands from a pilot at the outpost.",
    ),
    HOIST: (
        "Jamestown mobile lifting jib", "Ground", 4.65, 7100,
        "A counterweighted rail mast on four free-rolling M1 wheels. Couple the transporter below its rear platform. "
        "Raise the forward Jr. above a cargo fitting, lower to capture, then lift its shoes clear. "
        "The side ballast boxes hold traction batteries and seats for six stock OX-STATs. The fixed Jr. above the mast is the descent-yoke restraint.",
    ),
    RACK: (
        "Jamestown traction battery rack", "Structural", .105, 480,
        "Bolt the drawbar to the rear crossmember on the transporter. The circular tray takes a stock Z-4K traction battery for long yard runs.",
    ),
    TRACTION: (
        "Jamestown enclosed traction pack", "Electrical", .305, 4980,
        "A 4,000 EC battery in a low-profile equipment case. Bolt it flush to the surface transporter's rear crossmember. Its narrow housing leaves the lifting jib and outer wheel tracks clear.",
    ),
    CRADLE: (
        "Sea Dragon heavy cargo cradle",
        "Payload",
        0.81,
        2450,
        "Wide-base clamshell and four bearing seats for the power hall. The plate leaves the central pickup and engine bells clear.",
    ),
}


def command(cfg, power, torque, ground_axis=None):
    ctl = module("ModuleCommand", minimumCrew=0)
    if ground_axis:
        ctl.add("defaultControlPointDisplayName", "Up")
        name, orientation = ground_axis
        ctl.child(
            Node(
                "CONTROLPOINT",
                name=name,
                displayName=name.capitalize(),
                orientation=orientation,
            )
        )
    ctl.child(Node("RESOURCE", name="ElectricCharge", rate=0.007))
    cfg.child(ctl)
    cfg.child(module("ModuleSAS", SASServiceLevel=2))
    rw = module(
        "ModuleReactionWheel", PitchTorque=torque, YawTorque=torque, RollTorque=torque
    )
    rw.child(Node("RESOURCE", name="ElectricCharge", rate=0.075))
    cfg.child(rw)
    cfg.child(resource("ElectricCharge", power))


def configs():
    out = {}
    for k, (title, category, mass, cost, desc) in SPECS.items():
        p = Node(
            "PART",
            name=k,
            module="Part",
            author="For All Kerbalkind",
            rescaleFactor=1,
            TechRequired=TECH,
            entryCost=cost * 2,
            cost=cost,
            category=category,
            subcategory=0,
            title=title,
            manufacturer="Jamestown Flight Works",
            description=desc,
            attachRules="1,1,1,1,0",
            mass=mass,
            dragModelType="default",
            maximum_drag=0.2,
            minimum_drag=0.2,
            angularDrag=2,
            crashTolerance=16,
            breakingForce=260,
            breakingTorque=260,
            maxTemp=1400,
            bulkheadProfiles="size1, size2, srf",
            tags="fam season 2 jamestown expansion mun " + title.lower(),
        )
        p.child(Node("MODEL", model="FAMSeasons/Season2/Expansion/" + k))
        if k == ELBOW:
            # The root is the south docking face. The bent shell and its feet bear near the middle of the arc.
            p.add("CoMOffset", "-0.48, -0.10, 1.97")
        if k == RACK:
            p.add("CoMOffset", "0, -0.045, 2.52")
        if k == TRACTION:
            p.add("CoMOffset", ", ".join(f"{v:.8g}" for v in local(k, TRACTION_COM)))
            p.child(resource("ElectricCharge", 4000))
        for name, value in NODES[k].items():
            p.add("node_stack_" + name, ", ".join(f"{v:.8g}" for v in value))
        # A player may set the complete assembly on a surface in the editor. Its
        # underside must touch that surface at the same plane as a stack attachment.
        underside = NODES[k]["nadir" if k==CROWN else "front" if k in (RACK, TRACTION) else "bottom"]
        p.add("node_attach", ", ".join(f"{v:.8g}" for v in underside))
        if k in (HALL, LAB):
            p.add("CrewCapacity", 4 if k == HALL else 2)
            p.child(
                Node(
                    "INTERNAL",
                    name="crewCabinInternals" if k == HALL else "Large_Crewed_Lab_Int",
                )
            )
            p.child(
                module(
                    "ModuleScienceContainer",
                    reviewActionName="Review Stored Data",
                    storeActionName="Store Experiments",
                    evaOnlyStorage=True,
                    storageRange=2.0,
                )
            )
            p.child(
                module("ModuleInventoryPart", InventorySlots=4, packedVolumeLimit=450)
            )
        if k == HALL:
            p.child(resource("ElectricCharge", 400))
            p.child(
                module(
                    "ModuleAnimateGeneric",
                    animationName="FAMExpansionStairs",
                    startEventGUIName="Deploy boarding stairs",
                    endEventGUIName="Fold boarding stairs",
                    actionGUIName="Toggle boarding stairs",
                    allowAnimationWhileShielded=False,
                    evaDistance=4.5,
                    useResourceMass=False,
                )
            )
        if k == FRAME:
            command(p, 260, 5.5)
            p.child(resource("LiquidFuel", 252))
            p.child(resource("Oxidizer", 308))
        if k == JUNCTION:
            # The control room is a landed payload until it reaches the outpost.
            # Stock docking gives a Base priority over the loaded handler.
            p.add("vesselType", "Lander")
            command(p, 150, 0.7, ground_axis=("west", "90,-90,0"))
            p.add("CrewCapacity", 2)
            p.child(Node("INTERNAL", name="mk2LanderCanInternal"))
        if k == CROWN:
            p.child(resource("ElectricCharge", 480))
        if k == LAB:
            lab = module(
                "ModuleScienceLab",
                containerModuleIndex=0,
                dataStorage=420,
                crewsRequired=1,
                canResetConnectedModules=True,
                canResetNearbyModules=True,
                interactionRange=5,
                SurfaceBonus=0.1,
                ContextBonus=0.25,
                homeworldMultiplier=0.1,
            )
            lab.child(Node("RESOURCE_PROCESS", name="ElectricCharge", amount=10))
            p.child(lab)
            p.child(
                module(
                    "ModuleScienceConverter",
                    dataProcessingMultiplier=0.5,
                    scientistBonus=0.25,
                    researchTime=7,
                    scienceMultiplier=5,
                    scienceCap=420,
                    powerRequirement=2,
                    ConverterName="Research",
                    StartActionName="Start Research",
                    StopActionName="Stop Research",
                )
            )
            p.child(resource("ElectricCharge", 160))
        if k == MOVER:
            p.add("vesselType", "Rover")
            command(p, 420, 0.15, ground_axis=("forward", "90,180,0"))
            piston = module(
                "ModuleRoboticServoPiston",
                servoTransformName="TopJoint",
                servoSrfMeshNames="LiftPlate",
                baseTransformName="BottomJoint",
                servoAttachNodes="top",
                traverseVelocityLimits="0.02, 0.18",
                hardMinMaxLimits="0, 0.47",
                softMinMaxExtension="0, 0.47",
                mainAxis="Y",
                servoMass=0.12,
                maxMotorOutput=450,
                positionSpringMutliplier=100,
                positionDampingMutliplier=20,
                motorizedMassPerKN=0.0004,
                motorizedCostPerDriveUnit=0.5,
                efficiency=0.75,
                baseResourceConsumptionRate=0.035,
                referenceConsumptionVelocity=0.18,
            )
            piston.child(Node("RESOURCE", name="ElectricCharge", rate=1))
            p.child(piston)
        if k == HOIST:
            p.add("CoMOffset", ", ".join(str(value) for value in HOIST_STOWED_COM))
            p.child(resource("ElectricCharge",3200))
            piston = module(
                "ModuleRoboticServoPiston", servoTransformName="TopJoint", servoSrfMeshNames="HookCarriage",
                baseTransformName="BottomJoint", servoAttachNodes="hook", mainAxis="Y",
                traverseVelocityLimits="0.015, 0.14", hardMinMaxLimits="0, 3.92", softMinMaxExtension="0, 3.92",
                servoMass=0.36, maxMotorOutput=160, positionSpringMutliplier=100, positionDampingMutliplier=20,
                motorizedMassPerKN=0.0004, motorizedCostPerDriveUnit=0.5, efficiency=0.75,
                baseResourceConsumptionRate=0.05, referenceConsumptionVelocity=0.14,
            )
            piston.child(Node("RESOURCE", name="ElectricCharge", rate=1))
            p.child(piston)
        if k == CRADLE:
            original = read_node(BASE / "Parts/famSeaCradle.cfg").children("PART")[0]
            from copy import deepcopy

            for m in original.children("MODULE"):
                m = deepcopy(m)
                if m.values("name") == ["ModuleProceduralFairing"]:
                    m.set("baseRadius", 3.10)
                    m.set("pivot", "0, 0, 0")
                    m.set("maxRadius", 4.00)
                p.child(m)
        if k in (HALL, MOVER):
            p.child(
                module(
                    "ModuleLight",
                    lightName="workLamp",
                    lightMeshRendererName="WorkLightLenses",
                    useAnimationDim=False,
                    useAutoDim=True,
                    useResources=True,
                    resourceAmount=0.03 if k == HALL else 0.06,
                    lightBrightenSpeed=2.5,
                    lightDimSpeed=2.5,
                )
            )
        if k == HALL:
            p.child(module("FAMSurfaceService"))
        if k == FRAME:
            p.child(module("ModuleDataTransmitter", antennaType="DIRECT", antennaPower=5000000,
                           packetInterval=0.6, packetSize=2, packetResourceCost=8, requiredResource="ElectricCharge"))
        if k in (MOVER, JUNCTION):
            # Append new modules so older flight saves retain their wheels, lift and lights.
            p.child(module("ModuleDataTransmitter", antennaType="INTERNAL" if k == MOVER else "RELAY",
                           antennaPower=5000, packetInterval=1.0, packetSize=2,
                           packetResourceCost=12, requiredResource="ElectricCharge"))
        if k == JUNCTION:
            p.child(module("ModuleProbeControlPoint", minimumCrew=1, multiHop=True))
        if k == MOVER:
            p.child(module("FAMYardLiftControls"))
        if k == HOIST:
            p.child(module("FAMYardLiftControls", counterweightMass=HOIST_COUNTERWEIGHT_MASS))
            p.child(module("ModuleAnimateGeneric", animationName="FAMYardCounterweight",
                           startEventGUIName="Extend counterweight", endEventGUIName="Retract counterweight",
                           actionGUIName="Toggle counterweight", allowDeployLimit=True,
                           allowAnimationWhileShielded=False))
        out[k] = p
    return out


def write_configs():
    PARTS.mkdir(parents=True, exist_ok=True)
    for k, p in configs().items():
        p.write(PARTS / (k + ".cfg"))


if __name__ == "__main__":
    write_configs()
