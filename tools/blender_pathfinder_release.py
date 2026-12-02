"""Editable, flight-size review of Pathfinder's tail, markings, carrier and release geometry."""
import argparse
import json
import math
import sys
import tempfile
from pathlib import Path

import bpy
import bmesh
from mathutils import Quaternion, Vector
from mathutils.bvhtree import BVHTree

sys.path.insert(0,str(Path(__file__).resolve().parent))
import blender_jamestown_expansion as art
from blender_season2 import assembly, bay_pose, check_pathfinder_bay, check_pathfinder_nozzles, leg_pose, strip_nnn
from models import PAINT, Surface, finish_model, node
from pathfinder_models import CARRIER_STATIONS, STATIONS, carrier_body, orbiter, section_power
from season2_fleet import load_configs, pathfinder
from season2_models import airfoil, orbital_drive, reflected_wing, smooth_skin
from season2_review_index import AIRCRAFT_GALLERY, publish_aircraft_review
import season2_hardware as hw
import blender_aircraft_dimensions as dims

V=Vector
RAD=math.radians
INCIDENCE=6
RELEASE_RISE=5.1
ORIGIN=V((0,-1.50,-3.07))
MOUNT=V((0,1.65,-.225))
PITCH=Quaternion((1,0,0),RAD(INCIDENCE))
RUDDERS=[]
FACES=[]
MAT=art.MATERIALS


def flight_finishes():
    art.finishes()
    colors={"ivory":("c6c7bf",.32,.44),"white":("e8e4d8",.14,.47),"ink":("232629",.12,.62),
            "glass":("233740",.46,.17),"gasket":("343739",.19,.67),"alloy":("929d9e",.6,.38),
            "steel":("6f797b",.48,.45),"red":("a45045",.12,.57),"solar":("344857",.22,.50)}
    for n,rgb in PAINT.items():
        key="Airframe "+n
        hexcolor,metal,rough=colors.get(n,(''.join(f'{c:02x}' for c in rgb),.25,.48))
        MAT[key]=art.make_mat(key,hexcolor,metal,rough)
    for n in ("white","ivory","ink","alloy"):
        art.finish_surface(MAT["Airframe "+n],False)
    tile=MAT["Airframe ink"]
    nodes,links=tile.node_tree.nodes,tile.node_tree.links
    bs=nodes.get("Principled BSDF")
    bs.inputs["Specular"].default_value=.15
    bs.inputs["Metallic"].default_value=.018
    bs.inputs["Roughness"].default_value=.76
    coord=nodes.new("ShaderNodeTexCoord")
    axes=nodes.new("ShaderNodeSeparateXYZ"); links.new(coord.outputs['Object'],axes.inputs[0])
    tangent=nodes.new("ShaderNodeVectorMath");tangent.operation='DOT_PRODUCT'
    links.new(coord.outputs['Object'],tangent.inputs[0]);tangent.inputs[1].default_value=(.707,.707,0)
    mapped=nodes.new("ShaderNodeCombineXYZ")
    links.new(axes.outputs['Z'],mapped.inputs[0]);links.new(tangent.outputs['Value'],mapped.inputs[1])
    bricks=nodes.new("ShaderNodeTexBrick");links.new(mapped.outputs[0],bricks.inputs["Vector"])
    for key,value in (("Scale",1),("Brick Width",.107),("Row Height",.073),("Mortar Size",.0012),("Mortar Smooth",.80)):
        bricks.inputs[key].default_value=value
    for key,color in (("Color1","292c2d"),("Color2","363839"),("Mortar","454644")):
        bricks.inputs[key].default_value=(*art.linear(color),1)
    links.new(bricks.outputs['Color'],bs.inputs['Base Color'])
    MAT["Flag white"]=art.make_mat("Flag white","e2dfd3",.1,.55)
    MAT["Marking ink"]=art.make_mat("Printed airframe markings","202528",.05,.51)
    MAT["Flag blue"]=art.make_mat("Flag blue","304561",.08,.54)
    MAT["Face seam"]=art.make_mat("Airframe seam","8b8b83",.1,.57)
    MAT["Intake graphite"]=art.make_mat("Intake centerbody","77777a",.70,.25)
    MAT["Carrier windshield"]=art.make_mat("Carrier windshield","3c484d",.32,.19)
    MAT["Carrier side glass"]=art.make_mat("Carrier side glazing","27343a",.32,.19)
    MAT["Carrier enamel"]=art.make_mat("C-5 upper fuselage enamel","dcdfd9",.08,.48)
    MAT["Carrier lower hull"]=art.make_mat("C-5 lower fuselage enamel","89989e",.15,.54)
    MAT["Carrier stripe"]=art.make_mat("C-5 blue waterline","222d36",.07,.56)
    MAT["Service placard"]=art.make_mat("C-5 service placard","c6aa57",.06,.58)


def paint_native(obj):
    if obj.name.startswith("Exterior ") and any(n in obj.name for n in ("window","windshield")):
        obj.visible_shadow=False
    for slot in obj.material_slots:
        m=slot.material
        if m and m.name.startswith("Review ") and "Airframe "+m.name[7:] in MAT:
            slot.link='OBJECT'
            finish="Airframe "+m.name[7:]
            if "intake centerbody" in obj.name and m.name=="Review nozzle":
                finish="Intake graphite"
            elif obj.name.startswith("Exterior carrier ") and m.name=="Review glass":
                finish="Carrier windshield" if "windshield" in obj.name else "Carrier side glass"
            elif obj.parent and strip_nnn(obj.parent.name)==hw.CARRIER and strip_nnn(obj.name)=="Exterior":
                finish={"Review ink":"Carrier stripe","Review steel":"Carrier lower hull",
                        "Review ivory":"Carrier enamel"}.get(m.name,finish)
            slot.material=MAT[finish]


def put(root,parent):
    for obj in [root,*root.children_recursive]:
        for c in list(obj.users_collection):
            c.objects.unlink(obj)
        parent.users_collection[0].objects.link(obj)
    root.parent=parent


def plate(parent,label,points,material):
    m=bpy.data.meshes.new(label)
    m.from_pydata(points,[],[tuple(range(len(points)))])
    m.update()
    return art.new_obj(label,m,parent,material)


def station_side(sta,y,z):
    a,b=next((a,b) for a,b in zip(sta,sta[1:]) if a[0]<=y<=b[0])
    f=(y-a[0])/(b[0]-a[0])
    w,h,offset=[a[i]+f*(b[i]-a[i]) for i in (1,2,3)]
    power=section_power(y) if sta is STATIONS else 2
    return w*max(0,1-abs((z+offset)/h)**power)**(1/power)


def painted_letters(parent, text, size, project, *, width=1., shear=0.):
    font = bpy.data.curves.new(text, 'FONT')
    font.body, font.size, font.align_x, font.align_y = text, size, 'CENTER', 'CENTER'
    font.shear = shear
    source = art.new_obj(text, font, parent)
    bpy.context.view_layer.update()
    mesh = bpy.data.meshes.new_from_object(source.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    bpy.data.objects.remove(source, do_unlink=True)
    # Subdivide before projection so long glyph strokes follow changes of
    # camber instead of cutting through the wing or cheek between vertices.
    tessellation = bmesh.new()
    tessellation.from_mesh(mesh)
    bmesh.ops.triangulate(tessellation, faces=list(tessellation.faces))
    bmesh.ops.subdivide_edges(tessellation, edges=list(tessellation.edges), cuts=3, use_grid_fill=True)
    tessellation.to_mesh(mesh)
    tessellation.free()
    for vertex in mesh.vertices:
        vertex.co = project(vertex.co.x * width, vertex.co.y)
    mesh.update()
    lettering = art.new_obj(text, mesh, parent, "Marking ink")
    lettering.visible_shadow = False
    return lettering


def curved_letters(parent, side, stations, text, cy, cz, size, *, width=1., shear=0.):
    def on_skin(right, up):
        y, z = cy + side * right, cz + up
        return (side * (station_side(stations, y, z) + .008), y, z)
    return painted_letters(parent, text, size, on_skin, width=width, shear=shear)


def flag_and_name(parent, side):
    # The canton faces the nose on both sides. Each color has its own area
    # so the blue field and the white stars stay sharp under oblique lighting.
    width, height = .342, .180
    stripe = height / 13
    canton = .40 * width
    def point(aft, down, relief=0.):
        y, z = 1.42 - aft, .305 - down
        return (side * (station_side(STATIONS, y, z) + .008 + relief), y, z)
    def rectangle(label, x0, y0, x1, y1, material):
        pts = [point(x, y) for x, y in ((x0,y0),(x1,y0),(x1,y1),(x0,y1))]
        patch = plate(parent, label, pts if side > 0 else pts[::-1], material)
        patch.visible_shadow = False
    for row in range(13):
        rectangle("Flag stripe", canton if row < 7 else 0, row * stripe,
                  width, (row + 1) * stripe, "Airframe red" if row % 2 == 0 else "Flag white")
    rectangle("Flag canton", 0, 0, canton, 7 * stripe, "Flag blue")
    for row in range(9):
        for col in range(6 - row % 2):
            x = canton * (col + .5 + .5 * (row % 2)) / 6
            y = (row + 1) * 7 * stripe / 10
            star = []
            for n in range(10):
                theta = n * math.pi / 5
                radius = (.030 if n % 2 == 0 else .012) * height
                star.append(point(x + radius * math.sin(theta), y - radius * math.cos(theta), .0015))
            patch = plate(parent, "Flag star", star if side > 0 else star[::-1], "Flag white")
            patch.visible_shadow = False
    curved_letters(parent, side, STATIONS, "United States", .50, .212, .216, width=.85)
    curved_letters(parent, side, STATIONS, "Pathfinder", 2.14, .250, .130, width=.87, shear=.10)
    curved_letters(parent, side, STATIONS, "NASA", -2.52, .164, .147, width=.92)


def wing_letters(orb, part):
    # Place both wordmarks upright in the dorsal plan view, directly on the
    # cambered skin of the actual port or starboard wing.
    vertices, triangles, _ = art.collision_skin((part,))
    wing = BVHTree.FromPolygons(vertices, triangles, all_triangles=True)
    x_center = part.matrix_world.translation.x + (1.45 if part.matrix_world.translation.x > 0 else -1.45)
    def word(text, y_center, size):
        def on_wing(right, up):
            x, y = x_center + right, y_center + up
            hit = wing.ray_cast(V((x, y, 2)), V((0, 0, -1)))[0]
            if hit is None:
                raise ValueError(f"Wing marking {text!r} extends beyond the skin at {x:.2f}, {y:.2f}")
            return (x, y, hit.z + .004)
        painted_letters(orb, text, size, on_wing)
    word("NASA", -1.94, .36)
    word("Pathfinder", -2.20, .187)


def loft(parent,name,ribs,vertical,moving=False):
    # Each rib defines lateral station, height, leading edge, aft edge and half-thickness.
    direction=V((1,0,0) if vertical else (0,0,1))
    u=(0,.061,.14,.42,1) if not moving else (0,.12,.70,1)
    h=(.13,.77,1,.80,.14) if not moving else (.23,.66,.48,.12)
    verts=[]; faces=[]; mats=[]
    for x,z,fore,aft,thick in ribs:
        for sign,seq in ((1,range(len(u))),(-1,reversed(range(len(u))))):
            for i in seq:
                verts.append(V((x,fore+(aft-fore)*u[i],z))+direction*sign*thick*h[i])
    n=2*len(u)
    for j in range(len(ribs)-1):
        for i in range(n):
            faces.append((j*n+i,j*n+(i+1)%n,(j+1)*n+(i+1)%n,(j+1)*n+i))
            leading=(i in (0,n-2,n-1)) and not moving
            cap=(vertical and j==len(ribs)-2)
            mats.append(1 if leading or cap else 2 if moving and i in (len(u)-1,n-1) else 0)
    faces += [tuple(reversed(range(n))),tuple((len(ribs)-1)*n+i for i in range(n))]
    mats += [2,1 if vertical else 0]
    m=bpy.data.meshes.new(name)
    m.from_pydata(verts,[],faces);m.update()
    for mat in ("Airframe white" if vertical else "Airframe ivory","Airframe ink","Airframe steel"):
        m.materials.append(MAT[mat])
    for p,k in zip(m.polygons,mats):
        p.material_index=k
    return art.new_obj(name,m,parent)


def surface_group(parent,name,start,end,vertical,hinge=.70,control="rudder"):
    # Linear hinge runs continuously to the tip, with a separate moving mesh.
    fixed=[];blade=[]
    for t in (0,.12,.68,.966,1):
        x,z,fore,aft,h=[a+t*(b-a) for a,b in zip(start,end)]
        y=fore+(aft-fore)*hinge
        fixed.append((x,z,fore,y+.008,h))
        blade.append((x,z,y-.010,aft,h*.78))
    foil=loft(parent,name,fixed,vertical)
    fin=loft(parent,name+" "+control,blade,vertical,True)
    p0=V((fixed[0][0],fixed[0][3]-.008,fixed[0][1]))
    p1=V((fixed[-1][0],fixed[-1][3]-.008,fixed[-1][1]))
    axis=(p1-p0).normalized()
    pivot=art.child(parent,name+" "+control+" hinge",p0)
    pivot.rotation_mode='QUATERNION'
    fin.parent=pivot
    fin.location=-p0
    for t in (.15,.58,.90):
        p=p0.lerp(p1,t)
        art.rod(parent,name+" hinge bearing",p-axis*.039,p+axis*.039,.023,"Airframe steel",10)
    pivot["axis"]=tuple(axis)
    pivot["control"]=control
    RUDDERS.append((name,pivot,axis,control))
    return foil,fin


def refit_control_axes():
    """Keep the saved control axes on the hinges after resizing and sweeping the wings."""
    for i,(name,pivot,old_axis,control) in enumerate(RUDDERS):
        if control=="spoiler":
            panel=pivot.children[0]
            start,end=(panel.matrix_world@panel.data.vertices[j].co for j in (0,1))
        else:
            bearings=sorted((o for o in pivot.parent.children if o.name.startswith(name+" hinge bearing")),
                            key=lambda o:o.name)
            if len(bearings)!=3:raise ValueError(f"{name} requires its three hinge bearings")
            start,end=(bearings[j].matrix_world.translation for j in (0,-1))
        local=pivot.matrix_world.inverted()
        axis=(local@end-local@start).normalized()
        if axis.dot(old_axis)<0:axis.negate()
        pivot["axis"]=tuple(axis)
        RUDDERS[i]=(name,pivot,axis,control)


def aircraft(game,work):
    configs=load_configs(game)
    for kind in hw.AIRFRAMES:
        configs[kind]=hw.part_definition(hw.CATALOG[kind],authoring=True)
    configs[hw.CARRIER_JET]=hw.carrier_turbofan(configs["turboFanSize2"],authoring=True)
    draft=work/(hw.PLANE+".mu")
    raw,root=Surface(),node(hw.PLANE)
    orbiter(raw,root,markings=False,square=True)
    smooth_skin(raw.mesh)
    finish_model(root,raw).write(draft)
    model_files={hw.PLANE:draft}
    shell,carrier_root=Surface(),node(hw.CARRIER)
    carrier_body(shell,carrier_root,markings=False,c5_well=True)
    smooth_skin(shell.mesh)
    model_files[hw.CARRIER]=work/(hw.CARRIER+".mu")
    finish_model(carrier_root,shell).write(model_files[hw.CARRIER])
    drive, drive_root = Surface(), node(hw.DRIVE)
    orbital_drive(drive, drive_root, hw.CATALOG[hw.DRIVE])
    smooth_skin(drive.mesh)
    model_files[hw.DRIVE] = work / (hw.DRIVE + ".mu")
    finish_model(drive_root, drive).write(model_files[hw.DRIVE])
    for kind in (hw.WING,hw.RIGHT_WING,hw.BIGWING,hw.RIGHT_MAINPLANE,hw.FIN):
        wing, wing_root = Surface(), node(kind)
        if kind in (hw.WING,hw.BIGWING,hw.FIN):
            airfoil(wing, wing_root, hw.CATALOG[kind])
        else:
            reflected_wing(wing,wing_root,hw.WING if kind==hw.RIGHT_WING else hw.BIGWING)
        model_files[kind] = work / (kind + ".mu")
        finish_model(wing_root, wing).write(model_files[kind])
    orientation=Quaternion((1,0,0),-math.pi/2)
    for cargo in (hw.DEPOT,hw.STATION):
        check_entries=assembly(pathfinder(configs,cargo=cargo,square_body=True),game,orientation,model_overrides=model_files)
        check_pathfinder_bay(check_entries,model_files)
        for _,check_root in check_entries:
            bpy.data.batch_remove([check_root,*check_root.children_recursive])
    craft=pathfinder(configs,True,square_body=True)
    orb=art.module("pf","OV-201 Pathfinder")
    carrier=art.module("sca","Shuttle carrier")
    cradle=art.module("cradle","Three-point dorsal release cradle")
    entries=assembly(craft,game,orientation,model_overrides=model_files)
    check_pathfinder_bay(entries,model_files)
    check_pathfinder_nozzles(entries)
    leg_pose(entries,False,"GearSmall")
    leg_pose(entries,False,"SmallGearBay")
    carrier_idx=next(i for i,(p,_) in enumerate(entries) if p.name==hw.CARRIER)
    for i,(ref,part) in enumerate(entries):
        name=ref.name
        if name in (hw.FIN,hw.RELEASE):
            for o in [*reversed(part.children_recursive),part]:
                bpy.data.objects.remove(o,do_unlink=True)
            continue
        parent=carrier if i>=carrier_idx else orb
        put(part,parent)
        if name in (hw.WING, hw.RIGHT_WING):
            wing_letters(orb, part)
        for o in part.children_recursive:
            if o.type=='MESH':
                paint_native(o)
                if name in ("SmallGearBay","GearSmall") and strip_nnn(o.name) in ("BayDoor1","BayDoor2"):
                    # Preserve the stock door structure and its hinges. Its
                    # outer skin shares the finish of the fuselage it closes.
                    exterior=MAT["Airframe ink" if name=="SmallGearBay" else "Airframe alloy"]
                    o.data.materials.append(exterior)
                    transform=o.matrix_world.to_3x3().inverted().transposed()
                    for face in o.data.polygons:
                        if (transform@face.normal).normalized().z<-.35:
                            face.material_index=len(o.data.materials)-1
            if o.type=='LIGHT':
                o.hide_render=True
    for s,tag in ((-1,"Port"),(1,"Starboard")):
        flag_and_name(orb,s)
        surface_group(orb,tag+" wingtip fin",
              (s*4.415,-.036,-2.31,-3.70,.049),(s*5.22,1.99,-3.74,-4.24,.024),True,.70)
    tail=art.child(carrier,"C-5 carrier T-tail",ORIGIN)
    surface_group(tail,"Center carrier fin",(0,.84,-5.27,-8.70,.117),(0,3.98,-7.53,-9.075,.046),True,.70)
    bpy.context.view_layer.update()
    fin_skin=dims.tree(tail)
    for sign in (-1,1):
        def on_fin(y,z):
            point=fin_skin.ray_cast(ORIGIN+V((sign*2,y,z)),V((-sign,0,0)),3)[0]
            if point is None:raise ValueError("Carrier fin marking extends off the airfoil")
            return (point.x+sign*.003,y,z)
        painted_letters(tail,"NASA",.31,lambda x,z:on_fin(-7.65+sign*x,2.46+z),width=.82,shear=.09)
        path=[]
        for i in range(49):
            t=math.tau*i/48
            path.append(on_fin(-7.65+.37*math.cos(t)+.15*math.sin(t),2.57+.39*math.sin(t)))
        art.line(tail,"NASA orbital marking",path,.007,"Airframe steel")
        for row in range(13):
            y,z=-7.65,3.41-row*.013
            start=y-.116 if row<7 else y
            points=[on_fin(a,b) for a,b in ((start,z),(y-.31,z),(y-.31,z-.013),(start,z-.013))]
            plate(tail,"Tail flag stripe",points,"Airframe red" if row%2==0 else "Flag white")
        plate(tail,"Tail flag canton",[on_fin(y,z) for y,z in
              ((-7.65,3.41),(-7.766,3.41),(-7.766,3.319),(-7.65,3.319))],"Flag blue")
    for s in (-1,1):
        fillet=[(s*.23,-4.75,.95),(s*.058,-6.42,1.99),(s*.05,-7.32,1.33),(s*.24,-7.00,1.04)]
        plate(tail,"Dorsal fin fillet",fillet,"Airframe ivory")
    for s,tag in ((-1,"Port"),(1,"Starboard")):
        curved_letters(tail,s,CARRIER_STATIONS,"807A9",5.64,.52,.117)
        def shell_point(y,z):
            return V((s*(station_side(CARRIER_STATIONS,y,z)+.0075),y,z))
        def seam(name, corners, radius):
            points=[]
            for (y,z),(next_y,next_z) in zip(corners,corners[1:]):
                steps=max(1,math.ceil(math.hypot(next_y-y,next_z-z)/.035))
                points.extend(shell_point(y+(next_y-y)*i/steps,z+(next_z-z)*i/steps) for i in range(steps))
            art.line(tail,name,[*points,shell_point(*corners[-1])],radius,"Airframe steel")
        corners=((5.56,.74),(5.72,.74),(5.72,.85),(5.56,.85))
        plate(tail,"Forward service placard",[shell_point(y,z) for y,z in corners],"Service placard")
        seam("Crew door trim",((4.87,.37),(4.87,.95),(4.91,1.01),(5.14,1.01),(5.18,.96),
                               (5.18,.37),(5.14,.33),(4.91,.33),(4.87,.37)),.005)
        seam("Aft cargo-door seam",((-6.64,.12),(-6.40,-.26),(-5.90,-.43),(-4.86,-.52),(-4.76,-.38)),.010)
        surface_group(tail,tag+" horizontal stabilizer",(s*.005,3.89,-7.38,-9.05,.113),
                      (s*3.47,3.97,-8.33,-9.28,.042),False,.72,"elevator")
    # Hinged lift dumpers on top of the main wings. Geometry follows their actual incidence.
    for s in (-1,1):
        host=next(root for ref,root in entries[carrier_idx:] if ref.name==(hw.BIGWING if s<0 else hw.RIGHT_MAINPLANE))
        for inner,outer in ((1.72,3.00),(3.10,4.35)):
            knots=((0,3.15,-2.47,.22),(2.86,2.12,-2.43,.17),(5.85,.29,-2.28,.105),(8.3,-1.16,-2.12,.038))
            def spot(span,fraction):
                a,b=next((a,b) for a,b in zip(knots,knots[1:]) if a[0]<=span<=b[0])
                t=(span-a[0])/(b[0]-a[0])
                lead,back,h=[a[i]+(b[i]-a[i])*t for i in (1,2,3)]
                frac=(1-fraction)
                height=h*(1 if frac>=.5 else .33+1.34*frac)
                return V((s*span,-height-.012,lead*(1-fraction)+back*fraction))
            pts=[spot(inner,.53),spot(outer,.53),spot(outer,.74),spot(inner,.74)]
            p0,p1=pts[:2];axis=(p1-p0).normalized()
            panel=plate(host,"Carrier wing spoiler",pts,"Airframe alloy")
            pivot=art.child(host,"Spoiler hinge",p0)
            pivot.rotation_mode='QUATERNION'
            panel.parent=pivot;panel.location=-p0
            RUDDERS.append(("Spoiler",pivot,axis*s,"spoiler"))
    orb.location=MOUNT;orb.rotation_mode='QUATERNION';orb.rotation_quaternion=PITCH
    bay=next(entry for entry in entries if entry[0].name==hw.PLANE)
    landing_parts=[entry for entry in entries if entry[0].name in (hw.PLANE,hw.CARRIER,"SmallGearBay","GearSmall")]
    return orb,carrier,cradle,bay,entries[:carrier_idx],landing_parts,model_files


def check_exterior(orb, carrier, entries):
    visible = [obj for obj in orb.children_recursive if obj.type == "MESH" and not obj.hide_render]
    named = {strip_nnn(obj.name) for obj in visible}
    windows = {f"Exterior {side} {pane}" for side in ("port","starboard")
               for pane in ("windshield","quarter window","side window")}
    if not windows <= named or sum(strip_nnn(obj.name) in windows for obj in visible) != 6:
        raise ValueError("Expected a forward, quarter and side pane on each side of the flight deck")
    carrier_windows=sorted(strip_nnn(obj.name) for obj in carrier.children_recursive
                          if obj.type=="MESH" and not obj.hide_render and ("window" in obj.name or "windshield" in obj.name))
    if carrier_windows!=sorted(name.replace("Exterior ","Exterior carrier ") for name in windows):
        raise ValueError(f"Unexpected carrier cockpit glazing: {carrier_windows}")
    fins = [obj for obj in visible if "dorsal" in obj.name.lower()]
    if len(fins) != 1 or strip_nnn(fins[0].name) != "Exterior dorsal fin":
        raise ValueError(f"Expected one centerline fin: {[obj.name for obj in fins]}")
    hatches = [obj for obj in visible if "hatch" in obj.name.lower()]
    if len(hatches) != 1 or strip_nnn(hatches[0].name) != "Exterior port crew hatch seam":
        raise ValueError(f"Expected one flush crew hatch: {[obj.name for obj in hatches]}")
    verts, faces, labels = art.collision_skin((orb,))
    skin = BVHTree.FromPolygons(verts, faces, all_triangles=True)
    forward=orb.matrix_world.to_quaternion()@V((0,1,0))
    for tag in ("port","starboard"):
        center=next(obj for obj in visible if strip_nnn(obj.name)==f"Exterior {tag} intake centerbody")
        nose=max((center.matrix_world@v.co for v in center.data.vertices),key=lambda p:p.dot(forward))
        _,_,face,_=skin.ray_cast(nose+forward,-forward,1.02)
        if face is None or labels[face]!=center.name:
            raise ValueError(f"{tag} intake centerbody is masked from the front")
        entry=next(obj for obj in orb.children_recursive if strip_nnn(obj.name)=="intake"+tag.capitalize())
        position=entry.matrix_world.translation
        if skin.ray_cast(position+forward*.01,forward,1.5)[0] is not None:
            raise ValueError(f"The outer channel of the {tag} inlet is obstructed")
    hatch = hatches[0]
    towards_port = orb.matrix_world.to_quaternion() @ V((-1,0,0))
    for vertex in hatch.data.vertices:
        point = hatch.matrix_world @ vertex.co
        hit, _, face, _ = skin.ray_cast(point + 2*towards_port, -towards_port, 2.03)
        if hit is None or (hit-point).length > .012:
            obstruction = labels[face] if face is not None else "no surface"
            raise ValueError(f"Port crew hatch is obstructed by {obstruction}")
    local = orb.matrix_world.inverted()
    def tree(part):
        vs, fs, _ = art.collision_skin((part,))
        return BVHTree.FromPolygons([local@v for v in vs],fs,all_triangles=True)
    body = tree(next(part for ref,part in entries if ref.name == hw.PLANE))
    drive = tree(next(part for ref,part in entries if ref.name == hw.DRIVE))
    def belly_height(mesh,x,y):
        hit,_,_,_ = mesh.ray_cast(V((x,y,-3)),V((0,0,1)),4)
        if hit is None:
            raise ValueError(f"No belly skin at {x}, {y}")
        return hit.z
    joint = STATIONS[0][0]
    step = max(abs(belly_height(body,x/100,joint+.001)-belly_height(drive,x/100,joint-.001))
               for x in range(-88,89,2))
    if step > .004:
        raise ValueError(f"Aft fuselage has a {step:.4f} m step at the drive")
    engine = next(part for ref,part in entries if ref.name.startswith(hw.DRIVE+" /") and "LV-N" in ref.stock)
    for _,world in art.skin_vertices((engine,)):
        v = local@world
        if -5.51 <= v.y <= -4.25 and v.z < -.48:
            cover = drive if v.y < joint else body
            if v.z-belly_height(cover,v.x,v.y) < .002:
                raise ValueError(f"Stock engine plumbing protrudes through the aft tiles at {tuple(v)}")
    port_wing = next(part for ref,part in entries if ref.name == hw.WING)
    wing_front = max((local@p).y for _,p in art.skin_vertices((port_wing,)))
    seam_aft = min((local@hatch.matrix_world@v.co).y for v in hatch.data.vertices)
    if seam_aft-wing_front < .25:
        raise ValueError("Wing root is too close to the aft edge of the crew hatch")
    print(f"Verified six panes, one dorsal fin, {seam_aft-wing_front:.3f} m between hatch and wing, "
          f"and {step:.4f} m aft belly step",flush=True)
    return dict(cockpit_panes=6,carrier_cockpit_panes=len(carrier_windows),hatch_wing_clearance=round(seam_aft-wing_front,3),
                aft_belly_step=round(step,5))


def geometry_check(orb,carrier,cradle):
    # Sample actual render triangles. Lower and upper aircraft are separate rigid bodies.
    for n,p,axis,c in RUDDERS:
        if c=="spoiler":
            p.rotation_quaternion=Quaternion(axis,RAD(-33))
    bpy.context.view_layer.update()
    low,lt,ln=art.collision_skin((carrier,cradle))
    lower=BVHTree.FromPolygons(low,lt,all_triangles=True)
    full,ot,on=art.collision_skin((orb,))
    rest=[PITCH.inverted()@(v-MOUNT) for v in full]
    # The outer mould line encloses the bay load. Only exterior vertices can hit the carrier.
    tail_indices=[i for i,n in enumerate(ln) if "stabilizer" in n or "carrier fin" in n]
    tail=BVHTree.FromPolygons(low,[lt[i] for i in tail_indices],all_triangles=True)
    joins=0
    for i in range(17):
        t=i/16
        for sign in (-1,0,1):
            rel=V((sign*.60*t,-3.5*t*t,RELEASE_RISE*t))
            orient=Quaternion((0,0,1),RAD(sign*5*t))@Quaternion((0,1,0),RAD(sign*6*t))@Quaternion((1,0,0),RAD(6+sign*3*t))
            v=[MOUNT+rel+orient@p for p in rest]
            upper=BVHTree.FromPolygons(v,ot,all_triangles=True)
            for x,y in upper.overlap(lower):
                if i==0 and any(word in ln[y] for word in ("release shoe","strut","socket")):
                    continue
                raise ValueError(f"Release overlap at {i}/16, lateral case {sign}: {on[x]} / {ln[y]}")
            joins+=1
    # Repeat the tail pass with no relative climb. This is a geometric drift case, not a flight prediction.
    def drift_hits(aft):
        tree=BVHTree.FromPolygons([p+V((0,-aft,0)) for p in full],ot,all_triangles=True)
        return bool(tree.overlap(tail))
    last_clear=0.
    first_contact=None
    for i in range(1,65):
        aft=i*.125
        if drift_hits(aft):
            first_contact=aft
            break
        last_clear=aft
    if first_contact is None:
        raise ValueError("The negative-control drift did not reach the carrier T-tail")
    for _ in range(8):
        mid=(last_clear+first_contact)/2
        if drift_hits(mid): first_contact=mid
        else: last_clear=mid
    for _,p,axis,c in RUDDERS:
        p.rotation_quaternion=Quaternion()
    tip=[rest[k].z for tri,name in zip(ot,on) if "Port wingtip fin" in name for k in tri]
    return dict(incidence=INCIDENCE,combined_poses=joins,input_bay_poses=195,
                drift_contact=first_contact,wingtip_rise=round((max(tip)-min(tip))*dims.UNIT,3))



def exhaust_inspection(orb,carrier,cradle):
    lo,tri,_=art.collision_skin((carrier,cradle))
    lower=BVHTree.FromPolygons(lo,tri,all_triangles=True)
    nozzles=[obj for obj in orb.children_recursive if strip_nnn(obj.name)=="jetThrust"]
    if len(nozzles)!=2:
        raise ValueError(f"Expected two shoulder jets, found {len(nozzles)}")
    aids=art.module("outlets","Jet axes • geometric inspection")
    axes=[]
    for nozzle in nozzles:
        center=nozzle.matrix_world.translation.copy()
        q=nozzle.matrix_world.to_quaternion()
        axis=q@V((0,1,0))
        if axis.dot(V((0,-1,0)))<.97:
            raise ValueError(f"Unexpected jet direction {axis[:]}")
        axes.append((center,axis,q))
        tip=center+axis*5.0
        art.rod(aids,"Shoulder jet axis",center,tip,.016,"Ochre",8)
        for k in range(8):
            a=k*math.tau/8
            radius=q@V((math.sin(a),0,math.cos(a)))
            art.line(aids,"Inspection cone",[center+radius*.27,tip+radius*(.27+5*math.tan(RAD(7)))],.011,"Ochre")
    def strikes(c,axis,q,shift):
        rings=[[c+shift+axis*d+(q@V((math.sin(a*math.tau/48),0,math.cos(a*math.tau/48))))
                *(.27+d*math.tan(RAD(7))) for a in range(48)] for d in (0,5)]
        faces=[(i,(i+1)%48,(i+1)%48+48,i+48) for i in range(48)]+[tuple(range(47,-1,-1)),tuple(range(48,96))]
        cone=BVHTree.FromPolygons(rings[0]+rings[1],faces)
        if cone.overlap(lower):return True
        for v in lo:
            dv=v-c-shift
            along=dv.dot(axis)
            if 0<along<5 and (dv-axis*along).length<.27+along*math.tan(RAD(7)):
                return True
        return False
    last_hit=-1
    for i in range(81):
        t=i/80
        if any(strikes(c,ax,q,V((0,-3.5*t*t,RELEASE_RISE*t))) for c,ax,q in axes):last_hit=i
    if last_hit>=80:raise ValueError("Jet exhaust still crosses the carrier in the flyaway pose")
    pos=(last_hit+1)/80
    return dict(cone_length=5*dims.UNIT,half_angle=7,last_clear_rise=round(RELEASE_RISE*pos*dims.UNIT,3),last_clear_drift=round(3.5*pos*pos*dims.UNIT,3))


def sky(scene):
    nodes=scene.world.node_tree.nodes; links=scene.world.node_tree.links
    camera_background=next(n for n in nodes if n.type=='BACKGROUND' and n.name!='Background')
    coord=nodes.new("ShaderNodeTexCoord")
    xyz=nodes.new("ShaderNodeSeparateXYZ"); links.new(coord.outputs['Window'],xyz.inputs[0])
    ramp=nodes.new("ShaderNodeValToRGB")
    ramp.color_ramp.elements[0].color=(*art.linear("9bb3bc"),1)
    ramp.color_ramp.elements[1].color=(*art.linear("4a6474"),1)
    links.new(xyz.outputs['Y'],ramp.inputs['Fac']); links.new(ramp.outputs['Color'],camera_background.inputs['Color'])
    camera_background.inputs['Strength'].default_value=.94
    # Give curved metal and flat glazing a bright sky above a dark horizon.
    # The overhead half of the cone reflects the sky right down to its point.
    direction=nodes.new("ShaderNodeSeparateXYZ");links.new(coord.outputs['Normal'],direction.inputs[0])
    horizon=nodes.new("ShaderNodeMapRange")
    horizon.inputs['From Min'].default_value=-.14;horizon.inputs['From Max'].default_value=.35
    links.new(direction.outputs['Z'],horizon.inputs['Value'])
    reflection=nodes.new("ShaderNodeValToRGB")
    reflection.color_ramp.elements[0].color=(*art.linear("f4f4ee"),1)
    reflection.color_ramp.elements[1].color=(*art.linear("30353d"),1)
    links.new(horizon.outputs['Result'],reflection.inputs['Fac'])
    sky_light=nodes.new("ShaderNodeBackground");sky_light.inputs['Strength'].default_value=1.6
    links.new(reflection.outputs['Color'],sky_light.inputs['Color'])
    mix=nodes.new("ShaderNodeMixShader")
    links.new(nodes.get('Light Path').outputs['Is Glossy Ray'],mix.inputs[0])
    links.new(nodes.get('Background').outputs[0],mix.inputs[1]);links.new(sky_light.outputs[0],mix.inputs[2])
    background_mix=camera_background.outputs[0].links[0].to_node
    links.new(mix.outputs[0],background_mix.inputs[1])


def deployed_gear(entries):
    results={}
    pavement={}
    for kind,body_name in (("SmallGearBay",hw.PLANE),):
        sets=[model for ref,model in entries if ref.name==kind]
        if len(sets)!=3:raise ValueError(f"{body_name} needs a nose gear and two main gear assemblies")
        hull=next(model for ref,model in entries if ref.name==body_name)
        vs,fs,_=art.collision_skin((hull,))
        tree=BVHTree.FromPolygons(vs,fs,all_triangles=True)
        up=V((0,0,1))
        def tires(model):
            wheels=[o for o in model.children_recursive if o.type=='MESH' and not o.hide_render and
                    strip_nnn(o.name).lower() in {"wheel","wheel 7","wheel 8"}]
            return [[o.matrix_world@v.co for v in o.data.vertices] for o in wheels]
        folded=[]
        stowed_gaps=[]
        for model in sets:
            verts,faces,labels=art.collision_skin((model,))
            stock=BVHTree.FromPolygons(verts,faces,all_triangles=True)
            wheels=tires(model)
            if len(wheels)!=(1 if kind=="SmallGearBay" else 2):
                raise ValueError(f"Stock tire mesh missing on {model.name}")
            folded.append(min(p.z for wheel in wheels for p in wheel))
            for wheel in wheels:
                # Sample the closed door directly under each tire, off the
                # joint between the two leaves on a single-wheel assembly.
                cx,cy=[(min(p[k] for p in wheel)+max(p[k] for p in wheel))/2 for k in (0,1)]
                ray=V((cx+.018,cy,folded[-1]-2))
                door,_,face,_=stock.ray_cast(ray,up)
                skin=tree.ray_cast(ray,up)[0]
                if door is None or 'baydoor' not in labels[face].lower() or skin is None or skin.z < door.z-.003:
                    raise ValueError(f"Closed {kind} tire at {tuple(ray)} has no exposed stock door: "
                                     f"{labels[face] if face is not None else 'open'}, skin {skin}, door {door}")
                gap=min(p.z for p in wheel)-door.z
                if gap<-.003:raise ValueError(f"Folded tire projects {abs(gap):.3f} m beyond its door")
                stowed_gaps.append(round(gap,3))
        leg_pose(entries,True,kind)
        bpy.context.view_layer.update()
        treads=[[v for wheel in tires(model) for v in wheel] for model in sets]
        normal=up.copy()
        for _ in range(5):
            extended=[min(tread,key=lambda p:p.dot(normal)) for tread in treads]
            a,b,c=extended
            normal=(b-a).cross(c-a).normalized()
            if normal.z<0:normal=-normal
        travel=[a-b.z for a,b in zip(folded,extended)]
        clearance=[]
        for tire in extended:
            hit=tree.ray_cast(tire,V((0,0,1)),4)[0]
            if hit is None:raise ValueError(f"No belly found above the {kind} tire at {tuple(tire)}")
            clearance.append(hit.z-tire.z)
        if min(travel)<.25 or min(clearance)<.15:
            raise ValueError(f"{kind} landing gear travel {travel}, belly clearance {clearance}")
        if normal.z < math.cos(RAD(4)):
            raise ValueError(f"Excessive gear-down ground attitude on {body_name}: {tuple(normal)}")
        # Docked carrier shots and isolated orbiter shots share their aircraft's
        # own measured tangent plane, passing through all three deployed sets.
        pavement[body_name]=(sum(extended,V())/3,normal)
        results[body_name]={"wheel_to_closed_door":stowed_gaps,"deployed_belly_clearance":[round(v,3) for v in clearance],
                            "tire_travel":[round(v,3) for v in travel]}
        print(f"Verified three {kind} wells, doors and deployed tire contacts: {results[body_name]}",flush=True)
    return results,pavement


def seat_on_carrier(orb,carrier):
    """Set the three-point mount height from the two finished exterior skins."""
    orb.rotation_quaternion=PITCH
    MOUNT.z=0
    orb.location=MOUNT
    bpy.context.view_layer.update()
    carrier_skin=dims.tree(carrier)
    points,triangles,_=art.collision_skin((orb,))
    def intersects(height):
        rise=V((0,0,height))
        hull=BVHTree.FromPolygons([p+rise for p in points],triangles,all_triangles=True)
        return bool(carrier_skin.overlap(hull))
    low,high=-1.35,1.25
    if not intersects(low) or intersects(high):raise ValueError("Cannot bracket the mounted belly clearance")
    for _ in range(12):
        height=(low+high)/2
        if intersects(height):low=height
        else:high=height
    # Allow for the relative pitch of the two aircraft on the first stock
    # physics frames. The aft orbital bell sweeps down as the saddle unloads.
    MOUNT.z=high+1.02/dims.UNIT
    orb.location=MOUNT
    bpy.context.view_layer.update()


def fitted_exterior(orb,entries,shape):
    hatch=next(o for o in orb.children_recursive if strip_nnn(o.name)=="Exterior port crew hatch seam")
    wing=next(p for ref,p in entries if ref.name==hw.WING)
    hatch_gap=min((hatch.matrix_world@v.co).y for v in hatch.data.vertices)-max(p.y for _,p in art.skin_vertices((wing,)))
    body,drive=(dims.tree(next(p for ref,p in entries if ref.name==kind)) for kind in (hw.PLANE,hw.DRIVE))
    joint=STATIONS[0][0];step=0.
    for i in range(-88,89,2):
        hits=[]
        for mesh,dy in ((body,.001),(drive,-.001)):
            hit=mesh.ray_cast(V(shape((i/100,joint+dy,-3))),V((0,0,1)),4)[0]
            if hit is None:raise ValueError("Missing underside at the fitted propulsion joint")
            hits.append(hit.z)
        step=max(step,abs(hits[0]-hits[1]))
    if hatch_gap*dims.UNIT<.75 or step*dims.UNIT>.012:
        raise ValueError(f"Fitted port hatch clearance {hatch_gap*dims.UNIT:.3f} m, aft belly step {step*dims.UNIT:.4f} m")
    return {"hatch_wing_clearance":round(hatch_gap*dims.UNIT,4),"aft_belly_step":round(step*dims.UNIT,4)}


def fitted_cradle(orb,carrier,cradle,shape):
    FACES.clear()
    lower,upper=dims.tree(carrier),dims.tree(orb)
    up=PITCH@V((0,0,1))
    for key,x,y in (("Forward",0,1.77),("Port aft",-.59,-2.41),("Starboard aft",.59,-2.41)):
        start=MOUNT+PITCH@V(shape((x,y,-3)))
        top=upper.ray_cast(start,up,6)[0]
        if top is None:raise ValueError("Missing Pathfinder release shoe at "+key)
        FACES.append(tuple(top))
        for side in (-1,1):
            root=top+V((side*(.29 if x==0 else .19),-.10,0))
            foot=lower.ray_cast(root,V((0,0,-1)),5)[0]
            if foot is None:raise ValueError("Missing C-5 saddle at "+key)
            end=top+V((side*.045,0,-.045))
            art.rod(cradle,key+" cradle strut",foot,end,.051,"Airframe alloy",18)
            art.rod(cradle,key+" upper socket",end.lerp(foot,.14),end,.065,"Airframe steel",16)
            art.box(cradle,key+" mounting plate",foot,(.22,.31,.022),"Airframe steel",.008)
        shoe=art.box(cradle,key+" release shoe",top-up*.017,(.20,.26,.034),"Airframe steel",.008)
        shoe.rotation_mode='QUATERNION';shoe.rotation_quaternion=PITCH
    bpy.context.view_layer.update()


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    parser.add_argument("--device",choices=("CPU","METAL"),default="CPU")
    parser.add_argument("--scale",type=int,default=100)
    parser.add_argument("--export-flight",action="store_true",help="Export the fitted native parts and attachment planes for KSP")
    parser.add_argument("--diagnostics",action="store_true",help="Render all engineering inspection angles as well")
    args=parser.parse_args(sys.argv[sys.argv.index("--")+1:])
    destination=args.output.resolve();destination.mkdir(parents=True,exist_ok=True)
    review_folder=destination.name=="pathfinder-release" and destination.parent.name=="review"
    stage=tempfile.TemporaryDirectory(dir=destination.parent) if review_folder else None
    out=Path(stage.name) if stage else destination
    model_dir=out
    model_dir.mkdir(parents=True,exist_ok=True)
    art.GAME=args.ksp_root.resolve()
    bpy.data.batch_remove(list(bpy.data.objects));bpy.data.orphans_purge(do_recursive=True)
    bpy.context.preferences.filepaths.save_version=0
    flight_finishes()
    seeds=tempfile.TemporaryDirectory()
    orb,carrier,cradle,bay,orbiter_parts,landing_parts,model_files=aircraft(art.GAME,Path(seeds.name))
    exterior=check_exterior(orb,carrier,orbiter_parts)
    stock_roots=[part for ref,part in landing_parts if ref.name=="GearSmall"]
    leg_pose(landing_parts,True,"GearSmall");bpy.context.view_layer.update()
    shape,wing_shape,pf_scale,original=dims.fit(orb,carrier,orbiter_parts,stock_roots)
    exterior.update(fitted_exterior(orb,orbiter_parts,shape))
    refit_control_axes()
    landing_parts=[entry for entry in landing_parts if entry[1] not in stock_roots]
    for root in stock_roots:bpy.data.batch_remove([root,*root.children_recursive])
    pivots,treads=dims.c5_undercarriage(carrier,art.GAME,hw.ART/"parts" if args.export_flight else None)
    dims.gear_pose(pivots,True)
    dimensions=dims.check_dimensions(orb,carrier,treads)
    print("SCALE",{k:v for k,v in dimensions.items() if k!="side_outline"},flush=True)
    dims.gear_pose(pivots,False)
    dims.check_stowed(carrier,treads)
    seat_on_carrier(orb,carrier)
    fitted_cradle(orb,carrier,cradle,shape)
    if args.export_flight:
        from blender_aircraft_export import export_airframes
        export_airframes(orb,carrier,cradle,shape,wing_shape,pf_scale,original,model_files,orbiter_parts)
    seeds.cleanup()
    print("Inspecting the two airframes",flush=True)
    metrics=geometry_check(orb,carrier,cradle)
    metrics.update(exterior)
    metrics["dimensions"]=dimensions
    metrics["full_span"]=dimensions["pathfinder_m"]["span"]
    metrics["drift_contact"]*=dims.UNIT
    metrics["cradle_points"]=[[round(v*dims.UNIT,4) for v in point] for point in FACES]
    metrics["shoulder_exhaust"]=exhaust_inspection(orb,carrier,cradle)
    print("MEASURED",metrics,flush=True)
    scene=bpy.context.scene
    camera=art.setup(scene,args.device)
    sky(scene)
    scene.render.resolution_percentage=args.scale
    all_planes={"pf","sca","cradle"}
    def pose(offset=(0,0,0),pitch=6,spoilers=0,yaw=0,rudder=0):
        orb.location=MOUNT+V(offset)
        orb.rotation_quaternion=Quaternion((0,0,1),RAD(yaw))@Quaternion((1,0,0),RAD(pitch))
        for name,pivot,axis,control in RUDDERS:
            angle=-spoilers if control=="spoiler" else rudder if control=="rudder" and "wingtip" in name else 0
            pivot.rotation_quaternion=Quaternion(axis,RAD(angle))
        bpy.context.view_layer.update()
    def reference_camera(crop,mounted=False):
        x,y,w,h=crop
        if mounted:
            yaw,elevation,distance,roll,focal,cx,cy=30.66,6.29,62.72,2.05,3048.,413.2,309.7
        else:
            yaw,elevation,distance,roll,focal,cx,cy=26.43,7.14,20.86,2.38,1420.,449.3,329.2
        yaw,elevation=RAD(yaw),RAD(elevation)
        view=V((-math.sin(yaw)*math.cos(elevation),math.cos(yaw)*math.cos(elevation),math.sin(elevation)))
        camera.location=view*distance
        camera.rotation_euler=((-view).to_track_quat('-Z','Y')@Quaternion((0,0,1),RAD(roll))).to_euler()
        camera.data.type='PERSP';camera.data.lens=camera.data.sensor_width*focal/w
        camera.data.shift_x=.5-(cx-x)/w;camera.data.shift_y=(cy-y-h/2)/w
    def shot(name,vis,center,eye,width,aspect,reference_crop=None):
        if not args.diagnostics and name not in AIRCRAFT_GALLERY:
            return
        for k,obj in art.MODULES.items():
            obj.users_collection[0].hide_render=k not in vis
        art.camera_pose(scene,camera,center,eye,width,aspect)
        if name=="tail-plan":camera.rotation_euler=(0,0,-math.pi/2)
        sunlight=bpy.data.objects["Sunlight"]
        lighting=sunlight.rotation_euler.copy()
        if reference_crop:
            sunlight.rotation_euler=(-V((-6,6,9))).to_track_quat('-Z','Y').to_euler()
            reference_camera(reference_crop,mounted=name=="mounted")
        target=destination.parent.parent/"pathfinder-assembly/inspection" if review_folder and name not in AIRCRAFT_GALLERY else out
        target.mkdir(parents=True,exist_ok=True)
        scene.render.filepath=str(target/(name+".png"))
        bpy.ops.render.render(write_still=True)
        sunlight.rotation_euler=lighting
        camera.data.type='ORTHO'
        camera.data.shift_x=camera.data.shift_y=0
        print("VIEW "+name,flush=True)
    pose()
    mounted_view=((0,-1.45,-1.34),(-10,9.3,2.5),28.3,(1920,1080))
    mounted_crop=(-28,80,1090,613)
    shot("mounted",all_planes,*mounted_view,reference_crop=mounted_crop)
    shot("aft",all_planes,(0,-2.0,-1.12),(0,-15,2.1),23.1,(1820,950))
    shot("carrier",{"sca","cradle"},(0,-1.56,-2.0),(-12,8.1,3.2),27.4,(1700,980))
    shot("carrier-cockpit",{"sca"},V(dims.carrier_shape(ORIGIN+V((0,7.53,.85)))),(-7.3,6.3,3.8),3.95,(1560,880))
    shot("carrier-nose",{"sca"},V(dims.carrier_shape(ORIGIN+V((0,6.52,.12)))),(-11,5.4,3.6),9.2,(1740,900))
    shot("cradle",all_planes,(0,-.05,-1.14),(-12,-1.9,.45),8.6,(1460,860))
    for sign,side in ((-1,"port"),(1,"starboard")):
        shot("lettering-"+side,{"sca","cradle"},(0,2.38,-2.91),(sign*10,.07,.45),7.8,(1320,610))
    pose((0,-.15,.66),6,33)
    shot("release",all_planes,(0,-1.88,-1.10),(-13,-3.3,1.30),23.2,(1800,920))
    pose((0,-.60,1.3),6,33)
    shot("clear",all_planes,(0,-2.3,-1.12),(4.1,-13,3.8),23.2,(1800,1000))
    free_offset=(0,-3.5,RELEASE_RISE)
    pose(free_offset,6,33)
    art.MODULES["outlets"].location=free_offset
    shot("exhaust",all_planes|{"outlets"},(0,-5.47,.40),(-11,-5.7,3.3),17.9,(1540,880))
    orb.location=V((0,0,0));orb.rotation_quaternion=Quaternion()
    reference_eye = (-9.4, 10, .28)
    shot("pathfinder",{"pf"},(0,-2.53,.61),reference_eye,11.8,(1880,1000),(110,80,870,463))
    lo,hi=dims.bounds(orb)
    shot("pathfinder-profile",{"pf"},(0,(lo[1]+hi[1])/2,(lo[2]+hi[2])/2),(-10,0,0),14.45,(1700,650))
    shot("pathfinder-front",{"pf"},(0,0,(lo[2]+hi[2])/2),(0,10,0),11.35,(1560,620))
    shot("cockpit-port",{"pf"},(-.18,2.34,.27),reference_eye,3.8,(1640,900))
    shot("cockpit-starboard",{"pf"},(.18,2.34,.27),(5.4,10,3.8),3.8,(1640,900))
    shot("windshields",{"pf"},(0,2.9,.30),(0,10,3.1),2.85,(1480,820))
    shot("crew-hatch",{"pf"},(-.70,2.54,.12),(-10,1.3,1),2.95,(1500,800))
    for sign, side in ((-1,"port"),(1,"starboard")):
        shot("orbiter-markings-"+side,{"pf"},(0,.15,.23),(sign*10,1.3,1.9),7.3,(1680,740))
    shot("underside",{"pf"},(0,-1.0,0),(-5,9,-7),15.8,(1680,980))
    bpy.context.view_layer.update()
    metrics["landing_gear"],pavement=deployed_gear(landing_parts)
    for values in metrics["landing_gear"][hw.PLANE].values():values[:]=[round(v*dims.UNIT,3) for v in values]
    dims.gear_pose(pivots,True)
    pavement[hw.CARRIER]=(V((0,0,dims.GROUND)),V((0,0,1)))
    shot("pathfinder-gear",{"pf"},(0,.55,-.55),(-7,8,-2.0),9.4,(1680,920))
    shot("carrier-gear",{"sca","cradle"},(0,2.3,-4.05),(-5,6.4,-3.0),12.4,(1680,920))
    orb.location=V((0,dims.NOSE-shape((0,4.40,0))[1],3.76))
    bpy.context.view_layer.update()
    scale_labels=art.module("dimensions","Full-size profile dimensions")
    for words,z in ((f"Pathfinder     {dims.PF_LENGTH:.1f} m",5.45),(f"C-5A Galaxy     {dims.C5_LENGTH:.2f} m",-4.98)):
        text=bpy.data.curves.new(words,'FONT');text.body=words;text.size=.37
        obj=art.new_obj(words,text,scale_labels,"Marking ink")
        obj.location=(-13,dims.NOSE,z);obj.rotation_euler=V((1,0,0)).to_track_quat('-Z','Y').to_euler()
    shot("scale-profile",{"pf","sca","cradle","dimensions"},(0,dims.NOSE-dims.C5_LENGTH/2/dims.UNIT,.45),(-12,0,0),
         28.9,(1950,910))
    orb.location=V((0,0,0));bpy.context.view_layer.update()
    bpy.ops.mesh.primitive_plane_add(size=1.)
    runway=bpy.context.object
    runway.name="Runway for gear inspection"
    runway.data.materials.append(art.make_mat("Runway pavement","586369",.02,.92))
    def ground(aircraft,eye):
        point,normal=pavement[aircraft]
        near=(V(eye)-normal*normal.dot(V(eye))).normalized()
        right=near.cross(normal).normalized()
        for v,(x,y) in zip(runway.data.vertices,((-220,-35),(220,-35),(-220,260),(220,260))):
            v.co=point+right*x+near*y
        runway.data.update()
    sun=bpy.data.objects["Sunlight"]
    original_sun=sun.rotation_euler.copy(),sun.data.angle
    sun.rotation_euler=(-V((-8,7,9))).to_track_quat('-Z','Y').to_euler()
    sun.data.angle=RAD(4)
    bounce=bpy.data.lights.new("Runway fill",'AREA')
    bounce.energy=1450;bounce.shape='DISK';bounce.size=8.5
    lamp=bpy.data.objects.new("Reflected runway light",bounce)
    scene.collection.objects.link(lamp);lamp.location=(-7.4,6.4,1.3)
    lamp.rotation_euler=(-lamp.location).to_track_quat('-Z','Y').to_euler()
    ground(hw.PLANE,(-8.1,5.6,.65))
    shot("pathfinder-stance",{"pf"},(0,-.52,-.04),(-8.1,5.6,.65),15.1,(1720,900))
    leg_pose(landing_parts,False,"SmallGearBay")
    pose()
    ground(hw.CARRIER,(-10,6.6,1.1))
    shot("carrier-trucks",{"sca"},(-dims.TRACK,(dims.REAR_MAIN+dims.FRONT_MAIN)/2,dims.GROUND+.38),
         (-6.6,3.8,.34),4.65,(1680,900))
    shot("mounted-gear",all_planes,(0,-1.65,-1.55),(-10,6.6,1.1),28.2,(1820,980))
    bpy.data.objects.remove(runway,do_unlink=True)
    bpy.data.objects.remove(lamp,do_unlink=True);bpy.data.lights.remove(bounce)
    sun.rotation_euler,sun.data.angle=original_sun
    dims.gear_pose(pivots,False)
    orb.location=V((0,0,0));orb.rotation_quaternion=Quaternion()
    bpy.context.view_layer.update()
    shot("aft-belly",{"pf"},(0,-4.18,-.22),(-4.4,-3.8,-7.2),5.65,(1560,900))
    shot("intakes",{"pf"},(0,-3.16,.63),reference_eye,4.4,(1560,880),(399,191,312,176))
    shot("intake-front",{"pf"},(0,-2.64,.29),(0,12,.20),4.70,(1560,875))
    shot("tail-plan",{"pf"},(0,(lo[1]+hi[1])/2,.31),(0,0,1),14.45,(1460,1230))
    shot("dorsal-fin",{"pf"},(0,-4.18,.66),(-6,-3.6,3),3.7,(1480,850))
    bay_pose([bay],1)
    shot("payload-doors",{"pf"},(0,-.88,.32),(-3.2,2.4,8),7.4,(1600,1000))
    bay_pose([bay],0)
    shot("pathfinder-aft",{"pf"},(0,-.80,.55),(3.8,-10,2.05),13.1,(1640,900))
    for name,pivot,axis,control in RUDDERS:
        if "wingtip" in name:
            pivot.rotation_quaternion=Quaternion(axis,RAD(18))
    shot("rudder",{"pf"},(-4.65,-3.24,.99),(-8,-5.8,3.0),4.40,(1460,1020))
    pose()
    for k,obj in art.MODULES.items():
        obj.users_collection[0].hide_render=k not in all_planes
        if k not in all_planes: obj.users_collection[0].hide_viewport=True
        else:
            for o in obj.children_recursive:
                if o.hide_render:o.hide_set(True)
    # Timeline is an editable sequence of review positions; timing is not a flight prediction.
    for frame,offset,spoilers in ((1,(0,0,0),0),(24,(0,0,0),33),(46,(0,-.15,.66),33),(70,(0,-.60,1.3),33),
                                  (100,(0,-3.5,RELEASE_RISE),33)):
        scene.frame_set(frame)
        pose(offset,6,spoilers)
        orb.keyframe_insert(data_path="location",frame=frame)
        for _,pivot,_,control in RUDDERS:
            if control=="spoiler":pivot.keyframe_insert(data_path="rotation_quaternion",frame=frame)
    scene.frame_start,scene.frame_end=1,100
    scene.frame_set(1)
    art.camera_pose(scene,camera,*mounted_view)
    reference_camera(mounted_crop,mounted=True)
    scale_root=bpy.data.objects.new("Aircraft scale • metres",None)
    scene.collection.objects.link(scale_root)
    for item in [*art.MODULES.values(),camera]:
        item.parent=scale_root
    scale_root.scale=(dims.UNIT,)*3
    camera.data.ortho_scale*=dims.UNIT;camera.data.clip_end=1200
    bpy.context.view_layer.update()
    for im in bpy.data.images:
        if im.name.startswith("Stock review ") and im.has_data and not im.packed_file:
            im.pack()
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type=='VIEW_3D':
                space=area.spaces.active;space.region_3d.view_perspective='CAMERA'
                space.shading.color_type='MATERIAL';space.overlay.show_overlays=False
    (model_dir/"geometry.json").write_text(json.dumps(metrics,indent=2)+"\n")
    bpy.ops.wm.save_as_mainfile(filepath=str(model_dir/"Pathfinder and carrier.blend"),compress=True)
    if stage:
        publish_aircraft_review(out,destination)
        stage.cleanup()


if __name__=="__main__":
    main()
