"""Build both editor craft and flight snapshots from the same modular Season 2 assemblies."""

from copy import copy
from dataclasses import replace
from math import pi, sin, cos
from shutil import copyfile

from attachments import add, minus, surface_pose, world_direction
from build_review import stock_configs
from config import Node, read_node
from craft import Craft, Piece
from parts import ROOT
import season2_hardware as hw
from aircraft_flight import dimensions as aircraft_dimensions
from aircraft_gear import MAIN as C5_MAIN, NOSE as C5_NOSE, ORBITER as PF_GEAR

IDENTITY = (0, 0, 0, 1)


def xyz(value):
    return tuple(float(a) for a in value.split(",")[:3])


def rotation(axis, angle):
    return tuple(v*sin(angle/2) for v in axis)+(cos(angle/2),)


def product(a, b):
    x,y,z,w=a
    X,Y,Z,W=b
    return (w*X+x*W+y*Z-z*Y, w*Y-x*Z+y*W+z*X, w*Z+x*Y-y*X+z*W, w*W-x*X-y*Y-z*Z)


SPH_ROTATION = rotation((1,0,0), pi/2)
GEAR_ROTATION = rotation((1,0,0), -pi/2)
MIRROR_WING = rotation((0,1,0), pi)
DORSAL_FIN = rotation((0,1,0), -pi/2)
CARRIER_INCIDENCE = rotation((1,0,0), -4*pi/180)
# Heights and extents in the editor, measured about the root reference plane.
FAIRING_PROFILE = [(0,2.5),(.34,2.5),(2.88,2.08),(3.54,.80),(3.83,.09)]


class Assembly(Craft):
    def __init__(self, title, desc, root, configs, *, kind="Ship", editor="VAB"):
        super().__init__("FAM S2 - "+title, desc, root, kind)
        self.configs = configs
        self.editor = editor
        self.sizing = self.pieces

    def join(self, parent, node, kind, face, stage=-1, rot=IDENTITY):
        base = self.pieces[parent]
        anchor = xyz(self.configs[base.kind].values("node_stack_"+node)[0])
        local = xyz(self.configs[kind].values("node_stack_"+face)[0])
        pos = minus(add(base.position, world_direction(base.rotation, anchor)), world_direction(rot, local))
        index = len(self.pieces)
        base.connections[node] = index
        self.pieces.append(Piece(kind,stage,parent,pos,rot,connections={face:parent},rigid_attachment=True))
        return index

    def mount(self,parent,kind,contact,rot=IDENTITY,stage=-1,settings=()):
        pin = xyz(self.configs[kind].values("node_attach")[0])
        self.pieces.append(Piece(kind,stage,parent,minus(contact,world_direction(rot,pin)),rot,True,
                                 settings=settings,rigid_attachment=True))
        return len(self.pieces)-1

    def chutes(self, model=None):
        cabin=self.pieces[0].kind
        for a in (-pi/4,3*pi/4):
            pos,rot=surface_pose(cabin,"parachuteRadial",-.04 if model else -.09,a,model)
            self.pieces.append(Piece("parachuteRadial",0,0,pos,rot,True))

    def fairing(self):
        return None, FAIRING_PROFILE

    def editor_bounds(self, sizing):
        if self.editor == "SPH":
            carrier = any(p.kind == hw.CARRIER for p in self.pieces)
            mounted=carrier and self.pieces[0].kind==hw.PLANE
            box=aircraft_dimensions()["editorBounds"]["mounted" if mounted else "carrier" if carrier else "orbiter"]
            return box["floor"],tuple(box["size"])
        stations = [(p.position[1], hw.CATALOG[p.kind].height) for p in self.pieces if p.kind in hw.CATALOG]
        # Account for the released Apollo service engine below the adapter.
        stations += [(p.position[1], abs(float(self.configs[p.kind].values("node_stack_top")[0].split(",")[1]) -
                                        float(self.configs[p.kind].values("node_stack_bottom")[0].split(",")[1])))
                     for p in self.pieces if p.kind not in hw.CATALOG and self.configs[p.kind].values("node_stack_top")
                     and self.configs[p.kind].values("node_stack_bottom")]
        floor,ceiling=min(z-h/2 for z,h in stations),max(z+h/2 for z,h in stations)
        for piece in self.pieces:
            if piece.kind == hw.FAIRING:
                ceiling = max(ceiling, piece.position[1] + hw.CATALOG[hw.FAIRING].height/2 + FAIRING_PROFILE[-1][0])
            if piece.kind == "miniLandingLeg":
                deployment = next(m for m in piece.settings if m.values("name") == ["ModuleWheelDeployment"])
                foot = -.895 if int(deployment.values("position")[0]) else -.281
                floor = min(floor, piece.position[1] + foot)
        width = {hw.HAB: (5.9 if any(p.kind==hw.BOOST for p in self.pieces) else 4.26),
                 hw.DESCENT:4.90, "famApolloCM":2.7}.get(self.pieces[0].kind, 3)
        return floor,(width,ceiling-floor,width)

    def render(self, configs=None, sizing=None):
        if self.editor == "VAB":
            return super().render(configs or self.configs, sizing)
        # KSP serializes SPH craft in hangar coordinates and flight parts in vessel-local coordinates.
        in_hangar = copy(self)
        in_hangar.pieces = [replace(p,position=world_direction(SPH_ROTATION,p.position),
                                    rotation=product(SPH_ROTATION,p.rotation)) for p in self.pieces]
        return Craft.render(in_hangar, configs or self.configs, in_hangar.pieces)


def load_configs(game, root=ROOT):
    configs=stock_configs(game)
    configs.update(hw.stock_configs(game))
    for season in ("Season1","Season2"):
        for path in (root/"GameData/FAMSeasons"/season/"Parts").glob("*.cfg"):
            part=read_node(path).children("PART")[0]
            configs[part.values("name")[0]]=part
    return configs


def annex(configs, packed=False):
    ship=Assembly("Sea Dragon Delivery" if packed else "Jamestown Annex",
                  "Ocean launch and direct polar delivery of the independent Jamestown power annex." if packed else
                  "Two-berth repair shelter with four stock retractable landing struts.",hw.HAB,configs,kind="Lander")
    deck=ship.join(0,"bottom",hw.DECK,"top",0)
    if packed:
        top=ship.join(deck,"bottom",hw.FAIRING,"top",1)
        for kind,stage in ((hw.UPPER,-1),(hw.UPPER_ENGINE,2),(hw.RING,2),(hw.BOOST,-1),
                           (hw.BALLAST,-1),(hw.BOOST_ENGINE,3)):
            top=ship.join(top,"bottom",kind,"top",stage)
    landing_struts(ship, configs, deck, 1.348, .20, not packed)
    mount_radar(ship, configs, 0, 1.25*cos(pi/12), -.22)
    for side in (-1,1):
        for row in (-.255,.255):
            mount_array(ship,0,(side*.45,.913,row))
    return ship


def mount_array(ship, parent, offset, orientation=GEAR_ROTATION, kind="solarPanels5", settings=()):
    host = ship.pieces[parent]
    ship.pieces.append(Piece(kind,-1,parent,add(host.position,world_direction(host.rotation,offset)),
                             product(host.rotation,orientation),True,settings=settings,rigid_attachment=True))


def mount_radar(craft, configs, parent, radius, height):
    # Seat the head on the rear (+Z) facet, clear of the hatch, dock and leg brackets.
    turn = rotation((1,0,0), pi/2)
    contact = add(craft.pieces[parent].position, (0,height,radius))
    pin = xyz(configs[hw.RADAR].values("node_attach")[0])
    craft.pieces.append(Piece(hw.RADAR,-1,parent,minus(contact,world_direction(turn,pin)),turn,True))


def landing_struts(craft, configs, parent, radius, height, deployed):
    kind = "miniLandingLeg"
    pin = xyz(configs[kind].values("node_attach")[0])
    settings = []
    for prefab in configs[kind].children("MODULE"):
        name = prefab.values("name")[0]
        saved = Node("MODULE", name=name, isEnabled="True")
        if name == "ModuleWheelDeployment":
            saved.add("stateString", "Deployed" if deployed else "Retracted").add("position", int(deployed))
            saved.child(Node("ACTIONS").child(Node("ActionToggle", actionGroup="Gear")))
        settings.append(saved)
    for spoke in range(4):
        azimuth = spoke*pi/2
        contact = add(craft.pieces[parent].position, (radius*cos(azimuth), height, radius*sin(azimuth)))
        orientation = rotation((0,1,0), pi-azimuth)
        position = minus(contact, world_direction(orientation,pin))
        craft.pieces.append(Piece(kind,-1,parent,position,orientation,True,settings=tuple(settings),
                                  rigid_attachment=True))


def fit_rescue_lsam(craft, configs):
    craft.pieces[0].kind = hw.RESCUE_CAB
    frame = next(p for p in craft.pieces if p.kind == "famLSAMDriveFrame")
    frame.kind = hw.RESCUE_FRAME
    # Both stationary LT-05 brackets sit on the full-diameter sections of the four outer pods.
    pods = next(i for i,p in enumerate(craft.pieces) if p.kind == "famLSAMDriveTank")
    landing_struts(craft, configs, pods, 1.288, -.10, False)
    for side in (-1,1):
        mount_array(craft,0,(side*.94,.775,-.10))
    return craft


def gear(ship,parent,kind,body_offset,deployed):
    settings = []
    nose = body_offset[0] == 0
    for prefab in ship.configs[kind].children("MODULE"):
        name = prefab.values("name")[0]
        saved = Node("MODULE", name=name, isEnabled="True")
        if name == "ModuleWheelBase":
            saved.add("autoFriction", "False").add("frictionMultiplier", .35 if nose else 1.5)
        elif name == "ModuleWheelDeployment":
            # An empty FSM state overrides position=0 and deploys a stowed wheel in KSP 1.12.5.
            saved.add("stateString", "Deployed" if deployed else "Retracted").add("position", int(deployed))
            if kind in ("SmallGearBay", PF_GEAR):
                # The belly installation shares the closed cargo bay's stock shielding radius.
                saved.add("shieldedCanDeploy", "True")
            saved.child(Node("ACTIONS").child(Node("ActionToggle", actionGroup="Gear")))
        elif name == "ModuleWheelSteering":
            saved.add("steeringEnabled", "True" if nose else "False")
            if nose:
                saved.add("angleTweakable", 15)
        elif name == "ModuleWheelBrakes":
            saved.add("brakeTweakable", 0 if nose else 75)
            saved.child(Node("ACTIONS").child(Node("BrakeAction", actionGroup="Brakes")))
        settings.append(saved)
    host=ship.pieces[parent]
    ship.mount(parent,kind,add(host.position,world_direction(host.rotation,body_offset)),product(host.rotation,GEAR_ROTATION),settings=tuple(settings))


def pathfinder(configs, mounted=False, cargo=hw.RELAY, *, square_body=False):
    ship=Assembly("Pathfinder Air Launch" if mounted else "Pathfinder Orbiter",
                  "Take off from the KSC runway. Stage the dorsal pylon, then ignite Pathfinder once clear." if mounted else
                  "Three-seat orbiter with two air-breathing shoulder engines, a centerline NERVA, a payload bay and retractable gear.",
                  hw.PLANE,configs,kind="Plane",editor="SPH")
    drive=ship.join(0,"bottom",hw.DRIVE,"top",0)
    ship.pieces[drive].settings=(Node("MODULE",name="MultiModeEngine",runningPrimary="True",autoSwitch="False").child(
        Node("ACTIONS").child(Node("ModeAction",actionGroup="Custom02"))),)
    fit=None if square_body else aircraft_dimensions()
    for side,label in ((-1,"left"),(1,"right")):
        wing=ship.join(0,label,hw.WING if side<0 else hw.RIGHT_WING,"root")
        fin=hw.FIN if square_body or side<0 else hw.RIGHT_FIN
        tilt=(-90-side*16)*pi/180 if square_body else fit['wingtipRoll'][fin]
        ship.join(wing,"tip",fin,"root",rot=rotation((0,1,0),tilt))
        # Keep a positive nose load after the Mun round trip; the empty centre of mass is well aft.
        gear(ship,0,"SmallGearBay" if square_body else PF_GEAR,hw.pathfinder_gear_mount(side,True) if square_body else next(v for v in fit["orbiterGear"] if v[0]*side>.01),not mounted)
    # Each housing follows the belly of its own pressure shell.
    gear(ship,0,"SmallGearBay" if square_body else PF_GEAR,hw.pathfinder_gear_mount(0,True) if square_body else next(v for v in fit["orbiterGear"] if abs(v[0])<.01),not mounted)
    ship.pieces[0].settings+=(Node("MODULE",name="ModuleAnimateGeneric",animTime=0,animSwitch="True").child(
        Node("ACTIONS").child(Node("ToggleAction",actionGroup="Custom01"))),)
    if cargo!=hw.RELAY:
        ship.title="FAM S2 - Pathfinder "+("Fuel Depot" if cargo==hw.DEPOT else "Station Builder")
        ship.description="Carrier and orbiter with a refuellable orbital depot." if cargo==hw.DEPOT else "Carrier and orbiter with a four-port station junction."
    rail=ship.join(0,"cargo",hw.RAIL,"bottom",rot=GEAR_ROTATION)
    payload=ship.join(rail,"top",cargo,"bottom",rot=GEAR_ROTATION)
    if cargo==hw.RELAY:
        ship.pieces[payload].settings+=(Node("MODULE",name="ModuleCommand",hibernateOnWarp="True"),)
    ship.join(0,"dock","dockingPort2","bottom",rot=GEAR_ROTATION)
    shoulder=ship.join(0,"arm","rotoServo_00","bottom")
    for kind,rotation_ in (("hinge_01_s",MIRROR_WING),(hw.BOOM,IDENTITY),("hinge_01_s",IDENTITY),
                           (hw.BOOM,IDENTITY),("smallClaw",IDENTITY)):
        shoulder=ship.join(shoulder,"top",kind,"top" if kind=="smallClaw" else "bottom",rot=rotation_)
    for piece in ship.pieces:
        if piece.kind in ("hinge_01_s","rotoServo_00"):
            module="ModuleRoboticServoHinge" if piece.kind=="hinge_01_s" else "ModuleRoboticRotationServo"
            piece.settings=(Node("MODULE",name=module,isEnabled="True",targetAngle=0,traverseVelocity=9,servoIsLocked="False"),)
        if piece.kind in ("hinge_01_s","rotoServo_00","smallClaw",hw.BOOM):
            piece.rigid_attachment=False
    for side in (-1,1):
        if cargo == hw.RELAY:
            mount_array(ship,payload,(side*.424,-.052,0))
        else:
            lip=.401 if cargo==hw.DEPOT else .378
            facing=product(rotation((0,1,0),side*pi/2),rotation((0,0,1),pi/2))
            mount_array(ship,payload,(side*lip,0,0),facing)
    if mounted:
        carrier_rot=IDENTITY if square_body else rotation((1,0,0),6*pi/180)
        pylon=ship.join(0,"belly",hw.RELEASE,"top",1,product(carrier_rot,GEAR_ROTATION))
        carrier=ship.join(pylon,"bottom",hw.CARRIER,"saddle",rot=carrier_rot)
        for side,label in ((-1,"left"),(1,"right")):
            kind=hw.BIGWING if side<0 else hw.RIGHT_MAINPLANE
            wing_rot=product(carrier_rot,CARRIER_INCIDENCE)
            wing=ship.join(carrier,label,kind,"root",rot=wing_rot)
            wing_pos=ship.pieces[wing].position
            contacts=[(side*2.25,1.0,.11),(side*5.25,-.55,.11)] if square_body else [
                j["position"] for j in fit["carrierJets"] if j["wing"]==kind]
            for point in contacts:
                contact=add(wing_pos,world_direction(wing_rot,point))
                if fit:contact=add(contact,world_direction(carrier_rot,fit["jetAttach"]))
                ship.mount(wing,hw.CARRIER_JET,contact,carrier_rot,stage=2)
            if square_body:gear(ship,carrier,"GearSmall",hw.carrier_gear_mount(side),True)
        if square_body:gear(ship,carrier,"GearSmall",hw.carrier_gear_mount(0),True)
        else:
            for truck in fit["carrierGear"]:
                gear(ship,carrier,C5_NOSE if truck["group"]=="Nose" else C5_MAIN,truck["position"],True)
    return ship


def joint_flight(configs, soyuz):
    if soyuz:
        ship=Assembly("Soyuz", "Two cosmonauts return in the bell-shaped descent capsule.",hw.DESCENT,configs)
        ship.chutes(hw.ART/"parts"/(hw.DESCENT+".mu"))
        nose=ship.join(0,"top","Separator_1","bottom",1)
        ship.join(nose,"top",hw.ORBITAL,"bottom")
        aft=ship.join(0,"bottom","Separator_1","top",1)
        service=ship.join(aft,"bottom",hw.SERVICE,"top",2)
        # The SP-W's +X back plane sits 98 mm inboard of its stock origin.
        for side in (-1,1):
            orientation = MIRROR_WING if side > 0 else IDENTITY
            mount_array(ship,service,(side*1.043,.12,0),orientation,"solarPanels1")
    else:
        ship=Assembly("Apollo", "Joint flight with a nose-mounted docking and transfer tunnel.","famApolloCM",configs)
        ship.chutes()
        ship.join(0,"top",hw.ADAPTER,"bottom",1)
        aft=ship.join(0,"bottom","Separator_2","top",1)
        bus=ship.join(aft,"bottom","famApolloSMBus","top")
        ship.join(bus,"bottom","famApolloSMMotor","top",2)
    return ship


def fleet(configs):
    return [annex(configs,True),annex(configs),pathfinder(configs,True),pathfinder(configs),
            joint_flight(configs,False),joint_flight(configs,True),pathfinder(configs,True,hw.DEPOT),pathfinder(configs,True,hw.STATION)]


def released_carrier(configs):
    complete=pathfinder(configs,True)
    root=next(i for i,p in enumerate(complete.pieces) if p.kind==hw.CARRIER)
    pylon=complete.pieces[root].parent
    order=[root,pylon,*range(root+1,len(complete.pieces))]
    ids={old:new for new,old in enumerate(order)}
    carrier=Assembly("Pathfinder Carrier","Four-turbofan carrier with the dorsal cradle retained after release.",
                     hw.CARRIER,configs,kind="Plane",editor="SPH")
    carrier.pieces=[]
    origin=complete.pieces[root].position
    x,y,z,w=complete.pieces[root].rotation
    unmount=(-x,-y,-z,w)
    for old in order:
        part=complete.pieces[old]
        parent=None if old==root else 0 if old==pylon else ids[part.parent]
        stage=0 if part.kind==hw.CARRIER_JET else -1
        carrier.pieces.append(replace(part,parent=parent,stage=stage,position=world_direction(unmount,minus(part.position,origin)),rotation=product(unmount,part.rotation),
            connections={face:ids[child] for face,child in part.connections.items() if child in ids}))
    carrier.sizing=carrier.pieces
    return carrier


def editor_fleet(configs):
    from season2_scenarios import rescue_lsam
    bus=rescue_lsam(configs)
    bus.title="FAM S2 - Rescue LSAM"
    bus.description="Reusable Mun ferry with four retractable LT-05 legs, docking, refueling hose and a manual LR-2 landing radar."
    bus.editor="VAB"
    return [*fleet(configs),released_carrier(configs),bus]


def write_fleet(game):
    hw.carrier_turbofan().write(hw.SEASON/"Patches"/"CarrierTurbofan.cfg")
    parts=hw.SEASON/"Parts"
    parts.mkdir(parents=True,exist_ok=True)
    for p in hw.CATALOG.values():
        hw.part_definition(p).write(parts/(p.id+".cfg"))
        copyfile(hw.ART/"parts"/(p.id+".mu"),parts/(p.id+".mu"))
    copyfile(hw.ART/"parts/livery.png",parts/"livery.png")
    flight_gear = hw.stock_configs(game)
    for kind in (C5_MAIN,C5_NOSE,PF_GEAR):
        flight_gear[kind].write(parts/(kind+".cfg"))
        if kind!=PF_GEAR:copyfile(hw.ART/"parts"/(kind+".mu"),parts/(kind+".mu"))
    configs=load_configs(game)
    for ship in editor_fleet(configs):
        ship.render(configs).write(ROOT/"Ships"/ship.editor/(ship.title+".craft"))
    return configs
