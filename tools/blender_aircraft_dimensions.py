"""Fit the editable review airframes to the FAA C-5A drawing and the show stills."""
import math

import bpy
import numpy as np
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

import blender_jamestown_expansion as art


V=Vector
UNIT=3.0
C5_LENGTH,C5_SPAN,C5_HEIGHT=75.54,67.87,19.84
# Wingtip-to-wingtip horizontal distances in the mounted still. The schematic's
# side length and front span are independently readable in the same image.
PF_SPAN=C5_SPAN*(775-366)/(965-55)
PF_LENGTH=PF_SPAN*(476-64)/(543-225)
PF_HEIGHT=PF_SPAN*(175-70)/(844-528)
PF_BAY_DEPTH=PF_LENGTH*(180-120)/(476-64)
PF_BAY_WIDTH=PF_LENGTH*(414-357)/(476-64)
ORIGIN=np.array((0.,-1.50,-3.07))
BODY_Y=C5_LENGTH/UNIT/(9.015+9.28)
GROUND=ORIGIN[2]-1.67
TOP=C5_HEIGHT/UNIT-1.67
NOSE=ORIGIN[1]+9.015*BODY_Y
REAR_MAIN=NOSE-35.64/UNIT
FRONT_MAIN=REAR_MAIN+220*.0254/UNIT
NOSE_AXLE=REAR_MAIN+980.4*.0254/UNIT
TRACK=311*.0254/(2*UNIT)
FAA_URL="https://rosap.ntl.bts.gov/view/dot/68996/dot_68996_DS1.pdf#page=76"
GEAR_URL="https://transportation.erdc.dren.mil/tsmcx/downloads/Military%20Aircraft%20Characteristics%20TSC%2013-2%20Dec%2013%20Rev%202.pdf#page=63"


def carrier_shape(points):
    p=np.asarray(points)-ORIGIN
    x,y,z=p.T
    half=np.interp(abs(x),[0,1.50,3.71,6.71,9.76],[0,1.22,12.09/UNIT,18.87/UNIT,C5_SPAN/(2*UNIT)])
    slope=(TOP-1.28*.91)/(4.0118-1.28)
    transition=np.clip(z-.88,0,.8)
    height=.91*z+(slope-.91)*(transition**2/1.6+np.maximum(0,z-1.68))
    return np.stack((np.sign(x)*half,y*BODY_Y,height),axis=-1)+ORIGIN


def carrier_wing(points):
    result=carrier_shape(points)
    span=abs(np.asarray(points).T[0])
    result[...,2]+=np.interp(span,[0,1.46,9.76],[.72,.72,-.31])
    return result


def rigid_at(field,anchor,scale=1.):
    anchor=np.asarray(anchor)
    return lambda p:field(anchor)+(np.asarray(p)-anchor)*scale


def move_fitting(obj,field,anchor,scale):
    a=V(anchor);b=V(field(np.array(a)))
    obj.matrix_world=Matrix.Translation(b)@Matrix.Scale(scale,4)@Matrix.Translation(-a)@obj.matrix_world
    bpy.context.view_layer.update()


def warp_group(root,field):
    """Refit mesh vertices and attachment origins in rest space, keeping the editable hinges."""
    objects=[root,*root.children_recursive]
    original={o:o.matrix_world.copy() for o in objects}
    fitted={}
    for o,matrix in original.items():
        target=matrix.copy()
        target.translation=V(field(np.array(matrix.translation)))
        fitted[o]=target
    for o,m in original.items():
        parent=fitted.get(o.parent,o.parent.matrix_world if o.parent else Matrix.Identity(4))
        if o.parent:
            o.matrix_parent_inverse=parent.inverted()@fitted[o]@o.matrix_basis.inverted()
        else:o.matrix_world=fitted[o]
        if o.type=='MESH':
            if o.data.users>1:o.data=o.data.copy()
            mesh=o.data
            co=np.empty(len(mesh.vertices)*3,dtype=np.float32)
            mesh.vertices.foreach_get("co",co)
            world=np.asarray(m);inv=np.asarray(fitted[o].inverted())
            with np.errstate(over='ignore',invalid='ignore'):
                positions=co.reshape((-1,3))@world[:3,:3].T+world[:3,3]
                local=field(positions)@inv[:3,:3].T+inv[:3,3]
            if not np.isfinite(local).all():raise ValueError("Non-finite fitted coordinates on "+o.name)
            mesh.vertices.foreach_set("co",local.astype(np.float32).reshape(-1))
            mesh.update()
        elif o.type=='CURVE':
            inv=fitted[o].inverted()
            for spline in o.data.splines:
                for p in spline.points:
                    q=inv@V(field(np.array(m@p.co.xyz)))
                    p.co=(*q,p.co.w)
    bpy.context.view_layer.update()


def tree(root):
    pts,tris,_=art.collision_skin((root,))
    return BVHTree.FromPolygons(pts,tris,all_triangles=True)


def bounds(root):
    coordinates=np.array([p[:] for _,p in art.skin_vertices((root,))])
    return coordinates.min(axis=0),coordinates.max(axis=0)


def size_record(root):
    lo,hi=bounds(root)
    w,l,h=(hi-lo)*UNIT
    return dict(length=round(l,3),span=round(w,3),height=round(h,3))


def fit_pylon(jet,wing):
    """Seat the stock pylon's entire upper flange on the resized mainplane."""
    from mathutils.geometry import convex_hull_2d
    host=tree(wing)
    stock=tree(jet)
    vertices=[p for _,p in art.skin_vertices((jet,))]
    top=max(p.z for p in vertices)
    crown=[V((x,y)) for x,y,z in vertices if z>top-.024]
    plan=[crown[i] for i in convex_hull_2d(crown)]
    if len(plan)<3 or max(p.y for p in plan)-min(p.y for p in plan)<.55:
        raise ValueError(f"{jet.name} has an incomplete pylon contact footprint")
    center=sum(plan,V((0,0)))/len(plan)
    up=V((0,0,1));lower=[];upper=[]
    front=max(p.y for p in plan);aft=min(p.y for p in plan)
    def wing_surface(x,y):
        return host.ray_cast(V((x,y,top-.55)),up,1.30)[0]
    port=min(p.x for p in plan);starboard=max(p.x for p in plan)
    overlap=[y for y in np.linspace(aft,front,51) if all(wing_surface(x,y) is not None
             for x in (port,center.x,starboard))]
    if len(overlap)<10:raise ValueError("Turbofan pylon misses the swept wing")
    for point in plan:
        x,y=center.lerp(point,.97)
        cap=stock.ray_cast(V((x,y,top+.15)),-up,.5)[0]
        neck=overlap[0]+(overlap[-1]-overlap[0])*(y-aft)/(front-aft)
        underside=wing_surface(x,neck)
        if cap is None or underside is None:raise ValueError(f"{jet.name} missing pylon bearing at {x},{y},{neck}: stock {cap}, wing {underside}")
        lower.append(cap-up*.004);upper.append(underside+up*.003)
    # An original, tapered adapter closes the gap to the stock pylon. Its lower
    # ring follows the stock crown, so the flight part can keep the unmodified model.
    count=len(plan);frame=wing.matrix_world.inverted()
    faces=[tuple(range(count-1,-1,-1)),tuple(range(count,2*count))]
    faces.extend((i,(i+1)%count,count+(i+1)%count,count+i) for i in range(count))
    mesh=bpy.data.meshes.new("C-5 turbofan pylon adapter")
    mesh.from_pydata([frame@p for p in lower+upper],[],faces);mesh.update()
    art.new_obj("C-5 turbofan pylon adapter",mesh,wing,"Airframe alloy")
    jet["pylon contact"]=tuple(sum(lower,V())/len(lower)+up*.004)
    bpy.context.view_layer.update()
    if not tree(wing).overlap(stock):raise ValueError(f"{jet.name} is clear of its pylon adapter")


def fit(orb,carrier,orb_parts,wheel_roots):
    orb.location=(0,0,0);orb.rotation_euler=(0,0,0);orb.rotation_quaternion=(1,0,0,0)
    bpy.context.view_layer.update()
    original={o:o.matrix_world.copy() for rig in (orb,carrier) for o in rig.children}
    lo,hi=bounds(orb)
    scale=PF_SPAN/UNIT/(hi[0]-lo[0])
    # The plan places the wingtip trailing edges just behind the engine exit.
    nozzle_to_tip=PF_SPAN*(478-468)/(543-225)
    extra=(PF_LENGTH-nozzle_to_tip)/UNIT/scale-(hi[1]-lo[1])
    def orb_shape(points):
        p=np.array(points,copy=True,dtype=float);y=p[...,1].copy()
        # Insert length through the constant-section bay, intake afterbody and
        # forward visor. The wheel bays, hatch and propulsion joints stay rigid.
        extension=(.67*np.clip((y+.62)/1.62,0,1)+.16*np.clip((y+4.0)/.90,0,1)
                   +.17*np.clip((y-3.30)/1.10,0,1)-.445)
        p[...,1]+=extra*extension
        # The schematic distinguishes the cabin from the two taller winglets.
        # Taper the change into the circular propulsion fittings and wing roots.
        center=np.clip((1.85-abs(p[...,0]))/.78,0,1)*np.clip((y+4.40)/1.40,0,1)
        p[...,2]*=1+center*(PF_BAY_DEPTH/(1.48*scale*UNIT)-1)
        p[...,0]*=1+center*(PF_BAY_WIDTH/(2.10*scale*UNIT)-1)
        return p*scale
    wing_parts={o for o in orb.children if o.name.startswith(("famDeltaPanel","Port wingtip","Starboard wingtip"))}
    orb_vertices=np.array([p[:] for _,p in art.skin_vertices((orb,))])
    floor=orb_shape(orb_vertices)[:,2].min()
    rise=PF_HEIGHT/UNIT-(hi[2]*scale-floor)
    nose_y=orb_shape((0,hi[1],0))[1]
    def chord(y,design_front,design_rear,drawing_front,drawing_rear):
        front=orb_shape((0,design_front,0))[1]
        rear=orb_shape((0,design_rear,0))[1]
        fraction=(y-front)/(rear-front)
        station=drawing_front+(drawing_rear-drawing_front)*fraction
        return nose_y-(station-64)*PF_LENGTH/(412*UNIT)
    def wing_shape(points,winglet=False):
        x,y,z=np.asarray(points).T
        out=orb_shape(points)
        span=np.clip((abs(x)-1.04)/(4.415-1.04),0,1)
        h=np.clip((z+.036)/(1.99+.036),0,1)
        base_x=orb_shape((4.415,0,0))[0]
        out[...,0]+=np.sign(x)*span*(1-h)*(PF_SPAN/2*(125/158)/UNIT-base_x)
        if winglet:
            base=chord(out[...,1],-2.31,-3.70,364,423)
            tip=chord(out[...,1],-3.74,-4.24,453,476)
            out[...,1]=(1-h)*base+h*tip
        else:
            # Physical ribs in the seed mesh, including the fixed edge ahead
            # of the elevons. Trace both edges independently in the plan view.
            ribs=(.89,1.70,3.67,4.42)
            fore=np.interp(abs(x),ribs,(2.16,.27,-1.77,-2.34))
            aft=np.interp(abs(x),ribs,(-2.88,-2.93,-3.05,-3.13))
            lateral=abs(out[...,0])*UNIT*318/PF_SPAN
            margins=(24,29,53,81,106,125)
            leading=np.interp(lateral,margins,(154,168,216,272,322,364))
            trailing=np.interp(lateral,margins,(438,435,426,421,419,423))
            fraction=(y-fore)/(aft-fore)
            hinge=388.
            station=np.where(fraction<.79,leading+(hinge-leading)*fraction/.79,
                             hinge+(trailing-hinge)*(fraction-.79)/.21)
            out[...,1]=nose_y-(station-64)*PF_LENGTH/(412*UNIT)
        out[...,2]+=.46/UNIT*span*(1-h)
        out[...,2]+=rise*np.clip((z+.036)/(hi[2]+.036),0,1)*np.clip((abs(x)-4.32)/.10,0,1)
        return out
    rigid={part for ref,part in orb_parts if ref.stock}
    for obj in list(orb.children):
        field=orb_shape
        if obj in wing_parts:
            field=(lambda p:wing_shape(p,True)) if 'wingtip' in obj.name else wing_shape
        if obj in rigid:
            move_fitting(obj,orb_shape,obj.matrix_world.translation,scale)
            continue
        elif obj.name.startswith(("United States","Pathfinder","NASA","Flag ")):
            center=obj.matrix_world@(sum((v.co for v in obj.data.vertices),V())/len(obj.data.vertices))
            field=rigid_at(wing_shape if abs(center.x)>1.5 else orb_shape,center,scale)
        warp_group(obj,field)
    # Keep each circular turbofan and its pylon together, and put the top of
    # the pylon back on the actual high wing after fitting the span and sweep.
    jets=[o for o in carrier.children if o.name.startswith("TurboFan")]
    wings=[o for o in carrier.children if o.name.startswith("famCarrierWing")]
    for obj in list(carrier.children):
        if obj not in wheel_roots and obj not in jets:
            warp_group(obj,carrier_wing if obj in wings else carrier_shape)
    for jet in jets:
        top=max((p for _,p in art.skin_vertices((jet,))),key=lambda p:p.z)
        move_fitting(jet,carrier_wing,top,.79)
        wing=next(w for w in wings if w.matrix_world.translation.x*top.x>0)
        fit_pylon(jet,wing)
    return orb_shape,wing_shape,scale,original


def c5_undercarriage(carrier,game,export_dir=None):
    import tempfile
    from pathlib import Path
    from shutil import copyfile
    from aircraft_gear import MAIN,NOSE as NOSE_GEAR,geometry,wheel_model
    from blender_review import load_mesh,painted_mesh,strip_nnn
    from vendor import mu
    from blender_pathfinder_release import paint_native,put
    stock=mu.Mu().read(str(game/"GameData/Squad/Parts/Wheel/LandingGear/GearMedium.mu"))
    wheel_collider=next(o.collider for o in stock.obj.children if o.transform.name=="WheelCollider")
    carrier["Landing gear"]=0.
    tires=[]
    _,_,half,aft,fore,lip=geometry(MAIN)
    for side in (-1,1):
        x=side*TRACK
        rear=REAR_MAIN+aft/UNIT;front=FRONT_MAIN+fore/UNIT
        # The wheel well has straight sides between rounded, tapered end fairings.
        ribs=[]
        for y,width,top,bottom in ((rear-2.0,.03,-.35,-.48),(rear-.9,.43,-.29,-.77),
                (rear,half/UNIT+.035,-.26,-.97),(front,half/UNIT+.035,-.26,-.97),
                (front+.85,.46,-.30,-.76),(front+1.9,.03,-.35,-.48)):
            ribs.append([(x+side*dx*width,y,ORIGIN[2]+z) for dx,z in
                         ((-1,top),(-.57,top+.12),(.48,top+.085),(.92,top-.10),(1,bottom+.10),
                          (1,bottom),(-1,bottom),(-1,bottom+.13))])
        vs=sum(ribs,[]);faces=[]
        for k in range(len(ribs)-1):
            for i in range(8):
                if k==2 and i in (0,5,6,7):continue
                j=(i+1)%8
                face=(k*8+i,(k+1)*8+i,(k+1)*8+j,k*8+j)
                faces.append(face if side>0 else face[::-1])
        faces.extend([tuple(reversed(range(8))),tuple(range(len(vs)-8,len(vs)))])
        mesh=bpy.data.meshes.new("C-5 sponson");mesh.from_pydata(vs,[],faces);mesh.update()
        fairing=art.new_obj("C-5 main gear sponson",mesh,carrier,"Carrier lower hull")
        for poly in mesh.polygons:poly.use_smooth=True
    with tempfile.TemporaryDirectory() as tmp:
        for kind in (MAIN,NOSE_GEAR):
            path=Path(tmp)/(kind+".mu")
            wheel_model(kind,wheel_collider).write(path)
            if export_dir is not None:copyfile(path,export_dir/path.name)
        for name,x,y in (("Nose",0,NOSE_AXLE),("Port forward",-TRACK,FRONT_MAIN),("Starboard forward",TRACK,FRONT_MAIN),
                         ("Port aft",-TRACK,REAR_MAIN),("Starboard aft",TRACK,REAR_MAIN)):
            kind=NOSE_GEAR if x==0 else MAIN
            gear=load_mesh(Path(tmp)/(kind+".mu"))
            put(gear,carrier);gear.name="C-5 "+name+" retract hinge"
            gear.scale=(1/UNIT,)*3;gear.location=(x,y,ORIGIN[2]-(.82 if x==0 else .76))
            for o in (gear,*gear.children_recursive):
                if o.type=="MESH" and o.data.uv_layers.active:
                    painted_mesh(o);paint_native(o)
                    if strip_nnn(o.name).startswith("Tire "):tires.append(o)
    carrier["Landing gear"]=0.
    carrier.id_properties_ui("Landing gear").update(min=0.,max=1.,description="C-5 landing gear extension")
    bpy.context.view_layer.update()
    return carrier,tires


def gear_pose(carrier,extension):
    carrier["Landing gear"]=float(extension)
    for o in carrier.children_recursive:
        if not o.animation_data:continue
        for track in o.animation_data.nla_tracks:
            if "GearDeploy" in track.name:
                for strip in track.strips:
                    strip.use_animated_time=True
                    strip.strip_time=strip.action_frame_start+extension*(strip.action_frame_end-strip.action_frame_start)
    bpy.context.view_layer.update()


def check_stowed(carrier,tires):
    pts,tris,labels=art.collision_skin((carrier,))
    skin=BVHTree.FromPolygons(pts,tris,all_triangles=True)
    for wheel in tires:
        center=wheel.matrix_world.translation.copy()
        center.z=GROUND-1.
        hit,_,f,_=skin.ray_cast(center,V((0,0,1)))
        if hit is None or any(w in labels[f].lower() for w in ("tire","axle","oleo","brace","truck beam")):
            raise ValueError(f"{wheel.name}: retracted gear exposed at {tuple(wheel.matrix_world.translation)}, "
                             f"hit {labels[f] if hit else None} at {hit}")


def gear_clearance(carrier):
    from blender_review import strip_nnn
    def skin(objects):
        vertices,faces=[],[]
        for obj in objects:
            mesh=obj.data
            mesh.calc_loop_triangles()
            offset=len(vertices)
            vertices.extend(obj.matrix_world@v.co for v in mesh.vertices)
            faces.extend(tuple(offset+i for i in t.vertices) for t in mesh.loop_triangles)
        return BVHTree.FromPolygons(vertices,faces,all_triangles=True)
    gears=[o for o in carrier.children if o.name.endswith("retract hinge")]
    tires=[[o for o in g.children_recursive if strip_nnn(o.name).startswith("Tire ")] for g in gears]
    doors=[o for g in gears for o in g.children_recursive if strip_nnn(o.name)=="Door panel"]
    liners=[o for g in gears for o in g.children_recursive if strip_nnn(o.name)=="Exterior"]
    body=next(o for o in carrier.children if strip_nnn(o.name)=="famCarrier")
    shell=next(o for o in body.children_recursive if strip_nnn(o.name)=="Exterior")
    sponsons=[o for o in carrier.children if "gear sponson" in o.name]
    if sorted(map(len,tires))!=[4,6,6,6,6] or (len(doors),len(liners),len(sponsons))!=(20,5,2):
        raise ValueError("Incomplete C-5 running gear or wells in the physical sweep")
    fixed=skin([shell,*sponsons,*liners])
    for step in range(41):
        gear_pose(carrier,step/40)
        leaves=skin(doors)
        for gear,group in zip(gears,tires):
            wheels=skin(group)
            if wheels.overlap(fixed) or wheels.overlap(leaves):
                raise ValueError(f"{gear.name} tires intersect the well or doors at {step/40:.1%} extension")
    return 41


def silhouette_path(triangles):
    """Trace the union of projected triangles, retaining air gaps between surfaces."""
    resolution=2
    triangles=triangles*resolution
    origin=np.floor(triangles.min(axis=(0,1))).astype(int)-2
    triangles=triangles-origin
    width,height=np.ceil(triangles.max(axis=(0,1))).astype(int)+3
    mask=np.zeros((height,width),dtype=bool)
    ymin,ymax=triangles[:,:,1].min(1),triangles[:,:,1].max(1)
    for row in range(height):
        y=row+.5
        t=triangles[(ymin<=y)&(ymax>y)]
        if not len(t):continue
        x0,y0=t[:,:,0],t[:,:,1]
        x1,y1=np.roll(x0,1,axis=1),np.roll(y0,1,axis=1)
        crosses=(y0>y)!=(y1>y)
        x=x0+(x1-x0)*np.divide(y-y0,y1-y0,out=np.zeros_like(y0),where=crosses)
        left=np.ceil(np.where(crosses,x,np.inf).min(1)-.5).astype(int)
        right=np.ceil(np.where(crosses,x,-np.inf).max(1)-.5).astype(int)
        mask[row]=np.cumsum(np.bincount(left,minlength=width)-np.bincount(right,minlength=width))>0
    # Merge adjacent horizontal or vertical boundary edges into one SVG stroke.
    commands=[]
    for vertical in (False,True):
        pixels=mask.T if vertical else mask
        edges=pixels[1:]!=pixels[:-1]
        for i,row in enumerate(edges):
            breaks=np.flatnonzero(np.diff(row.astype(np.int8),prepend=0,append=0))
            for a,b in zip(breaks[::2],breaks[1::2]):
                u,v=(i+1,a) if vertical else (a,i+1)
                commands.append(f'M{(u+origin[0])/resolution:g},{(v+origin[1])/resolution:g}'+
                                ('v' if vertical else 'h')+f'{(b-a)/resolution:g}')
    return ''.join(commands)


def outlines(orb):
    """Intersect the mesh edges in the three orthographic reference planes."""
    edges=[];faces=[]
    for o in orb.children_recursive:
        if o.type!='MESH' or o.hide_render or not o.data.edges:continue
        positions=np.array([tuple(o.matrix_world@v.co) for v in o.data.vertices])*UNIT
        edges.append(positions[np.array([edge.vertices[:] for edge in o.data.edges])])
        o.data.calc_loop_triangles()
        if o.data.loop_triangles:faces.append(positions[[tri.vertices[:] for tri in o.data.loop_triangles]])
    lines=np.concatenate(edges)
    fore=lines[:,:,1].max();floor=lines[:,:,2].min()
    def sections(axis):
        axes=lines[:,:,axis]
        for at in np.linspace(axes.min()+.001,axes.max()-.001,161):
            cut=lines[(axes[:,0]-at)*(axes[:,1]-at)<=0]
            cut=cut[abs(cut[:,1,axis]-cut[:,0,axis])>1.e-9]
            span=cut[:,1]-cut[:,0]
            t=(at-cut[:,0,axis])/span[:,axis]
            yield at,cut[:,0]+span*t[:,None]
    side=[];plan=[];front=[]
    for y,p in sections(1):
        side.append((fore-y,p[:,2].max()-floor,p[:,2].min()-floor))
    for x,p in sections(0):
        plan.append((x,fore-p[:,1].max(),fore-p[:,1].min()))
        front.append((x,p[:,2].max()-floor,p[:,2].min()-floor))
    result={view+'_outline':np.round(coords,3).tolist() for view,coords in
            (('side',side[::-1]),('plan',plan),('front',front))}
    x,y,z=np.moveaxis(np.concatenate(faces),-1,0)
    length=(fore-y)*412/PF_LENGTH
    traces={'side':(64+length,181-(z-floor)*412/PF_LENGTH),
            'plan':(64+length,385-x*318/PF_SPAN),
            'front':(686+x*316/PF_SPAN,175-(z-floor)*316/PF_SPAN)}
    result['schematic_traces']={view:silhouette_path(np.stack(axes,axis=-1)) for view,axes in traces.items()}
    return result


def check_dimensions(orb,carrier,tires):
    from blender_review import strip_nnn
    orb_size,c5_size=size_record(orb),size_record(carrier)
    print("AIRFRAME bounds",orb_size,c5_size,"ground",GROUND,"tires",len(tires),
          [(o.name,o.hide_render,round(min((o.matrix_world@v.co).z for v in o.data.vertices),4)) for o in tires[:5]],flush=True)
    for shape,expected in ((orb_size,{"length":PF_LENGTH,"span":PF_SPAN,"height":PF_HEIGHT}),
                           (c5_size,{"length":C5_LENGTH,"span":C5_SPAN,"height":C5_HEIGHT})):
        for axis,value in expected.items():
            if abs(shape[axis]-value)>.035:
                raise ValueError(f"{axis} on calibrated airframe is {shape[axis]} m, expected {value:.3f} m")
    if len(tires)!=28:raise ValueError("C-5 requires 28 tires")
    for tire in tires:
        bottom=min((tire.matrix_world@v.co).z for v in tire.data.vertices)
        if abs(bottom-GROUND)*UNIT>.012:raise ValueError(f"{tire.name} misses the pavement")
    body=next(o for o in orb.children if strip_nnn(o.name)=="famPathfinder")
    hull=tree(body);center=body.matrix_world.translation
    def thickness(point,axis):
        hi=hull.ray_cast(point+axis*4,-axis,8)[0];lo=hull.ray_cast(point-axis*4,axis,8)[0]
        return (hi-lo).dot(axis)*UNIT
    depth=thickness(center+V((.60/UNIT,0,0)),V((0,0,1)))
    width=thickness(center,V((1,0,0)))
    if abs(depth-PF_BAY_DEPTH)>.08 or abs(width-PF_BAY_WIDTH)>.12:
        raise ValueError(f"Pathfinder bay section measures {depth:.3f} by {width:.3f} m")
    return {"carrier_m":c5_size,"pathfinder_m":orb_size,"carrier_tires":len(tires),
            "bay_depth":round(depth,3),"bay_width":round(width,3),**outlines(orb),
            "carrier_gear_poses":gear_clearance(carrier),
            "carrier_gear_sets":[4,6,6,6,6],"drawing_length_px":412,"drawing_span_px":318,
            "reference_tip_spans_px":[409,910]}
