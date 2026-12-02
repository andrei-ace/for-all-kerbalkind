"""Season 2 flight hardware. Dimensions and attachment points are in KSP metres."""

from copy import deepcopy
from pathlib import Path

from config import Node, read_node
from hardware import module, part_config, resource
from aircraft_flight import LOAD, dimensions as flight_dimensions, fit_part
from aircraft_gear import MAIN as MAIN_GEAR, NOSE as NOSE_GEAR, ORBITER as ORBITER_GEAR, part_config as gear_config
from parts import PACK, ROOT, Part

SEASON = PACK / "Season2"
ART = ROOT / "art/season-2/modular"
CARGO, FLIGHT, JOINT = "famOceanLogistics", "famCarrierFlight", "famJointFlight"
TECH = ((CARGO, "Ocean Launch Logistics", 90, "famMunLogistics", "RDicon_fuelSystems"),
        (FLIGHT, "Carrier Flight Operations", 120, CARGO, "RDicon_aerodynamics"),
        (JOINT, "Joint Orbital Operations", 90, FLIGHT, "RDicon_commandmodules"))
HAB, DECK = "famAnnex", "famAnnexDeck"
BOOST, BOOST_ENGINE, BALLAST = "famSeaFirstTank", "famSeaFirstMotor", "famSeaBallast"
UPPER, UPPER_ENGINE, RING, FAIRING = "famSeaUpperTank", "famSeaUpperMotor", "famSeaRing", "famSeaCradle"
PLANE, DRIVE, WING, FIN = "famPathfinder", "famPathfinderDrive", "famDeltaPanel", "famFlightFin"
CARRIER, RELEASE, BIGWING = "famCarrier", "famCarrierPylon", "famCarrierWing"
CARRIER_JET = "famCarrierTurbofan"
DESCENT, ORBITAL, SERVICE, ADAPTER = "famSoyuzCabin", "famSoyuzOrbital", "famSoyuzService", "famJointAdapter"
RAIL, RELAY = "famPathfinderRail","famPathfinderRelay"
DEPOT,STATION,BOOM="famDepotPallet","famStationNode","famArmBoom"
RADAR = "famLandingRadar"
RESCUE_FRAME = "famLSAMRescueFrame"
RESCUE_CAB = "famLSAMRescueCab"


def pathfinder_gear_mount(side, square):
    if side:
        return (side*.73,-1.50,.405 if square else .52)
    return (0,2.26,.355 if square else .66)


def carrier_gear_mount(side):
    return (side*.78,-.90,1.10) if side else (0,4.92,1.12)


CATALOG = {p.id: p for p in (
    Part(RESCUE_CAB, "LSAM rescue flight deck", "lsam", CARGO, 1.82, 1.04, .50, 1.18, 2500,
         "Reusable three-seat flight deck with a stock-compatible nose port and two OX-STAT mounting shelves.",
         crew=3, internal="Mk1-3"),
    Part(RESCUE_FRAME,"LSAM retractable-gear propulsion frame","frame",CARGO,1.52,1.15,.98,.3655,817,
         "A reusable LSAM drive frame with clear radial approaches for four stock retractable landing struts."),
    Part(RADAR, "LR-2 Mun landing radar", "radar", "electrics", .095, .155, .139, .018, 360,
         "Surface-mount Doppler and altimeter head. Powers a manual landing display with ground range, drift and terrain clearance."),
    Part(DEPOT,"Pathfinder orbital propellant depot","depot",FLIGHT,.69,.57,.57,.28,1750,
         "Two propellant tanks on a self-powered docking pallet. Two visiting ships can dock and transfer fuel.",1.0),
    Part(STATION,"Pathfinder station junction","junction",FLIGHT,.69,.54,.54,.31,1230,
         "Four independent, standard-size docking faces grow a station in two directions per flight."),
    Part(BOOM,"Pathfinder manipulator boom","boom",FLIGHT,.71,.096,.096,.019,110,
         "Lightweight arm segment with two attachment rings for robotic elbow and shoulder joints."),
    Part(RAIL,"Pathfinder payload rail","rail",FLIGHT,.12,.32,.32,.06,280,
         "Spring-ejection mount inside the cargo hold. Open the doors to release a payload from its upper node."),
    Part(RELAY,"Pathfinder flight relay","relay",FLIGHT,.68,.38,.18,.14,970,
         "An independent communications satellite with a fixed antenna, battery, attitude wheels and solar cells."),
    Part(BOOST, "Sea Dragon ocean stage", "tank", CARGO, 10.40, 2.50, 2.50, 6.4, 12600,
         "The broad pressure-fed first-stage tank carries the orange waterline markings.", 84),
    Part(BOOST_ENGINE, "Sea Dragon sea-level engine", "motor", CARGO, 2.70, 2.50, 2.50, 4.9, 10500,
         "A single sea-level bell lifts the ballasted cargo stack clear of the ocean.", thrust=2000, vacuum=322, sea=297, engines=1),
    Part(BALLAST, "Sea Dragon flotation collar", "float", CARGO, .64, 2.52, 2.50, 2.2, 1140,
         "Eight red flotation chambers surround the low ballast keel and leave the exhaust path clear."),
    Part(UPPER, "Sea Dragon transfer tank", "tank", CARGO, 13.13, 2.50, 2.5, 2.65, 6300,
         "Restartable upper-stage propellant supply for Mun transfer and capture.", 25),
    Part(UPPER_ENGINE, "Sea Dragon vacuum engine", "motor", CARGO, 1.95, 2.50, 2.50, 1.55, 3580,
         "An extended vacuum nozzle with a fitted interstage shroud.", thrust=550, vacuum=365, sea=255, engines=1),
    Part(RING, "Sea Dragon stage separator", "ring", CARGO, .23, 2.50, 2.50, .22, 440,
         "Five-metre separator between the ocean and vacuum stages."),
    Part(FAIRING, "Sea Dragon cargo fairing", "adapter", CARGO, .45, 2.50, 2.50, .45, 860,
         "Clamshell fairing and payload release for the Jamestown annex."),
    Part(HAB, "Jamestown power annex", "annex", CARGO, 1.80, 1.25, .60, 1.85, 4400,
         "Two berths, a lateral docking collar and an exterior EVA breaker beside the hatch.",
         crew=2, internal="mk1CabinInternal"),
    Part(DECK, "Annex powered landing deck", "motor", CARGO, .80, 1.35, 1.05, .72, 1890,
         "Four radial strut mounts leave the four throttleable landing nozzles clear.", 1.55, 32, 330, 92, 4),
    Part(PLANE, "Pathfinder flight fuselage", "plane", FLIGHT, 8.80, 1.05, .18, 2.65, 6800,
         "A tiled lifting body with a three-seat flight deck, belly pylon socket and internal tank.", 10.5,
         crew=3, internal="PodCockpit"),
    Part(DRIVE, "Pathfinder atmospheric and orbital drive", "motor", FLIGHT, 1.25, .87, .87, 1.52, 6450,
         "Two air-breathing shoulder engines accelerate the orbiter. Switch to the centerline nuclear-thermal engine for vacuum flight. Both systems use LiquidFuel.", thrust=252, vacuum=780, sea=365, engines=1),
    Part(WING, "Pathfinder delta and elevon", "wing", FLIGHT, 4.2, .10, .10, .30, 820,
         "Swept, tile-backed wing with a moving trailing-edge elevon. Mirror across the fuselage."),
    Part(FIN, "Pathfinder wingtip rudder", "fin", FLIGHT, 1.4, .10, .10, .0525, 120,
         "Outward-canted vertical stabilizer and rudder on the tip of a Pathfinder delta panel."),
    Part(CARRIER, "Pathfinder carrier fuselage", "carrier", FLIGHT, 18.0, 1.50, .15, 6.8, 7800,
         "Uncrewed carrier with dorsal release mount, independent avionics and jet fuel."),
    Part(RELEASE, "Pathfinder air-launch pylon", "pylon", FLIGHT, 1.05, .48, .42, .20, 580,
         "The pylon stays with the carrier and releases the orbiter upward."),
    Part(BIGWING, "Carrier mainplane and flap", "wing", FLIGHT, 6.6, .2, .2, 1.0, 1500,
         "Long swept carrier wing with a turbofan mounting plate and an outboard stabilizer socket."),
    Part(DESCENT, "Soyuz descent module", "return", JOINT, 1.42, .90, .57, 1.10, 2200,
         "Two-seat bell-shaped return capsule with an ablative heat shield.", crew=2, internal="mk1CabinInternal"),
    Part(ORBITAL, "Soyuz orbital compartment", "orbital", JOINT, 1.74, .93, .43, .63, 1350,
         "Pressurized visiting compartment and forward docking collar.", crew=1, internal="mk1PodCockpit"),
    Part(SERVICE, "Soyuz instrument and propulsion module", "motor", JOINT, 1.72, .93, .84, .55, 1480,
         "The instrument section carries the solar paddles and deorbit engine.", .67, 23, 323, 106, 1),
    Part(ADAPTER, "Apollo joint docking adapter", "joint", JOINT, 1.25, .57, .55, .32, 980,
         "A short transfer tunnel with a forward docking collar and a separate return release."),
)}
from dataclasses import replace
RIGHT_WING,RIGHT_MAINPLANE="famDeltaPanelR","famCarrierWingR"
for left,right in ((WING,RIGHT_WING),(BIGWING,RIGHT_MAINPLANE)):
    CATALOG[right]=replace(CATALOG[left],id=right,title=CATALOG[left].title+" (starboard)")

RIGHT_FIN="famFlightFinR"
CATALOG[RIGHT_FIN]=replace(CATALOG[FIN],id=RIGHT_FIN,title="Pathfinder wingtip rudder (starboard)")
AIRFRAMES={PLANE,DRIVE,WING,RIGHT_WING,FIN,CARRIER,RELEASE,BIGWING,RIGHT_MAINPLANE}
# Additional stack nodes are shared by the editor, model review and scenario writer.
NODES = {
    HAB: {"side": (1.48, .15, 0, 1, 0, 0, 1)},
    PLANE: {"cargo": (.15,-1.02,.33,0,0,-1,0), "dock": (0,.35,-.14,0,0,-1,1),
            "arm": (-.71,-2.12,-.016,0,1,0,0), "belly": (0, -.25, .74, 0, 0, 1, 1),
            "left": (-1.02, -.9, .03, -1, 0, 0, 1), "right": (1.02, -.9, .03, 1, 0, 0, 1),
            "fin": (0, -3.45, -.68, 0, 0, -1, 1)},
    CARRIER: {"saddle": (0, 1.25, -1.28, 0, 0, -1, 1),
              "left": (-1.46, -.75, .10, -1, 0, 0, 2), "right": (1.46, -.75, .10, 1, 0, 0, 2),
              "tail": (0,-7.72,-.81,0,0,-1,1)},
    WING: {"root": (0, 0, 0, 1, 0, 0, 1), "tip":(-3.4,-1.86,0,-.275637,0,-.961262,0)},
    FIN: {"root": (0, 0, 0, 1, 0, 0, 1)},
    BIGWING: {"root": (0, 0, 0, 1, 0, 0, 2)},
    RIGHT_WING: {"root":(0,0,0,-1,0,0,1),"tip":(3.4,-1.86,0,.275637,0,-.961262,0)}, RIGHT_MAINPLANE: {"root":(0,0,0,-1,0,0,2)},
    STATION: {"fore":(0,0,.70,0,0,1,1),"aft":(0,0,-.70,0,0,-1,1)},
}
STOCK = {"turboFanSize2": "Engine/jetEngines/jetEngineBig.cfg",
         "solarPanels1": "Electrical/3x2ShroudSolarPanels/3x2ShroudSolarPanels.cfg",
         "Separator_1": "Coupling/Separator_1.cfg", "Separator_2": "Coupling/Separator_2.cfg",
         "miniLandingLeg": "Utility/landingLegLT-5/landingLegLT-5.cfg",
         "roverWheel1": "Wheel/roverWheelM1/roverWheelM1.cfg",
         "radialDecoupler": "Utility/decouplerRadialTT-38K/decouplerRadialTT-38K.cfg",
         "SmallGearBay": "Wheel/LandingGear/GearSmall.cfg", "GearSmall": "Wheel/LandingGear/GearMedium.cfg"}


def carrier_turbofan(stock=None, *, authoring=False):
    """Build the distributable ModuleManager patch and its equivalent editor-time prefab."""
    patch = stock is None
    jet = Node("+PART[turboFanSize2]:FOR[FAMSeasons]") if patch else deepcopy(stock)

    def set_fields(target, **fields):
        for key, value in fields.items():
            if patch:
                target.add("%" + key, value)
            elif target.values(key):
                target.set(key, value)
            else:
                target.add(key, value)

    def child(parent, kind, name=None):
        if patch:
            selector = kind + ("[" + name + "]" if name else "")
            node = Node("@" + selector)
            parent.child(node)
            return node
        return next(n for n in parent.children(kind) if not name or n.values("name") == [name])

    factor=1 if authoring else LOAD
    jet_scale=.5 if authoring else flight_dimensions()["jetScale"]
    from aircraft_flight import C5_ENGINE_MASS
    set_fields(jet, name=CARRIER_JET, title="Pathfinder carrier turbofan", manufacturer="Jamestown Flight Works",
               description="High-bypass engine with a wing pylon, integral intake and thrust reverser.",
               TechRequired=FLIGHT, mass=2.25 if authoring else C5_ENGINE_MASS, cost=1300, entryCost=0, tags="fam season 2 carrier jet thrust reverser",
               node_stack_top=f"0, {2*jet_scale:g}, 0, 0, 1, 0, 1",
               node_attach=("0, -1.25, -0.6, 0, 0, 1, 1" if authoring else
                            ", ".join(str(v) for v in [*flight_dimensions()["jetAttach"],0,0,1,1])))
    set_fields(child(jet, "MODEL"), scale=", ".join([str(jet_scale)]*3))
    if not authoring:set_fields(jet,breakingForce=14400,breakingTorque=14400)
    set_fields(child(jet, "MODULE", "ModuleEnginesFX"), maxThrust=180*factor)
    set_fields(child(jet, "MODULE", "ModuleResourceIntake"), area=.015*factor)
    set_fields(child(jet, "RESOURCE", "IntakeAir"), amount=1.7*factor, maxAmount=1.7*factor)
    set_fields(child(child(jet, "MODULE", "ModuleAlternator"), "RESOURCE", "ElectricCharge"), rate=8)
    return jet


def stock_configs(game):
    configs = {part: read_node(Path(game) / "GameData/Squad/Parts" / path).children("PART")[0]
               for part, path in STOCK.items()}
    configs[CARRIER_JET] = carrier_turbofan(configs["turboFanSize2"])
    for kind in (ORBITER_GEAR,NOSE_GEAR,MAIN_GEAR):
        configs[kind]=gear_config(kind,configs["SmallGearBay" if kind==ORBITER_GEAR else "GearSmall"],flight_dimensions()["orbiterGearScale"])
    for name in ("hinge_01_s","rotoServo_00"):
        configs[name]=read_node(Path(game)/"GameData/SquadExpansion/Serenity/Parts/Robotics"/(name+".cfg")).children("PART")[0]
    configs["smallClaw"]=read_node(Path(game)/"GameData/Squad/Parts/Utility/smallClaw/smallClaw.cfg").children("PART")[0]
    return configs


def docking(side):
    return module("ModuleDockingNode", referenceAttachNode=side, nodeTransformName="dockingNode",
                  nodeType="size1", stagingEnabled="False")


# Positions are Unity XYZ at the real stock model origins, in the propulsion part's frame.
# The nuclear bell exits at Y=-.97 and the two ramjet nozzles at Y=-.22.
ENGINE_VISUALS = {
    DRIVE: (("liquidEngineLV-N/model", (0,-.0304,.145), (.83,.54,.83)),
            *(("jetEngines/turboRamJet", (s*.66,.116,-.46), (.50,.56,.50)) for s in (-1,1))),
    BOOST_ENGINE: (("liquidEngineMainsail_v2/liquidEngineMainsail_v2",(0,.265,0),(1.65,.82,1.65)),),
    UPPER_ENGINE: (("Size3AdvancedEngine/Size3AdvancedEngine",(0,.555,0),(1.28,.60,1.28)),),
    DECK: tuple(("liquidEngine48-7S_v2/SparkV2",(x,.229,z),(1.32,1.50,1.32))
                for x in (-.82,.82) for z in (-.73,.73)),
    SERVICE: (("liquidEngineLV-909_v2/TerrierV2",(0,-.223,0),(.75,.96,.75)),),
}
HIDDEN_ENGINE_MESHES = {DRIVE: ("fairingL","fairingR"), BOOST_ENGINE: ("fairing","fairingSmall","UpperCowl","UpperCowlFoil","LowerCowl","LowerCowlFoil"),
                        UPPER_ENGINE: ("obj_fairing",), DECK: ("BoatTail","LgMount","Shroud"),
                        SERVICE: ("TallShroud","ShortShroud","LgTruss","Toroid")}


def drive_modes(cfg, nuclear):
    nuclear.set("engineID","Orbital")
    nuclear.set("thrustVectorTransformName","orbitalThrust")
    selector = module("MultiModeEngine",primaryEngineID="AirBreathing",secondaryEngineID="Orbital",
                      primaryEngineModeDisplayName="Air-breathing",secondaryEngineModeDisplayName="Orbital NERVA",
                      autoSwitchAvailable="False",autoSwitch="False")
    jets = module("ModuleEnginesFX",engineID="AirBreathing",EngineType="Turbine",thrustVectorTransformName="jetThrust",
                  minThrust=0,maxThrust=210,heatProduction=75,useEngineResponseTime="True",engineAccelerationSpeed=.2,
                  engineDecelerationSpeed=.4,atmChangeFlow="True",useVelCurve="True",useAtmCurve="True",
                  machLimit=2.5,machHeatMult=6,flowMultCap=2,runningEffectName="ramjet",exhaustDamage="True",
                  clampPropReceived="True")
    jets.child(Node("PROPELLANT",name="IntakeAir",ratio=8,ignoreForIsp="True"))
    jets.child(Node("PROPELLANT",name="LiquidFuel",ratio=1,DrawGauge="True",resourceFlowMode="STAGE_STACK_FLOW_BALANCE"))
    jets.child(Node("atmosphereCurve").add("key","0 4000 0 0"))
    for curve,points in (("velCurve",("0 1 0 0","0.2 0.98 0 0","0.72 1.716 2.433527 2.433527","1.36 3.2 1.986082 1.986082","2.15 4.9 1.452677 1.452677","3 5.8 0.0005786046 0.0005786046","4.5 3 -4.279616 -4.279616","5.5 0 -0.02420209 0")),
                         ("atmCurve",("0 0 0 0","0.045 0.166 4.304647 4.304647","0.16 0.5 0.5779132 0.5779132","0.5 0.6 0.4809403 0.4809403","1 1 1.013946 0"))):
        profile=Node(curve)
        for point in points: profile.add("key",point)
        jets.child(profile)
    index=cfg.entries.index(nuclear)
    cfg.entries[index:index]=[selector,jets]
    effects=cfg.children("EFFECTS")[0]
    plume=Node("MODEL_MULTI_PARTICLE",modelName="Squad/FX/afterburner_shock",transformName="jetThrust",localScale=".43,.43,.43")
    plume.add("emission","0 0").add("emission","1 0.70").add("speed","0 0.2").add("speed","1 1")
    sound=Node("AUDIO",channel="Ship",clip="sound_jet_low",loop="true")
    sound.add("volume","0 0").add("volume","1 0.7").add("pitch","0 0.5").add("pitch","1 1.15")
    effects.child(Node("ramjet").child(plume).child(sound))


def stock_engine_models(cfg, kind):
    def vector(values): return ",".join(f"{v:.6g}" for v in values)
    for model,position,scale in ENGINE_VISUALS[kind]:
        cfg.child(Node("MODEL",model="Squad/Parts/Engine/"+model,position=vector(position),scale=vector(scale)))
    hide=Node("GAMEOBJECTS")
    for name in HIDDEN_ENGINE_MESHES[kind]: hide.add(name,"false")
    cfg.child(module("ModulePartVariants",baseVariant="Flight",useMultipleDragCubes="false").child(
        Node("VARIANT",name="Flight",displayName="Flight mounting",primaryColor="#ecece5",secondaryColor="#383e42").child(hide)))


def part_definition(p, *, authoring=False):
    from lander_access import BOARDING
    if p.id == RESCUE_CAB:
        cabin = read_node(PACK/"Season1/Parts/famLSAMCab.cfg").children("PART")[0]
        for key, value in (("name",p.id),("title",p.title),("description",p.description),("TechRequired",p.tech),
                           ("tags","fam season 2 lsam rescue crew docking solar")):
            cabin.set(key,value)
        cabin.children("MODEL")[0].set("model","FAMSeasons/Season2/Parts/"+p.id)
        cabin.entries = [e for e in cabin.entries if not isinstance(e,Node) or (
            not {"ModuleDeployableSolarPanel","RetractableLadder"}.intersection(e.values("name"))
            and not any("/ladderTelescopic" in url for url in e.values("model")))]
        BOARDING[p.id].install(cabin)
        return cabin
    if p.id == RESCUE_FRAME:
        # Inherit the released tank interface, structural load limits and mass.
        frame = read_node(PACK/"Season1/Parts/famLSAMDriveFrame.cfg").children("PART")[0]
        for key,value in (("name",p.id),("title",p.title),("description",p.description),("TechRequired",p.tech),
                          ("tags","fam season 2 lsam structural propulsion frame retractable landing leg")):
            frame.set(key,value)
        frame.children("MODEL")[0].set("model","FAMSeasons/Season2/Parts/"+p.id)
        return frame
    cfg = part_config(p)
    cfg.children("MODEL")[0].set("model", "FAMSeasons/Season2/Parts/" + p.id)
    cfg.set("tags", "fam season 2 " + p.title.lower())
    cfg.set("breakingForce", 1600)
    cfg.set("breakingTorque", 1600)
    if p.id == RADAR:
        cfg.set("category", "Science")
        cfg.set("attachRules", "1,1,1,0,0")
        cfg.add("node_attach", "0,-0.0475,0,0,-1,0,0")
        cfg.child(module("FAMLandingRadar"))
        cfg.child(module("ModuleCargoPart", packedVolume=5, stackableQuantity=4))
    if p.id==PLANE:
        cfg.entries=[e for e in cfg.entries if not (isinstance(e,Node) and e.kind=="RESOURCE" and e.values("name")==["Oxidizer"])]
        fuel=next(r for r in cfg.children("RESOURCE") if r.values("name")==["LiquidFuel"])
        fuel.set("amount",2100);fuel.set("maxAmount",2100)
        # The crew deck has the pitch/yaw authority and electrical draw of a stock Mk2 cockpit.
        wheel=next(m for m in cfg.children("MODULE") if m.values("name")==["ModuleReactionWheel"])
        for axis,torque in (("PitchTorque",15),("YawTorque",15),("RollTorque",8)):
            wheel.set(axis,torque)
        wheel.children("RESOURCE")[0].set("rate",.5)
        rcs=next(m for m in cfg.children("MODULE") if m.values("name")==["ModuleRCSFX"])
        rcs.set("thrusterPower",1)
    if p.id==DRIVE:
        motor=next(m for m in cfg.children("MODULE") if m.values("name")==["ModuleEnginesFX"])
        motor.set("EngineType","Nuclear")
        motor.entries=[e for e in motor.entries if not (isinstance(e,Node) and e.kind=="PROPELLANT" and e.values("name")==["Oxidizer"])]
        motor.children("PROPELLANT")[0].set("ratio",1)
        drive_modes(cfg,motor)
    if p.thrust:
        effect=cfg.children("EFFECTS")[0].children("exhaust")[0].children("MODEL_MULTI_PARTICLE")[0]
        # The stock ModelMultiParticleFX scales the actual emitter at each nozzle transform.
        plume,scale={BOOST_ENGINE:("ks1_Exhaust",1.48),UPPER_ENGINE:("hydroLOXFlame",1.14),
                     DRIVE:("hydroLOXFlame",.42),DECK:("shockExhaust_blue_small",.30),
                     SERVICE:("shockExhaust_red_small",.40)}[p.id]
        effect.set("modelName","Squad/FX/"+plume);effect.add("localScale",f"{scale},{scale},{scale}")
        thrust_name="orbitalThrust" if p.id==DRIVE else "famThrust"
        effect.set("transformName",thrust_name)
        if p.id!=DRIVE:
            next(m for m in cfg.children("MODULE") if m.values("name")==["ModuleEnginesFX"]).set("thrustVectorTransformName",thrust_name)
        if p.id==DRIVE:
            # Use Squad's centered hydrogen plume. Its emitter sits 0.3285 m upstream in the stock model.
            effect.entries=[entry for entry in effect.entries if not isinstance(entry,tuple) or entry[0] not in ("emission","speed")]
            effect.add("localPosition","0,0,0.138")
            effect.add("emission","0 0").add("emission","0.15 0.18").add("emission","1 1.35")
            effect.add("speed","0 0.25").add("speed","1 0.85")
    for label, coords in NODES.get(p.id, {}).items():
        cfg.add("node_stack_" + label, ", ".join(map(str, coords)))
    wing_kind={RIGHT_WING:WING,RIGHT_MAINPLANE:BIGWING,RIGHT_FIN:FIN}.get(p.id,p.id)
    if wing_kind in (WING, BIGWING, FIN):
        cfg.set("category", "Aero")
        cfg.set("dragModelType", "none")
        cfg.entries = [e for e in cfg.entries if not isinstance(e, tuple) or e[0] not in ("node_stack_top", "node_stack_bottom")]
        span = {WING: 3.4, BIGWING: 8.3, FIN: 1.52}[wing_kind]
        side = 1 if p.id in (RIGHT_WING, RIGHT_MAINPLANE, RIGHT_FIN) else -1
        for key in ("CoMOffset", "CoLOffset", "CoPOffset"):
            if wing_kind == WING:
                # KSP applies both delta-panel lift and its trailing elevon's force at this point.
                cfg.add(key, f"{side * 1.237:g}, {-0.90 if key == 'CoLOffset' else -0.604}, 0")
            elif wing_kind == BIGWING and key == "CoLOffset":
                cfg.add(key, f"{side * span * .42:g}, -0.53, 0")
            else:
                cfg.add(key, f"{side * span * .42:g}, {-span * .12:g}, 0")
        # Preserve each complete wing's lift. Only the outboard panel supplies differential roll.
        # KSP otherwise rolls a loaded delta through half a revolution on a short stick input.
        controls=module("ModuleControlSurface", transformName="elevon", useInternalDragModel="True",
                        deflectionLiftCoeff={WING: 2.45, BIGWING: 7.4, FIN: .575}[wing_kind],
                        ctrlSurfaceArea={WING: .55, BIGWING: .25, FIN: .40}[wing_kind],
                        ctrlSurfaceRange={WING: 24, BIGWING: 18, FIN: 24}[wing_kind],
                        actuatorSpeed=38, dragCoeff=.45, ignoreRoll="True")
        if wing_kind == FIN:
            controls.add("ignorePitch","True")
        else:
            controls.add("ignoreYaw","True")
            if wing_kind == BIGWING:
                controls.add("ignorePitch","True")
        if wing_kind != FIN:
            aileron=module("ModuleControlSurface", transformName="aileron", useInternalDragModel="True",
                           deflectionLiftCoeff=1.15 if wing_kind == WING else 2.8,
                           ctrlSurfaceArea=.48, ctrlSurfaceRange=14, actuatorSpeed=30, dragCoeff=.45,
                           ignorePitch="True",ignoreYaw="True")
            cfg.child(aileron)
        cfg.child(controls)
    if p.id in (HAB, DESCENT, PLANE):
        cfg.child(module("ModuleSAS", SASServiceLevel=3))
    if p.id==PLANE:
        for name in ("intakePort","intakeStarboard"):
            intake=module("ModuleResourceIntake",resourceName="IntakeAir",checkForOxygen="True",area=.015,
                          intakeSpeed=20,intakeTransformName=name)
            intake.child(Node("machCurve").add("key","0 .85 0 0").add("key","1 1.0 0 0").add("key","3 1.35 0 0").add("key","5 .7 0 0"))
            cfg.child(intake)
        cfg.child(resource("IntakeAir",3))
        index=len(cfg.children("MODULE"))
        cfg.child(module("ModuleAnimateGeneric",animationName="bayDoors",startEventGUIName="Open cargo bay",
                         endEventGUIName="Close cargo bay",actionGUIName="Toggle cargo bay",allowDeployLimit="False"))
        cfg.child(module("ModuleCargoBay",DeployModuleIndex=index,closedPosition=0,lookupRadius=1.85,
                         lookupCenter="0,-0.8,0",nodeInnerForeID="cargo",partTypeName="Cargo bay"))
        # The broad, tiled centerbody shares the landing lift with the two delta panels.
        # The cockpit and forward tank balance the heavier, aft nuclear-thermal drive.
        cfg.add("CoMOffset", "0,0.38,0")
        cfg.add("CoLOffset", "0,2.0,0")
        cfg.child(module("ModuleLiftingSurface", deflectionLiftCoeff=3.6, useInternalDragModel="False"))
    if p.id==RAIL:
        cfg.set("category","Coupling")
        # Keep a depot's deliverable propellant aboard it during the orbiter's engine burns.
        cfg.add("fuelCrossFeed", "False")
        cfg.child(module("ModuleDecouple",explosiveNodeID="top",ejectionForce=.40,stagingEnabled="False"))
        cfg.child(module("FAMBayRelease"))
    if p.id in (RELAY,DEPOT,STATION):
        cfg.set("category","Pods")
        cfg.set("vesselType","Probe") if cfg.values("vesselType") else cfg.add("vesselType","Probe")
        computer=module("ModuleCommand",minimumCrew=0)
        if p.id==RELAY:
            computer.add("hasHibernation","True").add("hibernationMultiplier",.004)
        cfg.child(computer.child(Node("RESOURCE",name="ElectricCharge",rate=.012)))
        cfg.child(module("ModuleSAS",SASServiceLevel=1)).child(module("ModuleReactionWheel",PitchTorque=.09,YawTorque=.09,RollTorque=.09))
        cfg.child(module("ModuleDataTransmitter",antennaType="RELAY",antennaPower=5000000,packetInterval=.6,
                         packetSize=2,packetResourceCost=8,requiredResource="ElectricCharge"))
        cfg.child(resource("ElectricCharge",150))
    if p.id in (DEPOT,STATION):
        cfg.add("fuelCrossFeed","True")
        for label,transform in (("top","dockingNode"),("bottom","lowerDock"),("fore","foreDock"),("aft","aftDock")):
            if label in ("top","bottom") or p.id==STATION:
                cfg.child(module("ModuleDockingNode",referenceAttachNode=label,nodeTransformName=transform,
                                 nodeType="size1",stagingEnabled="False"))
    if p.id==BOOM: cfg.set("category","Robotics")
    if p.id == HAB:
        cfg.children("MODULE")[0].set("minimumCrew", 0)
        cfg.child(docking("side")).child(module("FAMAnnexPower"))
        cfg.set("vesselType", "Base")
    if p.id in (ADAPTER, ORBITAL):
        cfg.child(docking("top"))
    if p.id in (RELEASE, ADAPTER):
        cfg.set("category", "Coupling")
        separator=module("ModuleDecouple", explosiveNodeID="top" if p.id == RELEASE else "bottom",
                         ejectionForce=2300 if p.id == RELEASE else 3)
        if p.id == RELEASE:
            # The stock separator delivers one physics-step impulse, shared by two 16–22 t aircraft.
            separator.add("automaticDir","False").add("explosiveDir","0,-0.96,-0.28")
        cfg.add("fuelCrossFeed", "False").child(separator)
    if p.id == CARRIER:
        cfg.set("category", "Pods")
        cfg.add("CoLOffset", "0,-8.4,-2.7")
        # Bind the vertical fin's stationary aerodynamic frame before the stock rudder starts.
        cfg.child(module("FAMCarrierReference"))
        cfg.child(module("ModuleControlSurface",transformName="carrierRudder",useInternalDragModel="True",
                         deflectionLiftCoeff=1.8,ctrlSurfaceArea=.60,ctrlSurfaceRange=22,actuatorSpeed=30,
                         ignorePitch="True",ignoreRoll="True"))
        cfg.child(module("ModuleControlSurface", transformName="carrierElevator", useInternalDragModel="True",
                         deflectionLiftCoeff=4.5, ctrlSurfaceArea=.65, ctrlSurfaceRange=28, actuatorSpeed=55,
                         ignoreYaw="True", ignoreRoll="True", dragCoeff=.45))
        cfg.child(module("ModuleCommand", minimumCrew=0)).child(module("ModuleSAS", SASServiceLevel=3))
        cfg.child(module("ModuleReactionWheel", PitchTorque=12, YawTorque=9, RollTorque=10))
        cfg.child(module("ModuleDataTransmitter", antennaType="INTERNAL", antennaPower=5000,
                         packetInterval=1, packetSize=2, packetResourceCost=4, requiredResource="ElectricCharge"))
        cfg.child(resource("ElectricCharge", 330)).child(resource("LiquidFuel", 670))
    if p.id in (DESCENT, PLANE):
        cfg.add("skinMaxTemp", 3200).add("emissiveConstant", .9).add("skinInternalConductionMult", .13)
        cfg.set("crashTolerance", 40)
        if p.id == DESCENT:
            cfg.child(resource("Ablator", 150)).add("CoMOffset", "0,-0.25,0").add("CoPOffset", "0,0.35,0")
            cfg.child(module("ModuleAblator", ablativeResource="Ablator", lossExp=-7500, lossConst=.1,
                             pyrolysisLossFactor=6000, reentryConductivity=.01, ablationTempThresh=500))
    if p.id == FAIRING:
        shell = next(m for m in cfg.children("MODULE") if m.values("name") == ["ModuleProceduralFairing"])
        shell.set("pivot", "0,0.225,0")
        shell.set("baseRadius", 2.5)
    # In the launch trim both tanks have their lighter volume forward and mass aft.
    # These are KSP local Y offsets in metres, measured on the loaded stock flight.
    ocean_trim = {
        BOOST: (.4865, 3.73, -3.17), BOOST_ENGINE: (.12, 0, -.8), BALLAST: (.35, 0, 0),
        UPPER: (2.1, 3.65, -1.70), UPPER_ENGINE: (.5, 0, 0),
    }
    if p.id in ocean_trim:
        buoyancy, buoyancy_y, mass_y = ocean_trim[p.id]
        cfg.add("buoyancy", buoyancy)
        if buoyancy_y:
            cfg.add("CenterOfBuoyancy", f"0, {buoyancy_y:g}, 0")
        if mass_y:
            cfg.add("CoMOffset", f"0, {mass_y:g}, 0")
    if p.id == BALLAST:
        cfg.set("category", "Structural")
    if p.id in ENGINE_VISUALS:
        stock_engine_models(cfg,p.id)
        gimbal_range = 4 if p.id == UPPER_ENGINE else 5
        cfg.child(module("ModuleGimbal", gimbalTransformName="famGimbal", gimbalRange=gimbal_range))
        if p.id==DRIVE:
            cfg.child(module("ModuleGimbal",gimbalTransformName="obj_gimbal",gimbalRange=5))
            for pivot in ("famJetGimbal","Gimbal"):
                cfg.child(module("ModuleGimbal",gimbalTransformName=pivot,gimbalRange=8))
        elif p.id in (BOOST_ENGINE,DECK,SERVICE):
            cfg.child(module("ModuleGimbal",gimbalTransformName="gimbal",gimbalRange=5))
        elif p.id == UPPER_ENGINE:
            cfg.child(module("ModuleGimbal", gimbalTransformName="Nozzle", gimbalRange=gimbal_range))
    if p.id == UPPER_ENGINE:
        from hardware import keep_out_of_staging
        cfg.child(keep_out_of_staging(module("ModuleJettison", jettisonName="interstage", bottomNodeName="bottom",
                                             isFairing="True", checkBottomNode="True", jettisonedObjectMass=.04,
                                             jettisonForce=4, jettisonDirection="0 0 1")))
        cfg.child(module("FAMStagePolicy", jettisonWithLowerStage="True"))
    if p.id == HAB:
        BOARDING[p.id].install(cfg)
    if p.id == DECK:
        cfg.child(module("FAMAnnexEngineMounts"))
    return fit_part(cfg,p.id) if not authoring and p.id in AIRFRAMES|{RIGHT_FIN} else cfg


def write_research():
    patch = Node("@TechTree:AFTER[FAMSeasons]")
    for index, (ident, title, cost, parent, icon) in enumerate(TECH):
        rd = Node("RDNode", id=ident, title=title, description=title + " for the second Jamestown expedition.",
                  cost=cost, hideEmpty="False", nodeName="node_" + ident, anyToUnlock="False", icon=icon,
                  pos=f"{-605 + 195 * index},1800,0", scale=.6)
        patch.child(rd.child(Node("Parent", parentID=parent, lineFrom="RIGHT", lineTo="LEFT")))
    patch.write(SEASON / "Research/TechTree.cfg")
