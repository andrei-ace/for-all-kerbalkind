"""Fit the one-rover yard to the exported craft datums and stock collision envelopes in Blender."""

import argparse
import json
from math import atan2, hypot, pi, radians, tan
from pathlib import Path
import sys

import bpy
from mathutils import Matrix, Quaternion, Vector
from mathutils.bvhtree import BVHTree
from mathutils.geometry import convex_hull_2d

sys.path.insert(0,str(Path(__file__).resolve().parent))
import blender_jamestown_expansion as design
import expansion_parts as ex
from attachments import world_point
from expansion_fleet import expansion_configs, power_hall, yard_hoist, yard_piece, yard_transporter
from vendor.mu import Mu


def energy_budget(game):
    configs=expansion_configs(game)
    def charge(ship):
        return sum(float(res.values("amount")[0]) for part in ship.pieces for res in configs[part.kind].children("RESOURCE")
                   if res.values("name")==["ElectricCharge"])
    tractor,jib,hall=map(charge,(yard_transporter(configs),yard_hoist(configs),power_hall(configs)))
    motor=next(m for m in configs["roverWheel1"].children("MODULE") if m.values("name")==["ModuleWheelMotor"])
    motor_rate=6*float(motor.children("RESOURCE")[0].values("rate")[0])
    one_way=152/.75*motor_rate
    if tractor<=one_way or min(tractor+jib,tractor+hall)<=2*one_way:
        raise ValueError("Insufficient independent traction reserve for the longest yard run")
    return {"six_motor_rated_ec_per_s":motor_rate,"tractor_ec":tractor,"tractor_and_jib_ec":tractor+jib,
            "tractor_and_hall_ec":tractor+hall,"one_way_m":152,"drive_speed_m_s":.75,
            "round_trip_jib_remaining_ec_before_auxiliaries":round(tractor+jib-2*one_way),
            "round_trip_hall_remaining_ec_before_auxiliaries":round(tractor+hall-2*one_way)}


def parking_margin(ship,kind):
    """Clearance of the gravity line to the supporting polygon on a 5.5-degree incline in any direction."""
    square={ex.JUNCTION:1.53*2**-.5,ex.CROWN:.77*2**-.5,ex.LAB:1.60*2**-.5}
    if kind==ex.ELBOW:
        feet=ex.ELBOW_FEET
    else:
        a,b=((square[kind],)*2 if kind in square else (1.20,.52) if kind==ex.PASSAGE else (.34,.41))
        feet=[(x,y) for x in (-a,a) for y in (-b,b)]
    points=[Vector(p) for p in feet]
    border=[points[i] for i in convex_hull_2d(points)]
    centre=sum(border,Vector((0,0)))/len(border)
    border.sort(key=lambda p:atan2(p.y-centre.y,p.x-centre.x))
    centroid=Vector((0,0,0))
    mass=0
    for part in ship.pieces:
        cfg=ship.configs[part.kind]
        offset=tuple(float(v) for v in (cfg.values("CoMOffset") or ["0,0,0"])[0].split(","))
        x,z,y=world_point(part.position,part.rotation,offset)
        weight=float(cfg.values("mass")[0])
        centroid+=weight*Vector((x,y,z+ex.ORIGIN_Z[kind]-ex.PIECE_FLOOR[kind]))
        mass+=weight
    centroid/=mass
    x,y,z=centroid
    interior=sum((a.x*b.y-b.x*a.y) for a,b in zip(border,border[1:]+border[:1]))
    margin=min((1 if interior>0 else -1)*((b.x-a.x)*(y-a.y)-(b.y-a.y)*(x-a.x))/hypot(b.x-a.x,b.y-a.y)
               for a,b in zip(border,border[1:]+border[:1]))
    grade=margin-z*tan(radians(5.5))
    if grade<.10:
        raise ValueError(f"{kind} has only {grade:.3f} m static support on the yard incline: {tuple(centroid)}, {border}")
    return round(grade,3)


def mesh(roots):
    vertices, faces, labels=design.collision_skin(roots)
    return vertices,faces,labels


def tree(skin,offset):
    verts,tris,_=skin
    points=[p+offset for p in verts] if offset.length else verts
    return BVHTree.FromPolygons(points,tris,all_triangles=True)


def check_path(label,fixed,moving,offsets,mating=None):
    fixed_tree=tree(fixed,Vector((0,0,0)))
    for translation in offsets:
        pairs=fixed_tree.overlap(tree(moving,translation))
        if mating:
            pairs=[(a,b) for a,b in pairs if not (fixed[2][a].startswith(mating[0]) and moving[2][b].startswith(mating[1]))]
        if pairs:
            ids=pairs[0]
            raise ValueError(f"{label} at {tuple(translation)}: {fixed[2][ids[0]]} / {moving[2][ids[1]]}")
    return len(offsets)


def hitch_cheek_clearance(game, tractor, jib):
    """Project the actual stock collision ring across a straight, rolling pickup lane."""
    model=Mu().read(str(game/"GameData/Squad/Parts"/design.DOCK_MODEL))
    ring=[]
    def visit(obj, parent):
        t=obj.transform
        local=parent @ Matrix.LocRotScale(Vector(t.localPosition),Quaternion(t.localRotation),Vector(t.localScale))
        collider=getattr(obj,"collider",None)
        if collider and hasattr(collider,"mesh") and not collider.isTrigger:
            ring.extend(local @ Vector(point) for point in collider.mesh.verts)
        for child in obj.children:
            visit(child,local)
    visit(model.obj,Matrix.Identity(4))
    hitch=next(o for o in jib.children if o.name.startswith("Clamp-O-Tron / Tractor hitch"))
    cheeks=[o for o in tractor.children if design.strip_nnn(o.name)=="RoveMax suspension seat"]
    if len(cheeks)!=6 or not ring:
        raise ValueError("The six M1 seats and native Clamp-O-Tron collision mesh are required")
    edge=min(abs(o.location.x)-o.dimensions.x/2 for o in cheeks)
    # Native unladen origin heights on the survey shelf were 0.586/1.162 m. The
    # stock wheel suspension also gave 0.65° pitch and 0.39° roll between frames.
    dz=(.586-ex.ORIGIN_Z[ex.MOVER])-(1.162-ex.ORIGIN_Z[ex.HOIST])
    minimum=1
    for angle in (-2,0,2):
        yaw=Matrix.Rotation(radians(angle),4,"Z")
        for roll in (-.39,.39):
            attitude=yaw @ Matrix.Rotation(radians(.65),4,"X") @ Matrix.Rotation(radians(roll),4,"Y")
            for dx in (-.030,.030):
                frame=(Matrix.Translation((dx,0,dz)) @ attitude).inverted() @ hitch.matrix_world
                # Along a straight wheel track the ring's projection onto the tractor's
                # transverse axis is constant for all three pairs of suspension brackets.
                reach=max(abs((frame @ p).x) for p in ring)
                minimum=min(minimum,edge-reach)
    if minimum<.015:
        raise ValueError(f"Unladen tractor cheek enters the stock jib hitch drive-under margin: {minimum:.4f} m")
    return round(minimum,4)


def fit(game,out,renders,editable):
    design.GAME=game
    bpy.data.batch_remove(list(bpy.data.objects))
    bpy.data.orphans_purge(do_recursive=True)
    design.finishes()
    stairs,lift=design.map_modules()
    design.proposed_shroud()
    roots=design.MODULES
    floor=design.module("yardfloor","Surface datum • engineering review")
    design.box(floor,"Survey shelf",(7,0,-.076),(68,58,.15),"Mineral")
    m,hoist,pack=roots["mover"],roots["hoist"],roots["traction"]
    boom=next(c for c in hoist.children if c.name.startswith("Hook carriage"))
    ballast=next(c for c in hoist.children if c.name.startswith("Sliding counterweight"))
    m.location=hoist.location=(0,0,0)
    pack.parent=m
    pack.location=(0,0,0)
    bpy.context.view_layer.update()
    def bounds(root):
        vs=mesh([root])[0]
        return [[round(min(p[i] for p in vs),4),round(max(p[i] for p in vs),4)] for i in range(3)]
    sizes={"tractor":bounds(m),"hoist":bounds(hoist)}
    if sizes["tractor"][2][0]<-.005 or sizes["tractor"][2][1]>1.05:
        raise ValueError("Traction pack protrudes across the underfloor lift envelope")
    print("STOWED EXTENTS",sizes,flush=True)
    # The tractor enters nose first at the counterweight, with its lifting table stowed.
    reverse=[Vector((0,i*.16,0)) for i in range(25,-1,-1)]
    report={"stowed_bounds_m":sizes,"traction":energy_budget(game),
            "stock_hitch_cheek_clearance_m":hitch_cheek_clearance(game,m,hoist),
            "tractor_approach_samples":check_path("Tractor under jib",mesh([hoist]),mesh([m]),reverse)}
    # In the player's saved approach the tractor rode at 0.616 m with the jib at 1.137 m.
    # Check that pose while bringing an imperfect entry back to the middle of the lane.
    ride = (.616-ex.ORIGIN_Z[ex.MOVER])-(1.137-ex.ORIGIN_Z[ex.HOIST])
    side_entry = [Vector((side*.15*min(1,max(0,(entry.y-1.6)/.75)),entry.y,ride))
                  for side in (-1,1) for entry in reverse]
    report["high_ride_approach_samples"] = check_path("Tractor under raised sill",mesh([hoist]),mesh([m]),side_entry)
    finish=[Vector((0,0,(ex.TRANSFER_STROKE-.01)*n/10)) for n in range(11)]
    report["tractor_capture_samples"]=check_path("Tractor table to hitch",mesh([hoist]),mesh([lift]),finish)
    lift.location.z=ex.TRANSFER_STROKE
    hull_vertices,hull_faces,hull_labels=mesh([hoist])
    stock=[i for i,label in enumerate(hull_labels) if label.startswith(("RoveMax M1","OX-STAT /"))]
    fittings=(hull_vertices,[hull_faces[i] for i in stock],[hull_labels[i] for i in stock])
    counterweight=mesh([ballast])
    sweep=[Vector((0,t*ex.HOIST_COUNTERWEIGHT_TRAVEL/16,0)) for t in range(17)]
    report["counterweight_sweep_samples"]=check_path("Counterweight near stock fittings",fittings,counterweight,sweep)
    check_path("Counterweight near tractor",mesh([m]),counterweight,sweep)
    # Cargo directions follow the real final berths. Yaw also determines whether the antenna passes the boom.
    placements=[(ex.PASSAGE,-pi/2),(ex.JUNCTION,-pi/2),(ex.ELBOW,0),(ex.LAB,pi/2),
                (ex.COLLAR,-pi/2),(ex.CROWN,pi)]
    cargo={}
    report["cargo"]=cargo
    scene=bpy.context.scene
    if not scene.world:
        scene.world=bpy.data.worlds.new("Review world")
    camera=design.setup(scene,"CPU")
    scene.render.threads_mode="FIXED"
    scene.render.threads=5
    scene.cycles.samples=6
    def pose(point,heading,extension):
        rotation=Matrix.Rotation(heading,4,"Z")
        centre=point-rotation@Vector(ex.HOOK)
        m.location=hoist.location=(centre.x,centre.y,0)
        m.rotation_euler.z=hoist.rotation_euler.z=heading
        boom.location.z=extension
        bpy.context.view_layer.update()
    def shot(name,visible,point,angle,width):
        if not renders or isinstance(renders,list) and name not in renders:
            return
        if name not in ("hall-pickup","jib-hitch-underside","tractor-underside","tractor-front","tractor-rear"):
            visible=visible|{"yardfloor"}
        for key,root in roots.items():
            root.users_collection[0].hide_render=key not in visible and not (key=="traction" and "mover" in visible)
        design.camera_pose(scene,camera,point,angle,width,(1280,800))
        scene.render.filepath=str(out/(name+".png"))
        bpy.ops.render.render(write_still=True)
    lift.location.z=0
    bpy.context.view_layer.update()
    shot("tractor-front",{"mover"},(0,.65,.53),(3,-6,3),5.45)
    shot("tractor-rear",{"mover"},(0,.65,.53),(4,6,3),5.45)
    shot("tractor-underside",{"mover"},(0,.65,.48),(3,4,-3),5.45)
    ballast.location.y=ex.HOIST_COUNTERWEIGHT_TRAVEL
    boom.location.z=.5
    bpy.context.view_layer.update()
    shot("jib-counterweight",{"hoist","mover"},(0,-.9,2.45),(8,4,4),11.5)
    shot("jib-hook-detail",{"hoist"},(0,-4.62,3.2),(3,-5,-.4),2.6)
    ballast.location.y=boom.location.z=0
    lift.location.z=ex.TRANSFER_STROKE
    if renders is True or renders and any(name.startswith("jib-hitch-") for name in renders):
        # Show the measured unladen ride height with the forward wheels crossing the hitch.
        m.location=(0,1.18,.586-ex.ORIGIN_Z[ex.MOVER])
        hoist.location.z=1.162-ex.ORIGIN_Z[ex.HOIST]
        lift.location.z=0
        bpy.context.view_layer.update()
        shot("jib-hitch-side",{"mover","hoist"},(0,-.06,2.25),(7.2,3.8,1.7),10.25)
        hardware=(*m.children_recursive,*hoist.children_recursive)
        visible=set()
        for obj in hardware:
            if obj.name.startswith(("RoveMax suspension seat","Suspension fastener",
                    "Hoist hitch backing","Tractor load stay","Clamp-O-Tron / Tractor hitch")):
                visible.update((obj,*obj.children_recursive))
        hidden={obj:obj.hide_render for obj in hardware if obj.type in ("MESH","CURVE","FONT")}
        for obj in hidden:
            obj.hide_render=hidden[obj] or obj not in visible
        fill=bpy.data.lights["Inspection fill"]
        lighting=fill.energy
        fill.energy=2.2
        shot("jib-hitch-underside",{"mover","hoist"},(0,.12,.98),(2.4,2.8,-2.1),2.75)
        fill.energy=lighting
        for obj,was_hidden in hidden.items():
            obj.hide_render=was_hidden
        m.location=hoist.location=(0,0,0)
        lift.location.z=ex.TRANSFER_STROKE
        bpy.context.view_layer.update()
    previous=["original"]
    configs=expansion_configs(game)
    for kind,heading in placements:
        key=ex.GROUPS[kind]
        piece=roots[key]
        seat=Vector(ex.HANDLING_SEATS[kind])+Vector((0,0,ex.JR_CAPTURE))
        # Validate the real stock transform from the imported Mu as well as the stack node bottom.
        compare=next(c for c in piece.children_recursive if c.name.startswith("Stock Jr. capture plane"))
        bpy.context.view_layer.update()
        if (compare.matrix_world.translation - piece.matrix_world@seat).length>.004:
            raise ValueError("Stock Jr. mounting datum differs on "+kind)
        point=piece.matrix_world@seat
        at_grade=point.z-ex.PIECE_FLOOR[kind]-ex.HOOK[2]
        installed=point.z-ex.HOOK[2]
        if min(at_grade,installed)<0 or max(at_grade+.16,installed+.20)>ex.HOIST_TRAVEL:
            raise ValueError("Hook travel insufficient for "+kind)
        pose(point,heading,installed)
        hook=next(c for c in boom.children_recursive if c.name.startswith("Stock Jr. capture plane"))
        if (hook.matrix_world.translation-compare.matrix_world.translation).length>.004:
            raise ValueError("Stock hook misses "+kind)
        port=compare.matrix_world.to_quaternion()@Vector((0,1,0))
        hook_axis=hook.matrix_world.to_quaternion()@Vector((0,1,0))
        if port.dot(hook_axis)>-.9999:
            raise ValueError("Stock handling axes disagree for "+kind)
        # Contact on the last millimetres of two mating stock ports is deliberate.
        boom.location.z+=.025
        bpy.context.view_layer.update()
        body=mesh([piece])
        clearance=check_path("Lowering hook on "+kind,body,mesh([boom]),
                             [Vector((0,0,v)) for v in (.25,.16,.09,.04,0)])
        boom.location.z=installed
        bpy.context.view_layer.update()
        mover=mesh([hoist,m])
        clearance+=check_path("Latched hook on "+kind,body,mover,[Vector((0,0,0))],
                              ("Clamp-O-Tron Jr. / Freight pickup / port","Clamp-O-Tron Jr. / Moving hook / port"))
        # Cargo may be picked up on an open pad. At its berth there may already be occupied rooms around it.
        existing=mesh([roots[k] for k in previous])
        back=Matrix.Rotation(heading,4,"Z")@Vector((0,1,0))
        final_approach=[back*d for d in (1,.75,.50,.30,.15,.07,.03,0)]
        clearance+=check_path("Approaching installed rooms handling "+kind,existing,mover,final_approach)
        if kind==ex.CROWN:
            # Move the suspended crown over the clear south shoulder with its guard clear of the roof.
            over_roof=[offset+Vector((0,0,.24)) for offset in final_approach]
            clearance+=check_path("Crown over junction",existing,body,over_roof)
        else:
            clearance+=check_path("Berthing "+kind,existing,body,
                                  [offset+Vector((0,0,min(.16,offset.length*.4))) for offset in final_approach[:-1]])
        cargo[kind]={"ground_capture_extension_m":round(at_grade,4),"level_carry_extension_m":round(at_grade+.16,4),
                     "installed_extension_m":round(installed,4),"checked_poses":clearance,
                     "parked_5p5_degree_margin_m":parking_margin(yard_piece(configs,kind),kind)}
        print("CHECKED",kind,cargo[kind],flush=True)
        if kind==ex.PASSAGE:
            piece.location.z+=.16
            boom.location.z=installed+.16
            bpy.context.view_layer.update()
            shot("corridor-on-jib",{"mover","hoist",key},(point.x+3.3,point.y,2.1),(5,-9,4),12.8)
            piece.location.z-=.16
        if kind==ex.CROWN:
            shot("installing-solar-crown",{"mover","hoist",key,"hub","passage","bridge","elbow","lab"},
                 (point.x,point.y-3.1,3.0),(7,-11,5.6),16.6)
        previous.append(key)
    shot("crew-ladder",{"hub"},(roots["hub"].location.x-.38,-.50,1.58),(-6,-8,2.0),6.30)
    m.rotation_euler.z=0
    hx=roots["hall"].location.x
    m.location=(hx,-6,0)
    lift.location.z=0
    stairs.rotation_euler.x=-125*pi/180
    bpy.context.view_layer.update()
    report["hall_approach_samples"]=design.check_mover_path(roots["hall"],roots["deck"],m,lift)
    m.rotation_euler.z=pi
    bpy.context.view_layer.update()
    report["hall_nose_first_samples"]=design.check_mover_path(roots["hall"],roots["deck"],m,lift)
    m.location.y=-3.3
    bpy.context.view_layer.update()
    shot("hall-approach",{"hall","deck","mover"},(hx,-2.14,1.59),(6,-9,3),12.20)
    m.location.y=0
    lift.location.z=ex.CARRY_STROKE
    roots["hall"].location.z=roots["deck"].location.z=.16
    bpy.context.view_layer.update()
    shot("hall-pickup",{"deck","mover"},(hx,0,.98),(3,-6,-2.1),7.8)
    roots["hall"].location.z=roots["deck"].location.z=0
    stairs.rotation_euler.x=0
    # Longitudinal tipping margin with the off-centre control room carried in the least favourable orientation.
    front=abs(ex.HOIST_AXLES[0])
    def pitch_margin(slope, travel=0):
        grade=tan(radians(slope))
        # Ignore the hoist's wheel masses when crediting restoring moment. Put the complete
        # junction and port mass at roof lift and assume the surface falls toward the load.
        restoring=ex.SPECS[ex.HOIST][2]*(front+ex.HOIST_STOWED_COM[2]-(ex.ORIGIN_Z[ex.HOIST]+ex.HOIST_STOWED_COM[1])*grade)
        restoring+=ex.HOIST_COUNTERWEIGHT_MASS*travel+(ex.SPECS[ex.MOVER][2]+6*.075+.05)*(front-.60*grade)
        restoring+=ex.SPECS[ex.TRACTION][2]*(front+ex.TRACTION_COM[1]-ex.TRACTION_COM[2]*grade)
        overturn=(ex.SPECS[ex.JUNCTION][2]+5*.05+.02)*(abs(ex.HOOK[1])-front+ex.HANDLING_SEATS[ex.JUNCTION][0]+2.01*grade)
        return round(restoring/overturn,3)
    report["loaded_static_pitch_margin"]=pitch_margin(0)
    report["loaded_static_pitch_margin_5p5_degrees"]=pitch_margin(5.5)
    report["extended_static_pitch_margin_5p5_degrees"]=pitch_margin(5.5,ex.HOIST_COUNTERWEIGHT_TRAVEL)
    if report["loaded_static_pitch_margin_5p5_degrees"]<1.3:
        raise ValueError("Insufficient static pitch margin on level grade")
    out.mkdir(parents=True,exist_ok=True)
    (out/"yard-fit.json").write_text(json.dumps(report,indent=2)+"\n")
    if editable:
        bpy.data.batch_remove([*floor.children_recursive,floor])
        del roots["yardfloor"]
        m.location=(roots["hall"].location.x,-6,0)
        m.rotation_euler.z=hoist.rotation_euler.z=0
        hoist.location=(0,-12,0)
        pack.parent=None
        pack.location=m.location
        roots["rack"].location=m.location
        lift.location.z=boom.location.z=0
        for key,root in roots.items():
            root.users_collection[0].hide_render=key in ("mover","hoist","shroud","rack","traction")
        design.camera_pose(scene,camera,(7.97,.80,2.14),(-.24,-1,.37),25.7,(2160,1080))
        for screen in bpy.data.screens:
            for area in screen.areas:
                if area.type=="VIEW_3D":
                    area.spaces.active.region_3d.view_perspective="CAMERA"
                    area.spaces.active.shading.color_type="MATERIAL"
        bpy.context.view_layer.update()
        design.publish_editable(editable)


if __name__=="__main__":
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ksp-root",type=Path,required=True)
    ap.add_argument("--output",type=Path,required=True)
    outputs=ap.add_mutually_exclusive_group()
    outputs.add_argument("--renders",action="store_true")
    outputs.add_argument("--shots",nargs="+",choices=("crew-ladder","corridor-on-jib","installing-solar-crown",
                                                      "hall-approach","hall-pickup","jib-hitch-side","jib-hitch-underside",
                                                      "tractor-front","tractor-rear","tractor-underside","jib-counterweight","jib-hook-detail"))
    ap.add_argument("--editable",type=Path)
    args=ap.parse_args(sys.argv[sys.argv.index("--")+1:])
    args.output.mkdir(parents=True,exist_ok=True)
    fit(args.ksp_root.resolve(),args.output.resolve(),args.shots or args.renders,args.editable)
