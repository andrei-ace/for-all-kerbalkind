"""Editable Sea Dragon Heavy, Jamestown rooms and the two independent surface vehicles."""

import argparse
from itertools import product as corners
from math import atan2, cos, pi, sin, sqrt
from pathlib import Path

from attachments import local_direction, minus, world_point
from build_review import STOCK_ENGINE
from config import Node, read_node
from craft import Craft, Piece
import expansion_parts as ex
from parts import ROOT
from season2_fleet import Assembly, IDENTITY, load_configs, product, rotation
import season2_hardware as hw


PORT = "dockingPort2"
JR = "dockingPort3"
BANK = "batteryBankLarge"
ADAPTER = "largeAdapter2"
WHEEL = "roverWheel1"
COUPLER = "radialDecoupler"
SOLAR = "solarPanels5"
HEAVY_PROFILE = ((0,3.10),(.50,3.68),(.82,3.85),(5.00,3.85),(5.55,3.73),(6.76,2.96),(8.05,.20))
ROOM_NAMES = {
    ex.JUNCTION: "Utility Junction", ex.CROWN: "Solar Crown", ex.PASSAGE: "Transfer Passage",
    ex.COLLAR: "Transfer Collar", ex.ELBOW: "Rear Passage", ex.LAB: "Research Laboratory",
}
STOCK_PATHS = {WHEEL: "Wheel/roverWheelM1/roverWheelM1.cfg",
               COUPLER: "Utility/decouplerRadialTT-38K/decouplerRadialTT-38K.cfg",
               JR: "Utility/dockingPortJr/dockingPortJr.cfg",
               BANK: "Electrical/z-4kBattery/z-4kBattery.cfg", ADAPTER: "Utility/rockomaxAdapters/largeAdapterShort.cfg"}


def expansion_configs(game,root=ROOT):
    configs = load_configs(game,root)
    for kind, relative in STOCK_PATHS.items():
        config = read_node(game / "GameData/Squad/Parts" / relative).children("PART")[0]
        assert config.values("name") == [kind]
        configs[kind] = config
    return configs


def upright_to(axis):
    """Shortest rotation from a stock Clamp-O-Tron's +Y capture axis to the given direction."""
    x,y,z = axis
    if y < -.99999:
        return (1,0,0,0)
    length = sqrt(2*(1+y))
    return (z/length,0,-x/length,length/2)


def surface_at(ship,parent,kind,origin,attitude=IDENTITY,settings=()):
    host = ship.pieces[parent]
    piece = Piece(kind,-1,parent,world_point(host.position,host.rotation,origin),
                  product(host.rotation,attitude),True,settings=settings,rigid_attachment=True)
    ship.pieces.append(piece)
    return len(ship.pieces)-1


class ExpansionCraft(Assembly):
    def fairing(self):
        return None, HEAVY_PROFILE

    def render(self, configs=None, sizing=None):
        # A horizontal wheeled chassis is already in hangar axes: +Y is the ground normal.
        return Craft.render(self,configs or self.configs,sizing)

    def editor_bounds(self, sizing):
        # Ground and cap heights of the reviewed rooms. Stock fittings and the heavy shroud
        # contribute their own extents, including on the asymmetric rolling works assembly.
        room_bounds = {
            ex.HALL: (-3.26,3.26,-4.62,2.9,.04,3.72),
            ex.FRAME: (-2.99,2.99,-1.81,1.81,0,1.23),
            ex.JUNCTION: (-2.05,2.05,-2.05,2.05,0,3.02),
            ex.CROWN: (-1.25,1.25,-1.25,1.25,3.05,6.53),
            ex.PASSAGE: (-2.30,2.30,-.91,.86,0,2.71),
            ex.COLLAR: (-.94,.94,-.86,.86,0,2.77),
            ex.ELBOW: (-2.18,.69,0,3.49,0,2.54),
            ex.LAB: (-2.26,2.26,-1.87,1.87,0,3.43),
            ex.MOVER: (-.76,.76,-1.68,1.68,.37,.84),
            ex.HOIST: (-1.95,1.95,-5.18,1.58,.46,5.08),
            ex.RACK: (-1.15,1.15,1.62,3.98,.33,.51),
            ex.TRACTION: (-.66,.66,1.65,3.23,.38,.77),
        }
        points = []
        for piece in sizing:
            if piece.kind in room_bounds:
                x0,x1,z0,z1,a,b = room_bounds[piece.kind]
                y0,y1 = a-ex.ORIGIN_Z[piece.kind], b-ex.ORIGIN_Z[piece.kind]
            elif piece.kind == ex.CRADLE:
                x0,z0,x1,z1,y0,y1 = -3.85,-3.85,3.85,3.85,-.45,8.05
            elif piece.kind in hw.CATALOG:
                spec = hw.CATALOG[piece.kind]
                x1=z1=max(spec.radius,spec.top_radius)
                x0=z0=-x1
                y0,y1=-spec.height/2,spec.height/2
            else:
                radius,y0,y1={PORT:(.64,0,.283),JR:(.316,0,ex.JR_DEPTH),STOCK_ENGINE:(.24,-.35,0),
                              BANK:(1.25,-.142,.11),ADAPTER:(1.25,-.1892163,.1892163),
                              WHEEL:(.55,-.37,.60),SOLAR:(.29,-.25,.25),
                              COUPLER:(.24,-.57,.57)}[piece.kind]
                x0=z0=-radius
                x1=z1=radius
            points.extend(world_point(piece.position,piece.rotation,p)
                          for p in corners((x0,x1),(y0,y1),(z0,z1)))
        return min(p[1] for p in points),tuple(max(p[i] for p in points)-min(p[i] for p in points)
                                             for i in range(3))


def room_ports(ship, host, skip=None):
    kind = ship.pieces[host].kind
    ports = {}
    for name,(_,normal) in ex.PORTS[kind].items():
        if name != skip:
            attitude = product(ship.pieces[host].rotation,upright_to(ex.direction(normal)))
            ports[name] = ship.join(host,name,PORT,"bottom",rot=attitude)
    return ports


def connect_room(ship, old_port, kind, incoming, turn=IDENTITY):
    """Join the two native capture faces, leaving the full correct stock port pair in the editor tree."""
    normal = ex.PORTS[kind][incoming][1]
    new_port = ship.join(old_port,"top",PORT,"top",rot=product(turn,upright_to(ex.direction(normal))))
    room = ship.join(new_port,"bottom",kind,incoming,rot=turn)
    return room,room_ports(ship,room,skip=incoming)


def crown_cells(ship, crown):
    for origin,normal in ex.SOLAR_FITS:
        # The stock OX-STAT's panel is in XY and its exposed face is +Z.
        angle = atan2(normal[0],normal[1])
        surface_at(ship,crown,SOLAR,ex.local(ex.CROWN,origin),rotation((0,1,0),angle))


def bare_spark():
    return (Node("MODULE",name="ModuleEnginesFX",isEnabled="True",stagingEnabled="True",thrustPercentage=100),
            Node("MODULE",name="ModuleJettison",isEnabled="True",isJettisoned="True",stagingEnabled="False"),
            Node("MODULE",name="ModulePartVariants",isEnabled="True",selectedVariant="Bare"))


def fit_power_hall(ship, hall, *, travel=False):
    turn=ship.pieces[hall].rotation
    tray=ship.join(hall,"top",ADAPTER,"bottom",rot=turn)
    ship.join(tray,"top",BANK,"bottom",rot=turn)
    # The 0.168 m LR-2 foot fits within a complete rear cladding facet, below its window.
    facet = (2*pi/24-.015)/4
    bearing = pi/2 + facet/2
    radius = 2.85*cos(facet/2)
    normal = cos(bearing),0,sin(bearing)
    foot = radius*normal[0],2.01-ex.ORIGIN_Z[ex.HALL],radius*normal[2]
    head_origin = tuple(p+.0475*n for p,n in zip(foot,normal))
    surface_at(ship,hall,hw.RADAR,head_origin,upright_to(normal))
    frame = ship.join(hall,"bottom",ex.FRAME,"top",rot=turn)
    pickup = room_ports(ship,frame)["pickup"]
    for i in range(4):
        spark = ship.join(frame,"spark"+str(i),STOCK_ENGINE,"top",0 if travel else -1,rot=turn)
        ship.pieces[spark].settings = bare_spark()
    return pickup


def power_hall(configs, carrier=None):
    title = {"ocean":"Sea Dragon Heavy","orbit":"Power Hall Delivery"}.get(carrier,"Jamestown Power Hall")
    ship = ExpansionCraft(title,"Four independent Spark descent engines carry the two-port hall to Jamestown.",
                          ex.HALL,configs,kind="Lander")
    room_ports(ship,0)
    pickup=fit_power_hall(ship,0,travel=True)
    if carrier:
        cradle = ship.join(pickup,"top",ex.CRADLE,"top",1)
        tank = ship.join(cradle,"bottom",hw.UPPER,"top")
        motor = ship.join(tank,"bottom",hw.UPPER_ENGINE,"top",2)
        if carrier == "orbit":
            # The flown polar capture retained 3.105 t. A 15 km approach leaves 3.000 t.
            ship.pieces[tank].propellant_fraction=.12
        else:
            ring = ship.join(motor,"bottom",hw.RING,"top",2)
            booster = ship.join(ring,"bottom",hw.BOOST,"top")
            collar = ship.join(booster,"bottom",hw.BALLAST,"top")
            ship.join(collar,"bottom",hw.BOOST_ENGINE,"top",3)
    return ship


def commissioned_outpost(configs, historic):
    """Assemble the seven pressure berths using the flown modules and stock interfaces."""
    ship=ExpansionCraft(historic.title,historic.description,"famJamestown",configs,kind="Base")
    ship.title=historic.title
    ship.pieces=historic.pieces
    turn=rotation((0,1,0),pi)
    berths=[]

    def berth(port, kind, incoming):
        room, ports=connect_room(ship,port,kind,incoming,turn)
        berths.append((port,ship.pieces[room].parent,room))
        if kind in ex.HANDLING_SEATS:
            ship.join(room,"handling",JR,"bottom",rot=turn)
        return room,ports

    original=ship.pieces[ship.pieces[0].connections["west"]].connections["top"]
    _, passage=berth(original,ex.PASSAGE,"west")
    _, junction=berth(passage["east"],ex.JUNCTION,"west")
    crown,_=berth(junction["zenith"],ex.CROWN,"nadir")
    crown_cells(ship,crown)
    _, elbow=berth(junction["north"],ex.ELBOW,"south")
    berth(elbow["west"],ex.LAB,"east")
    _, collar=berth(junction["east"],ex.COLLAR,"west")
    hall,_=berth(collar["east"],ex.HALL,"west")
    fit_power_hall(ship,hall)
    ship.sizing=ship.pieces
    return ship,tuple(berths)


def wheel_state(angle=25):
    return (Node("MODULE",name="ModuleWheelSteering",isEnabled="True",steeringEnabled="True",angleTweakable=angle),
            Node("MODULE",name="ModuleWheelBrakes",isEnabled="True",brakeTweakable=85).child(
                Node("ACTIONS").child(Node("BrakeAction",actionGroup="Brakes"))))


def transporter(configs):
    ship = ExpansionCraft("Surface Transporter","Drive under the frame. Raise the lift to capture the hall, then lift its feet clear.",
                          ex.MOVER,configs,kind="Rover",editor="SPH")
    dock = room_ports(ship,0)["top"]
    ship.pieces[dock].rigid_attachment=False
    ship.pieces[0].settings=(Node("MODULE",name="ModuleCommand",isEnabled="True",activeControlPointName="forward"),
                             Node("MODULE",name="ModuleRoboticServoPiston",isEnabled="True",
                                   targetExtension=0,servoIsLocked="False",traverseVelocity=.08),)
    # These stock sliders kept all four frame feet clear on the loaded Mun pull.
    suspension = Node("MODULE",name="ModuleWheelSuspension",isEnabled="True",
                      autoSpringDamper="False",springTweakable=1.65,damperTweakable=1.2)
    drive = Node("MODULE", name="ModuleWheelMotor", isEnabled="True", autoTorque="False", driveLimiter=55)
    for side in (-1,1):
        for y in ex.WHEEL_Y:
            position = ex.local(ex.MOVER,(side*1.015,y,ex.WHEEL_ORIGIN_Z))
            attitude = rotation((0,1,0),pi) if side>0 else IDENTITY
            settings = wheel_state(angle=18) + (suspension, drive)
            surface_at(ship,0,WHEEL,position,attitude,settings)
    # Keep KSP's fixed-panel animation and sunlight lookup on the OX-STAT itself.
    cell_attitude = product(rotation((0,1,0),pi/2),rotation((1,0,0),-pi/2))
    surface_at(ship,0,SOLAR,ex.local(ex.MOVER,ex.MOVER_SOLAR),cell_attitude)
    return ship


def build_bogies(ship,room,radius,bracket_height,angle):
    """Removable stock wheel pairs support the works while its permanent leveling shoes are clear."""
    parent = ship.pieces[room]
    detach = Node("MODULE",name="ModuleAnchoredDecoupler",stagingEnabled="False",ejectionForcePercent=0).child(
        Node("ACTIONS").child(Node("DecoupleAction",actionGroup="Custom08")))
    for side in (-1,1):
        turn = rotation((0,1,0),side*pi/2)
        tilt = rotation((1,0,0),angle)
        plate_turn = product(turn,tilt)
        # TT-38's +X node bears against the pressure shell. Its opposite face is 0.227 m away.
        plate_center = ex.local(parent.kind,(0,side*(radius+.01),bracket_height))
        plate = surface_at(ship,room,COUPLER,plate_center,plate_turn,(detach,))
        pin = .3093255*1.25
        wheel_center = ex.local(parent.kind,(0,side*(radius+.01+.227+pin),ex.WHEEL_ORIGIN_Z-.11))
        wheel_origin = local_direction(plate_turn,minus(wheel_center,plate_center))
        surface_at(ship,plate,WHEEL,wheel_origin,rotation((1,0,0),-angle),wheel_state())


def utility_works(configs):
    ship = ExpansionCraft("Jamestown Utility Works",
                          "Drive the long transfer passage to Jamestown's free side berth. The short collar receives the power hall.",
                          ex.JUNCTION,configs,kind="Base",editor="SPH")
    ship.pieces[0].settings=(Node("MODULE",name="ModuleCommand",activeControlPointName="west"),)
    ports = room_ports(ship,0)
    crown,_ = connect_room(ship,ports["zenith"],ex.CROWN,"nadir")
    crown_cells(ship,crown)
    connect_room(ship,ports["west"],ex.PASSAGE,"east")
    collar,_ = connect_room(ship,ports["east"],ex.COLLAR,"west")
    elbow,ends = connect_room(ship,ports["north"],ex.ELBOW,"south")
    lab,_ = connect_room(ship,ends["west"],ex.LAB,"east")
    build_bogies(ship,0,1.56,.84,pi/2)
    build_bogies(ship,lab,1.86,1.06,0)
    build_bogies(ship,collar,.47,.65,0)
    return ship


def expansion_launcher(configs):
    return power_hall(configs,"ocean")


def expansion_starters(configs):
    return power_hall(configs,"orbit"),utility_works(configs),transporter(configs)


def yard_piece(configs, kind):
    """One pressure module, its own working fittings, and its independent vertical lifting point."""
    if kind == ex.HALL:
        return power_hall(configs)
    ship = ExpansionCraft(ROOM_NAMES[kind],
                          "The upper Clamp-O-Tron Jr. takes the descent yoke or the yard crane hook. The larger ports serve the outpost.",
                          kind, configs, kind="Base")
    room_ports(ship,0)
    if kind == ex.CROWN:
        crown_cells(ship,0)
    ship.join(0,"handling",JR,"bottom")
    return ship


def yard_hoist(configs):
    ship = ExpansionCraft("Mobile Lifting Jib",
                          "Drive the transporter beneath the counterweight, raise its table to the hitch, then use the mast extension to lift freight.",
                          ex.HOIST,configs,kind="Rover",editor="SPH")
    room_ports(ship,0)
    ship.join(0,"handling",JR,"bottom")
    hook=ship.join(0,"hook",JR,"bottom",rot=upright_to((0,-1,0)))
    ship.pieces[hook].rigid_attachment=False
    ship.pieces[0].settings=(Node("MODULE", name="ModuleRoboticServoPiston", isEnabled="True",
                                  targetExtension=0,servoIsLocked="False",traverseVelocity=.075),)
    for seat in ex.HOIST_CELLS:
        normal=(cos(pi/6)*(1 if seat[0]>0 else -1),sin(pi/6),0)
        tilt=product(upright_to(normal),rotation((1,0,0),-pi/2))
        surface_at(ship,0,SOLAR,ex.local(ex.HOIST,seat),tilt)
    for side in (-1,1):
        attitude = rotation((0,1,0),pi) if side>0 else IDENTITY
        for y in ex.HOIST_AXLES:
            p=ex.local(ex.HOIST,(side*ex.HOIST_WHEEL_X,y,ex.WHEEL_ORIGIN_Z))
            passive = Node("MODULE",name="ModuleWheelMotor",isEnabled="True",motorEnabled="False")
            shocks = Node("MODULE",name="ModuleWheelSuspension",isEnabled="True",autoSpringDamper="False",
                          springTweakable=1.65,damperTweakable=1.2)
            surface_at(ship,0,WHEEL,p,attitude,wheel_state()+(passive,shocks))
    return ship


def yard_transporter(configs):
    # The tractor travels separately. Its real in-flight top port can couple either the jib or the heavy hall.
    ship = transporter(configs)
    ship.description = "Drive under the parked jib to move the separate rooms. Park the jib and drive the same tractor under the power hall."
    pack = ship.join(0, "rack", ex.TRACTION, "front")
    for seat in ex.TRACTION_SOLAR:
        side = 1 if seat[0] > 0 else -1
        tilt = product(rotation((0,0,1), -side*pi/2), rotation((1,0,0), -pi/2))
        surface_at(ship, pack, SOLAR, ex.local(ex.TRACTION, seat), tilt)
    return ship


def expansion_editor_fleet(configs):
    yield expansion_launcher(configs)
    yield power_hall(configs)
    yield utility_works(configs)
    yield yard_transporter(configs)
    yield yard_hoist(configs)
    for kind in ROOM_NAMES:
        yield yard_piece(configs,kind)


def write_fleet(game,root=ROOT):
    from yard_delivery import advance_launchers, write_delivery_parts
    write_delivery_parts(root)
    configs = expansion_configs(game,root)
    for ship in (*expansion_editor_fleet(configs), *advance_launchers(configs)):
        ship.render().write(root/"Ships"/ship.editor/(ship.title+".craft"))
    return configs


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root",type=Path,required=True)
    args = parser.parse_args()
    write_fleet(args.ksp_root.resolve())
