"""Bake the measured Blender airframes into native, articulated KSP parts and attachment planes."""
import json
import math

import bpy
import numpy as np
from mathutils import Matrix, Quaternion, Vector
from mathutils.bvhtree import BVHTree

import blender_aircraft_dimensions as dims
import season2_hardware as hw
from blender_review import strip_nnn
from models import PAINT, Surface, add_skin, box_collider, finish_model, node
from vendor import mu

V=Vector
I=Matrix.Identity(4)
UNIT=dims.UNIT


def unity(v):
    return [round(float(v[i]),6) for i in (0,2,1)]


def local_frame(obj):
    m=obj.matrix_world
    return Matrix.LocRotScale(m.translation,m.to_quaternion(),V((1,1,1)))


def transform(m,points):
    m=np.asarray(m)
    with np.errstate(over='ignore',invalid='ignore',divide='ignore'):
        values=np.asarray(points)@m[:3,:3].T+m[:3,3]
    if not np.isfinite(values).all():raise ValueError("Non-finite coordinates in KSP mesh export")
    return values


def fit_native(model,source,frame,field):
    # Apply the same world-space deformation to physics, animation pivots and artwork.
    # Maintain each object's rotation and express exported coordinates in physical metres.
    def place(p):
        return transform(frame.inverted(),field(transform(source,p)))*UNIT
    def visit(o,parent,after):
        t=o.transform
        old=parent@Matrix.LocRotScale(V(t.localPosition),Quaternion(t.localRotation),V(t.localScale))
        new=old.copy();new.translation=V(place(np.array(old.translation)))
        t.localPosition=tuple(after.inverted()@new.translation)
        inv=new.inverted()
        def points(p):
            return transform(inv,place(transform(old,p)))
        def mesh(m):
            before=np.array(m.verts)
            if not len(before):return
            updated=points(before)
            if len(m.normals)==len(before):
                n=np.array(m.normals)
                deriv=np.stack([(points(before+axis*.0001)-points(before-axis*.0001))/.0002 for axis in np.eye(3)],axis=-1)
                normals=(np.swapaxes(np.linalg.pinv(deriv),1,2)@n[...,None])[...,0]
                normals/=np.maximum(np.linalg.norm(normals,axis=1,keepdims=True),1e-12)
                m.normals=normals.tolist()
            m.verts=updated.tolist()
        if hasattr(o,'shared_mesh'):mesh(o.shared_mesh)
        c=getattr(o,'collider',None)
        if isinstance(c,mu.MuColliderMesh):mesh(c.mesh)
        elif isinstance(c,mu.MuColliderBox):
            center=np.array(c.center);half=np.array(c.size)/2
            corners=points([center+half*(x,y,z) for z in (-1,1) for x,y in ((-1,-1),(1,-1),(1,1),(-1,1))])
            if c.isTrigger:
                c.center=((corners.min(0)+corners.max(0))/2).tolist()
                c.size=(corners.max(0)-corners.min(0)).tolist()
            else:
                solid=mu.MuColliderMesh(True);solid.isTrigger=0;solid.convex=1
                solid.mesh=mu.MuMesh();solid.mesh.verts=corners.tolist()
                solid.mesh.submeshes=[[(a,b,c) for a,b,c,d in BOX for a,b,c in ((a,b,c),(a,c,d))]]
                o.collider=solid
        for child in o.children:visit(child,old,new)
    # The placement of a stock file's top-level transform is ignored by KSP's MODEL loader.
    for child in model.obj.children:visit(child,I,I)
    return place


BOX=((3,2,1,0),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7))
FINISH={'Airframe white':'white','Airframe ivory':'ivory','Airframe ink':'ink','Airframe steel':'steel',
        'Airframe alloy':'alloy','Airframe gasket':'gasket','Flag white':'white','Flag blue':'solar',
        'Marking ink':'ink','Printed airframe markings':'ink','Airframe red':'red','Carrier lower hull':'steel',
        'C-5 lower fuselage enamel':'steel','Service placard':'warning','C-5 service placard':'warning',
        'NASA orbital marking':'steel','Airframe seam':'steel'}


def paint_mesh(parent,obj,frame,name=None):
    """Export original airframe artwork, evaluating bevels, lettering and curves."""
    if obj.type not in ('MESH','CURVE','FONT') or obj.hide_render:return
    evaluated=obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
    mesh=evaluated.to_mesh()
    try:
        mesh.calc_loop_triangles()
        if not len(mesh.vertices):return
        local=frame.inverted()@obj.matrix_world
        points=[tuple((local@vertex.co)*UNIT) for vertex in mesh.vertices]
        skin=Surface()
        for tri in mesh.loop_triangles:
            material=obj.material_slots[tri.material_index].material if obj.material_slots else None
            finish=FINISH.get(material.name if material else '', 'ivory')
            a,b,c=(V(points[j]) for j in tri.vertices)
            if (b-a).cross(c-a).length_squared>1.e-19:
                skin.face((tuple(a),tuple(b),tuple(c)),finish)
        add_skin(parent,skin,name or strip_nnn(obj.name))
    finally:evaluated.to_mesh_clear()


def collider_from(obj,parent,frame):
    import bmesh
    bm=bmesh.new()
    bm.from_mesh(obj.data)
    hull=bmesh.ops.convex_hull(bm,input=list(bm.verts))["geom"]
    skin=Surface()
    local=frame.inverted()@obj.matrix_world
    for face in hull:
        if not isinstance(face,bmesh.types.BMFace):continue
        p=[(local@v.co)*UNIT for v in face.verts]
        for j in range(1,len(p)-1):
            if (p[j]-p[0]).cross(p[j+1]-p[0]).length_squared>1.e-19:
                skin.face((p[0],p[j],p[j+1]),'steel')
    bm.free()
    if len(skin.mesh.submeshes[0])<4:raise ValueError("Empty convex hull for "+obj.name)
    solid=node('Airfoil solid');solid.collider=mu.MuColliderMesh(True)
    solid.collider.convex=1;solid.collider.isTrigger=0;solid.collider.mesh=skin.mesh;parent.children.append(solid)


def movable(parent,frame,pivot,shape,identifier,axis=None):
    pos=frame.inverted()@pivot.matrix_world.translation
    line=pivot.matrix_world.to_quaternion()@V(pivot['axis']) if axis is None else axis
    rot=V((1,0,0)).rotation_difference((frame.to_quaternion().inverted()@line).normalized())
    mount=node(identifier+'Frame',tuple(pos*UNIT),tuple(rot));parent.children.append(mount)
    control=node(identifier);mount.children.append(control)
    basis=frame@Matrix.LocRotScale(pos,rot,V((1,1,1)))
    for obj in shape:paint_mesh(control,obj,basis)
    return mount


def wingtip(kind,which,orb,wingframe,mapped_tip,out):
    fixed=next(o for o in orb.children if o.name==which+' wingtip fin')
    pivot=next(o for o in orb.children if o.name.startswith(which+' wingtip fin rudder hinge'))
    # Both sides use a fixed local X control bearing; provide the starboard mirrored skin.
    origin=wingframe@V(mapped_tip)
    vertices=fixed.data.vertices
    tip_axis=wingframe.to_quaternion().inverted()@(fixed.matrix_world@
        (sum((v.co for v in vertices[-10:]),V())/10)-fixed.matrix_world@(sum((v.co for v in vertices[:10]),V())/10))
    angle=math.atan2(-tip_axis.y,-tip_axis.x)
    tilt=Quaternion((0,0,1),angle)
    frame=Matrix.Translation(origin)@(wingframe.to_quaternion()@tilt).to_matrix().to_4x4()
    r=node(kind);model=finish_model(r,Surface());r.children.clear()
    paint_mesh(r,fixed,frame);collider_from(fixed,r,frame)
    for b in orb.children:
        if b.name.startswith(which+' wingtip fin hinge bearing'):paint_mesh(r,b,frame)
    movable(r,frame,pivot,pivot.children,'elevon')
    model.write(out/(kind+'.mu'))
    facing=tilt.inverted()@V((1 if which=='Port' else -1,0,0))
    return -angle,[0,0,0,*unity(facing),1]


def pathfinder_glass(model):
    hull = next(obj.shared_mesh for obj in model.obj.children if obj.transform.name == "Exterior")
    skin = BVHTree.FromPolygons(hull.verts, hull.submeshes[0], all_triangles=True)
    tile = tuple(PAINT).index("glass")
    for obj in model.obj.children:
        if not any(s in obj.transform.name for s in ("windshield", "window")):
            continue
        mesh = obj.shared_mesh
        pane = [face for face in mesh.submeshes[0]
                if int(4*mesh.uvs[face[0]][0]) + 4*int(4*mesh.uvs[face[0]][1]) == tile]
        if not pane:
            raise ValueError("Incomplete glazing on " + obj.transform.name)
        vertices = [V(p) for p in mesh.verts]
        outward = V(mesh.normals[0]).normalized()
        depth = .12
        hits = [skin.ray_cast(p + depth*outward, -outward, 2*depth)[3] for p in vertices]
        if any(hit is None for hit in hits):
            raise ValueError("Missing pressure skin under " + obj.transform.name)
        lift = max(0, depth - min(hits) + .012)
        mesh.verts = [tuple(p + lift*outward) for p in vertices]
        # Use the same diffuse material as the pressure skin. Map the blue
        # swatch once across the entire pane so its skylight gradient is
        # continuous across facets.
        glazing = {vertex for face in pane for vertex in face}
        brow = min(vertices[i].y for i in glazing)
        sill = max(vertices[i].y for i in glazing)
        for i in glazing:
            shade = .16 + .65*(sill - vertices[i].y)/(sill - brow)
            mesh.uvs[i] = ((tile % 4 + .81)/4, (tile // 4 + shade)/4)
        obj.renderer.castShadows = 0


def flight_glass(model):
    glass=mu.MuMaterial()
    glass.name,glass.shaderName="Flight deck glazing","KSP/Specular"
    glass.textureProperties.update(model.materials[0].textureProperties)
    glass.colorProperties["_SpecColor"]=(.68,.74,.78,1.)
    glass.floatProperties3["_Shininess"]=.64
    index=len(model.materials)
    model.materials.append(glass)
    tile=tuple(PAINT).index("glass")
    for obj in model.obj.children:
        if not any(s in obj.transform.name for s in ("windshield","window")):continue
        mesh=obj.shared_mesh
        frame=[];pane=[]
        for face in mesh.submeshes[0]:
            u,v=mesh.uvs[face[0]]
            if int(4*u)+4*int(4*v)==tile:pane.append(face)
            else:frame.append(face)
        if not pane or not frame:raise ValueError("Incomplete glazing on "+obj.transform.name)
        # A continuous specular highlight across the pane, with a separate
        # painted surround. A stretched atlas tile on each facet breaks it up.
        swatch=tuple(PAINT).index("steel" if "windshield" in obj.transform.name else "ink")
        for face in pane:
            for vertex in face:mesh.uvs[vertex]=((swatch%4+.50)/4,(swatch//4+.50)/4)
        mesh.submeshes=[frame,pane]
        obj.renderer.materials=[0,index]


def export_airframes(orb,carrier,cradle,shape,wing_shape,scale,original,templates,orbiter_parts):
    from blender_pathfinder_release import PITCH
    from blender_jamestown_expansion import skin_vertices
    from blender_season2 import leg_pose
    target=hw.ART/'parts'
    metadata={'parts':{},'orbiterGear':[],'carrierJets':[],'carrierGear':[]}
    attitude=orb.matrix_world.copy()
    orb.location=(0,0,0);orb.rotation_quaternion=Quaternion();bpy.context.view_layer.update()
    refs={ref.name:part for ref,part in orbiter_parts if ref.name in templates and part}
    for c in carrier.children:
        name=strip_nnn(c.name)
        if name in templates:refs[name]=c
    # Native pressure hulls, control panels and all their functional transforms.
    frames={};maps={};models={}
    for kind in (hw.PLANE,hw.DRIVE,hw.WING,hw.RIGHT_WING,hw.CARRIER,hw.BIGWING,hw.RIGHT_MAINPLANE):
        obj=refs[kind];frame=local_frame(obj);frames[kind]=frame
        field={hw.WING:wing_shape,hw.RIGHT_WING:wing_shape,hw.CARRIER:dims.carrier_shape,
               hw.BIGWING:dims.carrier_wing,hw.RIGHT_MAINPLANE:dims.carrier_wing}.get(kind,shape)
        model=mu.Mu().read(str(templates[kind]));models[kind]=model
        place=fit_native(model,original[obj],frame,field);maps[kind]=place
        config=hw.part_definition(hw.CATALOG[kind],authoring=True)
        nodes={}
        for entry in config.entries:
            if isinstance(entry,tuple) and entry[0].startswith('node_stack_'):
                fields=list(map(float,entry[1].split(',')))
                nodes[entry[0][11:]]=unity(place(np.array((fields[0],fields[2],fields[1]))))+fields[3:]
        metadata['parts'][kind]=nodes
    pathfinder_glass(models[hw.PLANE])
    flight_glass(models[hw.CARRIER])
    metadata['controlCenters']={}
    for kind in (hw.WING,hw.RIGHT_WING):
        frame=frames[kind].inverted();first_moment=V();area=0.
        for surface in refs[kind].children_recursive:
            if not strip_nnn(surface.name).startswith('Exterior control surface'):continue
            surface.data.calc_loop_triangles()
            local=frame@surface.matrix_world
            vertices=[local@v.co for v in surface.data.vertices]
            for triangle in surface.data.loop_triangles:
                a,b,c=(vertices[j] for j in triangle.vertices)
                weight=(b-a).cross(c-a).length
                first_moment+=(a+b+c)*(weight/3);area+=weight
        metadata['controlCenters'][kind]=unity(first_moment*(UNIT/area))
    for kind in (hw.BIGWING,hw.RIGHT_MAINPLANE):
        for obj in refs[kind].children:
            if obj.name.startswith('C-5 turbofan pylon adapter'):
                paint_mesh(models[kind].obj,obj,frames[kind])
                collider_from(obj,models[kind].obj,frames[kind])
    # The carrier wing roots move upward when the high wing is fitted. The
    # fuselage sockets must meet those actual roots in the assembled craft.
    for host,wings in ((hw.CARRIER,(hw.BIGWING,hw.RIGHT_MAINPLANE)),(hw.PLANE,(hw.WING,hw.RIGHT_WING))):
        for side,wing in zip(('left','right'),wings):
            root=metadata['parts'][wing]['root']
            point=frames[wing]@(V((root[0],root[2],root[1]))/UNIT)
            metadata['parts'][host][side][:3]=unity((frames[host].inverted()@point)*UNIT)
    for o in orb.children:
        if o.name.startswith(('United States','Pathfinder','Flag ','NASA','OV-201')) and o.type in ('MESH','CURVE','FONT'):
            centre=o.matrix_world@(sum((v.co for v in o.data.vertices),V())/len(o.data.vertices)) if o.type=='MESH' else o.matrix_world.translation
            kind=(hw.WING if centre.x<0 else hw.RIGHT_WING) if abs(centre.x)>1.8 else hw.PLANE
            paint_mesh(models[kind].obj,o,frames[kind])
    # The reviewed C-5 tail and decals are original meshwork, separate from the engines.
    cframe=frames[hw.CARRIER];body=models[hw.CARRIER].obj
    tail=next(o for o in carrier.children if o.name.startswith('C-5 carrier T-tail'))
    moving={o for p in tail.children if 'control' in p for o in p.children_recursive}
    for o in tail.children_recursive:
        if o not in moving:
            paint_mesh(body,o,cframe)
            if o.type=='MESH' and o.name in ('Center carrier fin','Port horizontal stabilizer','Starboard horizontal stabilizer'):
                collider_from(o,body,cframe)
    rudder=next(o for o in tail.children if o.get('control')=='rudder')
    fin=movable(body,cframe,rudder,rudder.children,'carrierRudder')
    # Stock lift uses this stationary vertical frame, while the actual rudder rotates on the swept bearing.
    body.children.append(node('carrierFinFrame',fin.transform.localPosition,(math.sqrt(.5),0,0,math.sqrt(.5))))
    elevators=[o for o in tail.children if o.get('control')=='elevator']
    pivot=node('carrierElevator',tuple(((cframe.inverted()@elevators[0].matrix_world.translation))*UNIT));body.children.append(pivot)
    ef=cframe@Matrix.Translation(V(pivot.transform.localPosition)/UNIT)
    for e in elevators:
        for o in e.children:paint_mesh(pivot,o,ef)
    for o in carrier.children:
        if o.name.startswith('C-5 main gear sponson'):paint_mesh(body,o,cframe)
    metadata['wingtipRoll']={}
    for kind,which,wing in ((hw.FIN,'Port',hw.WING),(hw.RIGHT_FIN,'Starboard',hw.RIGHT_WING)):
        pin=metadata['parts'][wing]['tip']
        tilt,root=wingtip(kind,which,orb,frames[wing],(pin[0]/UNIT,pin[2]/UNIT,pin[1]/UNIT),target)
        metadata['wingtipRoll'][kind]=tilt
        metadata['parts'][kind]={'root':root}
    pframe=frames[hw.PLANE]
    for ref,part in orbiter_parts:
        if ref.name=='SmallGearBay':
            metadata['orbiterGear'].append(unity((pframe.inverted()@part.matrix_world.translation)*UNIT))
        if ref.name.startswith(hw.DRIVE+' /'):
            fd=frames[hw.DRIVE]
            metadata.setdefault('driveModels',[]).append({'position':unity((fd.inverted()@part.matrix_world.translation)*UNIT),
                'scale':unity(part.matrix_world.to_scale()*UNIT)})
    for jet in (o for o in carrier.children if o.name.startswith('TurboFan')):
        wing=hw.BIGWING if jet.matrix_world.translation.x<0 else hw.RIGHT_MAINPLANE
        contact=unity((local_frame(jet).inverted()@V(jet["pylon contact"]))*UNIT)
        if 'jetAttach' in metadata and max(abs(a-b) for a,b in zip(contact,metadata['jetAttach']))>.002:
            raise ValueError("Inconsistent mounting plane on the four rigid stock turbofans")
        metadata['jetAttach']=contact
        metadata['carrierJets'].append({'wing':wing,'position':unity((frames[wing].inverted()@jet.matrix_world.translation)*UNIT)})
    metadata['jetScale']=round(.5*.79*UNIT,7);metadata['orbiterGearScale']=round(scale*UNIT,7)
    for name in ('Nose','Port forward','Starboard forward','Port aft','Starboard aft'):
        hinge=next(o for o in carrier.children if o.name=='C-5 '+name+' retract hinge')
        metadata['carrierGear'].append({'group':name,'position':unity((cframe.inverted()@hinge.matrix_world.translation)*UNIT)})
    # A vertical release part uses the facing planes of the orbiter socket and the carrier's spine.
    orb.matrix_world=attitude;bpy.context.view_layer.update()
    pin=metadata['parts'][hw.PLANE]['belly']
    socket=attitude@pframe@V((pin[0]/UNIT,pin[2]/UNIT,pin[1]/UNIT))
    cpin=metadata['parts'][hw.CARRIER]['saddle']
    saddle=cframe@V((cpin[0]/UNIT,cpin[2]/UNIT,cpin[1]/UNIT))
    rf=Matrix.Translation(saddle)
    release=node(hw.RELEASE);model=finish_model(release,Surface());release.children.clear()
    for o in cradle.children_recursive:
        paint_mesh(release,o,rf)
        if 'mounting plate' in o.name or 'release shoe' in o.name:collider_from(o,release,rf)
    model.write(target/(hw.RELEASE+'.mu'))
    metadata['parts'][hw.RELEASE]={'bottom':[0,0,0,0,-1,0,1],
        'top':unity((socket-saddle)*UNIT)+unity(PITCH@V((0,0,1)))+[1]}
    metadata['parts'][hw.WING]['tip'][3:6]=[-1,0,0]
    metadata['parts'][hw.RIGHT_WING]['tip'][3:6]=[1,0,0]
    metadata['stackGround']=round(((attitude@pframe.translation).z-dims.GROUND)*UNIT,6)
    def editor_box(roots,origin,orientation):
        axes=orientation.inverted().to_matrix()
        coords=np.array([tuple(axes@(p-origin)) for _,p in skin_vertices(roots)])*UNIT
        low=coords.min(0);span=coords.max(0)-low
        return {'floor':round(float(low[2]),5),'size':[round(float(span[i]),5) for i in (0,2,1)]}
    dims.gear_pose(carrier,1)
    root_origin=attitude@pframe.translation
    metadata['editorBounds']={
        'mounted':editor_box((orb,carrier,cradle),root_origin,attitude.to_quaternion()),
        'carrier':editor_box((carrier,cradle),cframe.translation,Quaternion())}
    leg_pose(orbiter_parts,True,'SmallGearBay');bpy.context.view_layer.update()
    metadata['editorBounds']['orbiter']=editor_box((orb,),root_origin,attitude.to_quaternion())
    leg_pose(orbiter_parts,False,'SmallGearBay');dims.gear_pose(carrier,0)
    for kind,model in models.items():model.write(target/(kind+'.mu'))
    (hw.ART/'aircraft-fit.json').write_text(json.dumps(metadata,indent=2)+'\n')
    print('Exported fitted KSP airframes, all native attachment planes and five truck locations',flush=True)
