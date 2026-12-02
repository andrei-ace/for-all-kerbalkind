"""Model the proposed Jamestown expansion for visual approval. Writes only the review directory.

    blender -b --python tools/blender_jamestown_expansion.py -- --ksp-root KSP --output REVIEW
"""
import argparse
import json
import math
import random
import sys
from pathlib import Path
from types import SimpleNamespace

import bpy
from mathutils import Quaternion, Vector
from mathutils.bvhtree import BVHTree

sys.path.insert(0, str(Path(__file__).resolve().parent))
from blender_season2 import assembly, load_mesh, stock_display, strip_nnn
from build_review import review_craft
from expansion_parts import MOVER_SOLAR
import expansion_parts as flight
from modular_models import DOCK_MODEL, PAD, SPARK, cargo_fairing
from parts import DOCK_DEPTH, HAB_PORT_X, REVIEW_DOCK_HEIGHT
from scenarios import habitat
from season2_fleet import FAIRING_PROFILE, load_configs

pi = math.pi
sin, cos = math.sin, math.cos
PORT_Z = REVIEW_DOCK_HEIGHT
HALL_RADIUS = 2.85
HALL_FACE = 3.25
NODE_RADIUS, NODE_FACE = 1.64, 2.04
LAB_RADIUS, LAB_FACE = 1.86, 2.26
LONG_HALF, SHORT_HALF = 2.30, 0.94
SEA_PROPOSAL = [(0, 3.10), (0.50, 3.68), (0.82, 3.85), (5.00, 3.85),
                (5.55, 3.73), (6.76, 2.96), (8.05, 0.20)]
PACK_RISE = 1.0
PICKUP = 0.96
MOVER_FACE = 0.75
PAD_STANDOFF = 0.052
# Keep the support radius around the Clamp-O-Tron while leaving the M1 suspension
# towers a straight drive-under lane. Coordinates are shared by both mating parts.
BEARING_X = 0.145
BEARING_Y = math.sqrt(.63**2 + .53**2 - BEARING_X**2)
BEARING_WIDTH = 0.200
TRANSPORT_LIFT = 0.16
OUTRIGGERS = tuple(math.radians(a) for a in (34, 146, 214, 326))
HALL_FOOT_RADIUS = 3.33
M1_SCALE = 1.25  # The stock legacy M1 has the default KSP rescale factor.
MOVER_SEAT_WIDTH = .020
WHEEL_MODEL = "Wheel/roverWheelM1/model.mu"
PV_MODEL = "Electrical/radialFlatSolarPanel/model.mu"
JR_MODEL = "Utility/dockingPortJr/dockingPortJr.mu"
BANK_MODEL = "Electrical/z-4kBattery/model.mu"
ADAPTER_MODEL = "Utility/rockomaxAdapters/Assets/brandAdapter02.mu"
MODULES = {}
MATERIALS = {}
GEOMETRY = {}
NATIVE = {}
CAPTURE_FRAME = {}
PORTS = {}
GAME = None


def linear(hexcolor):
    rgb = [int(hexcolor[i:i + 2], 16) / 255 for i in (0, 2, 4)]
    return tuple(c / 12.92 if c <= .04045 else ((c + .055) / 1.055) ** 2.4 for c in rgb)


def make_mat(name, color, metal, rough, emission=0):
    m = bpy.data.materials.new(name)
    m.diffuse_color = (*linear(color), 1)
    m.use_nodes = True
    b = m.node_tree.nodes.get("Principled BSDF")
    b.inputs["Base Color"].default_value = m.diffuse_color
    b.inputs["Metallic"].default_value = metal
    b.inputs["Roughness"].default_value = rough
    if emission:
        b.inputs["Emission"].default_value = m.diffuse_color
        b.inputs["Emission Strength"].default_value = emission
    return m


def finishes():
    for key, color, metal, rough in (
        ("Ceramic", "d7d2c1", .19, .56), ("Chalk", "eae6d8", .08, .68),
        ("Blanket", "acae9f", .27, .73), ("Quilt", "c0bbab", .32, .62),
        ("Pewter", "8f9591", .55, .40), ("Aluminium", "b6c0bd", .68, .31),
        ("Steel", "535f63", .65, .42), ("Graphite", "303938", .40, .65),
        ("Seal", "222829", .10, .81), ("Bronze", "9c601f", .45, .47),
        ("Ochre", "c58d39", .45, .34), ("Ivory", "f1e8cc", .16, .43),
        ("Glass", "233e4a", .35, .18),
        ("Stencils", "313a3a", .20, .58), ("Mineral", "554f49", .04, .85),
    ):
        MATERIALS[key] = make_mat(key, color, metal, rough)
    MATERIALS["Lamp"] = make_mat("Lamp", "ffdc9b", .08, .3, 1.1)
    for name in ("Ceramic","Blanket","Quilt","Pewter","Ochre","Graphite","Mineral"):
        finish_surface(MATERIALS[name], name in ("Quilt","Blanket"))


def finish_surface(material, quilted):
    nodes,links=material.node_tree.nodes,material.node_tree.links
    bs=nodes.get("Principled BSDF")
    pos=nodes.new("ShaderNodeNewGeometry").outputs["Position"]
    def math_node(op,a,b=None):
        n=nodes.new("ShaderNodeMath")
        n.operation=op
        for socket,value in zip(n.inputs,(a,b)):
            if value is None:
                continue
            if isinstance(value,(int,float)):
                socket.default_value=value
            else:
                links.new(value,socket)
        return n.outputs[0]
    noise=nodes.new("ShaderNodeTexNoise")
    noise.inputs['Scale'].default_value=38 if quilted else 65
    noise.inputs['Detail'].default_value=3
    links.new(pos,noise.inputs['Vector'])
    bump=nodes.new("ShaderNodeBump")
    bump.inputs['Strength'].default_value=.22 if quilted else .12
    bump.inputs['Distance'].default_value=.012
    links.new(noise.outputs['Fac'],bump.inputs['Height'])
    normal=bump.outputs['Normal']
    tint=noise.outputs['Fac']
    if quilted:
        axes=[]
        for direction in ((.86,.51,.73),(-.78,.52,.73)):
            v=nodes.new('ShaderNodeVectorMath')
            v.operation='DOT_PRODUCT'
            links.new(pos,v.inputs[0]); v.inputs[1].default_value=direction
            axes.append(math_node('ABSOLUTE',math_node('SINE',math_node('MULTIPLY',v.outputs['Value'],12.5))))
        pillow=math_node('MINIMUM',*axes)
        seam=nodes.new('ShaderNodeBump')
        seam.inputs['Strength'].default_value=.33
        seam.inputs['Distance'].default_value=.013
        links.new(pillow,seam.inputs['Height']); links.new(normal,seam.inputs['Normal'])
        normal=seam.outputs['Normal']
        tint=math_node('ADD',math_node('MULTIPLY',pillow,.76),math_node('MULTIPLY',tint,.24))
    links.new(normal,bs.inputs['Normal'])
    ramp=nodes.new("ShaderNodeValToRGB")
    col=material.diffuse_color[:3]
    ramp.color_ramp.elements[0].color=(*[x*(.58 if quilted else .86) for x in col],1)
    ramp.color_ramp.elements[1].color=(*[min(1,x*1.08) for x in col],1)
    links.new(tint,ramp.inputs['Fac']); links.new(ramp.outputs['Color'],bs.inputs['Base Color'])


def empty(name, collection, parent=None):
    obj = bpy.data.objects.new(name, None)
    collection.objects.link(obj)
    obj.parent = parent
    obj.empty_display_type = 'PLAIN_AXES'
    obj.empty_display_size = .20
    return obj


def module(key, name):
    col = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(col)
    root = empty(name, col)
    MODULES[key] = root
    return root


def new_obj(name, mesh, parent, material=None):
    obj = bpy.data.objects.new(name, mesh)
    parent.users_collection[0].objects.link(obj)
    obj.parent = parent
    if material:
        if not mesh.materials:
            mesh.materials.append(MATERIALS[material])
        obj.material_slots[0].link = 'OBJECT'
        obj.material_slots[0].material = MATERIALS[material]
    return obj


def mesh_data(key, verts, faces):
    if key not in GEOMETRY:
        m = bpy.data.meshes.new(str(key[0]))
        m.from_pydata(verts, [], faces)
        m.update()
        GEOMETRY[key] = m
    return GEOMETRY[key]


def box(parent, name, center, size, material, bevel=0):
    x, y, z = [v / 2 for v in size]
    key = ("Plate", tuple(round(v, 5) for v in size))
    if key not in GEOMETRY:
        verts = [(-x,-y,-z),(x,-y,-z),(x,y,-z),(-x,y,-z),(-x,-y,z),(x,-y,z),(x,y,z),(-x,y,z)]
        mesh_data(key, verts, [(3,2,1,0),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)])
    obj = new_obj(name, GEOMETRY[key], parent, material)
    obj.location = center
    if bevel:
        obj.data.use_auto_smooth = True
        mod = obj.modifiers.new("Pressed edges", 'BEVEL')
        mod.width, mod.segments = bevel, 2
        obj.modifiers.new("Face normals", 'WEIGHTED_NORMAL')
    return obj


def revolve(parent, name, profile, material, center=(0,0,0), sides=64, smooth=True):
    # Profile traces an enclosed section counterclockwise in radius/height space.
    key = ("Spun shell", tuple(profile), sides, smooth)
    if key not in GEOMETRY:
        verts = [(r*cos(2*pi*i/sides), r*sin(2*pi*i/sides), z)
                 for r,z in profile for i in range(sides)]
        faces = [(j*sides+i, j*sides+(i+1)%sides, (j+1)*sides+(i+1)%sides,(j+1)*sides+i)
                 for j in range(len(profile)-1) for i in range(sides)]
        closed = profile[0] == profile[-1]
        if not closed:
            faces.extend([tuple(reversed(range(sides))), tuple((len(profile)-1)*sides+i for i in range(sides))])
        m = mesh_data(key, verts, faces)
        if smooth:
            for poly in list(m.polygons)[:(len(profile)-1)*sides]:
                poly.use_smooth = True
    obj = new_obj(name, GEOMETRY[key], parent, material)
    obj.location = center
    return obj


def disk(parent, name, x, y, z, radius, height, material, sides=64):
    return revolve(parent,name,[(radius,-height/2),(radius,height/2)],material,(x,y,z),sides)


def rod(parent, name, start, end, radius, material, sides=12):
    delta = Vector(end)-Vector(start)
    obj = disk(parent,name,0,0,0,radius,1,material,sides)
    obj.location = (Vector(start)+Vector(end))/2
    obj.scale.z = delta.length
    obj.rotation_mode = 'QUATERNION'
    obj.rotation_quaternion = delta.to_track_quat('Z','Y')
    return obj


def line(parent, name, coords, radius, material):
    curve = bpy.data.curves.new(name, 'CURVE')
    curve.dimensions, curve.resolution_u, curve.bevel_depth = '3D', 1, radius
    curve.bevel_resolution = 2
    poly = curve.splines.new('POLY')
    poly.points.add(len(coords)-1)
    for point, co in zip(poly.points, coords):
        point.co = (*co, 1)
    return new_obj(name, curve, parent, material)


def radial(parent, name, radius, angle, z, width, depth, height, mat, bevel=0):
    obj = box(parent,name,(radius*cos(angle),radius*sin(angle),z),(width,depth,height),mat,bevel)
    obj.rotation_euler.z = angle-pi/2
    return obj


def sector(parent, name, r, angle, span, z0, z1, mat, div=4, inset=.035):
    key = ("Cladding",r,span,z0,z1,div,inset)
    if key not in GEOMETRY:
        verts = []
        for j in range(div+1):
            t = -span/2+span*j/div
            verts += [(s*cos(t),s*sin(t),z) for s,z in ((r-inset,z0),(r,z0),(r,z1),(r-inset,z1))]
        faces = [(4*i+k,4*(i+1)+k,4*(i+1)+(k+1)%4,4*i+(k+1)%4)
                 for i in range(div) for k in range(4)]
        faces += [(0,1,2,3),tuple(reversed(range(4*div,4*div+4)))]
        mesh_data(key,verts,faces)
    obj = new_obj(name,GEOMETRY[key],parent,mat)
    obj.rotation_euler.z = angle
    return obj


def child(parent, name, pos=(0,0,0)):
    obj = empty(name,parent.users_collection[0],parent)
    obj.location = pos
    return obj


def label(parent, text, pos, size, material="Stencils", rotation=(pi/2,0,0)):
    f = bpy.data.curves.new(text, 'FONT')
    f.body, f.size, f.align_x, f.align_y = text, size, 'CENTER', 'CENTER'
    f.space_character = 1.07
    obj = new_obj(text,f,parent,material)
    obj.location, obj.rotation_euler = pos, rotation
    return obj


def stock(parent, name, path, center=(0,0,0), axis=(0,0,1), scale=1, hidden=()):
    # Load a variant once, then instance its actual render meshes without changing their poses.
    key = (path, tuple(hidden))
    if key not in NATIVE:
        file = GAME/"GameData"/"Squad"/"Parts"/path
        root = load_mesh(file)
        stock_display(root,file,SimpleNamespace(kind="hardware",settings=[]))
        bpy.context.view_layer.update()
        inv = root.matrix_world.inverted()
        children = [root, *root.children_recursive]
        if path in (DOCK_MODEL, JR_MODEL):
            target = next(o for o in children if strip_nnn(o.name) == "dockingNode")
            CAPTURE_FRAME[path] = inv@target.matrix_world
        renderers = []
        for obj in children:
            if obj.type != 'MESH' or obj.hide_render:
                continue
            cursor = obj
            while cursor and strip_nnn(cursor.name) not in (*hidden,"Marker"):
                cursor = cursor.parent
            if cursor:
                continue
            part=strip_nnn(obj.name)
            renderers.append((part,obj.data,inv@obj.matrix_world))
        NATIVE[key] = renderers
        for obj in reversed(children):
            bpy.data.objects.remove(obj,do_unlink=True)
    base = child(parent,name,center)
    base.rotation_mode = 'QUATERNION'
    base.rotation_quaternion = Vector((0,0,1)).rotation_difference(Vector(axis))
    base.scale = (scale,)*3
    for part, mesh, local in NATIVE[key]:
        obj = new_obj(name+" / "+part,mesh,base)
        obj.matrix_basis = local
    return base


def port(parent, name, face, axis):
    axis, face = Vector(axis), Vector(face)
    base = stock(parent,"Clamp-O-Tron / "+name,DOCK_MODEL,face-axis*DOCK_DEPTH,axis)
    marker = child(base,"Stock capture plane / "+name)
    marker.matrix_basis = CAPTURE_FRAME[DOCK_MODEL]
    marker.empty_display_size = .08
    PORTS[parent.name,name] = (marker, face, axis)
    return base


def small_port(parent, name, seat, axis):
    base=stock(parent, "Clamp-O-Tron Jr. / "+name, JR_MODEL, seat, axis)
    marker=child(base,"Stock Jr. capture plane / "+name)
    marker.matrix_basis=CAPTURE_FRAME[JR_MODEL]
    return base


def handling_seat(root, kind, dz):
    x,y,z = flight.HANDLING_SEATS[kind]
    revolve(root,"Handling hardpoint",[(.345,z-dz),(.344,z-.051),(.31,z-.022),(.31,z)],
            "Pewter",(x,y,0),32)
    if kind != flight.HOIST:
        for side in (-1,1):
            for end in (-1,1):
                rod(root,"Handling gusset",(x+side*.13,y+end*.13,z-.042),
                    (x+side*.24,y+end*.24,z-dz+.015),.025,"Ochre",8)
    small_port(root,"Freight pickup",(x,y,z),(0,0,1))


def original():
    root = module("original","Jamestown I • Season 1 flight assembly")
    ship = review_craft(habitat())
    ship.configs = load_configs(GAME)
    entries = assembly(ship,GAME)
    for ref, part in entries:
        for obj in [part,*part.children_recursive]:
            for col in list(obj.users_collection):
                col.objects.unlink(obj)
            root.users_collection[0].objects.link(obj)
            if obj.type == "LIGHT":
                # Mu spot intensity is authored in Unity units. In this sunlit exposure the
                # existing walkway lamps are on, with a modest three-watt LED beam.
                obj.data.energy = 3.0
                obj.data.shadow_soft_size = .056
            if obj.animation_data:
                for track in obj.animation_data.nla_tracks:
                    if ref.name in ("solarPanels3","solarPanels4") or "stair" in track.name.lower():
                        for strip in track.strips:
                            strip.use_animated_time = True
                            strip.strip_time = strip.action_frame_end
        part.parent = root
    bpy.context.view_layer.update()
    pad_meshes = [o for ref,p in entries if ref.name==PAD for o in p.children_recursive
                  if o.type=='MESH' and not o.hide_render]
    floor = min((o.matrix_world@v.co).z for o in pad_meshes for v in o.data.vertices)
    root.location.z = -floor
    bpy.context.view_layer.update()
    faces = [o for ref,p in entries if ref.name=="dockingPort2" for o in p.children_recursive
             if strip_nnn(o.name)=="dockingNode"]
    east = max(faces,key=lambda o:o.matrix_world.translation.x)
    pos = east.matrix_world.translation
    if (pos-Vector((HAB_PORT_X,0,PORT_Z))).length>.005:
        raise ValueError(f"Original east port is at {pos[:]}")
    # Original hull colours are stored as indexed swatches, interpreted here as sRGB.
    for m in bpy.data.materials:
        if m.name.startswith("Review ") and not m.use_nodes:
            c = m.diffuse_color[:3]
            m.use_nodes = True
            b = m.node_tree.nodes.get("Principled BSDF")
            b.inputs["Base Color"].default_value = (*[v/12.92 if v<.04045 else ((v+.055)/1.055)**2.4 for v in c],1)
            b.inputs["Metallic"].default_value = .24
            b.inputs["Roughness"].default_value = .55
    return root


def feet(parent, radius, cap_z, azimuths, size=.17):
    for a in azimuths:
        x,y = radius*cos(a),radius*sin(a)
        revolve(parent,"Leveling shoe",[(size*.88,0),(size,.04),(size*.87,.075),(size*.43,.10)],
                "Pewter",(x,y,0),24)
        rod(parent,"Sliding piston",(x,y,.09),(x,y,cap_z-.10),.063,"Aluminium")
        rod(parent,"Jack cylinder",(x,y,cap_z*.53),(x,y,cap_z),.107,"Steel")
        disk(parent,"Jack gland",x,y,cap_z*.53+.045,.118,.074,"Ochre",24)
        disk(parent,"Upper bearing",x,y,cap_z-.025,.137,.095,"Graphite",24)


def vestibule(parent, r, face_r, angle, name):
    u = Vector((cos(angle),sin(angle),0))
    loc = u*(r-.11) + Vector((0,0,PORT_Z))
    neck = revolve(parent,"Pressure bulkhead / "+name,
                   [(.72,0),(.72,.12),(.615,.23),(.605,face_r-DOCK_DEPTH-r+.11)],
                   "Pewter",loc)
    neck.rotation_mode = 'QUATERNION'
    neck.rotation_quaternion = Vector((0,0,1)).rotation_difference(u)
    port(parent,name,u*face_r+Vector((0,0,PORT_Z)),u)


def roof(parent, r, bottom, crown):
    revolve(parent,"Insulated roof",
            [(r,bottom),(r-.055,bottom+.12),(r*.85,bottom+.22),(r*.49,crown-.032),(r*.23,crown)],
            "Graphite")
    for frac,dz,h,mat in ((.97,.115,.045,"Bronze"),(.90,.184,.024,"Aluminium"),
                          (.53,crown-bottom-.062,.033,"Pewter"),(.39,crown-bottom-.011,.025,"Steel")):
        rr = r*frac
        revolve(parent,"Roof flashing",[(rr-.041,bottom+dz),(rr,bottom+dz),(rr,bottom+dz+h),(rr-.041,bottom+dz+h),(rr-.041,bottom+dz)],mat)
    disk(parent,"Roof service plinth",0,0,crown+.015,r*.29,.065,"Steel")
    disk(parent,"Maintenance cover",0,0,crown+.064,r*.255,.060,"Pewter")
    for i in range(0,24,2):
        a = i*pi/12
        rod(parent,"Standing seam",(r*.57*cos(a),r*.57*sin(a),crown-.03),
            (r*.89*cos(a),r*.89*sin(a),bottom+.194),.011,"Steel",8)


def wall(parent,r,z0,z1,count,open_angles):
    revolve(parent,"Pressure wall",[(r-.07,z0),(r-.025,z0+.1),(r-.025,z1-.07),(r-.08,z1)],"Steel")
    materials = ("Ceramic","Blanket","Quilt","Ceramic","Chalk","Quilt")
    for i in range(count):
        a = 2*pi*i/count
        sector(parent,"Replaceable thermal blanket",r,a,2*pi/count-.015,z0+.08,z1-.10,materials[i%6])
        radial(parent,"Panel edge",r+.004,a+pi/count,z0+(z1-z0)*.51,.035,.038,z1-z0-.23,"Pewter")
        reserved = any(abs(math.atan2(sin(a-b),cos(a-b)))<.49 for b in open_angles)
        if reserved:
            continue
        if i%4 in (1,2):
            radial(parent,"Window bezel",r+.014,a,z1-.49,.57,.082,.48,"Graphite",.044)
            radial(parent,"Observation pane",r+.071,a,z1-.489,.46,.033,.345,"Glass",.048)
            radial(parent,"Window mullion",r+.092,a,z1-.489,.026,.014,.32,"Aluminium")
        else:
            radial(parent,"Service panel gasket",r+.020,a,z0+.70,.46,.06,.65,"Steel",.035)
            radial(parent,"Access panel",r+.060,a,z0+.70,.405,.045,.58,"Pewter",.024)
            for k in (-1,0,1):
                radial(parent,"Louvre",r+.088,a,z0+.73+k*.071,.27,.030,.021,"Graphite")
    for z,rr,h,mat in ((z0,r+.01,.095,"Graphite"),(z0+.11,r+.013,.055,"Pewter"),
                        (z1-.13,r+.02,.05,"Steel"),(z1-.05,r+.025,.105,"Aluminium")):
        disk(parent,"Circumferential frame",0,0,z,rr,h,mat)


def hall():
    root = module("hall","Power hall • Sea Dragon pressure vessel")
    r = HALL_RADIUS
    revolve(root,"Lower pressure head",[(.63,1.38),(r*.55,1.25),(r*.82,1.23),(r-.07,1.29)],"Graphite")
    wall(root,r,1.23,3.30,24,(pi,-pi/2,0))
    roof(root,r,3.26,3.62)
    stock(root,"Rockomax adapter / hall battery",ADAPTER_MODEL,(0,0,3.714+.1892163))
    stock(root,"Z-4K / hall reserve",BANK_MODEL,(0,0,3.714+.3784326+.142))
    for angle,name in ((pi,"West"),(0,"East")):
        vestibule(root,r,HALL_FACE,angle,name)
    for sign in (-1,1):
        for j in (-1,1):
            x,y=sign*2.15,j*.63
            box(root,"Underfloor equipment rack",(x,y,1.005),(.43,1.16,.45),"Graphite",.048)
            for i in range(-4,5):
                box(root,"Heat exchanger fins",(x+sign*.214,y+i*.106,1.005),(.042,.041,.324),"Pewter",.007)
    a = -pi/2
    radial(root,"Airlock reinforcement",r+.01,a,2.025,1.18,.19,1.75,"Graphite",.14)
    radial(root,"Pressure door frame",r+.125,a,2.04,1.035,.10,1.64,"Aluminium",.11)
    radial(root,"Exterior hatch",r+.192,a,2.035,.91,.065,1.51,"Blanket",.095)
    radial(root,"Hatch window seal",r+.234,a,2.32,.37,.036,.34,"Seal",.055)
    radial(root,"Hatch window",r+.256,a,2.32,.29,.02,.253,"Glass",.049)
    label(root,"JAMESTOWN",(0,-r-.24,1.92),.093)
    label(root,"POWER  /  04",(0,-r-.24,1.77),.082)
    for x in (-.58,.58):
        line(root,"EVA handhold",[(x,-2.94,1.36),(x,-3.085,1.43),(x,-3.085,2.44),(x,-2.94,2.50)],.035,"Ochre")
    panel_angle=math.radians(-108)
    radial(root,"External breaker cabinet",r+.075,panel_angle,1.90,.43,.20,.63,"Graphite",.036)
    radial(root,"Breaker lid",r+.189,panel_angle,1.93,.36,.044,.52,"Pewter",.018)
    radial(root,"Insulated breaker handle",r+.228,panel_angle,1.88,.18,.060,.065,"Ochre",.014)
    radial(root,"Electrical service marking",r+.220,panel_angle,2.073,.20,.017,.041,"Ivory")
    box(root,"Hatch lamp",(0,-3.01,2.955),(.42,.18,.09),"Graphite",.025)
    box(root,"Hatch lamp lens",(0,-3.107,2.936),(.32,.021,.047),"Lamp",.008)
    box(root,"Hatch platform",(0,-3.02,1.22),(.99,.38,.09),"Aluminium",.02)
    stairs = child(root,"Boarding stair • folds about sill",(0,-3.185,1.22))
    box(stairs,"Sill",(0,-.11,0),(.98,.31,.09),"Aluminium",.02)
    for i in range(1,8):
        y,z = -.15-i*.165,-i*.160
        box(stairs,"Perforated tread",(0,y,z),(.79,.194,.053),"Pewter",.012)
        for j in (-1,0,1):
            box(stairs,"Tread grip",(0,y+j*.056,z+.03),(.69,.018,.012),"Steel")
        box(stairs,"Anti-slip nosing",(0,y-.093,z+.005),(.79,.022,.042),"Ochre")
    for x in (-.414,.414):
        rod(stairs,"Stair stringer",(x,-.06,-.07),(x,-1.41,-1.140),.045,"Aluminium")
    for a in OUTRIGGERS:
        disk(root,"Landing frame hardpoint",2.04*cos(a),2.04*sin(a),1.22,.16,.135,"Steel",24)
    return root,stairs


def descent():
    root = module("deck","Power hall • four-engine landing frame")
    for rr,z,h,mat in ((2.19,1.084,.068,"Graphite"),(2.19,1.189,.079,"Pewter")):
        revolve(root,"Annular landing truss",[(rr-.13,z-h/2),(rr,z-h/2),(rr,z+h/2),(rr-.13,z+h/2),(rr-.13,z-h/2)],mat,smooth=False)
    for i in range(32):
        a,b=2*pi*i/32,2*pi*(i+1)/32
        rod(root,"Truss web",(2.121*cos(a),2.121*sin(a),1.084),(2.121*cos(b),2.121*sin(b),1.189),.023,"Pewter",8)
    port(root,"Pickup",(0,0,PICKUP),(0,0,-1))
    disk(root,"Capture bulkhead",0,0,PICKUP+DOCK_DEPTH+.026,.62,.055,"Pewter")
    for x in (-BEARING_X,BEARING_X):
        for y in (-BEARING_Y,BEARING_Y):
            rod(root,"Load-pad clevis",(x*.56,y*.56,1.19),(x,y,PICKUP+PAD_STANDOFF+.08),.068,"Steel")
            box(root,"Lift bearing",(x,y,PICKUP+PAD_STANDOFF+.05),(BEARING_WIDTH,.26,.1),"Aluminium",.018)
    foot_angles = OUTRIGGERS
    feet(root,HALL_FOOT_RADIUS,1.21,foot_angles,.22)
    for a in foot_angles:
        x,y = 2.33*cos(a),2.33*sin(a)
        for side in (-1,1):
            dx,dy = .22*side*(-sin(a)),.22*side*cos(a)
            rod(root,"Tubular load path",(dx,dy,1.23),(x+dx,y+dy,1.10),.07,"Steel")
            rod(root,"Outrigger",(1.96*cos(a+.12*side),1.96*sin(a+.12*side),1.13),
                (HALL_FOOT_RADIUS*cos(a),HALL_FOOT_RADIUS*sin(a),.78),.061,"Pewter")
        revolve(root,"Descent propellant tank",[(.16,.85),(.267,.92),(.315,1.02),(.315,1.105),(.25,1.19),(.15,1.224)],
                "Blanket",(x,y,0),36)
        for z in (.985,1.10):
            disk(root,"Tank retention band",x,y,z,.308,.038,"Steel",36)
        t=Vector((-sin(a),cos(a),0))
        u=Vector((cos(a),sin(a),0))
        start=Vector((x,y,.885))
        line(root,"Engine feed line",[start+t*.158,start+t*.28+Vector((0,0,.03)),
             start+t*.32+Vector((0,0,.13)),start+t*.26+Vector((0,0,.23))],.020,"Bronze")
        carrier=box(root,"Valve and electronics tray",(1.50*cos(a),1.50*sin(a),1.125),(.47,.35,.24),"Graphite",.027)
        carrier.rotation_euler.z=a
        for j in (-1,0,1):
            c=u*1.50+t*(.105*j)
            cr=box(root,"Service tray retention",(c.x,c.y,1.26),(.43,.025,.02),"Pewter")
            cr.rotation_euler.z=a
        disk(root,"Spark mounting flange",x,y,.851,.225,.046,"Aluminium",36)
        stock(root,"Spark / bare mount",SPARK,(x,y,.832),hidden=("BoatTail","LgMount","Shroud"))
    return root


def fit_saved_foot_spread(root):
    """Keep earlier editable scenes compatible with the new factory outrigger span."""
    for obj in root.children_recursive:
        name = strip_nnn(obj.name)
        if name in {"Leveling shoe","Sliding piston","Jack cylinder","Jack gland","Upper bearing"}:
            if abs(obj.location.xy.length-2.76) < .001:
                obj.location.x *= HALL_FOOT_RADIUS / 2.76
                obj.location.y *= HALL_FOOT_RADIUS / 2.76
        elif name == "Outrigger":
            dz = obj.rotation_quaternion @ Vector((0,0,.5*obj.scale.z))
            a,b = obj.location-dz,obj.location+dz
            if abs(b.xy.length-2.76) < .001:
                b.x *= HALL_FOOT_RADIUS / 2.76
                b.y *= HALL_FOOT_RADIUS / 2.76
                delta=b-a
                obj.location=(a+b)*.5
                obj.rotation_quaternion=delta.to_track_quat('Z','Y')
                obj.scale.z=delta.length
    bpy.context.view_layer.update()


def fit_saved_lift_bearings(root):
    """Fit the four original pads and braces when exporting an earlier reviewed .blend."""
    original_fraction = {
        "Lift bearing": 1, "Raised load pad": 1,
        "Load-pad clevis": (1 + .56) / 2, "Lifting horn": (1 + .77) / 2,
    }
    for obj in root.children_recursive:
        name = strip_nnn(obj.name)
        fraction = original_fraction.get(name)
        if fraction is None:
            continue
        # Match the archived four-corner arrangement and preserve other author edits.
        if abs(abs(obj.location.x) - .63*fraction) > .0001 or abs(abs(obj.location.y) - .53*fraction) > .0001:
            continue
        x = math.copysign(BEARING_X, obj.location.x)
        y = math.copysign(BEARING_Y, obj.location.y)
        if name in ("Lift bearing", "Raised load pad"):
            width = BEARING_WIDTH if name == "Lift bearing" else BEARING_WIDTH - .005
            mesh = obj.data.copy()
            for vertex in mesh.vertices:
                vertex.co.x = math.copysign(width / 2, vertex.co.x)
            mesh.update()
            obj.data = mesh
            obj.location.x, obj.location.y = x, y
        else:
            if name == "Load-pad clevis":
                start = Vector((x*.56, y*.56, 1.19))
                end = Vector((x, y, PICKUP + PAD_STANDOFF + .08))
            else:
                start = Vector((x*.77, y*.50, .46))
                end = Vector((x, y, .70 + PAD_STANDOFF))
            delta = end - start
            obj.location = (start + end) / 2
            obj.scale.z = delta.length
            obj.rotation_quaternion = delta.to_track_quat("Z", "Y")


def fit_saved_mover_seats(root):
    """Keep the M1 mounting plane when exporting an earlier 134 mm wheel cheek."""
    mount = 1.015 - .3093255*M1_SCALE
    for obj in root.children:
        name = strip_nnn(obj.name)
        side = 1 if obj.location.x > 0 else -1
        x = abs(obj.location.x)
        if name == "RoveMax suspension seat" and abs(x-(mount-.067)) < .0001:
            mesh = obj.data.copy()
            for vertex in mesh.vertices:
                vertex.co.x = math.copysign(MOVER_SEAT_WIDTH/2, vertex.co.x)
            mesh.update()
            obj.data = mesh
            obj.location.x = side*(mount-MOVER_SEAT_WIDTH/2)
            obj.modifiers["Pressed edges"].width = .006
        elif name == "Suspension fastener" and abs(x-(mount-(.145+.128)/2)) < .0001:
            obj.location.x = side*(mount-MOVER_SEAT_WIDTH+.004)
            obj.scale.z = .012


def passage(key, name, half):
    root = module(key,name)
    end = half-DOCK_DEPTH
    shell_len = 2*(end-.13)
    # A straight transfer tunnel has separate pressure skins, external hoops and utility lines.
    def axial(part,radius,x0,x1,mat):
        return rod(root,part,(x0,0,PORT_Z),(x1,0,PORT_Z),radius,mat,42)
    axial("Pressure barrel",.832,-shell_len/2,shell_len/2,"Quilt")
    for i in range(max(4,round(shell_len/.34))+1):
        x = -shell_len/2+shell_len*i/max(4,round(shell_len/.34))
        axial("External hoop",.857,x-.022,x+.022,"Pewter")
    for s in (-1,1):
        x = s*shell_len/2
        rod(root,"End bulkhead",(x,0,PORT_Z),(s*end,0,PORT_Z),.69,"Aluminium",42)
        rod(root,"Expansion bellows",(s*(end-.16),0,PORT_Z),(s*(end-.045),0,PORT_Z),.724,"Graphite",42)
        port(root,"East" if s==1 else "West",(s*half,0,PORT_Z),(s,0,0))
    box(root,"Service keel",(0,0,1.09),(shell_len,.94,.18),"Graphite",.065)
    for s in (-1,1):
        rod(root,"Exterior utility line",(-shell_len/2,s*.69,1.33),(shell_len/2,s*.69,1.33),.047,"Steel")
    if half>1.0:
        for i in (-1,0,1):
            x = i*.81
            box(root,"Observation fairing",(x,-.817,1.91),(.49,.12,.43),"Pewter",.047)
            box(root,"Pressure glass",(x,-.887,1.935),(.368,.040,.29),"Glass",.038)
        label(root,"JT  /  TRANSFER",(0,-.837,2.20),.105,"Stencils")
    for x in (-1.20,1.20) if half>1.0 else (-.34,.34):
        for y in (-.52,.52) if half>1.0 else (-.41,.41):
            rod(root,"Passage leveling leg",(x,y,.05),(x,y,1.14),.073,"Steel")
            disk(root,"Passage foot",x,y,.045,.145,.09,"Pewter",24)
    handling_seat(root, flight.PASSAGE if half>1.0 else flight.COLLAR, .135)
    return root


def hub():
    root = module("hub","Junction • four radial berths")
    feet(root,1.53,.95,[pi/4+k*pi/2 for k in range(4)])
    revolve(root,"Utility keel",[(.70,.57),(1.39,.68),(1.60,.91)],"Graphite")
    wall(root,NODE_RADIUS,.87,2.77,20,(0,pi/2,pi,3*pi/2))
    for angle,name in ((pi,"West"),(0,"East"),(pi/2,"North"),(-pi/2,"South")):
        vestibule(root,NODE_RADIUS,NODE_FACE,angle,name)
    revolve(root,"Crown shoulder",[(1.65,2.70),(1.63,2.82),(1.45,2.97),(1.03,3.015)],"Pewter")
    for a in [i*pi/12 for i in range(24)]:
        rod(root,"Shoulder ribs",(1.54*cos(a),1.54*sin(a),2.88),(1.22*cos(a),1.22*sin(a),2.98),.017,"Steel",8)
    for a in (pi/4,3*pi/4,5*pi/4,7*pi/4):
        radial(root,"Underfloor distribution box",1.17,a,.62,.65,.31,.52,"Graphite",.04)
        for k in range(4):
            radial(root,"Louvred lower grille",1.34,a,.48+k*.081,.49,.032,.03,"Steel")
    port(root,"Zenith",(0,0,3.22),(0,0,1))
    handling_seat(root,flight.JUNCTION,.177)
    # The outer access ladder occupies the diagonal bay between two stock pressure ports.
    a = 5*pi/4
    r,t = Vector((cos(a),sin(a),0)),Vector((-sin(a),cos(a),0))
    def hatch_box(name, radius, width, depth, height, z, mat):
        obj=box(root,name,r*radius+Vector((0,0,z)),(depth,width,height),mat,.026)
        obj.rotation_euler.z=a
    hatch_box("Crew hatch coaming",1.651,.73,.11,.95,1.94,"Ochre")
    hatch_box("Crew access hatch",1.715,.635,.066,.83,1.94,"Ceramic")
    hatch_box("Crew hatch window",1.754,.31,.033,.20,2.14,"Glass")
    for s in (-1,1):
        foot=r*1.95+t*s*.235
        rod(root,"Crew ladder rail",(*foot.xy,.17),(*foot.xy,1.89),.031,"Aluminium")
    for i in range(7):
        z=.21+i*.23
        rod(root,"Crew ladder rung",(*(r*1.95-t*.24).xy,z),(*(r*1.95+t*.24).xy,z),.031,"Pewter",12)
    hatch_box("Boarding ledge",1.816,.63,.36,.065,1.495,"Graphite")
    return root


def crown():
    root = module("tower","Utility tower • photovoltaic crown")
    port(root,"Nadir",(0,0,3.22),(0,0,-1))
    revolve(root,"Tower transition",[(.67,3.39),(.84,3.43),(1.02,3.55),(1.10,3.60)],"Blanket")
    revolve(root,"Bayonet collar guard",[(.69,3.048),(.74,3.048),(.81,3.092),(.81,3.32),(.90,3.45),(.85,3.45),(.74,3.32),(.69,3.048)],"Pewter")
    for j in range(12):
        a=j*pi/6
        radial(root,"Collar fastener",.826,a,3.19,.060,.045,.20,"Steel")
    disk(root,"Foot flange",0,0,3.60,1.145,.125,"Aluminium")
    sides=12
    backing=1.038
    shell = revolve(root,"Twelve-sided array mast",[(backing/cos(pi/sides),3.64),(backing/cos(pi/sides),5.24)],
                    "Steel",sides=sides,smooth=False)
    shell.rotation_euler.z = pi/sides
    for i in range(sides):
        a = i*2*pi/sides
        for row in range(3):
            z = 3.91+row*.523
            p = stock(root,"OX-STAT / mast",PV_MODEL,(backing*cos(a),backing*sin(a),z))
            p.rotation_mode='XYZ'
            p.rotation_euler.z = a-pi/2
        radial(root,"Array edge rail",backing/cos(pi/sides),a+pi/sides,4.43,.040,.060,1.60,"Aluminium")
    for z in (3.635,4.175,4.70,5.225):
        rim=revolve(root,"Array retaining band",[(1.146,z-.024),(1.146,z+.024)],"Aluminium",sides=sides,smooth=False)
        rim.rotation_euler.z = pi/sides
    revolve(root,"Sun visor",[(1.06,5.245),(1.19,5.28),(1.25,5.33),(1.23,5.41),(1.01,5.45)],"Pewter")
    revolve(root,"Gold insulation around cap",[(1.20,5.41),(1.10,5.54),(.90,5.60)],"Ochre")
    revolve(root,"Segmented crown dome",[(.93,5.56),(.83,5.67),(.56,5.78),(.20,5.83)],"Quilt")
    for i in range(16):
        a=i*pi/8
        line(root,"Cap joint",[(.92*cos(a),.92*sin(a),5.574),(.822*cos(a),.822*sin(a),5.674),
                               (.555*cos(a),.555*sin(a),5.787),(.19*cos(a),.19*sin(a),5.84)],.011,"Pewter")
    # Offset the telemetry whip to leave the balanced central hoist pad unobstructed.
    mast_x=-.73
    disk(root,"Antenna foot",mast_x,0,5.68,.127,.10,"Steel")
    rod(root,"Telemetry whip",(mast_x,0,5.70),(mast_x,0,6.51),.019,"Pewter")
    for z,r in ((6.00,.16),(6.20,.12)):
        for i in range(4):
            a=i*pi/2+pi/4
            rod(root,"Telemetry ground plane",(mast_x,0,z),(mast_x+r*cos(a),r*sin(a),z-.046),.010,"Aluminium",8)
    # Four short shoes bear on the original guard ring. Its centre stays open for roof capture.
    for i in range(4):
        a = pi/4+i*pi/2
        radial(root,"Crown landing shoe",.77,a,3.078,.25,.082,.060,"Steel",.009)
    handling_seat(root,flight.CROWN,.20)
    return root


def lab():
    root=module("lab","Laboratory • rear pressure drum")
    r=LAB_RADIUS
    feet(root,1.60,.94,[pi/4+k*pi/2 for k in range(4)])
    revolve(root,"Lower pressure head",[(.68,.59),(r-.22,.70),(r,.91)],"Graphite")
    wall(root,r,.92,3.00,21,(0,pi))
    for a,n in ((0,"East"),(pi,"West")):
        vestibule(root,r,LAB_FACE,a,n)
    roof(root,r,2.96,3.35)
    revolve(root,"Laboratory thermal cap",[(1.40,3.14),(1.34,3.29),(1.23,3.32)],"Ochre")
    revolve(root,"Laboratory top insulation",[(1.23,3.29),(.98,3.38),(.66,3.42)],"Ceramic")
    handling_seat(root,flight.LAB,.106)
    return root


def elbow():
    root=module("elbow","Rear passage • quarter-turn transfer tunnel")
    # Local opening at south datum turns west. Both end collar faces remain square.
    r, turn_y = 1.12,1.68
    path = [(0,DOCK_DEPTH),(0,turn_y)]
    for i in range(1,17):
        a = pi*i/32
        path.append((-r+r*cos(a),turn_y+r*sin(a)))
    path.append((-2.18+DOCK_DEPTH,turn_y+r))
    for z,rad,mat in ((PORT_Z,.65,"Quilt"),):
        verts,faces=[],[]
        contour=32
        for i,(x,y) in enumerate(path):
            a,b=path[max(0,i-1)],path[min(len(path)-1,i+1)]
            d=Vector((b[0]-a[0],b[1]-a[1])).normalized()
            for j in range(contour):
                t=j*2*pi/contour
                verts.append((x+d.y*rad*cos(t),y-d.x*rad*cos(t),z+rad*sin(t)))
        for i in range(len(path)-1):
            for j in range(contour):
                faces.append((i*contour+j,(i+1)*contour+j,(i+1)*contour+(j+1)%contour,i*contour+(j+1)%contour))
        new_obj("Bent pressure shell",mesh_data(("Service elbow",),verts,faces),root,mat)
    for x,y,dx,dy in [(0,.45,0,1),(0,.88,0,1),(0,1.32,0,1),
                       *[(-r+r*cos(t),turn_y+r*sin(t),-sin(t),cos(t)) for t in (0,.39,.78,1.17,pi/2)],
                       (-1.55,turn_y+r,-1,0),(-1.85,turn_y+r,-1,0)]:
        rod(root,"Expansion hoop",(x-.024*dx,y-.024*dy,PORT_Z),(x+.024*dx,y+.024*dy,PORT_Z),.688,"Pewter",36)
    for x,y in flight.ELBOW_FEET:
        rod(root,"Passage support",(x,y,.04),(x,y,1.34),.078,"Steel")
        disk(root,"Passage foot",x,y,.05,.16,.10,"Pewter")
    port(root,"South",(0,0,PORT_Z),(0,-1,0))
    port(root,"West",(-2.18,turn_y+r,PORT_Z),(-1,0,0))
    handling_seat(root,flight.ELBOW,.15)
    return root


def mover():
    root = module("mover","Surface transporter • six-wheel lift carriage")
    upper = child(root,"Lift table • raised after capture")
    for side in (-1,1):
        x = side*.63
        box(root,"Bogie girder",(x,0,.50),(.23,3.32,.205),"Steel",.036)
        box(root,"Fork cap",(x,.14,.626),(.26,2.89,.062),"Blanket",.024)
        for y in (-1.18,0,1.18):
            obj=stock(root,"RoveMax M1",WHEEL_MODEL,(side*1.015,y,.465),scale=M1_SCALE,
                      hidden=("bustedwheel","Object01"))
            obj.rotation_mode='XYZ'
            obj.rotation_euler.z=pi if side>0 else 0
            bpy.context.view_layer.update()
            wheel = [o for o in obj.children if o.type=='MESH' and o.name.endswith(" / mesh")]
            if not wheel:
                wheel = [o for o in obj.children if strip_nnn(o.name).endswith(" / mesh")]
            low = min((o.matrix_world@v.co).z for o in wheel for v in o.data.vertices)
            obj.location.z -= low
            # Legacy stock node_attach in Blender local axes. The chassis plate ends
            # at this plane and supports the full suspension bracket above the rail.
            mount = abs(obj.location.x)-.3093255*M1_SCALE
            mount_z = obj.location.z+.322*M1_SCALE
            # A narrow mounting cheek clears the stock hitch collider at the tractor's
            # unladen ride height. Its outer face still bears on the full M1 bracket.
            inner = mount-MOVER_SEAT_WIDTH
            box(root,"RoveMax suspension seat",(side*(mount-MOVER_SEAT_WIDTH/2),y,mount_z-.014),
                (MOVER_SEAT_WIDTH,.23,.37),"Graphite",.006)
            for sign in (-1,1):
                rod(root,"Suspension fastener",(side*(inner-.002),y,mount_z+sign*.129),
                    (side*(inner+.010),y,mount_z+sign*.129),.036,"Aluminium",6)
    for y in (-1.31,-.55,.65,1.24):
        box(root,"Crossmember",(0,y,.473),(1.34,.15,.156),"Pewter",.019)
    box(root,"Rack coupling beam",(0,1.575,.50),(1.39,.15,.18),"Steel",.012)
    box(root,"Traction power enclosure",(0,-1.23,.57),(1.23,.62,.28),"Ochre",.048)
    cell=stock(root,"OX-STAT / traction battery",PV_MODEL,MOVER_SOLAR)
    cell.rotation_mode='XYZ'
    cell.rotation_euler=(pi/2,0,-pi/2)
    box(root,"Control housing",(-.38,-1.50,.65),(.46,.22,.21),"Steel",.03)
    for x in (-.54,-.22,.10,.42):
        box(root,"Heat exchanger vane",(x,-1.566,.585),(.028,.025,.116),"Graphite")
    for s in (-1,1):
        box(root,"Headlamp lens",(s*.58,-1.565,.63),(.136,.028,.065),"Lamp",.012)
    for x in (-.48,.48):
        for y in (-.46,.46):
            disk(root,"Hydraulic lift sleeve",x,y,.49,.092,.43,"Steel",24)
            disk(upper,"Lift rod",x,y,.441,.055,.520,"Aluminium",20)
    box(upper,"Lifting table",(0,0,.415),(1.20,1.06,.104),"Graphite",.048)
    port(upper,"Lift",(0,0,MOVER_FACE),(0,0,1))
    for x in (-BEARING_X,BEARING_X):
        for y in (-BEARING_Y,BEARING_Y):
            rod(upper,"Lifting horn",(x*.77,y*.50,.46),(x,y,.70+PAD_STANDOFF),.060,"Steel")
            box(upper,"Raised load pad",(x,y,MOVER_FACE+PAD_STANDOFF-.032),(BEARING_WIDTH-.005,.255,.064),"Blanket",.014)
    label(root,"SURFACE TRANSPORT",(0,-1.576,.595),.072)
    return root,upper


def battery_rack():
    root=module("rack","Expedition battery rack • long-distance traction supply")
    _,cy,h=flight.TRACTOR_BANK
    for s in (-1,1):
        rod(root,"Rack drawbar",(s*.50,1.651,.50),(s*.91,cy+.52,.440),.071,"Steel",12)
        rod(root,"Rack cross brace",(s*.22,1.68,.48),(-s*.65,cy+.35,.434),.046,"Pewter",10)
    box(root,"Rack flange",(0,1.685,.50),(1.12,.070,.18),"Steel",.011)
    revolve(root,"Rack battery seat",[(.995,h-.105),(1.10,h-.072),(1.10,h),(.88,h),(.88,h-.078),(.995,h-.105)],
            "Pewter",(0,cy,0),48)
    stock(root,"Z-4K / traction battery",BANK_MODEL,(0,cy,h+.142))
    return root


def traction_pack():
    root = module("traction", "Enclosed traction pack • rear crossmember")
    box(root, "Traction flange", (0, 1.69, .50), (1.32, .08, .20), "Steel", .018)
    box(root, "Traction case", (0, 2.44, .54), (1.23, 1.49, .30), "Pewter", .065)
    box(root, "Traction service cover", (0, 2.46, .705), (1.10, 1.32, .074), "Ochre", .046)
    for side in (-1, 1):
        x = side * .54
        box(root, "Traction skid rail", (x, 2.41, .419), (.10, 1.39, .075), "Steel", .023)
        for y in (1.99, 2.42, 2.85):
            disk(root, "Service cover fastener", side * .495, y, .746, .026, .016, "Steel", 12)
        box(root, "Rear reflector", (side * .39, 3.189, .566), (.20, .026, .055), "Pewter", .014)
    box(root, "Traction bumper", (0, 3.165, .478), (1.19, .13, .163), "Graphite", .032)
    for x in (-.26, -.13, 0, .13, .26):
        box(root, "Battery heat exchanger vane", (x, 3.185, .625), (.055, .028, .077), "Steel", .009)
    for seat in flight.TRACTION_SOLAR:
        tilt = pi/2 if seat[0] > 0 else -pi/2
        normal = Vector((sin(tilt), 0, cos(tilt)))
        tray = box(root, "Traction solar tray", Vector(seat) - normal*.012, (.40, .54, .028), "Graphite", .008)
        tray.rotation_euler.y = tilt
        cell = stock(root, "OX-STAT / traction pack", PV_MODEL, seat)
        cell.rotation_mode = 'QUATERNION'
        cell.rotation_quaternion = Quaternion((0,1,0), tilt) @ Quaternion((1,0,0), pi/2)
    return root


def hoist():
    root = module("hoist","Mobile lifting jib • four-wheel counterweighted carriage")
    carriage = child(root,"Hook carriage • vertical rails")
    ballast = child(root,"Sliding counterweight • ballast rails")
    # The complete tractor can enter and reverse out along +Y. No low crossbar blocks it.
    for side in (-1,1):
        x=side*1.79
        # Bridge over the tractor's tyre and suspension sweep while retaining the stock wheel mounts.
        box(root,"Hoist sill",(x,-.26,1.31),(.18,3.54,.22),"Steel",.035)
        for y in flight.HOIST_AXLES:
            wheel=stock(root,"RoveMax M1",WHEEL_MODEL,
                        (side*flight.HOIST_WHEEL_X,y,flight.WHEEL_ORIGIN_Z),scale=M1_SCALE,
                        hidden=("bustedwheel","Object01"))
            wheel.rotation_mode='XYZ'
            wheel.rotation_euler.z=pi if side>0 else 0
            mount = side*(flight.HOIST_WHEEL_X-.3093255*M1_SCALE)
            box(root,"Hoist axle seat",((mount+x)/2,y,.748),(abs(mount-x),.25,.40),"Graphite",.011)
            box(root,"Hoist axle riser",(mount,y,1.076),(.105,.23,.284),"Steel",.013)
        # A low sliding block on each sill keeps the central tractor lane open.
        box(root,"Ballast cassette guide",(x,.47,1.24),(.30,2.10,.075),"Steel",.014)
        box(root,"Ballast cassette housing",(x,-.27,1.4375),(.30,.62,.455),"Ochre",.052)
        box(ballast,"Counterweight block",(x,.786,1.442),(.234,1.418,.368),"Ochre",.027)
        box(ballast,"Counterweight rear plate",(x,1.50,1.442),(.25,.028,.38),"Graphite",.013)
        for rail in (-1,1):
            guide=x+rail*.123
            rod(root,"Counterweight cylinder",(guide,-.25,1.30),(guide,1.25,1.30),.022,"Graphite",12)
            rod(ballast,"Counterweight piston rod",(guide,.05,1.30),(guide,1.49,1.30),.014,"Aluminium",12)
        box(root,"Ballast end stop",(x,1.515,1.24),(.32,.07,.104),"Graphite",.010)
        top=(side*.37,-1.69,5.14)
        bottom=(side*.37,-1.69,.90)
        box(root,"Hoist rail",(side*.37,-1.69,3.04),(.14,.20,4.28),"Pewter",.014)
        rod(root,"Mast backstay",(x,.53,1.47),top,.077,"Steel",12)
        rod(root,"Mast foot brace",(x,-1.72,1.31),(side*.37,-1.69,1.10),.095,"Steel",12)
        rod(root,"Freight pad brace",top,(0,-.96,4.995),.080,"Steel",12)
        for y in (-.73,.73):
            rod(root,"Tractor load stay",(x,y,1.31),(side*.43,y*.46,1.27),.075,"Pewter",12)
    box(root,"Mast crosshead",(0,-1.69,4.97),(.90,.24,.14),"Ochre",.023)
    for seat in flight.HOIST_CELLS:
        s=1 if seat[0]>0 else -1
        axis=Vector((s*cos(pi/6),0,sin(pi/6)))
        # Canted arrays face the low polar Sun when the vehicle parks broadside.
        center=Vector(seat)-axis*.028
        tray=box(root,"Ballast solar tray",center,(.55,.54,.058),"Aluminium",.008)
        tray.rotation_euler.y=s*pi/3
        cell=stock(root,"OX-STAT / jib traction battery",PV_MODEL,seat)
        cell.rotation_mode="QUATERNION"
        cell.rotation_quaternion=Vector((0,0,1)).rotation_difference(axis)@Vector((0,1,0)).rotation_difference(Vector((0,0,1)))
    port(root,"Tractor hitch",(0,0,PICKUP),(0,0,-1))
    disk(root,"Hoist hitch backing",0,0,PICKUP+DOCK_DEPTH+.052,.60,.104,"Pewter")
    handling_seat(root,flight.HOIST,.11)
    # Mounted on opposing guide rollers, the travelling carriage carries both the boom and its Jr.
    box(carriage,"Hook travelling crosshead",(0,-1.69,1.0525),(1.05,.37,.265),"Graphite",.036)
    for s in (-1,1):
        x=s*.34
        for y in (-1.49,-1.88):
            for z in (.99,1.20):
                box(carriage,"Guide roller block",(x,y,z),(.20,.11,.15),"Steel",.026)
        rod(carriage,"Travelling jib spine",(x,-1.90,1.03),(x,-1.90,3.54),.10,"Graphite",16)
        rod(carriage,"Boom heel gusset",(x,-1.90,1.83),(x,-2.61,2.74),.072,"Steel",12)
        rod(carriage,"Jib lower spar",(x,-1.90,2.74),(s*.10,-4.85,2.735),.078,"Pewter",12)
        rod(carriage,"Jib upper spar",(x,-1.90,3.54),(s*.10,-4.85,2.85),.076,"Ochre",12)
        for k in range(4):
            t=k/4
            t2=(k+1)/4
            x1=s*(.34*(1-t)+.10*t)
            x2=s*(.34*(1-t2)+.10*t2)
            rod(carriage,"Jib Warren brace",(x1,-1.90-2.95*t,3.54-.69*t),
                (x2,-1.90-2.95*t2,2.74-.005*t2),.034,"Steel",10)
    x,y,z=flight.HOOK
    seat = z+flight.JR_CAPTURE
    revolve(carriage,"Hook end plate",[(.310,seat),(.310,seat+.034),(.258,seat+.097),(.193,seat+.121)],
            "Graphite",(x,y,0),32)
    revolve(carriage,"Hook face rim",[(.312,seat+.006),(.312,seat+.027),(.302,seat+.04)],"Aluminium",(x,y,0),32)
    for angle in (pi/4,3*pi/4,5*pi/4,7*pi/4):
        disk(carriage,"Hook cover bolt",x+.225*cos(angle),y+.225*sin(angle),seat+.097,.025,.024,"Pewter",12)
    small_port(carriage,"Moving hook",(x,y,z+flight.JR_CAPTURE),(0,0,-1))
    # The graduated rail scale gives the stock servo slider a visible physical datum.
    for i in range(17):
        box(root,"Mast scale",(-.37,-1.578,1+i*.24),(.08 if i%4==0 else .046,.018,.022),"Ochre")
    return root,carriage


def map_modules():
    original()
    long_link=passage("passage","Transfer passage • original habitat to junction",LONG_HALF)
    node,tower=hub(),crown()
    cross=passage("bridge","Transfer collar • junction to power hall",SHORT_HALF)
    room,stairs=hall()
    frame=descent()
    labroom,corner=lab(),elbow()
    truck,upper=mover()
    crane,_=hoist()
    rack=battery_rack()
    pack=traction_pack()
    crane.location=(0,-12,0)
    long_link.location.x=HAB_PORT_X+LONG_HALF
    node.location.x=long_link.location.x+LONG_HALF+NODE_FACE
    tower.location.x=node.location.x
    cross.location.x=node.location.x+NODE_FACE+SHORT_HALF
    room.location.x=cross.location.x+SHORT_HALF+HALL_FACE
    frame.location.x=room.location.x
    corner.location=(node.location.x,NODE_FACE,0)
    labroom.location=(node.location.x-2.18-LAB_FACE,NODE_FACE+2.80,0)
    truck.location=(room.location.x,-6.0,0)
    rack.location=truck.location
    pack.location=truck.location
    bpy.context.view_layer.update()
    pairs=[(long_link,"East",node,"West"),(node,"East",cross,"West"),(cross,"East",room,"West"),
           (node,"North",corner,"South"),(corner,"West",labroom,"East"),(node,"Zenith",tower,"Nadir")]
    for a,an,b,bn in pairs:
        marker_a,face_a,axis_a=PORTS[a.name,an]
        marker_b,face_b,axis_b=PORTS[b.name,bn]
        ca,cb = marker_a.matrix_world,marker_b.matrix_world
        forward=Vector((0,1,0))
        if (ca.translation-cb.translation).length>.004 or (ca.to_quaternion()@forward).dot(cb.to_quaternion()@forward)>-.9999:
            raise ValueError(f"Native docking transforms disagree at {a.name}, {b.name}")
        if (a.matrix_world@face_a-b.matrix_world@face_b).length>.0001 or axis_a.dot(axis_b)>-.9999:
            raise ValueError(f"Misaligned berth between {a.name} and {b.name}")
    return stairs,upper



def proposed_shroud():
    root=module("shroud","Sea Dragon • proposed cutaway, 32 panels")
    root.location.x=MODULES["hall"].location.x
    # Keep the far sixteen faces and the complete lower adapter in the section.
    for i in range(32):
        a,b=2*pi*i/32,2*pi*(i+1)/32
        run=SEA_PROPOSAL if i<16 else SEA_PROPOSAL[:3]
        verts=[(r*cos(t),r*sin(t),z) for z,r in run for t in (a,b)]
        faces=[(2*j,2*j+1,2*j+3,2*j+2) for j in range(len(run)-1)]
        mesh=mesh_data(("Fairing panel",i),verts,faces)
        panel=new_obj("Clamshell panel",mesh,root,"Quilt" if i%4==0 else "Ceramic")
        mod=panel.modifiers.new("Shell thickness",'SOLIDIFY')
        mod.thickness=-.032
        if i%4==0 or i in (0,15):
            line(root,"Shell stiffener",[(r*cos(a),r*sin(a),z) for z,r in run],.030,"Pewter")
    for h,r in (SEA_PROPOSAL[0],SEA_PROPOSAL[2]):
        revolve(root,"Adapter ring",[(r-.08,h-.043),(r+.02,h-.043),(r+.02,h+.043),
                                    (r-.08,h+.043),(r-.08,h-.043)],"Steel",sides=32)
    return root

def surface():
    root=module("ground","Lunar surface")
    mat=make_mat("Lunar regolith","74706b",.025,.97)
    n=mat.node_tree.nodes
    links=mat.node_tree.links
    bs=n.get("Principled BSDF")
    coords=n.new("ShaderNodeTexCoord")
    for scale,detail,distance in ((2.8,5,.038),(38,3,.023)):
        noise=n.new("ShaderNodeTexNoise")
        noise.inputs['Scale'].default_value=scale
        noise.inputs['Detail'].default_value=detail
        links.new(coords.outputs['Object'],noise.inputs['Vector'])
        bump=n.new("ShaderNodeBump")
        bump.inputs['Strength'].default_value=.31
        bump.inputs['Distance'].default_value=distance
        links.new(noise.outputs['Fac'],bump.inputs['Height'])
        if scale<3:
            ramp=n.new("ShaderNodeValToRGB")
            ramp.color_ramp.elements[0].color=(*linear("49494b"),1)
            ramp.color_ramp.elements[1].color=(*linear("777775"),1)
            links.new(noise.outputs['Fac'],ramp.inputs['Fac'])
            links.new(ramp.outputs['Color'],bs.inputs['Base Color'])
            broad=bump
        else:
            links.new(broad.outputs['Normal'],bump.inputs['Normal'])
            links.new(bump.outputs['Normal'],bs.inputs['Normal'])
    plane=box(root,"Surface",(0,0,-.070),(300,300,.14),"Mineral")
    plane.material_slots[0].material=mat
    rng=random.Random(67)
    rocks=[]
    for i in range(5):
        sides=7+i%3
        verts=[(0,0,-.12)]
        for rad,z in ((.93,.02),(.78,.32),(.46,.51)):
            for j in range(sides):
                ang=(j+.26*rng.random())*2*pi/sides
                verts.append((rad*cos(ang)*rng.uniform(.81,1.14),
                              rad*sin(ang)*rng.uniform(.81,1.14),z*rng.uniform(.70,1.23)))
        faces=[(0,1+(j+1)%sides,j+1) for j in range(sides)]
        for k in range(2):
            for j in range(sides):
                a=1+k*sides+j
                b=1+k*sides+(j+1)%sides
                faces.extend(((a,b,a+sides),(b,b+sides,a+sides)))
        faces.append(tuple(range(1+2*sides,1+3*sides)))
        rocks.append(mesh_data(("Rock",i),verts,faces))
    for k in range(390):
        x,y=rng.uniform(-18,35),rng.uniform(-20,25)
        if any((x-root.location.x)**2+(y-root.location.y)**2 < rad**2 for root,rad in
               [(MODULES["original"],3.6),(MODULES["hall"],4.5),(MODULES["hub"],3.2),
                (MODULES["lab"],2.9),(MODULES["mover"],2.5)]):
            continue
        rock=new_obj("Regolith fragment",rng.choice(rocks),root,"Mineral")
        rock.location=(x,y,-.02)
        size=rng.uniform(.045,.15) if k%11 else rng.uniform(.16,.42)
        rock.scale=(size*rng.uniform(.8,1.3),size*rng.uniform(.75,1.2),size)
        rock.rotation_euler.z=rng.random()*pi
    return root


def setup(scene,device):
    scene.render.engine='CYCLES'
    scene.cycles.device='CPU'
    if device == 'METAL':
        prefs=bpy.context.preferences.addons['cycles'].preferences
        prefs.compute_device_type='METAL'
        prefs.get_devices()
        if not any(d.type=='METAL' for d in prefs.devices):
            raise RuntimeError("Blender could not find a Metal render device")
        for d in prefs.devices:
            d.use=d.type=='METAL'
        scene.cycles.device='GPU'
    scene.cycles.samples=12
    scene.cycles.use_denoising=True
    scene.cycles.max_bounces=4
    scene.render.threads_mode='AUTO'
    scene.view_settings.view_transform='Filmic'
    scene.view_settings.look='Medium High Contrast'
    scene.world.use_nodes=True
    world=scene.world.node_tree.nodes.get('Background')
    world.inputs[0].default_value=(.51,.59,.70,1)
    world.inputs[1].default_value=.31
    def sun(name,pos,strength,angle,color):
        light=bpy.data.lights.new(name,'SUN')
        light.energy,light.angle,light.color=strength,math.radians(angle),color
        obj=bpy.data.objects.new(name,light)
        scene.collection.objects.link(obj)
        obj.rotation_euler=(-Vector(pos)).to_track_quat('-Z','Y').to_euler()
        return obj
    sun("Sunlight",(-8,-11,10),3.55,1.25,(1,.958,.906))
    sun("Reflected ground light",(6,5,4),.42,12,(.78,.85,1.0))
    sun("Inspection fill",(2,-4,-7),.58,22,(.89,.94,1))
    # Independent studio background keeps bare underside views legible.
    wn=scene.world.node_tree.nodes
    wl=scene.world.node_tree.links
    bg=wn.new('ShaderNodeBackground'); bg.inputs[0].default_value=(.102,.125,.139,1); bg.inputs[1].default_value=.65
    mix=wn.new('ShaderNodeMixShader')
    wl.new(wn.new('ShaderNodeLightPath').outputs['Is Camera Ray'],mix.inputs[0])
    wl.new(world.outputs[0],mix.inputs[1]); wl.new(bg.outputs[0],mix.inputs[2])
    wl.new(mix.outputs[0],wn.get('World Output').inputs[0])
    camera=bpy.data.objects.new("Review camera",bpy.data.cameras.new("Review lens"))
    scene.collection.objects.link(camera)
    camera.data.type='ORTHO'
    camera.data.sensor_fit='HORIZONTAL'
    scene.camera=camera
    scene.render.image_settings.file_format='PNG'
    scene.render.image_settings.color_mode='RGB'
    scene.render.image_settings.compression=28
    scene.render.film_transparent=False
    scene.unit_settings.system='METRIC'
    return camera


def camera_pose(scene,camera,aim,eye,width,aspect):
    scene.render.resolution_x,scene.render.resolution_y=aspect
    camera.location=Vector(aim)+Vector(eye).normalized()*52
    camera.rotation_euler=(-Vector(eye)).to_track_quat('-Z','Y').to_euler()
    camera.data.ortho_scale=width
    bpy.context.view_layer.update()


def skin_vertices(roots):
    deps=bpy.context.evaluated_depsgraph_get()
    for root in roots:
        for obj in root.children_recursive:
            if obj.type not in ('MESH','CURVE','FONT') or obj.hide_render:
                continue
            evaluated=obj.evaluated_get(deps)
            mesh=evaluated.to_mesh()
            for v in mesh.vertices:
                yield obj.name, evaluated.matrix_world@v.co
            evaluated.to_mesh_clear()



def collision_skin(roots):
    deps=bpy.context.evaluated_depsgraph_get()
    verts,triangles,labels=[],[],[]
    for root in roots:
        for obj in root.children_recursive:
            if obj.type not in ('MESH','CURVE','FONT') or obj.hide_render:
                continue
            evaluated=obj.evaluated_get(deps)
            mesh=evaluated.to_mesh()
            mesh.calc_loop_triangles()
            start=len(verts)
            verts.extend(evaluated.matrix_world@v.co for v in mesh.vertices)
            for tri in mesh.loop_triangles:
                triangles.append(tuple(start+k for k in tri.vertices))
                labels.append(obj.name)
            evaluated.to_mesh_clear()
    return verts,triangles,labels


def check_mover_path(hall,deck,truck,upper):
    parked,stat_tri,part=collision_skin((hall,deck))
    room=BVHTree.FromPolygons(parked,stat_tri,all_triangles=True)
    moving,tr_tri,hardware=collision_skin((truck,))
    def pass_at(vertices,indices,names,displacement):
        tree=BVHTree.FromPolygons([v+displacement for v in vertices],indices,all_triangles=True)
        for ia,ib in room.overlap(tree):
            raise ValueError(f"Transporter intersects {part[ia]} with {names[ib]}, offset {tuple(displacement)}")
    travel=abs(truck.location.y)
    steps=math.ceil(travel/.10)
    for i in range(steps+1):
        pass_at(moving,tr_tri,hardware,Vector((0,travel*i/steps,0)))
    # Check the final lift until the last centimetre before the mating faces engage.
    table,t_tri,t_parts=collision_skin((upper,))
    for i in range(1,11):
        pass_at(table,t_tri,t_parts,Vector((0,travel,(PICKUP-MOVER_FACE-.010)*i/10)))
    return steps+1

def measured(stairs,upper):
    hall,deck,truck=MODULES['hall'],MODULES['deck'],MODULES['mover']
    stairs.rotation_euler.x=math.radians(-125)
    bpy.context.view_layer.update()
    offset=Vector((hall.location.x,0,0))
    points=[(name,v-offset) for name,v in skin_vertices([hall,deck])]
    clear=(float('inf'),'',0)
    bins={}
    for name,p in points:
        r=p.xy.length
        z=p.z+PACK_RISE
        idx=math.floor(p.z/.12)
        bins[idx]=max(bins.get(idx,0),r)
        for (h0,r0),(h1,r1) in zip(SEA_PROPOSAL,SEA_PROPOSAL[1:]):
            if h0-1e-5<=z<=h1+1e-5:
                # The plotted profile follows the 32-sided shell's exterior.
                gap=(r0+(r1-r0)*(z-h0)/(h1-h0))*cos(pi/32)-.02-r
                clear=min(clear,(gap,name,z))
                break
        else:
            raise ValueError(f"{name} outside the axial cargo envelope at {z}")
    if clear[0]<.05:
        raise ValueError(f"Proposed shroud hits the packed room: {clear}")
    mv=[v-truck.location for _,v in skin_vertices([truck])]
    half_track=max(abs(v.x) for v in mv)
    # Check the swept full-width carriage against the actual lowered foot and engine meshes.
    obstructions=[abs(p.x) for name,p in points if p.z<max(v.z for v in mv)+.015
                  and (name.startswith(('Leveling shoe','Sliding piston','Jack cylinder','Spark / bare')))]
    aisle=2*min(obstructions)
    if aisle/2-half_track<.02:
        raise ValueError(f"Blocked mover approach: aisle {aisle}, half-track {half_track}")
    poses=check_mover_path(hall,deck,truck,upper)
    bare=[o for o in deck.children if o.name.startswith("Spark / bare mount")]
    if len(bare)!=4:
        raise ValueError("Expected four independent bare Spark assemblies")
    bell_floors=[]
    for engine in bare:
        mesh_names=[o.name for o in engine.children]
        if any(any(hide in n for hide in ("Shroud","LgMount","BoatTail")) for n in mesh_names):
            raise ValueError("Unexpected engine cover in review geometry")
        bell_floors.append(min((o.matrix_world@v.co).z for o in engine.children
                              if " / Bell" in o.name for v in o.data.vertices))
    if max(bell_floors)-min(bell_floors)>.001:
        raise ValueError("Different nozzle planes")
    sun=MODULES['tower']
    arrays=sum(o.name.startswith('OX-STAT / mast') for o in sun.children)
    if arrays!=36:
        raise ValueError(f"Expected 36 stock OX-STATs, got {arrays}")
    stairs.rotation_euler.x=0
    bpy.context.view_layer.update()
    step_vertices=list(skin_vertices([stairs]))
    bottom=min(v.z for _,v in step_vertices)
    tread_tops={}
    for name,v in step_vertices:
        if name.startswith("Perforated tread"):
            tread_tops[name]=max(tread_tops.get(name,0),v.z)
    if len(tread_tops)!=7:
        raise ValueError(f"Expected seven treads, found {len(tread_tops)}")
    if not .028 < bottom < .14:
        raise ValueError(f"Stair clearance at floor: {bottom:.3f} m")
    return dict(hall_diameter=HALL_RADIUS*2,stock_solar_panels=arrays,berth_height=PORT_Z,checked_approach_poses=poses,
                saturn=cargo_fairing(),current_sea=FAIRING_PROFILE,proposed_sea=SEA_PROPOSAL,
                cargo_bins=[[round(i*.12,3),round(r,4)] for i,r in sorted(bins.items())],pack_rise=PACK_RISE,
                widest_packed_diameter=2*max(v.xy.length for _,v in points),
                radial_clearance=clear[0],limiting_object=clear[1],limiting_height=clear[2],
                aisle_width=aisle,mover_width=2*half_track,nozzle_heights=bell_floors,
                pickup_stroke=PICKUP-MOVER_FACE,carry_lift=TRANSPORT_LIFT,lowest_stair=bottom,first_tread=min(tread_tops.values()))


def publish_editable(destination):
    """Keep the original authored surfaces and moving groups, with portable fitting references."""
    stocks = {"Clamp-O-Tron /": DOCK_MODEL, "Clamp-O-Tron Jr. /": JR_MODEL, "Spark /": SPARK,
              "Z-4K /":BANK_MODEL,"Rockomax adapter /": ADAPTER_MODEL,
              "OX-STAT /": PV_MODEL, "RoveMax M1": WHEEL_MODEL}
    expected = {"Spark /": 4, "OX-STAT /": 45, "RoveMax M1": 10, "Clamp-O-Tron Jr. /": 8,
                "Z-4K /":2,"Rockomax adapter /":1}
    counts = dict.fromkeys(stocks, 0)
    original = next(o for o in bpy.data.objects if o.name.startswith("Jamestown I •") and not o.parent)
    bpy.data.batch_remove(list(original.children_recursive))
    original["Editable Season 1 assembly"] = "//../../season-1/modular/jamestown.blend"
    for obj in [o for o in bpy.data.objects if o.type=="EMPTY" and o.parent]:
        prefix = next((name for name in stocks if obj.name.startswith(name)), None)
        if prefix is None:
            continue
        counts[prefix] += 1
        obj["KSP stock model"] = "Squad/Parts/" + stocks[prefix]
        obj.empty_display_type = "CIRCLE"
        obj.empty_display_size = .22
        bpy.data.batch_remove([c for c in obj.children_recursive if c.type=="MESH"])
    if any(counts[key]!=number for key,number in expected.items()) or counts["Clamp-O-Tron /"]<12:
        raise ValueError(f"Unexpected stock fittings in the expansion scene: {counts}")
    bpy.data.orphans_purge(do_recursive=True)
    for image in list(bpy.data.images):
        if image.name.startswith("Stock review ") or image.filepath.lower().endswith(".dds"):
            if image.users:
                raise ValueError("A shipped material still references "+image.name)
            bpy.data.images.remove(image)
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_as_mainfile(filepath=str(destination.resolve()),compress=True,relative_remap=False)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root",type=Path)
    parser.add_argument("--output",type=Path)
    parser.add_argument("--publish-editable",type=Path,help="From the opened review scene, save the distributable custom geometry")
    parser.add_argument("--scale",type=int,default=100)
    parser.add_argument("--device",choices=("CPU","METAL"),default="CPU")
    parser.add_argument("--shots",nargs="*")
    parser.add_argument("--save-editable",action="store_true",help="Save the editable file when rendering a subset of views")
    args=parser.parse_args(sys.argv[sys.argv.index("--")+1:])
    if args.publish_editable:
        publish_editable(args.publish_editable)
        return
    if not args.ksp_root or not args.output:
        parser.error("Rendering needs --ksp-root and --output")
    global GAME
    GAME=args.ksp_root.resolve()
    out=args.output.resolve()
    out.mkdir(parents=True,exist_ok=True)
    bpy.data.batch_remove(list(bpy.data.objects))
    bpy.data.orphans_purge(do_recursive=True)
    bpy.context.preferences.filepaths.save_version=0
    finishes()
    stairs,upper=map_modules()
    proposed_shroud()
    surface()
    scene=bpy.context.scene
    camera=setup(scene,args.device)
    scene.render.resolution_percentage=args.scale
    results=measured(stairs,upper)
    (out/"dimensions.json").write_text(json.dumps(results,indent=2)+"\n")
    print("MEASURED",json.dumps({k:v for k,v in results.items() if k not in ('cargo_bins','saturn','current_sea','proposed_sea')}),flush=True)
    base={"original","passage","hub","tower","bridge","hall","deck","lab","elbow","ground"}
    hx=MODULES['hall'].location.x
    nx=MODULES['hub'].location.x
    truck=MODULES['mover']

    def pose(carry=False,stowed=False,approach=False):
        for k in ("hall","deck"):
            MODULES[k].location.z=TRANSPORT_LIFT if carry else 0
        truck.location=(hx,0 if carry else -4.65 if approach else -6.0,0)
        upper.location.z=PICKUP-MOVER_FACE+TRANSPORT_LIFT if carry else 0
        stairs.rotation_euler.x=math.radians(-125) if (carry or stowed or approach) else 0
        bpy.context.view_layer.update()
        if carry:
            pa=PORTS[MODULES['deck'].name,"Pickup"][1]
            pb=PORTS[upper.name,"Lift"][1]
            if (MODULES['deck'].matrix_world@pa-upper.matrix_world@pb).length>.0001:
                raise ValueError("Transporter lift fails to meet the pickup port")
    def shot(name,visible,aim,eye,width,pixels):
        if args.shots is not None and name not in args.shots:
            return
        for key,root in MODULES.items():
            root.users_collection[0].hide_render=key not in visible
        camera_pose(scene,camera,aim,eye,width,pixels)
        scene.render.filepath=str(out/(name+".png"))
        bpy.ops.render.render(write_still=True)
        print("VIEW "+name,flush=True)
    pose()
    shot("jamestown",base,(7.97,.80,2.14),(-.24,-1,.37),25.7,(2160,1080))
    shot("plan",base,(8.20,.95,1.3),(0,-.10,1),25.4,(1920,1080))
    shot("power-hall",{"hall","deck","ground"},(hx,-.24,1.87),(4,-8,3.8),10.85,(1500,1000))
    shot("boarding",{"hall","deck","ground"},(hx,-2.75,1.49),(-4,-9,2.85),5.24,(1320,990))
    shot("transfer-passage",{"passage","ground"},(MODULES['passage'].location.x,0,1.58),(4,-8,3.0),6.55,(1320,870))
    shot("utility-junction",{"hub","tower","ground"},(nx,0,3.09),(4,-9,3.35),9.35,(1250,1120))
    shot("rear-lab",{"lab","elbow","ground"},(nx-2.60,3.90,1.64),(3.8,-7,4.1),9.5,(1410,900))
    shot("docking",{"original","passage","hub","tower","ground"},(HAB_PORT_X+.16,0,PORT_Z),(.55,-1,.42),4.4,(1320,900))
    MODULES["passage"].location.x += .90
    bpy.context.view_layer.update()
    shot("port-faces",{"original","passage","ground"},(HAB_PORT_X+.47,0,PORT_Z),(.42,-1,.29),4.4,(1320,900))
    MODULES["passage"].location.x -= .90
    bpy.context.view_layer.update()
    shot("engine-frame",{"deck"},(hx,0,.95),(1.9,-2.5,-8.6),11.55,(1500,1000))
    shot("spark-detail",{"deck"},(hx+2.33*cos(OUTRIGGERS[-1]),2.33*sin(OUTRIGGERS[-1]),.91),(1.25,-2.3,-1.7),2.53,(1320,900))
    shot("transporter",{"mover","ground"},(hx,-6,.62),(4,-7,3.7),5.28,(1320,880))
    pose(approach=True)
    shot("pickup-approach",{"hall","deck","mover","ground"},(hx,-1.93,1.51),(6,-8,2.9),10.80,(1500,940))
    pose(carry=True)
    shot("pickup",{"hall","deck","mover","ground"},(hx,-.12,1.62),(2.4,-8,1.20),8.35,(1500,940))
    shot("lift-detail",{"deck","mover","ground"},(hx,0,.82),(1.8,-8,1.53),6.65,(1500,830))
    pose(stowed=True)
    for k in ("hall","deck"):
        MODULES[k].location.z=PACK_RISE
    shot("packed-hall",{"hall","deck","shroud","ground"},(hx,0,3.8),(3,-12,3.5),12.8,(1500,1250))
    pose()
    for key,root in MODULES.items():
        root.users_collection[0].hide_render = key not in base
    camera_pose(scene,camera,(7.97,.80,2.14),(-.24,-1,.37),25.7,(2160,1080))
    if args.shots is None or args.save_editable:
        # Keep the working file self-contained, including original stock texture pixels.
        for im in bpy.data.images:
            if im.name.startswith("Stock review ") and im.has_data and not im.packed_file:
                im.pack()
        for key,root in MODULES.items():
            root.users_collection[0].hide_viewport=key not in base
            if key in base:
                for obj in root.children_recursive:
                    if obj.hide_render:
                        obj.hide_set(True)
        for screen in bpy.data.screens:
            for area in screen.areas:
                if area.type=='VIEW_3D':
                    space=area.spaces.active
                    space.region_3d.view_perspective='CAMERA'
                    space.shading.color_type='MATERIAL'
                    space.overlay.show_overlays=False
        bpy.ops.wm.save_as_mainfile(filepath=str(out/"Jamestown expansion.blend"),compress=True)
    print("Expansion appearance review complete",flush=True)


if __name__=="__main__":
    main()
